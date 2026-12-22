using ChatFlow;
using OpenLoop.Core.Messages;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Storage;

namespace OpenLoop.App.Remote
{
    /// <summary>远端会话的一轮投影的最小接口：Worker/Loop 快照的轮次字段同形状，映射逻辑共用这一份。</summary>
    public interface IRemoteTurn
    {
        string User { get; }
        string Assistant { get; }
        string Reasoning { get; }
        string ToolLines { get; }

        /// <summary>与 ToolLines 逐条对应的完整调用文本（参数不省略）；旧会话为空列表。</summary>
        IReadOnlyList<string> ToolDetails { get; }
        string Timeline { get; }
        int Steps { get; }

        /// <summary>本轮已开始的模型请求数（界面「一步」口径，与折叠头的「第 N 步」同源）。</summary>
        int ModelSteps { get; }
        long Ms { get; }
        bool Streaming { get; }
        bool Notice { get; }
        string NoticeKind { get; }
        bool Superseded { get; }
        bool SuppressUi { get; }
        string Status { get; }
        string Checkpoint { get; }
        List<LlmMessage> Transcript { get; }
        List<(int Step, int StepSpan, string Thinking, string Answer)> PhasePairs { get; }

        /// <summary>这一轮中途插进来的宿主消息（后台回调等）：界面单独折行显示；Step = 到达时已完成的步数（0 = 无锚点）。</summary>
        IReadOnlyList<(string Text, string Kind, int? Step)> Notes { get; }

        /// <summary>正文区的图片行（ImageRow 工具写入）：界面按网格展示，旧会话为空。</summary>
        IReadOnlyList<ChatImageRowEntry> ImageRows { get; }

        /// <summary>Worker 侧的真实任务评测资格（Loop 无此概念，保持默认）。</summary>
        bool EvalEligible => false;
        int EvalTurnIndex => -1;
    }

    /// <summary>远端会话快照的最小接口：轮次清单 + 审批 prompts + 排队投影。</summary>
    public interface IRemoteSnapshot
    {
        int Revision { get; }
        string State { get; }

        /// <summary>正在跑的那一轮实际用的模型/强度/上下文窗口（空模型 = 没在跑）；详情页据此显示。</summary>
        string ActiveModel { get; }
        string ActiveEffort { get; }
        int ActiveContextLimit { get; }

        /// <summary>本轮已跑的秒数（不在跑时 0）：「工作中…」指示行显示「N 步 · M 分钟」。</summary>
        int RoundSeconds { get; }
        string Outcome { get; }
        decimal? Cost { get; }
        int? ContextTokens { get; }
        string TraceDirectory { get; }
        IReadOnlyList<IRemoteTurn> Turns { get; }
        IReadOnlyList<string> Pending { get; }
        IReadOnlyList<bool> PendingAuto { get; }
        IReadOnlyList<string> PendingNotice { get; }
        IReadOnlyList<bool> PendingImmediate { get; }
        IReadOnlyList<string> PendingTag { get; }
        IReadOnlyList<IRemotePrompt> Prompts { get; }

        /// <summary>本地限流拦下请求的次数（每拦一次 +1）；视图拿它与上次相比判断要不要弹通知。</summary>
        int ThrottleSeq { get; }

        /// <summary>最近一次本地限流：模型、配置的次/分、等待毫秒。Seq 为 0 时无意义。</summary>
        string ThrottleModel { get; }
        int ThrottlePerMinute { get; }
        int ThrottleWaitedMs { get; }

        /// <summary>当前是否正卡在本地限流等待里。</summary>
        bool ThrottleWaiting { get; }

        /// <summary>滑动窗口里还能发几次（0 = 不限流或已用完）。</summary>
        int ThrottleRemaining { get; }

        /// <summary>用户手动跳过本地限流的剩余秒数（0 = 没跳过）。</summary>
        int ThrottleSkipSeconds { get; }

