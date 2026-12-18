using OpenLoop.Core.Agent;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 对话文件只保留一份思维链（分段 Phases），Reasoning / Timeline 读回来再拼（F-d3e2dc15）。
    /// 这里直接测落盘/读回两个投影函数：文件路径根是进程级静态（多个测试类会改），走文件往返会互相干扰。
    /// </summary>
    public sealed class ChatHistorySlimTests
    {
        private static ChatEntry Sample() => new()
        {
            User = "hi",
            Assistant = "done",
            Reasoning = "think",
            Timeline = "think\n\nTool(a) · 1s",
            Phases = [new ChatPhaseEntry { Thinking = "think\n\nTool(a) · 1s", Answer = "done" }]
        };

        [Fact]
        public void Thinking_is_stored_once_and_rebuilt_on_read()
        {
            var entry = Sample();

            ChatHistory.SlimForStorage([entry]);
            // 思维链只留一份（phases[].thinking）；两个派生字段不落盘
            Assert.Null(entry.Reasoning);
            Assert.Null(entry.Timeline);
            Assert.Equal("done", entry.Phases[0].Answer);

            ChatHistory.RestoreDerived(entry);
            Assert.Equal("think\n\nTool(a) · 1s", entry.Timeline);
            Assert.Equal("think\n\nTool(a) · 1s", entry.Reasoning);
        }

        [Fact]
        public void System_hints_keep_their_step_and_are_folded_once()
        {
            // 本轮护栏提示带到达步号：界面据此把它插在思维链中间（用户反馈 2026-12-17：耗时提示堆在轮末）。
            // 只折本轮新产生的提示，前几轮折过的不能重复出现。
            var hints = new List<AgentSystemHint>
            {
                new() { Step = 12, Text = "（系统提示）本轮已跑 10 分钟。" },
                new() { Step = 0, Text = "（系统提示）上一步有工具调用失败。" },
                new() { Step = 12, Text = "（系统提示）本轮已跑 10 分钟。" }
            };
            var notes = new List<ChatNoteEntry>();

            ChatHistory.AppendSystemHintNotes(notes, hints);

            Assert.Equal(2, notes.Count);
            Assert.Equal(12, notes[0].Step);
            Assert.Equal("host", notes[0].Kind);
            Assert.Null(notes[1].Step);
        }

        [Fact]
        public void Mismatched_timeline_is_kept_instead_of_dropped()
        {
            // 分段与 timeline 不同步（界面中途更新过）：宁可多存，也不能把晚到的内容丢掉
            var entry = Sample();
            entry.Timeline = "think\n\nTool(a) · 1s\n\n更晚的内容";

            ChatHistory.SlimForStorage([entry]);

            Assert.Equal("think\n\nTool(a) · 1s\n\n更晚的内容", entry.Timeline);
        }

        [Fact]
        public void Legacy_security_note_is_dropped_on_read()
        {
            // 旧文件里宿主另挂过一条 kind=security 折叠行（「未发现可疑问题」），与正文那句重复；
            // 读回来一律清掉，别的宿主消息（后台回调/压缩摘要）照旧保留。
            var entry = new ChatEntry
            {
                User = "q",
                Assistant = "安全回顾 · 未发现可疑问题",
                Notes =
                [
                    new ChatNoteEntry { Kind = "security", Text = "未发现可疑问题" },
                    new ChatNoteEntry { Kind = "compact", Text = "100 → 20 tokens" }
                ]
            };

            ChatHistory.RestoreDerived(entry);

            var note = Assert.Single(entry.Notes);
            Assert.Equal("compact", note.Kind);
        }

        [Fact]
        public void Old_entry_without_phases_is_left_alone()
        {
            // 旧文件没有分段：不补、不丢，保持原样（老的显示路径还要用它）
            var entry = new ChatEntry { User = "hi", Assistant = "done", Reasoning = "old think", Timeline = "old think\n\nTool(a) · 1s" };

            ChatHistory.SlimForStorage([entry]);
            ChatHistory.RestoreDerived(entry);

            Assert.Equal("old think", entry.Reasoning);
            Assert.Equal("old think\n\nTool(a) · 1s", entry.Timeline);
            Assert.Null(entry.Phases);
        }

        [Fact]
        public void StepTools_timeline_is_kept_when_tool_lines_live_in_answers()
        {
            // step-tools 档把工具行混进正文档：Timeline（思维 + 工具行）无法从 Phases 的 Thinking 拼回，
            // 即使 Timeline 看起来「只多了工具行」也不能丢——工具行在 Answer 里没有可靠标记。
            var entry = new ChatEntry
            {
                User = "hi",
                Assistant = "done",
                Reasoning = "think\n\nTool(a) · 1s",
                Timeline = "think\n\nTool(a) · 1s",
                StreamStyle = PhaseStyle.StepTools.ToString(),
                Phases =
                [
                    new ChatPhaseEntry { Step = 1, StepSpan = 1, Thinking = "think", Answer = "done\nTool(a) · 1s" }
                ]
            };

            ChatHistory.SlimForStorage([entry]);

            // 保守不丢：Timeline / Reasoning 原样保留
            Assert.Equal("think\n\nTool(a) · 1s", entry.Timeline);
            Assert.Equal("think\n\nTool(a) · 1s", entry.Reasoning);
        }

        [Fact]
        public void Model_steps_fall_back_to_phase_span_when_saved_count_is_missing()
        {
            Assert.Equal(3, ChatHistory.ModelStepsOf(3, [new ChatPhaseEntry { Step = 1, StepSpan = 1 }]));
            Assert.Equal(5, ChatHistory.ModelStepsOf(0,
            [
                new ChatPhaseEntry { Step = 1, StepSpan = 2 },
                new ChatPhaseEntry { Step = 3, StepSpan = 3 }
            ]));
            Assert.Equal(0, ChatHistory.ModelStepsOf(0, [new ChatPhaseEntry { Step = 0, StepSpan = 0 }]));
        }

        [Fact]
        public void Step_style_with_tools_in_thinking_still_slims()
        {
            // step 档工具行在折叠区（Thinking 里）：Timeline == JoinThinking 成立，照旧可丢
            var entry = new ChatEntry
            {
                User = "hi",
                Assistant = "done",
                Reasoning = "think\n\nTool(a) · 1s",
                Timeline = "think\n\nTool(a) · 1s",
                StreamStyle = PhaseStyle.Step.ToString(),
                Phases =
                [
                    new ChatPhaseEntry { Step = 1, StepSpan = 1, Thinking = "think\n\nTool(a) · 1s", Answer = "done" }
                ]
            };

            ChatHistory.SlimForStorage([entry]);

            Assert.Null(entry.Reasoning);
            Assert.Null(entry.Timeline);

            ChatHistory.RestoreDerived(entry);
            Assert.Equal("think\n\nTool(a) · 1s", entry.Timeline);
        }
    }
}
