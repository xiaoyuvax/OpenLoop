using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// Loop 与 Worker 共用：把改动后待回归核验的点记入本工作区的回归核验清单
    /// （账本的人工核验 / Puppet 核验两栏）。与 RecordFinding 分开：核验项不是待分诊的问题。
    /// </summary>
    public sealed class RecordRegressionTool : ITool
    {
        private readonly string _workspace;
        private readonly string _source;
        private readonly bool _projectScoped;

        public RecordRegressionTool(string workspace, string source = "loop", bool projectScoped = false)
        {
            _workspace = workspace;
            _source = string.IsNullOrWhiteSpace(source) ? "loop" : source.Trim();
            _projectScoped = projectScoped;
        }

        public string Name => "RecordRegression";

        public string Description => (_projectScoped ? "把本工作区项目的一条待回归核验项记入回归核验清单。" : "")
            + "只记「改动已落盘、结果还没验证」的观察点：要构建、换版、真实操作或多轮会话之后才能看到结果的。"
            + "当场已核验通过的、纯文档改动、以及能分派到某个可改进对象的问题（那用 RecordFinding）不记；"
            + "一条只记一个可独立核验的结果，一次操作能同时观察到的合成一条。";

        public string ParamsSchema =>
            "summary: string（要核验什么，一句话）; " +
            "evidence: string 可选（哪次改动引起：文件:行号、提交、现象）; " +
            "suggestion: string 可选（怎么验：命令、Puppet 动作或操作步骤，以及预期结果）; " +
            "verifyVersion: string 可选（换版目标版本号：当前运行版本低于它时该核验项被冻结，" +
            "不能核验、不能改状态，直到换版达标；留空 = 没有版本门槛）";

        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string summary = args.Str("summary");
            if (string.IsNullOrWhiteSpace(summary))
                return Task.FromResult(AgentToolResult.Failure("缺少参数 summary"));

            try
            {
                string id = FindingsLog.Append(
                    _workspace, summary,
                    source: _source,
                    target: FindingTriage.Unknown,
                    objectKind: "other",
                    kind: "quality",
                    evidence: args.Str("evidence"),
                    suggestion: args.Str("suggestion"),
                    regression: true,
                    verifyVersion: args.Str("verifyVersion"));
                string frozen = string.IsNullOrWhiteSpace(args.Str("verifyVersion"))
                    ? "（待分类）"
                    : $"（换版目标 {args.Str("verifyVersion")}，待分类）";
                return Task.FromResult(AgentToolResult.Success($"已记入回归核验清单 {id}{frozen}"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure($"记录失败：{ex.Message}"));
            }
        }
    }
}
