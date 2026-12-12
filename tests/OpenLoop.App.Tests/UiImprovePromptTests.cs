using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 「改进此页」落进会话的宿主提示：名称不能留空——LoopView.Title 在 I 自动总结前为空，
    /// 曾经直接拼成「- 名称：」空行（会话「改进 23:09」），造成目标元素没有名称。
    /// </summary>
    public class UiImprovePromptTests
    {
        [Fact]
        public void Empty_name_falls_back_in_both_headline_and_field()
        {
            string prompt = MainForm.UiImprovePrompt("Loop 页", "", "Loop 会话", "LoopView → I-x", "目标面板（左栏）");

            Assert.Contains("改进此页（新会话）", prompt);
            Assert.Contains("- 名称：新会话", prompt);
            Assert.DoesNotContain("- 名称：\n", prompt);
        }

        [Fact]
        public void Whitespace_name_falls_back()
        {
            string prompt = MainForm.UiImprovePrompt("Loop 页", "   ", "Loop 会话", "LoopView → I-x", "");

            Assert.Contains("- 名称：新会话", prompt);
        }

        [Fact]
        public void Nonempty_name_is_used_as_is()
        {
            string prompt = MainForm.UiImprovePrompt("页", "OpenLoop · 改进 23:09", "主窗体", "MainForm → Tabs[1]", "");

            Assert.Contains("改进此页（OpenLoop · 改进 23:09）", prompt);
            Assert.Contains("- 名称：OpenLoop · 改进 23:09", prompt);
        }
    }
}
