using ChatFlow;
using OpenLoop.App.Remote;
using OpenLoop.Core.Messages;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Media;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// LoopView 的远端运行时：轮次循环跑在 I 进程（LoopSessionHost），壳只是轮询视图。
    /// 流程逻辑（快照映射、轮询循环、审批回填）在共享基类 RemoteSessionView（与 Worker 视图同一份），
    /// 这里只有角色差异：I 的 HTTP 调用、LoopIndex 落盘、LoopApp 收尾。
    /// </summary>
    public partial class LoopView : IRemoteViewHost
    {
        private LoopSessionView _remote;
        private LoopApiClient _sessionClient;
        private long _remoteRevision;
        private readonly Dictionary<ChatTurn, string> _turnCheckpoints = new(ReferenceEqualityComparer.Instance);

        private LoopApiClient SessionClient
            => _sessionClient ??= new LoopApiClient();

        private Remote.RemoteSessionView Remote => _remote ??= new LoopSessionView(this, _settings, SessionClient, () => _sessionId);

        /// <summary>远端模式可用性：I 的会话 API 能 ping 通就走远端（壳剥离的运行时开关）。异步、短超时。</summary>
        internal async Task<bool> RemoteAvailableAsync()
            => await SessionClient.SessionPingAsync();

        // ===== IRemoteViewHost：把壳的渲染能力交给共享基类 =====

        ChatTurnBook IRemoteViewHost.Book => _book;
        bool IRemoteViewHost.ThinkingExpandedByDefault => _settings().ThinkingExpandedByDefault;
        long IRemoteViewHost.LastRevision { get => _remoteRevision; set => _remoteRevision = value; }

        void IRemoteViewHost.RefreshChatArea(bool structureChanged)
        {
            if (structureChanged) RefreshChat();
        }

        void IRemoteViewHost.UpdateStreamingTurn(string assistantText, bool force)
        {
            var last = _book.Turns.LastOrDefault();
            if (last != null) _chat.UpdateStreamingMessage(last, assistantText, force: force);
        }

        void IRemoteViewHost.UpdateContext(int? tokens)
        {
            if (_contextTokens == tokens) return;
            _contextTokens = tokens;
            ApplyDetail();
        }

        /// <summary>正在跑的那一轮实际用的模型参数：详情页据此显示；下拉只在开轮/收尾时跟着刷一次。</summary>
        void IRemoteViewHost.UpdateActiveModel(string model, string effort, int contextLimit)
        {
            model ??= "";
            effort ??= "";
            int limit = model.Length > 0 ? contextLimit : 0;
            bool paramsChanged = !string.Equals(_activeModel, model, StringComparison.Ordinal)
                                 || !string.Equals(_activeEffort, effort, StringComparison.Ordinal);
            if (!paramsChanged && _activeContextLimit == limit)
            {
                // 轮内不刷下拉：用户中途选的模型/强度留给下一轮（与 SessionView.ApplySnapshot 同一口径）
                return;
            }
            _activeModel = model;
            _activeEffort = effort;
            _activeContextLimit = limit;
            // 开轮/收尾快照刷新：用户手动改的覆盖已交给 I 侧（session.ContextLimit 已重算），
            // 显示交还给「当前轮实际窗口 / 设置算出的值」，不再粘住手改的旧值。
            _ctxOverride = 0;
            // 只有「跑着的那一轮换了模型/强度」才把下拉拉回运行轮：同一轮上下文窗口重算
            // （改上限、目录刷新）也会走进这里，那时拉回等于把用户刚选的模型悄悄改回旧值
            // ——停止/中断后切不了模型即此（实测：选过之后被一次 limit 刷新打回原样）。
            if (paramsChanged) SyncPickerModel();
            ApplyDetail();
        }

        void IRemoteViewHost.AskApproval(Remote.IRemotePrompt prompt, Action<int> answer)
            => AnswerRemotePromptUi(prompt, answer);

        void IRemoteViewHost.AttachTranscript(ChatTurn turn, IReadOnlyList<LlmMessage> transcript)
            => ChatStore.AttachTranscript(turn, transcript);

        void IRemoteViewHost.RememberCheckpoint(ChatTurn turn, string checkpoint)
            => _turnCheckpoints[turn] = checkpoint;

        /// <summary>本地限流拦下了请求：弹通知告诉用户限流正在生效（可决定要不要关掉）。</summary>
        void IRemoteViewHost.OnThrottled(string model, int perMinute, int waitedMs)
        {
            var form = FindForm();
            if (form != null) AppNotify.Throttled(form, _lblTitle.Text, model, perMinute, waitedMs);
        }

        /// <summary>限流状态：把「工作中…」指示行换成「限流中…」，带规则与剩余配额提示。</summary>
        void IRemoteViewHost.OnThrottleState(bool waiting, int perMinute, int remaining, int skipSeconds)
        {
            // 只在真的卡在限流等待里才换标签：等待一结束（请求已经发出）就回「工作中…」。
            bool active = waiting;
            _chat.SetThinkingThrottle(active,
                active ? ThrottleStatus.Hint(waiting, perMinute, remaining, skipSeconds) : null);
        }
        /// <summary>
        /// 发送入口（远端模式，≙ SessionView.SendTask）：文本交给 I 的会话表，自己不再跑 Agent。
        /// noticeKind 非空 = 宿主消息（协作提示/自愈「继续」）：不折叠样式会丢，必须独立于 tag 传递。
        /// </summary>
        private async void SendRemoteAsync(string tag, string text, List<string> attachments = null,
            bool fromComposer = false, bool immediate = false, string noticeKind = null)
        {
            if (_running) return;
            if (string.IsNullOrWhiteSpace(text) && (attachments == null || attachments.Count == 0)) return;

            if (!Directory.Exists(_workspace))
            {
                Notify(Localization.T("项目不可用"), Localization.T("工作区目录不存在：") + _workspace, error: true);
                return;
            }

            // 附件在本机复制进工作区，只把路径发给 I（与 Worker 视图同一口径）
            var saved = Attachments.SaveFiles(_workspace, _sessionId, attachments,
                MediaModels.AttachmentLimit(_model), out string attachmentError);
            if (saved == null)
            {
                Notify(Localization.T("附件不可用"), attachmentError, error: true);
                return;
            }
            if (fromComposer) _txtInput.Clear();

            _cts?.Dispose();
            var cts = new CancellationTokenSource();
            _cts = cts;
            var ct = cts.Token;

            _queue.Paused = false;
            SetRunning(true);
            SetState(SessionState.Running);
            _lblStatus.Text = Localization.T("状态: 运行中…");

            LoopSessionSnapshot snapshot = null;
            string failure = null;
            try
            {
                // I 侧没有这个会话（壳里刚建）就先登记，再校模型，与 SessionView.SendTask 逐行同构
                var remote = await SessionClient.SessionGetAsync(_sessionId, ct)
                             ?? await SessionClient.SessionCreateAsync(_sessionId, _workspace, _model, _effort, ct);
                if (remote == null) throw new InvalidOperationException("I 未就绪（" + SessionClient.Endpoint + "）");
                if (!string.Equals(remote.Model, _model, StringComparison.Ordinal)
                    || !string.Equals(remote.Effort, _effort, StringComparison.Ordinal))
                    await SessionClient.SessionSetModelAsync(_sessionId, _model, _effort, ct);

                snapshot = await SessionClient.SessionSendAsync(_sessionId, tag, text, ct,
                    immediate: immediate, imageModel: _imageModel, paths: saved,
                    context: MentionPicker.Context(text, MentionTargets(), SessionView.MentionTurns(_workspace)),
                    noticeKind: noticeKind);
                if (snapshot == null) throw new InvalidOperationException("I 上找不到这个会话");
                if (attachments is { Count: > 0 } && fromComposer)
                {
                    _attachments.Clear();
                    UpdateAttachments();
                }
                // 进远端模式前的本地打断状态 I 并不知道：复位后由 SyncInterrupt 按当前队列重推一次
                _interruptOn = null;
                SyncInterrupt();
                Remote.ApplySnapshot(new LoopRemoteSnapshot(snapshot));
                SaveLoopChat();

                snapshot = await Remote.AwaitRunAsync(new LoopRemoteSnapshot(snapshot), ct) is LoopRemoteSnapshot wrapped
                    ? wrapped.Underlying
                    : snapshot;
            }
            catch (OperationCanceledException)
            {
                failure = "stopped";
            }
            catch (Exception ex)
            {
                AppLog.Error("Loop 任务执行失败", ex);
                failure = ex.Message;
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_cts, cts)) _cts = null;
            }

            // async void：收尾自身也不能让异常逃到线程池（会直接崩进程）
            try
            {
                await FinishRemoteRunAsync(snapshot, failure);
            }
            catch (Exception ex)
            {
                AppLog.Error("Loop 轮次收尾失败", ex);
                SetRunning(false);
                // 收尾失败也不能留「运行中」残留：I 侧已收尾或已断，按失败/停止归类，
                // 否则会话列表、标签页与 ReadSession 会一直显示「工作中」（2026-12-04 实测）
                SetState(failure == "stopped" ? SessionState.Interrupted
                    : string.IsNullOrWhiteSpace(failure) ? SessionState.Done
                    : SessionState.Interrupted);
            }
        }

        /// <summary>
        /// 取「已落定」的终态快照：停止/中断刚发生时，I 那边可能还报 running（/stop 与这次 GET 赛跑）。
        /// 短暂轮询等它落定；始终不落定返回 false（I 上确实还有一轮在跑），调用方据此不采信这一帧。
        /// 返回值里 <paramref name="settled"/> 为 true 才是本轮真正的终态帧。
        /// </summary>
        private async Task<(LoopSessionSnapshot Snapshot, bool Settled)> SettledAsync(LoopSessionSnapshot snapshot)
        {
            for (int i = 0; i < 6; i++)
            {
                LoopSessionSnapshot next = null;
                try
                {
                    next = await SessionClient.SessionGetAsync(_sessionId);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("读取 Loop 会话状态失败：" + ex.Message);
                }
                if (next != null) snapshot = next;
                if (snapshot == null) return (null, false);
                if (!string.Equals(snapshot.State, LoopSessionHost.Running, StringComparison.OrdinalIgnoreCase))
                    return (snapshot, true);
                if (IsDisposed || !IsHandleCreated) return (snapshot, false);
                await Task.Delay(250);
            }
            return (snapshot, false);
        }

        /// <summary>收尾（≙ FinishRunAsync）：取最终快照、写状态、续发队列。角色差异只剩 LoopIndex 与浏览器收尾。</summary>
        private async Task FinishRemoteRunAsync(LoopSessionSnapshot snapshot, string failure)
        {
            // 停止时 StopRemote 先掐了本地轮询循环、再发 /stop：紧接着这一次 GET 与 /stop 赛跑，
            // 常拿到「仍在 running」的旧帧。旧帧里 Outcome / ActiveModel 都是上一轮的，采信它会让
            // 已结束的轮次继续显示「运行中」、详情页钉住旧模型（停止后切不了模型即由此而来）。
            // 所以先等 I 落定；落定不了（确实还有一轮在跑）就不把这一帧当本轮终态。
            var (final, settled) = await SettledAsync(snapshot);
            if (settled)
            {
                snapshot = final;
                Remote.ApplySnapshot(new LoopRemoteSnapshot(final));
            }
            // 未落定：不 ApplySnapshot（旧帧会把详情页与状态钉回上一轮），但保留快照供下面的
            // 正文/成本读取；这一轮的结果由 failure 与本地轮次决定。

            // I 首轮收尾后自动起标题并写进 loops.json：页头与标签页跟上，别停在种子标题
            AdoptTitle();

            string outcome = failure == "stopped" ? "stopped"
                : failure != null ? "error"
                : snapshot?.Outcome ?? "error";
            var remoteTurn = snapshot?.Turns.Count == _book.Turns.Count ? snapshot.Turns[^1] : null;
            var turn = _book.Turns.Count > 0 ? _book.Turns[^1] : null;
            string raw = remoteTurn?.Assistant ?? turn?.AssistantText;
            if (turn != null)
            {
                turn.Streaming = false;
                turn.ToolStatusText = null;
                turn.AssistantText = outcome == "error" && string.IsNullOrWhiteSpace(raw)
                    ? OpenLoop.Core.Messages.ServerNotice.FailedPrefix + (failure ?? "执行失败")
                    : turn.Notice && string.IsNullOrWhiteSpace(raw)
                        ? turn.AssistantText
                        : ChatText.CleanAnswer(raw, remoteTurn?.FinishReason);
            }

            _lblStatus.Text = Localization.T("状态: ") + outcome switch
            {
                "error" => "error",
                "stopped" => "stopped",
                _ => outcome
            };

            if (outcome is "ok" or "budget")
            {
                decimal? cost = snapshot?.Cost;
                int steps = remoteTurn?.Steps ?? snapshot?.Steps ?? 0;
                _lblDCost.Text = Localization.T("Cost") + $": {(cost.HasValue ? cost.Value.ToString("0.0000") : "—")} · {steps} {Localization.T("Steps")}";
            }

            if (outcome == "ok" && (snapshot?.Waiting ?? Waiting) == 0)
                Notify(Localization.T("任务完成"), string.Format(Localization.T("StepsCostLine"), remoteTurn?.Steps ?? 0, snapshot?.Cost?.ToString("0.0000") ?? "—"));
            else if (outcome == "budget")
                Notify(Localization.T("预算用尽"), Localization.T("本次执行到达步数上限。"), error: true);
            else if (outcome == "error")
            {
                string detail = failure;
                if (string.IsNullOrWhiteSpace(detail) && turn?.AssistantText is string at
                    && at.StartsWith(OpenLoop.Core.Messages.ServerNotice.FailedPrefix, StringComparison.Ordinal))
                    detail = at.Substring(OpenLoop.Core.Messages.ServerNotice.FailedPrefix.Length);
                Notify(Localization.T("Loop 执行失败"), detail ?? Localization.T("执行失败"), error: true);
            }

            SetRunning(false);
            LoopIndex.Touch(_workspace, _sessionId, remoteTurn?.Steps ?? snapshot?.Steps ?? 0);
            Failed = outcome == "error";
            SetState(outcome is "ok" or "budget" ? SessionState.Done : SessionState.Interrupted);
            RefreshChat();
            if (outcome == "ok" && turn != null && IsHandleCreated)
                _chat.ScrollToAnswerStart(turn);
            SaveLoopChat();
            _ = RefreshRepoActionsAsync();
            if (outcome is "ok" or "budget") _queue.Paused = false;
            if (outcome != "error" && !IsDisposed && IsHandleCreated) BeginInvoke(new Action(DrainQueue));
            if (_sendNowPending && outcome != "error" && !IsDisposed && IsHandleCreated)
                BeginInvoke(new Action(SendNowFlush));
        }

        /// <summary>跟随外部轮次（≙ SyncFromWorker + TrackExternalAsync 的合并）：还在跑就接着跑到底。</summary>
        internal async void SyncFromI(LoopSessionSnapshot snapshot)
        {
            if (snapshot == null || _running || IsDisposed || !IsHandleCreated) return;

            if (snapshot.State == LoopSessionHost.Running)
            {
                Remote.ApplySnapshot(new LoopRemoteSnapshot(snapshot));
                _lblStatus.Text = Localization.T("状态: 运行中…");
                SetState(SessionState.Running);
                // 先认远端模式再置忙：SetRunning(true) 里的 SyncInterrupt 要按远端口径把
                // 队列里已有的「立即」项推给 I（I 自己也知道它有一轮在跑）
                _interruptOn = null;
                SetRunning(true);
                string failure = null;
                LoopSessionSnapshot final = snapshot;
                try
                {
                    // 在界面线程上等：ApplySnapshot/RefreshChat 会动控件，丢到线程池就是跨线程建控件
                    // （2026-11-27 实测：跟随外部轮次整条断掉，界面不刷新但 I 还在跑）
                    var ended = await Remote.AwaitRunAsync(new LoopRemoteSnapshot(snapshot), CancellationToken.None);
                    final = (ended as LoopRemoteSnapshot)?.Underlying ?? snapshot;
                }
                catch (Exception ex)
                {
                    // 轮询断了不算这一轮失败：下一拍同步发现还在跑会重新接上
                    AppLog.Warn("跟随外部 Loop 轮次失败：" + ex.Message);
                }
                try
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    await FinishRemoteRunAsync(final, failure);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Loop 轮次收尾失败", ex);
                    SetRunning(false);
                    // 收尾失败也不能留「运行中」残留：I 侧已收尾或已断，先按「已停止/异常」归类，
                    // 若 I 还在跑，下一拍 SyncFromI 会重新 SetState(Running)（F-12954175）
                    SetState(SessionState.Interrupted);
                    RefreshChat();
                }
                return;
            }

            Remote.ApplySnapshot(new LoopRemoteSnapshot(snapshot));
            Failed = snapshot.State == LoopSessionHost.Interrupted && snapshot.Outcome == "error";
            _lblStatus.Text = Localization.T("状态: ")
                              + (string.IsNullOrEmpty(snapshot.Outcome) ? "" : snapshot.Outcome);
        }

        /// <summary>审批/确认的 UI 弹框（共享基类经 IRemoteViewHost 调回来）：答案异步回给 I。</summary>
        private void AnswerRemotePromptUi(Remote.IRemotePrompt prompt, Action<int> answer)
        {
            if (prompt.Kind == "continue")
            {
                answer(AskOnUi(prompt.Text) ? 1 : 0);
                return;
            }

            var kind = prompt.Category == "outside"
                ? OpenLoop.Core.Safety.ApprovalKind.OutsideWorkspace
                : OpenLoop.Core.Safety.ApprovalKind.SensitiveAction;
            ApprovalGate.AskNonBlocking(this, _settings,
                new OpenLoop.Core.Safety.ApprovalRequest(kind, prompt.Tool, prompt.Detail, prompt.Reason, Title),
                d => answer((int)d), _workspace);
        }

        /// <summary>远端模式的停止：转投 API 硬停远端轮次，并取消本地轮询循环（AwaitRemoteRunAsync 的 token）。</summary>
        private void StopRemote()
        {
            _cts?.Cancel();
            _ = SessionClient.SessionStopAsync(_sessionId);
        }
    }

    /// <summary>Loop 视图的共享基类实例：角色差异（I 的调用、会话 id）注入在这里。</summary>
    internal sealed class LoopSessionView : Remote.RemoteSessionView
    {
        private readonly LoopApiClient _client;
        private readonly Func<string> _sessionId;

        public LoopSessionView(IRemoteViewHost host, Func<AppSettings> settings,
            LoopApiClient client, Func<string> sessionId)
            : base(host, settings)
        {
            _client = client;
            _sessionId = sessionId;
        }

        protected override string SessionId => _sessionId();

        protected override async Task<Remote.IRemoteSnapshot> GetAsync(CancellationToken ct)
        {
            var s = await _client.SessionGetAsync(SessionId, ct);
            return s == null ? null : new LoopRemoteSnapshot(s);
        }

        protected override async Task<(bool Changed, Remote.IRemoteSnapshot Snapshot)> GetIfChangedAsync(
            long since, CancellationToken ct)
        {
            var (changed, s) = await _client.SessionGetIfChangedAsync(SessionId, since, ct);
            return (changed, s == null ? null : new LoopRemoteSnapshot(s));
        }

        protected override Task AnswerPromptAsync(Remote.IRemotePrompt prompt, int decision, CancellationToken ct)
            => _client.SessionApproveAsync(SessionId, prompt.Id, decision, ct);
    }
}
