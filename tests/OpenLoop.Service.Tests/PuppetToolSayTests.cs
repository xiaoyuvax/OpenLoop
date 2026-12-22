using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Web;
using Puppet.Core;
using Puppet.Core.Web;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// Puppet 工具的 say：带 to 的私信写在目标会话所在的板上（目标进程在自己的 AgentBook 里取信，
    /// 不经 /api/*），只有发送方与目标可见；不带 to 的是广播，谁都能读。
    /// </summary>
    [Collection("chat-index")]
    public class PuppetToolSayTests
    {
        private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

        [Fact]
        public async Task Say_with_to_writes_the_private_message_on_the_target_board()
        {
            var previousHub = PuppetBridge.LocalHub;
            var previousRole = PuppetBridge.SelfRole;
            var page = new WebPuppet("test-bus-key");
            PuppetKeyVault.SetKey("test-puppet-key");
            PuppetRegistry.Register(page);
            PuppetBridge.LocalHub = new PuppetWebServer().Hub;
            PuppetBridge.SelfRole = "a";
            string target = Unique("A-worker");
            string text = "先别动 ChatFlowControl.cs " + Unique("x");

            try
            {
                using var identity = AgentIdentity.Begin("I-sender", "self");
                var result = await new PuppetTool().ExecuteAsync(new ToolArgs(new Dictionary<string, object>
                {
                    ["action"] = "say",
                    ["text"] = text,
                    ["to"] = target
                }), CancellationToken.None);

                Assert.True(result.Ok, result.Error);
                // 工具结果里说明私信落在留言板上，否则模型会以为只是广播
                Assert.Contains("留言板", result.Data);

                // 目标在 @A（= 本进程这块板）：私信落在本机板上，带 to 标记
                var one = Assert.Single(AgentBook.GetChat(to: target));
                Assert.Equal("I-sender", one.AgentId);
                Assert.Equal(text, one.Text);
            }
            finally
            {
                AgentBook.Release("I-sender");
                PuppetBridge.LocalHub = previousHub;
                PuppetBridge.SelfRole = previousRole;
                PuppetRegistry.Unregister(WebPuppet.InstanceName);
            }
        }

        [Fact]
        public async Task Say_without_to_or_toAll_fails()
        {
            var previousHub = PuppetBridge.LocalHub;
            var previousRole = PuppetBridge.SelfRole;
            var page = new WebPuppet("test-bus-key");
            PuppetKeyVault.SetKey("test-puppet-key");
            PuppetRegistry.Register(page);
            PuppetBridge.LocalHub = new PuppetWebServer().Hub;
            PuppetBridge.SelfRole = "a";
            string text = "广播一句 " + Unique("x");

            try
            {
                using var identity = AgentIdentity.Begin("I-sender", "self");
                var result = await new PuppetTool().ExecuteAsync(new ToolArgs(new Dictionary<string, object>
                {
                    ["action"] = "say",
                    ["text"] = text
                }), CancellationToken.None);

                Assert.False(result.Ok);
                Assert.Contains("toAll", result.Error);
                Assert.DoesNotContain(AgentBook.GetChat(), m => m.Text == text);
            }
            finally
            {
                AgentBook.Release("I-sender");
                PuppetBridge.LocalHub = previousHub;
                PuppetBridge.SelfRole = previousRole;
                PuppetRegistry.Unregister(WebPuppet.InstanceName);
            }
        }

        [Fact]
        public async Task Say_with_toAll_writes_a_broadcast()
        {
            var previousHub = PuppetBridge.LocalHub;
            var previousRole = PuppetBridge.SelfRole;
            var page = new WebPuppet("test-bus-key");
            PuppetKeyVault.SetKey("test-puppet-key");
            PuppetRegistry.Register(page);
            PuppetBridge.LocalHub = new PuppetWebServer().Hub;
            PuppetBridge.SelfRole = "a";
            string text = "广播一句 " + Unique("x");

            try
            {
                using var identity = AgentIdentity.Begin("I-sender", "self");
                var result = await new PuppetTool().ExecuteAsync(new ToolArgs(new Dictionary<string, object>
                {
                    ["action"] = "say",
                    ["text"] = text,
                    ["toAll"] = true
                }), CancellationToken.None);

                Assert.True(result.Ok, result.Error);
                Assert.Contains(AgentBook.GetChat(), m => m.Text == text && m.To == "");
            }
            finally
            {
                AgentBook.Release("I-sender");
                PuppetBridge.LocalHub = previousHub;
                PuppetBridge.SelfRole = previousRole;
                PuppetRegistry.Unregister(WebPuppet.InstanceName);
            }
        }
    }
}
