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

        [Theory]
        [InlineData("模型接口返回 400 Bad Request：Model DeepSeek-V4-Flash does not support image input. Remove the image content or use a vision-capable model.", true)]
        [InlineData("does not support image input", true)]
        [InlineData("不支持图片输入", true)]
        [InlineData("模型接口返回 400 Bad Request：invalid parameter", false)]
        [InlineData("HTTP 429 Too Many Requests", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Image_unsupported_is_detected_from_text(string text, bool expected)
            => Assert.Equal(expected, ServerNotice.LooksImageUnsupported(text));

        [Theory]
        [InlineData(21.7 * 3600, "（上游建议 21.7 小时后重试）")]
        [InlineData(2 * 86400, "（上游建议 2 天后重试）")]
        [InlineData(300, "（上游建议 5 分钟后重试）")]
        [InlineData(4.5, "（上游建议 5 秒后重试）")]
        public void Retry_hint_is_written_in_one_format(double seconds, string expected)
            => Assert.Equal(expected, ServerNotice.RetryHint(TimeSpan.FromSeconds(seconds)));

        [Fact]
        public void Retry_hint_is_empty_for_non_positive_wait()
            => Assert.Equal("", ServerNotice.RetryHint(TimeSpan.Zero));

        [Theory]
        [InlineData("执行失败：provider.free-limit：Free usage limit reached.（上游建议 21.7 小时后重试）", 78120)]
        [InlineData("执行失败：HTTP 429（上游建议 5 分钟后重试）", 300)]
        [InlineData("执行失败：HTTP 429（上游建议 5 秒后重试）", 5)]
        [InlineData("执行失败：provider.free-limit：Free usage limit reached.", -1)]
        [InlineData("执行失败：connection refused", -1)]
        [InlineData("", -1)]
        [InlineData(null, -1)]
        public void Retry_hint_round_trips_from_failure_text(string text, double expectedSeconds)
        {
            bool parsed = ServerNotice.TryParseRetryHint(text, out TimeSpan wait);

            Assert.Equal(expectedSeconds > 0, parsed);
            if (parsed) Assert.Equal(expectedSeconds, wait.TotalSeconds, 0);
        }

        /// <summary>写出去再读回来必须一致：宿主靠这一对判「该等」还是「该停」。</summary>
        [Theory]
        [InlineData(60)]
        [InlineData(3600)]
        [InlineData(78120)]
        public void Retry_hint_survives_format_and_parse(double seconds)
        {
            string hint = ServerNotice.RetryHint(TimeSpan.FromSeconds(seconds));

            Assert.True(ServerNotice.TryParseRetryHint("执行失败：x" + hint, out TimeSpan wait));
            Assert.Equal(seconds, wait.TotalSeconds, 0);
        }
    }
}
