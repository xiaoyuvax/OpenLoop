using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// Loop 与 Worker 共用：回写本工作区一条 finding 的处置状态。
    /// 记忆账本起的处理会话靠它把「已修 / 不做」记进 triage.jsonl，账本窗口刷新就能看到。
    /// 回归核验项还用它分类（manual/puppet）与回写核验结果（passed/failed）。
    /// </summary>
    public sealed class MarkFindingTool : ITool
    {
        /// <summary>triage.jsonl 里最后一条非空的 verifyVersion（sticky）；没有则返回空。</summary>
        private static string VerifyVersionOf(string workspace, string id)
            => FindingTriage.Read(workspace)
                .LastOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal)
                                    && !string.IsNullOrWhiteSpace(r.VerifyVersion))
                ?.VerifyVersion;

        private static readonly string[] Statuses =
        [
            FindingTriage.Done, FindingTriage.Dropped, FindingTriage.Open,
            FindingTriage.Processing, FindingTriage.Verified, FindingTriage.Expired
        ];

        private static readonly string[] Targets =
            [FindingTriage.Harness, FindingTriage.Source, FindingTriage.Unknown, FindingTriage.Security];

        private static readonly string[] Verifies =
        [
            FindingTriage.VerifyManual, FindingTriage.VerifyPuppet,
            FindingTriage.VerifyPassed, FindingTriage.VerifyFailed
        ];

        private readonly string _workspace;
        private readonly string _runningVersion;

        public MarkFindingTool(string workspace, string runningVersion = null)
        {
            _workspace = workspace;
            _runningVersion = string.IsNullOrWhiteSpace(runningVersion) ? null : runningVersion.Trim();
        }

        public string Name => "MarkFinding";
        public string Description =>
            "回写一条 finding 的处置状态或分诊方向（只追加一条 triage 记录，不改 findings 原文）。" +
            "分诊时用 target 改判方向；处理会话修完或决定不做时用 status，账本窗口刷新后才能反映出来。" +
            "回归核验条目用 verify 分类（manual=必须人工 / puppet=可自动核验），" +
            "用 verifyKind 打视觉标签（visual=视觉核验）、verifyGate 打换版门槛标签（versiongate=换版后核验；都只是标签不改归属）；" +
            "核验通过用 status=verified（或 verify=passed），未通过用 status=done + verify=failed 并另记一条源码问题；" +
            "记忆类条目（M-xxxx）用 status=expired 标记过期（不再纳入摘要，记录保留；恢复用 status=open）。";
        public string ParamsSchema =>
            "id: string（F-xxxx 普通项 / V-xxxx 回归核验项 / S-xxxx 安全审查项 / M-xxxx 记忆类）; status: string 可选（done|dropped|open|processing|verified|expired；" +
            "只改方向时省略，留在 open）; " +
            "target: string 可选（harness|source|unknown，分诊改判方向）; " +
            "verify: string 可选（manual|puppet|passed|failed，只用于回归核验条目）; " +
            "verifyKind: string 可选（visual=视觉核验，只用于回归核验条目的分类标签；非视觉省略）; " +
            "verifyGate: string 可选（versiongate=换版后核验，只用于回归核验条目的分类标签；可即刻核验省略）; " +
            "note: string 可选（一句话说明）";
        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string id = args.Str("id")?.Trim();
            if (string.IsNullOrWhiteSpace(id))
                return Task.FromResult(AgentToolResult.Failure("缺少参数 id"));

            string status = (args.Str("status") ?? "").Trim().ToLowerInvariant();
            string target = args.Str("target")?.Trim().ToLowerInvariant();
            string verify = (args.Str("verify") ?? "").Trim().ToLowerInvariant();
            string verifyKind = (args.Str("verifyKind") ?? "").Trim().ToLowerInvariant();
            string verifyGate = (args.Str("verifyGate") ?? "").Trim().ToLowerInvariant();
            if (verify.Length > 0 && !Verifies.Contains(verify))
                return Task.FromResult(AgentToolResult.Failure("verify 只能是 manual / puppet / passed / failed"));
            if (verifyKind.Length > 0 && verifyKind != FindingTriage.VerifyKindVisual)
                return Task.FromResult(AgentToolResult.Failure("verifyKind 只能是 visual（视觉核验）"));
            if (verifyGate.Length > 0 && verifyGate != FindingTriage.VerifyGateVersion)
                return Task.FromResult(AgentToolResult.Failure("verifyGate 只能是 versiongate（换版后核验）"));

            var finding = FindingsLog.Read(_workspace).FirstOrDefault(f => f.Id == id);
            if (finding == null)
                return Task.FromResult(AgentToolResult.Failure($"没有这条 finding：{id}"));

            if (!finding.Regression && (status == FindingTriage.Verified || verify.Length > 0 || verifyKind.Length > 0 || verifyGate.Length > 0))
                return Task.FromResult(AgentToolResult.Failure($"verified / verify / verifyKind / verifyGate 只用于回归核验条目：{id}"));

            // 换版目标版本号冻结：当前运行版本低于条目设定的目标版本时，不能核验、不能推进状态；
            // 只有 dropped（放弃核验 = 删除）放行。换版达标（当前版本 ≥ 目标版本）后自动解冻。
            // 冻结期只拦结果回写（显式 status 或 verify=passed/failed）；分类标签（verify=manual/puppet、
            // verifyKind、verifyGate）与 note/target 回写放行，否则账本窗口的三轮分类对未换版条目永远缺标签。
            bool frozen = finding.Regression && status != FindingTriage.Dropped
                && FindingTriage.FrozenByVersion(finding.VerifyVersion ?? VerifyVersionOf(_workspace, id), _runningVersion);
            if (frozen && (status.Length > 0 || verify is FindingTriage.VerifyPassed or FindingTriage.VerifyFailed))
                return Task.FromResult(AgentToolResult.Failure(
                    $"回归核验项 {id} 被换版目标版本冻结：需要换版到 {finding.VerifyVersion ?? VerifyVersionOf(_workspace, id)} 之后才能核验（当前运行版本 {_runningVersion ?? "未知"}）。删除（dropped）可放弃核验；分类标签（verify=manual/puppet、verifyKind、verifyGate）仍可写入。"));

            // 只给 target 是分诊改判、只给 verify（或只打标签）是核验分类：都留在 open（还没处理）
            if (status.Length == 0)
            {
                if (!string.IsNullOrEmpty(target) || verify is FindingTriage.VerifyManual or FindingTriage.VerifyPuppet
                    || verifyKind.Length > 0 || verifyGate.Length > 0)
                    status = FindingTriage.Open;
                else if (verify == FindingTriage.VerifyFailed) status = FindingTriage.Done;
                else if (verify == FindingTriage.VerifyPassed) status = FindingTriage.Verified;
                // 冻结期的纯 note/target 回写不能顺手把状态推到 done（否则等于绕过冻结）
                else status = frozen ? FindingTriage.Open : FindingTriage.Done;
            }
            if (!Statuses.Contains(status))
                return Task.FromResult(AgentToolResult.Failure(
                    "status 只能是 done / dropped / open / processing / verified / expired"));
            if (!string.IsNullOrEmpty(target) && !Targets.Contains(target))
                return Task.FromResult(AgentToolResult.Failure("target 只能是 harness / source / unknown"));

            if (status == FindingTriage.Verified) verify = FindingTriage.VerifyPassed;

            try
            {
                FindingTriage.Append(_workspace, id, status, note: args.Str("note"),
                    target: string.IsNullOrEmpty(target) ? null : target,
                    verify: string.IsNullOrEmpty(verify) ? null : verify,
                    verifyKind: verifyKind.Length == 0 ? null : verifyKind,
                    verifyGate: verifyGate.Length == 0 ? null : verifyGate);
                string shown = string.IsNullOrEmpty(target) ? status : $"{status} / {target}";
                if (verify.Length > 0) shown += $" / {verify}";
                if (verifyKind.Length > 0) shown += " / visual";
                if (verifyGate.Length > 0) shown += " / versiongate";
                return Task.FromResult(AgentToolResult.Success($"已记下 {id} → {shown}"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure($"回写失败：{ex.Message}"));
            }
        }
    }
}
