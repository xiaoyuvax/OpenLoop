using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;

namespace OpenLoop.Service.Source
{
    /// <summary>
    /// Loop 会话的「自愈补源码」入口：源码比运行二进制旧时，把二进制与源码树做类型差集，
    /// 反编译缺的部分并生成报告。**只报告，不改源码、不编译**——补哪一段由 Loop 看过报告后决定。
    /// </summary>
    public sealed class SelfHealSourcesTool : ITool
    {
        private readonly string _workspace;

        public SelfHealSourcesTool(string workspace) => _workspace = workspace;

        public string Name => "SelfHealSources";
        public string Description =>
            "源码版本低于运行中的二进制时，用它盘点「二进制里有、源码里没有」的类型：" +
            "先 git fetch 判状态，再用 ilspycmd 反编译到 .openloop/tmp/selfheal 并生成 selfheal-report.md。" +
            "只出报告，不改源码、不编译；版本号落后不等于缺代码，报告里若显示类型齐全，更新源码即可。";
        public string ParamsSchema => "limit: int（可选，最多反编译多少个缺失类型，默认 20）";
        public bool IsReadOnly => false;

        public async Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            int limit = args.Int("limit", SourceSelfHeal.DefaultLimit);
            var report = await SourceSelfHeal.RunAsync(_workspace, limit, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(report.Error)) return AgentToolResult.Failure(report.Error);

            string text = report.Summary;
            if (report.Missing > 0)
                text += "\n先看报告里「上游有更新」那行：有就先 git pull 更新源码，别急着用反编译产物。";
            return AgentToolResult.Success(text);
        }
    }

    public static class SelfHealTools
    {
        public static IEnumerable<ITool> For(string workspace) => [new SelfHealSourcesTool(workspace)];
    }
}
