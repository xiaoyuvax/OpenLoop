using OpenLoop.Service.Web;
using Xunit;

namespace OpenLoop.Service.Tests
{
    public class PuppetBoardTests
    {
        [Fact]
        public void Card_parses_identity_title_state_and_conclusion()
        {
            string text = "角色：Worker · 工作区：D:\\w · 模型：model-x"
                + "\n标题：修广播"
                + "\n开始：2026-12-21 10:00:00 · 发送：2026-12-21 10:05:00 · 状态：idle"
                + "\n结论：已修复并测试通过"
                + "\n当前：正在看日志";

            var card = PuppetBoard.ParseCard(text);

            Assert.Equal("Worker", card.Role);
            Assert.Equal("D:\\w", card.Workspace);
            Assert.Equal("修广播", card.Title);
            Assert.Equal("idle", card.State);
            Assert.Equal("已修复并测试通过", card.Conclusion);
            Assert.Equal("正在看日志", card.Current);
            Assert.Equal(new DateTime(2026, 12, 21, 10, 0, 0), card.StartedAt);
            Assert.Equal(new DateTime(2026, 12, 21, 10, 5, 0), card.SentAt);
        }

        [Fact]
        public void Ended_notice_is_recognized_only_for_agent_notices()
        {
            Assert.True(PuppetBoard.IsEndedNotice(new PuppetMessage
            {
                AgentId = "A-one", Text = "会话已结束\n角色：Worker · 工作区：D:\\w"
            }));
            Assert.False(PuppetBoard.IsEndedNotice(new PuppetMessage
            {
                AgentId = "A-one", Text = "角色：Worker · 工作区：D:\\w", Status = true
            }));
            Assert.False(PuppetBoard.IsEndedNotice(new PuppetMessage
            {
                AgentId = PuppetBoard.UserId, Text = "会话已结束"
            }));
        }
    }
}
