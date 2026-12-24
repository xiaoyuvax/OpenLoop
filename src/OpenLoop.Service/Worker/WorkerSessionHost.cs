using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools.Builtin;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Media;
using OpenLoop.Service.Models;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Storage;
using Session = OpenLoop.Service.Sessions.HostSession<OpenLoop.Service.Worker.WorkerTurn>;
using PendingSend = OpenLoop.Service.Sessions.PendingSend;
using Prompt = OpenLoop.Service.Sessions.HostPrompt;

namespace OpenLoop.Service.Worker
{
    public sealed class WorkerTurn : Sessions.SessionTurn
    {
        /// <summary>分段投影：正文出现前的思维/工具一段，正文之后又出现思维另起一段（空 = 旧行为）。</summary>
        public List<WorkerPhase> Phases { get; set; } = [];

        /// <summary>宿主拼在用户消息前面的说明块（技能展开 / TCF 启用提示）：Web 壳据此单独显示，
        /// 用户气泡里只留用户自己写的那段；桌面壳自己按同一份 Split 切，不依赖这个字段。</summary>
        public string HostPrefix => HostPrompt.Split(User).Host;
    }

    /// <summary>一轮里的一段：（本段思维与工具过程，本段正文）。</summary>
    public sealed class WorkerPhase : Sessions.SessionPhase
    {
    }

    /// <summary>给界面/总线用的只读投影。</summary>
    public sealed class WorkerSessionSnapshot
    {
        public string Id { get; set; }

        /// <summary>会话类型：worker | bot（界面据此给第三种图标与只读标记）。</summary>
        public string Mode { get; set; } = OpenLoop.Service.Sessions.SessionModes.Worker;
        public string Workspace { get; set; }
        public string Model { get; set; }
        public string Effort { get; set; }

        /// <summary>B 面会话的来源真实工作区（case/报告/findings 写在真实工作区，§6.5）。</summary>
        public string EvalWorkspace { get; set; }

        /// <summary>这条是评测会话的 B 面（§6.5）：标题前缀「评测：」+ 马形图标，资格判定排除。</summary>
        public string EvalRole { get; set; }
        public string EvalCaseId { get; set; }

        /// <summary>正在跑的那一轮实际调用的模型/强度/上下文窗口；不在跑时为空。详情页在跑时以它为准，
        /// 不能显示模型下拉里刚改却被下一轮才采用的值。</summary>
        public string ActiveModel { get; set; } = "";
        public string ActiveEffort { get; set; } = "";
        public int ActiveContextLimit { get; set; }

        public string State { get; set; }
        public int Revision { get; set; }
        public bool Paused { get; set; }
        public string TraceDirectory { get; set; }
        public OpenLoop.Core.Store.VersionNumber ActivationVersion { get; set; }

        /// <summary>激活集按七类对象的计数摘要（与 Harness 页同一口径，HarnessObjects.ObjectSummary）。</summary>
        public string ActivationSummary { get; set; } = "";

        /// <summary>会话标题（chats/index.json 里的自定义标题；空则界面回退到模型名）</summary>
        public string Title { get; set; }

        /// <summary>工具栏选中的生图模型；空表示用可用清单第一个。</summary>
        public string ImageModel { get; set; }

        /// <summary>true=本进程内存里已有（可直接 GET）；false=只在 chats/ 索引里（要带 id POST 建会话）</summary>
        public bool Live { get; set; }

        /// <summary>本会话工作区的账本 limit.browser_idle（分钟）：Web 侧页闲置回收按当前会话工作区取值，不能用默认工作区。</summary>
        public int BrowserIdleMinutes { get; set; } = 30;

        /// <summary>本会话工作区的账本 limit.steps_hint：「让他收尾」按钮的出现阈值（0 = 关闭），与模型步数提示同源。</summary>
        public int StepsHint { get; set; } = OpenLoop.Core.Store.FeatureCatalog.DefaultStepsHint;

        /// <summary>还在等回调的后台命令数：会话空闲时界面据此显示「等待回调」图标。</summary>
        public int Waiting { get; set; }

        /// <summary>发起方还在等几个协作会话的回调（监测中仍在跑的协作会话数）：标签页显示「· 协作 N」。</summary>
        public int CollabWaiting { get; set; }

        /// <summary>后台命令明细（含已超时仍在跑的）：标签页后缀、列表徽标与侧栏「后台」页都读它。</summary>
        public List<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> BackgroundTasks { get; set; } = [];

        /// <summary>运行中已经多久没有思维链/工具输出（秒）；不在跑时为 0。</summary>
        public int SilentSeconds { get; set; }

        /// <summary>运行中静默超过账本 limit.silence_sleep：标签页/会话列表/平铺视图换「睡眠」标识。</summary>
        public bool Sleeping { get; set; }

        /// <summary>最近一轮的结果：ok / budget / stopped / error。</summary>
        public string Outcome { get; set; }
        public decimal? Cost { get; set; }
        public int? ContextTokens { get; set; }

        /// <summary>当前模型的上下文窗口；和 ContextTokens 一起供界面算占比。</summary>
        public int ContextLimit { get; set; }

        /// <summary>用户显式选过的窗口（0=自动）：Web 详情页的下拉显示它，而不是生效窗口
        /// （生效值可能是学到的猜测，每轮会变，不在选项里）。</summary>
        public int ContextOverride { get; set; }

        /// <summary>最近一次真实输出（活动时间列，与 WinForms 表格同义）；冷会话退回索引里的最后更新时间。</summary>
        public DateTimeOffset LastActiveAt { get; set; }

        /// <summary>最后一轮的步数：会话列表靠它显示步数，不必拉全文。</summary>
        public int Steps { get; set; }

        /// <summary>全会话累计步数（各轮工具步数之和，回调轮不算）：表格视图的「步数」列用它，与详情页同一口径。</summary>
        public int TotalSteps { get; set; }

        /// <summary>本轮已跑的秒数（不在跑时 0）：「工作中…」指示行据此显示「N 步 · M 分钟」。</summary>
        public int RoundSeconds { get; set; }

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

        /// <summary>宿主安全通知序号与正文（每发一条 +1）：界面按 Seq 判断有没有新的要弹。</summary>
        public int SecurityNoticeSeq { get; set; }
        public string SecurityNotice { get; set; }

        public List<WorkerTurn> Turns { get; set; } = [];

        /// <summary>
        /// 轮次已因空闲（limit.session_idle）释放到磁盘：Turns 为空不代表没有历史，
        /// 壳/网页据此不把空 Turns 当成「历史被删」，需要时按对话文件重建（F-37d32f82）。
        /// </summary>
        public bool HistoryReleased { get; set; }

        /// <summary>释放前内存里有几轮（HistoryReleased 时给列表/详情显示规模用）。</summary>
        public int ReleasedTurns { get; set; }

        /// <summary>排队中的文本；与 <see cref="PendingAuto"/> 一一对应。</summary>
        public List<string> Pending { get; set; } = [];

        /// <summary>true=这条是 agent 自动插入的（协作监测汇报），界面要用特殊底色与用户敲的区分。</summary>
        public List<bool> PendingAuto { get; set; } = [];

        /// <summary>这条的宿主提示来源（host / collab / mention…）：非空同样按宿主消息显示，与 <see cref="Pending"/> 一一对应。</summary>
        public List<string> PendingNotice { get; set; } = [];

        /// <summary>排队项是否「立即」（下一步插入）：与 <see cref="Pending"/> 一一对应，界面据此显示/切换模式。</summary>
        public List<bool> PendingImmediate { get; set; } = [];

        /// <summary>排队项的发送模式标签（task / criterion / correction）：编辑后按原标签重发。</summary>
        public List<string> PendingTag { get; set; } = [];

        /// <summary>发起方会话 id（协作会话才有）：它不隶属发起方，只记着是谁派的活。</summary>
        public string Parent { get; set; }

        /// <summary>派生用途（lineage：fork / btw / collab …）：界面据此区分分叉与旁路图标。</summary>
        public string Purpose { get; set; } = "";

        public List<WorkerPromptView> Prompts { get; set; } = [];
    }

    /// <summary>等待界面回答的审批/确认。回答用 <c>POST /api/sessions/{id}/approval</c>。</summary>
    public sealed class WorkerPromptView
    {
        public string Id { get; set; }
        public string Kind { get; set; }

