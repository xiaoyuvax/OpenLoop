using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class AgentContextTests
    {
        [Fact]
        public void EstimatesCjkAndAsciiAtSameScale()
        {
            Assert.Equal(2, AgentContext.EstimateTokens("汉字"));
            Assert.Equal(2, AgentContext.EstimateTokens("abcdefgh"));
            Assert.Equal(0, AgentContext.EstimateTokens(""));
        }

        [Fact]
        public void SummaryOf_StripsTheRecognisedPrefixes()
        {
            Assert.Equal("摘要一", AgentContext.SummaryOf(
                [new("system", "sys"), new("user", AgentContext.SummaryPrefix + "摘要一")]));
            Assert.Equal("摘要二", AgentContext.SummaryOf(
                [new("user", AgentContext.CompactionPrefix + "摘要二")]));
            // 确定性丢弃中间段（没有摘要）与空列表都返回空：界面只显示压缩前后的占用
            Assert.Equal("", AgentContext.SummaryOf([new("user", AgentContext.OmittedPrefix + "略")]));
            Assert.Equal("", AgentContext.SummaryOf(null));
        }

        [Fact]
        public void SplitKeepsSystemAndRecentMessages()
        {
            var messages = new List<LlmMessage>
            {
                new("system", "sys"),
                new("user", "a"),
                new("assistant", "tool-call: {}"),
                new("user", "tool-result: {}"),
                new("assistant", "tool-call: {}"),
                new("user", "tool-result: {}"),
            };

            var (head, middle, tail) = AgentContext.SplitForCompression(messages, 1);

            Assert.Single(head);
            Assert.Equal("system", head[0].Role);
            Assert.True(middle.Count > 0);
            Assert.False(AgentContext.IsToolResult(tail[0]));
            Assert.Contains("tool-result", tail[^1].Content);
        }

        [Fact]
        public void SplitDoesNothingWhenFewMessages()
        {
            var messages = new List<LlmMessage> { new("system", "s"), new("user", "a") };

            var (head, middle, tail) = AgentContext.SplitForCompression(messages, 6);

            Assert.Single(head);
            Assert.Empty(middle);
            Assert.Single(tail);
        }

        [Fact]
        public void SplitCapsTheTailByTokensNotJustMessageCount()
        {
            // 各 ~400 token 的长消息：按条数会留满 6 条，压缩就再也降不下去
            var messages = Enumerable.Range(0, 10)
                .Select(_ => new LlmMessage("user", new string('話', 400)))
                .ToList();

            var (_, middle, tail) = AgentContext.SplitForCompression(messages, 6, 600);
            Assert.Single(tail);
            Assert.Equal(9, middle.Count);

            var (_, _, looseTail) = AgentContext.SplitForCompression(messages, 6);
            Assert.Equal(6, looseTail.Count);
        }

        [Fact]
        public void SplitKeepsToolCallResultPairsAsAtomicBudgetUnits()
        {
            // 巨型 tool-result 配对必须整体计入预算：预算回溯与配对对齐在同一趟里完成，
            // 不允许「先回退到预算内、再把配对整体拉回窗口」——那会把 33k 尾巴原样留下、每轮空转打摘要。
            var messages = new List<LlmMessage>
            {
                new("system", "sys"),
                new("user", "old-a"),
                new("assistant", "tool-call: {\"tool\":\"old\"}"),
                new("user", "tool-result: " + new string('話', 300)), // ~300 token
                new("assistant", "tool-call: {\"tool\":\"recent\"}"),
                new("user", "tool-result: " + new string('話', 600)), // ~600 token，预算 500 时整对超支
            };

            var (head, middle, tail) = AgentContext.SplitForCompression(messages, 4, 500);

            Assert.Single(head);
            // 尾部起点在配对头部（tool-call），不是孤立的 tool-result
            Assert.StartsWith("tool-call:", tail[0].Content, StringComparison.Ordinal);
            Assert.Equal(2, tail.Count);
            Assert.Contains(middle, m => AgentContext.IsToolResult(m));
            // 尾部估算：超预算的最后一个单元可以略超，但整段不得接近全量（33k 尾巴不允许原样留下）
            int tailTokens = AgentContext.EstimateTokens(tail);
            Assert.True(tailTokens <= 500 + AgentContext.EstimateTokens(messages[^1].Content) + 4,
                $"tail tokens {tailTokens} 应 ≤ 预算 + 最后单元");
        }

        [Fact]
        public void SplitAlwaysKeepsOneMessageEvenIfItBlowsTheBudget()
        {
            var messages = Enumerable.Range(0, 7)
                .Select(_ => new LlmMessage("user", "a"))
                .Append(new LlmMessage("assistant", new string('話', 900)))
                .ToList();

            var (_, middle, tail) = AgentContext.SplitForCompression(messages, 6, 100);

            Assert.Single(tail);
            Assert.Equal(7, middle.Count);
        }

        [Fact]
        public void SplitBacksOffOversizedTailBackIntoMiddle()
        {
            // 实测场景：最近几条是巨型 tool-result（如轮 14 压缩后仍留 33k 尾巴），
            // 只按条数回溯会全部装进尾部，窗口被占满、压缩再也降不下去、每轮空转打摘要。
            // 预算超支时把尾部前面超出的部分放回 middle，让压缩真能把尾巴降下来。
            var messages = new List<LlmMessage>
            {
                new("user", "old-a"),
                new("assistant", "tool-call: {\"tool\":\"old\"}"),
                new("user", "tool-result: " + new string('話', 600)), // ~600 token
                new("assistant", "tool-call: {\"tool\":\"recent\"}"),
                new("user", "tool-result: " + new string('話', 600)), // ~600 token，预算 500 时超支
            };

            var (_, middle, tail) = AgentContext.SplitForCompression(messages, 4, 500);

            // 超预算的那条放回 middle；尾部至少留 1 条
            Assert.Contains(tail, m => AgentContext.IsToolResult(m));
            Assert.Contains(middle, m => AgentContext.IsToolResult(m));
            Assert.Equal(2, tail.Count); // 最后一次配对 (call+result) 留下
        }

        [Theory]
        [InlineData("模型接口返回 400：This model's maximum context length is 131072 tokens")]
        [InlineData("provider.context_length_exceeded：Input is too long for requested model")]
        [InlineData("the request exceeds the available context size")]
        [InlineData("The input token count (1048577) exceeds the maximum number of tokens allowed (1048576)")]
        [InlineData("400：上下文长度超过模型上限")]
        public void DetectsContextOverflowErrors(string message)
            => Assert.True(AgentContext.IsContextOverflow(message));

        [Theory]
        [InlineData("模型接口返回 429 Too Many Requests：rate limit exceeded")]
        [InlineData("模型接口返回 401 Unauthorized：invalid api key")]
        [InlineData("insufficient quota")]
        [InlineData("The max_tokens parameter is invalid")]
        [InlineData("")]
        public void IgnoresNonOverflowErrors(string message)
            => Assert.False(AgentContext.IsContextOverflow(message));
    }
}
