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
        public void Mismatched_timeline_is_kept_instead_of_dropped()
        {
            // 分段与 timeline 不同步（界面中途更新过）：宁可多存，也不能把晚到的内容丢掉
            var entry = Sample();
            entry.Timeline = "think\n\nTool(a) · 1s\n\n更晚的内容";

            ChatHistory.SlimForStorage([entry]);

            Assert.Equal("think\n\nTool(a) · 1s\n\n更晚的内容", entry.Timeline);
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
    }
}
