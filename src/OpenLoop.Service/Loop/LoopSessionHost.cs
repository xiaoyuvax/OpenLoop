using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Media;
using OpenLoop.Service.Models;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;
using Session = OpenLoop.Service.Sessions.HostSession<OpenLoop.Service.Loop.LoopTurn>;
using PendingSend = OpenLoop.Service.Sessions.PendingSend;
using Prompt = OpenLoop.Service.Sessions.HostPrompt;

namespace OpenLoop.Service.Loop
{
    /// <summary>Loop 会话的一轮。字段与 <see cref="WorkerSessionHost"/> 的 WorkerTurn 共用 <see cref="Sessions.SessionTurn"/>，只保留角色差异。</summary>
    public sealed class LoopTurn : Sessions.SessionTurn
    {
        /// <summary>分段投影：正文出现前的思维/工具一段，正文之后又出现思维另起一段（空 = 旧行为）。</summary>
        public List<LoopPhase> Phases { get; set; } = [];
    }

    /// <summary>一轮里的一段：（本段思维与工具过程，本段正文）。</summary>
    public sealed class LoopPhase : Sessions.SessionPhase
    {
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

        public string Outcome { get; set; }
        public decimal? Cost { get; set; }
        public int? ContextTokens { get; set; }
        public int ContextLimit { get; set; }

        /// <summary>用户显式选过的窗口（0=自动）：Web 详情页的下拉显示它，而不是生效窗口
        /// （生效值可能是学到的猜测，每轮会变，不在选项里）。</summary>
        public int ContextOverride { get; set; }

        public int Steps { get; set; }

        /// <summary>全会话累计步数（各轮工具步数之和，回调轮不算）：表格视图的「步数」列用它，与详情页同一口径。</summary>
        public int TotalSteps { get; set; }

        /// <summary>本轮已跑的秒数（不在跑时 0）：「工作中…」指示行据此显示「N 步 · M 分钟」。</summary>
        public int RoundSeconds { get; set; }

        /// <summary>会话开始时间（首次登账那一刻，从 loops.json 读回）；详情页显示「开始」。</summary>
        public DateTimeOffset StartedAt { get; set; }

        /// <summary>最近一次真实输出的时刻：表格视图「活动时间」列（与 WinForms 同义）。</summary>
        public DateTimeOffset LastActiveAt { get; set; }
        public string Parent { get; set; }

        /// <summary>派生用途（lineage：fork / btw / collab …）：界面据此区分分叉与旁路图标。</summary>
        public string Purpose { get; set; } = "";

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
        public List<LoopTurn> Turns { get; set; } = [];

        /// <summary>
        /// 轮次已因空闲（limit.session_idle）释放到磁盘：Turns 为空不代表没有历史，
        /// 壳/网页据此不把空 Turns 当成「历史被删」，需要时按对话文件重建（F-37d32f82）。
        /// </summary>
        public bool HistoryReleased { get; set; }

        /// <summary>释放前内存里有几轮（HistoryReleased 时给列表/详情显示规模用）。</summary>
        public int ReleasedTurns { get; set; }
        public List<string> Pending { get; set; } = [];
        public List<bool> PendingAuto { get; set; } = [];
        public List<string> PendingNotice { get; set; } = [];
        public List<bool> PendingImmediate { get; set; } = [];
        public List<string> PendingTag { get; set; } = [];
        public List<LoopPromptView> Prompts { get; set; } = [];
    }

    /// <summary>
    /// Loop 会话宿主：拥有会话、队列与运行状态，跑在 I 进程里，不依赖任何界面。
    /// 结构逐件对齐 WorkerSessionHost（壳只是轮询视图，跨进程用 revision 轮询）。
    /// </summary>
    public sealed partial class LoopSessionHost : OpenLoop.Service.Sessions.CollabHostBase<LoopTurn>
    {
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

        /// <summary>
        /// Loop 的读边界本来就含配置目录（LoopScope.Create 放行 %APPDATA%\OpenLoop），
        /// 读它查 /complain 现场（落盘会话、整目录日志）不是越权：不算「工作区外访问」，
        /// 免得每轮排查都白烧一次安全回顾（F-c6ec15f3）。写仍按 Write 信号统计。
        /// </summary>
        private protected override IReadOnlyCollection<string> SelfDataRoots => [Runtime.AppPaths.DataRoot];

