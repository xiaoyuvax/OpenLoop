using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// Loop 与 Worker 共用：回写本工作区一条 finding 的处置状态。
    /// 问题账本起的处理会话靠它把「已修 / 不做」记进 triage.jsonl，账本窗口刷新就能看到。
    /// 回归核验项还用它分类（manual/puppet）与回写核验结果（passed/failed）。
    /// </summary>
    public sealed class MarkFindingTool : ITool
    {
        private static readonly string[] Statuses =
        [
            FindingTriage.Done, FindingTriage.Dropped, FindingTriage.Open,
            FindingTriage.Processing, FindingTriage.Verified
        ];

        private static readonly string[] Targets =
            [FindingTriage.Harness, FindingTriage.Source, FindingTriage.Unknown, FindingTriage.Security];

        private static readonly string[] Verifies =
        [
            FindingTriage.VerifyManual, FindingTriage.VerifyPuppet,
            FindingTriage.VerifyPassed, FindingTriage.VerifyFailed
        ];

        private readonly string _workspace;

        public MarkFindingTool(string workspace) => _workspace = workspace;

        public string Name => "MarkFinding";
        public string Description =>
            "回写一条 finding 的处置状态或分诊方向（只追加一条 triage 记录，不改 findings 原文）。" +
            "分诊时用 target 改判方向；处理会话修完或决定不做时用 status，账本窗口刷新后才能反映出来。" +
            "回归核验条目用 verify 分类（manual=必须人工 / puppet=可自动核验）；" +
            "核验通过用 status=verified（或 verify=passed），未通过用 status=done + verify=failed 并另记一条源码问题。";
        public string ParamsSchema =>
            "id: string（F-xxxx 普通项 / V-xxxx 回归核验项 / S-xxxx 安全审查项）; status: string 可选（done|dropped|open|processing|verified；" +
            "只改方向时省略，留在 open）; " +
            "target: string 可选（harness|source|unknown，分诊改判方向）; " +
            "verify: string 可选（manual|puppet|passed|failed，只用于回归核验条目）; " +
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
            if (verify.Length > 0 && !Verifies.Contains(verify))
                return Task.FromResult(AgentToolResult.Failure("verify 只能是 manual / puppet / passed / failed"));

            var finding = FindingsLog.Read(_workspace).FirstOrDefault(f => f.Id == id);
            if (finding == null)
                return Task.FromResult(AgentToolResult.Failure($"没有这条 finding：{id}"));

            if (!finding.Regression && (status == FindingTriage.Verified || verify.Length > 0))
                return Task.FromResult(AgentToolResult.Failure($"verified / verify 只用于回归核验条目：{id}"));

            // 只给 target 是分诊改判、只给 verify 是核验分类：都留在 open（还没处理）
            if (status.Length == 0)
            {
                if (!string.IsNullOrEmpty(target) || verify is FindingTriage.VerifyManual or FindingTriage.VerifyPuppet)
                    status = FindingTriage.Open;
                else if (verify == FindingTriage.VerifyFailed) status = FindingTriage.Done;
                else if (verify == FindingTriage.VerifyPassed) status = FindingTriage.Verified;
                else status = FindingTriage.Done;
            }
            if (!Statuses.Contains(status))
                return Task.FromResult(AgentToolResult.Failure(
                    "status 只能是 done / dropped / open / processing / verified"));
            if (!string.IsNullOrEmpty(target) && !Targets.Contains(target))
                return Task.FromResult(AgentToolResult.Failure("target 只能是 harness / source / unknown"));

            if (status == FindingTriage.Verified) verify = FindingTriage.VerifyPassed;

            try
            {
                FindingTriage.Append(_workspace, id, status, note: args.Str("note"),
                    target: string.IsNullOrEmpty(target) ? null : target,
                    verify: string.IsNullOrEmpty(verify) ? null : verify);
                string shown = string.IsNullOrEmpty(target) ? status : $"{status} / {target}";
                if (verify.Length > 0) shown += $" / {verify}";
                return Task.FromResult(AgentToolResult.Success($"已记下 {id} → {shown}"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure($"回写失败：{ex.Message}"));
            }
        }
    }
}
