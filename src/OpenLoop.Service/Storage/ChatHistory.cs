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
        /// <summary>本轮已完成的工具调用数（「工具步」）；旧文件没有该字段（0）。</summary>
        public int Steps { get; set; }

        /// <summary>本轮已开始的模型请求数（「模型步」，与折叠头「第 N 步」同源）；旧文件没有该字段（0）。</summary>
        public int ModelSteps { get; set; }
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

        /// <summary>正文区的图片行（多图网格预览）：随对话落盘，旧文件没有该字段。</summary>
        public List<ChatImageRowEntry> ImageRows { get; set; }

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

        /// <summary>本轮各工具调用次数（评测统计用，§6.6）；旧文件没有该字段。</summary>
        public Dictionary<string, int> ToolCounts { get; set; }

        /// <summary>本轮成本（评测统计用）；旧文件没有该字段。</summary>
        public decimal? Cost { get; set; }

        /// <summary>本轮收尾结果（评测资格判定用，§6.1）；旧文件没有该字段。</summary>
        public string Outcome { get; set; }

        /// <summary>本轮是否弹过审批/确认（§6.1）；旧文件没有该字段。</summary>
        public bool Prompted { get; set; }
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

        /// <summary>到达时这一轮已经开始的模型请求数（null = 不知道，例如旧文件与手动 /compact）：
        /// 界面据此把它插在对应那一步的分段之后，而不是全堆在整轮答复末尾。</summary>
        public int? Step { get; set; }
    }

    /// <summary>正文区的一行图片：路径 + 模型指定的行列（0 = 按可用宽度自动布局）。</summary>
    public sealed class ChatImageRowEntry
    {
        public List<string> Paths { get; set; } = [];

        public int Rows { get; set; }

        public int Cols { get; set; }

        public string Caption { get; set; }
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

        /// <summary>模型步（模型请求数）读回：旧文件没有该字段时按分段步号还原（saved=0 才推）。</summary>
        public static int ModelStepsOf(int saved, IReadOnlyList<ChatPhaseEntry> phases)
        {
            if (saved > 0) return saved;
            int max = 0;
            foreach (var p in phases ?? [])
                if (p?.Step > 0) max = Math.Max(max, p.Step + Math.Max(0, p.StepSpan - 1));
            return max;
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

        /// <summary>
        /// 已折进轮次 Notes 的护栏提示文本（进程内，按文本去重）：护栏提示是「整份 Transcript」里扫出来的，
        /// 上一轮的提示在新一轮里还会被扫到，不去重就会每轮都再挂一遍。
        /// 会话重启后为空——那几轮早落盘了，不会重扫。
        /// </summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> FoldedHints =
            new(StringComparer.Ordinal);

        /// <summary>
        /// 护栏注入的「（系统提示）…」消息（步数/耗时提醒、检查点强制提示等）只进 transcript，
        /// 界面看不到，用户以为从未触发（F-68ad7d3b）。收尾时把本轮这类消息折成宿主提示行
        /// （Kind=host，界面标签「宿主提示」）挂到轮次 Notes：落盘后重开也在。
        /// 提示带到达步号：界面按步把它插在思维链中间，不堆到轮末。
        /// 只折本轮新产生的提示（见 <see cref="FoldedHints"/>）：历史里的旧提示不再重复挂。
        /// </summary>
        public static void AppendSystemHintNotes(List<ChatNoteEntry> notes, IReadOnlyList<AgentSystemHint> hints)
        {
            if (notes == null || hints == null) return;
            foreach (var hint in hints)
            {
                if (string.IsNullOrEmpty(hint?.Text)) continue;
                // 先看本轮已挂的（同一批里重复的提示），再按进程级「已折过」去重（历史轮次扫回来的旧提示）
                if (notes.Any(n => string.Equals(n.Text, hint.Text, StringComparison.Ordinal))) continue;
                if (!FoldedHints.TryAdd(hint.Text, 0)) continue;
                notes.Add(new ChatNoteEntry
                {
                    Text = hint.Text,
                    Kind = "host",
                    Step = hint.Step > 0 ? hint.Step : null
                });
            }
        }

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

        /// <summary>测试临时工作区：位于 <c>&lt;仓库&gt;\.openloop\tmp\temp\</c> 或 %TEMP% 下的 openloop-* 目录。
        /// 单测/探针/协作测试会话（collab、队列合并、会话探针等）都建在这类目录，不是用户的真实工作区；
        /// 它们的登记是测试残留，列表/恢复逻辑一律跳过（F-b974e732）。</summary>
        public static bool IsTempWorkspace(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            string normalized = workspace.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
            if (normalized.Contains("/.openloop/tmp/temp/")) return true;
            // %TEMP%\openloop-*（如 openloop-loop-host-*）：Loop 探针/测试的临时宿主工作区
            string temp = Path.GetTempPath().Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
            if (normalized.Length > temp.Length + 1 && normalized.StartsWith(temp + "/", StringComparison.Ordinal))
            {
                string rest = normalized[(temp.Length + 1)..];
                int slash = rest.IndexOf('/');
                string first = slash < 0 ? rest : rest[..slash];
                return first.StartsWith("openloop-", StringComparison.Ordinal);
            }
            return false;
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

        /// <summary>
        /// 写路径的读：文件不存在返回空表，读/解析失败返回 null。与 <see cref="ReadIndex"/> 分开是因为
        /// 写入口拿空表改一改再写回，会把整份索引覆盖成一条（F-2fc11012 的同型问题：读失败 ≠ 没有）。
        /// </summary>
        private static List<ChatIndexEntry> ReadIndexForWrite(string path)
        {
            try
            {
                if (!File.Exists(path)) return [];
                return JsonSerializer.Deserialize<List<ChatIndexEntry>>(File.ReadAllText(path, Encoding.UTF8), Json)
                       ?? [];
            }
            catch
            {
                return null;
            }
        }

        /// <param name="manual">标题是否由用户手动改的（true=不再自动覆盖）；null = 不动这一位。</param>
        /// <param name="root">索引所在目录；null = 全局索引（Bot 会话传 <see cref="BotRoot"/>）。</param>
        public static void Touch(string workspace, string kind, string title = null, int? steps = null,
            bool? manual = null, string root = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(kind)) return;
            // Loop 会话只登记 loops.json，不进这张 Worker 索引：写进来会被当 Worker 会话列出/恢复
            if (root == null && AgentIdentity.IsLoopSessionId(kind)) return;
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
        /// 显式清理索引：去掉「对话文件已不存在」的幽灵条目（只动 index.json，不碰对话正文）。
        /// 刚登记不久的条目（UpdatedAt/CreatedAt 在 grace 内）不删：登记与首次落盘之间有窗口
        /// （协作会话、分叉/转交），不算幽灵。沿用 Mutate 的跨进程锁与写后核验。
        /// 返回移除条数。
        /// </summary>
        public static int PruneIndex(TimeSpan? grace = null, string root = null)
        {
            try
            {
                var minAge = grace ?? TimeSpan.FromMinutes(10);
                var cutoff = DateTime.UtcNow - minAge;
                bool HasGhost(ChatIndexEntry item)
                    => item != null
                       && !string.IsNullOrWhiteSpace(item.Id)
                       // Loop 会话 id 落进 Worker 索引（旧版 /fork 误写）：不受宽限期保护，一律清掉
                       && ((root == null && AgentIdentity.IsLoopSessionId(item.Id))
                           // 测试/探针临时工作区（.openloop/tmp/temp 或 %TEMP%\openloop-*）的登记：测试跑歪写进真实索引的残留，
                           // 文件即使还在也不是用户会话，不受宽限期保护
                           || IsTempWorkspace(item.Workspace)
                           || (!string.IsNullOrWhiteSpace(item.Workspace)
                               && item.UpdatedAt <= cutoff && item.CreatedAt <= cutoff
                               && !File.Exists(PathFor(item.Workspace, item.Id, root))));
                // 先按快照看一眼：没有幽灵就不进 Mutate，省掉启动时说走就走的整表重写
                if (!Index(root).Any(HasGhost)) return 0;

                int removed = 0;
                Mutate(all =>
                {
                    var kept = new List<ChatIndexEntry>(all.Count);
                    removed = 0;
                    foreach (var item in all)
                    {
                        if (HasGhost(item)) { removed++; continue; }
                        if (item != null) kept.Add(item);
                    }
                    return kept;
                }, root);
                return removed;
            }
            catch
            {
                return 0;
            }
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
                        // 万一写盘失败不能让缓存跟着变脏。读失败（占用/损坏）直接放弃，不拿空表覆盖索引。
                        var current = ReadIndexForWrite(indexPath);
                        if (current == null)
                        {
                            AppLog.Warn($"会话索引读取失败（{indexPath}），放弃本次写入");
                            return;
                        }
                        var all = change(current);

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
                            NotifyHistory(root);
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

        private static void NotifyHistory(string root)
        {
            if (root == null)
            {
                if (Root == null) StateHistory.Notify(StateScope.Global, null, "chats-index");
                return;
            }
            try
            {
                string dir = Path.GetFullPath(root.Trim()).TrimEnd('\\', '/');
                if (string.Equals(Path.GetFileName(dir), "chats", StringComparison.OrdinalIgnoreCase))
                {
                    dir = Path.GetDirectoryName(dir) ?? "";
                    if (string.Equals(Path.GetFileName(dir), ".openloop", StringComparison.OrdinalIgnoreCase))
                        dir = Path.GetDirectoryName(dir) ?? "";
                }
                if (dir.Length > 0) StateHistory.Notify(StateScope.Workspace, dir, "chats-index");
            }
            catch
            {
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

        // ---- 孤儿对话文件清理 ----
        //
        // 对话文件名是 PathFor 的哈希（工作区 + 会话 id），扫目录反查不出来；登记分散在
        // index.json（Worker）、loops.json（Loop 小账本）、lineage.json（衍生关系）。
        // 2026-12-13 的手工脚本用了与 PathFor 不一致的哈希规则，把 359 条登记里的 320 条真实会话
        // 当孤儿删了、无备份（F-38052e15）。所以这里唯一的判据是「用 PathFor 自己算」：
        // 任何登记（含已知工作区 × 已知会话的交叉组合）反查得到的文件名一律受保护，只动剩下那些。

        /// <summary>PathFor 产出的文件名形状：16 位十六进制 + .json。别的名字（索引、衍生关系、任何人手写的）一律不碰。</summary>
        private static readonly System.Text.RegularExpressions.Regex HashFileName =
            new("^[0-9a-f]{16}\\.json$", System.Text.RegularExpressions.RegexOptions.IgnoreCase
                                       | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>与对话文件同目录但不属于任何会话的固定名字。</summary>
        private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "index.json", "lineage.json", "loops.json"
        };

        /// <summary>
        /// 清理的年龄门槛：最近还在写的文件当孤儿删掉最伤（写盘与登记是两步，
        /// 刚写完还没 Touch 的会话在登记里查不到）。默认 30 分钟不动手。
        /// </summary>
        public static TimeSpan PruneGrace { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>
        /// 已知登记 → 受保护的文件名集合（纯函数，不碰磁盘）：每条登记按 <see cref="PathFor"/> 算，
        /// 再加上「已知工作区 × 已知会话」的交叉组合——宁可多保护，不可少保护。
        /// </summary>
        public static HashSet<string> ProtectedFileNames(IEnumerable<(string Workspace, string Kind)> registrations)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (registrations == null) return names;

            var workspaces = new List<string>();
            var kinds = new List<string>();
            foreach (var item in registrations)
            {
                string workspace = item.Workspace?.Trim();
                string kind = item.Kind?.Trim();
                if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(kind)) continue;
                Add(PathFor(workspace, kind));
                workspaces.Add(workspace);
                kinds.Add(kind);
            }

            foreach (var workspace in workspaces)
                foreach (var kind in kinds)
                    Add(PathFor(workspace, kind));

            return names;

            void Add(string path)
            {
                try
                {
                    string name = Path.GetFileName(path);
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                }
                catch
                {
                    // 算不出来的登记不参与保护判断：它也不可能是任何一份对话文件的名字
                }
            }
        }

        /// <summary>
        /// 这份文件是不是孤儿（纯函数）：必须是 <see cref="PathFor"/> 的文件名形状、
        /// 不是固定名字、且不在受保护集合里。
        /// </summary>
        public static bool IsOrphanName(string fileName, IReadOnlySet<string> protectedNames)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            if (ReservedNames.Contains(fileName)) return false;
            if (!HashFileName.IsMatch(fileName)) return false;
            return protectedNames == null || !protectedNames.Contains(fileName);
        }

        /// <summary>
        /// 老化 <c>chats/pruned-backup/</c> 下的备份批次：保留最近 keepBatches 个且不超过 days 天的批次，
        /// 任一条件超出即删（先到为准）。返回删除的批次路径。
        /// </summary>
        public static List<string> AgePrunedBackups(int keepBatches = 3, int days = 30, string root = null, DateTime? nowLocal = null)
        {
            var removed = new List<string>();
            try
            {
                string dir = root ?? Dir;
                string backups = Path.Combine(dir, "pruned-backup");
                if (!Directory.Exists(backups)) return removed;
                DateTime now = nowLocal ?? DateTime.Now;
                var batches = Directory.GetDirectories(backups)
                    .Select(d => new { Path = d, Name = Path.GetFileName(d) })
                    .OrderByDescending(b => b.Name, StringComparer.Ordinal)
                    .ToList();
                for (int i = 0; i < batches.Count; i++)
                {
                    var batch = batches[i];
                    DateTime at = DateTime.TryParseExact(batch.Name, "yyyyMMdd-HHmmss", null,
                        System.Globalization.DateTimeStyles.AssumeLocal, out DateTime parsed)
                        ? parsed
                        : Directory.GetLastWriteTime(batch.Path);
                    bool withinCount = i < Math.Max(0, keepBatches);
                    bool withinDays = (now - at) <= TimeSpan.FromDays(Math.Max(0, days));
                    if (withinCount && withinDays) continue;
                    try
                    {
                        Directory.Delete(batch.Path, recursive: true);
                        removed.Add(batch.Path);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn($"老化会话备份批次失败（{batch.Path}）：{ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("老化会话备份批次失败：" + ex.Message);
            }
            return removed;
        }

        /// <summary>
        /// 清理孤儿对话文件：<paramref name="dryRun"/>（默认）只列清单、不写盘不建目录；
        /// 真正删除时把文件移到备份目录（默认 <c>&lt;chats&gt;/pruned-backup/&lt;时间戳&gt;</c>）并同步清掉
        /// 指向它们的索引登记。登记仍在的会话一律不删。
        /// <paramref name="registrations"/> 为 null 时自动收集 index.json + lineage.json + Loop 小账本。
        /// </summary>
        public static ChatPruneResult PruneOrphans(bool dryRun = true, string root = null,
            IEnumerable<(string Workspace, string Kind)> registrations = null, string backupDir = null,
            TimeSpan? grace = null)
        {
            string dir = root ?? Dir;
            var result = new ChatPruneResult { DryRun = dryRun, Root = dir };
            try
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return result;

                var protectedNames = ProtectedFileNames(registrations ?? CollectRegistrations(root));
                var cutoff = DateTime.UtcNow - (grace ?? PruneGrace);
                var orphans = new List<ChatOrphanFile>();
                var recent = new List<string>();
                foreach (var path in Directory.GetFiles(dir, "*.json"))
                {
                    string name = Path.GetFileName(path);
                    if (!IsOrphanName(name, protectedNames)) continue;
                    FileInfo info;
                    try
                    {
                        info = new FileInfo(path);
                        if (!info.Exists) continue;
                    }
                    catch
                    {
                        continue;
                    }

                    // 刚写过的先放过：可能还没登记，下一轮再看
                    if (info.LastWriteTimeUtc > cutoff)
                    {
                        recent.Add(path);
                        continue;
                    }
                    orphans.Add(new ChatOrphanFile
                    {
                        Path = path,
                        Name = name,
                        Bytes = info.Length,
                        ModifiedAt = info.LastWriteTimeUtc
                    });
                }

                result.Orphans = orphans;
                result.Recent = recent;
                result.Bytes = orphans.Sum(o => o.Bytes);
                if (dryRun || orphans.Count == 0) return result;

                string backup = backupDir ?? Path.Combine(dir, "pruned-backup",
                    DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                var deleted = new List<string>();
                var backedUp = new List<string>();
                var failed = new List<string>();
                lock (WriteGate)
                {
                    Directory.CreateDirectory(backup);
                    foreach (var orphan in orphans)
                    {
                        try
                        {
                            string target = Path.Combine(backup, orphan.Name);
                            File.Move(orphan.Path, target, true);
                            InvalidateReadCache(orphan.Path);
                            lock (ExistsGate) ExistsCache.Remove(orphan.Path);
                            deleted.Add(orphan.Path);
                            backedUp.Add(target);
                        }
                        catch (Exception ex)
                        {
                            failed.Add(orphan.Path + "：" + ex.Message);
                            AppLog.Warn($"清理孤儿对话文件失败（{orphan.Path}）：{ex.Message}");
                        }
                    }
                }

                result.Deleted = deleted;
                result.BackedUp = backedUp;
                result.Failed = failed;
                result.BackupDir = deleted.Count > 0 ? backup : null;
                result.RegistrationsDropped = DropIndexEntriesFor(deleted, root);
                if (deleted.Count > 0)
                    AppLog.Info($"清理孤儿对话文件：{deleted.Count} 份，备份到 {backup}");
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                AppLog.Warn("清理孤儿对话文件失败：" + ex.Message);
            }
            return result;
        }

        /// <summary>自动收集登记：索引 + 衍生关系 + Loop 小账本（读不到的那部分只少保护、不误删）。</summary>
        private static List<(string Workspace, string Kind)> CollectRegistrations(string root)
        {
            var list = new List<(string Workspace, string Kind)>();
            foreach (var entry in Index(root))
                if (entry != null) list.Add((entry.Workspace, entry.Id));
            foreach (var link in SessionLineage.All())
                if (link != null) list.Add((link.Workspace, link.Id));
            try
            {
                foreach (var item in Loop.LoopSessionHost.LoopLedgerList())
                    list.Add((item.Workspace, item.Id));
            }
            catch (Exception ex)
            {
                // 小账本读不出来时 Loop 会话的登记就缺一块：这次清理会因此更保守（宁可漏删）
                AppLog.Warn("读取 Loop 会话小账本失败（孤儿清理会更保守）：" + ex.Message);
            }
            return list;
        }

        /// <summary>删完文件后把指向它们的索引登记一并去掉（受保护规则下正常为 0，兜住调用方只传了部分登记的情况）。</summary>
        private static int DropIndexEntriesFor(IReadOnlyCollection<string> deletedPaths, string root)
        {
            if (deletedPaths == null || deletedPaths.Count == 0) return 0;
            var names = deletedPaths.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int dropped = 0;
            Mutate(all =>
            {
                var kept = all.Where(e => !names.Contains(FileNameOf(e?.Workspace, e?.Id, root))).ToList();
                dropped = all.Count - kept.Count;
                return dropped == 0 ? all : kept;
            }, root);
            return dropped;
        }

        private static string FileNameOf(string workspace, string kind, string root)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(kind)) return null;
            try
            {
                return Path.GetFileName(PathFor(workspace, kind, root));
            }
            catch
            {
                return null;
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

        /// <summary>评测会话标记（§6.5）：B 面评测会话带它，资格检查直接排除，不靠标题判断。</summary>
        public string EvalRole { get; set; }
        public string EvalCaseId { get; set; }
    }

    /// <summary>一份被判成孤儿的对话文件。</summary>
    public sealed class ChatOrphanFile
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public long Bytes { get; set; }
        public DateTime ModifiedAt { get; set; }
    }

    /// <summary>
    /// <see cref="ChatHistory.PruneOrphans"/> 的结果：dry-run 时只填 <see cref="Orphans"/>
    /// （清单要能原样打印给人核对：文件名、大小、最后写入时间）。
    /// </summary>
    public sealed class ChatPruneResult
    {
        public string Root { get; set; }

        /// <summary>true = 只列清单，磁盘一个字节都没动。</summary>
        public bool DryRun { get; set; }

        /// <summary>判定为孤儿、本次（将要）清理的文件。</summary>
        public IReadOnlyList<ChatOrphanFile> Orphans { get; set; } = [];

        /// <summary>受保护规则放过、但最近还在写（未过宽限）的文件：不算孤儿，下一轮再看。</summary>
        public IReadOnlyList<string> Recent { get; set; } = [];

        public int Count => Orphans.Count;
        public long Bytes { get; set; }

        public IReadOnlyList<string> Deleted { get; set; } = [];
        public IReadOnlyList<string> BackedUp { get; set; } = [];
        public IReadOnlyList<string> Failed { get; set; } = [];
        public string BackupDir { get; set; }

        /// <summary>顺带清掉的索引登记条数（正常情况下是 0：登记还在的会话不会被判成孤儿）。</summary>
        public int RegistrationsDropped { get; set; }

        public string Error { get; set; }

        public override string ToString()
            => $"{(DryRun ? "dry-run" : "pruned")} root={Root} orphans={Orphans.Count} bytes={Bytes}"
               + (DryRun ? "" : $" deleted={Deleted.Count} backup={BackupDir ?? "-"} dropped={RegistrationsDropped}")
               + (string.IsNullOrEmpty(Error) ? "" : " error=" + Error);
    }
}