        /// <summary>宿主登记的安全审查结论条数（每登记一条 +1）：视图拿它与上次相比判断要不要弹通知。</summary>
        int SecurityNoticeSeq { get; }

        /// <summary>最近一条安全审查告知（中低等级结论）；Seq 为 0 时无意义。</summary>
        string SecurityNotice { get; }

        /// <summary>
        /// 轮次已因空闲（limit.session_idle）从宿主内存释放到磁盘：Turns 为空是「在磁盘上」而非「历史没了」。
        /// 为真时本地镜像**不得**按空 Turns 修剪（F-37d32f82）。
        /// </summary>
        bool HistoryReleased { get; }

        /// <summary>释放前宿主内存里有几轮（HistoryReleased 时有效；否则为 0）。</summary>
        int ReleasedTurns { get; }
    }

    /// <summary>远端快照可选的旁路标记：调用方已确认这一帧要强力对齐（空闲态补 chatflow），
    /// 请求共享基类跳过 revision 去重。LoopRemoteSnapshot 与测试用的 Fake 都实现它。</summary>
    public interface IBypassRevisionSnapshot
    {
        bool BypassRevision { get; }
    }

    /// <summary>等待界面应答的审批/确认（Worker/Loop 同形状）。</summary>
    public interface IRemotePrompt
    {
        string Id { get; }
        string Kind { get; }
        string Category { get; }
        string Text { get; }
        string Tool { get; }
        string Detail { get; }
        string Reason { get; }
    }

    /// <summary>远端视图需要的宿主能力（由 WinForms 视图实现：弹审批框、刷新聊天区、落盘等）。</summary>
    public interface IRemoteViewHost
    {
        /// <summary>渲染用的对话书（壳本地镜像）。</summary>
        ChatTurnBook Book { get; }

        /// <summary>控制要不要展开思考区。</summary>
        bool ThinkingExpandedByDefault { get; }

        /// <summary>版本没变就不重绘（上次已应用的 Revision）。</summary>
        long LastRevision { get; set; }

        /// <summary>刷新聊天区（新增轮次后必调；纯流式更新走 UpdateStreamingMessage）。</summary>
        void RefreshChatArea(bool structureChanged);

        /// <summary>更新流式中的最后一条消息。</summary>
        void UpdateStreamingTurn(string assistantText, bool force);

        /// <summary>更新上下文占用（快照里的 ContextTokens；null = 无数据，界面显示「—」）。</summary>
        void UpdateContext(int? tokens);

        /// <summary>正在跑的那一轮实际用的模型参数（空模型 = 没在跑）：详情页以它为准，不用下拉里的新选择。</summary>
        void UpdateActiveModel(string model, string effort, int contextLimit);

        /// <summary>挂起的审批弹框（绝不阻塞轮询链）：答案经 answer 回调回给服务。</summary>
        void AskApproval(IRemotePrompt prompt, Action<int> answer);

        /// <summary>transcript 挂到 turn 上（撤回/上下文用）。</summary>
        void AttachTranscript(ChatTurn turn, IReadOnlyList<LlmMessage> transcript);

        /// <summary>checkpoint 记到 turn 上（撤回用）。</summary>
        void RememberCheckpoint(ChatTurn turn, string checkpoint);

        /// <summary>
        /// 本地限流拦下了一次请求：弹通知告诉用户限流正在生效（可决定要不要关掉），
        /// 附上模型、配置的次/分与实际等待时间。
        /// </summary>
        void OnThrottled(string model, int perMinute, int waitedMs);

        /// <summary>限流状态（等待中 / 已跳过 / 剩余配额）：把末尾指示行换成「限流中…」并带悬停说明。</summary>
        void OnThrottleState(bool waiting, int perMinute, int remaining, int skipSeconds);

        /// <summary>本轮已完成的步数与耗时：超阈值时出「让他收尾」按钮，胶囊带上「N 步 · M 分钟」。</summary>
        void OnStepProgress(int steps, int seconds);

