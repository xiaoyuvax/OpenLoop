using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Trace;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Media;
using OpenLoop.Service.Models;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;

namespace OpenLoop.Service.Loop
{
    /// <summary>
    /// LoopSessionHost 的轮次运行管线：Loop 角色（LoopPrompt）+ LoopScope 权限 + Loop 工具面。
    /// 显示回调全部进快照字段（Revision 驱动），界面只轮询投影。
    /// </summary>
    public sealed partial class LoopSessionHost
    {
        /// <summary>审批类别：outside（工作区外）/ sensitive（风险操作）。</summary>
        private ApprovalDecision Approve(Session session, ApprovalRequest request, CancellationToken ct)
        {
            var settings = session.Settings();
            if (settings.AutoApprove) return ApprovalDecision.AllowOnce;
            if (request.Kind == ApprovalKind.OutsideWorkspace && settings.AllowOutsideWorkspace)
                return ApprovalDecision.AllowOnce;
            if (request.Kind == ApprovalKind.SensitiveAction && settings.AllowSensitiveActions)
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
            Changed?.Invoke(session.Id);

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
                Changed?.Invoke(session.Id);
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

        private void Start(Session session, string tag, string text,
            string imageModel = null, IReadOnlyList<string> attachments = null, string context = null,
            string noticeKind = null)
        {
            // 调用方持有 _lock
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
                Notice = !string.IsNullOrWhiteSpace(noticeKind),
                NoticeKind = noticeKind ?? ""
            };
            session.Turns.Add(turn);
            session.State = Running;
            session.Revision++;
            session.CheckpointEvery = ChatHistory.CheckpointIntervalOf(session.Workspace);

            var cts = new CancellationTokenSource();
            session.Cancel?.Dispose();
            session.Cancel = cts;
            session.Interrupt = false;
            session.StopSource = null;

            // 留言板报到：身份剥掉 "loop-" 前缀（I-会话id，与壳内 Loop 会话一致）
            OpenLoop.Service.Web.SessionBoard.Opening(
                AgentIdentity.IdForLoop(session.Id, session.Workspace), "Loop", session.Workspace, session.Model, text);

            string id = session.Id;
            // 流式正文只写截掉协议片段后的部分（CutToolCallText）：协议原文不能出现在正文里
            string stream = "";
            int answerLen = 0;
            int promptTokens = 0, liveTokens = 0;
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
                History = history,
                Approve = approval => Approve(session, approval, cts.Token),
                ConfirmContinue = message => Ask(session, "continue", "", message, "", "", "", cts.Token) > 0,
                ShouldStop = () => ShouldStopRun(session),
                StopSource = () =>
                {
                    // 与 Worker 侧 StopSourceOf 同语义：硬停（无软打断标记、无即时项）收尾时按 user-stop 记
                    lock (_lock)
                    {
                        if (session.Interrupt) return "interrupt";
                        var immediate = session.Pending.FirstOrDefault(p => p.Immediate);
                        if (immediate == null) return "user-stop";
                        return immediate.Auto ? "notice-immediate" : "queue-immediate";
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
                        stream += piece;
                        liveTokens += AgentContext.EstimateTokens(piece);
                        // 正文只放截掉协议片段后的部分：别让协议原文先闪现
                        turn.Assistant = AgentToolCallParser.CutToolCallText(stream);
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
                        turn.Reasoning += piece;
                        liveTokens += AgentContext.EstimateTokens(piece);
                        session.ContextTokens = promptTokens + liveTokens;
                        (turn.TimelineRun ??= new RunTimeline()).Thinking(piece);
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
                        stream = "";
                        turn.Assistant = "";
                        answerLen = 0;
                        turn.Status = AppendToolLine(turn.Status, line);
                        session.Revision++;
                    }
                },
                Notice = t =>
                {
                    lock (_lock)
                    {
                        turn.Status = t ?? "";
                        session.Revision++;
                    }
                },
                ContextTokens = tokens =>
                {
                    lock (_lock)
                    {
                        promptTokens = tokens;
                        liveTokens = 0;
                        session.ContextTokens = tokens;
                        session.Revision++;
                    }
                },
                Step = step =>
                {
                    lock (_lock)
                    {
                        string line = step.DisplayLine;
                        turn.ToolLines = string.IsNullOrEmpty(turn.ToolLines) ? line : turn.ToolLines + "\n" + line;
                        (turn.TimelineRun ??= new RunTimeline()).Tool(line);
                        // 一批工具收尾：正文区的执行中提示整批清除（并行批次也是一起清）
                        turn.Status = "";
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

                WorkerRunResult result;
                try
                {
                    result = await RunLoopAsync(session, request, text, cts.Token).ConfigureAwait(false);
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

                string failedModel = null;
                bool startedNext = false;
                lock (_lock)
                {
                    failedModel = session.Model;
                    turn.Streaming = false;
                    turn.Status = "";
                    turn.Steps = result.Steps > turn.Steps ? result.Steps : turn.Steps;
                    // 软打断（「立即」插队）不像用户停止：下一轮紧跟着就是那条消息，空正文不补「（已停止）」
                    turn.Superseded = session.Interrupt || session.Pending.Exists(p => p.Immediate);
                    turn.Assistant = result.Outcome switch
                    {
                        "error" => FailedText(result.ErrorMessage),
                        // 被打断的轮次保留已经流出来的正文，否则用户前面看到的输出会凭空消失
                        "stopped" when string.IsNullOrWhiteSpace(result.FinalAnswer) || ServerNotice.IsNotice(result.FinalAnswer)
                            => string.IsNullOrWhiteSpace(turn.Assistant)
                                ? (turn.Superseded ? "" : ServerNotice.Stopped)
                                : turn.Assistant,
                        _ => result.FinalAnswer ?? turn.Assistant
                    };
                    turn.Failed = result.Outcome == "error";
                    turn.FinishReason = result.FinishReason;
                    turn.Transcript = result.Transcript?.ToList();
                    (turn.TimelineRun ??= new RunTimeline()).FeedAnswerTail(turn.Assistant);
                    session.Outcome = result.Outcome;
                    session.Cost = result.Cost;
                    session.ContextTokens = result.ContextTokens ?? session.ContextTokens;
                    session.Steps = turn.Steps;
                    session.State = result.Outcome == "ok" ? Done : Interrupted;
                    session.Revision++;

                    // 失败轮不续发队列，等新的输入激活会话（与 Worker/LoopView 同一口径）
                    if (result.Outcome != "error" && !session.Paused && session.Pending.Count > 0)
                    {
                        var batch = TakeBatch(session.Pending);
                        if (batch.Count > 0)
                        {
                            startedNext = true;
                            Start(session, batch[0].Tag, Merge(batch), batch[0].ImageModel,
                                MergeAttachments(batch), MergeContexts(batch), NoticeKindOf(batch[0]));
                        }
                    }

                    var sendSingle = session.SendSingleAfterStop;
                    session.SendSingleAfterStop = null;
                    if (sendSingle != null && result.Outcome != "error")
                    {
                        startedNext = true;
                        Start(session, sendSingle.Tag ?? "task", sendSingle.Text, sendSingle.ImageModel,
                            sendSingle.Attachments, sendSingle.Context, NoticeKindOf(sendSingle));
                    }
                }

                // 这一轮收尾了：在留言板上改回空闲（紧接着开了下一轮的话 Start 已重新标成运行中）
                if (!startedNext)
                    OpenLoop.Service.Web.SessionBoard.Finished(
                        AgentIdentity.IdForLoop(session.Id, session.Workspace));

                Changed?.Invoke(id);
                Persist(session);

                // 免费额度耗尽：让 ConnMan 换节点，就绪后由它回调这里给原会话发「继续」
                if (result.Outcome == "error"
                    && ServerNotice.IsQuotaFailure(ServerNotice.FailedPrefix + result.ErrorMessage)
                    && FeatureCatalog.PolicyOf(session.Workspace).FreeLimitRecovery)
                {
                    FreeLimitRecovery.TryStart(id, failedModel, () => UserEpochOf(id),
                        t => Send(id, "task", t, noticeKind: "host"));
                }
            });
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
            // Loop 章程：只读来源会话的工作区与安装/配置路径，写只限配置/源码/安装路径
            var (readScope, writeScope) = LoopScope.Create(
                ask: approval => Approve(session, approval, ct), sessionWorkspace: workspace);

            var skillCatalog = SkillCatalog.Load(workspace, AppSettings.GlobalSkillsPath);
            var policy = FeatureCatalog.PolicyOf(workspace);
            // 每轮重算同伴：同工作区有新会话加入时，技能清单带上协作入口
            var peers = SessionBoard.Peers(workspace, AgentIdentity.Id, remote: true);
            var activeSkills = BuiltinSkills.Merge(
                SkillCatalog.Active(null, null, skillCatalog, out var skillProblems),
                peers.Select(p => p.Summary()).ToList());
            if (skillProblems.Count > 0)
                AppLog.Warn("技能不可用：" + string.Join("；", skillProblems));

            var activation = Loop?.LoadActivation(workspace);
            if (activation?.Activation != null)
                policy = FeatureCatalog.PolicyFrom(activation.Activation, activation.Features);
            else
                AppLog.Warn("拿不到激活集，本轮按当前策略运行：" + workspace);

            // 证据类工具（ReadEvidence/RecordFinding/MarkFinding/ProposeTask）挂在会话工作区的 .openloop 上：
            // trace、chats 与问题账本都在这里；传 writeScope.Root（源码根）会读/写到另一份 findings.jsonl，
            // 账本分诊会话就会「找不到这条 finding」（与壳内 LoopView 传 _workspace 同口径）。
            string evidenceRoot = workspace.Length > 0 ? workspace : writeScope.Root;
            var tools = ToolRegistry.Loop(readScope, writeScope, evidenceRoot, request.Approve, activeSkills,
                PuppetTools.For(policy.PuppetResultLimit)
                    .Concat(ImageTools.For(workspace, settings, request.ImageModel, request.Attachments))
                    // 协作：与 Worker 同一套工具，协作会话是同工作区的其他 Loop 会话。
                    // ReadSession 始终可用：@ 引用同工作区会话后模型按轮查（壳内 Loop 用壳的独立工具）。
                    .Concat(CollabTools.For(settings.EnableCollab ? this : null, session.Id,
                        includeReadSession: false))
                    .Concat(CollabTools.Read(this, session.Id))
                    // LoopApp：与 Worker 同一份工具，owner 是本 Loop 会话
                    .Concat(WorkerScopeRules.LoopApp(workspace, session.Id)),
                settings.WebFetchMode, FeatureCatalog.WebFetchesOf(workspace));

            string checkpoint = Snapshots.Create(writeScope.Root, "loop");
            if (checkpoint != null) AppLog.Info("snapshot " + checkpoint);

            var trace = TraceWriter.Start(workspace, "loop", request.Text, request.Model);
            // 宿主接线（与 Worker/旁路共用 ReasonerWiring）：通报、原生工具、进度、软停止一次接全
            var reasoner = Reasoners.Create(settings, request.Model, request.Effort, writeScope.Root, request.Approve);
            ReasonerWiring.Attach(reasoner, new ReasonerWiring.Host
            {
                Notice = request.Notice,
                NativeTool = tool =>
                {
                    trace.NativeTool(tool);
                    request.Step?.Invoke(ReasonerWiring.NativeStep(tool));
                },
                ModelProgress = null,
                ShouldStop = request.ShouldStop
            });

            var loop = new AgentLoop(tools, reasoner, policy,
                onStep: step =>
                {
                    request.Step?.Invoke(step);
                    trace.Step(step);
                },
                onToolStart: (name, args) => request.ToolStarted?.Invoke(AgentStepRecord.InFlightLine(name, args)),
                confirmContinue: request.ConfirmContinue,
                skills: activeSkills);

            // 约定按实际动手的目录（源码根）取 AGENTS.md：Loop 从 /complain 起时会话工作区是别人的项目
            string systemPrompt = loop.BuildSystemPrompt(
                LoopRolePrompt.Role, LoopRolePrompt.Rules,
                settings.UseAgentsMd ? AgentsInstructions.Load(writeScope.Root, AppSettings.GlobalAgentsPath) : null,
                writeScope.Root, LoopRolePrompt.Access,
                appendix: LayoutGuide.Text(workspace, writeScope.Root));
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
                        }),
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
                trace.Finish(outcome, answer, run.ChatCost, run.Guards, request.StopSource?.Invoke());