        /// <summary>审批类别：<c>outside</c>（工作区外）/ <c>sensitive</c>（风险操作）。</summary>
        public string Category { get; set; }
        public string Text { get; set; }
        public string Tool { get; set; }
        public string Detail { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>手动压缩（/compact）的输入：压缩只需模型与会话信息，不跑工具。</summary>
    public sealed class WorkerCompactRequest
    {
        public AppSettings Settings { get; init; }
        public string Workspace { get; init; }
        public string Model { get; init; }
        public string Effort { get; init; }
        public IReadOnlyList<LlmMessage> History { get; init; }
        public int TailTokens { get; init; }
        public int KeepMessages { get; init; }
    }

    /// <summary>手动压缩的结果：Messages 是压缩后的历史，界面拿它同步本地副本。</summary>
    public sealed class WorkerCompactResult
    {
        public bool Ok { get; set; }
        public string Error { get; set; }
        public int Before { get; set; }
        public int After { get; set; }
        public List<LlmMessage> Messages { get; set; }
    }

    /// <summary>
    /// Worker 会话宿主：拥有会话、队列与运行状态，不依赖界面。
    /// WinForms 与 Web 都只读取快照、调用方法；进程内用 <see cref="Changed"/>，跨进程用 revision 轮询。
    /// </summary>
    public sealed partial class WorkerSessionHost : OpenLoop.Service.Sessions.CollabHostBase<WorkerTurn>
    {
        private readonly Func<WorkerRunRequest, CancellationToken, Task<WorkerRunResult>> _runner;
        private readonly Func<WorkerCompactRequest, CancellationToken, Task<List<LlmMessage>>> _compactor;
        private readonly OpenLoop.Service.Web.LoopApiClient _loop;
        /// <summary>落盘的串行锁：checkpoint、收尾、退出兜底可能同时写同一个文件（共用 .tmp 名，撞了会丢内容）。</summary>
        private readonly object _persistGate = new();

        public WorkerSessionHost(
            Func<WorkerRunRequest, CancellationToken, Task<WorkerRunResult>> runner = null,
            OpenLoop.Service.Web.LoopApiClient loop = null,
            Func<WorkerCompactRequest, CancellationToken, Task<List<LlmMessage>>> compactor = null)
        {
            _runner = runner ?? ((request, ct) => new WorkerSessionService().RunAsync(request, ct));
            _compactor = compactor ?? CompactWithModel;
            _loop = loop;
            OpenLoop.Service.Eval.EvalCleanup.RegisterMemoryCheckpoints(this, ActiveCheckpoints);
        }

        /// <summary>内存中活动会话的轮次 Checkpoint（快照清理时按引用保留，F-5540e2be）。</summary>
        private IEnumerable<string> ActiveCheckpoints()
        {
            lock (_lock)
            {
                foreach (var session in _sessions.Values)
                {
                    if (session.HistoryReleased) continue;
                    foreach (var turn in session.Turns)
                        if (!string.IsNullOrWhiteSpace(turn.Checkpoint)) yield return turn.Checkpoint;
                }
            }
        }

        private static async Task<List<LlmMessage>> CompactWithModel(WorkerCompactRequest request, CancellationToken ct)
        {
            var reasoner = Reasoners.Create(request.Settings, request.Model, request.Effort, request.Workspace,
                _ => ApprovalDecision.Deny);
            return await CompressionStep.CompressAsync(request.History, reasoner, ct, request.TailTokens,
                request.KeepMessages);
        }

        /// <summary>有会话正在跑（/bus/restart 忙时拒绝）。</summary>
        public bool IsBusy
        {
            get
            {
                lock (_lock) return _sessions.Values.Any(s => s.State == Running);
            }
        }

        /// <summary>按对话文件把轮次投影进 session.Turns（Create 冷启动与空闲释放后的 HydrateTurns 共用这一份）。</summary>
        private static void AppendEntries(Session session, IReadOnlyList<ChatEntry> entries)
        {
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                session.Turns.Add(new WorkerTurn
                {
                    User = entry.User ?? "",
                    // 中途崩掉的轮次（落盘时还在跑、正文为空）读回来补一句可操作的说明：
                    // 补法在 ChatHistory.AssistantFor，与壳侧（ChatStore.Load）同一口径。
                    // 被「立即」消息顶替的轮次不补：下一轮本来就是用户的新消息；
                    // 协作提示轮允许没有正文（用户只看思考区），也不补。
                    Assistant = entry.Superseded || entry.Notice
                        ? entry.Assistant ?? ""
                        : ChatHistory.AssistantFor(entry.Assistant ?? "", entry.Steps, entry.Streaming),
                    Superseded = entry.Superseded,
                    Reasoning = entry.Reasoning ?? "",
                    ToolLines = entry.ToolLines ?? "",
                    ToolDetails = entry.ToolDetails?.ToList() ?? [],
                    Timeline = entry.Timeline ?? "",
                    // 宿主消息的折叠样式随对话落盘：不读回来，重开会话后整条回调就退化成用户自己的消息
                    Notice = entry.Notice,
                    NoticeKind = entry.NoticeKind ?? "",
                    SuppressUi = entry.SuppressUi,
                    Notes = entry.Notes ?? [],
                    ImageRows = entry.ImageRows ?? [],
                    // 撤回快照：读回来才能撤回重启前的旧轮（F-5540e2be）
                    Checkpoint = entry.Checkpoint ?? "",
                    Phases = entry.Phases?.Select(p => new WorkerPhase
                    {
                        Step = p?.Step ?? 0,
                        StepSpan = p?.StepSpan ?? 0,
                        Thinking = p?.Thinking ?? "",
                        Answer = p?.Answer ?? ""
                    }).ToList() ?? [],
                    Steps = entry.Steps,
                    ModelSteps = ChatHistory.ModelStepsOf(entry.ModelSteps, entry.Phases),
                    Ms = entry.Ms,
                    ToolCounts = entry.ToolCounts is { Count: > 0 }
                        ? new Dictionary<string, int>(entry.ToolCounts, StringComparer.Ordinal)
                        : new Dictionary<string, int>(StringComparer.Ordinal),
                    // 这一轮当时用的模型/强度：读回来才能原样再落盘，也让 ModelChanged 判得准
                    Model = entry.Model ?? "",
                    Effort = entry.Effort ?? "",
                    Transcript = entry.Messages?
                        .Where(m => !string.IsNullOrEmpty(m?.Content))
                        .Select(m => new LlmMessage(m.Role ?? "user", m.Content))
                        .ToList()
                });
            }
        }

        /// <summary>空闲释放后按对话文件重建轮次（EnsureHistory 调用，调用方持有 _lock）。</summary>
        private protected override void HydrateTurns(Session session)
        {
            string chatRoot = OpenLoop.Service.Sessions.SessionModes.IsBot(session.Mode)
                ? ChatHistory.BotRoot(session.Workspace)
                : null;
            AppendEntries(session, ChatHistory.Read(session.Workspace, session.Id, chatRoot));
        }

        public WorkerSessionSnapshot Create(string workspace, string model, string effort, Func<AppSettings> settings,
            string id = null, string mode = null, bool autoTitle = true)
        {
            bool bot = OpenLoop.Service.Sessions.SessionModes.IsBot(mode);
            var session = new Session
            {
                Id = string.IsNullOrWhiteSpace(id) ? AgentIdentity.IdFor("A", Guid.NewGuid().ToString("N")[..8]) : id,
                Mode = bot ? OpenLoop.Service.Sessions.SessionModes.Bot : OpenLoop.Service.Sessions.SessionModes.Worker,
                Workspace = workspace ?? "",
                Model = model ?? "",
                Effort = effort ?? "",
                Settings = settings ?? (() => new AppSettings())
            };

            // Bot 会话的对话落盘在工作区（搬迁时整目录拷走就是全部对话），Worker 会话仍在 %APPDATA%
            string chatRoot = bot ? ChatHistory.BotRoot(session.Workspace) : null;

            var entries = ChatHistory.Read(session.Workspace, session.Id, chatRoot);
            AppendEntries(session, entries);

            // 冷启动判定用：文件最后写入时间（缓存已冷）+ 是否换了模型（前缀对不上，缓存本来也没有）。
            string path = ChatHistory.PathFor(session.Workspace, session.Id, chatRoot);
            if (File.Exists(path)) session.LastSavedAt = File.GetLastWriteTimeUtc(path);
            session.Steps = entries.LastOrDefault()?.Steps ?? 0;

            // 网页/API 冷启动时没带模型：沿用这段历史最后用过的（WinForms 由界面传进来）
            if (string.IsNullOrWhiteSpace(session.Model) || string.IsNullOrWhiteSpace(session.Effort))
            {
                var last = entries.LastOrDefault(e =>
                    !string.IsNullOrWhiteSpace(e?.Model) || !string.IsNullOrWhiteSpace(e?.Effort));
                if (string.IsNullOrWhiteSpace(session.Model)) session.Model = last?.Model ?? "";
                if (string.IsNullOrWhiteSpace(session.Effort)) session.Effort = last?.Effort ?? "";
            }

            // 网页/API 新建时没带模型：最近用过的第一条，与下拉置顶一致
            if (string.IsNullOrWhiteSpace(session.Model))
                session.Model = OpenLoop.Service.Models.ModelCatalog.DefaultModel(session.EffectiveSettings());

            session.ModelChanged = entries.Any(e => !string.IsNullOrWhiteSpace(e?.Model)
                && !string.Equals(e.Model, session.Model, StringComparison.OrdinalIgnoreCase));

            // 上下文上限存进会话：快照（每 250ms 一次）只读字段，不再按模型去查设置与上限表
            try
            {
                var configured = session.EffectiveSettings();
                session.ContextLimit = OpenLoop.Service.Models.ModelCatalog.ContextLimit(session.Model, configured);
                // 下拉显示用户选过的档位（覆盖），不是生效窗口：学到的上限每轮会变
                session.ContextOverride = OpenLoop.Service.Models.ModelCatalog.OverriddenLimit(session.Model, configured);
            }
            catch (Exception ex)
            {
                AppLog.Warn("计算上下文上限失败：" + ex.Message);
            }

            // 冷启动（Web 打开旧会话）：标题在索引里，快照也要带，否则页头丢标题
            session.Title = ChatHistory.Index(chatRoot).FirstOrDefault(e => e.Id == session.Id)?.Title;

            lock (_lock) _sessions[session.Id] = session;
            // 老会话从来没有标题（自动总结只在收尾时试过、失败就放弃）：打开时补一次。
            // 已有真标题的不动，MaybeAutoTitle 内部按预算与 hasTitle 判断。
            if (autoTitle && session.Turns.Count > 0 && SessionTitles.NeedsTitle(session.Title))
                MaybeAutoTitle(session);
            // 留言板上建立本会话唯一的状态消息（角色/工作区/模型/标题）：同工作区的会话据此知道它是谁
            OpenLoop.Service.Web.SessionBoard.Created(
                AgentIdentity.IdFor("A", session.Id), "Worker", session.Workspace, session.Model, session.Title);
            // A 重启后会话是懒建的：上次登记的协作监测在这里接着跑
            ResumeCollab(session.Id, session.Workspace);
            return snapshot(session);
        }

        public IReadOnlyList<WorkerSessionSnapshot> List(bool summary = false)
        {
            List<WorkerSessionSnapshot> rows;
            lock (_lock)
                rows = _sessions.Values.OrderByDescending(s => s.CreatedAt)
                    .Select(s => summary ? brief(s) : snapshot(s)).ToList();

            // 冷启动后 A 的内存里没有会话：按 chats/index.json 补上，网页/别的 agent 才看得见历史
            try
            {
                foreach (var entry in ChatHistory.Index())
                {
                    if (string.IsNullOrEmpty(entry?.Id)) continue;
                    // Loop 会话归 loops.json 管：漏进这份索引（旧版 /fork 误写）也不能当 Worker 会话列出
                    if (AgentIdentity.IsLoopSessionId(entry.Id)) continue;
                    var row = rows.FirstOrDefault(r => r.Id == entry.Id);
                    if (row != null)
                    {
                        if (!string.IsNullOrWhiteSpace(entry.Title)) row.Title = entry.Title;
                        continue;
                    }
                    if (!ChatHistory.WorkspaceExists(entry.Workspace)) continue;
                    if (!ChatHistory.Exists(entry.Workspace, entry.Id)) continue;
                    rows.Add(new WorkerSessionSnapshot
                    {
                        Id = entry.Id,
                        Workspace = entry.Workspace,
                        State = Idle,
                        Title = entry.Title,
                        Steps = entry.Steps,
                        // 冷会话只在索引里：活动时间按索引的最后更新时间
                        LastActiveAt = new DateTimeOffset(DateTime.SpecifyKind(entry.UpdatedAt, DateTimeKind.Utc))
                    });                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取会话索引失败：" + ex.Message);
            }
            return rows;
        }

        /// <summary>快照里的后台任务：真实后台命令 + 外部 agent 任务 + 正在跑的协作监测（内部项，界面不显示进程/日志）。</summary>
        private List<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> BackgroundTasksOf(Session session)
        {
            var tasks = session.Background.Select(c => c.View()).ToList();
            tasks.AddRange(session.AgentTasks.Select(t => t.View()));
            tasks.AddRange(CollabBackgroundOf(session.Id));
            return tasks;
        }

        /// <summary>列表轮询用的轻量投影：只带状态，不带轮次正文。</summary>
        private WorkerSessionSnapshot brief(Session session) => new()
        {
            Id = session.Id,
            Mode = session.Mode,
            Workspace = session.Workspace,
            Model = session.Model,
            Effort = session.Effort,
            ImageModel = session.ImageModel,
            Title = session.Title,
            State = session.State,
            Revision = session.Revision,
            Paused = session.Paused,
            Outcome = session.Outcome,
            Cost = session.Cost,
            ContextTokens = session.ContextTokens,
            ContextLimit = session.ContextLimit > 0
                ? session.ContextLimit
                : OpenLoop.Service.Models.ModelCatalog.ContextLimit(session.Model, session.EffectiveSettings()),
            LastActiveAt = new DateTimeOffset(DateTime.SpecifyKind(session.LastSignalAt, DateTimeKind.Utc)),
            Steps = session.Steps,
            TotalSteps = TotalStepsFor(session),
            RoundSeconds = session.RoundSeconds,
            Live = true,
            Waiting = session.Background.Count + session.AgentTasks.Count,
            CollabWaiting = CollabWaitingOf(session.Id),
            BackgroundTasks = BackgroundTasksOf(session),
            SilentSeconds = session.SilentSeconds,
            Sleeping = session.Sleeping,
            Parent = ParentOf(session.Id),
            Purpose = PurposeOf(session.Id)
        };

        public WorkerSessionSnapshot Get(string id)
        {
            lock (_lock)
                return _sessions.TryGetValue(id ?? "", out var session) ? snapshot(session) : null;
        }

        /// <summary>
        /// 带版本号的快照取（F-ba2e9cab）：壳每 250ms 轮询一次，revision 没变时直接返回 changed=false，
        /// 不构造完整快照（大会话的 Turns 全量复制是 134MB 级分配的主源），序列化与传输一并省掉。
        /// 返回 (null, true) 表示会话不存在；(null, false) 表示版本未变；(snap, true) 表示有新版本。
        /// </summary>
        public (WorkerSessionSnapshot Snapshot, bool Changed) GetIfChanged(string id, long since)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return (null, true);
                long before = session.Revision;
                if (since >= 0 && before == since) return (null, false);
                var snap = snapshot(session);
                return (snap, true);
            }
        }