        /// <summary>带运行态的进度回调：非运行帧清掉进度后缀（Worker 视图一直如此）。</summary>
        void OnStepProgress(int steps, int seconds, bool running) => OnStepProgress(steps, seconds);

        /// <summary>远端轮次被修剪时清掉视图侧的轮次附属记录（checkpoint 等）。</summary>
        void ForgetTurn(ChatTurn turn) { }

        /// <summary>宿主登记了一条安全审查告知（中低等级结论）：弹一次通知，并留档到通知记录。</summary>
        void OnSecurityNotice(string text);
    }

    /// <summary>
    /// 远端会话视图的共享逻辑：Worker（A / WorkerSessionHost）与 Loop（I / LoopSessionHost）各有一个
    /// 同构的会话 API，壳的两种视图共用这一份「快照 → 本地对话」的映射、轮询与审批回填流程。
    /// 角色差异只在三个抽象成员：怎么取快照（HTTP 调用）、怎么回答审批、当前会话 id。
    /// </summary>
    public abstract class RemoteSessionView
    {
        protected readonly IRemoteViewHost Host;
        protected readonly Func<AppSettings> Settings;
        private readonly HashSet<string> _answeredPrompts = new(StringComparer.Ordinal);
        private readonly HashSet<ChatTurn> _attachedTranscripts = [];
        private readonly Dictionary<ChatTurn, string> _rawAnswers = [];
        /// <summary>已经通报过的那一次限流序号（快照每 250ms 来一次，只弹新发生的）。</summary>
        private int _throttleSeen;
        /// <summary>第一帧只对齐序号不弹：重开一个早先被限流过的会话时不该立刻弹通知。</summary>
        private bool _throttlePrimed;
        /// <summary>已经通报过的那一条安全审查告知序号（同限流：只弹新发生的）。</summary>
        private int _securitySeen;
        /// <summary>安全审查告知的第一帧只对齐序号不弹（重开旧会话不该立刻弹）。</summary>
        private bool _securityPrimed;

        protected RemoteSessionView(IRemoteViewHost host, Func<AppSettings> settings)
        {
            Host = host;
            Settings = settings;
        }

        /// <summary>当前会话在远端的 id。</summary>
        protected abstract string SessionId { get; }

        /// <summary>取最新快照（GET；返回 null = 会话已不在远端）。</summary>
        protected abstract Task<IRemoteSnapshot> GetAsync(CancellationToken ct);

        /// <summary>带版本号的取快照（?since=revision，服务端 304 时返回 (false, null)）。</summary>
        protected abstract Task<(bool Changed, IRemoteSnapshot Snapshot)> GetIfChangedAsync(
            long since, CancellationToken ct);

        /// <summary>回答一个审批/确认（0 = 拒绝，1 = 允许一次，2 = 同类后续都允许）。</summary>
        protected abstract Task AnswerPromptAsync(IRemotePrompt prompt, int decision, CancellationToken ct);

