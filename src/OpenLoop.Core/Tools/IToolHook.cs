using OpenLoop.Core.Agent;

namespace OpenLoop.Core.Tools
{
    /// <summary>
    /// 一次工具调用的现场。钩子只能看名字与参数，改也只改参数——工具名由模型决定，钩子不许换，
    /// 否则一个插件就能把只读调用改写成写调用而绕开按工具名做的只读判定与审批提示。
    /// </summary>
    public sealed class ToolHookCall
    {
        public string Tool { get; init; }
        public Dictionary<string, object> Args { get; init; } = [];
    }

    /// <summary>
    /// 调用前的裁决：<c>null</c> 放行；<see cref="Args"/> 非空换参数（后续钩子与真正的调用都用它）；
    /// <see cref="DenyReason"/> 非空则不执行，理由作为失败结果回给模型。
    /// </summary>
    public sealed class ToolHookVerdict
    {
        public Dictionary<string, object> Args { get; init; }
        public string DenyReason { get; init; }
    }

    /// <summary>
    /// 工具调用的前后扩展点（<c>plugin.json</c> 的 <c>hooks</c> 贡献由服务层实现）。
    /// 两类钩子都只能收紧、不能放宽：换过的参数照样进 <see cref="WorkspaceScope"/> 与审批，
    /// 换过的输出照样过 <see cref="ToolText.Clip"/>。
    /// 钩子失败一律当放行——它是可选增强，不许把会话拖垮。
    /// </summary>
    public interface IToolHook
    {
        /// <summary>调用前：<c>null</c> 表示放行且不改参数。</summary>
        Task<ToolHookVerdict> BeforeAsync(ToolHookCall call, CancellationToken ct);

        /// <summary>调用后：返回 <c>null</c> 表示不替换，否则用它替代回填给模型的文本。</summary>
        Task<string> AfterAsync(ToolHookCall call, AgentToolResult result, CancellationToken ct);
    }
}
