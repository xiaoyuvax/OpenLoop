using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Web;
using Puppet.Core;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 留言板合并视图：Worker 会话在 @A、Loop 会话在 @I，同工作区的会话互相可见；
    /// 定向留言只对发送方与目标可见。
    /// </summary>
    [Collection("chat-index")]
    public class PuppetToolBoardTests
    {
        private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

        [Fact]
        public async Task Book_shows_only_same_workspace_agents()
        {
            string ws = Path.Combine(Path.GetTempPath(), "ol-board-" + Guid.NewGuid().ToString("N"));
            string self = Unique("I-self");
            string peer = Unique("A-peer");
            string other = Unique("A-other");
            try
            {
                AgentBook.Heartbeat(peer, "Worker 会话 · " + ws, "改界面", 0, "openloop");
                AgentBook.Heartbeat(other, @"Worker 会话 · D:\PUB\Elsewhere", "别处", 0, "openloop");
                using var identity = AgentIdentity.Begin(self, "self", ws);

                var result = await new PuppetTool().ExecuteAsync(new ToolArgs(new Dictionary<string, object>
                {
                    ["action"] = "book"
                }), CancellationToken.None);

                Assert.True(result.Ok, result.Error);
                Assert.True(result.Data.Contains(peer), result.Data);
                Assert.DoesNotContain(other, result.Data);
            }
            finally
            {
                AgentBook.Release(self);
                AgentBook.Release(peer);
                AgentBook.Release(other);
            }
        }

        [Fact]
        public async Task Chat_hides_private_messages_between_other_sessions()
        {
            string ws = Path.Combine(Path.GetTempPath(), "ol-board-" + Guid.NewGuid().ToString("N"));
            string self = Unique("I-self");
            string peer = Unique("A-peer");
            string other = Unique("A-other");
            try
            {
                AgentBook.Heartbeat(peer, "Worker 会话 · " + ws, "改界面", 0, "openloop",
                    message: "给别人的私信", messageTo: other);
                AgentBook.Heartbeat(other, "Worker 会话 · " + ws, "别处", 0, "openloop",
                    message: "广播一句");
                using var identity = AgentIdentity.Begin(self, "self", ws);

                var result = await new PuppetTool().ExecuteAsync(new ToolArgs(new Dictionary<string, object>
                {
                    ["action"] = "chat",
                    ["tail"] = "50"
                }), CancellationToken.None);

                Assert.True(result.Ok, result.Error);
                Assert.DoesNotContain("给别人的私信", result.Data);
                Assert.True(result.Data.Contains("广播一句"), result.Data);
            }
            finally
            {
                AgentBook.Release(self);
                AgentBook.Release(peer);
                AgentBook.Release(other);
            }
        }
    }
}
