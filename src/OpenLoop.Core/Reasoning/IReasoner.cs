using OpenLoop.Core.Messages;

namespace OpenLoop.Core.Reasoning
{
    /// <summary>
    /// 推理边界：给一串消息，返回下一轮模型输出。
    /// 直连模型与外部进程（把任务交给别的可执行程序）都实现这一个接口。
    /// </summary>
    public interface IReasoner
    {
        Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default);
    }

    /// <summary>一次补全的结果。成本为 null 表示该通道不报价。</summary>
    public sealed class CompletionResult
    {
        public string Content { get; init; }

        /// <summary>推理通道文本（上游的 reasoning / reasoning_content 增量合并）。
        /// 有的推理模型把思考都放在这里、正文为空，调用方可用它兜底。</summary>
        public string Reasoning { get; init; }

        public decimal? Cost { get; init; }
        public string FinishReason { get; init; }

        /// <summary>本次请求的输入 token 数（usage.prompt_tokens），未报价时为 null。</summary>
        public int? TokensIn { get; init; }

        /// <summary>本次请求的输出 token 数（usage.completion_tokens），未报价时为 null。</summary>
        public int? TokensOut { get; init; }

        /// <summary>本次调用在推理通道内产生的历史消息（原生工具调用/结果、中间正文），
        /// 按时间升序，由调用方追加在 Content 之前；下一轮模型才看得到。</summary>
        public IReadOnlyList<LlmMessage> ExtraMessages { get; init; }

        /// <summary>本次调用里是否有原生工具成功执行（供「谎报完成」护栏与空正文判断使用）。</summary>
        public bool NativeToolSucceeded { get; init; }

        /// <summary>推理通道自己压过上下文时给出的历史摘要（OpenCode 的 compaction 消息）。
        /// 非空表示它可以替换更早的历史，宿主不必再调模型写摘要；null 表示本轮没压过。</summary>
        public string Compaction { get; init; }

        /// <summary>本次调用是宿主侧收住的（用户停止、原生工具被拒/取消），不是模型自己没说话：
        /// 空正文时不要再按「模型空回复」追问，否则打断会被当成一次模型失败。</summary>
        public bool Interrupted { get; init; }
    }

    /// <summary>模型在推理通道里绕过宿主直接执行的一次工具调用（名字、入参原文、状态与结果）。</summary>
    public sealed record NativeToolCall(string Tool, string Input, bool Ok, string Output, string Status, long DurationMs = 0);

    /// <summary>推理通道里观察到的原生工具调用（实时回调；被拒绝的调用也会上报）。</summary>
    public interface INativeToolObserver
    {
        Action<NativeToolCall> OnNativeTool { get; set; }
    }

    /// <summary>推理通道的即时状态通报（例如「等待审批：shell …」），null 表示清除。</summary>
    public interface INoticeObserver
    {
        Action<string> OnNotice { get; set; }
    }

    /// <summary>
    /// 通道能报出「当前模型 id」时实现它：上下文超限的错误文案学回来的真实窗口要按模型记账。
    /// 报不出（外部进程通道等）就不实现，学习逻辑自动跳过。
    /// </summary>
    public interface IModelIdentified
    {
        string ModelId { get; }
    }

    /// <summary>可选的流式通道：每来一段就回调，返回最终完整结果。</summary>
    public interface IStreamingReasoner
    {
        /// <param name="onDelta">正文增量。</param>
        /// <param name="onReasoning">推理通道增量（上游不提供推理时永远不回调）。</param>
        /// <param name="onRestart">整轮重发前的回调：宿主应丢弃已显示的半截输出，避免重发后正文重复。</param>
        Task<CompletionResult> StreamAsync(
            IReadOnlyList<LlmMessage> messages, Action<string> onDelta,
            CancellationToken ct = default, Action<string> onReasoning = null, Action onRestart = null);
    }
}