        /// <summary>有会话正在跑（/bus/restart 忙时拒绝）。</summary>
        public bool IsBusy
        {
            get
            {
                lock (_lock) return _sessions.Values.Any(s => s.State == Running);
            }
        }

        /// <summary>内存中活动会话的轮次 Checkpoint（快照清理时按引用保留，F-5540e2be）。</summary>
        public IEnumerable<string> ActiveCheckpoints()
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

        /// <summary>按对话文件把轮次投影进 session.Turns（Create 冷启动与空闲释放后的 HydrateTurns 共用这一份）。</summary>
        private static void AppendEntries(Session session, IReadOnlyList<ChatEntry> entries)
        {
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
                    SuppressUi = entry.SuppressUi,
                    // 轮内宿主消息（后台回调 / 压缩摘要）随对话落盘：不读回来，重开 Loop 会话后这段回调就整段消失
                    Notes = entry.Notes ?? [],
                    ImageRows = entry.ImageRows ?? [],
                    // 撤回快照：读回来才能撤回重启前的旧轮（F-5540e2be）
                    Checkpoint = entry.Checkpoint ?? "",
                    Reasoning = entry.Reasoning ?? "",
                    ToolLines = entry.ToolLines ?? "",
                    ToolDetails = entry.ToolDetails?.ToList() ?? [],
                    Timeline = entry.Timeline ?? "",
                    Phases = entry.Phases?.Select(p => new LoopPhase
                    {
                        Step = p?.Step ?? 0,
                        StepSpan = p?.StepSpan ?? 0,
                        Thinking = p?.Thinking ?? "",
                        Answer = p?.Answer ?? ""
                    }).ToList() ?? [],
                    Steps = entry.Steps,
                    ModelSteps = ChatHistory.ModelStepsOf(entry.ModelSteps, entry.Phases),
                    Ms = entry.Ms,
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
            => AppendEntries(session, ChatHistory.Read(session.Workspace, session.Id));

        public LoopSessionSnapshot Create(string workspace, string model, string effort,
            Func<AppSettings> settings, string id = null, bool autoTitle = true)
        {
            var session = new Session
            {
                Id = string.IsNullOrWhiteSpace(id) ? AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]) : id,
                Workspace = workspace ?? "",
                Model = model ?? "",
                Effort = effort ?? "",
                Settings = settings ?? (() => new AppSettings())
            };

            var entries = ChatHistory.Read(session.Workspace, session.Id);
            AppendEntries(session, entries);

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
                var configured = session.Settings();
                session.ContextLimit = ModelCatalog.ContextLimit(session.Model, configured);
                // 下拉显示用户选过的档位（覆盖），不是生效窗口：学到的上限每轮会变
                session.ContextOverride = ModelCatalog.OverriddenLimit(session.Model, configured);
            }
            catch (Exception ex)
            {
                AppLog.Warn("计算上下文上限失败：" + ex.Message);
            }

            // 冷启动（Web 打开旧会话）：标题在 loops.json 里，快照也要带，否则页头丢标题
            var ledger = LoopLedgerList()
                .FirstOrDefault(i => LoopLedger.SamePath(i.Workspace, session.Workspace)
                                     && string.Equals(i.Id, session.Id, StringComparison.Ordinal));
            session.Title = ledger.Title;
            // 开始时间取账本里首次登账那一刻（旧账本没有这一项就留建会话时刻）：详情页「开始」
            if (ledger.StartedAt != default) session.StartedAt = ledger.StartedAt;

