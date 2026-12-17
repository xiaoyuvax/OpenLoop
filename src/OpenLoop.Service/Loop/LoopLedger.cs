using System.Text;
using System.Text.Json;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Loop
{
    /// <summary>一条 Loop 会话登记（loops.json 的一项）。</summary>
    public sealed class LoopLedgerEntry
    {
        public string Workspace { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public string Id { get; set; }
        public string Title { get; set; }
        public int Steps { get; set; }

        /// <summary>标题只是建会话时的占位（「反馈 15:19」）：自动总结可以覆盖，不算已有标题。</summary>
        public bool Seed { get; set; }

        /// <summary>会话开始时间（首次登账那一刻）：详情页显示「开始」。旧账本没有这一项（default）。</summary>
        public DateTimeOffset StartedAt { get; set; }

        public const string LegacyId = "loop";

        [System.Text.Json.Serialization.JsonIgnore]
        public string SessionId => string.IsNullOrWhiteSpace(Id) ? LegacyId : Id;
    }

    /// <summary>
    /// Loop 会话小账本（<c>%APPDATA%\OpenLoop\loops.json</c>）：壳（[Loop] 列表）与 I（会话落盘、标题）
    /// 是两条进程，读改写的却是同一份文件，所以读写只有这一份实现。
    /// 写入口一律走 <see cref="Mutate"/>：跨进程命名锁 + 唯一临时名 + 写前核验；
    /// 读失败时返回 null 而不是空表——拿空表参与读改写会把整份账本覆盖成一条（F-2fc11012）。
    /// </summary>
    public static class LoopLedger
    {
        /// <summary>测试隔离可重定向；null = <c>%APPDATA%\OpenLoop\loops.json</c>。</summary>
        public static string FilePathOverride { get; set; }

        public static string FilePath => FilePathOverride ?? Path.Combine(AppPaths.DataRoot, "loops.json");

        private const string MutexName = "OpenLoop.loops.ledger";

        private static readonly TimeSpan MutexTimeout = TimeSpan.FromSeconds(5);

        private static readonly object Gate = new();
        private static Mutex _mutex;
        private static bool _mutexBroken;

        /// <summary>读全部登记：文件不存在返回空表；读/解析失败返回 null（调用方据此区分「没有」与「读不到」）。</summary>
        public static List<LoopLedgerEntry> Read()
        {
            try
            {
                string path = FilePath;
                if (!File.Exists(path)) return [];
                return JsonSerializer.Deserialize<List<LoopLedgerEntry>>(File.ReadAllText(path)) ?? [];
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 读-改-写整份账本。返回 null 表示「这次不写」；读失败也直接放弃，
        /// 绝不用空表覆盖别人的内容。写完按 mtime/长度核验期间没被别的进程改过。
        /// </summary>
        public static void Mutate(Func<List<LoopLedgerEntry>, List<LoopLedgerEntry>> change)
        {
            if (change == null) return;
            lock (Gate)
            {
                bool locked = false;
                try
                {
                    locked = EnterMutex();
                    string path = FilePath;
                    if (!locked && !_mutexBroken)
                    {
                        AppLog.Warn($"Loop 会话账本跨进程锁超时（{path}），放弃本次写入");
                        return;
                    }
                    var before = Stamp(path);
                    for (int attempt = 0; ; attempt++)
                    {
                        var current = Read();
                        if (current == null)
                        {
                            AppLog.Warn($"Loop 会话账本读失败（{path}），放弃本次写入");
                            return;
                        }

                        var next = change(current);
                        if (next == null) return;

                        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                        string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                        try
                        {
                            File.WriteAllText(temp,
                                JsonSerializer.Serialize(next.OrderByDescending(i => i.UpdatedAt).ToList()),
                                new UTF8Encoding(false));
                            // 读盘到替换之间别人写过就重读重做，不覆盖别人的写入
                            var preMove = Stamp(path);
                            if (preMove != before)
                            {
                                if (attempt >= 3)
                                {
                                    AppLog.Warn($"Loop 会话账本写入期间被其它进程改过（{path}），重试 {attempt} 次仍不一致，放弃本次写入");
                                    return;
                                }

                                before = preMove;
                                continue;
                            }

                            try
                            {
                                File.Move(temp, path, true);
                            }
                            catch (IOException) when (attempt < 5)
                            {
                                // 另一进程正在读（共享读会拒绝替换）：稍等重试，别把 tmp 留下
                                Thread.Sleep(20 * (attempt + 1));
                                continue;
                            }

                            if (FilePathOverride == null) StateHistory.Notify(StateScope.Global, null, "loops");
                            return;
                        }
                        finally
                        {
                            try
                            {
                                if (File.Exists(temp)) File.Delete(temp);
                            }
                            catch
                            {
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Loop 会话账本写入失败：" + ex.Message);
                }
                finally
                {
                    if (locked) ExitMutex();
                }
            }
        }

        /// <summary>工作目录路径归一（与壳内 Paths.Same 同口径）：同一目录的不同写法算同一个。</summary>
        public static bool SamePath(string a, string b)
            => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>账本里找一条登记（工作区按路径同义比较 + 会话 id 相等）。</summary>
        public static LoopLedgerEntry Find(IEnumerable<LoopLedgerEntry> items, string workspace, string sessionId)
        {
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopLedgerEntry.LegacyId : sessionId;
            return items?.FirstOrDefault(i => SamePath(i.Workspace, workspace)
                && string.Equals(i.SessionId, id, StringComparison.Ordinal));
        }

        public static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.GetFullPath(path.Trim()).TrimEnd('\\', '/');
            }
            catch
            {
                return path.Trim().TrimEnd('\\', '/');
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
                AppLog.Warn("Loop 会话账本的跨进程锁不可用，改用进程内锁：" + ex.Message);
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