        public bool SetModel(string id, string model, string effort = null)
        {
            Func<AppSettings> settings;
            string currentModel;
            string switchNotice = null;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                // 空闲释放过的会话：换模型提示要读轮数、NoteHost 要落 Notes，先把历史重建回来
                EnsureHistory(session);
                string previousModel = session.Model;
                string previousEffort = session.Effort;
                session.Model = model ?? session.Model;
                if (effort != null) session.Effort = effort;
                // 换模型要留痕：下一轮起就是新模型了，用户得知道「从哪个换到了哪个」。
                // 同一值重复设置不算换（下拉框刷新会反复调），会话还没有轮次也没什么可说明的。
                if (session.Turns.Count > 0)
                    switchNotice = ModelSwitchNotice(previousModel, session.Model, previousEffort, session.Effort);
                session.UserEpoch++;
                session.Revision++;
                settings = session.Settings;
                currentModel = session.Model;
            }

            // 上限随模型走：换模型时重算一次并存进会话，别让快照再按模型查设置
            // （见 Session.ContextLimit 的说明）。读设置在锁外做，别把磁盘 IO 带进全局锁。
            int limit;
            int overridden = 0;
            try
            {
                var configured = settings?.Invoke();
                limit = OpenLoop.Service.Models.ModelCatalog.ContextLimit(currentModel, configured);
                overridden = OpenLoop.Service.Models.ModelCatalog.OverriddenLimit(currentModel, configured);
            }
            catch (Exception ex)
            {
                AppLog.Warn("计算上下文上限失败：" + ex.Message);
                limit = 0;
            }
            if (limit > 0)
                lock (_lock)
                {
                    if (_sessions.TryGetValue(id ?? "", out var session))
                    {
                        session.ContextLimit = limit;
                        session.ContextOverride = overridden;
                    }
                }

            // 换模型/强度要留痕（宿主提示）：落进对话的一行提示，不自己开一轮——
            // 为一句说明白打一次模型，正是这次要修的放大模式。
            if (switchNotice != null) NoteHost(id, switchNotice);

            RaiseChanged(id);
            return true;
        }

        /// <summary>
        /// 换模型/强度的说明文案：只写实际变了的那项，两项都变就写两条。
        /// 返回 null = 没变（同一值重复设置不插提示）。
        /// </summary>
        internal static string ModelSwitchNotice(string previousModel, string currentModel,
            string previousEffort, string currentEffort)
        {
            var parts = new List<string>();
            if (!string.Equals(previousModel ?? "", currentModel ?? "", StringComparison.OrdinalIgnoreCase))
                parts.Add($"模型已从 {Describe(previousModel)} 切换为 {Describe(currentModel)}");
            if (!string.Equals(previousEffort ?? "", currentEffort ?? "", StringComparison.OrdinalIgnoreCase))
                parts.Add($"推理强度已从 {Describe(previousEffort)} 切换为 {Describe(currentEffort)}");
            return parts.Count == 0 ? null : string.Join("；", parts);
        }

        /// <summary>
        /// 服务商/模型的可读写法：model id 本身就是「服务商/模型」形状（<c>opencode/xxx</c>），原样给出；缺项写「未设置」。
        /// </summary>
        internal static string Describe(string modelId)
            => string.IsNullOrWhiteSpace(modelId) ? "未设置" : modelId;

        /// <summary>
        /// 软停止：只标记，让当前轮在下一个 step 之前收尾（进行中的工具不打断），
        /// 用于「立即」插队 —— 轮次结束后由界面把排队文本当新的一轮发出去。
        /// on=false 收回标记：排队项改回「等本轮」时这一轮不该再被截断。
        /// </summary>
        public bool Interrupt(string id, bool on = true)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                session.Interrupt = on;
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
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