            lock (_lock) _sessions[session.Id] = session;
            // 老会话从来没有标题（自动总结只在收尾时试过、失败就放弃）：打开时补一次。
            // 已有真标题的不动，MaybeAutoTitle 内部按预算与 hasTitle 判断。
            if (autoTitle && session.Turns.Count > 0 && Worker.SessionTitles.NeedsTitle(session.Title))
                MaybeAutoTitle(session);
            // 留言板上建立本会话唯一的状态消息（角色/工作区/模型/标题）：同工作区的会话据此知道它是谁
            OpenLoop.Service.Web.SessionBoard.Created(
                AgentIdentity.IdForLoop(session.Id, session.Workspace), "Loop", session.Workspace, session.Model, session.Title);
            // I 重启后会话是懒建的：上次登记的协作监测在这里接着跑（与 A 侧 ResumeCollab 同语义）
            ResumeCollab(session.Id, session.Workspace);
            return snapshot(session);
        }

        /// <summary>
        /// Worker 页「转给 Loop」：把勾选的轮次落成新 Loop 会话的历史（目标工作区 = Loop 自身工作区），
        /// 登记 loops.json 与衍生关系。新会话不建内存态：用户打开时走 Create 从历史懒建（与 WinForms TransferToLoop 同语义）。
        /// </summary>
        public string TransferFromWorker(string sourceWorkspace, string model, string effort, string sourceId,
            IReadOnlyList<ChatEntry> turns)
        {
            if (turns == null || turns.Count == 0) return null;
            string target = Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(target)) return null;
            string id = AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]);
            try
            {
                ChatHistory.Write(target, id, turns);
                LoopLedgerTouch(target, id, turns.LastOrDefault()?.Steps ?? 0,
                    "转交 " + DateTime.Now.ToString("HH:mm"));
            }
            catch (Exception ex)
            {
                AppLog.Warn("转给 Loop 落历史失败：" + ex.Message);
                return null;
            }
            SessionLineage.Link(new SessionLink
            {
                Id = id,
                Role = "loop",
                Workspace = target,
                SourceId = sourceId ?? "",
                SourceRole = "worker",
                SourceWorkspace = sourceWorkspace ?? "",
                Purpose = SessionLineage.Transfer
            });
            return id;
        }

        /// <summary>
        /// /fork：把到第 upTo 轮（含；-1 = 全部已收尾轮）为止的历史复制进新 Loop 会话，沿用会话工作区与落盘格式。
        /// 返回新会话 id；没有可复制的已收尾轮或源会话不存在返回 null。与 WinForms ForkLoop 同一语义。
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
            // 先把内存轮次落盘再读：收尾的 Persist 可能还没跑（State 先于落盘变 Done）
            try { Persist(session); }
            catch (Exception ex) { AppLog.Warn("分叉前落盘失败：" + ex.Message); }
            List<ChatEntry> entries;
            try
            {
                var source = ChatHistory.Read(workspace, id);
                if (upTo >= 0) source = source.Take(upTo + 1).ToList();
                entries = source.Where(e => e != null && !e.Streaming).ToList();
            }
            catch (Exception ex)
            {
                AppLog.Warn("分叉读历史失败：" + ex.Message);
                return null;
            }
            if (entries.Count == 0) return null;

            string newId = AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]);
            try
            {
                lock (_persistGate)
                {
                    ChatHistory.Write(workspace, newId, entries);
                    LoopLedgerTouch(workspace, newId, entries.Sum(e => e.Steps),
                        "分叉 " + DateTime.Now.ToString("HH:mm"), seed: true);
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
                Role = "loop",
                Workspace = workspace,
                SourceId = session.Id,
                SourceRole = "loop",
                SourceWorkspace = workspace,
                Purpose = SessionLineage.Fork
            });
            return newId;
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
                    // 测试临时工作区（.openloop\tmp\temp 下）不补进列表：collab/探针测试会话残留，
                    // 即使目录还在也不该显示（F-b974e732）
                    if (OpenLoop.Service.Storage.ChatHistory.IsTempWorkspace(entry.Workspace)) continue;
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

        /// <summary>
        /// 起一个自动核验会话（自动核验开关触发）：可见、可中止，立刻登进壳的 [Loop] 列表。
        /// </summary>
        public LoopSessionSnapshot StartAutoVerify(string workspace, string model, string effort, string title, string prompt)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(prompt)) return null;
            var created = Create(workspace, model, effort, () => AppSettings.Load());
            if (created == null || string.IsNullOrWhiteSpace(created.Id)) return created;
            try
            {
                LoopLedgerTouch(workspace, created.Id, 0, string.IsNullOrWhiteSpace(title) ? null : title);
            }
            catch (Exception ex)
            {
                AppLog.Warn("自动核验会话登记 loops.json 失败：" + ex.Message);
            }
            EnqueueAuto(created.Id, prompt, "host");
            return created;
        }

        public bool SetModel(string id, string model, string effort = null)
        {
            Func<AppSettings> settings;
            string currentModel;
            string switchNotice = null;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                EnsureHistory(session);
                string previousModel = session.Model;
                string previousEffort = session.Effort;
                session.Model = model ?? session.Model;
                if (effort != null) session.Effort = effort;
                // 换模型要留痕：下一轮起就是新模型了，用户得知道「从哪个换到了哪个」。
                // 同一值重复设置不算换（下拉框刷新会反复调），会话还没有轮次也没什么可说明的。
                if (session.Turns.Count > 0)
                    switchNotice = Worker.WorkerSessionHost.ModelSwitchNotice(
                        previousModel, session.Model, previousEffort, session.Effort);
                session.UserEpoch++;
                session.Revision++;
                settings = session.Settings;
                currentModel = session.Model;
            }

            // 上限随模型走：换模型时重算一次（读设置在锁外，别把磁盘 IO 带进全局锁）
            int limit;
            int overridden = 0;
            try
            {
                var configured = settings?.Invoke();
                limit = ModelCatalog.ContextLimit(currentModel, configured);
                overridden = ModelCatalog.OverriddenLimit(currentModel, configured);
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
            if (switchNotice != null)
            {
                Session target = null;
                lock (_lock) _sessions.TryGetValue(id ?? "", out target);
                if (target != null) NoteHost(target, switchNotice);
            }

            RaiseChanged(id);
            return true;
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

            RaiseChanged(id);
            return true;
        }

        /// <summary>恢复自动续跑：队列里有东西就立刻发下一条。</summary>
        public bool Resume(string id)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                EnsureHistory(session);
                session.Paused = false;
                session.UserEpoch++;
                session.Revision++;

                // 只在空闲时补发；判空后再取 batch[0]
                if (session.State != Running)
                {
                    var batch = TakeBatch(session.Pending);
                    if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                        MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]), batch[0].SuppressUi);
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
        /// 「立即发送」（只发这一条）：从队列摘出该条；正在跑就软打断 + 硬停，本轮停稳后单独发它。
        /// </summary>
        public bool SendSingle(string id, int index)
        {
            PendingSend item;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                EnsureHistory(session);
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
                    session.Interrupt = true;
                    session.StopSource = "queue-immediate";
                    session.SendSingleAfterStop = new PendingSend
                    {
                        Text = item.Text, Tag = item.Tag, ImageModel = item.ImageModel,
                        Attachments = item.Attachments, Context = item.Context, NoticeKind = item.NoticeKind,
                        Auto = item.Auto, SuppressUi = item.SuppressUi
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

        /// <summary>把第 index 条排队改成「立即」：挪到队首；正在跑就软打断；空闲就直接发。</summary>
        public bool SendNow(string id, int index)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                EnsureHistory(session);
                if (index < 0 || index >= session.Pending.Count) return false;
                if (session.Pending[index].Held) return false;   // 编辑冻结中，不能插队发出

                var item = session.Pending[index];
                session.Pending.RemoveAt(index);
                session.Pending.Insert(0, new PendingSend
                {
                    Text = item.Text, Tag = item.Tag, Immediate = true, Context = item.Context,
                    ImageModel = item.ImageModel, Attachments = item.Attachments,
                    NoticeKind = item.NoticeKind, Auto = item.Auto, SuppressUi = item.SuppressUi
                });
                session.Paused = false;
                session.UserEpoch++;
                session.Revision++;

                if (session.State == Running)
                {
                    // 打断由 Pending 里的即时项驱动（见 ShouldStopRun），撤回该项后自然不再截断
                    RaiseChanged(id);
                    return true;
                }

                var batch = TakeBatch(session.Pending);
                if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                    MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]), batch[0].SuppressUi);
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
                session.StopSource = "shutdown";
                session.Cancel?.Cancel();
            }

            RaiseChanged(id);
            OpenLoop.Service.Web.SessionBoard.Leaving(
                OpenLoop.Core.Agent.AgentIdentity.IdForLoop(session.Id, session.Workspace), LastWords(session));
            return true;
        }

        /// <summary>
        /// 滞后宿主提示（「改进此页」这类先告知、等用户选模型的入口）：只追加进 I 的会话历史并落盘，
        /// 不触发模型轮；壳不写对话正文，只写壳侧内存会被 I 的 Persist 整表覆盖掉（F-c6368ade）。
        /// </summary>
        public LoopSessionSnapshot AppendNotice(string id, string text, string tag = "host")
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string resolved = ResolveId(id ?? "");
            lock (_lock)
            {
                if (!_sessions.TryGetValue(resolved, out var session)) return null;
                EnsureHistory(session);
                session.Turns.Add(new LoopTurn
                {
                    User = text,
                    Assistant = "",
                    Notice = true,
                    NoticeKind = string.IsNullOrWhiteSpace(tag) ? "host" : tag
                });
                session.Revision++;
                Persist(session);
            }
            RaiseChanged(resolved);
            return Get(resolved);
        }

        /// <summary>把 agent 自动插的提示（协作监测汇报、私信、自愈「继续」）按「立即」入队。</summary>
        public bool EnqueueAuto(string id, string text, string tag = "collab")
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string resolved = ResolveId(id ?? "");
            lock (_lock)
            {
                if (!_sessions.TryGetValue(resolved, out var session)) return false;
                // 自动插入的提示不是用户动作，不动 UserEpoch：免费额度自愈拿它判「用户动过会话」，
                // 协作监测心跳每两分钟插一条，会把正等 ConnMan 换节点的恢复直接取消掉（与 Worker 同口径）。
                session.Pending.Insert(0, new PendingSend
                {
                    Text = text, Tag = string.IsNullOrWhiteSpace(tag) ? "collab" : tag,
                    Immediate = true, Auto = true
                });

                // 用户停止过（Paused）的会话不因 agent 自动插的提示自己动起来：消息留在队列，
                // 等新的用户输入激活它（与 WorkerSessionHost.EnqueueAuto 同一口径）。
                if (session.State != Running && !session.Paused)
                {
                    var batch = TakeBatch(session.Pending);
                    if (batch.Count > 0) Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                        MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]), batch[0].SuppressUi);
                }
                session.Revision++;
            }

            RaiseChanged(resolved);
            return true;
        }

        /// <summary>
        /// 各种写法归一成会话 id：新 id 本来就是 I- 形态；板短 id（I-xxx / A-xxx 剥前缀）、
        /// 旧 loop- 前缀、裸短 id 都能对上会话。先精确、再按剥前缀后的裸 id 回查
        /// loop- / I- 两种表键形态（F-4609a2f3）。
        /// </summary>
        private string ResolveId(string id)
        {
            lock (_lock)
            {
                if (_sessions.ContainsKey(id)) return id;
                string bare = AgentIdentity.Bare(id);
                foreach (string candidate in new[] { bare, "loop-" + bare, "I-" + bare, "A-" + bare })
                    if (_sessions.ContainsKey(candidate)) return candidate;
                return bare;
            }
        }

        /// <summary>同一批只取同类消息：宿主消息（Auto / NoticeKind）与用户消息绝不合并进同一轮；编辑中的不取。</summary>
        private static List<PendingSend> TakeBatch(List<PendingSend> pending)
        {
            var first = pending.FirstOrDefault(p => !p.Held);
            if (first == null) return [];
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

        /// <summary>失败轮的正文：只写失败原因（与 Worker 侧同一文案）。</summary>
        internal static string FailedText(string error)
            => ServerNotice.FailedPrefix + error;

        /// <summary>会话的用户动作计数；会话已不存在返回 null（免费额度自愈据此收工）。</summary>
        internal int? UserEpochOf(string id)
        {
            lock (_lock) return _sessions.TryGetValue(id ?? "", out var session) ? session.UserEpoch : null;
        }

        /// <summary>
        /// 往对话里落一条宿主提示（noticeKind=host）：只写进已有轮次的 Notes，不新开一轮、不进模型上下文。
        /// 额度耗尽这类「再试也是同一堵墙」的结论用它——自愈发「继续」会真的再打一次模型。
        /// </summary>
        internal bool NoteHost(Session session, string text)
        {
            if (string.IsNullOrWhiteSpace(text) || session == null) return false;
            lock (_lock)
            {
                EnsureHistory(session);
                var turn = session.Turns.LastOrDefault();
                if (turn == null) return false;
                // 运行中插入的宿主提示带步锚点：界面把它插在对应步之后并切开思维链；
                // 轮末提示（未运行）不带步号，仍排整轮末尾
                int? step = turn.Streaming ? turn.TimelineRun?.StepCount ?? 0 : null;
                turn.Notes.Add(new ChatNoteEntry { Text = text, Kind = "host", Step = step });
                session.Revision++;
            }

            RaiseChanged(session.Id);
            return true;
        }

        /// <summary>按时间线切段投影；没有采集数据（旧会话）时沿用已有分段。</summary>
        private static List<LoopPhase> PhasesOf(LoopTurn turn, PhaseStyle style)
        {
            // 带步锚点的宿主消息（上下文压缩、后台回调、同伴播报）：在它的下一步边界强制分段，
            // 提示才能插进思维链中间，后面的思维另起折叠区（用户要求：凡步后插入的宿主消息都要切开）
            var splitAt = turn.Notes?.Where(n => n.Step is > 0)
                .Select(n => n.Step.Value + 1).ToList();
            var phases = turn.TimelineRun?.RenderPhases(style, splitAt)
                .Select(p => new LoopPhase
                {
                    Step = p.Step, StepSpan = p.StepSpan, Thinking = p.Thinking, Answer = p.Answer
                }).ToList()
                ?? turn.Phases ?? [];
            // 失败/停止轮的正文是接口提示：挂到末段，否则被分段的正文顶掉、用户看不到报错
            if (phases.Count > 0 && !turn.Streaming && ServerNotice.IsNotice(turn.Assistant))
                phases[^1].Answer = turn.Assistant;
            return phases;
        }

        /// <summary>快照里的后台任务：真实后台命令 + 外部 agent 任务 + 正在跑的协作监测（内部项，界面不显示进程/日志）。</summary>
        private List<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> BackgroundTasksOf(Session session)
        {
            var tasks = session.Background.Select(c => c.View()).ToList();
            tasks.AddRange(session.AgentTasks.Select(t => t.View()));
            tasks.AddRange(CollabBackgroundOf(session.Id));
            return tasks;
        }

        private LoopSessionSnapshot brief(Session session) => new()
        {
            Id = session.Id,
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
                : ModelCatalog.ContextLimit(session.Model, session.Settings()),
            // 步数取「已完成轮」与「正在跑的这轮」的较大者：列表与详情在跑时也显示真实进度
            Steps = CollabStatus.EffectiveSteps(session.Steps, session.Turns.LastOrDefault()?.Steps ?? 0),
            TotalSteps = TotalStepsFor(session),
            RoundSeconds = session.RoundSeconds,
            StartedAt = session.StartedAt,
            LastActiveAt = new DateTimeOffset(DateTime.SpecifyKind(session.LastSignalAt, DateTimeKind.Utc)),
            Live = true,
            Waiting = session.Background.Count,
            CollabWaiting = CollabWaitingOf(session.Id),
            BackgroundTasks = BackgroundTasksOf(session),
            SilentSeconds = session.SilentSeconds,
            Sleeping = session.Sleeping,
            Parent = ParentOf(session.Id),
            Purpose = PurposeOf(session.Id)
        };

        private LoopSessionSnapshot snapshot(Session session)
        {
            int perMinute = OpenLoop.Core.Reasoning.CallRate.PerMinute(session.Model);
            if (perMinute <= 0) perMinute = session.ThrottlePerMinute;
            // 限流等待开始/结束要让客户端换帧：正文可能一字未变（Revision 不动），
            // 客户端会因为 304 / 版本未变直接丢掉这一帧，「工作中…↔限流中…」就永远不翻。
            // 命中过一次的轮次里一直算「限流中」：等待窗口只有几秒，只按等待态显示等于看不到（F-4923475c）
            bool waiting = OpenLoop.Core.Reasoning.CallRate.IsWaiting(session.Model)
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
            Workspace = session.Workspace,
            BrowserIdleMinutes = LoopAppLayout.IdleMinutes(session.Workspace),
            StepsHint = FeatureCatalog.StepsHintOf(session.Workspace),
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
                : ModelCatalog.ContextLimit(session.Model, session.Settings()),
            ContextOverride = session.ContextOverride,
            // 与 brief() 同口径：跑的这轮按 turn.Steps 报，否则列表/详情在跑时显示 0 步
            Steps = CollabStatus.EffectiveSteps(session.Steps, session.Turns.LastOrDefault()?.Steps ?? 0),
            TotalSteps = TotalStepsFor(session),
            // 与 brief() / Worker 全量快照同口径：漏了这一项，Loop 的「工作中…」胶囊只有步数没有历时
            RoundSeconds = session.RoundSeconds,
            StartedAt = session.StartedAt,
            LastActiveAt = new DateTimeOffset(DateTime.SpecifyKind(session.LastSignalAt, DateTimeKind.Utc)),
            Live = true,
            Waiting = session.Background.Count,
            CollabWaiting = CollabWaitingOf(session.Id),
            BackgroundTasks = BackgroundTasksOf(session),
            SilentSeconds = session.SilentSeconds,
            Sleeping = session.Sleeping,
            Parent = ParentOf(session.Id),
            Purpose = PurposeOf(session.Id),
            Turns = session.Turns.Select(t => new LoopTurn
            {
                User = t.User,
                // 与壳侧（ChatStore.Save）同一口径：空白正文补说明，正在跑的轮次留原样；
                // 被「立即」顶替的轮次与协作提示轮留空（用户只看思考区），不补说明。
                Assistant = t.Streaming || t.Superseded || t.Notice ? t.Assistant : ChatHistory.AssistantFor(t.Assistant, t.Steps),
                Superseded = t.Superseded,
                Reasoning = t.Reasoning,
                ToolLines = t.ToolLines,
                ToolDetails = t.ToolDetails?.ToList() ?? [],
                Timeline = t.TimelineRun?.Render() ?? t.Timeline,
                Phases = PhasesOf(t, RunTimeline.StyleOf(session.Settings().StreamStyle)),
                Steps = t.Steps,
                ModelSteps = t.TimelineRun?.StepCount ?? t.ModelSteps,
                Ms = t.Ms,
                Streaming = t.Streaming,
                Failed = t.Failed,
                Status = t.Status,
                Checkpoint = t.Checkpoint,
                FinishReason = t.FinishReason,
                Notice = t.Notice,
                NoticeKind = t.NoticeKind,
                SuppressUi = t.SuppressUi,
                // 轮内宿主消息（后台回调 / 压缩摘要）：与 Worker 快照同口径投影，否则 Loop 会话里这些提示不显示
                Notes = t.Notes?.ToList(),
                ImageRows = t.ImageRows?.ToList() ?? []
            }).ToList(),
            HistoryReleased = session.HistoryReleased,
            ReleasedTurns = session.HistoryReleased ? session.ReleasedTurns : 0,
            Pending = session.Pending.Select(p => p.Text).ToList(),
            PendingAuto = session.Pending.Select(p => p.Auto).ToList(),
            PendingNotice = session.Pending.Select(p => NoticeKindOf(p) ?? "").ToList(),
            PendingImmediate = session.Pending.Select(p => p.Immediate).ToList(),
            PendingTag = session.Pending.Select(p => p.Tag).ToList(),
            ThrottleSeq = session.ThrottleSeq,
            ThrottleModel = session.ThrottleModel,
            ThrottlePerMinute = perMinute,
            ThrottleWaitedMs = session.ThrottleWaitedMs,
            ThrottleWaiting = waiting,
            SecurityNoticeSeq = session.SecurityNoticeSeq,
            SecurityNotice = session.SecurityNotice,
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
    }
}
