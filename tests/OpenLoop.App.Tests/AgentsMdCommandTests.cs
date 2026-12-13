using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// `/agentsmd` 的宾语解析：`2` → AGENTS.2.md 细则目标；`global` → 全局；其余照旧本工作区 AGENTS.md。
    /// 走 SessionView.TargetCommand 这条唯一入口（Worker 与 Loop 共用）。
    /// </summary>
    public sealed class AgentsMdCommandTests
    {
        [Theory]
        [InlineData("/agentsmd", TargetSpec_Agents, "")]
        [InlineData("/agentsmd 帮我精简", TargetSpec_Agents, "帮我精简")]
        [InlineData("/agentsmd 2", TargetSpec_AgentsNotes, "")]
        [InlineData("/agentsmd 2 把构建命令补上", TargetSpec_AgentsNotes, "把构建命令补上")]
        [InlineData("/agentsmd global", TargetSpec_GlobalAgents, "")]
        public void AgentsMd_routes_object_to_kind(string text, string expectKind, string expectRequest)
        {
            Assert.True(SessionView.TargetCommand(text, out string kind, out string request));
            Assert.Equal(expectKind, kind);
            Assert.Equal(expectRequest, request);
        }

        [Fact]
        public void Sysprompt_is_unaffected()
        {
            Assert.True(SessionView.TargetCommand("/sysprompt 改一下", out string kind, out string request));
            Assert.Equal(TargetSpec.PromptKind, kind);
            Assert.Equal("改一下", request);
        }

        private const string TargetSpec_Agents = "agents";
        private const string TargetSpec_AgentsNotes = "agentsnotes";
        private const string TargetSpec_GlobalAgents = "globalagents";
    }
}
