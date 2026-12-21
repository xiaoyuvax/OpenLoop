using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Tools;

namespace OpenLoop.Core.Agent
{
    /// <summary>状态机运行所需的外部依赖与事件回调。</summary>
    public sealed class AgentRunContext
    {
        public ToolRegistry Tools { get; init; }
        public IReasoner Reasoner { get; init; }
        public AgentPolicy Policy { get; init; } = new();

        /// <summary>
        /// 0 表示不压缩。运行中会按「撞过的真实上限」往下调：<see cref="LearnedContextLimit"/> 学到更小的窗口后
        /// 本轮后续的压缩阈值立刻跟着收紧，不必等下一轮/下个会话。
        /// </summary>
        public int ContextLimit { get; set; }

        /// <summary>Single-task output token budget (reasoning+text+tool fragments); 0 means unlimited.</summary>
        public int OutputTokenBudget { get; init; }

        public Func<bool> ShouldStop { get; init; }
        public Action<string> OnDelta { get; init; }
        public Action<string> OnReasoning { get; init; }

        /// <summary>当前 UTC 时间（可注入假时钟供 StepHint 耗时触发等测试）；默认 DateTime.UtcNow。</summary>
        public Func<DateTime> UtcNow { get; init; } = static () => DateTime.UtcNow;

        /// <summary>流式整轮重发前调用：宿主丢弃已显示的半截正文/思考。</summary>
        public Action OnRestart { get; init; }
        public Action<AgentStepRecord> OnStep { get; init; }
        public Action<string, Dictionary<string, object>> OnToolStart { get; init; }

        /// <summary>
        /// 工具调用的前后挂钩（插件 <c>hooks</c> 贡献）。按顺序跑，并行批次里会被同时调用，
        /// 实现要自己保证线程安全；任何挂钩抛异常都当放行，不影响调用。
        /// </summary>
        public IReadOnlyList<IToolHook> Hooks { get; init; } = [];

        /// <summary>每次真正调用模型前回调：实际发送的消息与输入 token（上游 usage.prompt_tokens，不报时本地估算）。</summary>
        public Action<IReadOnlyList<LlmMessage>, int> OnRequest { get; init; }

        /// <summary>需要宿主确认时调用；返回 false 表示停止。为 null 时直接停止。</summary>
        public Func<string, bool> ConfirmContinue { get; init; }

        /// <summary>
        /// 运行中由宿主插入的消息（后台命令结果等）：每个 step 边界取一次，非空就追加给模型、本轮继续。
        /// 宿主据此把「后台回调」送进正在跑的轮次，而不是等这一轮收尾后另起一轮——那时结果往往已经过期。
        /// </summary>
        public Func<IReadOnlyList<LlmMessage>> Inbox { get; init; }

        /// <summary>OpenCode 免费模型的请求体字节上限（0 = 不启用）；由 <see cref="AgentLoop"/> 按 reasoner 注入。</summary>
        public int PromptByteLimit { get; set; }
    }
}
