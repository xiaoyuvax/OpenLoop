using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Eval;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Eval;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Storage;
using Session = OpenLoop.Service.Sessions.HostSession<OpenLoop.Service.Worker.WorkerTurn>;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 真实任务评测（case）：轮末终点快照、B 面沙箱会话、宿主评测请求、报告与 issues 回写
    /// （docs/DESIGN-HARNESS-EVOLUTION.md §6）。
    /// </summary>
    public sealed partial class WorkerSessionHost
    {
        /// <summary>
        /// 评测 ref 列表缓存（快照每 250ms 一拍，不能每拍按轮次跑 git）：workspace → (存在的 eval ref 集合, 查时刻)。
        /// 一次 for-each-ref 拿全，比按轮次 rev-parse 省掉 N 次子进程；Pin 成功后主动失效。
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (HashSet<string> Refs, DateTime At)> _evalRefListCache =
            new(StringComparer.Ordinal);

        private HashSet<string> EvalRefsOf(string workspace)
        {
            var now = DateTime.UtcNow;
            if (_evalRefListCache.TryGetValue(workspace, out var hit) && now - hit.At < TimeSpan.FromSeconds(15))
                return hit.Refs;
            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (refName, _) in EvalStore.ListEvalRefs(workspace))
                refs.Add(refName);
            _evalRefListCache[workspace] = (refs, now);
            return refs;
        }

        /// <summary>会话工作区是否评测模式（带 5s 缓存：快照每 250ms 一拍，不能每拍读 harness.json）。</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Eval, DateTime At)> _evalModeCache =
            new(StringComparer.Ordinal);

        private bool EvalModeOf(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            var now = DateTime.UtcNow;
            if (_evalModeCache.TryGetValue(workspace, out var hit) && now - hit.At < TimeSpan.FromSeconds(5))
                return hit.Eval;
            bool eval = HarnessMode.IsEval(workspace);
            _evalModeCache[workspace] = (eval, now);
            return eval;
        }

        /// <summary>评测资格：本轮是否合格（静态判据）+ 终点 ref 是否存活（带缓存）。evalMode / refs 由快照按会话算好，逐轮复用。</summary>
        private bool EvalEligibleFor(Session session, WorkerTurn turn, int index, bool evalMode, HashSet<string> refs)
        {
            if (!evalMode || session.EvalRole != null) return false;
            if (turn == null || turn.Streaming) return false;
            if (!EvalEligibility.Check(true, turn.Outcome, turn.Notice, turn.NoticeKind,
                    turn.ToolLines, turn.Prompted, false, turn.Checkpoint, out _)) return false;
            return refs != null && refs.Contains(EvalStore.EndRef(session.Id, index));
        }

        /// <summary>快照里的轮次投影：评测模式与 eval ref 列表按会话算一次，逐轮复用。</summary>
        private List<WorkerTurn> EvalTurnsOf(Session session)
        {
            bool evalMode = EvalModeOf(session.Workspace);
            var evalRefs = evalMode ? EvalRefsOf(session.Workspace) : null;
            return session.Turns.Select((t, index) => new WorkerTurn
            {
                User = t.User,
                // 与壳侧（ChatStore.Save）同一口径：空白正文补一句可操作的说明，正在跑的轮次留原样；
                // 被「立即」消息顶替的轮次与协作提示轮留空（用户只看思考区），不补说明。
                Assistant = t.Streaming || t.Superseded || t.Notice ? t.Assistant : ChatHistory.AssistantFor(t.Assistant, t.Steps),
                Superseded = t.Superseded,
                Reasoning = t.Reasoning,
                ToolLines = t.ToolLines,
                ToolDetails = t.ToolDetails?.ToList() ?? [],
                Timeline = t.TimelineRun?.Render() ?? t.Timeline,
                Phases = PhasesOf(t, RunTimeline.StyleOf(session.EffectiveSettings().StreamStyle)),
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
                EvalEligible = EvalEligibleFor(session, t, index, evalMode, evalRefs),
                EvalTurnIndex = index,
                Notes = t.Notes?.ToList() ?? [],
                ImageRows = t.ImageRows?.ToList() ?? []
            }).ToList();
        }

        /// <summary>A 面一轮收尾后：记录收尾结果，符合资格时后台异步拍终点快照并 pin 到 refs/openloop/eval/。</summary>
        private void TryEvalEndSnapshot(Session session, WorkerTurn turn, string outcome)
        {
            if (turn == null) return;
            lock (_lock)
            {
                turn.Outcome = outcome ?? "";
                turn.Prompted = session.PromptedThisTurn;
            }
            if (session.EvalWorkspace == null)
            {
                if (session.EvalRole != null) return;
            }
            if (!EvalModeOf(session.Workspace)) return;

            int index = -1;
            lock (_lock)
            {
                index = session.Turns.IndexOf(turn);
            }
            if (index < 0) return;

            string toolLines = turn.ToolLines;
            bool notice = turn.Notice;
            string noticeKind = turn.NoticeKind;
            string checkpoint = turn.Checkpoint;
            string workspace = session.Workspace;
            string sessionId = session.Id;
            int turnIndex = index;
            bool prompted = turn.Prompted;

            _ = Task.Run(() =>
            {
                try
                {
                    if (!EvalEligibility.Check(workspace, outcome, notice, noticeKind, toolLines, prompted, false, checkpoint, out _)) return;
                    string tree = Snapshots.Tree(workspace);
                    if (string.IsNullOrEmpty(tree)) return;
                    EvalStore.Pin(workspace, EvalStore.EndRef(sessionId, turnIndex), tree);
                    // 新 pin 的 ref 立刻让资格缓存看见（否则 15s 内图标不亮）
                    if (_evalRefListCache.TryGetValue(workspace, out var cached))
                        cached.Refs.Add(EvalStore.EndRef(sessionId, turnIndex));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("评测终点快照失败：" + ex.Message);
                }
            });
        }

        /// <summary>这条会话是不是评测会话（B 面）。</summary>
        public bool IsEvalSession(string id)
        {
            lock (_lock)
                return _sessions.TryGetValue(id ?? "", out var session) && session.EvalRole != null;
        }

        /// <summary>
        /// 从 A 轮快照建 case 并起 B 面沙箱 Worker 会话（§6.4/§6.5）。返回 (caseId, bSessionId)；
        /// 不合格或建不出来时返回 (null, null) 并给出原因。
        /// </summary>
        public (string CaseId, string BSessionId) StartEvalCase(
            string sourceSessionId, int turnIndex, string candidateId, string model, string effort, out string error)
        {
            error = null;
            Session source;
            lock (_lock)
                if (!_sessions.TryGetValue(sourceSessionId ?? "", out source)) { error = "找不到会话：" + sourceSessionId; return (null, null); }

            string workspace = source.Workspace;
            if (turnIndex < 0 || turnIndex >= source.Turns.Count) { error = "轮次下标越界：" + turnIndex; return (null, null); }
            var turn = source.Turns[turnIndex];
            if (turn == null) { error = "找不到该轮次"; return (null, null); }

            EvalEligibility.Check(workspace, turn.Outcome, turn.Notice, turn.NoticeKind, turn.ToolLines,
                turn.Prompted, false, turn.Checkpoint, out string reason);
            if (reason != null) { error = reason; return (null, null); }

            var meta = CandidateStore.ReadMeta(workspace, candidateId);
            if (meta == null) { error = "候选不存在：" + candidateId; return (null, null); }

            string endTree = Snapshots.Tree(workspace);
            if (string.IsNullOrEmpty(endTree)) { error = "工作区不是 git 仓库，无法拍终点快照"; return (null, null); }

            string caseId = "case-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var item = new EvalCase
            {
                Id = caseId,
                CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                SourceSession = sourceSessionId,
                SourceTurn = turnIndex,
                Prompt = turn.User,
                Attachments = [],
                StartTree = turn.Checkpoint,
                EndTree = endTree,
                ActivationAtSource = source.ActivationVersion
            };
            EvalCaseStore.Save(workspace, item);

            string sandbox = EvalSandbox.Create(workspace, caseId, turn.Checkpoint);
            if (string.IsNullOrEmpty(sandbox)) { error = "沙箱还原失败（起点 tree 不可读）"; return (caseId, null); }

            var settings = source.EffectiveSettings();
            var snapshot = Create(sandbox, model ?? source.Model, effort ?? source.Effort,
                () => settings, mode: null, autoTitle: false);
            lock (_lock)
            {
                if (_sessions.TryGetValue(snapshot.Id, out var b))
                {
                    b.EvalRole = "candidate";
                    b.EvalCaseId = caseId;
                    b.EvalWorkspace = workspace;
                    b.EvalVerdictRequested = false;
                }
            }
            EvalCaseStore.AppendRun(workspace, caseId, new EvalCaseRun
            {
                CandidateId = candidateId,
                CandidateVersion = meta.Version,
                BaselineVersion = meta.ParentVersion,
                Status = "running",
                BSessionId = snapshot.Id
            });
            // B 面提示：与 A 轮相同输入 + 一句宿主上下文（只给模型看，不冒充用户输入）
            Send(snapshot.Id, "task", item.Prompt,
                context: "（评测会话：工作区是沙箱，激活集为候选 v" + meta.Version + "；按正常任务完成即可。）");
            return (caseId, snapshot.Id);
        }

        /// <summary>B 面一轮收尾：首轮完成后投评测请求；评测轮完成后解析结论 → 写报告 → runs → findings → 清沙箱。</summary>
        private void AfterEvalTurn(Session session, WorkerTurn turn, string outcome)
        {
            if (session.EvalRole == null || string.IsNullOrWhiteSpace(session.EvalCaseId)) return;
            string real = session.EvalWorkspace ?? session.Workspace;

            if (!session.EvalVerdictRequested)
            {
                if (outcome != "ok") { MarkEvalRun(real, session, "invalid", null, "B 面未正常收尾：" + outcome); return; }
                session.EvalVerdictRequested = true;
                RequestEvalVerdict(session, real);
                return;
            }

            // 评测轮：解析结构化结论
            var item = EvalCaseStore.Read(real, session.EvalCaseId);
            if (item == null) return;
            var parsed = EvalResultParser.Parse(turn.Assistant ?? "");
            if (parsed == null)
            {
                MarkEvalRun(real, session, "invalid", null, "无结构化评测结论");
                EvalSandbox.Delete(real, session.EvalCaseId);
                return;
            }

            var run = item.Runs.FirstOrDefault(r => string.Equals(r.BSessionId, session.Id, StringComparison.OrdinalIgnoreCase));
            var meta = run == null ? null : CandidateStore.ReadMeta(real, run.CandidateId);
            var baseline = item.ActivationAtSource;
            var report = new EvalReport
            {
                Kind = "task-eval",
                CaseId = item.Id,
                CandidateId = run?.CandidateId ?? "",
                BaselineVersion = run?.BaselineVersion ?? baseline,
                CandidateVersion = run?.CandidateVersion ?? (meta?.Version ?? VersionNumber.None),
                Status = "valid",
                Winner = parsed.Winner,
                Reason = parsed.Reason,
                Dimensions = parsed.Dimensions,
                Sessions = new EvalSessions { A = item.SourceSession, Turn = item.SourceTurn, B = session.Id },
                Binary = OpenLoop.Core.Agent.RuntimeInfo.Version,
                At = DateTimeOffset.UtcNow.ToString("O")
            };
            // issues → 真实工作区 findings（B 在沙箱里写不到真账本）
            foreach (string issue in parsed.Issues)
            {
                string id = FindingsLog.Append(real, issue, source: "loop", target: FindingTriage.Harness,
                    objectKind: "other", kind: "quality", severity: "warn",
                    evidence: "评测报告（case " + item.Id + "，候选 " + report.CandidateId + "）",
                    suggestion: "由演进在下一轮候选里处理");
                report.Issues.Add(id);
            }
            try
            {
                EvalReportStore.Save(real, report);
            }
            catch (Exception ex)
            {
                AppLog.Warn("评测报告写盘失败：" + ex.Message);
            }
            MarkEvalRun(real, session, "evaluated", report.Id, null);
            EvalSandbox.Delete(real, session.EvalCaseId);
            // 报告落盘后触发自动采纳检查（§7.3）：不阻塞收尾，失败只记日志
            _ = Task.Run(async () =>
            {
                try
                {
                    if (_loop != null) await _loop.AutoAdoptAsync(real).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("自动采纳检查失败：" + ex.Message);
                }
            });
        }

        private void RequestEvalVerdict(Session session, string realWorkspace)
        {
            var item = EvalCaseStore.Read(realWorkspace, session.EvalCaseId);
            if (item == null) return;
            string prompt = BuildEvalRequestPrompt(item, session);
            Send(session.Id, EvalResultParser.SystemTag, prompt, noticeKind: "host");
        }

        private void MarkEvalRun(string workspace, Session session, string status, string reportId, string invalidReason)
        {
            try
            {
                var item = EvalCaseStore.Read(workspace, session.EvalCaseId);
                var run = item?.Runs.FirstOrDefault(r => string.Equals(r.BSessionId, session.Id, StringComparison.OrdinalIgnoreCase));
                if (item == null || run == null) return;
                run.Status = status;
                if (reportId != null) run.ReportId = reportId;
                if (invalidReason != null) run.InvalidReason = invalidReason;
                run.FinishedAt = DateTimeOffset.UtcNow.ToString("O");
                EvalCaseStore.Save(workspace, item);
            }
            catch (Exception ex)
            {
                AppLog.Warn("评测 run 状态写盘失败：" + ex.Message);
            }
        }

        private string BuildEvalRequestPrompt(EvalCase item, Session session)
        {
            var sb = new StringBuilder();
            sb.AppendLine("【评测请求】这是评测会话（工作区是沙箱）。请只依据客观统计数据与 diff 给结论，不给主观偏好：");
            sb.AppendLine("- 原会话 id：" + item.SourceSession + "，轮次下标 " + item.SourceTurn + "（可用 ReadSession 查阅它的轮次与工具调用）");
            sb.AppendLine("- 起点 tree：" + item.StartTree + "  终点 tree：" + item.EndTree + "（可用 git diff 比较两树的文件差异）");
            sb.AppendLine("- 评分维度参考：通过/失败、步数、成本、工具调用、diff 摘要；平局写 tie。");
            sb.AppendLine("只输出一个 JSON 对象（不要解释、不要代码围栏）：");
            sb.AppendLine("{\"winner\":\"A|B|tie\",\"reason\":\"...\",\"dimensions\":[{\"name\":\"...\",\"baseline\":\"...\",\"candidate\":\"...\",\"delta\":\"...\",\"note\":\"...\"}],\"issues\":[\"发现的 harness 问题（可空）\"]}");
            return sb.ToString();
        }
    }
}
