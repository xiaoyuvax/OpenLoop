using OpenLoop.Core.Loop;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Loop
{
    /// <summary>候选包的状态投影（问题账本窗口与 Harness 页轮询这个）。</summary>
    public sealed class CandidateView
    {
        public CandidateMeta Meta { get; set; }
        public string Summary { get; set; }
        public EvalRoleResult Baseline { get; set; }
        public EvalRoleResult Candidate { get; set; }
    }

    /// <summary>
    /// 候选包的评测流程：生成（Loop 提议）→ 两个可见会话各跑一侧 → 两结果到齐才可采纳。
    /// 账本写入口仍然只在这里；会话只调 RunEval，不自己写账本。
    /// </summary>
    public sealed partial class LoopService
    {
        private readonly HashSet<string> _preps = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, EvalJob> _evals = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object CandidateGate = new();

        public CandidateView GetCandidate(string workspace)
        {
            var meta = CandidateStore.ReadMeta(workspace);
            return new CandidateView
            {
                Meta = meta,
                Summary = CandidateStore.Summary(workspace),
                Baseline = meta == null ? null : CandidateStore.ReadResult(workspace, CandidateStore.Baseline),
                Candidate = meta == null ? null : CandidateStore.ReadResult(workspace, CandidateStore.Candidate)
            };
        }

        /// <summary>
        /// 启动候选包生成：后台让 Loop 提议，立即返回 preparing 的元数据。
        /// 已有生成在跑就直接返回当前元数据（不叠第二轮）。
        /// </summary>
        public CandidateMeta PrepareCandidate(
            string workspace, string model, string effort, IReadOnlyList<string> findingIds)
        {
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
                throw new InvalidOperationException("工作区不存在：" + workspace);
            if (string.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException("没有配置模型");

            string key = Normalize(workspace);
            lock (_lock)
            {
                if (_preps.Contains(key))
                    return CandidateStore.ReadMeta(workspace)
                           ?? new CandidateMeta { Status = "preparing" };

                var existing = CandidateStore.ReadMeta(workspace);
                bool evaluating = _evals.Keys.Any(k =>
                    k.StartsWith(key + "|", StringComparison.OrdinalIgnoreCase));
                if (existing?.Status == "evaluating" && evaluating)
                    throw new InvalidOperationException("上一轮评测还在跑：等两侧会话返回再重新生成候选包");

                var meta = new CandidateMeta
                {
                    Id = "C-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                    Batch = "B-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                    CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                    Status = "preparing",
                    Model = model,
                    Effort = effort ?? ""
                };
                CandidateStore.WriteMeta(workspace, meta);
                _preps.Add(key);
                _ = Task.Run(() => PrepareAsync(workspace, meta, findingIds ?? []));
                return meta;
            }
        }

        private async Task PrepareAsync(string workspace, CandidateMeta meta, IReadOnlyList<string> findingIds)
        {
            string key = Normalize(workspace);
            try
            {
                var settings = AppSettings.Load();
                DrainSpool(workspace);
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                SkillCatalog.RegisterFeatures(ledger,
                    SkillCatalog.Load(workspace, AppSettings.GlobalSkillsPath));

                var tasks = TaskSet.Load(ledger.EvalDir);
                if (tasks.Tasks.Count == 0)
                    throw new InvalidOperationException("没有考核题：先放进 " + Path.Combine(ledger.EvalDir, "tasks"));

                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var baseline = ledger.Current ?? throw new InvalidOperationException("账本还没有激活集");

                var wanted = findingIds.Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim()).ToHashSet(StringComparer.Ordinal);
                // 只取已分诊 + 还没处置的：自报方向不算分类，已 done/dropped 的不再进候选
                var findings = FindingTriage.OpenEntries(workspace)
                    .Where(e => e.Triaged)
                    .Where(e => string.Equals(e.Target, FindingTriage.Harness, StringComparison.Ordinal))
                    .Where(e => wanted.Count == 0 || wanted.Contains(e.Finding.Id))
                    .Select(e => e.Finding)
                    .ToList();

                var agent = new LoopAgent(Reasoner(settings, meta.Model, meta.Effort, workspace, CancellationToken.None));
                var proposal = await agent.ProposeAsync(
                    agent.BuildPacket(ledger, findings: findings), baseline, features, CancellationToken.None)
                    .ConfigureAwait(false);

                // 与演进同一套：提议失败但用户自己改过候选提示词时，仍以提示词包为准
                var pending = PromptCatalog.PendingKinds(workspace);
                ActivationRecord candidate;
                if (proposal.Error != null)
                {
                    if (pending.Count == 0)
                    {
                        string problems = proposal.Problems.Count == 0 ? "" : "：" + string.Join("；", proposal.Problems);
                        throw new InvalidOperationException(proposal.Error + problems);
                    }
                    candidate = new ActivationRecord
                    {
                        Version = baseline.Version + 1,
                        At = DateTimeOffset.UtcNow.ToString("O"),
                        By = "user",
                        Note = "候选提示词包",
                        Features = baseline.Features.ToList()
                    };
                }
                else
                {
                    candidate = proposal.Candidate;
                }

                candidate = PromptCatalog.OverlayPending(ledger, workspace, candidate, features);
                // OverlayPending 会登记候选提示词特征：校验与评测都用刷新后的特征表
                features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var problems2 = CandidateValidator.Validate(candidate, features);
                if (problems2.Count > 0)
                    throw new InvalidOperationException("候选不合法：" + string.Join("；", problems2));
                if (candidate.Features is not { Count: > 0 })
                    throw new InvalidOperationException("候选没有可启用的特征");

                meta.Status = "draft";
                meta.BaselineVersion = baseline.Version;
                meta.Note = candidate.Note;
                meta.Error = null;
                meta.Findings = findings.Select(f => f.Id).ToList();
                CandidateStore.Save(workspace, candidate, meta);
                AppLog.Info($"候选包已生成：{workspace}（基线 v{baseline.Version}，{meta.Findings.Count} 条 findings）");
            }
            catch (Exception ex)
            {
                meta.Status = "failed";
                meta.Error = ex.Message;
                CandidateStore.WriteMeta(workspace, meta);
                AppLog.Error("候选包生成失败", ex);
            }
            finally
            {
                lock (_lock) _preps.Remove(key);
            }
        }

        /// <summary>启动一侧评测（baseline / candidate）；后台跑整套题，立即返回 running。</summary>
        public EvalRoleResult StartEval(string workspace, string role)
        {
            role = (role ?? "").Trim().ToLowerInvariant();
            if (role is not (CandidateStore.Baseline or CandidateStore.Candidate))
                throw new InvalidOperationException("role 只能是 baseline 或 candidate");

            var meta = CandidateStore.ReadMeta(workspace)
                       ?? throw new InvalidOperationException("还没有候选包：先点「启动评测」");
            if (meta.Status == "adopted")
                throw new InvalidOperationException("这个候选包已经采纳：要再评测请重新生成候选包");

            string key = Normalize(workspace) + "|" + role;
            EvalJob job;
            lock (_lock)
            {
                if (_evals.ContainsKey(key))
                    return CandidateStore.ReadResult(workspace, role)
                           ?? new EvalRoleResult { Role = role, State = "running" };
                job = new EvalJob { Workspace = workspace, Role = role, Meta = meta };
                _evals[key] = job;
            }

            var result = new EvalRoleResult
            {
                Role = role,
                Version = role == CandidateStore.Baseline ? meta.BaselineVersion : meta.BaselineVersion + 1,
                State = "running",
                StartedAt = DateTimeOffset.UtcNow.ToString("O")
            };
            CandidateStore.WriteResult(workspace, result);

            if (meta.Status != "adopted")
            {
                meta.Status = "evaluating";
                meta.Reason = null;
                meta.Error = null;
                CandidateStore.WriteMeta(workspace, meta);
            }

            _ = Task.Run(() => RunEvalAsync(job));
            return result;
        }

        public bool StopEval(string workspace, string role)
        {
            string key = Normalize(workspace) + "|" + (role ?? "").Trim().ToLowerInvariant();
            lock (_lock)
            {
                if (!_evals.TryGetValue(key, out var job)) return false;
                job.Cancel.Cancel();
                return true;
            }
        }

        private async Task RunEvalAsync(EvalJob job)
        {
            string workspace = job.Workspace;
            string role = job.Role;
            var meta = job.Meta;
            var ct = job.Cancel.Token;
            var result = new EvalRoleResult
            {
                Role = role,
                Version = role == CandidateStore.Baseline ? meta.BaselineVersion : meta.BaselineVersion + 1,
                State = "running",
                StartedAt = DateTimeOffset.UtcNow.ToString("O")
            };
            string key = Normalize(workspace) + "|" + role;
            try
            {
                var settings = AppSettings.Load();
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                var tasks = TaskSet.Load(ledger.EvalDir);
                if (tasks.Tasks.Count == 0)
                    throw new InvalidOperationException("没有考核题");

                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                ActivationRecord activation;
                if (role == CandidateStore.Baseline)
                {
                    activation = ledger.Activations()
                        .FirstOrDefault(a => a.Version == meta.BaselineVersion) ?? ledger.Current;
                }
                else
                {
                    activation = CandidateStore.ReadActivation(workspace)
                                 ?? throw new InvalidOperationException("候选包文件缺失");
                }
                if (activation == null) throw new InvalidOperationException("没有可用的激活集");

                var runner = TaskRunner(settings, workspace, ledger, features, meta.Model, meta.Effort);
                result.Version = activation.Version;
                result.Total = tasks.Tasks.Count;
                result.ProgressTotal = tasks.Tasks.Count;
                CandidateStore.WriteResult(workspace, result);

                decimal cost = 0;
                var done = 0;
                foreach (var task in tasks.Tasks)
                {
                    ct.ThrowIfCancellationRequested();
                    var outcome = await runner.RunAsync(task, activation, ct).ConfigureAwait(false);
                    cost += outcome.Cost ?? 0;
                    result.Tasks.Add(new EvalTaskResult
                    {
                        Id = task.Id,
                        Passed = outcome.Passed,
                        Steps = outcome.Steps,
                        Cost = outcome.Cost,
                        Detail = outcome.Detail,
                        Evidence = outcome.EvidenceDir
                    });
                    result.ProgressDone = ++done;
                    result.Passed = result.Tasks.Count(t => t.Passed);
                    result.Cost = cost;
                    CandidateStore.WriteResult(workspace, result);
                }

                result.State = "done";
                result.FinishedAt = DateTimeOffset.UtcNow.ToString("O");
                result.ProgressTask = null;
                CandidateStore.WriteResult(workspace, result);
            }
            catch (OperationCanceledException)
            {
                result.State = "error";
                result.Error = "已停止";
                result.FinishedAt = DateTimeOffset.UtcNow.ToString("O");
                CandidateStore.WriteResult(workspace, result);
            }
            catch (Exception ex)
            {
                result.State = "error";
                result.Error = ex.Message;
                result.FinishedAt = DateTimeOffset.UtcNow.ToString("O");
                CandidateStore.WriteResult(workspace, result);
                AppLog.Error("候选包评测失败", ex);
            }
            finally
            {
                lock (_lock) _evals.Remove(key);
                RefreshCandidateStatus(workspace);
            }
        }

        /// <summary>两侧都跑完才更新候选包状态；只有候选严格更好才是 ready。</summary>
        private static void RefreshCandidateStatus(string workspace)
        {
            // 两侧可能同时收尾：读结果 + 写 meta 必须在同一把锁里，否则后写的可能是旧判断
            lock (CandidateGate)
            {
                var meta = CandidateStore.ReadMeta(workspace);
                if (meta == null || meta.Status == "adopted") return;

                var baseline = CandidateStore.ReadResult(workspace, CandidateStore.Baseline);
                var candidate = CandidateStore.ReadResult(workspace, CandidateStore.Candidate);
                if (baseline?.State == "error" || candidate?.State == "error")
                {
                    meta.Status = "failed";
                    meta.Error = (baseline?.State == "error" ? "基线" : "候选") + "评测失败："
                                 + (baseline?.State == "error" ? baseline.Error : candidate.Error);
                    CandidateStore.WriteMeta(workspace, meta);
                    return;
                }
                if (baseline?.State != "done" || candidate?.State != "done")
                {
                    meta.Status = "evaluating";
                    CandidateStore.WriteMeta(workspace, meta);
                    return;
                }

                meta.Status = candidate.Passed > baseline.Passed ? "ready" : "rejected";
                meta.Reason = $"候选 {candidate.Passed}/{candidate.Total}，基线 {baseline.Passed}/{baseline.Total}";
                meta.Error = null;
                CandidateStore.WriteMeta(workspace, meta);
                AppLog.Info($"候选包评测完成：{workspace}（{meta.Reason} → {meta.Status}）");
            }
        }

        /// <summary>采纳候选包：写新激活版本、裁决、评估报告，并把本轮 findings 标 done。</summary>
        public int AdoptCandidate(string workspace)
        {
            var meta = CandidateStore.ReadMeta(workspace)
                       ?? throw new InvalidOperationException("还没有候选包");
            if (meta.Status != "ready")
                throw new InvalidOperationException("候选包还不能采纳：" + CandidateStore.Summary(workspace));

            var candidate = CandidateStore.ReadActivation(workspace)
                            ?? throw new InvalidOperationException("候选包文件缺失");
            var ledger = Ledger.Open(workspace);
            ledger.EnsureInitialized();
            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            var problems = CandidateValidator.Validate(candidate, features);
            if (problems.Count > 0)
                throw new InvalidOperationException("候选不合法：" + string.Join("；", problems));

            var baseline = CandidateStore.ReadResult(workspace, CandidateStore.Baseline);
            var tested = CandidateStore.ReadResult(workspace, CandidateStore.Candidate);
            string evidence = Path.GetRelativePath(workspace, CandidateStore.DirectoryPath(workspace))
                .Replace('\\', '/');

            var adopted = ledger.Activate(candidate.Features, "user",
                string.IsNullOrWhiteSpace(candidate.Note) ? "问题账本采纳候选包" : candidate.Note,
                [evidence]);

            ledger.AppendVerdict(new VerdictRecord
            {
                Id = Ledger.NewId("V"),
                Decision = "adopted",
                BaselineVersion = meta.BaselineVersion,
                ResultVersion = adopted.Version,
                Judge = "user",
                Note = meta.Reason ?? candidate.Note,
                Cost = tested?.Cost,
                Evidence = [evidence],
                At = DateTimeOffset.UtcNow.ToString("O")
            });

            if (PromptCatalog.PendingKinds(workspace).Count > 0)
                PromptCatalog.CommitPending(workspace);

            WriteReport(workspace, meta, adopted.Version, baseline, tested);

            foreach (string id in meta.Findings)
                FindingTriage.Append(workspace, id, FindingTriage.Done, meta.Batch, $"随 v{adopted.Version} 采纳");

            meta.Status = "adopted";
            meta.AdoptedVersion = adopted.Version;
            CandidateStore.WriteMeta(workspace, meta);
            AppLog.Info($"候选包已采纳：{workspace} → v{adopted.Version}");
            return adopted.Version;
        }

        private static void WriteReport(
            string workspace, CandidateMeta meta, int version,
            EvalRoleResult baseline, EvalRoleResult candidate)
        {
            var tested = candidate?.Tasks ?? [];
            var reference = (baseline?.Tasks ?? []).ToDictionary(t => t.Id, StringComparer.Ordinal);
            var report = new EvalReport
            {
                Binary = OpenLoop.Core.Agent.RuntimeInfo.Version,
                BaselineVersion = meta.BaselineVersion,
                CandidateVersion = version,
                Adopted = true,
                Reason = meta.Reason ?? "问题账本采纳",
                BaselinePassed = baseline?.Passed ?? 0,
                CandidatePassed = candidate?.Passed ?? 0,
                Cost = (baseline?.Cost ?? 0) + (candidate?.Cost ?? 0),
                BuildOk = true
            };
            foreach (var task in tested)
            {
                reference.TryGetValue(task.Id, out var before);
                report.Tasks.Add(new EvalReportTask
                {
                    Id = task.Id,
                    BaselinePassed = before?.Passed ?? false,
                    CandidatePassed = task.Passed,
                    BaselineSteps = before?.Steps ?? 0,
                    CandidateSteps = task.Steps,
                    BaselineCost = before?.Cost,
                    CandidateCost = task.Cost,
                    BaselineDetail = before?.Detail,
                    CandidateDetail = task.Detail,
                    BaselineEvidence = before?.Evidence,
                    CandidateEvidence = task.Evidence
                });
            }
            try
            {
                EvalReportStore.Save(workspace, report);
            }
            catch (Exception ex)
            {
                AppLog.Warn("评估报告写盘失败：" + ex.Message);
            }
        }

        private sealed class EvalJob
        {
            public string Workspace { get; init; }
            public string Role { get; init; }
            public CandidateMeta Meta { get; init; }
            public CancellationTokenSource Cancel { get; } = new();
        }
    }
}