                result.Outcome = outcome;
                result.Steps = run.Steps.Count;
                result.Cost = run.ChatCost;
                result.FinishReason = run.FinishReason;
                result.FinalAnswer = answer;
                result.Transcript = run.Transcript;
                result.Compressed = run.Compressed;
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
            }
            return result;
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
        private void Persist(Session session)
        {
            List<ChatEntry> entries;
            string workspace;
            string id;
            int steps;
            lock (_lock)
            {
                session.LastCheckpointAt = DateTime.UtcNow;
                workspace = session.Workspace;
                id = session.Id;
                steps = session.Steps;
                entries = session.Turns.Select(t => new ChatEntry
                {
                    User = t.User,
                    Assistant = t.Assistant,
                    Reasoning = t.Reasoning,
                    ToolLines = t.ToolLines,
                    Timeline = t.TimelineRun?.Render() ?? t.Timeline,
                    Phases = PhasesOf(t).Select(p => new ChatPhaseEntry
                    { Thinking = p.Thinking, Answer = p.Answer }).ToList(),
                    Steps = t.Steps,
                    Ms = t.Ms,
                    Superseded = t.Superseded,
                    Notice = t.Notice,
                    NoticeKind = t.NoticeKind,
                    Model = session.Model,
                    Effort = session.Effort,
                    // 中途快照：这一轮还在跑，读回来据此区分「跑到一半崩了」与「真的什么都没产出」
                    Streaming = t.Streaming,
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

        /// <summary>loops.json 的 Service 侧读写（与 App 的 LoopIndex 同一文件、同一形状）。</summary>
        /// <summary>小账本路径（测试隔离可重定向；null = %APPDATA%\OpenLoop\loops.json）。</summary>
        internal static string LoopLedgerPath { get; set; }

        private static string LedgerFile => LoopLedgerPath ?? Path.Combine(AppPaths.DataRoot, "loops.json");

        /// <summary>
        /// 小账本是运行态文件（壳的 [Loop] 列表读它），不是每次落盘的会话正文：
        /// 只有当这一轮真的产生了内容（steps&gt;0 或已有登记）才写，避免测试/空轮往真实账本塞无标题条目。
        /// </summary>
        private static bool LedgerNeedsTouch(string path, string workspace, string sessionId, int? steps)
        {
            try
            {
                if (!File.Exists(path)) return steps > 0;
                var items = System.Text.Json.JsonSerializer.Deserialize<List<LoopLedgerRef>>(File.ReadAllText(path)) ?? [];
                return items.Any(i => LoopLedgerRef_SamePath(i.Workspace, workspace)
                    && string.Equals(i.Id ?? "loop", sessionId, StringComparison.Ordinal));
            }
            catch
            {
                return true;   // 读失败按要写处理，不挡主流程
            }
        }

        internal static IReadOnlyList<(string Workspace, string Id, string Title, int Steps, bool Seed)> LoopLedgerList()
        {
            try
            {
                string path = LedgerFile;
                if (!File.Exists(path)) return [];
                var items = System.Text.Json.JsonSerializer.Deserialize<List<LoopLedgerRef>>(
                    File.ReadAllText(path)) ?? [];
                return items.Select(i => (i.Workspace ?? "", i.Id ?? "loop", i.Title, i.Steps, i.Seed)).ToList();
            }
            catch
            {
                return [];
            }
        }

        private static void LoopLedgerTouch(string workspace, string sessionId, int? steps)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            try
            {
                string path = LedgerFile;
                string id = string.IsNullOrWhiteSpace(sessionId) ? "loop" : sessionId;
                // 空轮（steps=0 且账本里没登记过）不登账：否则每次落盘空轮都会造出一条无标题会话
                if (!LedgerNeedsTouch(path, workspace, id, steps)) return;
                var items = File.Exists(path)
                    ? System.Text.Json.JsonSerializer.Deserialize<List<LoopLedgerRef>>(File.ReadAllText(path)) ?? []
                    : [];
                var existing = items.FirstOrDefault(i => LoopLedgerRef_SamePath(i.Workspace, workspace)
                    && string.Equals(i.Id ?? "loop", id, StringComparison.Ordinal));
                items = items.Where(i => i != existing).ToList();
                items.Add(new LoopLedgerRef
                {
                    Workspace = workspace,
                    UpdatedAt = DateTimeOffset.Now,
                    Id = id,
                    Title = existing?.Title,
                    Steps = steps ?? existing?.Steps ?? 0,
                    Seed = existing?.Seed ?? false
                });
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                string temp = path + ".tmp";
                File.WriteAllText(temp,
                    System.Text.Json.JsonSerializer.Serialize(
                        items.OrderByDescending(i => i.UpdatedAt).ToList()),
                    new System.Text.UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            catch
            {
                // 小账本写失败不挡落盘主流程
            }
        }

        /// <summary>工作目录路径归一（与壳内 Paths.Same 同口径）：同一目录的不同写法算同一个。</summary>
        private static bool LoopLedgerRef_SamePath(string a, string b)
        {
            static string Norm(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return "";
                try { return Path.GetFullPath(path.Trim()).TrimEnd('\\', '/'); }
                catch { return path.Trim().TrimEnd('\\', '/'); }
            }
            return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
        }

        internal sealed class LoopLedgerRef
        {
            public string Workspace { get; set; }
            public DateTimeOffset UpdatedAt { get; set; }
            public string Id { get; set; }
            public string Title { get; set; }
            public int Steps { get; set; }
            public bool Seed { get; set; }

            [System.Text.Json.Serialization.JsonIgnore]
            public string SessionId => string.IsNullOrWhiteSpace(Id) ? "loop" : Id;
        }
    }
}