        /// <summary>流式期间把快照并进界面（补新轮次 + 更新最后一轮），返回是否新增了轮次。</summary>
        public virtual bool ApplySnapshot(IRemoteSnapshot snapshot)
        {
            if (snapshot == null) return false;
            // 版本没动 = 与上次完全一样：整条映射都可以省掉（流式期间每 250ms 来一次）。
            // 用 <= 而非 ==：pending 操作（删除/切立即）的回包与轮询快照会乱序到达，
            // revision 更小的旧快照用 == 挡不住，会把操作前的队列镜像回来
            // → 删掉的恢复、切蓝的回弹（与 SessionView.ApplySnapshot 同一口径，2026-12-10）。
            if (snapshot.Revision > 0)
            {
                // 调用方显式要求跳过 revision 去重（IBypassRevisionSnapshot.BypassRevision=true）：仍要更新
                // LastRevision，但不因为「版本没变」把整条轮次对齐省掉 —— 空闲页的 chatflow 还空着时，
                // 远端这一帧的 revision 早就被记过（SyncFromI 的 ApplyLoopSnapshot），去重会把补轮次挡在门外。
                bool bypass = snapshot is IBypassRevisionSnapshot { BypassRevision: true };
                if (!bypass && snapshot.Revision <= Host.LastRevision) return false;
                if (snapshot.Revision > Host.LastRevision) Host.LastRevision = snapshot.Revision;
            }

            // 本地限流拦下了请求：每发生一次就通报一次（序号只在内存里增长，视图从 0 起算）。
            // 第一帧只对齐序号：重开一个早先被限流过的会话不该立刻弹通知。
            if (!_throttlePrimed)
            {
                _throttlePrimed = true;
                _throttleSeen = snapshot.ThrottleSeq;
            }
            else if (snapshot.ThrottleSeq > _throttleSeen)
            {
                _throttleSeen = snapshot.ThrottleSeq;
                Host.OnThrottled(snapshot.ThrottleModel, snapshot.ThrottlePerMinute, snapshot.ThrottleWaitedMs);
            }

            Host.OnThrottleState(snapshot.ThrottleWaiting, snapshot.ThrottlePerMinute,
                snapshot.ThrottleRemaining, snapshot.ThrottleSkipSeconds);
            bool runningNow = string.Equals(snapshot.State, "running", StringComparison.Ordinal);
            // 进度按「模型请求数」报，与折叠头的「第 N 步」同口径；turn.Steps 是工具调用数，
            // 一次请求并行调多个工具时会大得多（用户反馈：胶囊 20 多步、折叠头才第 3 步）。
            var progressTurn = snapshot.Turns?.LastOrDefault();
            int progressSteps = progressTurn == null ? 0
                : progressTurn.ModelSteps > 0 ? progressTurn.ModelSteps : progressTurn.Steps;
            Host.OnStepProgress(progressSteps, runningNow ? snapshot.RoundSeconds : 0, runningNow);

            // 安全审查结论：中低等级只告知（不打断轮次），机制同限流——首帧对齐序号，之后序号变大就弹一次
            if (!_securityPrimed)
            {
                _securityPrimed = true;
                _securitySeen = snapshot.SecurityNoticeSeq;
            }
            else if (snapshot.SecurityNoticeSeq > _securitySeen)
            {
                _securitySeen = snapshot.SecurityNoticeSeq;
                Host.OnSecurityNotice(snapshot.SecurityNotice);
            }

            bool structure = false;
            // 宿主把轮次释放到磁盘了（limit.session_idle）：快照的 Turns 是空表，不代表历史没了。
            // 绝不能拿它做对齐/修剪（会把本地镜像整段删掉），保持本地镜像原样，等宿主需要时按文件重建（F-37d32f82）。
            if (snapshot.HistoryReleased)
            {
                Host.UpdateActiveModel(snapshot.ActiveModel, snapshot.ActiveEffort, snapshot.ActiveContextLimit);
                Host.UpdateContext(snapshot.ContextTokens);
                return false;
            }
            var rawTurns = snapshot.Turns ?? [];
            var turns = new List<IRemoteTurn>();
            var rawIndexes = new List<int>();
            for (int i = 0; i < rawTurns.Count; i++)
            {
                var rt = rawTurns[i];
                if (string.IsNullOrEmpty(rt.User)) continue;   // User 为空的宿主轮（如后台回调）不进本地镜像，但占服务端原始下标
                turns.Add(rt);
                rawIndexes.Add(i);
            }
            // 本地与快照同一口径：SuppressUi 轮（安全回顾/回调）映射成 User=null 但 Notice=true，
            // 快照里它 User 非空会被 turns 计入；local 若不把 Notice 轮算进去，每帧快照都会
            // 把紧跟其后的那条用户轮当「未追加」重复补一条（安全回顾轮后输入显示两次）。
            var local = Host.Book.Turns.Where(t => t.User != null || t.Notice).ToList();

            // 按「用户正文锚点」对齐（RemoteTurnAligner，与远端一一对应）：此前按条数位置对齐，
            // 本地镜像一旦比远端多/少一轮就整体错位、后续远端轮次被永久跳过
            // → 会话在壳里整段丢失（F-2cccc087）。本地多出的轮以远端为准修剪。
            var (matched, stale) = RemoteTurnAligner.Plan(
                local, turns.Select(t => t.User).ToList());
            if (stale.Count > 0)
            {
                foreach (var turn in stale)
                {
                    _rawAnswers.Remove(turn);
                    _attachedTranscripts.Remove(turn);
                    Host.ForgetTurn(turn);
                }
                Host.Book.RemoveTurns(stale);
                structure = true;
            }
            // 缺的轮按远端位置插入：修剪后本地可比轮的相对顺序与远端一致（锚点扫描保证），
            // 第 ri 轮缺 = 插到「远端前 ri 个里已匹配的本地轮」之后的那个位置。
            for (int ri = 0; ri < turns.Count; ri++)
            {
                if (matched[ri] != null)
                {
                    matched[ri].RemoteIndex = ri;
                    RemoteRawTurnIndex.Set(matched[ri], rawIndexes[ri]);
                    continue;
                }
                var remote = turns[ri];
                // 回调轮（SuppressUi）：用户行不显示（回调全文已回挂发起轮 Notes），正文照常渲染
                var added = new ChatTurn
                {
                    User = string.IsNullOrEmpty(remote.User) || remote.SuppressUi
                        ? null : new ChatMessage("user", remote.User),
                    Assistant = new ChatMessage("assistant", remote.Assistant ?? ""),
                    Streaming = remote.Streaming,
                    // 协作提示：界面折成一行、淡黄底（与用户敲的区分）
                    Notice = remote.Notice,
                    NoticeKind = remote.NoticeKind ?? "",
                    EvalEligible = remote.EvalEligible,
                    EvalTurnIndex = remote.EvalTurnIndex,
                    Notes = (remote.Notes ?? []).Select(n => new ChatNote { Text = n.Text, Kind = n.Kind, Step = n.Step }).ToList(),
                    // 跨帧身份：下一帧按它回位（SuppressUi 轮没有正文锚点）
                    RemoteIndex = ri
                };
                // 远端原始下标（含 User 为空的宿主轮）：撤回时发给服务端的 keep 要用它
                RemoteRawTurnIndex.Set(added, rawIndexes[ri]);
                added.ThinkingExpanded = Settings()?.ThinkingExpandedByDefault ?? false;
                // 宿主拼在用户消息前面的说明块（技能展开 / TCF 启用提示）：界面上单独按宿主消息显示
                if (added.User != null)
                    added.HostPrefix = OpenLoop.Core.Agent.HostPrompt.Split(added.UserText).Host;
                // 位置 = 远端前面最后一个轮在本体里的位置之后（插入的轮也已回填进 matched，
                // 下一轮自然算进去；顺序插入保证前 ri 个轮都已在本体里）。
                // 注意 matched[k] 可能是本轮修剪掉的 stale 轮（F-582c99a0）：它已被 RemoveTurns 从
                // Book 里删除，IndexOf 返回 -1 会把 pos 打回 0、新轮插到会话头部 → 每拍重排、迟滞乱序。
                // 跳过 Book 里已不存在的轮，pos 停在最后一个仍在 Book 里的已匹配轮之后。
                int pos = 0;
                for (int k = 0; k < ri; k++)
                {
                    int idx = Host.Book.IndexOf(matched[k]);
                    if (idx >= 0) pos = idx + 1;
                }
                Host.Book.InsertTurn(pos, added);
                // 回填匹配表：下面的映射循环按它取这一轮的本地对象（local 是插入前的快照，装不下新轮，
                // 按位置取会越界；修剪过的轮 local 里也还留着，位置同样对不上）
                matched[ri] = added;
                if (!string.IsNullOrEmpty(remote.Checkpoint)) Host.RememberCheckpoint(added, remote.Checkpoint);
                structure = true;
            }

            for (int i = 0; i < turns.Count; i++)
            {
                var remote = turns[i];
                var turn = matched[i];
                turn.ReasoningText = remote.Reasoning ?? "";
                turn.ToolCallLines = remote.ToolLines ?? "";
                turn.ToolDetails.Clear();
                if (remote.ToolDetails is { Count: > 0 } details) turn.ToolDetails.AddRange(details);
                turn.ToolTraceText = remote.ToolLines ?? "";
                turn.TimelineText = remote.Timeline ?? "";
                turn.Phases.Clear();
                foreach (var phase in remote.PhasePairs ?? [])
                    turn.Phases.Add((phase.Step, phase.StepSpan, phase.Thinking,
                        LlmTextSanitizer.StripSafetyLines(phase.Answer ?? "")));
                turn.ToolStepCount = remote.Steps;
                turn.ModelSteps = remote.ModelSteps;
                turn.ToolTotalMs = remote.Ms;
                turn.Streaming = remote.Streaming;
                turn.EvalEligible = remote.EvalEligible;
                turn.EvalTurnIndex = remote.EvalTurnIndex;
                // 轮内宿主消息（后台回调）：多了一条就要重建聊天区，否则回调只留在工具行里
                var notes = remote.Notes ?? [];
                if (turn.Notes.Count != notes.Count)
                {
                    turn.Notes = notes.Select(n => new ChatNote { Text = n.Text, Kind = n.Kind, Step = n.Step }).ToList();
                    structure = true;
                }
                // 正文区图片行（ImageRow）：条数/布局变了才重建，流式帧不白重排
                var imageRows = ChatStore.ImageRowsOf(remote.ImageRows);
                if (!ChatStore.SameImageRows(turn.ImageRows, imageRows))
                {
                    turn.ImageRows = imageRows;
                    structure = true;
                }
                // 等审批之类的即时状态：远端没有就清空，别让旧提示粘住
                turn.ToolStatusText = string.IsNullOrEmpty(remote.Status) ? null : remote.Status;
                if (!string.IsNullOrEmpty(remote.Checkpoint))
                    Host.RememberCheckpoint(turn, remote.Checkpoint);
                // 正文没变就别再清洗：StripSafetyLines 是整段复制 + 逐行正则，历史越长越贵
                string raw = remote.Assistant ?? "";
                bool changed = !_rawAnswers.TryGetValue(turn, out string lastRaw)
                               || !string.Equals(lastRaw, raw, StringComparison.Ordinal);
                if (changed)
                {
                    _rawAnswers[turn] = raw;
                    turn.AssistantText = LlmTextSanitizer.StripSafetyLines(raw);
                }
                // transcript 收尾时再挂一次（流式中途只跟着正文变化走），避免每拍把所有历史重挂一遍
                if (remote.Transcript is { Count: > 0 }
                    && (changed || (!remote.Streaming && _attachedTranscripts.Add(turn))))
                    Host.AttachTranscript(turn, remote.Transcript);
            }

            Host.RefreshChatArea(structure);
            var last = Host.Book.Turns.LastOrDefault();
            if (last != null) Host.UpdateStreamingTurn(last.AssistantText, structure);
            Host.UpdateActiveModel(snapshot.ActiveModel, snapshot.ActiveEffort, snapshot.ActiveContextLimit);
            Host.UpdateContext(snapshot.ContextTokens);
            return structure;
        }

