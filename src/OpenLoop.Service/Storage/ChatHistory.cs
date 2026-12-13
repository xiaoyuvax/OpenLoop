using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Storage
{
    public sealed class ChatEntry
    {
        public string User { get; set; }
        public string Assistant { get; set; }
        public string Reasoning { get; set; }
        public string ToolLines { get; set; }

        /// <summary>与 ToolLines 逐条对应的完整调用文本（参数不省略）；旧文件没有该字段。</summary>
        public List<string> ToolDetails { get; set; }
        /// <summary>思维与工具调用按时间顺序穿插后的文本；旧文件没有该字段，读出来为 null。</summary>
        public string Timeline { get; set; }

        /// <summary>分段：（本段思维，本段正文）；旧文件没有该字段，读出来为 null（界面退回整轮一个折叠区）。</summary>
        public List<ChatPhaseEntry> Phases { get; set; }
        public int Steps { get; set; }
        public long Ms { get; set; }

        /// <summary>
        /// 这一轮被排队里的「立即」消息顶替（不是用户停止）：正文为空时不再补占位说明，
        /// 下一轮紧跟着就是那条新消息。旧文件没有该字段。
        /// </summary>
        public bool Superseded { get; set; }

        /// <summary>协作提示（agent 自动插入的仿用户消息）：界面折叠成一行、淡黄底；旧文件没有该字段。</summary>
        public bool Notice { get; set; }

        /// <summary>自动提示的来源（collab / mention / puppet）；旧文件没有该字段。</summary>
        public string NoticeKind { get; set; }

        /// <summary>
        /// 写这份 transcript 时用的模型；旧文件没有该字段（null = 未知）。
        /// </summary>
        public string Model { get; set; }

        /// <summary>同一份 transcript 的推理力度；旧文件没有该字段（null = 未知）。</summary>
        public string Effort { get; set; }

        /// <summary>
        /// 写这份 transcript 时用的流式分段档位（<see cref="RunTimeline.StyleOf"/> 的结果）；
        /// step-tools 档把工具行混进正文，Timeline 无法从 Phases 拼回，SlimForStorage 据此保守不丢。
        /// 旧文件没有该字段（null = 未知，按旧判据处理）。
        /// </summary>
        public string StreamStyle { get; set; }
        public List<ChatMessageEntry> Messages { get; set; }

        /// <summary>这一轮中途插进来的宿主消息（后台回调、同伴播报）：界面按宿主观感折成一行，旧文件没有该字段。</summary>
        public List<ChatNoteEntry> Notes { get; set; }

        /// <summary>回调轮（用户行界面隐藏，回调全文已回挂发起轮 Notes）：旧文件没有该字段（false）。</summary>
        public bool SuppressUi { get; set; }

        /// <summary>
        /// 写这份文件时这一轮还在跑（中途快照）。读回来据此认出「进程崩了、这一轮没跑完」：
        /// 正文为空时按 <see cref="ChatHistory.AssistantFor"/> 补一句可操作的说明。旧文件没有该字段。
        /// </summary>
        public bool Streaming { get; set; }

        /// <summary>
        /// 这一轮开始前的工作区快照（git tree sha），撤回时据此还原工作树；
        /// 旧文件没有该字段（null = 该轮不可撤回，壳重启后仍如此）。
        /// </summary>
        public string Checkpoint { get; set; }
    }

    public sealed class ChatMessageEntry
    {
        public string Role { get; set; }
        public string Content { get; set; }
    }

    /// <summary>一轮运行期间到达的宿主消息（后台回调等）：只用于显示，不进模型上下文（正文已在 transcript 里）。</summary>
    public sealed class ChatNoteEntry
    {
        public string Text { get; set; }
        public string Kind { get; set; }

        /// <summary>到达时这一轮已经开始的模型请求数（null = 不知道，例如旧文件与上下文压缩摘要）：
        /// 界面据此把它插在对应那一步的分段之后，而不是全堆在整轮答复末尾。</summary>
        public int? Step { get; set; }
    }

    /// <summary>一轮里的一段：（本段思维与工具过程，本段正文）。</summary>
    public sealed class ChatPhaseEntry
    {
        /// <summary>本段起始的步号（一次模型请求一步）；0 = 不分步（按轮）。</summary>
        public int Step { get; set; }
        /// <summary>本段跨了几步。</summary>
        public int StepSpan { get; set; }
        public string Thinking { get; set; }
        public string Answer { get; set; }
    }

    /// <summary>
    /// 对话历史文件（%APPDATA%\OpenLoop\chats）。路径与 JSON 形状必须与既有文件保持一致，
    /// 否则升级后旧会话打不开。
    /// </summary>
    public static class ChatHistory
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string Root { get; set; }

        /// <summary>
        /// 中途快照的默认节流间隔：整轮跑十几二十分钟时按它落一次盘，崩溃最多丢这一段进度。
        /// Worker（A 写）与 Loop（壳写）共用这一套口径。
        /// </summary>
        public static TimeSpan DefaultCheckpointInterval { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>
        /// 这个工作区的快照节流间隔：读账本 <c>limit.checkpoint_interval</c>（秒），读不到用默认值。
        /// 夹在 5 秒到 10 分钟之间——太短白写盘，太长丢的进度太多。
        /// </summary>
        public static TimeSpan CheckpointIntervalOf(string workspace)
        {
            var fallback = DefaultCheckpointInterval;
            if (string.IsNullOrWhiteSpace(workspace)) return fallback;

            int seconds = -1;
            try
            {
                var ledger = OpenLoop.Core.Store.Ledger.Open(workspace);
                if (ledger.Current != null)
                    seconds = OpenLoop.Core.Store.FeatureCatalog.ValueOf(
                        ledger.Current, ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal),
                        OpenLoop.Core.Store.FeatureCatalog.CheckpointInterval, -1);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取账本数值失败（limit.checkpoint_interval）：" + ex.Message);
            }

            // 账本里没有这一项（老工作区还没演进到它）= 用默认值；有就夹在 5 秒到 10 分钟之间
            if (seconds <= 0) return fallback;
            return TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 600));
        }

        /// <summary>
        /// 一轮要落盘的正文，两端同一口径：已结束却什么都没留下时补一句可操作的说明
        /// （否则重新打开是一条「静默中断」，既看不出跑了什么，也没法判断要不要继续）。
        /// <paramref name="interrupted"/> = 落盘时这一轮还在跑（进程随后崩了）：正文前面标出来，
        /// 这句以 ServerNotice.Interrupted 开头，拼下一轮上下文时会被剔掉，不会当成模型说过的话。
        /// </summary>
        public static string AssistantFor(string assistant, int steps, bool interrupted = false)
        {
            if (!string.IsNullOrWhiteSpace(assistant))
                return interrupted
                    ? OpenLoop.Core.Messages.ServerNotice.Interrupted + "，下面是中断前已经产出的内容）\n\n" + assistant
                    : assistant;
            string head = interrupted
                ? OpenLoop.Core.Messages.ServerNotice.Interrupted
                : OpenLoop.Core.Messages.ServerNotice.BlankTurn;
            return head + (steps > 0 ? $"，已执行 {steps} 步；说「继续」会接着做。）" : "；说「继续」会重新开一轮。）");
        }

        /// <summary>
        /// 上下文压缩的宿主消息：首行是压缩前后的占用，空行后接摘要（界面把摘要折在标题下，
        /// 用户按需展开核对「模型现在还记得什么」）。
        /// </summary>
        public static string CompactionNote(int before, int after, string summary, bool omitted = false)
            => $"{before:N0} → {after:N0} tokens"
                + (omitted
                    ? "\n\n较早的对话已被丢弃（上游没有给出压缩摘要）：已提示模型用 ReadSession(session=\"self\") 读回本会话历史。"
                    : "")
                + (string.IsNullOrWhiteSpace(summary) ? "" : "\n\n" + summary.Trim());

        public static string Dir => Root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenLoop", "chats");

        /// <summary>
        /// Bot 会话的落盘根：<c>&lt;workspace&gt;/.openloop/chats</c>。
        /// Bot 会话必须跟着工作区走（搬迁时整目录拷走就是全部对话），而 Worker / Loop 会话仍在
        /// <see cref="Dir"/>——所以各入口都收一个可选 <paramref name="root"/>，默认 = 全局那份，
        /// 改动是「加参数」而不是「改默认值」，既有路径零影响。
        /// </summary>
        public static string BotRoot(string workspace)
            => string.IsNullOrWhiteSpace(workspace)
                ? null
                : Path.Combine(Path.GetFullPath(workspace.Trim()), ".openloop", "chats");

        /// <summary>测试临时工作区：位于 <c>&lt;仓库&gt;\.openloop\tmp\temp\</c> 下的目录。
        /// 单测/探针/协作测试会话（collab、队列合并、会话探针等）都建在这类目录，不是用户的真实工作区；
        /// 它们的登记是测试残留，列表/恢复逻辑一律跳过（F-b974e732）。</summary>
        public static bool IsTempWorkspace(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            string normalized = workspace.Replace('\\', '/').ToLowerInvariant();
            return normalized.Contains("/.openloop/tmp/temp/");
        }

        public static string PathFor(string workspace, string kind, string root = null)
        {
            // Bot 会话（root 非空）的目录本身已经按工作区隔离，文件名只按会话 id 哈希：
            // 否则工作区一搬家（路径变）哈希就变，文件明明在目录里却读不出来——搬迁就断了。
            string normalized = root == null
                ? Path.GetFullPath(workspace.Trim()).ToLowerInvariant() + (string.IsNullOrWhiteSpace(kind) ? "" : "|" + kind)
                : (kind ?? "").Trim().ToLowerInvariant();
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16]
                .ToLowerInvariant();
            return Path.Combine(root ?? Dir, hash + ".json");
        }

        public static List<ChatEntry> Read(string workspace, string kind, string root = null)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return [];
            return ReadEntries(PathFor(workspace, kind, root));
        }

        /// <summary>按文件路径读条目：延迟回读 transcript 时只传路径，不再重复算哈希。</summary>
        public static List<ChatEntry> ReadEntries(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return [];
            var stamp = StampOf(path);
            lock (ReadGate)
            {
                if (ReadCache.TryGetValue(path, out var cached)
                    && ReadCacheStamp.TryGetValue(path, out var cachedStamp) && cachedStamp == stamp)
                {
                    TouchLocked(path);
                    return cached;
                }
            }
            var entries = ReadEntriesUncached(path);
            // 读失败（文件被占、IO 竞争、瞬时锁）不进缓存：缓存住空结果等于把会话钉成
            // 「无历史」，之后每次打开都命中这条空缓存，直到下次写盘才解除（实测历史会话打开空白）。
            if (entries == null) return [];
            // 读之前与读之后文件不一样：这条结果对应的是哪个版本说不清，先不缓存（下次重读）
            if (stamp != StampOf(path)) return entries;
            long weight = 0;
            try { weight = new FileInfo(path).Length; }
            catch { weight = entries.Count * 4096L; }   // 量不到大小就按条目数估，别让大文件绕过上限
            lock (ReadGate) PutLocked(path, entries, weight, stamp);
            return entries;
        }

        /// <summary>
        /// 文件版本戳（mtime + 长度）：缓存命中前必须对得上。chats 是跨进程写的
        /// （I 进程写、壳进程读），只按路径记缓存会让壳把「I 还没落盘时读到的那份空表」
        /// 永久钉住——重开、刷新都命中空缓存，会话整段显示空白，直到壳重启（实测 I-de117e25）。
        /// 量不到（文件不存在/被占）返回 (0,0)：文件一出现戳就变，缓存自然失效。
        /// </summary>
        private static (long Ticks, long Length) StampOf(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : (0, 0);
            }
            catch
            {
                return (0, 0);
            }
        }

        /// <summary>解析失败返回 null（不缓存，下次重读）；文件不存在返回空表（正常状态，可缓存）。</summary>
        private static List<ChatEntry> ReadEntriesUncached(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return [];
                var entries = JsonSerializer.Deserialize<List<ChatEntry>>(File.ReadAllText(path, Encoding.UTF8), Json) ?? [];
                foreach (var entry in entries) RestoreDerived(entry);
                return entries;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 落盘只保留一份思维链（分段 Phases 里的 Thinking/Answer），Reasoning 与 Timeline 读回来再拼：
        /// 以前三处各存一份，长轮次单文件到 17.5MB（F-d3e2dc15）。旧文件（没有 Phases）原样保留。
        /// </summary>
        internal static void RestoreDerived(ChatEntry entry)
        {
            if (entry == null) return;
            // 回顾轮的结论只留正文那一份：旧文件里宿主还另挂过一条 kind=security 的折叠行，
            // 同一句话在界面上会显示两次（用户反馈）。新代码不再写这种 Note，读回来顺手清掉。
            entry.Notes?.RemoveAll(n => string.Equals(n?.Kind, OpenLoop.Core.Safety.SecurityReview.NoticeKind,
                StringComparison.Ordinal));
            if (entry.Phases is not { Count: > 0 }) return;
            string joined = JoinThinking(entry.Phases);
            if (string.IsNullOrEmpty(entry.Reasoning)) entry.Reasoning = joined;
            if (string.IsNullOrEmpty(entry.Timeline)) entry.Timeline = joined;
        }

        private static string JoinThinking(List<ChatPhaseEntry> phases)
        {
            var parts = (phases ?? [])
                .Select(p => (p?.Thinking ?? "").TrimEnd())
                .Where(t => t.Length > 0)
                .ToList();
            return string.Join("\n\n", parts);
        }

        /// <summary>
        /// 写盘前去掉与 Phases 重复的思维链副本（Timeline / Reasoning 可从分段拼回）。
        /// 只在 Timeline 与分段拼出的内容完全一致时才丢：界面中途更新过、两者不同步时宁可多存，也不丢内容。
        /// step-tools 档把工具行混进正文（Timeline 里的工具行无法从 Phases 的 Thinking 拼回），
        /// 除非能按档位重建一致，否则保守不丢。
        /// </summary>
        internal static void SlimForStorage(List<ChatEntry> entries)
        {
            foreach (var entry in entries)
            {
                if (entry?.Phases is not { Count: > 0 }) continue;
                // step-tools 档：Timeline = 思维 + 工具行，工具行在 Answer 里无法可靠区分，保守不丢
                if (IsStepTools(entry)) continue;
                string joined = JoinThinking(entry.Phases);
                if (!string.IsNullOrEmpty(entry.Timeline) && !string.Equals(entry.Timeline, joined, StringComparison.Ordinal))
                    continue;
                entry.Reasoning = null;
                entry.Timeline = null;
            }
        }

        /// <summary>写盘时记的流式分段档位是 step-tools（工具行进正文）；null = 旧文件，按旧判据。</summary>
        private static bool IsStepTools(ChatEntry entry)
            => string.Equals(entry.StreamStyle, PhaseStyle.StepTools.ToString(), StringComparison.OrdinalIgnoreCase);

        /// <summary>会话最后使用的模型与推理力度（旧文件没有时为 null）：重开会话按它恢复，而不是全局上次的。</summary>
        public static (string Model, string Effort) LastModel(string workspace, string kind)
            => LastModelFrom(Read(workspace, kind));

        /// <summary>从已读出的条目里取最后的模型与力度：打开一个会话只解析一次文件时复用。</summary>
        public static (string Model, string Effort) LastModelFrom(IReadOnlyList<ChatEntry> entries)
        {
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                var entry = entries[i];
                if (entry == null) continue;
                if (!string.IsNullOrWhiteSpace(entry.Model) || !string.IsNullOrWhiteSpace(entry.Effort))
                    return (entry.Model, entry.Effort);
            }
            return (null, null);
        }

        /// <summary>同一进程内的写盘串行：中途快照与收尾保存可能同时在跑，别互相顶掉临时文件。</summary>
        private static void InvalidateReadCache(string path)
        {
            lock (ReadGate) DropLocked(path);
        }

        /// <summary>
        /// ReadEntries 的进程内缓存：同一份对话文件（几十 MB）一个读进程内只解析一次，写盘/删除时失效。
        /// 上限按最久未用淘汰：开过的会话不再永久驻留（几十份会话把同一份文本留在内存里，
        /// 实测 chats 913 MB 时壳私有内存 835 MB）。
        /// </summary>
        private static readonly object ReadGate = new();
        private static readonly Dictionary<string, List<ChatEntry>> ReadCache = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>缓存里那份内容对应的文件版本戳（见 <see cref="StampOf"/>）：对不上就重读。</summary>
        private static readonly Dictionary<string, (long Ticks, long Length)> ReadCacheStamp =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> ReadCacheWeight = new(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> ReadCacheOrder = new();
        private static long ReadCacheBytes;

        /// <summary>缓存上限（按对话文件字节估算）：留几份大会话的空间，再多就淘汰最久未用的。</summary>
        internal static long ReadCacheLimit { get; set; } = 64L * 1024 * 1024;

        internal static (int Count, long Bytes) ReadCacheStats => (ReadCache.Count, ReadCacheBytes);

        /// <summary>诊断用：这份对话文件是否还在缓存里。</summary>
        internal static bool IsCached(string path)
        {
            lock (ReadGate) return ReadCache.ContainsKey(path);
        }

        private static void TouchLocked(string path)
        {
            ReadCacheOrder.Remove(path);
            ReadCacheOrder.AddLast(path);
        }

        /// <summary>最久未用的先淘汰；刚放进去的那一份永远留着（单份超过上限也不反复重解析同一个大文件）。</summary>
        private static void PutLocked(string path, List<ChatEntry> entries, long weight,
            (long Ticks, long Length) stamp = default)
        {
            if (ReadCache.ContainsKey(path) && ReadCacheStamp.TryGetValue(path, out var had) && had == stamp)
            {
                TouchLocked(path);   // 并发读同一份：另一条线已经放好了，别重复记账
                return;
            }
            if (ReadCache.ContainsKey(path)) DropLocked(path);   // 文件变了：换掉旧内容，重量重新记
            ReadCache[path] = entries;
            ReadCacheWeight[path] = weight;
            ReadCacheStamp[path] = stamp;
            ReadCacheOrder.AddLast(path);
            ReadCacheBytes += weight;
            while (ReadCacheBytes > ReadCacheLimit && ReadCacheOrder.Count > 1)
                DropLocked(ReadCacheOrder.First!.Value);
        }

        private static void DropLocked(string path)
        {
            ReadCacheOrder.Remove(path);
            if (!ReadCache.Remove(path)) return;
            ReadCacheStamp.Remove(path);
            if (ReadCacheWeight.Remove(path, out long weight)) ReadCacheBytes -= weight;
        }

        private static readonly object WriteGate = new();

        public static void Write(string workspace, string kind, IEnumerable<ChatEntry> entries, string root = null)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            try
            {
                var list = entries?.ToList() ?? [];
                // 没有任何一轮对话 = 不该留下会话：连文件和索引一起清掉（关窗时壳会对空会话调 Save）
                if (list.Count == 0)
                {
                    Delete(workspace, kind, root);
                    return;
                }
                lock (WriteGate)
                {
                    CarryTranscripts(workspace, kind, list, root);
                    SlimForStorage(list);
                    string dir = root ?? Dir;
                    Directory.CreateDirectory(dir);
                    string path = PathFor(workspace, kind, root);
                    // 临时名带进程号与随机段：A 与壳会同时写同一份会话（中途快照 + 界面保存），
                    // 共用一个 .tmp 会互相顶掉（会话索引用共用临时名时实测丢过 40 多条）。
                    string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        File.WriteAllText(temp, JsonSerializer.Serialize(list, Json), new UTF8Encoding(false));
                        File.Move(temp, path, true);
                        InvalidateReadCache(path);
                        lock (ExistsGate) ExistsCache[path] = (DateTime.UtcNow, true);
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
            catch
            {
            }
        }

        /// <summary>
        /// 两个写入方（A 的 Persist、壳的 ChatStore.Save）都是整表覆盖，而壳手里的轮次往往没有
        /// transcript：写之前把磁盘上同一轮的那份续上，否则一次界面保存就把上下文抹掉。
        /// </summary>
        private static void CarryTranscripts(string workspace, string kind, List<ChatEntry> entries, string root = null)
        {
            if (entries.Count == 0) return;
            var onDisk = Read(workspace, kind, root);
            for (int i = 0; i < entries.Count && i < onDisk.Count; i++)
            {
                var entry = entries[i];
                var disk = onDisk[i];
                if (entry == null || disk?.Messages is not { Count: > 0 }) continue;
                if (entry.Messages is { Count: > 0 }) continue;
                if (!string.Equals(entry.User, disk.User, StringComparison.Ordinal)) continue;
                entry.Messages = disk.Messages;
            }
        }

        public static void Delete(string workspace, string kind, string root = null)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            try
            {
                lock (WriteGate)
                {
                    string path = PathFor(workspace, kind, root);
                    if (File.Exists(path)) File.Delete(path);
                    InvalidateReadCache(path);
                    lock (ExistsGate) ExistsCache.Remove(path);
                    if (!string.IsNullOrWhiteSpace(kind)) Forget(kind);
                }
            }
            catch
            {
            }
        }

        // ---- 会话索引 ----
        //
        // 对话文件按「工作目录 + id」分桶，光靠目录扫不出来（哈希名），所以要一张索引。
        // 壳和 A 是两个进程：A 每轮落盘 Touch 一次，壳只在改名/侧线会话落盘时写。
        // 每次写都是「读-改-写」整张表，所以锁必须跨进程（static lock 只管本进程）、
        // 临时文件名也必须唯一（共用 index.json.tmp 时两个进程会互相顶掉，实测丢过 40 多条）。

        private const string IndexMutexName = "OpenLoop.chats.index";

        /// <summary>
        /// 索引锁的等待上限（F-b746bbf2）：原来是 30 秒等不到也照写，两个 A 并发「读-改-写」互相覆盖、
        /// 会话登记直接丢。改成短等，拿不到锁不再当没有并发，靠写后核验重试兜底。
        /// </summary>
        internal static TimeSpan IndexMutexTimeout = TimeSpan.FromSeconds(5);

        private static readonly object IndexGate = new();
        private static Mutex _indexMutex;
        private static bool _indexMutexBroken;

        public static string IndexPath => Path.Combine(Dir, "index.json");

        /// <summary>
        /// Bot 会话自己的索引（<c>&lt;workspace&gt;/.openloop/chats/index.json</c>）。
        /// Bot 会话不进全局索引（正式壳因此天然看不到它们），所以重启后要靠这份恢复；
        /// 不建它，A 重启后 Bot 会话就「消失」了。
        /// </summary>
        public static string IndexPathFor(string root) => Path.Combine(root ?? Dir, "index.json");

        /// <summary>
        /// 索引的进程内缓存：路径 + 写入时间 + 长度没变就直接用上次解析的结果。
        /// /api/sessions 每 3 秒被壳与网页各拉一次，每次都整份反序列化 index.json（会话越多越大）。
        /// 写入口（Mutate/Delete）与文件变化都会让缓存失效。
        /// </summary>
        private static readonly object IndexCacheGate = new();
        private static (string Path, DateTime At, long Length, List<ChatIndexEntry> Items) _indexCache;

        private static void InvalidateIndexCache()
        {
            lock (IndexCacheGate) _indexCache = default;
        }

        public static IReadOnlyList<ChatIndexEntry> Index(string root = null)
        {
            try
            {
                string path = IndexPathFor(root);
                DateTime at;
                long length;
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists) return [];
                    at = info.LastWriteTimeUtc;
                    length = info.Length;
                }
                catch (IOException)
                {
                    return ReadIndex(path);
                }

                lock (IndexCacheGate)
                {
                    if (_indexCache.Path == path && _indexCache.At == at && _indexCache.Length == length)
                        return _indexCache.Items;
                }

                var items = ReadIndex(path);
                lock (IndexCacheGate) _indexCache = (path, at, length, items);
                return items;
            }
            catch
            {
                return [];
            }
        }

        private static List<ChatIndexEntry> ReadIndex(string path)
        {
            try
            {
                if (!File.Exists(path)) return [];
                return JsonSerializer.Deserialize<List<ChatIndexEntry>>(File.ReadAllText(path, Encoding.UTF8), Json)
                       ?? [];
            }
            catch
            {
                return [];
            }
        }

        /// <param name="manual">标题是否由用户手动改的（true=不再自动覆盖）；null = 不动这一位。</param>
        /// <param name="root">索引所在目录；null = 全局索引（Bot 会话传 <see cref="BotRoot"/>）。</param>
        public static void Touch(string workspace, string kind, string title = null, int? steps = null,
            bool? manual = null, string root = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(kind)) return;
            string full = Path.GetFullPath(workspace.Trim());
            Mutate(all =>
            {
                var item = all.FirstOrDefault(e => e.Id == kind);
                if (item == null)
                {
                    all.Add(new ChatIndexEntry
                    {
                        Id = kind,
                        Workspace = full,
                        Title = title ?? "",
                        TitleManual = manual ?? false,
                        Steps = steps ?? 0,
                        CreatedAt = DateTime.UtcNow
                    });
                }
                else
                {
                    item.Workspace = full;
                    // 旧索引：把「上次活动」当作开始时间的兜底，必须在更新 UpdatedAt 之前取
                    if (item.CreatedAt == default) item.CreatedAt = item.UpdatedAt;
                    item.UpdatedAt = DateTime.UtcNow;
                    if (title != null) item.Title = title;
                    if (manual.HasValue) item.TitleManual = manual.Value;
                    // 改名等调用不带步数：别把索引里的步数抹成 0
                    if (steps.HasValue) item.Steps = steps.Value;
                }
                return all;
            }, root);
        }

        public static void Forget(string kind, string root = null)
        {
            if (string.IsNullOrWhiteSpace(kind)) return;
            Mutate(all => all.Where(e => e.Id != kind).ToList(), root);
        }

        /// <summary>
        /// 旧索引没有步数：每份对话文件读一次，把最后一轮步数写回索引。不动「最后活动」时间，
        /// 否则回填会把历史会话全推到列表顶部。返回补上的 id → 步数。
        /// </summary>
        public static Dictionary<string, int> BackfillSteps()
        {
            var filled = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in Index())
            {
                if (item == null || item.Steps > 0 || string.IsNullOrEmpty(item.Id)
                    || string.IsNullOrEmpty(item.Workspace)) continue;
                int steps = Read(item.Workspace, item.Id).LastOrDefault()?.Steps ?? 0;
                if (steps > 0) filled[item.Id] = steps;
            }

            if (filled.Count == 0) return filled;
            Mutate(all =>
            {
                foreach (var item in all)
                    if (item?.Id != null && item.Steps <= 0 && filled.TryGetValue(item.Id, out int steps))
                        item.Steps = steps;
                return all;
            });
            return filled;
        }

        /// <summary>
        /// 「这份对话文件还在不在」：索引里的每一条都要 stat 一次，而 /api/sessions 每 3 秒被
        /// 壳与网页各拉一次。结果按文件缓存 5 分钟（写入/删除时顺手更新），
        /// 换版/重启后本来就是冷缓存，删会话走 Delete → Forget，不依赖这里发现。
        /// </summary>
        private static readonly object ExistsGate = new();
        private static readonly Dictionary<string, (DateTime At, bool Exists)> ExistsCache =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>工作目录是否还在：同一批索引条目共享少数几个工作区，逐条 stat 目录没必要。</summary>
        private static readonly Dictionary<string, (DateTime At, bool Exists)> DirCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly TimeSpan ExistsTtl = TimeSpan.FromMinutes(5);

        public static bool Exists(string workspace, string kind, string root = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(kind)) return false;
            string path = PathFor(workspace, kind, root);
            lock (ExistsGate)
            {
                if (ExistsCache.TryGetValue(path, out var hit) && DateTime.UtcNow - hit.At < ExistsTtl)
                    return hit.Exists;
            }

            bool exists = File.Exists(path);
            lock (ExistsGate) ExistsCache[path] = (DateTime.UtcNow, exists);
            return exists;
        }

        /// <summary>工作目录是否存在（带缓存：会话清单每拍逐条判断一次）。</summary>
        public static bool WorkspaceExists(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            lock (ExistsGate)
            {
                if (DirCache.TryGetValue(workspace, out var hit) && DateTime.UtcNow - hit.At < ExistsTtl)
                    return hit.Exists;
            }

            bool exists = Directory.Exists(workspace);
            lock (ExistsGate) DirCache[workspace] = (DateTime.UtcNow, exists);
            return exists;
        }

        /// <summary>把「读 index.json → 改 → 写新文件替换」整段放进跨进程锁里。</summary>
        private static void Mutate(Func<List<ChatIndexEntry>, List<ChatIndexEntry>> change, string root = null)
        {
            lock (IndexGate)
            {
                bool locked = false;
                try
                {
                    locked = EnterIndexMutex();

                    string indexPath = IndexPathFor(root);
                    // 写前记下 index.json 的 mtime/长度，读盘到替换之间再核一次：期间被别的进程改过
                    // （另一个 A 拿不到锁不盲写、但自己锁超时后也一样在写）就放弃本次 move、重读重做，
                    // 最多 3 轮，仍不一致就 Warn 放弃（F-b746bbf2）。
                    var before = FileStamp(indexPath);
                    for (int attempt = 0; ; attempt++)
                    {
                        // 写路径直接读盘，不用 Index() 的缓存：调用方会在返回的条目上就地改字段，
                        // 万一写盘失败不能让缓存跟着变脏。
                        var all = change(ReadIndex(indexPath).ToList());

                        Directory.CreateDirectory(root ?? Dir);
                        string temp = $"{indexPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                        try
                        {
                            File.WriteAllText(temp, JsonSerializer.Serialize(all, Json), new UTF8Encoding(false));
                            // 核验点在替换前一刻：读盘到替换之间别人写过（含「原本不存在、被并发建出」）就重做，
                            // 不把别人的写入覆盖掉
                            var preMove = FileStamp(indexPath);
                            if (preMove != before)
                            {
                                if (attempt >= 3)
                                {
                                    AppLog.Warn($"会话索引写入期间被其它进程改过（{indexPath}），重试 {attempt} 次仍不一致，放弃本次写入");
                                    return;
                                }
                                before = preMove;
                                AppLog.Warn($"会话索引写入期间被其它进程改过（{indexPath}），重读重做（第 {attempt + 1} 次）");
                                continue;
                            }
                            File.Move(temp, indexPath, true);
                            InvalidateIndexCache();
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
                    AppLog.Warn("会话索引写入失败：" + ex.Message);
                }
                finally
                {
                    if (locked) ExitIndexMutex();
                }
            }
        }

        /// <summary>index.json 的 mtime + 长度；文件不存在返回 (default, -1)，与「写了 0 字节」区分。</summary>
        private static (DateTime At, long Length) FileStamp(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists
                    ? (info.LastWriteTimeUtc, info.Length)
                    : (default, -1);
            }
            catch
            {
                return (default, -1);
            }
        }

        /// <summary>命名互斥锁；拿到返回 true（必须配 <see cref="ExitIndexMutex"/>）。</summary>
        private static bool EnterIndexMutex()
        {
            if (_indexMutexBroken) return false;
            try
            {
                _indexMutex ??= new Mutex(false, IndexMutexName);
                // 短等拿不到（另一个进程正攥着锁）不再照写：返回 false 时锁内只做
                // 「读-改-写 + 写后核验重试」，校验兜底并发覆盖（F-b746bbf2）。
                return _indexMutex.WaitOne(IndexMutexTimeout);
            }
            catch (AbandonedMutexException)
            {
                return true; // 上个进程没释放就退了，锁现在归我们
            }
            catch (Exception ex)
            {
                // 环境不支持命名锁时退回进程内锁：总比不写强
                _indexMutexBroken = true;
                AppLog.Warn("会话索引的跨进程锁不可用，改用进程内锁：" + ex.Message);
                return false;
            }
        }

        private static void ExitIndexMutex()
        {
            try
            {
                _indexMutex?.ReleaseMutex();
            }
            catch
            {
            }
        }
    }

    /// <summary>chats/index.json 的一行：会话 id → 工作目录（哈希文件名反查用）。</summary>
    public sealed class ChatIndexEntry
    {
        public string Id { get; set; }
        public string Workspace { get; set; }
        public string Title { get; set; }

        /// <summary>标题是用户手动改的：自动总结（会话启动时那次）不再覆盖；旧索引没有这一项 = false。</summary>
        public bool TitleManual { get; set; }

        /// <summary>最后一轮的步数（与界面一致）：会话列表在冷启动时不读 30MB 的对话文件也能显示步数。</summary>
        public int Steps { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>首次登记时间（UTC）。旧索引没有这一项，读出来是 default，调用方退回 UpdatedAt。</summary>
        public DateTime CreatedAt { get; set; }
    }
}
