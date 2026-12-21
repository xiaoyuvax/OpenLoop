using System.ComponentModel;
using System.Text;
using ChatFlow;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Trace;
using OpenLoop.Service.Worker;

namespace OpenLoop.App
{
    /// <summary>
    /// 旁路（/btw）：拿当前会话的上下文，在工作区里跑一个一次性的 agent 任务，
    /// 结果显示在会话右侧栏「旁路」页（只读，没有输入框、不能继续对话）。
    /// 跑完不落成标签页：结果留在这页，同时另存一份会话历史（标题「旁路」），用户要翻再去会话列表点开。
    /// </summary>
    public partial class SideWorkView : UserControl
    {
        private readonly ChatTurnBook _book = new();
        private readonly StringBuilder _streamBuffer = new();
        private Func<AppSettings> _settings;
        private CancellationTokenSource _cts;
        private string _workspace = "";
        private string _model = "";
        private string _effort = "";
        private bool _running;

        /// <summary>用户动作计数（跑新旁路、停、换模型、清空）：免费额度自愈据此判断用户动没动过这个旁路。</summary>
        private int _userEpoch;
        private bool _closed;

        /// <summary>自愈重试表的键：同一个 SideWorkView 实例同一时刻只留一个重试。</summary>
        private readonly string _recoveryKey = "btw-" + Guid.NewGuid().ToString("N")[..8];

        /// <summary>旁路一轮跑完（正常/失败/停止都触发）：宿主据此把结果落进会话历史（只登记，不开标签页）。</summary>
        internal event Action<IReadOnlyList<ChatTurn>, string, string> Completed;

        public SideWorkView()
        {
            InitializeComponent();
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Busy => _running;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Model => _model;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Effort => _effort;

        /// <summary>宿主注入：点通知回到旁路所属的会话页面（Worker/Loop 各自由自己的视图接上）。</summary>
        internal Func<bool> ActivatePage { get; set; }

        /// <summary>宿主注入：旁路所属会话的标题，审批弹框标注来源用。</summary>
        internal string HostTitle { get; set; }
        /// <summary>宿主注入：旁路所属会话 id；LoopApp 工具按它打开这个会话的网页页（与主会话同一道门）。</summary>
        internal string OwnerId { get; set; } = "";

        private string _hostTitle => HostTitle ?? "";

        /// <summary>侧栏切到别的页时暂停渲染（旁路照常跑，数据照常写；切回来按最新数据重建）。
        /// 与 SessionView / LoopView 的 SetActive 同一口径。</summary>
        internal void SetActive(bool active) => _chat.SuspendRendering = !active;

        internal void Initialize(string workspace, Func<AppSettings> settings)
        {
            _workspace = workspace ?? "";
            _settings = settings;
            var current = settings();
            _model = current.Model ?? "";
            _effort = current.ReasoningEffort ?? "";
            _lblStatus.Text = Localization.T("只读 · 尚未运行");
            _chat.PlaceholderText = Localization.T("在输入框里用 /btw <请求> 跑一个只读的旁路任务");
            _chat.FlashInterval = SessionView.FlashIntervalMs(_workspace);   // 工具闪现区节拍（账本可演化）
            // 侧栏默认不在「旁路」页：先暂停，摆到前台时由宿主 SetActive 恢复
            _chat.SuspendRendering = !Visible;
            _chat.Bind(_book);
        }

        public void SetModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            if (!string.Equals(model.Trim(), _model, StringComparison.Ordinal)) _userEpoch++;
            _model = model.Trim();
        }

        public void SetEffort(string effort) => _effort = effort ?? "";

        public void Stop()
        {
            _userEpoch++;
            _cts?.Cancel();
        }

