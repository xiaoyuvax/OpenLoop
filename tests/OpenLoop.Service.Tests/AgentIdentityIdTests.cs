using OpenLoop.Core.Agent;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>会话 id 与留言板 id 合并成一套命名后的换算归一（A-/I- 前缀，大小写不敏感）。</summary>
    public class AgentIdentityIdTests
    {
        [Fact]
        public void Worker_new_id_passes_through()
        {
            Assert.Equal("A-4ffe0588", AgentIdentity.IdFor("A", "A-4ffe0588"));
            Assert.Equal("A-4ffe0588", AgentIdentity.IdFor("A", "a-4ffe0588"));
        }

        [Fact]
        public void Worker_bare_legacy_id_gets_prefix()
        {
            Assert.Equal("A-4ffe0588", AgentIdentity.IdFor("A", "4ffe0588"));
        }

        [Fact]
        public void Loop_new_id_passes_through()
        {
            Assert.Equal("I-af2edf92", AgentIdentity.IdForLoop("I-af2edf92"));
            Assert.Equal("I-af2edf92", AgentIdentity.IdForLoop("i-af2edf92"));
        }

        [Fact]
        public void Loop_legacy_loop_prefix_is_stripped()
        {
            Assert.Equal("I-af2edf92", AgentIdentity.IdForLoop("loop-af2edf92"));
            // 前缀剥到哪算哪：大小写变体按原样保留（与旧行为一致，不悄悄改写用户 id）
            Assert.Equal("I-AF2EDF92", AgentIdentity.IdForLoop("LOOP-AF2EDF92"));
        }

        [Fact]
        public void Loop_id_shape_covers_all_three_generations()
        {
            Assert.True(AgentIdentity.IsLoopSessionId("I-81b428a9"));
            Assert.True(AgentIdentity.IsLoopSessionId("i-81b428a9"));
            Assert.True(AgentIdentity.IsLoopSessionId("loop-81b428a9"));
            Assert.True(AgentIdentity.IsLoopSessionId("loop"));
            Assert.False(AgentIdentity.IsLoopSessionId("A-81b428a9"));
            Assert.False(AgentIdentity.IsLoopSessionId("81b428a9"));
            Assert.False(AgentIdentity.IsLoopSessionId(""));
        }

        [Fact]
        public void Loop_legacy_singleton_id_gets_workspace_hash()
        {
            string id = AgentIdentity.IdForLoop("loop", "D:\\ws");
            Assert.StartsWith("I-loop-", id);
            Assert.Equal("I-loop-".Length + 6, id.Length);
            // 同一工作区稳定，不同工作区不同
            Assert.Equal(id, AgentIdentity.IdForLoop("loop", "d:\\ws"));
            Assert.NotEqual(id, AgentIdentity.IdForLoop("loop", "D:\\other"));
        }
    }
}