        /// <summary>轮次对齐锚点：用户正文相同即视为同一轮（Notice 轮的 UserText 也是宿主提示正文）。</summary>
        private static bool SameTurnText(ChatTurn turn, IRemoteTurn remote)
            => string.Equals(turn.UserText, remote.User, StringComparison.Ordinal);

        /// <summary>等这一轮跑完：流式期间把快照并进界面，返回最后一帧（两侧视图的轮询循环共用这一份）。</summary>
        public async Task<IRemoteSnapshot> AwaitRunAsync(IRemoteSnapshot snapshot, CancellationToken ct)
        {
            while (IsRunning(snapshot))
            {
                await Task.Delay(250, ct);
                // 带版本号轮询：服务端回 304 就沿用上一帧（整份轮次正文不序列化、不传输）
                if (snapshot.Revision > 0)
                {
                    var (changed, next) = await GetIfChangedAsync(snapshot.Revision, ct);
                    if (!changed) continue;
                    snapshot = next ?? throw new InvalidOperationException("远端找不到这个会话");
                }
                else
                {
                    snapshot = await GetAsync(ct);
                    if (snapshot == null) throw new InvalidOperationException("远端找不到这个会话");
                }
                AnswerPendingPrompts(snapshot, ct);
                ApplySnapshot(snapshot);
            }

            return snapshot;
        }