        /// <summary>当前旁路的历史快照（供挤走时转成普通会话；克隆一份，旁路清空后仍可用）。</summary>
        public IReadOnlyList<ChatTurn> Snapshot() =>
            _book.Turns.Select(t =>
            {
                var copy = new ChatTurn
                {
                    User = new ChatMessage("user", t.UserText),
                    Assistant = new ChatMessage("assistant", t.AssistantText),
                    ReasoningText = t.ReasoningText,
                    ToolTraceText = t.ToolTraceText,
                    ToolCallLines = t.ToolCallLines,
                    ToolDetails = t.ToolDetails?.ToList() ?? [],
                    TimelineText = t.TimelineText,
                    ImageRows = t.ImageRows?.Select(r => new ChatImageRow
                    {
                        Paths = r.Paths?.ToList() ?? [], Rows = r.Rows, Cols = r.Cols, Caption = r.Caption
                    }).ToList() ?? [],
                    ToolStepCount = t.ToolStepCount,
                    ModelSteps = t.ModelSteps,
                    ToolTotalMs = t.ToolTotalMs,
                    ThinkingExpanded = t.ThinkingExpanded
                };
                copy.Phases.AddRange(t.Phases);
                return copy;
            }).ToList();

        /// <summary>清空当前旁路，给新旁路让位。</summary>
        public void Reset()
        {
            _userEpoch++;
            _book.Clear();
            Interlocked.Exchange(ref _landed, 0);
            _sessionId = "";
            _lblStatus.Text = Localization.T("只读 · 尚未运行");
        }

        public void Shutdown()
        {
            _userEpoch++;
            _closed = true;
            _cts?.Cancel();
        }

        /// <summary>
        /// 本轮结果已交给宿主落进会话历史（只登记，不开标签页）：结果继续留在侧栏这一页，
        /// 只打上标记，避免下次被挤走/关壳时重复建一份旁路会话。
        /// </summary>
        public void LandToSession(string sessionId)
        {
            _sessionId = sessionId ?? "";
            Interlocked.Exchange(ref _landed, 1);
        }

        /// <summary>本轮结果是否已交给宿主落盘（LandToSession 置位）。</summary>
        private int _landed;

        /// <summary>本轮旁路落成的会话 id；还没落盘时为空（右键「打开会话」据此决定是否出现）。</summary>
        private string _sessionId = "";

        /// <summary>本轮旁路落成的会话 id；还没有会话时为空。</summary>
        public string SessionId => _sessionId;

        /// <summary>这一份旁路内容已经落过会话历史：再被挤走/关壳时不要重复落一份。</summary>
        public bool Landed => Volatile.Read(ref _landed) != 0;

        /// <summary>免费额度自愈读的用户动作计数；这个旁路已关/已销毁返回 null（自愈据此收工）。</summary>
        private int? UserEpochOf() => _closed || IsDisposed ? null : _userEpoch;

