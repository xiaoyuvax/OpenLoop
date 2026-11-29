using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// Loop 与 Worker 共用：回写本工作区一条 finding 的处置状态。
    /// 问题账本起的处理会话靠它把「已修 / 不做」记进 triage.jsonl，账本窗口刷新就能看到。
    /// </summary>
    public sealed class MarkFindingTool : ITool
    {
        private static readonly string[] Statuses =
            [FindingTriage.Done, FindingTriage.Dropped, FindingTriage.Open, FindingTriage.Processing];

        private static readonly string[] Targets =
            [FindingTriage.Harness, FindingTriage.Source, FindingTriage.Unknown];

        private readonly string _workspace;

        public MarkFindingTool(string workspace) => _workspace = workspace;

        public string Name => "MarkFinding";
        public string Description =>
            "回写一条 finding 的处置状态或分诊方向（只追加一条 triage 记录，不改 findings 原文）。" +
            "分诊时用 target 改判方向；处理会话修完或决定不做时用 status，账本窗口刷新后才能反映出来。";
        public string ParamsSchema =>
            "id: string（F-xxxx）; status: string 可选（done|dropped|open|processing；" +
            "只改方向时省略，留在 open）; " +
            "target: string 可选（harness|source|unknown，分诊改判方向）; note: string 可选（一句话说明）";
        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string id = args.Str("id")?.Trim();
            if (string.IsNullOrWhiteSpace(id))
                return Task.FromResult(AgentToolResult.Failure("缺少参数 id"));

            string status = (args.Str("status") ?? "").Trim().ToLowerInvariant();
            string target = args.Str("target")?.Trim().ToLowerInvariant();
            // 只给 target 是分诊改判：状态留在 open（还没修）；什么都不给默认 done
            if (status.Length == 0) status = string.IsNullOrEmpty(target) ? FindingTriage.Done : FindingTriage.Open;
            if (!Statuses.Contains(status))
                return Task.FromResult(AgentToolResult.Failure("status 只能是 done / dropped / open / processing"));

            if (!string.IsNullOrEmpty(target) && !Targets.Contains(target))
                return Task.FromResult(AgentToolResult.Failure("target 只能是 harness / source / unknown"));

            var finding = FindingsLog.Read(_workspace).FirstOrDefault(f => f.Id == id);
            if (finding == null)
                return Task.FromResult(AgentToolResult.Failure($"没有这条 finding：{id}"));

            try
            {
                FindingTriage.Append(_workspace, id, status, note: args.Str("note"),
                    target: string.IsNullOrEmpty(target) ? null : target);
                string shown = string.IsNullOrEmpty(target) ? status : $"{status} / {target}";
                return Task.FromResult(AgentToolResult.Success($"已记下 {id} → {shown}"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure($"回写失败：{ex.Message}"));
            }
        }
    }
}
