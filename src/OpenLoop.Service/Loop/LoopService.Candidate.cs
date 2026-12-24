using OpenLoop.Core.Loop;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Loop
{
    /// <summary>候选库的状态投影（记忆账本窗口与 Harness 页轮询这个）。</summary>
    public sealed class CandidateView
    {
        /// <summary>该演进线最新的候选（兼容旧界面；多候选走 <see cref="Candidates"/>）。</summary>
        public CandidateMeta Meta { get; set; }
        public List<CandidateMeta> Candidates { get; set; } = [];
        public string Summary { get; set; }
    }

    /// <summary>
    /// 候选生成与采纳（docs/DESIGN-HARNESS-EVOLUTION.md §4.2 / §5）。
    /// 候选库在 <c>.openloop/eval/candidates/&lt;candidateId&gt;/</c>，单线演进：
    /// 新候选 parent 取该线最新候选（该线还没有候选时取活跃基线），版本号取同 major 的下一个空闲 minor。
    /// 评测由真实任务 case 完成（§6）；这里不再有旧 Gate 的自动裁决。
    /// </summary>
    public sealed partial class LoopService
    {
        private readonly HashSet<string> _preps = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object CandidateGate = new();

        public CandidateView GetCandidate(string workspace)
        {
            // 注意：不在这里滤掉「draft 无 activation.json」的占位——正在生成时界面轮询靠它判断进度。
            var list = CandidateStore.List(workspace);
            var latest = list.Count == 0 ? null : list[^1];
            return new CandidateView
            {
                Meta = latest,
                Candidates = list.ToList(),
                Summary = CandidateStore.Summary(workspace)
            };
        }

        /// <summary>
        /// 启动候选生成：后台让 Loop 提议，立即返回 preparing 的元数据（draft）。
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
                    return CandidateStore.Latest(workspace)
                           ?? new CandidateMeta { Id = NewCandidateId(), Status = CandidateStore.StatusDraft };

                var ledger = Ledger.Open(workspace);
                var baseline = ledger.Current ?? throw new InvalidOperationException("账本还没有激活集");
                // 单线 parent：该线最新有效候选（带 activation.json）；孤儿占位（生成中断的 draft）
                // 标 dropped 跳过，否则整条线卡在「该线最新候选文件缺失」（F-b60241fb）。
                ActivationRecord parent = CandidateStore.ResolveParent(workspace, baseline.Version.Major) ?? baseline;
                var id = NewCandidateId();
                var meta = new CandidateMeta
                {
                    Id = id,
                    CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                    Status = CandidateStore.StatusDraft,
                    ParentVersion = parent.Version,
                    Version = CandidateStore.NextVersion(workspace, baseline.Version.Major),
                    Model = model,
                    Effort = effort ?? "",
                    At = DateTimeOffset.UtcNow.ToString("O")
                };
                // 先落 meta，前端轮询能拿到 preparing 状态的占位（Status=draft 且无 activation）
                CandidateStore.WriteMeta(workspace, meta);
                _preps.Add(key);
                _ = Task.Run(() => PrepareAsync(workspace, meta, parent, findingIds ?? []));
                return meta;
            }
        }

        /// <summary>
        /// 为「处理并生成候选集」的可见会话建占位 meta（draft，不启动任何后台生成）：
        /// 目标号、parent 与本轮 findings 先落盘，候选会话随后用 SaveCandidate 工具填正文。
        /// </summary>
        public CandidateMeta BeginCandidate(
            string workspace, string model, string effort, IReadOnlyList<string> findingIds)
        {
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
                throw new InvalidOperationException("工作区不存在：" + workspace);
            lock (_lock)
            {
                var ledger = Ledger.Open(workspace);
                var baseline = ledger.Current ?? throw new InvalidOperationException("账本还没有激活集");
                var parent = CandidateStore.ResolveParent(workspace, baseline.Version.Major) ?? baseline;
                var meta = new CandidateMeta
                {
                    Id = NewCandidateId(),
                    CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                    Status = CandidateStore.StatusDraft,
                    ParentVersion = parent.Version,
                    Version = CandidateStore.NextVersion(workspace, baseline.Version.Major),
                    Model = model ?? "",
                    Effort = effort ?? "",
                    Findings = (findingIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).ToList(),
                    At = DateTimeOffset.UtcNow.ToString("O")
                };
                CandidateStore.WriteMeta(workspace, meta);
                return meta;
            }
        }

        private static string NewCandidateId()
            => "C-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];

        private async Task PrepareAsync(string workspace, CandidateMeta meta, ActivationRecord parent, IReadOnlyList<string> findingIds)
        {
            string key = Normalize(workspace);
            try
            {
                var settings = AppSettings.Load();
                DrainSpool(workspace);
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                SkillCatalog.RegisterFeatures(ledger,
                    SkillCatalog.Load(workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath));

                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                if (parent == null) parent = ledger.Current ?? throw new InvalidOperationException("账本还没有激活集");

                var wanted = findingIds.Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim()).ToHashSet(StringComparer.Ordinal);
                // 只取已分诊 + 还没处置的：自报方向不算分类，已 done/dropped 的不再进候选
                var findings = FindingTriage.OpenEntries(workspace)
                    .Where(e => e.Triaged)
                    .Where(e => string.Equals(e.Target, FindingTriage.Harness, StringComparison.Ordinal))
                    .Where(e => wanted.Count == 0 || wanted.Contains(e.Finding.Id))
                    .Select(e => e.Finding)
                    .ToList();

                var loopAgent = new LoopAgent(Reasoner(settings, meta.Model, meta.Effort, workspace, CancellationToken.None));
                var proposal = await loopAgent.ProposeAsync(
                    loopAgent.BuildPacket(ledger, findings: findings), parent, features, CancellationToken.None);

                // A/B 评测模式：Prompt / AGENTS.md 的改动暂存在候选包里，这里叠到候选激活集上。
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
                        Version = meta.Version,
                        At = DateTimeOffset.UtcNow.ToString("O"),
                        By = "user",
                        Note = "候选提示词包",
                        Features = parent.Features.ToList()
                    };
                }
                else
                {
                    candidate = proposal.Candidate;
                    candidate = new ActivationRecord
                    {
                        Version = meta.Version,
                        At = candidate.At ?? DateTimeOffset.UtcNow.ToString("O"),
                        By = "loop",
                        Note = candidate.Note,
                        Features = candidate.Features
                    };
                }
                candidate = PromptCatalog.OverlayPending(ledger, workspace, candidate, features);
                // OverlayPending 会登记候选提示词特征：校验用刷新后的特征表
                features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var problems2 = CandidateValidator.Validate(candidate, features);
                if (problems2.Count > 0)
                    throw new InvalidOperationException("候选不合法：" + string.Join("；", problems2));
                if (candidate.Features is not { Count: > 0 })
                    throw new InvalidOperationException("候选没有可启用的特征");

                meta.Status = CandidateStore.StatusDraft;
                meta.Note = candidate.Note;
                meta.Error = null;
                meta.Diff = CandidateStore.Diff(parent, candidate);
                meta.Findings = CandidateStore.WithParentFindings(workspace, new CandidateMeta
                {
                    Id = meta.Id, ParentVersion = meta.ParentVersion, Findings = findings.Select(f => f.Id).ToList()
                });
                meta.At = DateTimeOffset.UtcNow.ToString("O");
                CandidateStore.Save(workspace, candidate, meta);
                FindingTriage.MarkInCandidate(workspace, meta.Id, meta.Findings);
                AppLog.Info($"候选已生成：{workspace}（{meta.Id} v{meta.Version}，parent v{meta.ParentVersion}，{meta.Findings.Count} 条 findings）");
            }
            catch (Exception ex)
            {
                meta.Error = ex.Message;
                meta.Reason = "failed";
                CandidateStore.WriteMeta(workspace, meta);
                AppLog.Error("候选生成失败", ex);
            }
            finally
            {
                lock (_lock) _preps.Remove(key);
            }
        }

        /// <summary>
        /// 采纳候选：校验候选合法 → 撞号判定（stale）→ 写 defs/v&lt;target&gt;.json 并改活跃指针 →
        /// 写 VerdictRecord → 提交候选提示词 → 候选 findings 标 done → 候选状态 adopted。
        /// </summary>
        public VersionNumber AdoptCandidate(string workspace, string candidateId, string judge = "user", string note = null)
        {
            if (string.IsNullOrWhiteSpace(candidateId))
                throw new InvalidOperationException("没有指定候选");

            lock (CandidateGate)
            {
                SelfHeal(workspace);
                var meta = CandidateStore.ReadMeta(workspace, candidateId)
                           ?? throw new InvalidOperationException("候选不存在：" + candidateId);
                if (meta.Status is CandidateStore.StatusAdopted or CandidateStore.StatusDropped)
                    throw new InvalidOperationException($"候选 {meta.Id} 状态为 {meta.Status}，不能采纳");
                if (meta.Status == CandidateStore.StatusStale)
                    throw new InvalidOperationException($"候选 {meta.Id} 已过期（目标号被占用），请基于当前线重新生成");
                // §7.2：任何有有效评测报告的候选才能采纳
                if (EvalReportStore.ForCandidate(workspace, meta.Id).Count == 0)
                    throw new InvalidOperationException($"候选 {meta.Id} 还没有有效评测报告，不能采纳");

                var candidate = CandidateStore.ReadActivation(workspace, candidateId)
                                ?? throw new InvalidOperationException("候选文件缺失：" + candidateId);
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var problems = CandidateValidator.Validate(candidate, features);
                if (problems.Count > 0)
                    throw new InvalidOperationException("候选不合法：" + string.Join("；", problems));

                // 撞号（§4.2 stale）：目标号文件已存在且内容与候选不同 → 标 stale、拒绝采纳
                string targetPath = ledger.ActivationPath(meta.Version);
                if (File.Exists(targetPath))
                {
                    var existing = ledger.Activations().FirstOrDefault(a => a.Version == meta.Version);
                    if (existing == null || !SameFeatures(existing, candidate))
                    {
                        meta.Status = CandidateStore.StatusStale;
                        meta.Reason = $"目标版本 v{meta.Version} 已被占用（内容不同），请基于当前线重新生成";
                        CandidateStore.WriteMeta(workspace, meta);
                        FindingTriage.ReleaseFromCandidate(workspace, meta.Id, meta.Findings);
                        throw new InvalidOperationException($"候选 {meta.Id} 的目标版本 v{meta.Version} 已被占用（内容不同），已标记为 stale");
                    }
                }

                var adopted = ledger.AdoptActivation(new ActivationRecord
                {
                    Version = meta.Version,
                    At = DateTimeOffset.UtcNow.ToString("O"),
                    By = judge ?? "user",
                    Note = string.IsNullOrWhiteSpace(meta.Note) ? "采纳候选 " + meta.Id : meta.Note,
                    Features = candidate.Features.ToList()
                });

                string evidence = Path.GetRelativePath(workspace, CandidateStore.CandidateDirectory(workspace, meta.Id))
                    .Replace('\\', '/');
                ledger.AppendVerdict(new VerdictRecord
                {
                    Id = Ledger.NewId("V"),
                    Decision = "adopted",
                    BaselineVersion = meta.ParentVersion,
                    ResultVersion = adopted.Version,
                    Judge = judge ?? "user",
                    Note = note ?? (string.IsNullOrWhiteSpace(meta.Note) ? meta.Id : meta.Note),
                    Evidence = [evidence],
                    At = DateTimeOffset.UtcNow.ToString("O")
                });

                if (PromptCatalog.PendingKinds(workspace).Count > 0)
                    PromptCatalog.CommitPending(workspace);

                foreach (string id in meta.Findings)
                    FindingTriage.Append(workspace, id, FindingTriage.Done, meta.Id, $"随 v{adopted.Version} 采纳");

                meta.Status = CandidateStore.StatusAdopted;
                meta.Reason = note ?? "采纳";
                CandidateStore.WriteMeta(workspace, meta);
                AppLog.Info($"候选已采纳：{workspace} {meta.Id} → v{adopted.Version}");
                return adopted.Version;
            }
        }

        private static bool SameFeatures(ActivationRecord left, ActivationRecord right)
        {
            static string Key(ActivationRecord record)
                => string.Join("|", (record?.Features ?? [])
                    .Where(f => f?.Id != null)
                    .OrderBy(f => f.Id, StringComparer.Ordinal)
                    .Select(f => f.Id + ":" + (
                        f.Params is not { Count: > 0 }
                            ? ""
                            : string.Join(",", f.Params.OrderBy(p => p.Key, StringComparer.Ordinal)
                                .Select(p => p.Key + "=" + p.Value.GetRawText())))));
            return string.Equals(Key(left), Key(right), StringComparison.Ordinal);
        }
    }
}