        /// <summary>用给定上下文跑一次旁路任务；结果只落在本视图。
        /// hostNotice = 宿主生成的请求（如表格标签点击）：界面按「宿主提示」折成一行、淡黄底，不冒充用户输入。
        /// landOnFinish = false 用于免费额度自愈重跑：这次只是重试，结果交给下一次真正跑完的那轮落盘。</summary>
        public async void Run(string text, IReadOnlyList<LlmMessage> context, bool hostNotice = false,
            bool landOnFinish = true)
        {
            if (_running)
            {
                Notify(Localization.T("旁路任务进行中"), Localization.T("等当前旁路任务结束再发。"), error: true);
                return;
            }

            text = text?.Trim() ?? "";
            if (text.Length == 0) return;
            _userEpoch++;
            _landed = 0;
            _sessionId = "";

            var settings = _settings();
            if (!Directory.Exists(_workspace))
            {
                Notify(Localization.T("项目不可用"), Localization.T("工作区目录不存在：") + _workspace, error: true);
                return;
            }

            string model = _model?.Trim() ?? "";
            var (baseUrl, _) = settings.EndpointFor(model);
            baseUrl = baseUrl?.Trim() ?? "";
            if (baseUrl.Length == 0 || model.Length == 0)
            {
                Notify(Localization.T("缺少配置"), Localization.T("先在设置里填写接口地址与模型。"), error: true);
                return;
            }

            bool fullAccess = settings.FullAccess;
            var scope = new WorkspaceScope(_workspace, fullAccess ? [] : null, fullAccess) { Undo = new FileUndoLog() };
            var skillCatalog = SkillCatalog.Load(_workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath);

            Ledger ledger;
            ActivationRecord activation;
            AgentPolicy policy;
            IReadOnlyList<string> rules;
            IReadOnlyList<SkillInfo> skills;
            IReadOnlyList<string> skillProblems;
            try
            {
                ledger = Ledger.Open(_workspace);
                ledger.EnsureInitialized();
                skills = SkillCatalog.Sync(ledger, skillCatalog, out skillProblems,
                    SkillStore.LoadDisabled(AppSettings.GlobalSkillsStatePath));
                activation = ledger.Current;
                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                policy = FeatureCatalog.PolicyFrom(activation, features);
                rules = FeatureCatalog.RulesFrom(activation, features);
            }
            catch (Exception ex)
            {
                AppLog.Error("旁路：读取账本失败", ex);
                Notify(Localization.T("读取账本失败"), ex.Message, error: true);
                return;
            }

            OpenLoop.Core.Safety.ApprovalHandler approve =
                fullAccess ? _ => OpenLoop.Core.Safety.ApprovalDecision.AllowOnce : AskApproval;
            scope.Approve = approve;
            var tools = ToolRegistry.Workspace(scope, approve, skills, fullAccess,
                WorkerScopeRules.LoopApp(_workspace, OwnerId),
                settings.WebFetchMode, FeatureCatalog.WebFetchesOf(_workspace), sessionId: OwnerId);
            TraceWriter trace;
            try
            {
                trace = TraceWriter.Start(_workspace, "btw", text, model);
            }
            catch (Exception ex)
            {
                Notify(Localization.T("创建 trace 失败"), ex.Message, error: true);
                return;
            }

            var history = new List<LlmMessage>(context ?? []);
            var reasoner = Reasoners.Create(settings, model, _effort, _workspace, approve);
            var turn = new ChatTurn
            {
                User = new ChatMessage("user", text),
                Assistant = new ChatMessage("assistant", ""),
                Streaming = true,
                Notice = hostNotice,
                NoticeKind = hostNotice ? "host" : "",
                // 新轮次按全局设置决定默认展开/收起
                ThinkingExpanded = settings.ThinkingExpandedByDefault
            };

            _book.AddTurn(turn);
            SetRunning(true);
            trace.SkillSet(skills, skillProblems);
            trace.Message("user", $"[btw] {text}");

            _streamBuffer.Clear();
            var timeline = new RunTimeline();
            // 正文喂进时间线的进度：正文出现即分段，正文之后的思维另起一段折叠区
            int answerLen = 0;
            long lastDeltaUi = 0;
            // 当前挂在正文区的模型进度行（「等待模型响应…」/重试）：思维链一动就撤掉它，
            // 否则状态行一直占着正文，ChatFlow 的思维链尾部闪现永远轮不到（与 Worker/Loop 同一口径）
            string progressText = null;
            // 把缓冲区里还没进时间线的正文补进去。250ms 节流会跳过大部分 delta，只在采样点补的话，
            // 每步正文只剩开头一两个字符（实测「现在现在现在现在现在补 `CoreCore」），工具开始前必须补一次。
            string FlushAnswer()
            {
                string snapshot;
                lock (_streamBuffer) snapshot = _streamBuffer.ToString();
                string visible = AgentToolCallParser.CutToolCallText(snapshot);
                if (visible.Length > answerLen)
                {
                    lock (timeline) timeline.Answer(visible[answerLen..]);
                    answerLen = visible.Length;
                }
                return visible;
            }
            Action<string> onDelta = piece =>
            {
                lock (_streamBuffer) _streamBuffer.Append(piece);
                // 逐 token 整段 ToString + 清洗是 O(n²)：250ms 合并一次，收尾用最终正文
                long now = Environment.TickCount64;
                if (now - Interlocked.Read(ref lastDeltaUi) < 250) return;
                Interlocked.Exchange(ref lastDeltaUi, now);
                string visible = FlushAnswer();
                if (visible.Length == 0) return;
                RunOnUi(() =>
                {
                    progressText = null;
                    turn.ToolStatusText = null;
                    lock (timeline) SyncPhases(turn, timeline);
                    _chat.UpdateStreamingMessage(turn, LlmTextSanitizer.StripSafetyLines(visible));
                });
            };

            var reasoningBuffer = new StringBuilder();
            long lastReasoningUi = 0;
            Action<string> onReasoning = piece =>
            {
                lock (reasoningBuffer) reasoningBuffer.Append(piece);
                lock (timeline) timeline.Thinking(piece);
                long now = Environment.TickCount64;
                if (now - Interlocked.Read(ref lastReasoningUi) < 250) return;
                Interlocked.Exchange(ref lastReasoningUi, now);
                string snapshot;
                lock (reasoningBuffer) snapshot = reasoningBuffer.ToString();
                RunOnUi(() =>
                {
                    turn.ReasoningText = snapshot;
                    // 思维链已经在流：撤掉「等待模型响应…」这类进度行，否则正文区一直挂着它，
                    // ChatFlow 的思维链尾部闪现永远轮不到（与 Worker/Loop 同一口径）
                    if (turn.AssistantText.Length == 0 && turn.ToolStatusText == progressText) turn.ToolStatusText = null;
                    lock (timeline) turn.TimelineText = timeline.Render();
                    lock (timeline) SyncPhases(turn, timeline);
                    // 与 Worker 一致：正文只由 onDelta 写（已过滤协议原文），推理增量只刷新思考区
                    _chat.UpdateStreamingMessage(turn, null);
                });
            };

            void ResetStream()
            {
                lock (_streamBuffer) _streamBuffer.Clear();
                lock (reasoningBuffer) reasoningBuffer.Clear();
                answerLen = 0;
                lock (timeline) timeline.DropThinking();
                RunOnUi(() =>
                {
                    turn.ReasoningText = "";
                    lock (timeline) turn.TimelineText = timeline.Render();
                    lock (timeline) SyncPhases(turn, timeline);
                    _chat.UpdateStreamingMessage(turn, "", true);
                    RefreshChat();
                });
            }

            // 长命令交代：与 Loop 同一做法，Shell 超 5 秒时报状态
            void ShowSlow(string s) => RunOnUi(() =>
            {
                progressText = null;
                turn.ToolStatusText = string.IsNullOrEmpty(s) ? null : s;
                RefreshChat();
            });
            OpenLoop.Core.Tools.Builtin.ProcessRunner.SlowCommand += ShowSlow;

            // 宿主接线（与 Worker/Loop 共用 ReasonerWiring）：即时通报 → 状态行；原生工具 → trace + 步骤流。
            ReasonerWiring.Attach(reasoner, new ReasonerWiring.Host
            {
                Notice = s => RunOnUi(() =>
                {
                    progressText = null;
                    turn.ToolStatusText = string.IsNullOrEmpty(s) ? null : s;
                    RefreshChat();
                }),
                NativeTool = tool =>
                {
                    trace.NativeTool(tool);
                    var step = ReasonerWiring.NativeStep(tool);
                    RunOnUi(() =>
                    {
                        turn.ToolStepCount++;
                        turn.ToolTotalMs += step.DurationMs;
                        string line = step.DisplayLine;
                        turn.ToolCallLines = string.IsNullOrEmpty(turn.ToolCallLines)
                            ? line
                            : turn.ToolCallLines + "\n" + line;
                        turn.AddToolDetail(step.DetailLine);
                        turn.ToolTraceText = turn.ToolCallLines;
                        lock (timeline) timeline.Tool(line);
                        lock (timeline) turn.TimelineText = timeline.Render();
                        lock (timeline) SyncPhases(turn, timeline);
                        RefreshChat();
                    });
                },
                ShouldStop = () => _cts?.IsCancellationRequested == true,
                // 模型进度（等待响应/上下文压缩）：首 token 前的长等待要有交代（与 Worker/Loop 同一口径）。
                // 本轮已有正文/思维链/工具行时不再挂：它会顶掉正文区的工具行与思维链尾部闪现。
                ModelProgress = progress => RunOnUi(() =>
                {
                    // 只在这一轮还什么都没有时挂进度行：已有正文/思维链/工具行时它会顶掉正文区的
                    // 工具行与思维链尾部闪现（与 Worker/Loop 同一口径）
                    if (turn.AssistantText.Length > 0 || turn.ReasoningText.Length > 0
                        || !string.IsNullOrEmpty(turn.ToolCallLines)
                        || (!string.IsNullOrEmpty(turn.ToolStatusText) && turn.ToolStatusText != progressText)) return;
                    string label = ReasonerWiring.ProgressLabel(progress);
                    progressText = string.IsNullOrEmpty(label) ? null : label;
                    turn.ToolStatusText = progressText;
                    RefreshChat();
                })
            });

            var loop = new AgentLoop(tools, reasoner, policy,
                onStep: step =>
                {
                    RunOnUi(() =>
                    {
                        turn.ToolStepCount++;
                        turn.ToolTotalMs += step.DurationMs;
                        string line = step.DisplayLine;
                        turn.ToolCallLines = string.IsNullOrEmpty(turn.ToolCallLines)
                            ? line
                            : turn.ToolCallLines + "\n" + line;
                        turn.AddToolDetail(step.DetailLine);
                        turn.ToolTraceText = turn.ToolCallLines;
                        lock (timeline) timeline.Tool(line);
                        lock (timeline) turn.TimelineText = timeline.Render();
                        lock (timeline) SyncPhases(turn, timeline);
                        turn.ToolsFinished();
                        RefreshChat();
                    });
                    trace.Step(step);
                },
                onToolStart: (name, args) =>
                {
                    // 本步正文先补进时间线，再清缓冲：节流窗口里的尾巴不能跟着缓冲区一起丢掉
                    FlushAnswer();
                    lock (_streamBuffer) _streamBuffer.Clear();
                    answerLen = 0;
                    string hint = AgentStepRecord.InFlightLine(name, args);
                    RunOnUi(() =>
                    {
                        lock (timeline) SyncPhases(turn, timeline);
                        turn.AssistantText = "";
                        turn.ToolStarted(hint);
                        _chat.UpdateStreamingMessage(turn, "", true);
                        RefreshChat();
                    });
                },
                confirmContinue: AskOnUi,
                skills: skills);

            string systemPrompt = loop.BuildSystemPrompt(
                null, rules,
                settings.UseAgentsMd
                    ? AgentsInstructions.Load(_workspace, AppSettings.GlobalAgentsPath)
                    : null,
                _workspace);
            history.Insert(0, new LlmMessage("system", systemPrompt));
            trace.SystemPrompt(systemPrompt);

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            string outcome = "error";

            try
            {
                var result = await Task.Run(
                    () => loop.RunAsync(history, text, ct, ModelChoices.ContextLimit(model, settings),
                        () => ct.IsCancellationRequested, onDelta, onReasoning, ResetStream,
                        // 一次模型请求 = 一步：分段按它切（设置项「流式输出样式」）
                        (messages, tokens) => { lock (timeline) timeline.Step(); }),
                    ct);

                FlushAnswer();
                turn.Streaming = false;
                turn.ToolStatusText = null;
                lock (reasoningBuffer) turn.ReasoningText = reasoningBuffer.ToString();
                lock (timeline) turn.TimelineText = timeline.Render();
                turn.AssistantText = ChatText.CleanAnswer(result.FinalAnswer, result.FinishReason);
                lock (timeline) timeline.FeedAnswerTail(turn.AssistantText);
                lock (timeline) SyncPhases(turn, timeline);
                trace.Message("assistant", turn.AssistantText);

                outcome = result.BudgetExhausted ? "budget"
                    : result.StoppedByUser || result.StoppedByGuard ? "stopped"
                    : "ok";
                trace.Finish(outcome, turn.AssistantText, result.ChatCost, result.Guards);
                _lblStatus.Text = string.Format(Localization.T("SideWorkStatus"), outcome, result.Steps.Count);
            }
            catch (OperationCanceledException)
            {
                outcome = "stopped";
                turn.Streaming = false;
                turn.ToolStatusText = null;
                lock (reasoningBuffer) turn.ReasoningText = reasoningBuffer.ToString();
                if (string.IsNullOrEmpty(turn.AssistantText)) turn.AssistantText = Localization.T("（已停止）");
                AppLog.Info("旁路轮被停止：来源=external-cancel");
                trace.Finish("stopped", turn.AssistantText, stopSource: "external-cancel");
                _lblStatus.Text = Localization.T("只读 · stopped");
            }
            catch (Exception ex)
            {
                AppLog.Error("旁路任务失败", ex);
                turn.Streaming = false;
                turn.ToolStatusText = null;
                turn.AssistantText = LoopView.FailedText(ex.Message);
                trace.Finish("error", turn.AssistantText);
                _lblStatus.Text = Localization.T("只读 · error");
                Notify(Localization.T("旁路执行失败"), ex.Message, error: true);
                // 免费额度耗尽：让 ConnMan 换节点，就绪后重跑同一条旁路任务（旁路没有「继续」的会话，
                // 只能把这次请求原样再发一遍）。回调在后台线程，Run 会碰控件，必须回 UI 线程。
                if (policy.FreeLimitRecovery && ServerNotice.IsQuotaFailure(turn.AssistantText))
                {
                    // 与 Worker/Loop 同口径：换节点要时间，一直退避重试到 ConnMan 报就绪或节点试完。
                    FreeLimitRecovery.TryStart(_recoveryKey, model, UserEpochOf, _ =>
                    {
                        if (UserEpochOf() == null) return false;
                        // 这次是自愈重跑：结果交给下一轮（真正跑完那次）落盘，失败轮不单独落
                        RunOnUi(() => Run(text, context, hostNotice, landOnFinish: false));
                        return true;
                    }, _recoveryKey);
                }
            }
            finally
            {
                OpenLoop.Core.Tools.Builtin.ProcessRunner.SlowCommand -= ShowSlow;
                trace.Dispose();
                _cts?.Dispose();
                _cts = null;
                SetRunning(false);
                RefreshChat();
                // 旁路一轮结束（正常/失败/停止都算）：宿主落一份会话历史，结果不丢、可继续对话；
                // 侧栏这一页原样保留，不摘标签、不开会话页
                if (landOnFinish)
                {
                    Completed?.Invoke(Snapshot(), _model, _effort);
                    // 告诉用户结果同时进了会话历史（列表里按「旁路」标题找得到），免得以为跑完就没了
                    _lblStatus.Text = _lblStatus.Text + " · " + Localization.T("SideWorkLandedHint");
                }
            }
        }

