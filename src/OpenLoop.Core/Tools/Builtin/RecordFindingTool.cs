using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>Loop 与 Worker 共用：把发现追加写入本工作区的 .openloop/loop/findings.jsonl。</summary>
    public sealed class RecordFindingTool : ITool
    {
        private static readonly string[] Kinds = ["access", "claim", "quality", "other"];
        private static readonly string[] Severities = ["info", "warn", "high"];
        private static readonly string[] Targets =
            [FindingTriage.Harness, FindingTriage.Source, FindingTriage.Unknown, FindingTriage.Security];
        private static readonly string[] Objects = ["prompt", "skill", "rule", "limit", "guard", "code", "other"];
        private static readonly string[] SecurityLevels =
            [FindingTriage.SecurityHigh, FindingTriage.SecurityMedium, FindingTriage.SecurityLow];

        private readonly string _workspace;
        private readonly string _source;
        private readonly bool _projectScoped;

        public RecordFindingTool(string workspace, string source = "loop", bool projectScoped = false)
        {
            _workspace = workspace;
            _source = string.IsNullOrWhiteSpace(source) ? "loop" : source.Trim();
            _projectScoped = projectScoped;
        }

        public string Name => "RecordFinding";
        public string Description => _projectScoped
            ? "把一条本工作区项目尚未处置的问题追加写入 .openloop/loop/findings.jsonl（只追加）。" +
              "只记本工作区项目的问题，不记 OpenLoop 自身（OpenLoop 的问题用 ReportHost，用户走 /complain）；" +
              "只记能分派到 Prompt/Skill/Rule/Limit/Guard/源码的问题，一条只记一个对象；" +
              "需要长期记住、现场查不到的事实与决策用 memory=true 记成记忆条目（M-，记忆账本「记忆」栏）；" +
              "当场已修好的、环境故障、一次性事故不写；「测试未做」「视觉核对未做」「二进制未替换等换版」这类有时效性、下次构建/换版即失效的进度项不写 findings，用 RecordRegression 记入回归核验清单。"
            : "把一条尚未处置的观察追加写入 .openloop/loop/findings.jsonl（只追加，不改账本与 trace）。" +
              "只记能分派到 Prompt/Skill/Rule/Limit/Guard/源码的问题，一条只记一个对象；" +
              "安全回顾评估产出的安全审查项用 security=high|medium|low 落账（单列进账本「安全审查」栏，不进 harness/source 分诊）；" +
              "需要长期记住、现场查不到的事实与决策用 memory=true 记成记忆条目（M-，记忆账本「记忆」栏）；" +
              "当场已修好的、环境故障、一次性事故不写；「测试未做」「视觉核对未做」「二进制未替换等换版」这类有时效性、下次构建/换版即失效的进度项不写 findings，用 RecordRegression 记入回归核验清单。";
        public string ParamsSchema =>
            "summary: string（一句话结论）; target: string（harness|source|unknown|security，默认 unknown）; " +
            "object: string（prompt|skill|rule|limit|guard|code|other，默认 other）; " +
            "kind: string（access|claim|quality|other）; severity: string（info|warn|high）; " +
            "security: string 可选（high|medium|low，只给安全回顾评估产出的安全审查项：填了它就落进账本「安全审查」栏，不进 harness/source 分诊）; " +
            "memory: boolean 可选（true = 记成记忆类 M-：长期记住、现场查不到的事实/决策，摘要自含，evidence 指回会话或文件）; " +
            "topic: string 可选（记忆类的短标签，如 ui-antdui）; " +
            "evidence: string 可选（trace/账本路径、session:<id>#turnN 或 文件:行号）; suggestion: string 可选（建议改法 / 适用场景）";
        public bool IsReadOnly => false;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string summary = args.Str("summary");
            if (string.IsNullOrWhiteSpace(summary))
                return Task.FromResult(AgentToolResult.Failure("缺少参数 summary"));

            string security = (args.Str("security") ?? "").Trim().ToLowerInvariant();
            if (security.Length > 0 && !SecurityLevels.Contains(security))
                return Task.FromResult(AgentToolResult.Failure("security 只能是 high / medium / low（安全审查等级）"));
            bool memory = args.Bool("memory", false);

            try
            {
                string id = FindingsLog.Append(
                    _workspace, summary,
                    source: _source,
                    // 安全审查项单列一栏：填了等级就不进 harness/source 分诊，方向恒为 security
                    target: security.Length > 0
                        ? FindingTriage.Security
                        : Pick(args.Str("target"), FindingTriage.Unknown, Targets),
                    objectKind: Pick(args.Str("object"), "other", Objects),
                    kind: Pick(args.Str("kind"), "other", Kinds),
                    severity: Pick(args.Str("severity"), "info", Severities),
                    evidence: args.Str("evidence"), suggestion: args.Str("suggestion"),
                    security: security, memory: memory, topic: args.Str("topic"));
                return Task.FromResult(AgentToolResult.Success(security.Length > 0
                    ? $"已记录安全审查项 {id}（{security}，账本「安全审查」栏）"
                    : memory
                        ? $"已记录记忆 {id}（记忆账本「记忆」栏）"
                        : $"已记录发现 {id}（演进时分诊）"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure($"记录失败：{ex.Message}"));
            }
        }

        private static string Pick(string value, string fallback, string[] allowed)
        {
            string text = value?.Trim().ToLowerInvariant();
            return allowed.Contains(text) ? text : fallback;
        }
    }
}