        /// <summary>把快照里的待答审批挂出去：绝不 await（模态/等待会卡住整条轮询链）；60 秒没人答按拒绝。</summary>
        public IRemoteSnapshot AnswerPendingPrompts(IRemoteSnapshot snapshot, CancellationToken ct)
        {
            foreach (var prompt in snapshot.Prompts ?? [])
            {
                if (prompt?.Id == null || !_answeredPrompts.Add(prompt.Id)) continue;
                AskOrContinue(prompt, ct);
            }
            return snapshot;
        }

        private async void AskOrContinue(IRemotePrompt prompt, CancellationToken ct)
        {
            try
            {
                // 用户作答是异步的（弹框等点击）：TCS 等答案再回给服务端，否则 decision 恒 0（全按拒绝）
                var decision = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Host.AskApproval(prompt, a => decision.TrySetResult(a));
                int answer;
                try
                {
                    // 与服务侧 Ask 的 60 秒窗口一致：没人答按拒绝，别让审批请求挂着不走
                    answer = await decision.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
                }
                catch (TimeoutException)
                {
                    answer = 0;
                }
                await AnswerPromptAsync(prompt, answer, ct);
            }
            catch (Exception ex)
            {
                AppLog.Warn("审批回填失败：" + ex.Message);
            }
        }