        /// <summary>把时间线的分段同步进回话数据；分段正文过一遍安全行清洗，与正文区一致。</summary>
        private void SyncPhases(ChatTurn turn, RunTimeline timeline)
        {
            var style = RunTimeline.StyleOf(_settings?.Invoke()?.StreamStyle);
            turn.Phases.Clear();
            foreach (var phase in timeline.RenderPhases(style))
                turn.Phases.Add((phase.Step, phase.StepSpan, phase.Thinking,
                    LlmTextSanitizer.StripSafetyLines(phase.Answer ?? "")));
        }

        private void SetRunning(bool running)
        {
            _running = running;
            if (running) _lblStatus.Text = Localization.T("只读 · 运行中…");
        }

        private void RefreshChat() => _book.RaiseTextChanged();

        private void RunOnUi(Action action)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }

        private bool AskOnUi(string message)
            => ApprovalGate.Confirm(this, _hostTitle, message, ActivatePage);

        /// <summary>分级审批：越界访问与风险操作才问用户，可「后续都许可」。</summary>
        private OpenLoop.Core.Safety.ApprovalDecision AskApproval(OpenLoop.Core.Safety.ApprovalRequest request)
        {
            // 旁路挂在某个会话页下：弹框带上该会话标题，多会话并发时可辨认
            request.Source = _hostTitle;
            return ApprovalGate.Ask(this, _settings, request, _workspace);
        }

        private void Notify(string title, string text, bool error = false)
        {
            var form = FindForm();
            if (form == null) return;
            title = Localization.Translate(title);
            text = Localization.Translate(text);
            // 与所属会话同一口径：留久一点，并给一键回到该会话的入口
            AppNotify.Show(form, title, text, error, ActivatePage,
                error ? AntdUI.TType.Error : AntdUI.TType.Info, _hostTitle);
        }
    }
}
