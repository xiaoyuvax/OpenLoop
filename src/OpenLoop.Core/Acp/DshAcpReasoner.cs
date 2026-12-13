using OpenLoop.Core.Acp;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;

namespace OpenLoop.Core.Acp
{
    /// <summary>
    /// 把 dsh 的 ACP 会话当成一个模型来用：OpenLoop 把这次要说的话压成一条 prompt 交给 dsh，
    /// dsh 自己的 agent 负责调用模型、使用它的工具，结果按 <c>session/update</c> 回来。
    /// 所以流式粒度是「整段」（见 DESIGN-DUAL-PROCESS §13）；工具是 dsh 的，不是 OpenLoop 的。
    /// </summary>
    public sealed class DshAcpReasoner(DshAcpHost host, string model, string workspace)
        : IReasoner, IStreamingReasoner, INoticeObserver
    {
        /// <summary>退避等待时的状态通报（ReasonerWiring 自动接上）：没有它，429 等待对用户是完全静默的。</summary>
        public Action<string> OnNotice { get; set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
            => RunAsync(messages, null, null, ct);

        public Task<CompletionResult> StreamAsync(
            IReadOnlyList<LlmMessage> messages, Action<string> onDelta,
            CancellationToken ct = default, Action<string> onReasoning = null, Action onRestart = null)
            => RunAsync(messages, onDelta, onReasoning, ct, onRestart);

        /// <summary>
        /// dsh 自己的 agent 调模型，限流（429 / at capacity）与连接类错误都以 JSON-RPC error 回来：
        /// 退避重试到好，别让一次上游排队把整轮判失败；免费额度耗尽不重试（交给宿主走 ConnMan）。
        /// </summary>
        private async Task<CompletionResult> RunAsync(
            IReadOnlyList<LlmMessage> messages, Action<string> onDelta, Action<string> onReasoning,
            CancellationToken ct, Action onRestart = null)
        {
            await host.InitializeAsync(ct).ConfigureAwait(false);
            var policy = OpenLoop.Core.Store.FeatureCatalog.PolicyOf(workspace);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var result = await host.RunAsync(workspace, model, messages, onDelta, onReasoning, ct)
                        .ConfigureAwait(false);
                    // 重试过后终于拿到结果：别让「N 秒后重试」的倒计时粘在界面上
                    if (attempt > 0) OnNotice?.Invoke(null);
                    return result;
                }
                catch (InvalidOperationException ex) when (policy.ConnectRetry
                    && ServerNotice.LooksRateLimited(ex.Message)
                    && !ct.IsCancellationRequested)
                {
                    TimeSpan delay = RetryBackoff.Next(
                        attempt, policy.ConnectRetryBaseSeconds, policy.ConnectRetryMaxSeconds);
                    onRestart?.Invoke();
                    await CountDownAsync(delay, attempt + 1, ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>退避等待时每秒报一次剩余秒数（与 OpenCode / OpenAI 兼容两条通道同一套文案）。</summary>
        private async Task CountDownAsync(TimeSpan delay, int attempt, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + delay;
            while (true)
            {
                TimeSpan left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                OnNotice?.Invoke($"模型接口限流，{(int)Math.Ceiling(left.TotalSeconds)} 秒后重试（第 {attempt} 次）");
                await Task.Delay(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1), ct)
                    .ConfigureAwait(false);
            }
            // 倒计时归零后请求就要发了：别让「1 秒后重试」粘在界面上
            OnNotice?.Invoke("等待模型响应…");
        }
    }
}