                // 只在空闲时补发；判空后再取 batch[0]（TakeBatch 可能返回空）
                if (session.State != Running)
                {
                    var batch = TakeBatch(session.Pending);
                    if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel, MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]), batch[0].SuppressUi);
                }
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>解冻/改完排队项后的续发：只在正常结束的轮次里补，失败轮按规则等新输入激活。</summary>
        private protected override void ResumeQueueIfIdle(Session session)
        {
            if (session.State != Done || session.Paused || session.Pending.Count == 0) return;
            var batch = TakeBatch(session.Pending);
            if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]), batch[0].SuppressUi);
        }

        /// <summary>
        /// 手动压缩上下文（/compact）：把较早的消息换成模型摘要，写进最近一轮的 transcript，
        /// 下一轮起沿用。运行中拒绝；压缩期间置 Compacting 状态（防止并发触发与误判空闲），
        /// 压缩期间用户又动了会话就丢弃这次结果。摘要调用失败时把真实原因返回给界面。
        /// </summary>
        public async Task<WorkerCompactResult> Compact(string id)
        {
            Session session;
            List<LlmMessage> history;
            int epoch;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return null;
                if (session.State == Running) return new() { Error = "当前轮还在跑，先停止再压缩。" };
                if (session.Compacting) return new() { Error = "正在压缩中，请稍候。" };
                EnsureHistory(session);
                history = BuildHistory(session.Turns);
                epoch = session.UserEpoch;
                session.Compacting = true;
                session.Revision++;
            }
            try
            {
                if (history.Count < 2) return new() { Error = "上下文太短，没有可压缩的部分。" };

                int before = AgentContext.EstimateTokens(history);
                var settings = session.EffectiveSettings();
                var policy = FeatureCatalog.PolicyOf(session.Workspace);
                List<LlmMessage> compacted;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    compacted = await _compactor(new WorkerCompactRequest
                    {
                        Settings = settings,
                        Workspace = session.Workspace,
                        Model = session.Model,
                        Effort = session.Effort,
                        History = history,
                        KeepMessages = policy.CompressKeepMessages,
                        TailTokens = AgentContext.TailTokenBudget(
                            ModelCatalog.ContextLimit(session.Model, settings), policy.CompressKeepTokens)
                    }, timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    AppLog.Warn("手动压缩超时（120 秒）");
                    return new() { Error = "压缩超时（120 秒），模型没响应；稍后可重试。" };
                }
                catch (Exception ex)
                {
                    AppLog.Warn("手动压缩失败：" + ex.Message);
                    return new() { Error = "压缩调用失败：" + ex.Message };
                }

                if (compacted == null || compacted.Count == 0)
                    return new() { Error = "上下文太短，没有可压缩的中间部分。" };

                int after;
                lock (_lock)
                {
                    if (session.State == Running || session.UserEpoch != epoch)
                        return new() { Error = "会话有新动作，本次压缩已丢弃。" };
                    after = ApplyCompacted(session.Turns, compacted, before);
                    if (after < 0) return new() { Error = "没有可压缩的上下文。" };
                    session.ContextTokens = after;
                    session.UserEpoch++;
                    session.Revision++;
                }

                RaiseChanged(id);
                Persist(session);
                return new() { Ok = true, Before = before, After = after, Messages = compacted };
            }
            finally
            {
                lock (_lock)
                {
                    session.Compacting = false;
                    session.Revision++;
                }
                RaiseChanged(id);
            }
        }

        /// <summary>把压缩结果挂到最近一轮，下一轮的 BuildHistory 就以它为准；返回压缩后的估算 token。</summary>
        internal static int ApplyCompacted(List<WorkerTurn> turns, IReadOnlyList<LlmMessage> compacted, int before)
        {
            if (turns == null || turns.Count == 0 || compacted == null) return -1;
            var list = compacted
                .Where(m => m != null && !string.IsNullOrEmpty(m.Content)
                    && !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
                .Select(m => new LlmMessage(m.Role, m.Content))
                .ToList();
            if (list.Count == 0) return -1;
            // 挂到最后一条真实轮次（宿主消息轮 User 为空，压缩结果挂上去界面上看不到）
            var anchor = turns.LastOrDefault(t => !string.IsNullOrEmpty(t.User)) ?? turns[^1];
            anchor.Transcript = list;
            int after = AgentContext.EstimateTokens(list);
            anchor.Notes.Add(new ChatNoteEntry
            {
                Kind = "compact",
                Text = ChatHistory.CompactionNote(before, after, AgentContext.SummaryOf(list))
            });
            return after;
        }

        /// <summary>
        /// 「立即发送」（只发这一条）：从队列摘出该条；正在跑就软打断 + 硬停，本轮停稳后单独发它
        /// （不并队列其余项，被顶替的轮次按 Superseded 显示）；空闲直接发。
        /// </summary>
        public bool SendSingle(string id, int index)
        {
            PendingSend item;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (index < 0 || index >= session.Pending.Count) return false;
                // 正在被编辑（冻结）的条目不发：点了 ✈ 发的也是编辑前的旧正文
                if (session.Pending[index].Held) return false;

                item = session.Pending[index];
                session.Pending.RemoveAt(index);
                session.Paused = false;
                session.UserEpoch++;
                session.Revision++;

                if (session.State == Running)
                {
                    // 软打断让被停轮次标 Superseded（不补「（已停止）」），硬停 + 挂起：停稳后只发这一条
                    session.Interrupt = true;
                    session.SendSingleAfterStop = new PendingSend
                    {
                        Text = item.Text, Tag = item.Tag, ImageModel = item.ImageModel,
                        Attachments = item.Attachments, Context = item.Context, NoticeKind = item.NoticeKind,
                        Auto = item.Auto
                    };
                    session.Cancel?.Cancel();
                    RaiseChanged(id);
                    return true;
                }

                Start(session, item.Tag ?? "task", item.Text, item.ImageModel, item.Attachments, item.Context, NoticeKindOf(item), item.SuppressUi);
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>
        /// 把第 index 条排队改成「立即」：挪到队首；正在跑就软打断（本轮收尾后先发它），
        /// 空闲就直接发。对应 WinForms 排队项的「立即」。
        /// </summary>
        public bool SendNow(string id, int index)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (index < 0 || index >= session.Pending.Count) return false;
                if (session.Pending[index].Held) return false;   // 编辑冻结中，不能插队发出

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
                    // 打断由 Pending 里的即时项驱动（见 ShouldStop），撤回该项后自然不再截断
                    RaiseChanged(id);
                    return true;
                }

                var batch = TakeBatch(session.Pending);
                if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel, MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]), batch[0].SuppressUi);
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>丢掉内存里的会话（正在跑的先停）；对话文件由调用方删。</summary>
        public bool Remove(string id)
        {
            Session session;
            lock (_lock)
            {
                if (!_sessions.Remove(id ?? "", out session)) return false;
                session.Cancel?.Cancel();
            }

            RaiseChanged(id);
            OpenLoop.Service.Web.SessionBoard.Leaving(
                AgentIdentity.IdFor("A", session.Id), LastWords(session));
            return true;
        }

        /// <summary>
        /// Worker 页「转给 Loop」：把勾选轮次原样落成 I 里的新 Loop 会话历史（目标工作区 = Loop 自身工作区），
        /// 返回新会话 id；失败返回 null。与 WinForms TransferToLoop 同一语义。
        /// </summary>
        public string TransferToLoop(string id, IReadOnlyList<ChatEntry> turns)
        {
            if (_loop == null || turns == null || turns.Count == 0) return null;
            Session session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return null;
            }
            try
            {
                return _loop.TransferToLoopAsync(
                    session.Workspace, session.Model, session.Effort, session.Id, turns)
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                AppLog.Warn("转给 Loop 失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// /fork：把到第 upTo 轮（含；-1 = 全部已收尾轮）为止的历史复制进新 Worker 会话，沿用会话工作区与落盘格式。
        /// 返回新会话 id；没有可复制的已收尾轮或源会话不存在返回 null。与 WinForms ForkSession 同一语义。
        /// </summary>
        public string Fork(string id, int upTo)
        {
            Session session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return null;
                EnsureHistory(session);
            }
            string workspace = session.Workspace;
            string chatRoot = OpenLoop.Service.Sessions.SessionModes.IsBot(session.Mode)
                ? ChatHistory.BotRoot(workspace)
                : null;
            // 先把内存轮次落盘再读：收尾的 Persist 可能还没跑（State 先于落盘变 Done）
            try { Persist(session); }
            catch (Exception ex) { AppLog.Warn("分叉前落盘失败：" + ex.Message); }
            List<ChatEntry> entries;
            try
            {
                var source = ChatHistory.Read(workspace, id, chatRoot);
                if (upTo >= 0) source = source.Take(upTo + 1).ToList();
                entries = source.Where(e => e != null && !e.Streaming).ToList();
            }
            catch (Exception ex)
            {
                AppLog.Warn("分叉读历史失败：" + ex.Message);
                return null;
            }
            if (entries.Count == 0) return null;

            string newId = AgentIdentity.IdFor("A", Guid.NewGuid().ToString("N")[..8]);
            try
            {
                lock (_persistGate)
                {
                    ChatHistory.Write(workspace, newId, entries, chatRoot);
                    ChatHistory.Touch(workspace, newId, "分叉 " + DateTime.Now.ToString("HH:mm"), root: chatRoot);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("分叉写历史失败：" + ex.Message);
                return null;
            }
            SessionLineage.Link(new SessionLink
            {
                Id = newId,
                Role = "worker",
                Workspace = workspace,
                SourceId = session.Id,
                SourceRole = "worker",
                SourceWorkspace = workspace,
                Purpose = SessionLineage.Fork
            });
            return newId;
        }

        /// <summary>同工作区有新会话时往当前轮插一条协作提示（宿主消息，下一个 step 边界交给模型）。</summary>
        private void AnnouncePeers(Session session)
        {
            // 调用方持有 _lock
            // 只读本进程板（AnnouncePeers 在会话锁内调用，别在锁里打 HTTP）；
            // 跨板的同伴由 WorkerSessionService 开轮时的 peer-board 技能清单带上。
            var peers = OpenLoop.Service.Web.SessionBoard.Peers(
                session.Workspace, AgentIdentity.IdFor("A", session.Id));
            // 只播报正在跑一轮的会话：会话收尾后登记还要在板上留 30 分钟，
            // 把已经停手的会话当成「新会话已启动」播报出去，别的会话会收到毫无用处的一条提示。
            var fresh = peers.Where(p => p.Active).Where(p => session.PeersAnnounced.Add(p.Id)).ToList();
            if (fresh.Count == 0) return;
            // 播报只是「顺带告知」，落点是宿主消息的 Inbox：下一个 step 边界插进当前轮，模型马上看到。
            // 不标 Immediate —— 会被 ShouldStopRun 当成用户插队，会话一开轮就被自己刚塞进去的
            // 同伴提示截断、收尾后又立刻续跑一轮（F-e5cec5a7）；也不能排在队尾，
            // 长轮次要等整轮跑完才发，多步之后模型仍不知道有同伴在动。
            session.Inbox.Add((OpenLoop.Service.Web.SessionBoard.PeerNotice(
                fresh.Select(p => p.Summary()).ToList()), null, "collab"));
            session.Revision++;
        }

        /// <summary>
        /// 冷启动整理：空闲超过一小时（服务端缓存必然过期）或换了模型时才做，
        /// 且每个会话只做一次——之后只追加，不再改写前缀。
        /// </summary>
        private static void MaybePruneHistory(Session session)
        {
            bool cold = session.ModelChanged
                || (session.LastSavedAt is { } saved && DateTime.UtcNow - saved > IdleBeforePrune);
            if (!cold) return;

            var turn = session.Turns.LastOrDefault(t => t.Transcript is { Count: > 0 });
            if (turn?.Transcript == null) return;

            int changed = HistoryPruner.Prune(turn.Transcript);
            if (changed > 0)
                AppLog.Info($"冷启动整理历史：删除/改写 {changed} 条（换模型={session.ModelChanged}）");
        }

        private static readonly TimeSpan IdleBeforePrune = TimeSpan.FromMinutes(60);

        /// <summary>从历史里拼下一轮要带的消息：以最近一份 transcript 为准。</summary>
        internal static List<LlmMessage> BuildHistory(IReadOnlyList<WorkerTurn> turns)
        {
            for (int i = turns.Count - 1; i >= 0; i--)
            {
                var stored = turns[i].Transcript;
                if (stored == null || stored.Count == 0) continue;

                var list = new List<LlmMessage>();

                // 调用方每次都会把当轮 system 提示词插到最前面；transcript 里存的那份是上一轮的，
                // 带进来就会一轮叠一份（实测第 8 轮已经有 9 份 system，ctx 白涨 5k token）。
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
        /// 没有 transcript 的轮次退回正文。失败轮的正文是接口报错（free-limit、超时等），
        /// 但它的 user 还得留下：连续几次失败后历史整段消失，下一个模型会以为在开新对话。
        /// </summary>
        private static void AppendText(List<LlmMessage> list, WorkerTurn turn)
        {
            if (!string.IsNullOrEmpty(turn?.User)) list.Add(new LlmMessage("user", turn.User));
            if (!string.IsNullOrEmpty(turn?.Assistant) && !ServerNotice.IsNotice(turn.Assistant))
                list.Add(new LlmMessage("assistant", turn.Assistant));
        }

        /// <summary>正文区的执行中提示：并行批次逐行累积（同一行不重复叠加），Step 收尾时整批清空。</summary>
        private static string AppendToolLine(string status, string line)
            => string.IsNullOrEmpty(line) ? status
            : string.IsNullOrEmpty(status) ? line
            : status.Contains(line) ? status
            : status + "\n" + line;

        private protected override void Start(Session session, string tag, string text,
            string imageModel = null, IReadOnlyList<string> attachments = null, string context = null,
            string noticeKind = null, bool suppressUi = false)
        {
            // 调用方持有 _lock
            // 空闲释放过的会话：开轮前按对话文件把历史重建回来，否则 BuildHistory 只看到这一句
            EnsureHistory(session);
            if (!session.HistoryPruned)
            {
                session.HistoryPruned = true;
                MaybePruneHistory(session);
            }
            if (!string.IsNullOrWhiteSpace(imageModel)) session.ImageModel = imageModel;
            List<LlmMessage> history = BuildHistory(session.Turns);
            // 协作提示（agent 自己塞进来的仿用户消息）单独标记：界面折叠成一行、淡黄底，不冒充用户输入
            var turn = new WorkerTurn
            {
                User = text, Streaming = true,
                Model = session.Model,
                Effort = session.Effort,
                ContextLimit = session.ContextLimit,
                Notice = !string.IsNullOrWhiteSpace(noticeKind),
                NoticeKind = noticeKind ?? "",
                // 回调轮：回调全文已回挂到发起轮 Notes，这条用户行只在界面隐藏（模型照常收到回调）
                SuppressUi = suppressUi
            };
            session.Turns.Add(turn);
            session.PromptedThisTurn = false;   // 本轮是否弹过审批/确认（§6.1 资格判据）
            session.ThrottleHitThisTurn = false;   // 限流提示只在本轮内保持（F-4923475c）
            // 普通轮开跑：上一轮留下的「回顾待跑」标记到此作废，免得把普通轮误当成回顾轮而漏掉回顾
            if (!IsSecurityReviewRound(text)) session.SecurityReviewPending = false;
            session.State = Running;
            session.RoundStartedAt = DateTime.UtcNow;
            session.Revision++;
            // 中途快照的节流间隔：开轮时从账本读一次（limit.checkpoint_interval），别每步都去读文件
            session.CheckpointEvery = ChatHistory.CheckpointIntervalOf(session.Workspace);
            // 静默阈值同一口径：开轮读一次，快照投影与看门狗不再读账本
            BeginRound(session);

            // 上一轮的 CTS 一律不 Dispose：它的令牌还握在那一轮的 Task.Run 手里——那边要等
            // Persist（几十 MB 会话文件）与读激活集之后才取 cts.Token，这里 Dispose 会让对方
            // 抛 ObjectDisposedException，被自己的 catch 记成 error，界面就成了
            // 「执行失败：The CancellationTokenSource has been disposed.」
            // （2026-12-14 实测：新消息软打断上一轮，正好撞上写盘极慢，整轮被记成失败）。
            // CTS 不带计时器、不碰 WaitHandle，交 GC 即可。
            var cts = new CancellationTokenSource();
            var ct = cts.Token;
            session.Cancel = cts;
            session.Interrupt = false;

            // 留言板报到：首轮附自我介绍（身份+任务），之后每次开轮只更新「在做的事」。
            OpenLoop.Service.Web.SessionBoard.Opening(
                AgentIdentity.IdFor("A", session.Id), "Worker", session.Workspace, session.Model, text);
            AnnouncePeers(session);
            // 环境缺口（缺 git / 源码过旧）每个会话提示一次：按宿主消息落进队列（noticeKind=host，
            // 与自愈「继续」同一口径），界面折行淡黄底，不冒充用户输入、也不算 agent 自动插入
            if (!session.EnvironmentNoticed)
            {
                session.EnvironmentNoticed = true;
                string notice = OpenLoop.Service.Source.EnvironmentGuide.Notice(
                    OpenLoop.Service.Source.EnvironmentGuide.Cached, session.Workspace);
                if (notice.Length > 0)
                    session.Pending.Add(new PendingSend { Text = notice, Tag = "host", NoticeKind = "host" });
            }

            string id = session.Id;
            // 流式正文只写截掉协议片段后的部分（CutToolCallText），与 LoopView/SideWorkView 的
            // streamBuffer 过滤保持一致；协议原文不能出现在正文里。
            string stream = "";
            // 正文喂进时间线的进度：正文出现即分段，正文之后的思维另起一段折叠区
            int answerLen = 0;
            // 上下文占比：本轮 prompt 估算 + 已生成内容（按增量累加，避免每次 delta 重扫整段）
            int promptTokens = 0, liveTokens = 0;
            // 正文区当前挂的是不是「等待模型响应…」这类首 token 前的进度行：是的话，思维链一动就得撤，
            // 否则状态行一直占着正文（ToolStatusText 非空），ChatFlow 的思维链尾部闪现永远不出现（用户反馈）。
            bool progressStatus = false;
            var request = new WorkerRunRequest
            {
                Settings = session.EffectiveSettings(),
                Workspace = session.Workspace,
                Model = session.Model,
                Effort = session.Effort,
                SessionId = session.Id,
                // Bot 会话：没有协作、没有会话互读（工具连名字都不出现），提示词另加角色附录
                Mode = session.Mode,
                Collab = !Sessions.SessionModes.IsBot(session.Mode) && session.EffectiveSettings().EnableCollab
                    ? this : null,
                SessionReader = Sessions.SessionModes.IsBot(session.Mode) ? null : this,
                // 后台命令由宿主盯着：结束/超时后送回本会话（运行中插进当前轮，空闲另起一轮）
                Background = command => TrackBackground(session, command),
                // 外部 agent 任务（OpenCodeTask / DshTask）：同样后台跑、宿主消息回调
                BackgroundAgent = (task, work) => TrackAgentTask(session, task, work),
                // 运行中到达的宿主消息（后台回调等）：每个 step 边界插进当前轮，不等这一轮收尾
                Inbox = () => TakeInbox(session),
                Tag = tag,
                Text = text,
                Context = context,
                ImageModel = session.ImageModel,
                Attachments = attachments ?? [],
                ImageRow = row =>
                {
                    lock (_lock)
                    {
                        turn.ImageRows.Add(row);
                        session.Revision++;
                    }
                },
                // 调查卡（AskUser）：锚在本会话最后一轮，卡片随会话页渲染。
                // Bot 会话没人看着页面，不给（与 ReadSession 同一口径）。
                Survey = Sessions.SessionModes.IsBot(session.Mode)
                    ? null
                    : () =>
                    {
                        lock (_lock) return (session.Id, session.Turns.Count - 1);
                    },
                History = history,
                Approve = approval => Approve(session, approval, ct),
                ConfirmContinue = message => Ask(session, "continue", "", message, "", "", "", ct) > 0,
                ShouldStop = () => ShouldStopRun(session),
                // 安全动作统计：本轮攒够就收尾发一轮安全回顾（见 FinishSecurity）
                ToolSecurity = (name, args) => TrackSecurity(session, name, args),
                // 本地限流拦下请求：记进会话（Seq 自增），界面轮询时据此弹通知
                Throttled = (throttledModel, perMinute, waited) =>
                {
                    lock (_lock)
                    {
                        session.ThrottleSeq++;
                        session.ThrottleModel = throttledModel;
                        session.ThrottlePerMinute = perMinute;
                        session.ThrottleWaitedMs = (int)Math.Round(waited.TotalMilliseconds);
                        session.ThrottleHitThisTurn = true;
                        session.Revision++;
                    }
                },
                StopSource = () =>
                {
                    lock (_lock)
                    {
                        if (session.Interrupt) return "interrupt";
                        var immediate = session.Pending.FirstOrDefault(p => p.Immediate && !p.Held);
                        if (immediate == null) return null;
                        return immediate.Auto ? "notice-immediate" : "queue-immediate";
                    }
                },
                Started = ctx =>
                {
                    lock (_lock)
                    {
                        session.TraceDirectory = ctx.TraceDirectory;
                        turn.Checkpoint = ctx.Checkpoint;
                        session.ActivationVersion = ctx.ActivationVersion;
                        session.ActivationSummary = ctx.ActivationSummary;
                        session.Revision++;
                    }
                },
                Delta = piece =>
                {
                    lock (_lock)
                    {
                        Signal(session);
                        stream += piece;
                        liveTokens += AgentContext.EstimateTokens(piece);
                        // 正文只放截掉协议片段后的部分：模型边写正文边吐调用原文时，别让协议原文先闪现
                        turn.Assistant = AgentToolCallParser.CutToolCallText(stream);
                        // 正文出来了：等待模型/工具行让位，状态行不再挂「等待模型响应」
                        if (turn.Assistant.Length > 0)
                        {
                            turn.Status = "";
                            progressStatus = false;
                        }
                        if (turn.Assistant.Length > answerLen)
                        {
                            (turn.TimelineRun ??= new RunTimeline()).Answer(turn.Assistant[answerLen..]);
                            answerLen = turn.Assistant.Length;
                        }
                        session.ContextTokens = promptTokens + liveTokens;
                        session.Revision++;
                    }
                },
                Reasoning = piece =>
                {
                    lock (_lock)
                    {
                        Signal(session);
                        turn.Reasoning += piece;
                        liveTokens += AgentContext.EstimateTokens(piece);
                        session.ContextTokens = promptTokens + liveTokens;
                        (turn.TimelineRun ??= new RunTimeline()).Thinking(piece);
                        // 思维链已经在流：撤掉「等待模型响应…」这类进度行，正文区让给思维链尾部闪现
                        if (progressStatus) { turn.Status = ""; progressStatus = false; }
                        session.Revision++;
                    }
                },
                ResetStream = () =>
                {
                    lock (_lock)
                    {
                        stream = "";
                        liveTokens = 0;
                        turn.Assistant = "";
                        turn.Reasoning = "";
                        answerLen = 0;
                        turn.TimelineRun?.DropThinking();
                        session.Revision++;
                    }
                },
                ToolStarted = line =>
                {
                    lock (_lock)
                    {
                        Signal(session);
                        session.ToolsInFlight++;
                        stream = "";
                        turn.Assistant = "";
                        answerLen = 0;
                        // 工具行是真内容：等待模型响应那行不该跟它叠在一起
                        if (progressStatus) { turn.Status = ""; progressStatus = false; }
                        turn.Status = AppendToolLine(turn.Status, line);
                        session.Revision++;
                    }
                },
                // 模型进度（等待响应/上下文压缩）写进执行中提示：首 token 前的长等待不能是空白，
                // 否则用户会把「在压缩/在等模型」当成静默停止（2026-12-01 实测：压缩 2 分钟无提示）。
                // 但只在这一轮还什么都没有时挂：已经有正文/思维链/工具行时，这条进度行会顶掉正文区的
                // 工具行与思维链尾部闪现，用户只看得到「等待模型响应…」（用户反馈）。
                ModelProgress = progress =>
                {
                    lock (_lock)
                    {
                        MarkNotice(session, ReasonerWiring.ProgressLabel(progress));
                        // 只在这一轮还什么都没有时挂进度行：已有正文/思维链/工具行时它会顶掉正文区的
                        // 工具行与思维链尾部闪现，用户就只看得到「等待模型响应…」（用户反馈）。
                        if (turn.Assistant.Length > 0 || turn.Reasoning.Length > 0 || turn.ToolLines.Length > 0
                            || (turn.Status.Length > 0 && !progressStatus))
                            return;
                        turn.Status = ReasonerWiring.ProgressLabel(progress);
                        progressStatus = turn.Status.Length > 0;
                        session.Revision++;
                    }
                },
                Notice = text =>
                {
                    // 连接重试/等待模型这类提示只写界面状态：不落日志就查不出「静默」窗口（2026-12-01 实测 14 分钟空白）
                    if (!string.IsNullOrWhiteSpace(text)) AppLog.Info("会话状态：" + text);
                    lock (_lock)
                    {
                        MarkNotice(session, text);
                        // 通报（等待审批/压缩上下文）不是模型进度行：撤掉进度标记，免得被思维链增量误清
                        progressStatus = false;
                        turn.Status = text ?? "";
                        session.Revision++;
                    }
                },
                ContextTokens = tokens =>
                {
                    lock (_lock)
                    {
                        Signal(session);
                        // 一次模型请求 = 一步：分段按它切（设置项「流式输出样式」）
                        (turn.TimelineRun ??= new RunTimeline()).Step();
                        promptTokens = tokens;
                        liveTokens = 0;
                        session.ContextTokens = tokens;
                        // 这次请求确实带上了已交给本轮的宿主消息：算送达，收尾时不再放回队列
                        session.InboxHanded.Clear();
                        session.Revision++;
                    }
                },
                Step = step =>
                {
                    lock (_lock)
                    {
                        Signal(session);
                        session.ToolsInFlight = 0;
                        turn.Steps++;
                        turn.Ms += step.DurationMs;
                        string line = step.DisplayLine;
                        turn.ToolLines = string.IsNullOrEmpty(turn.ToolLines) ? line : turn.ToolLines + "\n" + line;
                        turn.ToolCounts ??= new(StringComparer.Ordinal);
                        turn.ToolCounts[step.Tool ?? ""] = turn.ToolCounts.GetValueOrDefault(step.Tool ?? "") + 1;
                        turn.AddToolDetail(step.DetailLine);
                        (turn.TimelineRun ??= new RunTimeline()).Tool(line);
                        // 一批工具收尾：正文区的执行中提示整批清除（并行批次也是一起清）
                        turn.Status = "";
                        progressStatus = false;
                        session.Revision++;
                    }
                    // 中途快照：整轮可能跑十几二十分钟，只在收尾落盘的话进程一崩就整段丢失。
                    // 按账本间隔节流（对话文件可能几十 MB，每步都写会拖慢运行）。
                    Checkpoint(session);

                    // 留言板进度：同工作区的其他会话据此看这一步改了什么、成没成
                    string note = step.DisplayLine.Replace(" >> ", "");
                    if (!string.IsNullOrEmpty(step.Summary)) note += " → " + step.Summary;
                    OpenLoop.Service.Web.SessionBoard.Working(AgentIdentity.IdFor("A", session.Id), note);
                }
            };

            _ = Task.Run(async () =>
            {
                // 这一轮先落盘再开跑（与 Loop 侧「发消息即 SaveLoopChat」同一口径）：
                // 用户请求与「运行中」状态都在历史里，进程中途崩了至少不丢这条需求。
                // 放在后台任务里是因为 Start 的调用方持有 _lock，写几十 MB 的文件不该压在里面。
                Persist(session);

                // 长命令（Shell / 技能脚本）在 A 进程里跑：壳那边的 SlowCommand 事件传不过来，
                // 按会话接在这条异步流上，界面状态行才有「命令仍在执行…（已 N 秒）」。
                ProcessRunner.Progress.Value = line =>
                {
                    lock (_lock)
                    {
                        turn.Status = line ?? "";
                        session.Revision++;
                    }
                };

                WorkerRunResult result;
                try
                {
                    // 激活集本地只读（读写分离）：不再依赖 I 在线。
                    // I 掉线/换版时不再「按全部关闭运行」——那份 harness 就在工作区里，A 自己读得到。
                    try
                    {
                        request.Activation = OpenLoop.Service.Loop.LocalActivation.Read(request.Workspace);
                        if (request.Activation?.Activation == null)
                            AppLog.Warn("工作区还没有激活集，本轮按全部关闭运行：" + request.Workspace);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("读取激活集失败：" + ex.Message);
                    }

                    result = await _runner(request, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    result = new WorkerRunResult
                    {
                        Outcome = "stopped",
                        FinalAnswer = ServerNotice.Stopped
                    };
                }
                catch (Exception ex)
                {
                    AppLog.Error("Worker 会话失败", ex);
                    result = new WorkerRunResult { Outcome = "error", ErrorMessage = ex.Message, FinalAnswer = ex.Message };
                }
                finally
                {
                    ProcessRunner.Progress.Value = null;
                }

                // 免费额度自愈：拿到结果的第一个动作，早于 DrainSpool、锁内整理、连续失败护栏、队列续发、
                // 安全回顾、标题、留言板。这里是一圈未观察的 Task，任一处抛异常都会把自愈整段吞掉，
                // 日志里只留一句错误、没有判定行（与 Loop 侧同一处踩坑，2026-12-10 / 12-11 连续三次实测）。
                bool freeLimitRecovering = FreeLimitRecovery.Recover("Worker", id, session.Workspace, result.Outcome,
                    result.ErrorMessage,
                    string.IsNullOrWhiteSpace(turn.Model) ? session.Model : turn.Model,
                    () => UserEpochOf(id),
                    text => Send(id, "task", text, noticeKind: "host"));

                if (_loop != null)
                {
                    try
                    {
                        await _loop.DrainSpoolAsync(request.Workspace).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("运行证据入账失败：" + ex.Message);
                    }
                }

                // 顶层兜底：从锁内整理到收尾落盘，任何一处抛异常都不能静默——这里是一圈未观察的 Task，
                // 吞掉之后只剩「会话停在运行中」，日志里连一行原因都没有（与 Loop 侧同口径）。
                // 自愈已在上面跑过，这一层只保证落盘、状态复位与原因留痕。
                // 收尾阶段（F-faa3863c）：catch 只记「收尾失败」时看不出卡在哪一步；只记阶段名，不改调用时序
                string stage = "整理本轮结果";
                try
                {
                string failedModel = null;
                bool startedNext = false;
                bool suggestSwitch = false;
                List<SecurityEvent> securityEvents = null;
                // 本轮撞出更小的真实上限（错误文案学回来的）要在锁外读盘，读完在锁内落到会话上。
                int learnedLimit = LearnedLimitFor(session);
                lock (_lock)
                {
                    // 安全回顾只统计这一轮的动作：下面的 Start 会为下一轮清空，所以一进来就先摘走
                    securityEvents = TakeSecurityEvents(session);
                    turn.Streaming = false;
                    turn.Status = "";
                    turn.Steps = result.Steps > turn.Steps ? result.Steps : turn.Steps;
                    turn.ModelSteps = turn.TimelineRun?.StepCount ?? turn.ModelSteps;
                    // 软打断（「立即」插队）不像用户停止：下一轮紧跟着就是那条消息，空正文不补「（已停止）」
                    turn.Superseded = session.Interrupt || session.Pending.Exists(p => p.Immediate && !p.Held);
                    turn.Assistant = result.Outcome switch
                    {
                        "error" => FailedText(result.ErrorMessage),
                        // 被打断的轮次保留已经流出来的正文，否则用户前面看到的输出会凭空消失；
                        // 护栏柔性收尾的说明（含原因与已执行步骤）必须原样留下——它是用户判断要不要继续的唯一依据
                        "stopped" => ServerNotice.StoppedAnswer(result.FinalAnswer, turn.Assistant, turn.Superseded),
                        _ => result.FinalAnswer ?? turn.Assistant
                    };
                    turn.Failed = result.Outcome == "error";
                    turn.FinishReason = result.FinishReason;
                    turn.Transcript = result.Transcript as List<LlmMessage> ?? result.Transcript?.ToList();
                    // 只折这一轮新产生的提示（带到达步号）：transcript 前面是整段历史，从 0 扫会把前几轮折过的再折一遍
                    ChatHistory.AppendSystemHintNotes(turn.Notes, result.SystemHints);
                    // 本轮自动压缩过：留一条宿主消息（摘要在折叠区里，与手动 /compact 同一形态）。
                    // 带步锚点：界面把它插在压缩发生的那一步之后、切开思维链；手动 /compact 没有步号，仍落整轮末尾。
                    if (result.Compaction is { } compaction)
                        turn.Notes.Add(new ChatNoteEntry
                        {
                            Kind = "compact",
                            Text = ChatHistory.CompactionNote(compaction.Before, compaction.After, compaction.Summary,
                                compaction.Omitted),
                            Step = compaction.Step > 0 ? compaction.Step : null
                        });
                    turn.Timeline = turn.TimelineRun?.Render() ?? turn.Timeline;
                    if (turn.TimelineRun != null) turn.TimelineRun.FeedAnswerTail(turn.Assistant);
                    turn.Phases = PhasesOf(turn, RunTimeline.StyleOf(session.EffectiveSettings().StreamStyle));

                    session.Steps = result.Steps;
                    session.Outcome = result.Outcome;
                    session.Cost = result.Cost;
                    session.ContextTokens = result.ContextTokens ?? session.ContextTokens;
                    // 学到更小的真实上限就下调：界面占用占比与下一次压缩都按它算（只降不升）
                    if (learnedLimit > 0 && (session.ContextLimit <= 0 || learnedLimit < session.ContextLimit))
                        session.ContextLimit = learnedLimit;
                    session.State = result.Outcome is "ok" or "budget" ? Done : Interrupted;
                    session.Revision++;

                    // 用这一轮实际发出去的模型（同 Loop 侧）：session.Model 可能在本轮跑动期间被换掉
                    failedModel = string.IsNullOrWhiteSpace(turn.Model) ? session.Model : turn.Model;

                    // 连续失败护栏：同会话同模型连着失败到阈值时只落一条宿主提示建议换模型（F-4fc80a94）；
                    // 成功轮在下面清掉计数。判定与 Worker/Loop 两侧共用 ServerNotice.FailureGate。
                    // opencode 免费模型正在让 ConnMan 换节点时不计数：换节点要时间，3 次就劝换模型会把自愈掐断。
                    if (result.Outcome == "error")
                    {
                        if (!freeLimitRecovering)
                            suggestSwitch = ServerNotice.FailureGate.RecordFailure(id, failedModel, result.ErrorMessage);
                    }
                    else
                        ServerNotice.FailureGate.RecordSuccess(id);

                    // 已交给本轮、但没换来下一次请求的宿主消息（模型正好在这一步收尾）：放回队列，别让回调静默消失
                    RequeueUnsent(session);

                    // 失败轮（接口报错/额度耗尽）不收尾排队：等有新输入激活会话后队列才按规则继续。
                    // 例外是宿主自己排的「继续」（免费额度自愈）：它就是这次失败的重试动作，而且常在收尾
                    // 还没跑完时就排进来（会话仍是运行中），压住就再没人取它（429 后收不到继续）。
                    bool hostContinue = session.Pending.FirstOrDefault(p => !p.Held)?.NoticeKind == "host";
                    if (!session.Paused && session.Pending.Count > 0
                        && (result.Outcome != "error" || hostContinue))
                    {
                        var batch = TakeBatch(session.Pending);
                        if (batch.Count > 0)
                        {
                            startedNext = true;
                            Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel, MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]),
                                batch[0].SuppressUi);
                        }
                    }

                    // 「立即发送」顶替的轮次：停稳后只发那一条。
                    // 这是用户显式点的操作，不像「失败轮自动续发队列」——哪怕被顶替的那轮
                    // 以 error 收尾（额度/接口错误），用户要发的这条也不能被静默吞掉：
                    // 它已从 Pending 里摘出，不发就等于消息凭空消失（2026-12-09「立即发送点了无效」）。
                    var sendSingle = session.SendSingleAfterStop;
                    session.SendSingleAfterStop = null;
                    if (sendSingle != null)
                    {
                        startedNext = true;
                        Start(session, sendSingle.Tag ?? "task", sendSingle.Text, sendSingle.ImageModel,
                            sendSingle.Attachments, sendSingle.Context, NoticeKindOf(sendSingle),
                            sendSingle.SuppressUi);
                    }
                }

                // 免费额度自愈已在拿到 result 的第一时间处理（见上，早于 DrainSpool 与锁内整理）
                // 收尾里的旁支（安全回顾 / 兜底标题 / 留言板）任何一处抛异常都会让后面的 Persist 与
                // RaiseChanged 一起断掉，会话在壳里就永远停在「运行中」——这里只有一圈未观察的 Task。
                try
                {
                    // 安全回顾评估（锁外）：本轮动过手就发一轮回顾；回顾轮自己不会再触发（防无限循环）
                    // 传 None 不传本轮的 ct：这一轮收尾期间可能已续发下一轮，收尾用的令牌不该跟着新轮走
                    stage = "安全回顾";
                    FinishSecurity(session, securityEvents, turn.User, result.Outcome, CancellationToken.None);

                    // 免费额度耗尽（429）时不打标题模型（省额度），但标题不能一直空着：
                    // 这一轮只落兜底标题，下一次成功轮再正常生成
                    stage = "自动标题";
                    MaybeAutoTitle(session,
                        useModel: result.Outcome != "error" || !ServerNotice.IsFreeLimit(result.ErrorMessage));

                    // 轮次结果记进状态消息（正常/停止/失败都记）：紧接着开下一轮时 Start 会再追加一条「开始」
                    stage = "留言板收尾";
                    OpenLoop.Service.Web.SessionBoard.RoundEnded(
                        AgentIdentity.IdFor("A", session.Id), result.Outcome, result.ErrorMessage, result.FinalAnswer);

                    // 这一轮收尾了：在留言板上改回空闲（紧接着开了下一轮的话 Start 已重新标成运行中）
                    if (!startedNext)
                        OpenLoop.Service.Web.SessionBoard.Finished(AgentIdentity.IdFor("A", session.Id));
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Worker 轮后处理失败（{stage}）：" + ex.Message);
                }

                // 免费额度自愈已在本轮收尾最前面处理（见上）
                stage = "落盘与通知";
                RaiseChanged(id);
                Persist(session);

                // 真实任务评测（docs/DESIGN-HARNESS-EVOLUTION.md §6.2）：只在 A/B 模式 + 本轮合格时，
                // 轮末后台异步拍终点快照；不阻塞收尾、不打扰用户。
                TryEvalEndSnapshot(session, turn, result.Outcome);
                // B 面（评测会话）：首轮完成后投评测请求，评测轮完成后解析结论写报告（§6.6）
                AfterEvalTurn(session, turn, result.Outcome);

                // 连续失败到阈值：在失败轮落一条宿主提示建议换模型（不新开一轮，避免再撞同一堵墙）。
                if (suggestSwitch)
                    NoteHost(id, "同一模型已连续失败 " + ServerNotice.FailureGate.SuggestSwitchAfter
                        + " 次，建议换一个模型再试（用底部模型下拉切换后发送，或等额度窗口重置）。");

                // 本轮把命令交给了运行时的后台（随会话清理被杀、不会回调）：提醒模型改用 background=true，
                // 否则它会照着运行时那句「完成后会回来」向用户承诺一个不存在的回调。
                if (!string.IsNullOrWhiteSpace(result.NativeBackground) && !session.BackgroundWarned)
                {
                    session.BackgroundWarned = true;
                    EnqueueAuto(id, OpenLoop.Core.OpenCode.NativeBackground.Warning(result.NativeBackground),
                        "host", immediate: false);
                }
                }
                catch (Exception ex)
                {
                    AppLog.Error($"Worker 轮收尾失败（阶段：{stage}）：{ex.GetType().Name}: {ex.Message}", ex);
                    // 收尾炸了也不能让会话永远停在「运行中」：状态复位 + 落盘无论如何都要走
                    try
                    {
                        lock (_lock)
                        {
                            turn.Streaming = false;
                            turn.Status = "";
                            session.State = Interrupted;
                            session.Revision++;
                        }
                        RaiseChanged(id);
                        Persist(session);
                    }
                    catch (Exception inner)
                    {
                        AppLog.Error("Worker 轮收尾复位失败", inner);
                    }
                }
            });
        }

        /// <summary>
        /// 后台命令交给宿主盯：结束或超时后把结果送回会话。
        /// 会话正在跑这一轮就把结果插进当前轮（下一个 step 边界喂给模型）——等这一轮收尾再另起一轮，
        /// 结果往往已经过期（实测：48 秒的测试回调排了 12 分钟，之后又白跑一整轮）。
        /// 会话空闲才另起一轮；已删除的会话丢弃结果（进程还在跑，但没有可送回的会话了）。
        /// </summary>
        private void TrackBackground(Session session, OpenLoop.Core.Tools.Builtin.BackgroundCommand command)
        {
            lock (_lock)
            {
                // 发起轮下标记在命令上：回调到达时会话可能已经空闲（发起轮早收尾），
                // Deliver 据此把回调回挂到那一轮的 Notes 显示，而不是另起一条堆在会话底部。
                command.AttachOrigin(session.Turns.Count - 1);
                session.Background.Add(command);
                session.Revision++;
            }
            RaiseChanged(session.Id);

            _ = Task.Run(async () =>
            {
                string text;
                try
                {
                    text = await command.WaitAsync();
                }
                catch (Exception ex)
                {
                    text = "【后台回调】" + command.Label + " 收尾失败：" + ex.Message;
                }

                if (command.TimedOut)
                {
                    // 超时只是不再自动回报：进程还在跑，清单里留到它真正退出（界面标「已超时仍在跑」）
                    _ = Task.Run(async () =>
                    {
                        await command.WaitForExitAsync();
                        lock (_lock)
                        {
                            session.Background.Remove(command);
                            session.Revision++;
                        }
                        RaiseChanged(session.Id);
                    });
                }
                else
                {
                    lock (_lock)
                    {
                        // 已被界面「强制结束」：KillBackground 已经移除并回报宿主消息，这里不再重复
                        if (command.Killed) return;
                        session.Background.Remove(command);
                        session.Revision++;
                    }
                }

                if (!Deliver(session.Id, text, command.Label, command.OriginTurnIndex)) return;
                RaiseChanged(session.Id);
            });
        }

        /// <summary>
        /// 外部 agent 任务（OpenCodeTask / DshTask）交给宿主盯：登记进后台清单，立即受理，
        /// 跑完/超时后把结果作为宿主消息送回会话（与后台命令同一套 Deliver）。
        /// </summary>
        private AgentToolResult TrackAgentTask(Session session, OpenLoop.Core.Tools.Builtin.BackgroundAgentTask task,
            Func<CancellationToken, Task<string>> work)
        {
            lock (_lock)
            {
                task.AttachOrigin(session.Turns.Count - 1);
                session.AgentTasks.Add(task);
                session.Revision++;
            }
            RaiseChanged(session.Id);

            _ = Task.Run(async () =>
            {
                string text;
                try
                {
                    text = await work(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    text = "【后台回调】" + task.Label + " 收尾失败：" + ex.Message;
                }
                lock (_lock)
                {
                    session.AgentTasks.Remove(task);
                    session.Revision++;
                }
                if (!Deliver(session.Id, text, task.Label, task.OriginTurnIndex)) return;
                RaiseChanged(session.Id);
            });

            return AgentToolResult.Accepted(
                $"已交给宿主在后台执行（{task.Label}）。这是受理确认，不是执行结果："
                + $"完成或超时（{task.TimeoutSeconds} 秒）后会以宿主消息回到本会话（本轮还在跑就直接插进本轮，本轮已收尾则另起一轮）。"
                + "在结果回来之前，不要宣称任务已经完成。",
                task.Label);
        }

        /// <summary>
        /// 强制结束一条后台命令（侧栏「后台」页右键菜单）：杀掉进程树、从清单移除，
        /// 并以宿主消息告知会话（跳过 TrackBackground 的自动回调）。找不到返回 false。
        /// </summary>
        public bool KillBackground(string id, long startedAtMs)
        {
            OpenLoop.Core.Tools.Builtin.BackgroundCommand target;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                target = session.Background.FirstOrDefault(c => c.StartedAtMs == startedAtMs);
                if (target == null) return false;
                session.Background.Remove(target);
                target.Kill();
                session.Revision++;
            }
            RaiseChanged(id);
            string text = "【后台回调】" + target.Label + " 已被强制结束（PID " + target.Pid + "）。";
            if (!Deliver(id, text, target.Label, target.OriginTurnIndex)) return true;
            RaiseChanged(id);
            return true;
        }

        /// <summary>
        /// 宿主消息的落点：正在跑就插进当前轮（见 <see cref="Session.Inbox"/>）；
        /// 空闲则把回调回挂到「发起它的那一轮」的 Notes——界面仍显示在发起轮答复之后，
        /// 不再另起一条独立轮堆在会话底部（用户反馈：后台回调堆积在会话底部）。
        /// 返回 false = 会话已不存在。
        /// </summary>
        /// <param name="label">非空 = 某个后台命令的结果：模型侧据此销掉「已受理未完成」的挂起项。</param>
        /// <param name="originTurnIndex">发起轮在 <see cref="Session.Turns"/> 里的下标（-1 = 未知，退回另起一轮）。</param>
        internal bool Deliver(string id, string text, string label = null, int originTurnIndex = -1)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (session.State == Running)
                {
                    session.Inbox.Add((text, label, "background"));
                    session.Revision++;
                    return true;
                }
                // 空闲：回调显示回挂到「发起它的那一轮」的 Notes——界面不再另起一条独立轮堆在底部；
                // 模型照常要收到回调（另起一条 SuppressUi 轮喂给模型，其用户行在界面隐藏）。
                if (label != null && originTurnIndex >= 0)
                {
                    EnsureHistory(session);
                    if (originTurnIndex < session.Turns.Count)
                    {
                        var origin = session.Turns[originTurnIndex];
                        int step = origin.TimelineRun?.StepCount ?? origin.Steps;
                        origin.Notes.Add(new ChatNoteEntry { Text = text, Kind = "background", Step = step });
                        session.Revision++;
                        RaiseChanged(id);
                    }
                }
            }
            // 回调轮（用户行隐藏，模型照常收到；正文/工具步骤照常显示）
            return EnqueueAuto(id, text, "background", immediate: false, suppressUi: true);
        }

        /// <summary>
        /// 把待插的宿主消息交给当前轮（每个 step 边界问一次）。交出去的消息记在 InboxHanded：
        /// 只有真正发出下一次模型请求才算送达，收尾时仍未送达的要放回队列（见 <see cref="RequeueUnsent"/>）。
        /// </summary>
        private List<LlmMessage> TakeInbox(Session session)
        {
            lock (_lock)
            {
                if (session.Inbox.Count == 0) return null;
                var texts = session.Inbox.ToList();
                session.Inbox.Clear();
                session.InboxHanded.AddRange(texts);
                session.Revision++;
                var turn = session.Turns.LastOrDefault();
                if (turn != null)
                {
                    // 宿主消息只落宿主提示行（界面折成一行、淡黄底），不冒充工具调用行；
                    // 同时记下到达时这一轮已经开始的模型请求数：界面据此把它插在对应那一步之后，
                    // 而不是全堆到整轮答复末尾（用户反馈：新步在上面产生、回调全积在底部）。
                    int step = turn.TimelineRun?.StepCount ?? 0;
                    foreach (var (text, _, kind) in texts)
                        turn.Notes.Add(new ChatNoteEntry { Text = text, Kind = kind ?? "background", Step = step });
                }
                return texts.Select(t => new LlmMessage("user", t.Text) { BackgroundLabel = t.Label }).ToList();
            }
        }

        /// <summary>
        /// 收尾时把还没送出去的宿主消息放回队列：本轮已结束，不能再插回这一轮；
        /// 既包括「已交给本轮、但没来得及换来下一次请求」的，也包括刚落到 Inbox 还没被取走的
        /// （回调线程可能在收尾前一刻才看到 Running）。
        /// </summary>
        private static void RequeueUnsent(Session session)
        {
            var texts = new List<(string Text, string Label, string Kind)>(session.InboxHanded.Count + session.Inbox.Count);
            texts.AddRange(session.InboxHanded);
            texts.AddRange(session.Inbox);
            session.InboxHanded.Clear();
            session.Inbox.Clear();
            // 这些消息这回没送进模型：随轮次的显示也一起撤掉，下一轮按宿主提示重新落一条
            var requeued = new HashSet<string>(texts.Select(t => t.Text ?? ""), StringComparer.Ordinal);
            session.Turns.LastOrDefault()?.Notes.RemoveAll(n => requeued.Contains(n.Text ?? ""));
            foreach (var (text, _, _) in texts)
                session.Pending.Add(new PendingSend
                {
                    Text = text, Tag = "background", Auto = true, NoticeKind = "background",
                    // 这些本来就是「运行中插进当前轮」的回调：界面显示留在发起轮的 Notes 里，
                    // 重新排队时用户行隐藏，避免同一条回调显示两遍
                    SuppressUi = true
                });
        }

        /// <summary>失败轮的正文：只写失败原因，跑了几步看思维链区（与 Loop 侧同一文案）。</summary>
        private static string FailedText(string error)
            => ServerNotice.FailedPrefix + error;

        /// <summary>
        /// 往对话里落一条宿主提示（noticeKind=host）：只写进已有轮次的 Notes，不新开一轮、不进模型上下文。
        /// 额度耗尽这类「再试也是同一堵墙」的结论用它——自愈发「继续」会真的再打一次模型。
        /// </summary>
        internal bool NoteHost(string id, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                // 释放过的会话落 Notes 前先重建历史（否则 Notes 落在空表上会被下一次 Persist 丢掉）
                EnsureHistory(session);
                var turn = session.Turns.LastOrDefault();
                if (turn != null)
                {
                    // 运行中插入的宿主提示带步锚点：界面把它插在对应步之后并切开思维链；
                    // 轮末提示（未运行）不带步号，仍排整轮末尾
                    int? step = turn.Streaming ? turn.TimelineRun?.StepCount ?? 0 : null;
                    turn.Notes.Add(new ChatNoteEntry { Text = text, Kind = "host", Step = step });
                    session.Revision++;
                }
                else
                {
                    // 一轮都没有（理论上不会走到）：只能按宿主提示排队，界面仍是折行淡黄底
                    session.Pending.Add(new PendingSend { Text = text, Tag = "host", NoticeKind = "host" });
                    session.Revision++;
                }
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>会话的用户动作计数；会话已不存在返回 null（免费额度自愈据此收工）。</summary>
        private int? UserEpochOf(string id)
        {
            lock (_lock) return _sessions.TryGetValue(id ?? "", out var session) ? session.UserEpoch : null;
        }

        /// <summary>按时间线切段投影；没有采集数据（旧会话）时沿用已有分段，别把落盘的分段抹掉。</summary>
        private static List<WorkerPhase> PhasesOf(WorkerTurn turn, PhaseStyle style)
        {
            // 带步锚点的宿主消息（上下文压缩、后台回调、同伴播报）：在它的下一步边界强制分段，
            // 提示才能插在思维链中间，后面的思维另起折叠区（用户要求：凡步后插入的宿主消息都要切开）
            var splitAt = turn.Notes?.Where(n => n.Step is > 0)
                .Select(n => n.Step.Value + 1).ToList();
            var phases = turn.TimelineRun?.RenderPhases(style, splitAt)
                .Select(p => new WorkerPhase { Step = p.Step, StepSpan = p.StepSpan, Thinking = p.Thinking, Answer = p.Answer }).ToList()
                ?? turn.Phases ?? [];
            // 失败/停止轮的正文是接口提示而不是模型说过的话：挂到末段，否则被分段的正文顶掉、用户看不到报错
            if (phases.Count > 0 && !turn.Streaming && ServerNotice.IsNotice(turn.Assistant))
                phases[^1].Answer = turn.Assistant;
            return phases;
        }

        /// <summary>
        /// 流式期间的中途快照：整轮可能跑十几二十分钟，只在收尾落盘的话进程中途崩了就整段丢失。
        /// 按 <see cref="Session.CheckpointEvery"/> 节流（账本 limit.checkpoint_interval），与 Loop 侧同一口径。
        /// </summary>
        private void Checkpoint(Session session)
        {
            if (session.Turns.Count == 0) return;
            if (DateTime.UtcNow - session.LastCheckpointAt < session.CheckpointEvery) return;
            Persist(session);
        }

        /// <summary>
        /// 进程要退出时的兜底：把还在跑的轮次立刻落一次（已收尾的轮次早就写过了）。
        /// 父进程消失后 A 只活 1 秒，别指望下一次中途快照。
        /// </summary>
        public void PersistRunning()
        {
            List<Session> running;
            lock (_lock) running = _sessions.Values.Where(s => s.State == Running).ToList();
            foreach (var session in running)
            {
                try
                {
                    Persist(session);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("退出前保存会话失败（" + session.Id + "）：" + ex.Message);
                }
            }
        }

        /// <summary>把会话的轮次写到 chats/（与旧版 App 同一个文件格式）。</summary>
        private protected override void Persist(Session session)
        {
            // 空闲释放期间 Turns 是空的：这里写盘会把对话文件写短甚至删掉（F-37d32f82）。
            // 任何要动历史的入口都已先 EnsureHistory，走到这里仍是释放态就说明只是快照/收尾路径，跳过。
            if (session.HistoryReleased) return;
            List<ChatEntry> entries;
            string workspace;
            string id;
            int steps;
            // Bot 会话落盘在工作区（跟着工作区搬迁），Worker 会话仍在 %APPDATA%
            string chatRoot = OpenLoop.Service.Sessions.SessionModes.IsBot(session.Mode)
                ? ChatHistory.BotRoot(session.Workspace)
                : null;

            lock (_lock)
            {
                workspace = session.Workspace;
                id = session.Id;
                // 步数取「已完成轮」与「正在跑的这轮」的较大者：中途快照也让列表显示真实进度（与 Loop 同口径）
                steps = Math.Max(session.Steps, session.Turns.LastOrDefault()?.Steps ?? 0);
                session.LastCheckpointAt = DateTime.UtcNow;
                entries = session.Turns.Select(t => new ChatEntry
                {
                    User = t.User,
                    Assistant = t.Assistant,
                    Reasoning = t.Reasoning,
                    ToolLines = t.ToolLines,
                    ToolDetails = t.ToolDetails?.ToList() ?? [],
                    Timeline = t.TimelineRun?.Render() ?? t.Timeline,
                    // 写盘时的分段档位：SlimForStorage 据此判 step-tools 档的 Timeline 能否重建（null=旧文件）
                    StreamStyle = RunTimeline.StyleOf(session.EffectiveSettings().StreamStyle).ToString(),
                    Phases = PhasesOf(t, RunTimeline.StyleOf(session.EffectiveSettings().StreamStyle))
                        .Select(p => new ChatPhaseEntry
                        {
                            Step = p.Step, StepSpan = p.StepSpan, Thinking = p.Thinking, Answer = p.Answer
                        }).ToList(),
                    Steps = t.Steps,
                    ModelSteps = t.TimelineRun?.StepCount ?? t.ModelSteps,
                    Ms = t.Ms,
                    Superseded = t.Superseded,
                    Notice = t.Notice,
                    NoticeKind = t.NoticeKind,
                    SuppressUi = t.SuppressUi,
                    Notes = t.Notes?.ToList(),
                    ImageRows = t.ImageRows?.ToList(),
                    // 每一轮实际用的模型/强度（开轮时抄下来的）：写会话当前值会让换模型前后的轮次
                    // 全被记成同一个，ModelChanged 与「这一轮用的什么」都失真。
                    Model = t.Model,
                    Effort = t.Effort,
                    // 中途快照：这一轮还在跑，读回来据此区分「跑到一半崩了」与「真的什么都没产出」
                    Streaming = t.Streaming,
                    Messages = t.Transcript?
                        .Select(m => new ChatMessageEntry { Role = m.Role, Content = m.Content })
                        .ToList(),
                    ToolCounts = t.ToolCounts is { Count: > 0 } ? new Dictionary<string, int>(t.ToolCounts, StringComparer.Ordinal) : null,
                    Cost = t.Cost,
                    Checkpoint = t.Checkpoint
                }).ToList();
            }

            if (entries.Count == 0)
            {
                // 撤回全部轮次后这条会话就没有对话了：别留文件，也别再登进索引
                lock (_persistGate) ChatHistory.Delete(workspace, id, chatRoot);
                return;
            }

            lock (_persistGate)
            {
                ChatHistory.Write(workspace, id, entries, chatRoot);
                ChatHistory.Touch(workspace, id, null, steps, root: chatRoot);
            }
        }

        /// <summary>
        /// 收尾后自动起标题并写回 chats/index.json：Web / Puppet 建的会话没有壳，标题只能在这里生成
        /// （壳的手动「总结标题」仍可覆盖）。已有真标题与用户手动改过的不动；占位标题（「转交 09:05」）
        /// 与空标题都可以覆盖。失败按预算重试，用尽后用首条需求兜底——不能让会话永远停在占位名上。
        /// </summary>
        private void MaybeAutoTitle(Session session, bool useModel = true, bool force = false)
        {
            // 共用实现在 SessionHostBase.AutoTitle（与 Loop 同一份）：这里只注入 Worker 的两处角色差异——
            // 标题存在 chats 索引（Bot 是工作区独立索引），写回后按 Worker 身份通知留言板。
            string chatRoot = OpenLoop.Service.Sessions.SessionModes.IsBot(session.Mode)
                ? ChatHistory.BotRoot(session.Workspace)
                : null;
            string workspace = session.Workspace;
            string id = session.Id;
            Func<bool> hasTitle = () =>
            {
                // 占位标题（「转交 09:05」「分叉 11:20」「HarnessConfigPrompt 10:00」）不算已有标题：
                // 与 Loop 的 Seed 同一口径，否则这类会话永远停在占位名上。
                var entry = ChatHistory.Index(chatRoot).FirstOrDefault(e => e.Id == id);
                return entry != null && (entry.TitleManual || !SessionTitles.NeedsTitle(entry.Title));
            };
            AppSettings settings = session.EffectiveSettings();
            AutoTitle(session, settings, useModel, hasTitle, title =>
            {
                ChatHistory.Touch(workspace, id, title, root: chatRoot);
                OpenLoop.Service.Web.SessionBoard.TitleChanged(AgentIdentity.IdFor("A", id), title);
            }, force);
        }

        /// <summary>标题左侧重算图标：用当前模型强制重新生成标题（与 WinForms SummarizeTitleAsync 同一口径）。</summary>
        public WorkerSessionSnapshot Retitle(string id)
        {
            Session session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return null;
            }
            MaybeAutoTitle(session, force: true);
            return Get(id);
        }

        private ApprovalDecision Approve(Session session, ApprovalRequest request, CancellationToken ct)
        {
            var settings = session.EffectiveSettings();
            var (outside, sensitive) = WorkspacePermissions.Get(session.Workspace);
            if (settings.AutoApprove) return ApprovalDecision.AllowOnce;
            if (request.Kind == ApprovalKind.OutsideWorkspace && (outside || settings.AllowOutsideWorkspace))
                return ApprovalDecision.AllowOnce;
            if (request.Kind == ApprovalKind.SensitiveAction && (sensitive || settings.AllowSensitiveActions))
                return ApprovalDecision.AllowOnce;

            return Ask(session, "approval", request.Kind == ApprovalKind.OutsideWorkspace ? "outside" : "sensitive",
                request.Text, request.Tool, request.Detail, request.Reason, ct) switch
            {
                2 => ApprovalDecision.AllowAlways,
                1 => ApprovalDecision.AllowOnce,
                _ => ApprovalDecision.Deny
            };
        }

        /// <summary>把问题挂进会话快照，等界面调用 <see cref="ResolvePrompt"/>；60 秒没人答就按拒绝。</summary>
        private int Ask(Session session, string kind, string category, string text, string tool, string detail,
            string reason, CancellationToken ct)
        {
            var prompt = new Prompt
            {
                Id = Guid.NewGuid().ToString("N")[..6],
                Kind = kind,
                Category = category,
                Text = text,
                Tool = tool,
                Detail = detail,
                Reason = reason
            };

            lock (_lock)
            {
                session.Prompts.Add(prompt);
                session.PromptedThisTurn = true;
                session.Revision++;
            }
            RaiseChanged(session.Id);

            try
            {
                return prompt.Decision.Task.Wait(TimeSpan.FromSeconds(60), ct)
                    ? prompt.Decision.Task.Result
                    : 0;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            finally
            {
                lock (_lock)
                {
                    session.Prompts.Remove(prompt);
                    session.Revision++;
                }
                RaiseChanged(session.Id);
            }
        }

        /// <summary>安全回顾要问用户的问题：与审批框同一套界面（Category=security），1/2 = 处理，0 = 暂不处理或超时。</summary>
        private protected override int AskSecurity(Session session, string text, CancellationToken ct)
            => Ask(session, "confirm", SecurityReview.PromptCategory, text, "", "", "", ct);

        /// <summary>同一批只取同类消息：宿主消息（Auto / NoticeKind）与用户消息绝不合并进同一轮；编辑中的不取。</summary>
        private static List<PendingSend> TakeBatch(List<PendingSend> pending)
        {
            var first = pending.FirstOrDefault(p => !p.Held);
            if (first == null) return new List<PendingSend>();
            bool immediate = first.Immediate;
            bool notice = IsNotice(first);
            var batch = pending.Where(p => !p.Held && p.Immediate == immediate && IsNotice(p) == notice).ToList();
            foreach (var item in batch) pending.Remove(item);
            return batch;
        }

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
        private WorkerSessionSnapshot snapshot(Session session)
        {
            int perMinute = CallRate.PerMinute(session.Model);
            if (perMinute <= 0) perMinute = session.ThrottlePerMinute;
            // 限流等待开始/结束要让客户端换帧：正文可能一字未变（Revision 不动），
            // 客户端会因为 304 / 版本未变直接丢掉这一帧，「工作中…↔限流中…」就永远不翻。
            // 命中过一次的轮次里一直算「限流中」：等待窗口只有几秒，只按等待态显示等于看不到（F-4923475c）。
            bool waiting = CallRate.IsWaiting(session.Model)
                || (session.State == Running && session.ThrottleHitThisTurn);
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
            Mode = session.Mode,
            EvalRole = session.EvalRole,
            EvalCaseId = session.EvalCaseId,
            EvalWorkspace = session.EvalWorkspace,
            Workspace = session.Workspace,
            BrowserIdleMinutes = LoopAppLayout.IdleMinutes(session.Workspace),
            StepsHint = OpenLoop.Core.Store.FeatureCatalog.StepsHintOf(session.Workspace),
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
            Title = session.Title,
            Outcome = session.Outcome,
            Cost = session.Cost,
            ContextTokens = session.ContextTokens,
            ContextLimit = session.ContextLimit > 0
                ? session.ContextLimit
                : OpenLoop.Service.Models.ModelCatalog.ContextLimit(session.Model, session.EffectiveSettings()),
            ContextOverride = session.ContextOverride,
            // 步数取「已完成轮」与「正在跑的这轮」的较大者：列表徽标与详情页在跑时也显示真实进度
            Steps = CollabStatus.EffectiveSteps(session.Steps, session.Turns.LastOrDefault()?.Steps ?? 0),
            TotalSteps = TotalStepsFor(session),
            RoundSeconds = session.RoundSeconds,
            LastActiveAt = new DateTimeOffset(DateTime.SpecifyKind(session.LastSignalAt, DateTimeKind.Utc)),
            ActivationVersion = session.ActivationVersion,
            ActivationSummary = session.ActivationSummary,
            Live = true,
            Waiting = session.Background.Count + session.AgentTasks.Count,
            CollabWaiting = CollabWaitingOf(session.Id),
            BackgroundTasks = BackgroundTasksOf(session),
            SilentSeconds = session.SilentSeconds,
            Sleeping = session.Sleeping,
            // 评测资格的快照级输入只在会话级算一次（HarnessMode 读盘、eval ref 列表一次 for-each-ref），与轮数无关
            Turns = EvalTurnsOf(session),
            HistoryReleased = session.HistoryReleased,
            ReleasedTurns = session.HistoryReleased ? session.ReleasedTurns : 0,
            Pending = session.Pending.Select(p => p.Text).ToList(),
            PendingAuto = session.Pending.Select(p => p.Auto).ToList(),
            PendingNotice = session.Pending.Select(p => NoticeKindOf(p) ?? "").ToList(),
            PendingImmediate = session.Pending.Select(p => p.Immediate).ToList(),
            PendingTag = session.Pending.Select(p => p.Tag).ToList(),
            Parent = ParentOf(session.Id),
            Purpose = PurposeOf(session.Id),
            ThrottleSeq = session.ThrottleSeq,
            ThrottleModel = session.ThrottleModel,
            ThrottlePerMinute = perMinute,
            ThrottleWaitedMs = session.ThrottleWaitedMs,
            ThrottleWaiting = CallRate.IsWaiting(session.Model),
            ThrottleRemaining = CallRate.Remaining(session.Model, perMinute),
            ThrottleSkipSeconds = (int)Math.Ceiling(CallRate.SkipRemaining(session.Model).TotalSeconds),
            SecurityNoticeSeq = session.SecurityNoticeSeq,
            SecurityNotice = session.SecurityNotice,
            Prompts = session.Prompts.Select(p => new WorkerPromptView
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
    }
}
