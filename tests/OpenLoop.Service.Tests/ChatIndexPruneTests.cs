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
        public void Touch_ignores_loop_session_ids()
        {
            // Loop 会话只登记 loops.json：id 以 I- / loop- 开头的不许进 Worker 索引，否则壳会把它当 Worker 会话恢复、在项目列表里多一个用 Worker 启动的分叉
            ChatHistory.Touch(@"C:\work", "I-81b428a9");
            ChatHistory.Touch(@"C:\work", "loop-81b428a9");

            Assert.Empty(ChatHistory.Index());
        }

        [Fact]
        public void Prune_drops_loop_session_entries_even_when_fresh()
        {
            // 旧版 /fork 误写进 Worker 索引的 I- 条目（分叉会话同时在 loops.json 里）：不受宽限期保护，启动清理直接摘掉
            ChatHistory.Write(@"C:\work", "I-81b428a9", [new ChatEntry { User = "u" }]);
            ChatHistory.Touch(@"C:\work", "A-worker");
            // 绕过 Touch 的过滤直接把一条 I- 登记写进索引文件，模拟旧版落盘的历史数据
            var items = System.Text.Json.JsonSerializer.Deserialize<List<ChatIndexEntry>>(
                File.ReadAllText(ChatHistory.IndexPath),
                new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? [];
            items.Add(new ChatIndexEntry
            {
                Id = "I-81b428a9", Workspace = @"C:\work", Title = "分叉 10:00",
                UpdatedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow
            });
            File.WriteAllText(ChatHistory.IndexPath,
                System.Text.Json.JsonSerializer.Serialize(items, new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
                }));

            int removed = ChatHistory.PruneIndex();

            Assert.Equal(1, removed);
            Assert.DoesNotContain(ChatHistory.Index(), e => e.Id == "I-81b428a9");
            // 正文不动
            Assert.Single(ChatHistory.Read(@"C:\work", "I-81b428a9"));
        }

        [Fact]
        public void Prune_is_a_noop_when_every_registration_has_a_file()
        {
            ChatHistory.Write(@"C:\work", "a", [new ChatEntry { User = "u" }]);
            ChatHistory.Touch(@"C:\work", "a");

            Assert.Equal(0, ChatHistory.PruneIndex(TimeSpan.Zero));
            Assert.Single(ChatHistory.Index());
        }

        [Fact]
        public void Prune_drops_temp_workspace_entries_even_when_files_exist()
        {
            // 测试临时工作区（.openloop/tmp/temp 或 %TEMP%\openloop-*）跑歪写进真实索引的残留：
            // 文件还在也不是用户会话，清理直接摘掉（不受宽限期保护）
            string tempWs = Path.Combine(Path.GetTempPath(), "openloop-ws-prunetest");
            Directory.CreateDirectory(tempWs);
            ChatHistory.Write(tempWs, "A-temp", [new ChatEntry { User = "u" }]);
            ChatHistory.Touch(tempWs, "A-temp");
            ChatHistory.Touch(@".openloop\tmp\temp\openloop-queue-merge-x", "A-temp2");
            ChatHistory.Touch(@"C:\work", "A-real");
            ChatHistory.Write(@"C:\work", "A-real", [new ChatEntry { User = "u" }]);

            int removed = ChatHistory.PruneIndex();

            Assert.Equal(2, removed);
            var kept = Assert.Single(ChatHistory.Index());
            Assert.Equal("A-real", kept.Id);
            try { Directory.Delete(tempWs, true); } catch { }
        }

        [Fact]
        public void Temp_workspace_matches_repo_tmp_and_user_temp_openloop_dirs()
        {
            Assert.True(ChatHistory.IsTempWorkspace(@"D:\PUB\OpenLoop\src\openloop\.openloop\tmp\temp\openloop-ws-123"));
            Assert.True(ChatHistory.IsTempWorkspace(
                Path.Combine(Path.GetTempPath(), "openloop-loop-host-0a5ab08f")));
            Assert.False(ChatHistory.IsTempWorkspace(@"C:\work\openloop-thing"));
            Assert.False(ChatHistory.IsTempWorkspace(Path.GetTempPath()));
            Assert.False(ChatHistory.IsTempWorkspace(""));
        }

        [Fact]
        public void Corrupt_index_is_never_overwritten()
        {
            // 读失败/损坏不能当空表改一改再写回：那会把整份 Worker 索引覆盖成一条（F-2fc11012 同型）
            File.WriteAllText(ChatHistory.IndexPath, "{broken");

            ChatHistory.Touch(@"C:\work", "A-new");

            Assert.Equal("{broken", File.ReadAllText(ChatHistory.IndexPath));
            Assert.Empty(ChatHistory.Index());
        }
    }
}
