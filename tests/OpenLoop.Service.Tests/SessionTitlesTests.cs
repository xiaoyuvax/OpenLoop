using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 自动总结标题的输入挑选与兜底：单轮宿主提示会话（/complain 的用户反馈、账本派单）
    /// 过去被「只取普通轮」筛成空输入，标题永远停在「反馈 15:19」。
    /// </summary>
    public class SessionTitlesTests
    {
        [Fact]
        public void Notice_only_session_still_has_dialog_to_summarize()
        {
            var turns = SessionTitles.Dialog([("用户反馈：TCF 提示栏加关闭按钮", "", true)]);

            var turn = Assert.Single(turns);
            Assert.Contains("TCF", turn.User);
        }

        [Fact]
        public void Real_turns_win_over_host_notices()
        {
            var turns = SessionTitles.Dialog(
            [
                ("宿主提示：环境缺口", "", true),
                ("把导出按钮挪到右上角", "改好了", false)
            ]);

            var turn = Assert.Single(turns);
            Assert.Equal("把导出按钮挪到右上角", turn.User);
        }

        [Fact]
        public void Fallback_drops_the_leading_tag_and_keeps_one_line()
        {
            string title = SessionTitles.Fallback(
                [("[用户反馈] 对 Loop 表现不满：标题自动总结失效，检查原因\r\n第二行不要", "")]);

            Assert.Equal("对 Loop 表现不满：标题自动总结失效", title);
            Assert.True(title.Length <= SessionTitles.MaxLength);
        }

        [Fact]
        public void Fallback_cuts_on_a_clause_boundary_not_mid_token()
        {
            string title = SessionTitles.Fallback(
                [("用户在「问题账本」里选择了这些源码类 findings，逐条处理（一条一个对象）", "")]);

            Assert.DoesNotContain("find", title);
            Assert.True(title.Length <= SessionTitles.MaxLength);
            Assert.EndsWith("源码类", title);
        }

        [Fact]
        public void Status_words_are_not_titles()
        {
            Assert.False(SessionTitles.Usable("持续进行中"));
            Assert.False(SessionTitles.Usable("无法继续处理"));
            Assert.False(SessionTitles.Usable(""));
            Assert.True(SessionTitles.Usable("TCF提示栏加关闭按钮"));
        }

        [Fact]
        public void Protocol_lines_are_not_titles()
        {
            Assert.Equal("", SessionTitles.Clean("{\"tool\":\"Shell\",\"args\":{}}"));
            Assert.Equal("", SessionTitles.Clean("tool-call: {\"tool\":\"Shell\"}"));
            Assert.Equal("修复标题失效", SessionTitles.Clean("```\n修复标题失效"));
        }

        [Fact]
        public void Placeholder_titles_are_recognised_but_real_ones_are_not()
        {
            Assert.True(SessionTitles.IsPlaceholder("反馈 15:19"));
            Assert.True(SessionTitles.IsPlaceholder("处理源码 findings 09:46"));
            Assert.False(SessionTitles.IsPlaceholder("会话标题自动总结失效"));
            Assert.False(SessionTitles.IsPlaceholder(""));
        }

        [Fact]
        public void Status_word_titles_count_as_missing()
        {
            // 旧提示词生成过这种：看着有标题，其实认不出是哪个会话 —— 打开时要重新生成
            Assert.True(SessionTitles.NeedsTitle("持续进行中"));
            Assert.True(SessionTitles.NeedsTitle("无法继续处理"));
            Assert.True(SessionTitles.NeedsTitle("反馈 15:19"));
            Assert.True(SessionTitles.NeedsTitle(""));
            Assert.False(SessionTitles.NeedsTitle("会话标题自动总结失效"));
        }
    }
}
