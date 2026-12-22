using ChatFlow;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 冷历史退出冷加载时的折叠状态落定（用户反馈：输入新文本继续会话，旧轮次折叠头全部自动弹开）。
    /// </summary>
    public class ColdLoadLeaveTests
    {
        [Fact]
        public void Leaving_cold_load_pins_old_turns_collapsed()
        {
            var untouched = new ChatTurn { ColdLoad = true, TimelineText = "Grep(a) · 1s" };
            var touched = new ChatTurn { ColdLoad = true, ThinkingExpanded = true, TimelineText = "Grep(a) · 1s" };
            var collapsed = new ChatTurn { ColdLoad = true, ThinkingExpanded = false, TimelineText = "Grep(a) · 1s" };

            ChatViewBase.LeaveColdLoad([untouched, touched, collapsed]);

            Assert.False(untouched.ColdLoad);
            Assert.Equal(false, untouched.ThinkingExpanded);   // 未交互过的旧轮次落定为收起，不再按时间线兜底展开
            Assert.False(touched.ColdLoad);
            Assert.Equal(true, touched.ThinkingExpanded);      // 用户点开过的保持展开
            Assert.False(collapsed.ColdLoad);
            Assert.Equal(false, collapsed.ThinkingExpanded);
        }
    }
}
