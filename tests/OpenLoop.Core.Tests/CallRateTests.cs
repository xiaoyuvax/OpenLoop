using System.Diagnostics;
using OpenLoop.Core.Reasoning;
using Xunit;

namespace OpenLoop.Core.Tests
{
    /// <summary>调用频率记录：建议值算法、错误文案往返、限流等待。</summary>
    public sealed class CallRateTests
    {
        [Fact]
        public void SuggestIsZeroWithoutThrottleRecord()
        {
            CallRate.Reset("rate-a");
            CallRate.Record("rate-a");
            Assert.Equal(0, CallRate.Suggest("rate-a"));
        }

        [Fact]
        public void SuggestTakesEightyPercentOfUsableCalls()
        {
            CallRate.Reset("rate-b");
            for (int i = 0; i < 11; i++) CallRate.Record("rate-b");
            CallRate.NoteThrottled("rate-b");
            // 11 次里被拒 1 次 → 可用 10 次 → 打八折 = 8
            Assert.Equal(8, CallRate.Suggest("rate-b"));
            Assert.Equal(11, CallRate.Count("rate-b"));
        }

        [Fact]
        public void SuggestNeverDropsBelowOne()
        {
            CallRate.Reset("rate-c");
            CallRate.Record("rate-c");
            CallRate.NoteThrottled("rate-c");
            // 只有被拒的那一次：算不出可用频率，不给建议（0）
            Assert.Equal(0, CallRate.Suggest("rate-c"));

            // 被拒前发出过两次：可用 1 次，打八折不足 1，按最少 1 给
            CallRate.Reset("rate-c");
            CallRate.Record("rate-c");
            CallRate.Record("rate-c");
            CallRate.NoteThrottled("rate-c");
            Assert.Equal(1, CallRate.Suggest("rate-c"));
        }

        [Fact]
        public void SuggestionRoundTripsThroughErrorText()
        {
            string hint = CallRate.SuggestionText(37);
            string text = "模型接口返回 429 Too Many Requests：（" + hint + "）";
            Assert.Equal(37, CallRate.ReadSuggestion(text));
            Assert.Equal(0, CallRate.ReadSuggestion("模型接口返回 500 服务错误"));
            Assert.Equal(0, CallRate.ReadSuggestion(CallRate.SuggestionText(0)));
        }

        [Fact]
        public void ResetClearsBothRecords()
        {
            CallRate.Reset("rate-d");
            CallRate.Record("rate-d");
            CallRate.NoteThrottled("rate-d");
            CallRate.Reset("rate-d");
            Assert.Equal(0, CallRate.Count("rate-d"));
            Assert.Equal(0, CallRate.Suggest("rate-d"));
        }

        [Fact]
        public async Task ThrottleReturnsWaitedTimeForHostNotice()
        {
            // 宿主据此判断「限流真的拦下了请求」要不要弹通知：没等 = 0，等过 = 正数
            CallRate.Reset("rate-g");
            CallRate.Record("rate-g");
            Assert.Equal(TimeSpan.Zero, await CallRate.ThrottleAsync("rate-g", 10));

            // 不限流时永远不通报（0 = 不限制）
            Assert.Equal(TimeSpan.Zero, await CallRate.ThrottleAsync("rate-g", 0));
        }

        [Fact]
        public async Task ThrottleDoesNotWaitWhenUnlimited()
        {
            CallRate.Reset("rate-e");
            for (int i = 0; i < 5; i++) CallRate.Record("rate-e");

            var watch = Stopwatch.StartNew();
            await CallRate.ThrottleAsync("rate-e", 0);
            watch.Stop();
            Assert.True(watch.ElapsedMilliseconds < 200, $"不限流时不该等待（实际 {watch.ElapsedMilliseconds}ms）");
        }

        [Fact]
        public async Task ThrottleReturnsImmediatelyWhenUnderLimit()
        {
            CallRate.Reset("rate-f");
            CallRate.Record("rate-f");

            var watch = Stopwatch.StartNew();
            await CallRate.ThrottleAsync("rate-f", 10);
            watch.Stop();
            Assert.True(watch.ElapsedMilliseconds < 200, $"窗口没打满时不该等待（实际 {watch.ElapsedMilliseconds}ms）");
        }
    }
}
