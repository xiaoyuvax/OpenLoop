using OpenLoop.Service.Web;
using Puppet.Core;
using Xunit;

namespace OpenLoop.Service.Tests
{
    [Collection("agent-book")]
    public class SessionBoardTests
    {
        [Fact]
        public void Peer_summary_carries_idle_time_and_step_timestamps()
        {
            var peer = new PeerInfo
            {
                Id = "A-same0001", Doing = "重构 ChatFlow 行渲染", IdleSeconds = 125,
                Steps = ["20:38:12 Edit[src/ChatFlow/Row.cs] → ok"]
            };

            string line = peer.Summary();

            Assert.Contains("A-same0001（空闲 2m；在做：重构 ChatFlow 行渲染；最近：20:38:12 Edit[src/ChatFlow/Row.cs] → ok）", line);
        }

        [Fact]
        public void Peers_keeps_same_workspace_only_and_reports_idle_time()
        {
            string self = "A-self" + Guid.NewGuid().ToString("N")[..8];
            string peer = "A-peer" + Guid.NewGuid().ToString("N")[..8];
            string other = "A-other" + Guid.NewGuid().ToString("N")[..8];
            const string ws = @"D:\PUB\OpenLoop";
            try
            {
                AgentBook.Heartbeat(self, "Worker 会话 · " + ws, "自己", 0, "openloop");
                AgentBook.Heartbeat(peer, "Worker 会话 · " + ws, "改 ChatFlow", 0, "openloop",
                    step: "Edit[src/ChatFlow/Row.cs] → ok");
                AgentBook.Heartbeat(other, @"Worker 会话 · D:\PUB\Elsewhere", "别处", 0, "openloop");

                var peers = SessionBoard.Peers(ws, self);

                var only = Assert.Single(peers);
                Assert.Equal(peer, only.Id);
                Assert.InRange(only.IdleSeconds, 0, 5);
                Assert.Contains("在做：改 ChatFlow", only.Summary());
                Assert.Contains("Row.cs", only.Summary());
            }
            finally
            {
                AgentBook.Release(self);
                AgentBook.Release(peer);
                AgentBook.Release(other);
            }
        }

        /// <summary>
        /// 会话在留言板上只有一条状态消息：创建、标题更新、轮次收尾都原地覆盖同一条状态卡。
        /// 这三个事件在 SessionBoard 里各自 <c>Task.Run</c>，先后不保证；创建那条带 reset，
        /// 若它晚于标题/收尾事件执行，会把后者改过的状态卡整条覆盖掉。所以先等创建落定，
        /// 再推进后面两个事件，别赌调度顺序。
        /// </summary>
        [Fact]
        public void Host_keeps_one_status_message_per_session()
        {
            string id = "A-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                SessionBoard.Created(id, "Worker", @"D:\w", "model-x", "初版标题");
                Assert.Contains("标题：初版标题", WaitStatus(id, "角色：Worker · 工作区：D:\\w · 模型：model-x"));

                SessionBoard.TitleChanged(id, "新标题");
                SessionBoard.RoundEnded(id, "error", "boom");

                string text = WaitStatus(id, "标题：新标题", "轮次失败：boom");
                Assert.Contains("角色：Worker · 工作区：D:\\w · 模型：model-x", text);
                Assert.DoesNotContain("标题：初版标题", text);
                Assert.Single(AgentBook.GetChat(from: id));
            }
            finally
            {
                SessionBoard.Leaving(id, "bye");
            }
        }

        private static string WaitStatus(string id, params string[] parts)
        {
            string text = null;
            for (int i = 0; i < 60; i++)
            {
                text = AgentBook.StatusOf(id);
                if (text != null && parts.All(p => text.Contains(p))) return text;
                System.Threading.Thread.Sleep(50);
            }
            return text;
        }
    }
}
