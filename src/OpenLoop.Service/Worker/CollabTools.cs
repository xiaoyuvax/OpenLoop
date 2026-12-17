using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 发起方（Initiator）要派给协作会话的一段活。Prompt 是协作会话自己看到的任务正文；
    /// Context 是主控按需设计的上下文摘要（为空则协作会话从零开始，不继承发起方的对话历史）。
    /// </summary>
    public sealed class CollabTask
    {
        public string Title { get; set; } = "";
        public string Prompt { get; set; } = "";
        public string Context { get; set; } = "";
    }

    /// <summary>
    /// 协作能力对工具的投影：由 <see cref="WorkerSessionHost"/> 实现（它才拥有会话与队列），
    /// 工具本身不碰会话表，只把模型的话翻成调用。发起方的工作区由宿主按会话 id 解析，
    /// 工具不需要自己拼路径。
    /// </summary>
    public interface ICollabHost
    {
        /// <summary>按任务清单启动若干协作会话（同工作区、平级，不是本会话的子 agent）；返回一行一行的启动结果。</summary>
        string StartCollab(string initiatorId, IReadOnlyList<CollabTask> tasks);

        /// <summary>登记监测：之后按设置里的轮询间隔把各会话状态作为仿用户输入插进发起方的队列。</summary>
        /// <param name="resume">省略 sessions 时从落盘的协作衍生关系恢复上批会话（会话重启、监测循环丢失后用）。</param>
        string MonitorCollab(string initiatorId, IReadOnlyList<string> sessionIds, bool resume = false);

        /// <summary>读某个会话的轮次（含当前状态）；不给 id 时列发起方工作区的会话。</summary>
        string ReadSession(string initiatorId, string sessionId, int offset, int step, int count, int steps, string query);
    }

    /// <summary>发起方会话查协作会话当前状态的一行摘要：状态、步数、最近一步、结束原因。</summary>
    public static class CollabStatus
    {
        /// <summary>状态词：界面与汇报共用同一套说法。</summary>
        public static string StateText(string state) => state switch
        {
            WorkerSessionHost.Running => "运行中",
            WorkerSessionHost.Done => "已正常结束",
            WorkerSessionHost.Interrupted => "已停止/异常结束",
            _ => "空闲（尚未开跑）"
        };

        public static string Line(WorkerSessionSnapshot snapshot)
        {
            if (snapshot == null) return "（会话已不存在）";

            string state = StateText(snapshot.State);

            string text = $"- {snapshot.Id} {state} · {snapshot.Steps} 步";
            if (snapshot.Cost is { } cost) text += $" · 成本 {cost:0.0000}";
            if (!string.IsNullOrWhiteSpace(snapshot.Outcome)) text += $" · outcome={snapshot.Outcome}";

            var last = snapshot.Turns?.LastOrDefault();
            if (snapshot.State == WorkerSessionHost.Running)
            {
                string doing = !string.IsNullOrWhiteSpace(last?.Status) ? last.Status
                    : !string.IsNullOrWhiteSpace(last?.ToolLines) ? LastLine(last.ToolLines)
                    : "";
                // 进行中的工具行带 ">> " 前缀（界面上是未收尾标记），汇报里是噪声
                doing = doing.Trim().TrimStart('>').Trim();
                if (doing.Length > 0) text += " · 正在：" + Clip(doing, 160);
            }
            else if (last != null)
            {
                // 失败轮的正文就是接口报错，别只报一句「异常结束」
                string tail = last.Failed && !string.IsNullOrWhiteSpace(last.Assistant)
                    ? "错误：" + Clip(last.Assistant, 240)
                    : "结尾：" + Clip(LastNonEmpty(last.Assistant, last.ToolLines), 200);
                text += " · " + tail;
            }
            return text;
        }

        /// <summary>
        /// 状态签名：状态 + 轮数 + 步数都变了才算「有新进展」，避免每轮轮询都往队列里塞同一条。
        /// 不用 Revision：流式增量会一直改它，等于每个轮询周期都汇报一次。
        /// </summary>
        public static string Signature(IEnumerable<WorkerSessionSnapshot> snapshots)
            => string.Join("|", (snapshots ?? []).Select(s =>
                s == null ? "-" : $"{s.Id}:{s.State}:{s.Turns?.Count ?? 0}:{s.Steps}"));

        /// <summary>
        /// 监测里该报的步数：会话的 Steps 只在轮次收尾时写回，正在跑的这一轮按 turn.Steps 算，
        /// 否则一轮跑几十步签名都不变，汇报就再也不出现了（F-协作轮询失效）。
        /// </summary>
        public static int EffectiveSteps(int sessionSteps, int turnSteps)
            => Math.Max(sessionSteps, turnSteps);

        private static string LastLine(string text)
        {
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? "" : lines[^1].Trim();
        }

        private static string LastNonEmpty(string first, string second)
            => !string.IsNullOrWhiteSpace(first) ? first : second ?? "";

        internal static string Clip(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
    }

    /// <summary>
    /// 一段协作关系：谁发起的、盯哪几个会话、上一次汇报到哪。
    /// 落在 %APPDATA%\OpenLoop\chats\collab\&lt;工作区 hash&gt;\&lt;发起方 id&gt;.json，
    /// 发起方会话重建（探活接管）后监测还能接着跑；单独子目录，不会混进会话索引。
    /// </summary>
    public sealed class CollabWatch
    {
        public string Initiator { get; set; } = "";
        public string Workspace { get; set; } = "";
        public List<string> Sessions { get; set; } = [];

        /// <summary>上一次汇报过的状态签名；没变就不插消息，免得队列被刷满。</summary>
        public string Signature { get; set; } = "";

        public DateTime StartedAt { get; set; } = DateTime.UtcNow;

        /// <summary>由 CollabMonitor(resume=true) 接手的监测：收工时保留 sidecar，供下次会话重建或额度恢复后再接。</summary>
        public bool Resumed { get; set; }

        /// <summary>
        /// 正在跑的协作监测在侧栏「后台」页的投影。内部工具有任务显示、没有进程/日志，
        /// 界面据此标「协作监测」且不提供「强制结束」。监测循环结束即不再进快照，条目自动消失。
        /// </summary>
        public BackgroundTaskView BackgroundView() => new()
        {
            Label = "协作监测",
            StartedAtMs = new DateTimeOffset(StartedAt.Kind == DateTimeKind.Utc ? StartedAt : StartedAt.ToUniversalTime()).ToUnixTimeMilliseconds(),
            Internal = true
        };
    }

    public static class CollabSidecar
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static void Save(CollabWatch watch)
        {
            if (watch == null || string.IsNullOrWhiteSpace(watch.Initiator)) return;
            try
            {
                string path = PathFor(watch.Workspace, watch.Initiator);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(watch, Json), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存协作监测状态失败：" + ex.Message);
            }
        }

        public static void Delete(string workspace, string initiatorId)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return;
            try
            {
                string path = PathFor(workspace, initiatorId);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 删不掉就先留着，下次被覆盖
            }
        }

        public static CollabWatch Load(string workspace, string initiatorId)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return null;
            try
            {
                string path = PathFor(workspace, initiatorId);
                if (!File.Exists(path)) return null;
                return Sanitize(JsonSerializer.Deserialize<CollabWatch>(File.ReadAllText(path, Encoding.UTF8), Json));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 读回来的清单先摊平：早期版本把整段数组文本当成一个 id 存进 sidecar，
        /// 监测首轮把假 id 判成「会话已不存在」，于是明明还在跑却报全部结束并收工。
        /// </summary>
        private static CollabWatch Sanitize(CollabWatch watch)
        {
            if (watch?.Sessions == null) return watch;
            watch.Sessions = CollabIds.Flatten(watch.Sessions);
            return watch;
        }

        /// <summary>列出某个工作区的全部协作关系（探活接管用）。</summary>
        public static IReadOnlyList<CollabWatch> List(string workspace)
        {
            var list = new List<CollabWatch>();
            try
            {
                string dir = DirFor(workspace);
                if (!Directory.Exists(dir)) return list;
                foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
                {
                    try
                    {
                        var watch = Sanitize(JsonSerializer.Deserialize<CollabWatch>(File.ReadAllText(file, Encoding.UTF8), Json));
                        if (watch != null && !string.IsNullOrWhiteSpace(watch.Initiator)) list.Add(watch);
                    }
                    catch
                    {
                        // 单个文件坏掉不影响其它协作
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取协作监测状态失败：" + ex.Message);
            }
            return list;
        }

        /// <summary>工作区的协作目录：借 ChatHistory 的工作区 hash 分目录，与对话文件同一棵树。</summary>
        private static string DirFor(string workspace)
            => string.IsNullOrWhiteSpace(workspace)
                ? Path.Combine(ChatHistory.Dir, "collab")
                : Path.Combine(ChatHistory.Dir, "collab",
                    Path.GetFileNameWithoutExtension(ChatHistory.PathFor(workspace, "collab")));

        private static string PathFor(string workspace, string initiatorId)
            => Path.Combine(DirFor(workspace), Safe(initiatorId) + ".json");

        /// <summary>id 进文件名：只留字母数字与短横，其余压成下划线。</summary>
        private static string Safe(string id)
        {
            var sb = new StringBuilder();
            foreach (char c in id ?? "")
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.Length == 0 ? "unknown" : sb.ToString();
        }
    }

    public static class CollabTools
    {
        /// <summary>
        /// 没有发起方会话（会话 id 为空）时不提供协作工具：脱离会话的协作没有监测对象。
        /// 宿主自己已有 ReadSession（Loop 的会话读取工具）时传 includeReadSession=false，避免同名工具出现两次。
        /// </summary>
        public static IEnumerable<ITool> For(ICollabHost host, string initiatorId, bool includeReadSession = true)
        {
            if (host == null || string.IsNullOrWhiteSpace(initiatorId)) return [];
            var tools = new List<ITool> { new CollabStartTool(host, initiatorId), new CollabMonitorTool(host, initiatorId) };
            if (includeReadSession) tools.Add(new CollabReadTool(host, initiatorId));
            return tools;
        }

        /// <summary>
        /// 只给会话查阅工具（不含启动/监测）：@ 引用同工作区会话时模型要靠它按轮查，
        /// 与协作开关无关——关掉协作也照样能查。
        /// </summary>
        public static IEnumerable<ITool> Read(ICollabHost host, string initiatorId)
            => host == null || string.IsNullOrWhiteSpace(initiatorId)
                ? []
                : [new CollabReadTool(host, initiatorId)];

        /// <summary>
        /// 协作会话的固定约定（Worker / I 进程内 Loop / 壳内 Loop 三处宿主共用）：
        /// 告知主控身份、互查历史与留言的方式、范围冲突的协商顺序。
        /// </summary>
        public static string Brief(string initiatorBoardId)
        {
            var sb = new StringBuilder();
            sb.AppendLine("## 协作约定（宿主自动注入，不是你被交代的任务）");
            sb.AppendLine($"- 你是主控会话 {initiatorBoardId} 分解出的协作会话之一（同工作区、平级），只做下面「你要做的」这一段，不要替别的会话动手。");
            sb.AppendLine("- 你的状态消息由宿主自动维护（工作区、标题、每轮开始与结果），不用自己广播；同工作区的其他会话用 ReadSession（不带 session 参数）列出、用 ReadSession(session=\"<id 或标题>\") 读它们的轮次，用 Puppet(target=\"self\", action=\"chat\") 看留言、Puppet(target=\"self\", action=\"book\") 看谁在跑。");
            sb.AppendLine("- 只改自己范围内的文件；发现必须改别人范围（同一文件/同一函数/同一配置）时先私信该会话协商（say 带 to），达不成一致报主控裁决，不要两边同时改。");
            sb.AppendLine($"- 完成、阻塞或范围变化，私信主控：Puppet(target=\"self\", action=\"say\", text=\"…\", to=\"{initiatorBoardId}\")。");
            sb.AppendLine();
            return sb.ToString();
        }
    }

    /// <summary>分解任务后启动多个同工作区的协作会话。</summary>
    public sealed class CollabStartTool : ITool
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        private readonly ICollabHost _host;
        private readonly string _initiatorId;

        public CollabStartTool(ICollabHost host, string initiatorId)
        {
            _host = host;
            _initiatorId = initiatorId;
        }

        public string Name => "CollabStart";
        public string Description =>
            "把一个任务分解成互相独立的分工，各开一个同工作区的协作会话（平级会话，不是子 agent）。" +
            "按文件/模块分组：会改同一文件（或同一函数、同一配置项）的条目放同一组，各组负责的文件/目录写进 prompt。" +
            "协作会话默认带上你已完成的对话（同模型才复用前缀缓存），也可以用 context 另给一份背景。" +
            "协作会话沿用你的模型与强度；你自己不再执行任务，只做分解、监测与协调；启动后调用 CollabMonitor 交出会话 id 开始监测。";
        public string ParamsSchema =>
            "tasks: array（必需；每项 {title?: string, prompt: string 该会话要独立完成的活, " +
            "context?: string 你替它准备的上下文（不给=它从零开始）}）";
        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            if (!args.Raw.TryGetValue("tasks", out var raw) || raw == null)
                return Task.FromResult(AgentToolResult.Failure(Usage));

            var tasks = new List<CollabTask>();
            try
            {
                tasks = ParseTasks(raw);
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("tasks 解析失败：" + ex.Message + "\n" + Usage));
            }

            if (tasks.Count == 0)
                return Task.FromResult(AgentToolResult.Failure("tasks 里没有有效任务（每项至少要有 prompt）。\n" + Usage));

            // 一次起太多会话会同时烧掉多份额度：超出上限就截断，并在结果里说清楚
            string note = "";
            if (tasks.Count > MaxTasks)
            {
                note = $"（一次最多起 {MaxTasks} 个协作会话，已忽略后面 {tasks.Count - MaxTasks} 项；剩下的请下一批再起）\n";
                tasks = tasks.Take(MaxTasks).ToList();
            }

            try
            {
                return Task.FromResult(AgentToolResult.Success(note + _host.StartCollab(_initiatorId, tasks)));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("启动协作会话失败：" + ex.Message));
            }
        }

        private const string Usage = "tasks 应为数组，每项 {title?, prompt, context?}；也可以只传一个对象或一段任务文本。";

        /// <summary>
        /// tasks 的形状容错：数组（首选）、双编码的 JSON 字符串（模型/网关把参数再序列化一层）、
        /// 单个对象、纯文本（当一段任务）都收——此前只认 JsonElement 数组，
        /// 其他形状一律报「必须是数组」，把正确的调用冤枉成参数错误（实测本会话 CollabStart 连续被拒）。
        /// </summary>
        private static List<CollabTask> ParseTasks(object raw)
        {
            switch (raw)
            {
                case JsonElement { ValueKind: JsonValueKind.Array } je:
                    return FromArray(je);
                case JsonElement { ValueKind: JsonValueKind.String } je:
                    return FromText(je.GetString());
                case JsonElement { ValueKind: JsonValueKind.Object } je:
                    return FromObject(je);
                case JsonElement:
                    return [];
                case string s:
                    return FromText(s);
                case IEnumerable<object> items:
                {
                    var list = new List<CollabTask>();
                    foreach (object item in items)
                    {
                        var t = Item(item);
                        if (t != null) list.Add(t);
                    }
                    return list;
                }
                default:
                    return FromText(raw?.ToString());
            }
        }

        private static List<CollabTask> FromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return [];
            text = text.Trim();
            try
            {
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.ValueKind switch
                {
                    JsonValueKind.Array => FromArray(doc.RootElement),
                    JsonValueKind.Object => FromObject(doc.RootElement),
                    _ => []
                };
            }
            catch (JsonException)
            {
                // 不是 JSON：当一段任务正文（数组项允许纯字符串，同一口径）
                var prompt = text.Trim();
                return [new CollabTask { Title = CollabStatus.Clip(prompt, 40), Prompt = prompt }];
            }
        }

        private static List<CollabTask> FromArray(JsonElement array)
        {
            var tasks = new List<CollabTask>();
            foreach (var item in array.EnumerateArray())
            {
                CollabTask task = item.ValueKind switch
                {
                    JsonValueKind.Object => Flatten(item),
                    JsonValueKind.String => string.IsNullOrWhiteSpace(item.GetString())
                        ? null
                        : new CollabTask { Prompt = item.GetString(), Title = CollabStatus.Clip(item.GetString(), 40) },
                    _ => null
                };
                if (task != null) tasks.Add(task);
            }
            return tasks;
        }

        private static CollabTask Item(object item) => item switch
        {
            null => null,
            JsonElement je => Item(je),
            string s => FromText(s).FirstOrDefault(),
            CollabTask t => t,
            _ => FromText(item.ToString()).FirstOrDefault()
        };

        private static CollabTask Item(JsonElement je) => je.ValueKind switch
        {
            JsonValueKind.Object => Flatten(je),
            JsonValueKind.String => string.IsNullOrWhiteSpace(je.GetString())
                ? null
                : new CollabTask { Prompt = je.GetString(), Title = CollabStatus.Clip(je.GetString(), 40) },
            _ => null
        };

        /// <summary>单个对象：可能本身就是任务，也可能带着 tasks 键（模型把参数整包塞进来）——摊平再收。</summary>
        private static List<CollabTask> FromObject(JsonElement obj)
        {
            if (obj.TryGetProperty("tasks", out var inner))
                return inner.ValueKind switch
                {
                    JsonValueKind.Array => FromArray(inner),
                    JsonValueKind.String => FromText(inner.GetString()),
                    JsonValueKind.Object => FromObject(inner),
                    _ => []
                };
            var task = Flatten(obj);
            return task == null ? [] : [task];
        }

        /// <summary>对象 → 任务：title/prompt/context 兼容 snake_case 与缺省；空对象返回 null。</summary>
        private static CollabTask Flatten(JsonElement obj)
        {
            string title = null, prompt = null, context = null;
            foreach (var p in obj.EnumerateObject())
            {
                switch (p.Name.ToLowerInvariant())
                {
                    case "title" when p.Value.ValueKind == JsonValueKind.String:
                        title = p.Value.GetString(); break;
                    case "prompt" or "task" or "job" when p.Value.ValueKind == JsonValueKind.String:
                        prompt = p.Value.GetString(); break;
                    case "context" or "background" when p.Value.ValueKind == JsonValueKind.String:
                        context = p.Value.GetString(); break;
                }
            }
            if (string.IsNullOrWhiteSpace(prompt)) return null;
            return new CollabTask
            {
                Title = string.IsNullOrWhiteSpace(title) ? CollabStatus.Clip(prompt, 40) : title,
                Prompt = prompt,
                Context = context
            };
        }

        /// <summary>单次启动的协作会话上限：并发额度是有限的，模型给的清单可能很长。</summary>
        private const int MaxTasks = 8;
    }

    /// <summary>把协作会话交给后台监测：状态按轮询间隔作为仿用户消息插进发起方的队列。</summary>
    public sealed class CollabMonitorTool : ITool
    {
        private readonly ICollabHost _host;
        private readonly string _initiatorId;

        public CollabMonitorTool(ICollabHost host, string initiatorId)
        {
            _host = host;
            _initiatorId = initiatorId;
        }

        public string Name => "CollabMonitor";
        public string Description =>
            "开始监测协作会话：之后每隔一段时间，各会话的状态会作为一条仿用户消息进入你的输入队列，由你处理。" +
            "会话全部正常结束或不可恢复地异常中止后监测自动停止。省略 sessions 表示盯本会话启动的全部协作会话；" +
            "上批协作因模型故障中断、监测循环已丢失时传 resume=true，从落盘的协作关系恢复原会话 id 再盯（需会话还没删）。";
        public string ParamsSchema =>
            "sessions: string 或 string[] 可选（要监测的会话 id；省略=本会话启动的全部协作会话）; " +
            "resume: bool 可选（默认 false；true=没有 sessions 时从落盘的协作关系恢复上批会话，会话重启/循环丢失后用）";
        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            try
            {
                return Task.FromResult(AgentToolResult.Success(
                    _host.MonitorCollab(_initiatorId, SessionsOf(args), args.Bool("resume", false))));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("开始监测失败：" + ex.Message));
            }
        }

        /// <summary>
        /// sessions 的形状容错：数组（首选）、双编码的 JSON 字符串（模型把数组整体写成字符串，
        /// 实测侧车里存成单个元素「["I-xxx", …]」）、单个 id、带 sessions 键的对象都收。
        /// 此前直接用 ToolArgs.StrList，双编码的数组会被当成一个假 id，监测首轮就报「会话已不存在」并收工。
        /// </summary>
        internal static List<string> SessionsOf(ToolArgs args)
        {
            if (!args.Raw.TryGetValue("sessions", out var raw) || raw == null) return [];
            var ids = new List<string>();
            switch (raw)
            {
                case JsonElement { ValueKind: JsonValueKind.Array } je:
                    foreach (var item in je.EnumerateArray())
                    {
                        string text = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                        CollabIds.Add(ids, text);
                    }
                    break;
                case JsonElement { ValueKind: JsonValueKind.Object } je when je.TryGetProperty("sessions", out var inner):
                    CollabIds.Add(ids, inner.ValueKind == JsonValueKind.String ? inner.GetString() : inner.ToString());
                    break;
                case JsonElement { ValueKind: JsonValueKind.String } je:
                    CollabIds.Add(ids, je.GetString());
                    break;
                case string s:
                    CollabIds.Add(ids, s);
                    break;
                case IEnumerable<object> items:
                    foreach (object item in items) CollabIds.Add(ids, item?.ToString());
                    break;
                case not null:
                    CollabIds.Add(ids, raw.ToString());
                    break;
            }
            return CollabIds.Flatten(ids);
        }
    }

    /// <summary>
    /// 协作会话 id 的形状容错：一段文本可能是 id，也可能是一整段 JSON 数组文本
    /// （模型把数组整体写成字符串，早期版本把它当成单个假 id 存进了 sidecar）。
    /// </summary>
    public static class CollabIds
    {
        /// <summary>摊平并去重（保持顺序）。</summary>
        public static List<string> Flatten(IEnumerable<string> raw)
        {
            var ids = new List<string>();
            foreach (string text in raw ?? []) Add(ids, text);
            return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>能解析成 JSON 数组就摊开，否则当一个 id。</summary>
        public static void Add(List<string> ids, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            string trimmed = text.Trim();
            if (trimmed.StartsWith('['))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in doc.RootElement.EnumerateArray())
                            Add(ids, item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString());
                        return;
                    }
                }
                catch (JsonException)
                {
                    // 不是合法 JSON 数组：按普通 id 处理
                }
            }
            ids.Add(trimmed);
        }
    }

    /// <summary>协作场景下给发起方读别的会话（现在 Worker 默认拿不到）：按轮返回，并带上当前状态与错误信息。</summary>
    public sealed class CollabReadTool : ITool
    {
        private readonly ICollabHost _host;
        private readonly string _initiatorId;

        public CollabReadTool(ICollabHost host, string initiatorId)
        {
            _host = host;
            _initiatorId = initiatorId;
        }

        public string Name => "ReadSession";
        public string Description =>
            "查阅本工作区的会话：不给 session 时列出会话（id、标题、状态、轮数）；给了就按轮返回用户输入、工具步骤与回复。" +
            "Worker 会话（跑在 A，例如 /complain 的来源会话）与 Loop 会话都能查，Worker 侧优先读 A 内存里的实时轮次，A 不在线退回对话文件。" +
            "本会话自己的轮次也能读（session 给本会话 id、标题，或直接写 \"self\"）：上下文被压缩丢掉（历史里出现「较早的对话已省略」）时用它读回原任务、已做的改动与未完成事项，不要用 git 历史猜任务。" +
            "用 offset/count 定位轮次，step/steps 定位每轮的工具步骤（精确到步），query 做全文检索（用户/工具/回复）并告知命中轮数与处数；query 以 re: 开头按 .NET 正则匹配，默认 literal 子串。" +
            "输出超过单次上限时会被收编到 .openloop/tmp/cache/ 并在返回里给路径：需要全文就用 ReadFile 按该路径 offset 续读（与 WebFetch 同一套机制），不要用 shell 解析 chats/*.json。";
        public string ParamsSchema =>
            "session: string 可选（会话 id、id 前缀或标题；写 self 读本会话；省略=列清单）; " +
            "offset: number 可选（从第几轮开始，1 起；省略=最近的 count 轮；有 query 时按命中条目计）; " +
            "step: number 可选（每轮从第几步工具行开始，1 起，默认 1）; " +
            "count: number 可选（最多轮数，默认 6，上限 50）; " +
            "steps: number 可选（每轮最多几条工具步骤，默认 10，-1=全部）; " +
            "query: string 可选（全文检索用户/工具/回复，告知命中轮数与处数；以 re: 开头按 .NET 正则匹配，默认 literal 子串）";
        public bool IsReadOnly => true;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            try
            {
                string text = _host.ReadSession(_initiatorId, args.Str("session"),
                    args.Int("offset", 0), args.Int("step", 1), args.Int("count", 0),
                    args.Int("steps", SessionQuery.DefaultSteps), args.Str("query"));
                // 不在这里截断：宿主会把大输出收编到 .openloop/tmp/cache/ 并回填提示，
                // 需要全文时按回填的缓存路径用 ReadFile offset 续读（与 WebFetch 同一套机制）。
                return Task.FromResult(AgentToolResult.Success(text ?? ""));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("读取会话失败：" + ex.Message));
            }
        }
    }
}
