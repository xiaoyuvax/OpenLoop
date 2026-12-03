using System.Diagnostics;
using OpenLoop.Core.Reasoning;
using Xunit;

namespace OpenLoop.Core.Tests
{
    /// <summary>调用频率记录：限流等待与计数（频率只由用户手动配置，不做建议）。</summary>
    /// <remarks>
    /// CallRate 的共享计数目录是进程级静态（SharedDir）：每个用例构造时换到独立临时目录，互不污染；
    /// 类内用例由 xUnit 串行执行，不会互相换掉目录。共享文件分支（TryAdmit/TrySharedRecord）在
    /// Windows 上默认启用，各用例天然覆盖（见 ThrottleStopsAdmittingOnceTheWindowIsFull）。
    /// </remarks>
    public sealed class CallRateTests : IDisposable
    {
        private readonly string _dir;

        public CallRateTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "callrate-tests", Guid.NewGuid().ToString("N"));
            CallRate.SharedDir = _dir;
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void ResetClearsRecord()
        {
            CallRate.Reset("rate-d");
            CallRate.Record("rate-d");
            CallRate.Reset("rate-d");
            Assert.Equal(0, CallRate.Count("rate-d"));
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

        [Fact]
        public async Task ThrottleRecordsTheCallItAdmits()
        {
            // 放行即登记：同进程并发会话不会都看到「还没满」而一起越过阈值
            CallRate.Reset("rate-atomic");
            Assert.Equal(TimeSpan.Zero, await CallRate.ThrottleAsync("rate-atomic", 10));
            Assert.Equal(1, CallRate.Count("rate-atomic"));
            await CallRate.ThrottleAsync("rate-atomic", 10);
            Assert.Equal(2, CallRate.Count("rate-atomic"));
            CallRate.Reset("rate-atomic");
        }

        [Fact]
        public async Task ThrottleStopsAdmittingOnceTheWindowIsFull()
        {
            // 窗口打满后必须真的等：不跳过就一直挂着（跨进程共享存储也是同一条判定）
            CallRate.Reset("rate-full");
            Assert.Equal(TimeSpan.Zero, await CallRate.ThrottleAsync("rate-full", 2));
            Assert.Equal(TimeSpan.Zero, await CallRate.ThrottleAsync("rate-full", 2));

            // Windows 上计数走共享文件（进程间同配额）：放行两次后 SharedDir 下应有该模型的计数文件
            Assert.True(File.Exists(SharedFile("rate-full")), "共享计数文件应写在 CallRate.SharedDir 下");

            var task = CallRate.ThrottleAsync("rate-full", 2);
            var spin = Stopwatch.StartNew();
            while (!CallRate.IsWaiting("rate-full") && spin.ElapsedMilliseconds < 3000) await Task.Delay(10);
            Assert.True(CallRate.IsWaiting("rate-full"), "打满窗口后应进入等待");

            CallRate.Skip("rate-full", TimeSpan.FromSeconds(10));
            await task;
            Assert.False(CallRate.IsWaiting("rate-full"));
            CallRate.Reset("rate-full");
        }

        [Fact]
        public void RemainingCountsDownFromLimit()
        {
            CallRate.Reset("rate-r");
            for (int i = 0; i < 5; i++) CallRate.Record("rate-r");
            Assert.Equal(25, CallRate.Remaining("rate-r", 30));
            Assert.Equal(0, CallRate.Remaining("rate-r", 0));
        }

        [Fact]
        public async Task SkipBypassesThrottleUntilItExpires()
        {
            CallRate.Reset("rate-s");
            for (int i = 0; i < 30; i++) CallRate.Record("rate-s");
            CallRate.Skip("rate-s", TimeSpan.FromMinutes(5));

            var watch = Stopwatch.StartNew();
            Assert.Equal(TimeSpan.Zero, await CallRate.ThrottleAsync("rate-s", 30));
            watch.Stop();
            Assert.True(watch.ElapsedMilliseconds < 200, $"跳过限流时不该等待（实际 {watch.ElapsedMilliseconds}ms）");
            Assert.True(CallRate.SkipRemaining("rate-s") > TimeSpan.FromMinutes(4));

            CallRate.Reset("rate-s");
            Assert.Equal(TimeSpan.Zero, CallRate.SkipRemaining("rate-s"));
        }

        [Fact]
        public async Task SkipReleasesAWaitingThrottleImmediately()
        {
            CallRate.Reset("rate-w");
            for (int i = 0; i < 30; i++) CallRate.Record("rate-w");

            var task = CallRate.ThrottleAsync("rate-w", 30);
            var spin = Stopwatch.StartNew();
            while (!CallRate.IsWaiting("rate-w") && spin.ElapsedMilliseconds < 1000) await Task.Delay(10);
            Assert.True(CallRate.IsWaiting("rate-w"), "打满窗口后应进入等待");

            CallRate.Skip("rate-w", TimeSpan.FromSeconds(30));
            await task;
            Assert.False(CallRate.IsWaiting("rate-w"));
            CallRate.Reset("rate-w");
        }

        /// <summary>与 CallRate.Hex 同口径的共享计数文件名（断言共享分支确实走了 SharedDir）。</summary>
        private static string SharedFile(string key)
            => Path.Combine(CallRate.SharedDir,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(key.ToLowerInvariant())), 0, 8) + ".json");
    }
}
