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
        [InlineData("Daily usage limit exceeded: at most 5 pts per day", true)]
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

        /// <summary>
        /// 「继续」护栏只针对没有自愈链路的额度失败：免费额度耗尽（provider.free-limit）的恢复动作
        /// 就是换节点后再发一条「继续」，拦住等于掐断自愈（用户反馈 2026-12-06）。
        /// </summary>
        [Fact]
        public void Free_limit_continue_is_never_blocked_even_with_long_window()
        {
            string[] turns =
            [
                "执行失败：provider.free-limit：Free usage limit reached.（HTTP 429）（上游建议 17 小时后重试）",
                "执行失败：provider.free-limit：Free usage limit reached.（HTTP 429）（上游建议 17.3 小时后重试）",
                "执行失败：provider.free-limit：Free usage limit reached.（HTTP 429）（上游建议 16.5 小时后重试）",
                "执行失败：provider.free-limit：Free usage limit reached.（HTTP 429）（上游建议 16 小时后重试）"
            ];

            Assert.False(ServerNotice.FailureGate.ShouldBlockContinueFromHistory(turns));
        }

        [Fact]
        public void Other_quota_failures_with_long_window_still_block_after_threshold()
        {
            string[] turns =
            [
                "执行失败：HTTP 402 Payment Required（上游建议 5 小时后重试）",
                "执行失败：余额不足（上游建议 5 小时后重试）",
                "执行失败：HTTP 402 Payment Required（上游建议 5 小时后重试）"
            ];

            Assert.True(ServerNotice.FailureGate.ShouldBlockContinueFromHistory(turns));
            Assert.False(ServerNotice.FailureGate.ShouldBlockContinueFromHistory(turns.Take(2)));
        }

        [Fact]
        public void Short_quota_window_never_blocks_continue()
        {
            string[] turns =
            [
                "执行失败：HTTP 429 Too Many Requests（上游建议 30 秒后重试）",
                "执行失败：HTTP 429 Too Many Requests（上游建议 30 秒后重试）",
                "执行失败：HTTP 429 Too Many Requests（上游建议 30 秒后重试）"
            ];

            Assert.False(ServerNotice.FailureGate.ShouldBlockContinueFromHistory(turns));
        }

        [Fact]
        public void Long_window_failure_records_without_throwing()
        {
            string id = "S-retry-hint-" + Guid.NewGuid().ToString("N")[..6];
            string text = "执行失败：provider.free-limit：Free usage limit reached.（HTTP 429）（上游建议 1.2 小时后重试）";

            Assert.False(ServerNotice.FailureGate.RecordFailure(id, "m", text));
            Assert.False(ServerNotice.FailureGate.RecordFailure(id, "m", text));
            Assert.True(ServerNotice.FailureGate.RecordFailure(id, "m", text));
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

        /// <summary>
        /// 停止轮的正文口径：护栏收尾的说明带着原因与已执行步骤，不能被换成「（已停止）」——
        /// 2026-12-09 实测上游网关连续 8 次连接失败后，用户只看到一条「无用户干预、无报错地停了」。
        /// </summary>
        [Fact]
        public void Guard_stop_answer_survives_the_stopped_turn()
        {
            string answer = ServerNotice.GuardStopped + "上游网关连续返回流式错误，重发后仍未恢复（网关连续 8 次连接失败…）。";

            Assert.Equal(answer, ServerNotice.StoppedAnswer(answer, streamed: null, superseded: false));
            // 软打断（「立即」插队）也不该把它吞成空正文
            Assert.Equal(answer, ServerNotice.StoppedAnswer(answer, streamed: null, superseded: true));
        }

        /// <summary>纯状态提示仍然保留已经流出来的正文；两者都没有才补一句「（已停止）」，被顶替的轮次留空。</summary>
        [Theory]
        [InlineData("", "已跑一半的正文", false, "已跑一半的正文")]
        [InlineData(ServerNotice.Stopped, "已跑一半的正文", false, "已跑一半的正文")]
        [InlineData("", "", false, ServerNotice.Stopped)]
        [InlineData("", "", true, "")]
        [InlineData(null, null, false, ServerNotice.Stopped)]
        [InlineData("模型自己的收尾正文", "", false, "模型自己的收尾正文")]
        public void Stopped_answer_keeps_streamed_text_and_falls_back_to_a_notice(
            string finalAnswer, string streamed, bool superseded, string expected)
            => Assert.Equal(expected, ServerNotice.StoppedAnswer(finalAnswer, streamed, superseded));
    }
}
