using OpenLoop.Core.Messages;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class ServerNoticeTests
    {
        [Theory]
        [InlineData("执行失败：provider.free-limit：Free usage limit reached.", true)]
        [InlineData("执行失败：HTTP 429 Too Many Requests", true)]
        [InlineData("执行失败：HTTP 402 Payment Required", true)]
        [InlineData("执行失败：余额不足", true)]
        [InlineData("执行失败：This request requires more credits", true)]
        [InlineData("429 是 Too Many Requests 的状态码", false)]
        [InlineData("执行失败：provider.context_length_exceeded：Input is too long", false)]
        [InlineData("执行失败：connection refused", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Quota_failure_needs_failed_prefix_and_quota_signal(string text, bool expected)
            => Assert.Equal(expected, ServerNotice.IsQuotaFailure(text));

        [Theory]
        [InlineData("模型接口返回 429 Too Many Requests：Model 'X' is at capacity", true)]
        [InlineData("rate_limit_error：model_concurrency_rate_limit_exceeded", true)]
        [InlineData("429", true)]
        [InlineData("provider is overloaded", true)]
        // 免费额度耗尽不算瞬时限流：要交给 ConnMan 换节点
        [InlineData("429 provider.free-limit：Free usage limit reached", false)]
        [InlineData("Free usage limit reached", false)]
        [InlineData("上下文 42900 tokens 超出窗口", false)]
        [InlineData("OpenCode 返回 400：bad request", false)]
        [InlineData("", false)]
        public void Rate_limit_signals_exclude_free_limit(string text, bool expected)
            => Assert.Equal(expected, ServerNotice.LooksRateLimited(text));

        [Theory]
        [InlineData("provider.free-limit", true)]
        [InlineData("Free usage limit reached", true)]
        [InlineData("免费额度已用尽", true)]
        [InlineData("429 Too Many Requests", false)]
        [InlineData("", false)]
        public void Free_limit_needs_its_own_signal(string text, bool expected)
            => Assert.Equal(expected, ServerNotice.IsFreeLimit(text));
    }
}
