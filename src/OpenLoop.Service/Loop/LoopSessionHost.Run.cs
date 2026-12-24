using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Trace;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Media;
using OpenLoop.Service.Models;
using OpenLoop.Service.Plugins;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;
using Session = OpenLoop.Service.Sessions.HostSession<OpenLoop.Service.Loop.LoopTurn>;
using PendingSend = OpenLoop.Service.Sessions.PendingSend;
using Prompt = OpenLoop.Service.Sessions.HostPrompt;

namespace OpenLoop.Service.Loop
{
    /// <summary>
    /// LoopSessionHost 的轮次运行管线：Loop 角色（LoopPrompt）+ LoopScope 权限 + Loop 工具面。
    /// 显示回调全部进快照字段（Revision 驱动），界面只轮询投影。
    /// </summary>
    public sealed partial class LoopSessionHost
    {
        /// <summary>安全回顾要问用户的问题：与审批框同一套界面（Category=security），1/2 = 处理，0 = 暂不处理或超时。</summary>
        private protected override int AskSecurity(Session session, string text, CancellationToken ct)
            => Ask(session, "confirm", SecurityReview.PromptCategory, text, "", "", "", ct);

        /// <summary>审批类别：outside（工作区外）/ sensitive（风险操作）。</summary>
        private ApprovalDecision Approve(Session session, ApprovalRequest request, CancellationToken ct)
        {
            var settings = session.Settings();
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

        /// <summary>把问题挂进会话快照，等界面调 ResolvePrompt；60 秒没人答按拒绝。</summary>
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

        /// <summary>
        /// 冷启动整理：空闲超过一小时或换了模型时才做，且每个会话只做一次。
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
            var turn = new LoopTurn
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
            session.State = Running;
            session.RoundStartedAt = DateTime.UtcNow;
            session.ThrottleHitThisTurn = false;   // 限流提示只在本轮内保持（F-4923475c，与 Worker 同口径）
            // 普通轮开跑：上一轮留下的「回顾待跑」标记到此作废，免得把普通轮误当成回顾轮而漏掉回顾
            if (!IsSecurityReviewRound(text)) session.SecurityReviewPending = false;
            session.Revision++;
            session.CheckpointEvery = ChatHistory.CheckpointIntervalOf(session.Workspace);
            BeginRound(session);

            // 上一轮的 CTS 一律不 Dispose（与 Worker 侧同一口径）：它的令牌还握在那一轮的
            // Task.Run 手里，那边要等 Persist 与读激活集之后才取 cts.Token；这里 Dispose 会让
            // 对方抛 ObjectDisposedException（`.Token` getter 直接抛），或者让后续 Register/
            // Task.Delay(token) 抛「The CancellationTokenSource has been disposed.」，
            // 被各自的 catch 记成整轮 error。CTS 不带计时器、不碰 WaitHandle，交 GC 即可。
            var cts = new CancellationTokenSource();
            var ct = cts.Token;
            session.Cancel = cts;
            session.Interrupt = false;
            session.StopSource = null;

            // 留言板报到：身份剥掉 "loop-" 前缀（I-会话id，与壳内 Loop 会话一致）
            OpenLoop.Service.Web.SessionBoard.Opening(
                AgentIdentity.IdForLoop(session.Id, session.Workspace), "Loop", session.Workspace, session.Model, text);
            // 环境缺口（缺 git / 源码过旧）每个会话提示一次：按宿主消息落进队列（noticeKind=host），
            // 界面折行淡黄底，不冒充用户输入、也不算 agent 自动插入
            if (!session.EnvironmentNoticed)
            {
                session.EnvironmentNoticed = true;
                string notice = EnvironmentGuide.Notice(EnvironmentGuide.Cached, session.Workspace);
                if (notice.Length > 0)
                    session.Pending.Add(new PendingSend { Text = notice, Tag = "host", NoticeKind = "host" });
            }

            string id = session.Id;
            // 流式正文只写截掉协议片段后的部分（CutToolCallText）：协议原文不能出现在正文里
            string stream = "";
            int answerLen = 0;
            int promptTokens = 0, liveTokens = 0;
            // 正文区当前挂的是「等待模型响应…」这类进度行：思维链一动就得撤（与 Worker 同一口径），
            // 否则状态行一直占着正文，ChatFlow 的思维链尾部闪现永远不出现。
            bool progressStatus = false;
            var settings = session.Settings();
            string model = session.Model;
            string effort = session.Effort;

            var request = new WorkerRunRequest
            {
                Settings = settings,
                Workspace = session.Workspace,
                Model = model,
                Effort = effort,
                SessionId = session.Id,
                Tag = "loop",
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
                // 调查卡（AskUser）：锚在本会话最后一轮，卡片随 Loop 会话页渲染
                Survey = () =>
                {
                    lock (_lock) return (session.Id, session.Turns.Count - 1);
                },
                History = history,
                // 后台命令由宿主盯着：结束/超时后送回本会话（运行中插进当前轮，空闲另起一轮；与 Worker 同一套）
                Background = command => TrackBackground(session, command),
                // 外部 agent 任务（OpenCodeTask / DshTask）：同样后台跑、宿主消息回调
                BackgroundAgent = (task, work) => TrackAgentTask(session, task, work),
                // 运行中到达的宿主消息（后台回调等）：每个 step 边界插进当前轮，不等这一轮收尾
                Inbox = () => TakeInbox(session),
                Approve = approval => Approve(session, approval, ct),
                ConfirmContinue = message => Ask(session, "continue", "", message, "", "", "", ct) > 0,
                ShouldStop = () => ShouldStopRun(session),
                StopSource = () =>
                {
                    // 与 Worker 侧 StopSourceOf 同语义：硬停（无软打断标记、无即时项）收尾时按 user-stop 记
                    lock (_lock)
                    {
                        if (session.Interrupt) return "interrupt";
                        var immediate = session.Pending.FirstOrDefault(p => p.Immediate && !p.Held);
                        if (immediate == null) return "user-stop";
                        return immediate.Auto ? "notice-immediate" : "queue-immediate";
                    }
                },
                // 模型进度（等待响应/上下文压缩）写进执行中提示：与 Worker 同一口径
                // （本轮已有正文/思维链/工具行时不挂：会顶掉工具行与思维链尾部闪现）
                ModelProgress = progress =>
                {
                    lock (_lock)
                    {
                        MarkNotice(session, ReasonerWiring.ProgressLabel(progress));
                        // 只在这一轮还什么都没有时挂进度行：已有正文/思维链/工具行时它会顶掉正文区的
                        // 工具行与思维链尾部闪现，用户就只看得到「等待模型响应…」（与 Worker 同一口径）
                        if (turn.Assistant.Length > 0 || turn.Reasoning.Length > 0 || turn.ToolLines.Length > 0
                            || (turn.Status.Length > 0 && !progressStatus))
                            return;
                        turn.Status = ReasonerWiring.ProgressLabel(progress);
                        progressStatus = turn.Status.Length > 0;
                        session.Revision++;
                    }
                },
                Started = ctx =>
                {
                    lock (_lock)
                    {
                        session.TraceDirectory = ctx.TraceDirectory;
                        turn.Checkpoint = ctx.Checkpoint;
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
                        // 正文只放截掉协议片段后的部分：别让协议原文先闪现
                        turn.Assistant = AgentToolCallParser.CutToolCallText(stream);
                        // 正文出来了：等待提示让位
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
                        // 思维链已经在流：撤掉「等待模型响应…」，正文区让给思维链尾部闪现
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
                Notice = t =>
                {
                    // 与 Worker 同一口径：提示落日志，事后能看出「静默」窗口在等什么
                    if (!string.IsNullOrWhiteSpace(t)) AppLog.Info("会话状态：" + t);
                    lock (_lock)
                    {
                        MarkNotice(session, t);
                        turn.Status = t ?? "";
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
                        string line = step.DisplayLine;
                        turn.ToolLines = string.IsNullOrEmpty(turn.ToolLines) ? line : turn.ToolLines + "\n" + line;
                        turn.AddToolDetail(step.DetailLine);
                        (turn.TimelineRun ??= new RunTimeline()).Tool(line);
                        // 一批工具收尾：正文区的执行中提示整批清除（并行批次也是一起清）
                        turn.Status = "";
                        progressStatus = false;
                        turn.Steps++;
                        turn.Ms += step.DurationMs;
                        session.Revision++;
                    }
                    // 中途快照：整轮可能跑很久，只在收尾落盘的话进程一崩就整段丢失
                    Checkpoint(session);

                    // 留言板进度：同工作区的其他会话据此看这一步改了什么、成没成
                    string note = step.DisplayLine.Replace(" >> ", "");
                    if (!string.IsNullOrEmpty(step.Summary)) note += " → " + step.Summary;
                    OpenLoop.Service.Web.SessionBoard.Working(
                        AgentIdentity.IdForLoop(session.Id, session.Workspace), note);
                }
            };

            _ = Task.Run(async () =>
            {
                // 这一轮先落盘再开跑（发消息即 Persist 同一口径）：中途崩了至少不丢这条需求。
                // 放在后台任务里是因为 Start 的调用方持有 _lock，写几十 MB 的文件不该压在里面。
                Persist(session);
                // 开轮就换掉占位标题：轮次可能跑很久（分诊、大任务）或根本收不了尾（卡在模型、进程重启），
                // 只在收尾生成会让这类会话永远停在「反馈 14:39」「分诊 findings 14:58」上。
                MaybeProvisionalTitle(session);

                WorkerRunResult result;
                try
                {
                    result = await RunLoopAsync(session, request, text, ct).ConfigureAwait(false);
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
                    AppLog.Error("Loop 会话失败", ex);
                    result = new WorkerRunResult { Outcome = "error", ErrorMessage = ex.Message, FinalAnswer = ex.Message };
                }

                // 免费额度自愈：拿到结果的第一个动作，早于任何可能抛异常的收尾（锁内整理、连续失败护栏、
                // 队列续发、安全回顾、标题、留言板）。这里是一圈未观察的 Task，任何一处抛异常都会把后面的
                // 自愈整段吞掉、且日志里只留一句「Loop 轮执行失败」（2026-12-10 / 12-11 连续三次实测）。
                // 判定与触发合一，不依赖后面任何步骤先成功。
                bool freeLimitRecovering = FreeLimitRecovery.Recover("Loop", id, session.Workspace, result.Outcome,
                    result.ErrorMessage,
                    string.IsNullOrWhiteSpace(turn.Model) ? session.Model : turn.Model,
                    () => UserEpochOf(id),
                    t => Send(id, "task", t, noticeKind: "host"));
                // 顶层兜底：从锁内整理到收尾落盘，任何一处抛异常都不能静默——这里是一圈未观察的 Task，
                // 吞掉之后只剩「会话停在运行中」，日志里连一行原因都没有（2026-12-11：14:21 那轮
                // 「Loop 轮执行失败」之后既没有判定行也没有后处理失败行，说明死在锁内整理那一段）。
                // 自愈已在上面跑过，这一层只保证落盘、状态复位与原因留痕。
                // 收尾阶段（F-faa3863c）：catch 只记「收尾失败」时看不出卡在整理/续发/标题/通知哪一步；只记阶段名，不改时序。
                string stage = "整理本轮结果";
                try
                {
                string failedModel = null;
                bool startedNext = false;
                bool suggestSwitch = false;
                List<SecurityEvent> securityEvents = null;
                // 本轮撞出更小的真实上限（错误文案学回来的）要在锁外读盘，读完在锁内落到会话上（与 Worker 同口径）。
                int learnedLimit = LearnedLimitFor(session);
                lock (_lock)
                {
                    // 安全回顾只统计这一轮的动作：下面的 Start 会为下一轮清空，所以一进来就先摘走
                    securityEvents = TakeSecurityEvents(session);
                    // 用这一轮实际发出去的模型：session.Model 可能在本轮跑动期间被换掉，
                    // 读它会拿「换后的模型」去判 opencode 免费（实测 2026-12-09：AMD2 上判成不是免费模型，跳过自愈）
                    failedModel = string.IsNullOrWhiteSpace(turn.Model) ? session.Model : turn.Model;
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
                    turn.Transcript = result.Transcript?.ToList();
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
                    (turn.TimelineRun ??= new RunTimeline()).FeedAnswerTail(turn.Assistant);
                    session.Outcome = result.Outcome;
                    session.Cost = result.Cost;
                    session.ContextTokens = result.ContextTokens ?? session.ContextTokens;
                    // 学到更小的真实上限就下调：界面占用占比与下一次压缩都按它算（只降不升，与 Worker 同口径）
                    if (learnedLimit > 0 && (session.ContextLimit <= 0 || learnedLimit < session.ContextLimit))
                        session.ContextLimit = learnedLimit;
                    session.Steps = turn.Steps;
                    session.State = result.Outcome == "ok" ? Done : Interrupted;
                    session.Revision++;

                    // 连续失败护栏：与 Worker 侧同一口径（ServerNotice.FailureGate），达阈值只落一条提示建议换模型。
                    // opencode 免费模型正在让 ConnMan 换节点时不计数（换节点要时间，同 Worker 侧）。
                    stage = "连续失败护栏";
                    if (result.Outcome == "error")
                    {
                        if (!freeLimitRecovering)
                            suggestSwitch = ServerNotice.FailureGate.RecordFailure(id, failedModel, result.ErrorMessage);
                    }
                    else
                        ServerNotice.FailureGate.RecordSuccess(id);

                    // 已交给本轮、但没换来下一次请求的宿主消息（模型正好在这一步收尾）：放回队列，别让回调静默消失
                    stage = "放回未送达的宿主消息";
                    RequeueUnsent(session);

                    // 失败轮不续发用户消息，等新的输入激活会话（与 Worker/LoopView 同一口径）。
                    // 宿主自己排的「继续」是这次失败的重试动作，不能跟着一起压住：自愈往往在收尾还没跑完时
                    // 就把「继续」排进来（那时会话仍是运行中），压住就再没人取它（429 后收不到继续）。
                    bool hostContinue = session.Pending.FirstOrDefault(p => !p.Held)?.NoticeKind == "host";
                    stage = "续发下一轮";
                    if (!session.Paused && session.Pending.Count > 0
                        && (result.Outcome != "error" || hostContinue))
                    {
                        var batch = TakeBatch(session.Pending);
                        if (batch.Count > 0)
                        {
                            startedNext = true;
                            Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                                MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]));
                        }
                    }

                    // 用户显式点的「立即发送」：哪怕被顶替的那轮以 error 收尾，
                    // 这条已从 Pending 摘出，不发就等于消息凭空消失（与 Worker 侧同一口径）。
                    var sendSingle = session.SendSingleAfterStop;
                    session.SendSingleAfterStop = null;
                    if (sendSingle != null)
                    {
                        startedNext = true;
                        Start(session, sendSingle.Tag ?? "task", sendSingle.Text, sendSingle.ImageModel,
                            sendSingle.Attachments, sendSingle.Context, NoticeKindOf(sendSingle));
                    }
                }

                // 免费额度自愈已在拿到 result 的第一时间处理（见上，早于锁内整理）
                // 收尾里的旁支（安全回顾 / 兜底标题 / 留言板）任何一处抛异常都会让后面的 Persist 与
                // RaiseChanged 一起断掉，会话在壳里就永远停在「运行中」——这里只有一圈未观察的 Task。
                try
                {
                    // 安全回顾评估（锁外）：与 Worker 侧同一套，回顾轮自己不会再触发（防无限循环）
                    // 传 None 不传本轮的 ct：这一轮收尾期间可能已续发下一轮，收尾用的令牌不该跟着新轮走
                    // （2026-12-11 实测：取已释放的 CTS .Token 会抛 ObjectDisposedException，把整段收尾一起吞掉）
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
                        AgentIdentity.IdForLoop(session.Id, session.Workspace), result.Outcome, result.ErrorMessage,
                        turn.Assistant);

                    // 这一轮收尾了：在留言板上改回空闲（紧接着开了下一轮的话 Start 已重新标成运行中）
                    if (!startedNext)
                        OpenLoop.Service.Web.SessionBoard.Finished(
                            AgentIdentity.IdForLoop(session.Id, session.Workspace));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Loop 轮后处理失败：" + ex.Message);
                }

                // 免费额度自愈已在本轮收尾最前面处理（见上）
                stage = "落盘与通知";
                RaiseChanged(id);
                Persist(session);

                // 连续失败到阈值：在失败轮落一条宿主提示建议换模型（与 Worker 侧同一句口径）。
                stage = "失败护栏提示";
                if (suggestSwitch)
                    NoteHost(session, "同一模型已连续失败 " + ServerNotice.FailureGate.SuggestSwitchAfter
                        + " 次，建议换一个模型再试（用底部模型下拉切换后发送，或等额度窗口重置）。");

                // 本轮把命令交给了运行时的后台（随会话清理被杀、不会回调）：提醒模型改用 background=true，
                // 否则它会照着运行时那句「完成后会回来」向用户承诺一个不存在的回调。
                if (!string.IsNullOrWhiteSpace(result.NativeBackground) && !session.BackgroundWarned)
                {
                    stage = "后台命令提醒";
                    session.BackgroundWarned = true;
                    EnqueueAuto(session, OpenLoop.Core.OpenCode.NativeBackground.Warning(result.NativeBackground),
                        "host");
                }
                }
                catch (Exception ex)
                {
                    AppLog.Error($"Loop 轮收尾失败（阶段：{stage}）：{ex.GetType().Name}: {ex.Message}", ex);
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
                        AppLog.Error("Loop 轮收尾复位失败（" + stage + "）", inner);
                    }
                }
            });
        }

        /// <summary>
        /// 后台命令交给宿主盯：结束或超时后把结果送回会话。
        /// 会话正在跑这一轮就把结果插进当前轮（下一个 step 边界喂给模型）——等这一轮收尾再另起一轮，
        /// 结果往往已经过期。会话空闲才另起一轮；已删除的会话丢弃结果。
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
        /// 跑完/超时后把结果作为宿主消息送回会话（与 Worker 同一套 Deliver）。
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
        /// 不再另起一条独立轮堆在会话底部（与 Worker 同一口径）。
        /// 返回 false = 会话已不存在。
        /// </summary>
        /// <param name="label">非空 = 某个后台命令的结果：模型侧据此销掉「已受理未完成」的挂起项。</param>
        /// <param name="originTurnIndex">发起轮在 <see cref="Session.Turns"/> 里的下标（-1 = 未知，退回另起一轮）。</param>
        internal bool Deliver(string id, string text, string label = null, int originTurnIndex = -1)
        {
            Session session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return false;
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
            return EnqueueAuto(session, text, "background", suppressUi: true);
        }

        /// <summary>
        /// 把待插的宿主消息交给当前轮（每个 step 边界问一次）。交出去的消息记在 InboxHanded：
        /// 只有真正发出下一次模型请求才算送达，收尾时仍未送达的放回队列（见 <see cref="RequeueUnsent"/>）。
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
                    // 而不是全堆到整轮答复末尾（与 Worker 同一口径）。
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

        /// <summary>
        /// 宿主自动插入一条消息（后台回调）：空闲直接开跑，运行中/已暂停排在队尾。
        /// 不走 <see cref="Send"/>：后台回调不是「用户又说话了」，不该解除暂停、也不该重置自愈重试。
        /// </summary>
        private bool EnqueueAuto(Session session, string text, string tag, bool suppressUi = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            lock (_lock)
            {
                session.Revision++;
                if (session.State == Running || session.Paused)
                    session.Pending.Add(new PendingSend
                    {
                        Text = text, Tag = tag, Auto = true, NoticeKind = tag, SuppressUi = suppressUi
                    });
                else
                    Start(session, tag, text, noticeKind: tag, suppressUi: suppressUi);
            }

            RaiseChanged(session.Id);
            return true;
        }

        /// <summary>
        /// Loop 角色的运行管线：LoopScope 权限 + Loop 工具面 + LoopPrompt 提示词，
        /// 复用 WorkerSessionService 的 AgentLoop 编排（激活集、技能、trace、自愈挂在宿主侧）。
        /// </summary>
        private async Task<WorkerRunResult> RunLoopAsync(Session session, WorkerRunRequest request,
            string originalText, CancellationToken ct)
        {
            // Loop 会话在 I 的留言板上登记（I-会话id，剥掉 "loop-" 前缀）：提示词、peer-board 技能、
            // Puppet 工具的 say/book/chat 都靠这个身份识别自己与工作区（与 A 里 WorkerSessionService 同一口径）。
            using var identity = AgentIdentity.Begin(
                AgentIdentity.IdForLoop(session.Id, session.Workspace), "self", session.Workspace);
            var settings = request.Settings ?? new AppSettings();
            string workspace = request.Workspace?.Trim() ?? "";
            // /complain 的 Loop 会话建在 OpenLoop 工作区；来源会话（用户项目）只读，
            // 从衍生关系里取（壳创建会话时登记）。
            string sourceWorkspace = SessionLineage.Get(session.Id)?.SourceWorkspace;
            if (string.IsNullOrWhiteSpace(sourceWorkspace)) sourceWorkspace = workspace;
            // Loop 章程：只读来源会话的工作区与安装/配置路径，写只限本会话工作区（OpenLoop）
            //（全局配置许可才放开工作区外写入；来源会话只写 .openloop/tmp）
            var (outside, _) = WorkspacePermissions.Get(workspace);
            var (readScope, writeScope) = LoopScope.Create(
                ask: approval => Approve(session, approval, ct), sessionWorkspace: sourceWorkspace,
                allowOutside: settings.AutoApprove || settings.AllowOutsideWorkspace || outside);

            var skillCatalog = SkillCatalog.Load(workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath);
            var policy = FeatureCatalog.PolicyOf(workspace);
            // 激活集先取：技能与策略都从同一份激活集来（与 Worker 的 WorkerSessionService 同口径）。
            // 此前这里用 Active(null, null, …) 传空激活集，导致工作区里启用的 openui / ponytail 等技能
            // 对 Loop 全部不可见——Loop 拿得到 LoopApp 工具，却看不到 openui 的用法（2026-11-29 实测）。
            var activation = Loop?.LoadActivation(workspace);
            if (activation?.Activation != null)
                policy = FeatureCatalog.PolicyFrom(activation.Activation, activation.Features);
            else
                AppLog.Warn("拿不到激活集，本轮按当前策略运行：" + workspace);

            // 每轮重算同伴：同工作区有新会话加入时，技能清单带上协作入口
            var peers = SessionBoard.Peers(workspace, AgentIdentity.Id, remote: true);
            var activeSkills = ActiveSkills(activation, skillCatalog, peers, out var skillProblems);
            if (skillProblems.Count > 0)
                AppLog.Warn("技能不可用：" + string.Join("；", skillProblems));

            // 证据类工具（ReadEvidence/RecordFinding/MarkFinding）挂 OpenLoop 自身工作区的 .openloop：
// Loop 只处理 OpenLoop 的 findings。会话自己的 workspace 才是它该用的工作区（历史上被建成项目工作区的
// 遗留会话也一样）——绝不因为会话挂错了工作区，就把 OpenLoop 的问题记到用户项目账上。
            string evidenceRoot = string.IsNullOrWhiteSpace(LoopScope.SourceRoot) ? workspace : LoopScope.SourceRoot;
            // 插件与 Worker 同一份装配：工作区插件总在，全局插件看账本 limit.global_plugins
            using var plugins = PluginCatalog.For(workspace, policy);
            // 挂钩与 MCP 是全局安装、按本工作区激活：与 Worker 同一份装载与过滤口径
            using var extensions = ExtensionCatalog.Load(
                workspace,
                ExtensionCatalog.ActiveIds(activation?.Activation, HarnessObjects.Hook),
                ExtensionCatalog.ActiveIds(activation?.Activation, HarnessObjects.Mcp));
            var tools = ToolRegistry.Loop(readScope, writeScope, evidenceRoot, request.Approve, activeSkills,
                PuppetTools.For(policy.PuppetResultLimit)
                    .Concat(plugins.Tools())
                    .Concat(extensions.Tools())
                    .Concat(OpenLoop.Service.Models.ExternalAgentTasks.OpenCode(settings, workspace,
                        request.BackgroundAgent, request.Approve))
                    .Concat(OpenLoop.Service.Models.ExternalAgentTasks.Dsh(settings, workspace,
                        request.BackgroundAgent, request.Approve))
                    .Concat(ImageTools.For(workspace, settings, request.ImageModel, request.Attachments,
                        settings.ImageProfile))
                    .Concat(ImageRowTool.For(workspace, request.ImageRow))
                    // 调查卡：与 Worker 同一份接线（Loop 的卡也落在本工作区 .openloop/loop/surveys）
                    .Concat(WorkerScopeRules.AskUser(workspace, request.Survey))
                    // 协作：与 Worker 同一套工具，协作会话是同工作区的其他 Loop 会话。
                    // ReadSession 始终可用：@ 引用同工作区会话后模型按轮查（壳内 Loop 用壳的独立工具）。
                    .Concat(CollabTools.For(settings.EnableCollab ? this : null, session.Id,
                        includeReadSession: false))
                    .Concat(CollabTools.Read(this, session.Id))
                    // LoopApp：与 Worker 同一份工具，owner 是本 Loop 会话
                    .Concat(WorkerScopeRules.LoopApp(workspace, session.Id))
                    // 候选生成会话专用：只在 purpose=candidate 的会话里出现 SaveCandidate（其他会话没有）
                    .Concat(CandidateTools(session.Id, workspace))
                    // 源码过旧时的盘点入口：只出「二进制有、源码没有」的报告，改不改由 Loop 决定
                    .Concat(SelfHealTools.For(workspace))
                    // 技能目录是 harness 运行态，通用文件工具不写 .openloop；装/卸技能走专用工具（与设置页同一份实现）。
                    // Loop 是 OpenLoop 自身会话：可装/卸全局技能（%APPDATA%\OpenLoop\skills），Worker 侧只给项目技能库
                    .Concat([new OpenLoop.Core.Tools.Builtin.ManageSkillTool(
                        workspace, request.Approve,
                        globalRoot: AppSettings.GlobalSkillsPath,
                        globalStatePath: AppSettings.GlobalSkillsStatePath,
                        agentsRoot: AppSettings.AgentsSkillsPath)]),
                settings.WebFetchMode, FeatureCatalog.WebFetchesOf(workspace),
                background: null, readFileBoost: settings.ReadFileBoost,
                collectOutput: settings.ToolOutputCompress, sessionId: session.Id,
                runningVersion: OpenLoop.Service.Source.SourceSync.RunningVersion(),
                findings: settings.EnableFindings);

            string checkpoint = Snapshots.Create(writeScope.Root, "loop");
            if (checkpoint != null) AppLog.Info("snapshot " + checkpoint);

            var trace = TraceWriter.Start(workspace, "loop", request.Text, request.Model);
            // 原生 shell 被移到后台时留个记号：那个进程随会话清理被终止，本轮收尾后由宿主提醒模型
            string nativeBackground = null;
            // 宿主接线（与 Worker/旁路共用 ReasonerWiring）：通报、原生工具、进度、软停止一次接全
            var reasoner = Reasoners.Create(settings, request.Model, request.Effort, writeScope.Root, request.Approve);
            ReasonerWiring.Attach(reasoner, new ReasonerWiring.Host
            {
                Notice = request.Notice,
                NativeTool = tool =>
                {
                    trace.NativeTool(tool);
                    request.Step?.Invoke(ReasonerWiring.NativeStep(tool));
                    // 原生 shell 也是「执行了命令」：与 Worker 侧同一口径
                    TrackSecurity(session, tool.Tool, tool.Input);
                    nativeBackground ??= OpenLoop.Core.OpenCode.NativeBackground.Label(tool.Tool, tool.Output);
                },
                ModelProgress = request.ModelProgress,
                // 本地限流拦下请求：记进会话（Seq 自增），界面轮询时据此弹通知
                Throttled = (throttledModel, perMinute, waited) =>
                {
                    lock (_lock)
                    {
                        session.ThrottleSeq++;
                        session.ThrottleModel = throttledModel;
                        session.ThrottlePerMinute = perMinute;
                        session.ThrottleWaitedMs = (int)Math.Round(waited.TotalMilliseconds);
                        session.ThrottleHitThisTurn = true;   // 命中过就在本轮内一直算「限流中」（F-4923475c）
                        session.Revision++;
                    }
                },
                ShouldStop = request.ShouldStop
            });

            var loop = new AgentLoop(tools, reasoner, policy,
                onStep: step =>
                {
                    request.Step?.Invoke(step);
                    trace.Step(step);
                },
                onToolStart: (name, args) =>
                {
                    // 先统计安全动作，再转发界面进度行（与 Worker 侧同一口径）
                    TrackSecurity(session, name, args);
                    request.ToolStarted?.Invoke(AgentStepRecord.InFlightLine(name, args));
                },
                confirmContinue: request.ConfirmContinue,
                skills: activeSkills,
                hooks: extensions.Hooks().Append(
                    new OpenLoop.Core.Tools.OutputCompressHook(
                        workspace, session.Id, settings.ToolOutputCompress)).ToList());

            // 约定按实际动手的目录（源码根）取 AGENTS.md：Loop 从 /complain 起时会话工作区是别人的项目
            // 环境自足：缺口写进提示词的固定分节（与 Worker 侧同一份判定与文案）
            var environment = await EnvironmentGuide.ProbeAsync(ct);
            string systemPrompt = loop.BuildSystemPrompt(
                LoopRolePrompt.Role, LoopRolePrompt.Rules,
                settings.UseAgentsMd ? AgentsInstructions.Load(writeScope.Root, AppSettings.GlobalAgentsPath) : null,
                writeScope.Root, LoopRolePrompt.Access,
                appendix: ConditionalPrompts.Append(
                              LayoutGuide.Text(workspace, writeScope.Root, sourceWorkspace: sourceWorkspace)
                              + EnvironmentGuide.Text(environment, workspace),
                              settings.EnableCollab, settings.SecurityReview, settings.EnableFindings)
                          + CandidateAppendix(session.Id, workspace));
            request.History.Insert(0, new LlmMessage("system", systemPrompt));
            trace.SystemPrompt(systemPrompt);
            trace.SkillSet(activeSkills, skillProblems);
            trace.Message("user", request.Text);
            string prompt = string.IsNullOrWhiteSpace(request.Context) ? request.Text : request.Text + "\n\n" + request.Context;

            var result = new WorkerRunResult { TraceDirectory = trace.DirectoryPath };
            try
            {
                int contextLimit = ModelCatalog.ContextLimit(request.Model, settings);
                var run = await Task.Run(
                    () => loop.RunAsync(request.History, prompt, ct, contextLimit,
                        () => ct.IsCancellationRequested || (request.ShouldStop?.Invoke() ?? false),
                        request.Delta, request.Reasoning, request.ResetStream,
                        (messages, tokens) =>
                        {
                            request.ContextTokens?.Invoke(tokens);
                            trace.Request(messages, tokens);
                        },
                        request.Inbox),
                    ct);

                string answer = (run.FinalAnswer ?? "").Trim();
                if (run.StoppedByUser && string.IsNullOrWhiteSpace(answer))
                {
                    var last = session.Turns.LastOrDefault();
                    answer = last?.Assistant ?? ServerNotice.Stopped;
                }
                string outcome = run.BudgetExhausted ? "budget"
                    : run.StoppedByUser || run.StoppedByGuard ? "stopped"
                    : "ok";

                trace.Message("assistant", answer);
                // 谁打断的：护栏收尾不是用户停的（与 Worker 侧 StopSourceOf 同口径——那里是 request ?? run.StoppedByGuard，
                // 这里反过来问 request：request 只在有软打断/即时项时才说得出「谁停的」，护栏收尾要按 guard 记，
                // 否则复盘时所有上游故障都被记成「用户停的」，看不出真因）
                trace.Finish(outcome, answer, run.ChatCost, run.Guards,
                    outcome != "stopped" ? null
                        : run.StoppedByGuard ? "guard"
                        : request.StopSource?.Invoke() ?? "user-stop");

                result.Outcome = outcome;
                result.Steps = run.Steps.Count;
                result.Cost = run.ChatCost;
                result.FinishReason = run.FinishReason;
                result.FinalAnswer = answer;
                result.Transcript = run.Transcript;
                result.Compressed = run.Compressed;
                result.Compaction = run.Compaction;
                result.SystemHints = run.SystemHints;
                result.ContextTokens = run.ContextTokens;
                result.BudgetExhausted = run.BudgetExhausted;
                result.StoppedByUser = run.StoppedByUser;
                result.StoppedByGuard = run.StoppedByGuard;
                result.Checkpoint = checkpoint;
            }
            catch (OperationCanceledException)
            {
                result.Outcome = "stopped";
                result.FinalAnswer = ServerNotice.Stopped;
                result.StoppedByUser = true;
                trace.Message("assistant", result.FinalAnswer);
                AppLog.Info($"Loop 轮被停止：{session.Id} 来源={session.StopSource ?? "user-stop"}");
                trace.Finish("stopped", result.FinalAnswer, stopSource: session.StopSource ?? "user-stop");
            }
            catch (Exception ex)
            {
                AppLog.Error("Loop 轮执行失败", ex);
                result.Outcome = "error";
                result.ErrorMessage = ex.Message;
                result.FinalAnswer = ex.Message;
                trace.Message("assistant", ServerNotice.FailedPrefix + ex.Message);
                trace.Finish("error", result.FinalAnswer);
            }
            finally
            {
                trace.Dispose();
                // 失败/中断时 run.Transcript 拿不到：退回 AgentLoop 攒下的本轮消息，
                // 否则这一轮的上下文（含前面所有历史）全都丢了，下一轮只能当新对话。
                // 兜底只有一份，在 AgentLoop.MessageSnapshot 里（Worker 侧同一处）。
                result.Transcript ??= loop.MessageSnapshot();
            }
            result.NativeBackground ??= nativeBackground;
            return result;
        }

        /// <summary>
        /// 本轮可用的技能：从激活集里取（与 Worker 的 <c>WorkerSessionService</c> 同口径），再并上内置技能。
        ///
        /// 这里曾经写成 <c>SkillCatalog.Active(null, null, …)</c>——传空激活集等于「工作区里启用的技能
        /// 一个都不给 Loop」，但 LoopApp 工具照旧挂着，于是 Loop 拿得到工具却看不到 openui 的用法
        /// （2026-11-29 实测：Loop 只能自己去源码目录翻 SKILL.md）。
        /// 没有激活集时退回「只有内置技能」，不把未登记的内容塞进提示词。
        /// </summary>
        internal static IReadOnlyList<SkillInfo> ActiveSkills(
            ActivationPayload activation, IReadOnlyList<SkillInfo> catalog,
            IReadOnlyList<PeerInfo> peers, out IReadOnlyList<string> problems)
        {
            IReadOnlyList<SkillInfo> skills = [];
            problems = [];
            if (activation?.Activation != null)
            {
                skills = SkillCatalog.Active(activation.Activation,
                    activation.Features ?? new Dictionary<string, FeatureRecord>(), catalog, out problems);
                // 引用在、解析全空：以前会静默给一个空技能表，只能等用户撞上「未知技能」（F-4b2ec62e）
                int referenced = activation.Activation.Features?
                    .Count(f => f?.Id != null && f.Id.StartsWith(SkillCatalog.FeaturePrefix, StringComparison.Ordinal)) ?? 0;
                if (skills.Count == 0 && referenced > 0)
                    problems = [.. problems, $"激活集登记了 {referenced} 个技能，本轮可用 0 个"];
            }
            return BuiltinSkills.Merge(skills, peers?.Select(p => p.Summary()).ToList());
        }

        /// <summary>
        /// 流式期间的中途快照：按 CheckpointEvery 节流（limit.checkpoint_interval），与 Loop 侧同一口径。
        /// </summary>
        private void Checkpoint(Session session)
        {
            if (session.Turns.Count == 0) return;
            if (DateTime.UtcNow - session.LastCheckpointAt < session.CheckpointEvery) return;
            Persist(session);
        }

        /// <summary>进程要退出时的兜底：把还在跑的轮次立刻落一次。</summary>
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

        /// <summary>把会话的轮次写到 chats/（kind=loop，与壳内 Loop 会话同一个文件格式）。</summary>
        private protected override void Persist(Session session)
        {
            // 空闲释放期间 Turns 是空的：这里写盘会把对话文件写短甚至删掉（F-37d32f82）。
            // 任何要动历史的入口都已先 EnsureHistory，走到这里仍是释放态就说明只是快照/收尾路径，跳过。
            if (session.HistoryReleased) return;
            List<ChatEntry> entries;
            string workspace;
            string id;
            int steps;
            lock (_lock)
            {
                session.LastCheckpointAt = DateTime.UtcNow;
                workspace = session.Workspace;
                id = session.Id;
                // 步数取「已完成轮」与「正在跑的这轮」的较大者：中途快照也让列表显示真实进度（与 Worker 同口径）
                steps = CollabStatus.EffectiveSteps(session.Steps, session.Turns.LastOrDefault()?.Steps ?? 0);
                entries = session.Turns.Select(t => new ChatEntry
                {
                    User = t.User,
                    Assistant = t.Assistant,
                    Reasoning = t.Reasoning,
                    ToolLines = t.ToolLines,
                    ToolDetails = t.ToolDetails?.ToList() ?? [],
                    Timeline = t.TimelineRun?.Render() ?? t.Timeline,
                    // 写盘时的分段档位：SlimForStorage 据此判 step-tools 档的 Timeline 能否重建（null=旧文件）
                    StreamStyle = RunTimeline.StyleOf(session.Settings().StreamStyle).ToString(),
                    Phases = PhasesOf(t, RunTimeline.StyleOf(session.Settings().StreamStyle))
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
                    // 撤回快照：随对话落盘，进程重启后旧轮仍能还原（F-5540e2be）
                    Checkpoint = t.Checkpoint ?? "",
                    Messages = t.Transcript?
                        .Select(m => new ChatMessageEntry { Role = m.Role, Content = m.Content })
                        .ToList()
                }).ToList();
            }

            if (entries.Count == 0)
            {
                // 撤回全部轮次后这条会话就没有对话了：别留文件，也别再登进索引
                lock (_persistGate) ChatHistory.Delete(workspace, id);
                return;
            }

            lock (_persistGate)
            {
                ChatHistory.Write(workspace, id, entries);
                // Loop 会话小账本（loops.json）：Service 层没有 App 的 LoopIndex，这里按同一 JSON 形状直接维护
                LoopLedgerTouch(workspace, id, steps);
            }
        }

        /// <summary>候选生成会话（purpose=candidate）才有 SaveCandidate 工具；其他会话返回空。</summary>
        private static IEnumerable<OpenLoop.Core.Tools.ITool> CandidateTools(string sessionId, string workspace)
        {
            string candidateId = CandidateSession.CandidateIdOf(sessionId);
            return string.IsNullOrWhiteSpace(candidateId)
                ? []
                : [new OpenLoop.Core.Tools.Builtin.SaveCandidateTool(workspace, candidateId)];
        }

        private static string CandidateAppendix(string sessionId, string workspace)
        {
            string candidateId = CandidateSession.CandidateIdOf(sessionId);
            return string.IsNullOrWhiteSpace(candidateId)
                ? ""
                : "\n\n" + CandidateSession.Appendix(workspace, candidateId);
        }

        /// <summary>
        /// 开轮先把占位标题换掉：轮次可能跑很久（分诊、大任务）或根本收不了尾（卡在模型、进程重启），
        /// 只在收尾生成会让这类会话永远停在「反馈 14:39」这类占位名上。这里只用首条需求兜底、不调模型，
        /// 记成 Seed 让收尾那次模型总结照旧覆盖它。
        /// </summary>
        private void MaybeProvisionalTitle(Session session)
        {
            string workspace;
            string id;
            string title;
            lock (_lock)
            {
                (string Title, bool Seed)? ledger = LoopLedgerList()
                    .Where(i => LoopLedger.SamePath(i.Workspace, session.Workspace)
                        && string.Equals(i.Id, session.Id, StringComparison.Ordinal))
                    .Select(i => ((string, bool)?)(i.Title, i.Seed))
                    .FirstOrDefault();
                if (ledger is { Seed: false } known && !SessionTitles.NeedsTitle(known.Title)) return;
                title = SessionTitles.Fallback(SessionTitles.Dialog(
                    session.Turns.Select(t => (t.User, t.Assistant ?? "", t.Notice))));
                if (title.Length == 0) return;
                if (string.Equals(ledger?.Title, title, StringComparison.Ordinal)) return;
                workspace = session.Workspace;
                id = session.Id;
                session.Title = title;
                session.Revision++;
            }
            LoopLedgerTouch(workspace, id, null, title, seed: true);
            OpenLoop.Service.Web.SessionBoard.TitleChanged(AgentIdentity.IdForLoop(id, workspace), title);
        }

        /// <summary>
        /// 收尾后自动起标题并写回 loops.json：Web / Puppet 建的 Loop 会话没有壳，标题只能在这里生成
        /// （壳的手动「总结标题」仍可覆盖）。已有真标题不动；占位标题（「反馈 15:19」「分叉 11:20」）
        /// 与空标题都可以覆盖。失败按预算重试，用尽后用首条需求兜底——不能让会话永远停在占位名上。
        /// </summary>
        private void MaybeAutoTitle(Session session, bool useModel = true, bool force = false)
        {
            // 共用实现在 SessionHostBase.AutoTitle（与 Worker 同一份）：这里只注入 Loop 的两处角色差异——
            // 标题存在 loops.json（Seed 标记开轮兜底标题，不算真标题），写回后按 Loop 身份通知留言板。
            string workspace = session.Workspace;
            string sid = string.IsNullOrWhiteSpace(session.Id) ? "loop" : session.Id;
            Func<bool> hasTitle = () => LoopLedgerList().Any(i => LoopLedger.SamePath(i.Workspace, workspace)
                && string.Equals(i.Id, sid, StringComparison.Ordinal)
                && !i.Seed && !SessionTitles.NeedsTitle(i.Title));
            AppSettings settings = session.Settings();
            AutoTitle(session, settings, useModel, hasTitle, title =>
            {
                LoopLedgerTouch(workspace, sid, null, title);
                OpenLoop.Service.Web.SessionBoard.TitleChanged(AgentIdentity.IdForLoop(sid, workspace), title);
            }, force);
        }

        /// <summary>标题左侧重算图标：用当前模型强制重新生成标题（与 WinForms SummarizeTitleAsync 同一口径）。</summary>
        public LoopSessionSnapshot Retitle(string id)
        {
            Session session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return null;
            }
            MaybeAutoTitle(session, force: true);
            return Get(id);
        }

        /// <summary>小账本路径（测试隔离可重定向；null = %APPDATA%\OpenLoop\loops.json）。读写与跨进程锁见 <see cref="LoopLedger"/>。</summary>
        internal static string LoopLedgerPath
        {
            get => LoopLedger.FilePathOverride;
            set => LoopLedger.FilePathOverride = value;
        }

        internal static IReadOnlyList<(string Workspace, string Id, string Title, int Steps, bool Seed, DateTimeOffset StartedAt)> LoopLedgerList()
            => (LoopLedger.Read() ?? []).Select(i => (i.Workspace ?? "", i.SessionId, i.Title, i.Steps, i.Seed,
                i.StartedAt)).ToList();

        private static void LoopLedgerTouch(string workspace, string sessionId, int? steps, string title = null,
            bool seed = false)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopLedgerEntry.LegacyId : sessionId;
            LoopLedger.Mutate(items =>
            {
                var existing = LoopLedger.Find(items, workspace, id);
                // 空轮（steps=0 且账本里没登记过）不登账：否则每次落盘空轮都会造出一条无标题会话；
                // 带标题的登记（新建协作会话）不受这条限制。已有登记或本轮真有内容（steps>0）一律补写：
                // 账本被别的进程覆盖后，仍在跑的会话靠这一条重新登账（F-2fc11012）。
                if (string.IsNullOrWhiteSpace(title) && !(steps > 0) && existing == null) return null;
                items.Remove(existing);
                items.Add(new LoopLedgerEntry
                {
                    Workspace = workspace,
                    UpdatedAt = DateTimeOffset.Now,
                    Id = id,
                    Title = title ?? existing?.Title,
                    Steps = steps ?? existing?.Steps ?? 0,
                    // 开始时间只在首次登账时取一次（Touch 每轮都走到，不能每轮刷新，否则「开始」会往后跑）
                    StartedAt = existing is { StartedAt: var started } && started != default
                        ? started : DateTimeOffset.Now,
                    // 自动生成的标题不算占位：设过标题就把 Seed 收掉（开轮时的兜底标题标 seed=true，留给收尾重算）
                    Seed = seed || (title == null && (existing?.Seed ?? false))
                });
                return items;
            });
        }
    }
}
