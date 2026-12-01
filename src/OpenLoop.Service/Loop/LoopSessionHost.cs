using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Media;
using OpenLoop.Service.Models;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Loop
{
    /// <summary>Loop 会话的一轮。字段与 <see cref="WorkerSessionHost"/> 的 WorkerTurn 同一套，界面共用同一渲染口径。</summary>
    public sealed class LoopTurn
    {
        public string User { get; set; } = "";
        public string Assistant { get; set; } = "";
        public string Reasoning { get; set; } = "";
        public string ToolLines { get; set; } = "";

        /// <summary>思维片段与工具调用按发生顺序穿插后的文本；旧记录为空，界面回退到两段式。</summary>
        public string Timeline { get; set; } = "";

        /// <summary>采集中的顺序块，只在本进程内用，投影出去的是 <see cref="Timeline"/>。</summary>
        internal RunTimeline TimelineRun { get; set; }

        /// <summary>分段投影：正文出现前的思维/工具一段，正文之后又出现思维另起一段（空 = 旧行为）。</summary>
        public List<LoopPhase> Phases { get; set; } = [];
        public int Steps { get; set; }
        public long Ms { get; set; }
        public bool Streaming { get; set; }
        public bool Failed { get; set; }

        /// <summary>这一轮实际调用的模型与强度（开轮时从会话抄下来）：中途改模型只影响下一轮，
        /// 详情页靠它显示正在跑的那一轮真正在用的参数。</summary>
        public string Model { get; set; } = "";
        public string Effort { get; set; } = "";

        /// <summary>这一轮开始时的上下文窗口（与 Model 同源）。</summary>
        public int ContextLimit { get; set; }

        /// <summary>即时状态（例如「等待审批：shell …」）：运行中显示在对话尾部，结束时清空。</summary>
        public string Status { get; set; } = "";

        /// <summary>这一轮开始前的 git 快照 id，界面「撤回对话」用它恢复文件。</summary>
        public string Checkpoint { get; set; }

        /// <summary>模型结束原因（content_filter 等），界面据此解释空回复。</summary>
        public string FinishReason { get; set; }

        /// <summary>agent 自动插入的协作提示：界面折叠成一行标题、淡黄底，与用户敲的区分。</summary>
        public bool Notice { get; set; }

        /// <summary>自动提示的来源：collab（协作）/ mention（私信）/ puppet（Puppet 动作）。</summary>
        public string NoticeKind { get; set; } = string.Empty;

        /// <summary>被排队里的「立即」消息顶替（不是用户停止）：正文为空时不补占位说明。</summary>
        public bool Superseded { get; set; }

        /// <summary>这一轮运行期间插进来的宿主消息（后台回调 / 同伴播报）：界面按宿主提示折成一行，
        /// 不占轮次、也不进模型上下文（模型侧已经按 transcript 的 user 消息收到）。</summary>
        public List<ChatNoteEntry> Notes { get; set; } = [];

        /// <summary>这一轮结束时的完整消息（含工具调用/结果），用于下一轮的上下文。</summary>
        public List<LlmMessage> Transcript { get; set; }
    }

    /// <summary>一轮里的一段：（本段思维与工具过程，本段正文）。</summary>
    public sealed class LoopPhase
    {
        public string Thinking { get; set; }
        public string Answer { get; set; }
    }

    /// <summary>等待界面应答的审批/确认。答案经 /api/loop/sessions/{id}/approval 回来。</summary>
    public sealed class LoopPromptView
    {
        public string Id { get; set; }
        public string Kind { get; set; }
        public string Category { get; set; }
        public string Text { get; set; }
        public string Tool { get; set; }
        public string Detail { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>给界面/总线用的只读投影，形状对齐 WorkerSessionSnapshot。</summary>
    public sealed class LoopSessionSnapshot
    {
        public string Id { get; set; }
        public string Workspace { get; set; }
        public string Model { get; set; }
        public string Effort { get; set; }

        /// <summary>正在跑的那一轮实际调用的模型/强度/上下文窗口；不在跑时为空。详情页在跑时以它为准，
        /// 不能显示模型下拉里刚改却被下一轮才采用的值。</summary>
        public string ActiveModel { get; set; } = "";
        public string ActiveEffort { get; set; } = "";
        public int ActiveContextLimit { get; set; }

        public string ImageModel { get; set; }
        public string State { get; set; }
        public int Revision { get; set; }
        public bool Paused { get; set; }
        public string TraceDirectory { get; set; }
        public string Title { get; set; }
        public bool Live { get; set; }

        /// <summary>还在等回调的后台命令数：会话空闲时界面据此显示「等待回调」图标。</summary>
        public int Waiting { get; set; }

        /// <summary>后台命令明细（含已超时仍在跑的）：标签页后缀、列表徽标与侧栏「后台」页都读它。</summary>
        public List<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> BackgroundTasks { get; set; } = [];

        public string Outcome { get; set; }
        public decimal? Cost { get; set; }
        public int? ContextTokens { get; set; }
        public int ContextLimit { get; set; }
        public int Steps { get; set; }
        public string Parent { get; set; }

        /// <summary>
        /// 本地限流拦下请求的次数（每拦一次 +1）：界面拿它判断有没有新的限流要弹通知。
        /// 只在配置了「次/分」的模型上才会增长。
        /// </summary>
        public int ThrottleSeq { get; set; }

        /// <summary>最近一次本地限流：模型、配置的次/分、这轮等了多久（毫秒）。Seq 为 0 时无意义。</summary>
        public string ThrottleModel { get; set; }
        public int ThrottlePerMinute { get; set; }
        public int ThrottleWaitedMs { get; set; }

        /// <summary>当前是否正卡在本地限流等待里：界面据此把「工作中…」换成「限流中…」。</summary>
        public bool ThrottleWaiting { get; set; }

        /// <summary>滑动窗口里还能发几次（配置了次/分时有效；0 = 不限流或已用完）。</summary>
        public int ThrottleRemaining { get; set; }

        /// <summary>用户手动跳过本地限流的剩余秒数（0 = 没跳过）。</summary>
        public int ThrottleSkipSeconds { get; set; }
        public List<LoopTurn> Turns { get; set; } = [];
        public List<string> Pending { get; set; } = [];
        public List<bool> PendingAuto { get; set; } = [];
        public List<string> PendingNotice { get; set; } = [];
        public List<LoopPromptView> Prompts { get; set; } = [];
    }

    /// <summary>
    /// Loop 会话宿主：拥有会话、队列与运行状态，跑在 I 进程里，不依赖任何界面。
    /// 结构逐件对齐 WorkerSessionHost（壳只是轮询视图，跨进程用 revision 轮询）。
    /// </summary>
    public sealed partial class LoopSessionHost
    {
        public const string Idle = "idle";
        public const string Running = "running";
        public const string Done = "done";
        public const string Interrupted = "interrupted";

        private readonly Dictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();
        /// <summary>落盘的串行锁：checkpoint、收尾、退出兜底可能同时写同一个文件（共用 .tmp 名，撞了会丢内容）。</summary>
        private readonly object _persistGate = new();

        /// <summary>
        /// I 进程内的 LoopService（激活集投影来源）：I 接线时注入；测试或无 I 环境为 null，
        /// 本轮按当前策略运行（LoopSessionHost.Run.cs 里判空）。
        /// </summary>
        public LoopService Loop { get; set; }

        /// <summary>
        /// Worker 会话的只读数据源（A 进程内存优先）：ReadSession 要能找到 /complain 的来源会话——
        /// 它跑在 A，不在本宿主的会话表里（F-73bb7db9）。I 接线时注入，测试可给假实现。
        /// </summary>
        public IWorkerSessionSource WorkerSessions { get; set; }

        /// <summary>会话有任何变化时触发（参数是会话 id）。可能在线程池线程上触发。</summary>
        public event Action<string> Changed;

        /// <summary>有会话正在跑（/bus/restart 忙时拒绝）。</summary>
        public bool IsBusy
        {
            get
            {
                lock (_lock) return _sessions.Values.Any(s => s.State == Running);
            }
        }

        public LoopSessionSnapshot Create(string workspace, string model, string effort,
            Func<AppSettings> settings, string id = null)
        {
            var session = new Session
            {
                Id = string.IsNullOrWhiteSpace(id) ? "loop-" + Guid.NewGuid().ToString("N")[..8] : id,
                Workspace = workspace ?? "",
                Model = model ?? "",
                Effort = effort ?? "",
                Settings = settings ?? (() => new AppSettings())
            };

            var entries = ChatHistory.Read(session.Workspace, session.Id);
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                session.Turns.Add(new LoopTurn
                {
                    User = entry.User ?? "",
                    // 中途崩掉的轮次读回来补一句可操作的说明（ChatHistory.AssistantFor，与壳侧同一口径）；
                    // 被「立即」顶替的轮次与协作提示轮不补。
                    Assistant = entry.Superseded || entry.Notice
                        ? entry.Assistant ?? ""
                        : ChatHistory.AssistantFor(entry.Assistant ?? "", entry.Steps, entry.Streaming),
                    Superseded = entry.Superseded,
                    Notice = entry.Notice,
                    NoticeKind = entry.NoticeKind ?? "",
                    Reasoning = entry.Reasoning ?? "",
                    ToolLines = entry.ToolLines ?? "",
                    Timeline = entry.Timeline ?? "",
                    Phases = entry.Phases?.Select(p => new LoopPhase
                    {
                        Thinking = p?.Thinking ?? "",
                        Answer = p?.Answer ?? ""
                    }).ToList() ?? [],
                    Steps = entry.Steps,
                    Ms = entry.Ms,
                    Transcript = entry.Messages?
                        .Where(m => !string.IsNullOrEmpty(m?.Content))
                        .Select(m => new LlmMessage(m.Role ?? "user", m.Content))
                        .ToList()
                });
            }

            string path = ChatHistory.PathFor(session.Workspace, session.Id);
            if (File.Exists(path)) session.LastSavedAt = File.GetLastWriteTimeUtc(path);
            session.Steps = entries.LastOrDefault()?.Steps ?? 0;

            // 冷启动没带模型：沿用这段历史最后用过的；再没有就取最近用过的第一条（与下拉置顶一致）
            if (string.IsNullOrWhiteSpace(session.Model) || string.IsNullOrWhiteSpace(session.Effort))
            {
                var last = entries.LastOrDefault(e =>
                    !string.IsNullOrWhiteSpace(e?.Model) || !string.IsNullOrWhiteSpace(e?.Effort));
                if (string.IsNullOrWhiteSpace(session.Model)) session.Model = last?.Model ?? "";
                if (string.IsNullOrWhiteSpace(session.Effort)) session.Effort = last?.Effort ?? "";
            }
            if (string.IsNullOrWhiteSpace(session.Model))
                session.Model = ModelCatalog.DefaultModel(session.Settings());

            session.ModelChanged = entries.Any(e => !string.IsNullOrWhiteSpace(e?.Model)
                && !string.Equals(e.Model, session.Model, StringComparison.OrdinalIgnoreCase));

            // 上下文上限存进会话：快照（每 250ms 一次）只读字段，不再按模型查设置与上限表
            try
            {
                session.ContextLimit = ModelCatalog.ContextLimit(session.Model, session.Settings());
            }
            catch (Exception ex)
            {
                AppLog.Warn("计算上下文上限失败：" + ex.Message);
            }

            lock (_lock) _sessions[session.Id] = session;
            // I 重启后会话是懒建的：上次登记的协作监测在这里接着跑（与 A 侧 ResumeCollab 同语义）
            ResumeCollab(session.Id, session.Workspace);
            return snapshot(session);
        }

        public IReadOnlyList<LoopSessionSnapshot> List(bool summary = false)
        {
            List<LoopSessionSnapshot> rows;
            lock (_lock)
                rows = _sessions.Values.OrderByDescending(s => s.CreatedAt)
                    .Select(s => summary ? brief(s) : snapshot(s)).ToList();

            // I 的内存里没有的 Loop 会话：按 loops.json 索引补上，别的壳/网页才看得见历史
            try
            {
                foreach (var entry in LoopLedgerList())
                {
                    var row = rows.FirstOrDefault(r => r.Id == entry.Id
                        && string.Equals(r.Workspace, entry.Workspace, StringComparison.OrdinalIgnoreCase));
                    if (row != null)
                    {
                        if (!string.IsNullOrWhiteSpace(entry.Title)) row.Title = entry.Title;
                        continue;
                    }
                    if (!Directory.Exists(entry.Workspace)) continue;
                    if (!File.Exists(ChatHistory.PathFor(entry.Workspace, entry.Id))) continue;
                    rows.Add(new LoopSessionSnapshot
                    {
                        Id = entry.Id,
                        Workspace = entry.Workspace,
                        State = Idle,
                        Title = entry.Title,
                        Live = false,
                        Steps = entry.Steps
                    });
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("补 Loop 会话索引失败：" + ex.Message);
            }

            return rows;
        }

        public LoopSessionSnapshot Get(string id)
        {
            lock (_lock)
                return _sessions.TryGetValue(id ?? "", out var session) ? snapshot(session) : null;
        }

        public bool SetModel(string id, string model, string effort = null)
        {
            Func<AppSettings> settings;
            string currentModel;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                session.Model = model ?? session.Model;
                if (effort != null) session.Effort = effort;
                session.UserEpoch++;
                session.Revision++;
                settings = session.Settings;
                currentModel = session.Model;
            }

            // 上限随模型走：换模型时重算一次（读设置在锁外，别把磁盘 IO 带进全局锁）
            int limit;
            try
            {
                limit = ModelCatalog.ContextLimit(currentModel, settings?.Invoke());
            }
            catch (Exception ex)
            {
                AppLog.Warn("计算上下文上限失败：" + ex.Message);
                limit = 0;
            }
            if (limit > 0)
                lock (_lock)
                {
                    if (_sessions.TryGetValue(id ?? "", out var session)) session.ContextLimit = limit;
                }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>用户点「跳过限流」：本地限流对当前模型暂停一段时间（代价是可能触发上游 429）。</summary>
        public bool SkipThrottle(string id, int minutes)
        {
            if (minutes <= 0) return false;
            string model;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                model = session.Model;
            }
            OpenLoop.Core.Reasoning.CallRate.Skip(model, TimeSpan.FromMinutes(minutes));
            Changed?.Invoke(id);
            return true;
        }

        /// <summary>空闲时立即开跑；运行中则排队，等当前轮结束按顺序执行。immediate=运行中插到队首并软打断本轮。</summary>
        /// <param name="noticeKind">非空 = 宿主生成的提示（不是用户敲的）：界面折成一行、淡黄底。</param>
        public bool Send(string id, string tag, string text, bool immediate = false,
            string imageModel = null, IReadOnlyList<string> attachments = null, string context = null,
            string noticeKind = null)
        {
            if (string.IsNullOrWhiteSpace(text) && (attachments == null || attachments.Count == 0)) return false;
            // 宿主消息与用户消息完全分开：宿主消息不带附件（调用方误传也丢掉，丢完没正文就不发）
            if (!string.IsNullOrWhiteSpace(noticeKind))
            {
                attachments = null;
                if (string.IsNullOrWhiteSpace(text)) return false;
            }

            string described = Attachments.Describe(attachments);
            if (described.Length > 0)
                text = string.IsNullOrWhiteSpace(text) ? described : text.TrimEnd() + "\n\n" + described;

            Session session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return false;
                session.UserEpoch++;
                // 用户又说话了：上一轮「停止」留下的暂停到此为止，轮后队列照常续发
                session.Paused = false;
                if (!string.IsNullOrWhiteSpace(imageModel)) session.ImageModel = imageModel;
                if (session.State == Running)
                {
                    if (immediate)
                    {
                        session.Pending.Insert(0, new PendingSend
                        {
                            Text = text, Tag = tag ?? "task", Immediate = true,
                            ImageModel = imageModel, Attachments = attachments, Context = context,
                            NoticeKind = noticeKind
                        });
                    }
                    else session.Pending.Add(new PendingSend
                    {
                        Text = text, Tag = tag ?? "task",
                        ImageModel = imageModel, Attachments = attachments, Context = context,
                        NoticeKind = noticeKind
                    });
                    session.Revision++;
                }
                else
                {
                    Start(session, tag ?? "task", text, imageModel, attachments, context, noticeKind);
                }
            }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>停止当前轮，并暂停自动续跑（队列保留）。StopSource 不在此预写（与 Worker 侧同语义：收尾时推断）。</summary>
        public bool Stop(string id)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                session.Paused = true;
                session.Cancel?.Cancel();
                session.UserEpoch++;
                session.Revision++;
            }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>当前轮该在下一个 step 前收尾吗：显式软停止，或队列里还有「立即」项。</summary>
        private bool ShouldStopRun(Session session)
        {
            // 只有「立即」项才算插队：同伴播报这类顺带告知排在队尾、不标 Immediate（F-e5cec5a7）
            lock (_lock) return session.Interrupt || session.Pending.Exists(p => p.Immediate);
        }

        /// <summary>
        /// 软停止：只标记，让当前轮在下一个 step 之前收尾（进行中的工具不打断）。
        /// on=false 收回标记：排队项改回「等本轮」时这一轮不该再被截断。
        /// </summary>
        public bool Interrupt(string id, bool on = true)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                session.Interrupt = on;
                if (on) session.StopSource = "interrupt";
                session.UserEpoch++;
                session.Revision++;
            }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>恢复自动续跑：队列里有东西就立刻发下一条。</summary>
        public bool Resume(string id)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                session.Paused = false;
                session.UserEpoch++;
                session.Revision++;

                // 只在空闲时补发；判空后再取 batch[0]
                if (session.State != Running)
                {
                    var batch = TakeBatch(session.Pending);
                    if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                        MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]));
                }
            }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>丢掉第 keepTurns 轮之后的历史。服务端不删文件，下一次发送会把撤回的轮次带回来。</summary>
        public bool Truncate(string id, int keepTurns)
        {
            Session session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return false;
                if (session.State == Running) return false;
                int keep = Math.Clamp(keepTurns, 0, session.Turns.Count);
                if (keep == session.Turns.Count) return true;
                session.Turns.RemoveRange(keep, session.Turns.Count - keep);
                session.UserEpoch++;
                session.Revision++;
            }

            Changed?.Invoke(id);
            Persist(session);
            return true;
        }

        public bool RemovePending(string id, int index)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (index < 0 || index >= session.Pending.Count) return false;
                session.Pending.RemoveAt(index);
                session.UserEpoch++;
                session.Revision++;
            }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>
        /// 「立即发送」（只发这一条）：从队列摘出该条；正在跑就软打断 + 硬停，本轮停稳后单独发它。
        /// </summary>
        public bool SendSingle(string id, int index)
        {
            PendingSend item;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (index < 0 || index >= session.Pending.Count) return false;

                item = session.Pending[index];
                session.Pending.RemoveAt(index);
                session.Paused = false;
                session.UserEpoch++;
                session.Revision++;

                if (session.State == Running)
                {
                    session.Interrupt = true;
                    session.StopSource = "queue-immediate";
                    session.SendSingleAfterStop = new PendingSend
                    {
                        Text = item.Text, Tag = item.Tag, ImageModel = item.ImageModel,
                        Attachments = item.Attachments, Context = item.Context, NoticeKind = item.NoticeKind,
                        Auto = item.Auto
                    };
                    session.Cancel?.Cancel();
                    Changed?.Invoke(id);
                    return true;
                }

                Start(session, item.Tag ?? "task", item.Text, item.ImageModel, item.Attachments, item.Context, NoticeKindOf(item));
            }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>把第 index 条排队改成「立即」：挪到队首；正在跑就软打断；空闲就直接发。</summary>
        public bool SendNow(string id, int index)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (index < 0 || index >= session.Pending.Count) return false;

                var item = session.Pending[index];
                session.Pending.RemoveAt(index);
                session.Pending.Insert(0, new PendingSend
                {
                    Text = item.Text, Tag = item.Tag, Immediate = true, Context = item.Context,
                    ImageModel = item.ImageModel, Attachments = item.Attachments,
                    NoticeKind = item.NoticeKind, Auto = item.Auto
                });
                session.Paused = false;
                session.UserEpoch++;
                session.Revision++;

                if (session.State == Running)
                {
                    // 打断由 Pending 里的即时项驱动（见 ShouldStopRun），撤回该项后自然不再截断
                    Changed?.Invoke(id);
                    return true;
                }

                var batch = TakeBatch(session.Pending);
                if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                    MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]));
            }

            Changed?.Invoke(id);
            return true;
        }

        /// <summary>丢掉内存里的会话（正在跑的先停）；对话文件由调用方删。</summary>
        public bool Remove(string id)
        {
            Session session;
            lock (_lock)
            {
                if (!_sessions.Remove(id ?? "", out session)) return false;
                session.StopSource = "shutdown";
                session.Cancel?.Cancel();
            }

            Changed?.Invoke(id);
            OpenLoop.Service.Web.SessionBoard.Leaving(
                OpenLoop.Core.Agent.AgentIdentity.IdForLoop(session.Id, session.Workspace), LastWords(session));
            return true;
        }

        /// <summary>回答一个等待中的审批/确认：0 = 拒绝，1 = 允许一次，2 = 同类后续都允许。</summary>
        public bool ResolvePrompt(string id, string promptId, int decision)
        {
            Prompt prompt;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                prompt = session.Prompts.FirstOrDefault(p => p.Id == promptId);
            }

            if (prompt == null) return false;
            prompt.Decision.TrySetResult(decision);
            return true;
        }

        /// <summary>把 agent 自动插的提示（协作监测汇报、私信、自愈「继续」）按「立即」入队。</summary>
        public bool EnqueueAuto(string id, string text, string tag = "collab")
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string resolved = ResolveId(id ?? "");
            lock (_lock)
            {
                if (!_sessions.TryGetValue(resolved, out var session)) return false;
                session.UserEpoch++;
                session.Pending.Insert(0, new PendingSend
                {
                    Text = text, Tag = string.IsNullOrWhiteSpace(tag) ? "collab" : tag,
                    Immediate = true, Auto = true
                });

                if (session.State != Running)
                {
                    var batch = TakeBatch(session.Pending);
                    if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                        MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]));
                }
                session.Revision++;
            }

            Changed?.Invoke(resolved);
            return true;
        }

        /// <summary>
        /// 留言板短 id 解析回会话 id：板身份剥掉了 "loop-" 前缀（I-65fc2c0b → 65fc2c0b），
        /// 这里让短 id 与带前缀的全 id 都能对上会话；先精确、再补 "loop-" 前缀。
        /// </summary>
        private string ResolveId(string id)
        {
            lock (_lock)
            {
                if (_sessions.ContainsKey(id)) return id;
                string prefixed = "loop-" + id;
                return _sessions.ContainsKey(prefixed) ? prefixed : id;
            }
        }

        /// <summary>会话关闭时留给留言板的最后一句：优先最后一条回答。</summary>
        private static string LastWords(Session session)
        {
            var last = session.Turns.LastOrDefault();
            if (last?.Streaming == true) return "（会话被关闭，任务未完成）";
            return string.IsNullOrWhiteSpace(last?.Assistant) ? "（会话结束）" : last.Assistant;
        }

        /// <summary>同一批只取同类消息：宿主消息（Auto / NoticeKind）与用户消息绝不合并进同一轮。</summary>
        private static List<PendingSend> TakeBatch(List<PendingSend> pending)
        {
            if (pending.Count == 0) return [];
            bool immediate = pending[0].Immediate;
            bool notice = IsNotice(pending[0]);
            var batch = pending.Where(p => p.Immediate == immediate && IsNotice(p) == notice).ToList();
            foreach (var item in batch) pending.Remove(item);
            return batch;
        }

        private static bool IsNotice(PendingSend item)
            => item.Auto || !string.IsNullOrWhiteSpace(item.NoticeKind);

        /// <summary>合并批次的提示来源：agent 自动插入（Auto）与宿主显式标记（NoticeKind）都按协作提示样式显示。</summary>
        private static string NoticeKindOf(PendingSend item)
            => item.NoticeKind ?? (item.Auto ? item.Tag ?? "collab" : null);

        private static string Merge(List<PendingSend> batch) =>
            batch.Count == 1 ? batch[0].Text
                : string.Join("\n\n", batch.Select((b, i) => $"{i + 1}. {b.Text}"));

        private static List<string> MergeAttachments(List<PendingSend> batch)
            => batch.SelectMany(b => b.Attachments ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private static string MergeContexts(List<PendingSend> batch)
            => string.Join("\n\n", batch.Select(b => b.Context)
                .Where(c => !string.IsNullOrWhiteSpace(c)));

        /// <summary>失败轮的正文：只写失败原因（与 Worker 侧同一文案）。</summary>
        internal static string FailedText(string error)
            => ServerNotice.FailedPrefix + error;

        /// <summary>会话的用户动作计数；会话已不存在返回 null（免费额度自愈据此收工）。</summary>
        private int? UserEpochOf(string id)
        {
            lock (_lock) return _sessions.TryGetValue(id ?? "", out var session) ? session.UserEpoch : null;
        }

        /// <summary>按时间线切段投影；没有采集数据（旧会话）时沿用已有分段。</summary>
        private static List<LoopPhase> PhasesOf(LoopTurn turn)
        {
            var phases = turn.TimelineRun?.RenderPhases()
                .Select(p => new LoopPhase { Thinking = p.Thinking, Answer = p.Answer }).ToList()
                ?? turn.Phases ?? [];
            // 失败/停止轮的正文是接口提示：挂到末段，否则被分段的正文顶掉、用户看不到报错
            if (phases.Count > 0 && !turn.Streaming && ServerNotice.IsNotice(turn.Assistant))
                phases[^1].Answer = turn.Assistant;
            return phases;
        }

        private LoopSessionSnapshot brief(Session session) => new()
        {
            Id = session.Id,
            Workspace = session.Workspace,
            Model = session.Model,
            Effort = session.Effort,
            ImageModel = session.ImageModel,
            State = session.State,
            Revision = session.Revision,
            Paused = session.Paused,
            Outcome = session.Outcome,
            Cost = session.Cost,
            ContextTokens = session.ContextTokens,
            Steps = session.Steps,
            Live = true,
            Waiting = session.Background.Count,
            BackgroundTasks = session.Background.Select(c => c.View()).ToList(),
            Parent = ParentOf(session.Id)
        };

        private LoopSessionSnapshot snapshot(Session session)
        {
            int perMinute = OpenLoop.Core.Reasoning.CallRate.PerMinute(session.Model);
            if (perMinute <= 0) perMinute = session.ThrottlePerMinute;
            // 限流等待开始/结束要让客户端换帧：正文可能一字未变（Revision 不动），
            // 客户端会因为 304 / 版本未变直接丢掉这一帧，「工作中…↔限流中…」就永远不翻。
            bool waiting = OpenLoop.Core.Reasoning.CallRate.IsWaiting(session.Model);
            if (waiting != session.ThrottleWaiting)
            {
                session.ThrottleWaiting = waiting;
                session.Revision++;
            }
            // 正在跑的那一轮实际用的参数（会话上的 Model/Effort 可能已被下一条消息改成别的）
            var active = session.State == Running ? session.Turns.LastOrDefault(t => t.Streaming) : null;
            return new()
        {
            Id = session.Id,
            Workspace = session.Workspace,
            Model = session.Model,
            Effort = session.Effort,
            ActiveModel = active?.Model ?? "",
            ActiveEffort = active?.Effort ?? "",
            ActiveContextLimit = active?.ContextLimit ?? 0,
            ImageModel = session.ImageModel,
            State = session.State,
            Revision = session.Revision,
            Paused = session.Paused,
            TraceDirectory = session.TraceDirectory,
            Outcome = session.Outcome,
            Cost = session.Cost,
            ContextTokens = session.ContextTokens,
            ContextLimit = session.ContextLimit > 0
                ? session.ContextLimit
                : ModelCatalog.ContextLimit(session.Model, session.Settings()),
            Steps = session.Steps,
            Live = true,
            Waiting = session.Background.Count,
            BackgroundTasks = session.Background.Select(c => c.View()).ToList(),
            Parent = ParentOf(session.Id),
            Turns = session.Turns.Select(t => new LoopTurn
            {
                User = t.User,
                // 与壳侧（ChatStore.Save）同一口径：空白正文补说明，正在跑的轮次留原样；
                // 被「立即」顶替的轮次与协作提示轮留空（用户只看思考区），不补说明。
                Assistant = t.Streaming || t.Superseded || t.Notice ? t.Assistant : ChatHistory.AssistantFor(t.Assistant, t.Steps),
                Superseded = t.Superseded,
                Reasoning = t.Reasoning,
                ToolLines = t.ToolLines,
                Timeline = t.TimelineRun?.Render() ?? t.Timeline,
                Phases = PhasesOf(t),
                Steps = t.Steps,
                Ms = t.Ms,
                Streaming = t.Streaming,
                Failed = t.Failed,
                Status = t.Status,
                Checkpoint = t.Checkpoint,
                FinishReason = t.FinishReason,
                Notice = t.Notice,
                NoticeKind = t.NoticeKind
            }).ToList(),
            Pending = session.Pending.Select(p => p.Text).ToList(),
            PendingAuto = session.Pending.Select(p => p.Auto).ToList(),
            PendingNotice = session.Pending.Select(p => NoticeKindOf(p) ?? "").ToList(),
            ThrottleSeq = session.ThrottleSeq,
            ThrottleModel = session.ThrottleModel,
            ThrottlePerMinute = perMinute,
            ThrottleWaitedMs = session.ThrottleWaitedMs,
            ThrottleWaiting = waiting,
            ThrottleRemaining = OpenLoop.Core.Reasoning.CallRate.Remaining(session.Model, perMinute),
            ThrottleSkipSeconds = (int)Math.Ceiling(
                OpenLoop.Core.Reasoning.CallRate.SkipRemaining(session.Model).TotalSeconds),
            Prompts = session.Prompts.Select(p => new LoopPromptView
            {
                Id = p.Id,
                Kind = p.Kind,
                Category = p.Category,
                Text = p.Text,
                Tool = p.Tool,
                Detail = p.Detail,
                Reason = p.Reason
            }).ToList()
        };
        }

        /// <summary>从历史里拼下一轮要带的消息：以最近一份 transcript 为准（剔除旧 system，防叠加）。</summary>
        internal static List<LlmMessage> BuildHistory(IReadOnlyList<LoopTurn> turns)
        {
            for (int i = turns.Count - 1; i >= 0; i--)
            {
                var stored = turns[i].Transcript;
                if (stored == null || stored.Count == 0) continue;

                var list = new List<LlmMessage>();
                foreach (var message in stored)
                {
                    if (string.Equals(message.Role, "system", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new LlmMessage(message.Role, message.Content));
                }

                for (int j = i + 1; j < turns.Count; j++) AppendText(list, turns[j]);
                return list;
            }

            var fallback = new List<LlmMessage>();
            foreach (var turn in turns) AppendText(fallback, turn);
            return fallback;
        }

        /// <summary>
        /// 没有 transcript 的轮次退回正文。失败轮的正文是接口报错，但它的 user 得留下：
        /// 连续几次失败后历史整段消失，下一个模型会以为在开新对话。
        /// </summary>
        private static void AppendText(List<LlmMessage> list, LoopTurn turn)
        {
            if (!string.IsNullOrEmpty(turn?.User))
                list.Add(new LlmMessage("user", turn.User));
            if (!string.IsNullOrEmpty(turn?.Assistant) && !ServerNotice.IsNotice(turn.Assistant))
                list.Add(new LlmMessage("assistant", turn.Assistant));
        }

        /// <summary>正文区的执行中提示：并行批次逐行累积，Step 收尾时整批清空。</summary>
        private static string AppendToolLine(string status, string line)
            => string.IsNullOrEmpty(line) ? status
            : string.IsNullOrEmpty(status) ? line
            : status.Contains(line) ? status
            : status + "\n" + line;

        private sealed class PendingSend
        {
            public string Text { get; init; }
            public string Tag { get; init; }
            public bool Immediate { get; set; }

            /// <summary>只给模型看的补充上下文（@ 引用的其他会话），不写进界面上的用户消息。</summary>
            public string Context { get; init; }

            /// <summary>agent 自动插入（协作监测汇报等），不是用户敲的。</summary>
            public bool Auto { get; init; }

            /// <summary>宿主显式给的提示来源（如 host）：非空即按宿主提示显示。</summary>
            public string NoticeKind { get; init; }
            public string ImageModel { get; init; }
            public IReadOnlyList<string> Attachments { get; init; }
        }

        private sealed class Session
        {
            public string Id { get; init; }
            public string Workspace { get; init; }
            public string Model { get; set; }
            public string Effort { get; set; }
            public string ImageModel { get; set; }
            public Func<AppSettings> Settings { get; init; }
            public DateTime CreatedAt { get; } = DateTime.UtcNow;
            public List<LoopTurn> Turns { get; } = [];
            public List<PendingSend> Pending { get; } = [];
            public List<Prompt> Prompts { get; } = [];

            /// <summary>还没回调的后台命令（Shell background=true）：结束/超时后从列表里摘掉。</summary>
            public List<OpenLoop.Core.Tools.Builtin.BackgroundCommand> Background { get; } = [];

            /// <summary>运行中到达的宿主消息（后台回调等）：下一个 step 边界插进当前轮；Label 用于销掉挂起项。</summary>
            public List<(string Text, string Label, string Kind)> Inbox { get; } = [];

            /// <summary>已交给当前轮、还没换来下一次模型请求的宿主消息：收尾时放回队列。</summary>
            public List<(string Text, string Label, string Kind)> InboxHanded { get; } = [];

            /// <summary>已经提醒过「原生 shell 后台不会回来」：同一个会话只提醒一次，别把模型推进重试循环。</summary>
            public bool BackgroundWarned { get; set; }

            public string State { get; set; } = Idle;
            public int Revision { get; set; }

            /// <summary>用户动过这个会话的次数；免费额度自愈靠它判断该不该继续重试。</summary>
            public int UserEpoch { get; set; }
            public bool Paused { get; set; }

            /// <summary>软停止：让当前轮在下一个 step 前收尾（进行中的工具不打断）。</summary>
            public bool Interrupt { get; set; }

            /// <summary>「立即发送」顶替当前轮：本轮停稳后只发这一条。</summary>
            public PendingSend SendSingleAfterStop { get; set; }

            /// <summary>手动 /compact 进行中：防止并发触发；轮询/发送路径可据此提示。</summary>
            public bool Compacting { get; set; }

            public int Steps { get; set; }
            public string TraceDirectory { get; set; }
            public string Outcome { get; set; }
            public decimal? Cost { get; set; }
            public int? ContextTokens { get; set; }

            /// <summary>
            /// 上下文上限：建会话 / 换模型时算一次存下来。快照每 250ms 投影一次，
            /// 每次按模型查设置与上限表是不必要的开销（settings.json 读盘）。
            /// </summary>
            public int ContextLimit { get; set; }

            /// <summary>本地限流拦下请求的计数与最近一次详情（界面按 Seq 判断有没有新的要弹通知）。</summary>
            public int ThrottleSeq { get; set; }
            public string ThrottleModel { get; set; }
            public int ThrottlePerMinute { get; set; }
            public int ThrottleWaitedMs { get; set; }

            /// <summary>上次投影给客户端的等待状态：翻转时推一下 Revision，否则正文没变时客户端不会换帧。</summary>
            public bool ThrottleWaiting { get; set; }

            /// <summary>这份会话最后一次落盘的时间（从文件 mtime 取）；null = 新会话。</summary>
            public DateTime? LastSavedAt { get; set; }

            /// <summary>上一次中途快照的时间；与 CheckpointEvery 一起做节流。</summary>
            public DateTime LastCheckpointAt { get; set; }

            /// <summary>中途快照的节流间隔：开轮时从账本读一次。</summary>
            public TimeSpan CheckpointEvery { get; set; } = ChatHistory.DefaultCheckpointInterval;

            /// <summary>历史是用别的模型写的（前缀缓存对不上）。</summary>
            public bool ModelChanged { get; set; }

            /// <summary>冷启动整理只做一次。</summary>
            public bool HistoryPruned { get; set; }

            /// <summary>已经提醒过的环境缺口（缺 git / 源码过旧等）：每个会话只提示一次。</summary>
            public bool EnvironmentNoticed { get; set; }
            public string StopSource { get; set; }
            public CancellationTokenSource Cancel { get; set; }
        }

        private sealed class Prompt
        {
            public string Id { get; init; }
            public string Kind { get; init; }
            public string Category { get; init; }
            public string Text { get; init; }
            public string Tool { get; init; }
            public string Detail { get; init; }
            public string Reason { get; init; }
            public TaskCompletionSource<int> Decision { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
