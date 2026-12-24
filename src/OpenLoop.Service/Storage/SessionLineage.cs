using System.Text;
using System.Text.Json;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Storage
{
    /// <summary>
    /// 会话的衍生关系：这条会话由哪条源会话创建（/complain、/fork、转交、协作、目标编辑的旁路会话、/btw 落成的会话）。
    /// /new 开的是独立会话，不登记衍生关系。
    /// 只记「衍生会话 → 源会话」一条边；按衍生会话 Id upsert，重建同名用途时以最新一条为准。
    /// </summary>
    public sealed class SessionLink
    {
        public string Id { get; set; } = "";
        public string Role { get; set; } = "";            // worker | loop
        public string Workspace { get; set; } = "";
        public string SourceId { get; set; } = "";
        public string SourceRole { get; set; } = "";
        public string SourceWorkspace { get; set; } = "";
        public string Purpose { get; set; } = "";         // complain | fork | transfer | collab | target-edit | btw
        public string Target { get; set; } = "";          // 目标编辑面种类（prompt / agents），其它用途可空
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>
    /// 衍生会话索引（%APPDATA%\OpenLoop\chats\lineage.json）：壳创建会话时登记，回溯与复用都读它。
    /// 与对话文件同目录、同为用户级：源会话与衍生会话可以跨工作区。
    /// </summary>
    public static class SessionLineage
    {
        public const string Complain = "complain";
        public const string Fork = "fork";
        public const string Transfer = "transfer";
        public const string Collab = "collab";
        public const string TargetEdit = "target-edit";
        public const string Btw = "btw";

        /// <summary>记忆账本 Harness 页「处理并生成候选集」起的会话：链接的 Target 里放候选 id。</summary>
        public const string Candidate = "candidate";

        private static readonly object Gate = new();
        private const string MutexName = "OpenLoop.chats.lineage";
        private static readonly TimeSpan MutexTimeout = TimeSpan.FromSeconds(5);
        private static Mutex _mutex;
        private static bool _mutexBroken;
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string FilePath => Path.Combine(ChatHistory.Dir, "lineage.json");

        public static IReadOnlyList<SessionLink> All()
        {
            try
            {
                if (!File.Exists(FilePath)) return [];
                return JsonSerializer.Deserialize<List<SessionLink>>(
                           File.ReadAllText(FilePath, Encoding.UTF8), Json)
                       ?? [];
            }
            catch
            {
                return [];
            }
        }

        /// <summary>这条会话是从哪来的；不是衍生会话返回 null。</summary>
        public static SessionLink Get(string id)
            => string.IsNullOrWhiteSpace(id)
                ? null
                : All().LastOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>某个源会话在某个用途下最近创建的那条衍生会话（旁路会话复用它）。</summary>
        public static SessionLink Find(string sourceId, string purpose)
            => string.IsNullOrWhiteSpace(sourceId)
                ? null
                : All().LastOrDefault(l => string.Equals(l.SourceId, sourceId, StringComparison.OrdinalIgnoreCase)
                                           && string.Equals(l.Purpose, purpose, StringComparison.OrdinalIgnoreCase));

        /// <summary>某个源会话的全部衍生会话（回溯用）。</summary>
        public static IReadOnlyList<SessionLink> Derived(string sourceId)
            => string.IsNullOrWhiteSpace(sourceId)
                ? []
                : All().Where(l => string.Equals(l.SourceId, sourceId, StringComparison.OrdinalIgnoreCase)).ToList();

        /// <summary>登记一条衍生关系；同一衍生会话 Id 覆盖旧记录。</summary>
        public static void Link(SessionLink link)
        {
            if (link == null || string.IsNullOrWhiteSpace(link.Id)) return;
            // 候选生成会话（purpose=candidate）没有源会话，只记用途与候选 id（Target）
            bool candidate = string.Equals(link.Purpose, Candidate, StringComparison.OrdinalIgnoreCase);
            if (!candidate && string.IsNullOrWhiteSpace(link.SourceId)) return;
            lock (Gate)
            {
                bool locked = false;
                try
                {
                    locked = EnterMutex();
                    if (!locked && !_mutexBroken)
                    {
                        AppLog.Warn($"衍生关系账本跨进程锁超时（{FilePath}），放弃本次写入");
                        return;
                    }

                    string path = FilePath;
                    var before = Stamp(path);
                    for (int attempt = 0; ; attempt++)
                    {
                        var all = ReadForWrite();
                        if (all == null)
                        {
                            AppLog.Warn($"衍生关系账本读失败（{path}），放弃本次写入");
                            return;
                        }

                        all = all.Where(l => !string.Equals(l.Id, link.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (link.CreatedAt == default) link.CreatedAt = DateTime.UtcNow;
                        all.Add(link);

                        Directory.CreateDirectory(ChatHistory.Dir);
                        string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                        try
                        {
                            File.WriteAllText(temp, JsonSerializer.Serialize(all, Json), new UTF8Encoding(false));
                            // 读盘到替换之间别人写过（含不拿这把锁的旧进程）就重读重做，不覆盖别人的写入
                            var preMove = Stamp(path);
                            if (preMove != before)
                            {
                                if (attempt >= 3)
                                {
                                    AppLog.Warn($"衍生关系账本写入期间被其它进程改过（{path}），重试 {attempt} 次仍不一致，放弃本次写入");
                                    return;
                                }
                                before = preMove;
                                continue;
                            }
                            File.Move(temp, path, true);
                            StateHistory.Notify(StateScope.Global, null, "lineage");
                            return;
                        }
                        finally
                        {
                            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("衍生关系账本写入失败：" + ex.Message);
                }
                finally
                {
                    if (locked) ExitMutex();
                }
            }
        }

        /// <summary>写路径的读：文件不存在返回空表，读/解析失败返回 null（读不到不能当没有，否则整份账本被覆盖成一条）。</summary>
        private static List<SessionLink> ReadForWrite()
        {
            try
            {
                if (!File.Exists(FilePath)) return [];
                return JsonSerializer.Deserialize<List<SessionLink>>(File.ReadAllText(FilePath, Encoding.UTF8), Json)
                       ?? [];
            }
            catch
            {
                return null;
            }
        }

        /// <summary>账本文件的 mtime + 长度；不存在返回 (default, -1)，与「写了 0 字节」区分。</summary>
        private static (DateTime At, long Length) Stamp(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (default, -1);
            }
            catch
            {
                return (default, -1);
            }
        }

        /// <summary>命名互斥锁；拿到返回 true（必须配 <see cref="ExitMutex"/>）。</summary>
        private static bool EnterMutex()
        {
            if (_mutexBroken) return false;
            try
            {
                _mutex ??= new Mutex(false, MutexName);
                return _mutex.WaitOne(MutexTimeout);
            }
            catch (AbandonedMutexException)
            {
                return true; // 上个进程没释放就退了，锁现在归我们
            }
            catch (Exception ex)
            {
                _mutexBroken = true;
                AppLog.Warn("衍生关系账本的跨进程锁不可用，改用进程内锁：" + ex.Message);
                return false;
            }
        }

        private static void ExitMutex()
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch
            {
            }
        }
    }
}
