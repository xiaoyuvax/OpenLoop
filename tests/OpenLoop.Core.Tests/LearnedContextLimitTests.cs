using OpenLoop.Core.Agent;
using Xunit;

namespace OpenLoop.Core.Tests
{
    /// <summary>从错误文案学回来的真实窗口：只认「紧跟着上限数字」的句式，只降不升。</summary>
    public sealed class LearnedContextLimitTests
    {
        // 学到的东西会落盘：测试期间指到临时目录，别污染用户运行态。
        static LearnedContextLimitTests()
        {
            LearnedContextLimit.StoreDir = Path.Combine(Path.GetTempPath(), "openloop-learned-core-tests");
        }

        private static string NewModel() => "learned-" + Guid.NewGuid().ToString("N");

        [Theory]
        [InlineData("This model's maximum context length is 198000 tokens.", 198000)]
        [InlineData("maximum context window of 131072", 131072)]
        [InlineData("{\"error\":{\"message\":\"context length is 65536, but you requested 90000\"}}", 65536)]
        [InlineData("Requested 300000 tokens, maximum tokens allowed (262144)", 262144)]
        [InlineData("max input tokens limit: 128000", 128000)]
        [InlineData("prompt exceeds the model's maximum of 32768 tokens", 32768)]
        [InlineData("错误：上下文长度超出上限 64000", 64000)]
        [InlineData("上下文窗口 131072 已超出", 131072)]
        public void ReadsTheLimitOutOfTheErrorText(string message, int expected)
            => Assert.Equal(expected, LearnedContextLimit.Parse(message));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("rate limit exceeded, retry in 5 seconds")]
        [InlineData("request id 12345678 was rejected")]
        [InlineData("maximum context length is 12 tokens")]   // 小得不合理，不认
        public void IgnoresTextWithoutAUsableNumber(string message)
            => Assert.Equal(0, LearnedContextLimit.Parse(message));

        [Fact]
        public void SameModelUnderDifferentSpellingsSharesTheLearnedLimit()
        {
            string model = NewModel();
            Assert.Equal(0, LearnedContextLimit.Limit(model + "@AMD"));
            Assert.Equal(0, LearnedContextLimit.Limit("vendor/" + model));

            LearnedContextLimit.Learn("vendor/" + model + "@AMD", 200_000);

            Assert.Equal(200_000, LearnedContextLimit.Limit("vendor/" + model + "@AMD"));
            Assert.Equal(200_000, LearnedContextLimit.Limit(model + "@AMD"));
            Assert.Equal(200_000, LearnedContextLimit.Limit(model));
            Assert.Equal(0, LearnedContextLimit.Limit(model + "-other"));
        }

        [Fact]
        public void OnlyShrinks()
        {
            string model = NewModel();

            LearnedContextLimit.Learn(model, 200_000);
            Assert.Equal(200_000, LearnedContextLimit.Limit(model));

            LearnedContextLimit.Learn(model, 900_000);
            Assert.Equal(200_000, LearnedContextLimit.Limit(model));

            LearnedContextLimit.Learn(model, 100_000);
            Assert.Equal(100_000, LearnedContextLimit.Limit(model));
        }

        [Fact]
        public void IgnoresNonPositiveInput()
        {
            string model = NewModel();

            LearnedContextLimit.Learn(model, 0);
            LearnedContextLimit.Learn("", 100_000);

            Assert.Equal(0, LearnedContextLimit.Limit(model));
        }

        [Fact]
        public void SurvivesAProcessRestart()
        {
            string model = NewModel();
            LearnedContextLimit.Learn(model, 198_000);

            // 模拟重启：内存清空后从落盘文件重新加载
            string dir = LearnedContextLimit.StoreDir;
            LearnedContextLimit.StoreDir = dir;
            Assert.True(File.Exists(Path.Combine(dir, "context-learned.json")));
            Assert.Equal(198_000, LearnedContextLimit.Limit(model));
        }
    }
}
