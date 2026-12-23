using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;
using Puppet.Core;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 留言板私信（say 带 to）：只对发送方与目标可见，写在目标会话所在的板上，由目标进程取到并推进队列。
    /// 这里只测不依赖模型的纯逻辑：可见性过滤、提示文本、目标解析与入队语义。
    /// </summary>
    [Collection("chat-index")]
    public class PeerDeliveryTests : IDisposable
    {
        private readonly string _chats = Path.Combine(Path.GetTempPath(), "ol-peer-chats-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousRoot;

        public PeerDeliveryTests()
        {
            _previousRoot = ChatHistory.Root;
            ChatHistory.Root = _chats;
        }

        public void Dispose()
        {
            ChatHistory.Root = _previousRoot;
            Puppet.Core.AgentBook.Reset();
            try { Directory.Delete(_chats, true); } catch { }
        }
        private const string Board = """
            {
              "messages": [
                { "seq": 1, "agentId": "I-aaa", "text": "广播", "to": "" },
                { "seq": 2, "agentId": "I-aaa", "text": "给 bbb 的私信", "to": "I-bbb" },
                { "seq": 3, "agentId": "I-ccc", "text": "给 aaa 的私信", "to": "I-aaa" },
                { "seq": 4, "agentId": "I-aaa", "text": "给 ccc 的私信", "to": "I-ccc" }
              ],
              "peers": [
                { "id": "I-ccc", "lastMessage": "给 aaa 的私信", "lastMessageAt": "2026-11-23T12:00:00", "messageTo": "I-aaa",
                  "summary": "I-ccc is on instance unknown; doing 改界面; last said: 给 aaa 的私信" }
              ],
              "chat": { "seq": 4, "agentId": "I-aaa", "text": "给 ccc 的私信", "to": "I-ccc" }
            }
            """;

        private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

        private static List<string> Messages(JsonElement board)
            => board.GetProperty("messages").EnumerateArray()
                .Select(m => m.GetProperty("text").GetString()).ToList();

        [Fact]
        public void Private_messages_are_visible_only_to_sender_and_target()
        {
            // 发送方自己在板上还看得见（它是自己发的）
            Assert.Equal(["广播", "给 bbb 的私信", "给 aaa 的私信", "给 ccc 的私信"],
                Messages(Parse(BoardPrivacy.Filter(Board, "I-aaa"))));

            // 目标看得见发给它的那条
            Assert.Equal(["广播", "给 bbb 的私信"],
                Messages(Parse(BoardPrivacy.Filter(Board, "I-bbb"))));

            // 第三者只看得到广播：别人的私信一条都不露
            Assert.Equal(["广播"], Messages(Parse(BoardPrivacy.Filter(Board, "I-ddd"))));
        }

        [Fact]
        public void Peer_summary_drops_someone_else_s_last_message()
        {
            var mine = Parse(BoardPrivacy.Filter(Board, "I-aaa"));
            Assert.Equal("给 aaa 的私信", mine.GetProperty("peers")[0].GetProperty("lastMessage").GetString());
            Assert.True(mine.TryGetProperty("chat", out _));

            var other = Parse(BoardPrivacy.Filter(Board, "I-ddd"));
            var hidden = other.GetProperty("peers")[0];
            Assert.False(hidden.TryGetProperty("lastMessage", out _));
            Assert.DoesNotContain("last said", hidden.GetProperty("summary").GetString());
            // 在场与在做什么仍可用，只是不露私信内容
            Assert.Contains("改界面", hidden.GetProperty("summary").GetString());
            // 「chat（最近一条）」同样是别人的私信：整条摘掉
            Assert.False(other.TryGetProperty("chat", out _));
        }

        [Fact]
        public void Filter_keeps_unreadable_payload_untouched()
        {
            Assert.Equal("not json", BoardPrivacy.Filter("not json", "I-aaa"));
            Assert.Equal("[]", BoardPrivacy.Filter("[]", "I-aaa"));
            // 没有观看者（用户自己看板）不过滤
            Assert.Equal(Board, BoardPrivacy.Filter(Board, null));
        }

        [Fact]
        public void Private_notice_text_names_the_sender_and_how_to_reply()
        {
            string notice = PeerNoticeText.ForMessage("I-ccc", "请先别动 ChatFlowControl.cs");

            Assert.Contains("I-ccc", notice);
            Assert.Contains("私信", notice);
            Assert.Contains("只有你与它可见", notice);
            Assert.Contains("请先别动 ChatFlowControl.cs", notice);
            Assert.Contains("to=\"I-ccc\"", notice);
            // 收到私信的行为约定：不需要回复就不回，正文只写相关告知、不复述上下文
            Assert.Contains("不需要回复", notice);
            Assert.Contains("不要重复总结", notice);
            Assert.Contains("不要输出正文", notice);

            // 首行当折叠头（界面按协作提示折成一行），正文另起一段
            var lines = notice.Replace("\r\n", "\n").Split('\n');
            Assert.StartsWith("【协作提示】", lines[0]);
            Assert.Equal("", lines[1]);
            Assert.Equal("请先别动 ChatFlowControl.cs", lines[2]);
        }

        [Fact]
        public async Task Delivery_reaches_the_queue_through_the_auto_channel()
        {
            var gate = new TaskCompletionSource<WorkerRunResult>();
            var host = new WorkerSessionHost((_, _) => gate.Task);
            var session = host.Create(Path.Combine(Path.GetTempPath(), "ol-peer-ws-" + Guid.NewGuid().ToString("N")), "m", "", () => new AppSettings(), "peer0001");

            host.Send(session.Id, "task", "先跑一段");
            Assert.Equal(WorkerSessionHost.Running, host.Get(session.Id).State);

            // 私信以「协作提示」进队：与用户的排队消息同一条队列，但标 Auto + Immediate
            Assert.True(host.EnqueueAuto(session.Id, PeerNoticeText.ForMessage("I-ccc", "同步一下边界"), "collab"));

            var snapshot = host.Get(session.Id);
            int at = snapshot.Pending.FindIndex(p => p.Contains("同步一下边界"));
            Assert.True(at >= 0, "私信应进队列，实际：" + string.Join(" | ", snapshot.Pending));
            Assert.True(snapshot.PendingAuto[at]);

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            // 等后台轮收尾落盘完再退：Dispose 删目录后它还写就只会报「找不到路径」
            await Task.Delay(300);
        }

        [Fact]
        public void Broadcast_reaches_every_other_session_in_the_same_room()
        {
            string ws1 = Path.Combine(Path.GetTempPath(), "ol-bc-a-" + Guid.NewGuid().ToString("N")[..6]);
            string ws2 = Path.Combine(Path.GetTempPath(), "ol-bc-b-" + Guid.NewGuid().ToString("N")[..6]);
            var got = new List<(string Id, string Text, string Tag)>();
            try
            {
                AgentBook.Heartbeat("I-s1", "Loop 会话 · " + ws1, "任务一", 0, "openloop");
                AgentBook.Heartbeat("I-s2", "Loop 会话 · " + ws1, "任务二", 0, "openloop");
                AgentBook.Heartbeat("I-s3", "Loop 会话 · " + ws2, "任务三", 0, "openloop");
                long since = AgentBook.GetChat().Select(m => m.Seq).DefaultIfEmpty(0).Max();
                PeerInbox.Begin("i", (id, text, tag) => { lock (got) got.Add((id, text, tag)); return true; }, since);

                // Agent广播（toAll=true）：to 为空、非状态行，来自 I-s1
                AgentBook.Heartbeat("I-s1", "Loop 会话 · " + ws1, "任务一", 0, "openloop",
                    message: "房间内请统一口径", messageTo: "");
                PeerInbox.PumpOnce();

                Assert.Contains(got, g => g.Id == "s2" && g.Tag == "broadcast" && g.Text.Contains("房间内请统一口径"));
                Assert.DoesNotContain(got, g => g.Id == "s1");   // 发送方自己
                Assert.DoesNotContain(got, g => g.Id == "s3");   // 别的工作区
            }
            finally
            {
                AgentBook.Reset();
            }
        }

        [Fact]
        public void Broadcast_notice_text_names_the_sender_and_is_a_room_wide_message()
        {
            string notice = PeerNoticeText.ForBroadcast("I-ccc", "房间内请先只改 ChatFlow");

            Assert.Contains("I-ccc", notice);
            Assert.Contains("群发", notice);
            Assert.Contains("全部会话", notice);
            Assert.Contains("房间内请先只改 ChatFlow", notice);
            var lines = notice.Replace("\r\n", "\n").Split('\n');
            Assert.StartsWith("【协作提示】", lines[0]);
            Assert.Equal("", lines[1]);
            Assert.Equal("房间内请先只改 ChatFlow", lines[2]);
        }

        [Fact]
        public void Rooms_group_sessions_by_workspace_one_row_per_workspace()
        {
            string ws1 = Path.Combine(Path.GetTempPath(), "ol-room-a-" + Guid.NewGuid().ToString("N")[..6]);
            string ws2 = Path.Combine(Path.GetTempPath(), "ol-room-b-" + Guid.NewGuid().ToString("N")[..6]);
            try
            {
                AgentBook.Heartbeat("I-r1", "Loop 会话 · " + ws1, "任务一", 0, "openloop");
                AgentBook.Heartbeat("I-r2", "Loop 会话 · " + ws1, "任务二", 0, "openloop");
                AgentBook.Heartbeat("I-r3", "Loop 会话 · " + ws2, "任务三", 0, "openloop");
                var rooms = PuppetBoard.Rooms();
                var r1 = Assert.Single(rooms, r => string.Equals(r.Workspace, ws1, StringComparison.OrdinalIgnoreCase));
                Assert.Equal(2, r1.SessionCount);
                Assert.Equal(Path.GetFileName(ws1), r1.Title);
                Assert.Contains(rooms, r => string.Equals(r.Workspace, ws2, StringComparison.OrdinalIgnoreCase)
                    && r.SessionCount == 1);
            }
            finally
            {
                AgentBook.Reset();
            }
        }

        [Fact]
        public void Resolve_accepts_only_same_workspace_peers_and_unique_prefixes()
        {
            string ws = Path.Combine(Path.GetTempPath(), "ol-peerres-" + Guid.NewGuid().ToString("N"));
            string self = "A-self" + Guid.NewGuid().ToString("N")[..8];
            string peer = "A-abc123" + Guid.NewGuid().ToString("N")[..4];
            try
            {
                AgentBook.Heartbeat(peer, "Worker 会话 · " + ws, "改界面", 0, "openloop");
                AgentBook.Heartbeat("A-elsewhere", @"Worker 会话 · D:\PUB\Elsewhere", "别处", 0, "openloop");
                using var identity = AgentIdentity.Begin(self, "self", ws);

                // 全 id 命中：照投
                var exact = PeerDelivery.Resolve(peer);
                Assert.Equal(peer, exact.Id);
                Assert.Null(exact.Refusal);
                // 写前缀，唯一命中就补成完整 id
                var prefixed = PeerDelivery.Resolve(peer[..5]);
                Assert.Equal(peer, prefixed.Id);
                Assert.Null(prefixed.Refusal);
                // 别的会话/别的工作区：不投，并说明原因
                Assert.Contains("本工作区", PeerDelivery.Resolve("A-elsewhere").Refusal);
            }
            finally
            {
                AgentBook.Release(peer);
                AgentBook.Release("A-elsewhere");
            }
        }

        [Fact]
        public void Resolve_LoopPrefixed_To_I_Shaped_Peer_Hits_Same_Session()
        {
            // 会话 id 迁 I- 形态后，旧 loop- 前缀私信（to="loop-<短id>"）曾因拼成 loop-I-… 永不命中（F-4609a2f3）
            string ws = Path.Combine(Path.GetTempPath(), "ol-peerloop-" + Guid.NewGuid().ToString("N"));
            string self = "I-self" + Guid.NewGuid().ToString("N")[..8];
            string peer = "I-abc456" + Guid.NewGuid().ToString("N")[..4];
            string bare = peer[2..];
            try
            {
                AgentBook.Heartbeat(peer, "Loop 会话 · " + ws, "改界面", 0, "openloop");
                using var identity = AgentIdentity.Begin(self, "self", ws);

                // to 写旧 loop- 前缀：归一成裸短 id 命中 I- 形态的板身份，补成完整 id
                var resolved = PeerDelivery.Resolve("loop-" + bare);
                Assert.Equal(peer, resolved.Id);
                Assert.Null(resolved.Refusal);
                // 裸短 id 与 I- 前缀也一样
                Assert.Equal(peer, PeerDelivery.Resolve(bare).Id);
                Assert.Equal(peer, PeerDelivery.Resolve("I-" + bare).Id);
            }
            finally
            {
                AgentBook.Release(peer);
            }
        }
    }
}

