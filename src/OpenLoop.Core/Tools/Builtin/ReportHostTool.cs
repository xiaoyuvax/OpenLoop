using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// Worker 侧的跨工作区呈递渠道：把涉及 OpenLoop（宿主 agent）自身的改进观察写进 OpenLoop 工作区账本。
    /// 与用户渠道 /complain、/report host 平行；本工作区项目的问题用 RecordFinding 记本工作区。
    /// </summary>
    public sealed class ReportHostTool : ITool
    {
        private static readonly string[] Kinds = ["access", "claim", "quality", "other"];
        private static readonly string[] Severities = ["info", "warn", "high"];
        private static readonly string[] Targets = [FindingTriage.Harness, FindingTriage.Source, FindingTriage.Unknown];
        private static readonly string[] Objects = ["prompt", "skill", "rule", "limit", "guard", "code", "other"];

        private readonly string _hostWorkspace;

        public ReportHostTool(string hostWorkspace) => _hostWorkspace = hostWorkspace?.Trim() ?? "";

        public string Name => "ReportHost";
        public string Description =>
            "把一条涉及 OpenLoop（宿主 agent 本身）的改进观察追加写入 OpenLoop 工作区的 findings 账本。" +
            "这是 agent 侧的跨工作区渠道，行为同用户的 /complain 与 /report host；" +
            "只记 OpenLoop 自身的问题（提示词/技能/规则/阈值/护栏/源码），本工作区项目的问题用 RecordFinding；" +
            "只记能分派到 Prompt/Skill/Rule/Limit/Guard/源码的问题，一条只记一个对象；" +
            "当场已修好的、环境故障、一次性事故不写；「测试未做」「视觉核对未做」「二进制未替换等换版」这类有时效性、下次构建/换版即失效的进度项也不写。";
        public string ParamsSchema =>
            "summary: string（一句话结论）; target: string（harness|source|unknown，默认 unknown）; " +
            "object: string（prompt|skill|rule|limit|guard|code|other，默认 other）; " +
            "kind: string（access|claim|quality|other）; severity: string（info|warn|high）; " +
            "evidence: string 可选（trace/账本路径或工具名）; suggestion: string 可选（建议改法）";
        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string summary = args.Str("summary");
            if (string.IsNullOrWhiteSpace(summary))
                return Task.FromResult(AgentToolResult.Failure("缺少参数 summary"));
            if (_hostWorkspace.Length == 0)
                return Task.FromResult(AgentToolResult.Failure("拿不到 OpenLoop 工作区，无法呈递"));

            try
            {
                string id = FindingsLog.Append(
                    _hostWorkspace, summary,
                    source: "worker",
                    target: Pick(args.Str("target"), FindingTriage.Unknown, Targets),
                    objectKind: Pick(args.Str("object"), "other", Objects),
                    kind: Pick(args.Str("kind"), "other", Kinds),
                    severity: Pick(args.Str("severity"), "info", Severities),
                    evidence: args.Str("evidence"), suggestion: args.Str("suggestion"));
                return Task.FromResult(AgentToolResult.Success(
                    $"已呈递给 OpenLoop 工作区：{id}（演进时分诊）"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure($"呈递失败：{ex.Message}"));
            }
        }

        private static string Pick(string value, string fallback, string[] allowed)
        {
            string text = value?.Trim().ToLowerInvariant();
            return allowed.Contains(text) ? text : fallback;
        }
    }
}
