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
                [("用户在「记忆账本」里选择了这些源码类 findings，逐条处理（一条一个对象）", "")]);

            Assert.DoesNotContain("find", title);
            Assert.True(title.Length <= SessionTitles.MaxLength);
            Assert.EndsWith("源码类", title);
        }

        [Fact]
        public void Fallback_does_not_cut_inside_unclosed_nested_quotes()
        {
            // F-28514200：截断点落在嵌套的「（会话「…」）」里时不能留下未闭合的半截
            string title = SessionTitles.Fallback(
                [("[用户反馈] 对 Loop 表现不满（会话「对 Loop 表现很不满的那条长反馈」）：标题自动总结失效", "")]);

            Assert.DoesNotContain("（会话「对", title);
            Assert.DoesNotContain("「对」", title);
            Assert.True(title.Length <= SessionTitles.MaxLength);
            Assert.Equal("对 Loop 表现不满", title);
        }

        [Fact]
        public void Input_keeps_the_first_turn_as_the_topic_anchor()
        {
            var turns = new List<(string User, string Assistant)>
            {
                ("给壳的关于窗口加一个退回上一版本的按钮", "改好了"),
                ("a", "b"), ("c", "d"), ("e", "f"),
                ("按钮宽度不够", "调宽了")
            };

            string input = SessionTitles.Input(turns);

            Assert.Contains("关于窗口", input);
            Assert.Contains("按钮宽度不够", input);
            Assert.DoesNotContain("用户：a", input);
        }

        [Fact]
        public void Host_block_in_a_user_message_does_not_become_the_title()
        {
            string text = "[目标编辑面] 用户正看着左栏「README.md」面板，本会话的唯一编辑目标是这个文件：\r\n路径："
                + "D:\\PUB\\OpenLoop\\src\\openloop\\README.md\r\n\r\ngutter图标上没有tooltip说明";

            Assert.Equal("gutter图标上没有tooltip说明", SessionTitles.Topic(text));
            Assert.Equal("gutter图标上没有tooltip说明", SessionTitles.Fallback([(text, "")]));
            var turns = SessionTitles.Dialog([(text, "", false)]);
            Assert.Equal("gutter图标上没有tooltip说明", Assert.Single(turns).User);
        }

        [Fact]
        public void Host_only_message_uses_its_headline_not_the_block_body()
        {
            string text = "改进此页（关于）：请定位下面的界面元素对应源码，不要做任何动作，等待用户提出改进需求。\r\n\r\n- 类型：窗体";

            Assert.Equal("改进此页（关于）", SessionTitles.Topic(text));
        }

        [Fact]
        public void Host_notice_lead_still_anchors_the_topic_when_real_turns_exist()
        {
            var turns = SessionTitles.Dialog(
            [
                ("改进此页（关于）：请定位下面的界面元素对应源码，不要做任何动作。\r\n\r\n- 类型：窗体", "", true),
                ("标题改为“自述文件”", "改好了", false),
                ("继续", "已完成", false)
            ]);

            Assert.Equal(3, turns.Count);
            Assert.Equal("改进此页（关于）", turns[0].User);
            Assert.Equal("标题改为“自述文件”", turns[1].User);

            string input = SessionTitles.Input(turns);
            Assert.Contains("改进此页（关于）", input);
            Assert.Contains("标题改为“自述文件”", input);
            Assert.DoesNotContain("请定位下面的界面元素", input);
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
