using OpenLoop.Core.OpenCode;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public sealed class OpenCodeStallBudgetTests
    {
        private static string NewModel() => "opencode/stall-" + Guid.NewGuid().ToString("N");

        [Fact]
        public void LearningKeepsTheMeasuredLimitAndTightensTheIdleWindow()
        {
            string model = NewModel();
            Assert.Equal(0, OpenCodeStallBudget.Limit(model));
            Assert.Equal(0, OpenCodeStallBudget.IdleSeconds(model));

            // 实测上限就是上限：学 95% 留 5% 余量，不能压到压缩线以下
            // （0.95 > AgentPolicy.CompressAt 的 0.8：宿主先压，不必去取上游摘要）
            OpenCodeStallBudget.Learn(model, 400_000);
            Assert.Equal(380_000, OpenCodeStallBudget.Limit(model));
            Assert.True(OpenCodeStallBudget.LearnedRatio > new OpenLoop.Core.Agent.AgentPolicy().CompressAt);
            Assert.Equal(OpenCodeStallBudget.StallIdleSeconds, OpenCodeStallBudget.IdleSeconds(model));

            // 只降不升：更大的实测值不覆盖已知上限
            OpenCodeStallBudget.Learn(model, 500_000);
            Assert.Equal(380_000, OpenCodeStallBudget.Limit(model));
        }

        [Fact]
        public void SmallPromptsOnlyTightenTheIdleWindow()
        {
            string model = NewModel();

            OpenCodeStallBudget.Learn(model, 10_000);

            Assert.Equal(0, OpenCodeStallBudget.Limit(model));
            Assert.Equal(OpenCodeStallBudget.StallIdleSeconds, OpenCodeStallBudget.IdleSeconds(model));
        }
    }
}
