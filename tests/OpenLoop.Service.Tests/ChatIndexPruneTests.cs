using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// index.json 只增不减：对话文件被清掉后登记还留着（列表侧 SavedSessions 只是过滤不显示），
    /// 索引体积与逐条 stat 的成本一直涨（F-b974e732）。这里守 <see cref="ChatHistory.PruneIndex"/>：
    /// 只删「文件确实不在」的条目、不碰正文、不冤枉刚登记的新条目。
    /// </summary>
    [Collection("chat-index")]
    public class ChatIndexPruneTests : IDisposable
    {
        private readonly string _previous;
        private readonly string _dir;

        public ChatIndexPruneTests()
        {
            _previous = ChatHistory.Root;
            _dir = Path.Combine(Path.GetTempPath(), "openloop-index-prune-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            ChatHistory.Root = _dir;
        }

        public void Dispose()
        {
            ChatHistory.Root = _previous;
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void Prune_drops_registrations_whose_conversation_file_is_gone()
        {
            ChatHistory.Write(@"C:\work", "live", [new ChatEntry { User = "u" }]);
            ChatHistory.Touch(@"C:\work", "live");
            // 只登记、没有对话文件 = 幽灵
            ChatHistory.Touch(@"C:\work", "ghost");
            Assert.Equal(2, ChatHistory.Index().Count);

            int removed = ChatHistory.PruneIndex(TimeSpan.Zero);

            Assert.Equal(1, removed);
            var kept = Assert.Single(ChatHistory.Index());
            Assert.Equal("live", kept.Id);
            // 只清索引：正文一份不少
            Assert.Single(ChatHistory.Read(@"C:\work", "live"));
        }

        [Fact]
        public void Prune_keeps_fresh_registrations_without_a_file_yet()
        {
            // 协作会话 / 分叉 / 转交会先登记、随后才落正文：宽限期内不算幽灵
            ChatHistory.Touch(@"C:\work", "just-touched");

            Assert.Equal(0, ChatHistory.PruneIndex());

            Assert.Single(ChatHistory.Index());
        }

        [Fact]
        public void Prune_is_a_noop_when_every_registration_has_a_file()
        {
            ChatHistory.Write(@"C:\work", "a", [new ChatEntry { User = "u" }]);
            ChatHistory.Touch(@"C:\work", "a");

            Assert.Equal(0, ChatHistory.PruneIndex(TimeSpan.Zero));
            Assert.Single(ChatHistory.Index());
        }
    }
}
