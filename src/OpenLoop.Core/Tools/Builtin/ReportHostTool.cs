using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// Worker / Bot 侧的跨工作区呈递渠道：把涉及 OpenLoop（宿主 agent 本身）自身的改进观察
    /// 交给「接收方」处理。与用户渠道 /complain、/report host 平行；本工作区项目的问题用 RecordFinding。
    ///
    /// 三级投递（为什么不是直写一处）：
    /// 1. 宿主工作区存在 → 直接写它的 findings.jsonl（正式壳里的 Worker 会话，现状）；
    /// 2. 宿主工作区不存在（Bot 是成品部署，&lt;安装根&gt;/src/openloop 通常没有）→ 写共享投递箱，
    ///    正式 OpenLoop 启动时并入自己的账本——**不在安装目录里凭空造目录**；
    /// 3. 投递箱也写不了 → 退回本工作区 findings 并在结果里明说「未上报，仅记本地」。
    /// </summary>
    public sealed class ReportHostTool : ITool
    {
        private static readonly string[] Kinds = ["access", "claim", "quality", "other"];
        private static readonly string[] Severities = ["info", "warn", "high"];
        private static readonly string[] Targets = [FindingTriage.Harness, FindingTriage.Source, FindingTriage.Unknown];
        private static readonly string[] Objects = ["prompt", "skill", "rule", "limit", "guard", "code", "other"];

        private readonly string _hostWorkspace;
        private readonly string _inboxDir;
        private readonly string _localWorkspace;

        /// <param name="hostWorkspace">OpenLoop 自身工作区；不存在时改投投递箱。</param>
        /// <param name="inboxDir">共享投递箱目录（正式 OpenLoop 启动时并入）；空 = 跳过这一级。</param>
        /// <param name="localWorkspace">兜底落点（本工作区账本）；空 = 不兜底。</param>
        public ReportHostTool(string hostWorkspace, string inboxDir = null, string localWorkspace = null)
        {
            _hostWorkspace = hostWorkspace?.Trim() ?? "";
            _inboxDir = inboxDir?.Trim() ?? "";
            _localWorkspace = localWorkspace?.Trim() ?? "";
        }

        public string Name => "ReportHost";
        public string Description =>
            "把一条涉及 OpenLoop（宿主 agent 本身）的改进观察交给接收方处理（写它的 findings 账本，或投进共享投递箱等它启动时并入）。" +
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

            string target = Pick(args.Str("target"), FindingTriage.Unknown, Targets);
            string objectKind = Pick(args.Str("object"), "other", Objects);
            string kind = Pick(args.Str("kind"), "other", Kinds);
            string severity = Pick(args.Str("severity"), "info", Severities);
            string evidence = args.Str("evidence");
            string suggestion = args.Str("suggestion");

            // 1) 宿主工作区真实存在才直写：Bot 部署里那个路径通常不存在，
            //    直写会让 FindingsLog.Append 的 CreateDirectory 凭空造出 src/openloop/.openloop。
            if (_hostWorkspace.Length > 0 && Directory.Exists(_hostWorkspace))
            {
                try
                {
                    string id = FindingsLog.Append(
                        _hostWorkspace, summary,
                        source: "worker", target: target, objectKind: objectKind,
                        kind: kind, severity: severity, evidence: evidence, suggestion: suggestion);
                    return Task.FromResult(AgentToolResult.Success(
                        $"已呈递给 OpenLoop 工作区：{id}（演进时分诊）"));
                }
                catch (Exception ex)
                {
                    return Task.FromResult(AgentToolResult.Failure($"呈递失败：{ex.Message}"));
                }
            }

            // 2) 宿主不在场：投共享投递箱，等正式 OpenLoop 启动时并入
            if (_inboxDir.Length > 0)
            {
                try
                {
                    string id = HostInbox.Write(
                        _inboxDir, summary,
                        source: "worker", target: target, objectKind: objectKind,
                        kind: kind, severity: severity, evidence: evidence, suggestion: suggestion,
                        originWorkspace: _localWorkspace);
                    return Task.FromResult(AgentToolResult.Success(
                        $"宿主不在场，已投递到共享投递箱：{id}（正式 OpenLoop 启动时并入账本）"));
                }
                catch (Exception ex)
                {
                    if (_localWorkspace.Length == 0)
                        return Task.FromResult(AgentToolResult.Failure($"投递失败：{ex.Message}"));
                    // 落到第 3 级
                    AppLogNote("投递箱写入失败，退回本地账本：" + ex.Message);
                }
            }

            // 3) 兜底：记本工作区，并明确告知未上报
            if (_localWorkspace.Length > 0)
            {
                try
                {
                    string id = FindingsLog.Append(
                        _localWorkspace, summary,
                        source: "worker", target: target, objectKind: objectKind,
                        kind: kind, severity: severity,
                        evidence: string.IsNullOrWhiteSpace(evidence) ? "ReportHost 未上报（宿主不在场）" : evidence,
                        suggestion: suggestion);
                    return Task.FromResult(AgentToolResult.Success(
                        $"未能上报给宿主，已记入本工作区账本：{id}（仅本地，需人工处理）"));
                }
                catch (Exception ex)
                {
                    return Task.FromResult(AgentToolResult.Failure($"呈递失败：{ex.Message}"));
                }
            }

            return Task.FromResult(AgentToolResult.Failure("拿不到 OpenLoop 工作区，也没有可用的投递箱，无法呈递"));
        }

        /// <summary>Core 不引用 Service 的日志；这里只在调试输出留痕，不参与业务。</summary>
        private static void AppLogNote(string message)
        {
            try { System.Diagnostics.Debug.WriteLine("[ReportHost] " + message); } catch { }
        }

        private static string Pick(string value, string fallback, string[] allowed)
        {
            string text = value?.Trim().ToLowerInvariant();
            return allowed.Contains(text) ? text : fallback;
        }
    }
}