        /// <summary>远端状态是不是还在跑（两侧的状态词同一套：running/done/interrupted/idle）。</summary>
        protected static bool IsRunning(IRemoteSnapshot snapshot)
            => snapshot != null && string.Equals(snapshot.State, "running", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>限流标签的悬停说明：规则、剩余配额、是否已跳过。</summary>
    internal static class ThrottleStatus
    {
        public static string Hint(bool waiting, int perMinute, int remaining, int skipSeconds)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendFormat(Localization.T("本地限流：该模型每分钟最多 {0} 次（60 秒滑动窗口）"), perMinute).AppendLine();
            sb.AppendFormat(Localization.T("剩余配额：{0}/{1}/分钟"), remaining, perMinute).AppendLine();
            if (waiting)
                sb.Append(Localization.T("正在等待配额释放…"));
            else if (skipSeconds > 0)
                sb.AppendFormat(Localization.T("已跳过限流，剩余 {0}"), Duration(skipSeconds));
            sb.AppendLine();
            sb.Append(Localization.T("点击可跳过限流 5 / 10 / 30 分钟（可能触发上游限流）"));
            return sb.ToString();
        }

        private static string Duration(int seconds)
        {
            int m = seconds / 60, s = seconds % 60;
            return m > 0 ? $"{m} 分 {s} 秒" : $"{s} 秒";
        }
    }
}
