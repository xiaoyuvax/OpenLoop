using System.Text;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 孤儿对话文件清理（F-38052e15）：判据只用 ChatHistory.PathFor 的哈希规则。
    /// 登记仍在的会话绝不能删；真孤儿才删且先备份；dry-run 不落盘。
    /// </summary>
    [Collection("chat-index")]
    public class ChatHistoryPruneTests : IDisposable
    {
        private readonly string _previousRoot;
        private readonly string _previousLoopLedger;
        private readonly string _dir;
        private readonly string _workspaceA = @"C:\work\project-a";
        private readonly string _workspaceB = @"C:\work\project-b";

        public ChatHistoryPruneTests()
        {
            _previousRoot = ChatHistory.Root;
            _previousLoopLedger = OpenLoop.Service.Loop.LoopSessionHost.LoopLedgerPath;
            _dir = Path.Combine(Path.GetTempPath(), "openloop-prune-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(_dir);
            ChatHistory.Root = _dir;
            // 独立小账本：别让 auto-collect 读到其他测试残留的 loops.json
            OpenLoop.Service.Loop.LoopSessionHost.LoopLedgerPath =
                Path.Combine(_dir, "loops-test.json");
        }

        public void Dispose()
        {
            ChatHistory.Root = _previousRoot;
            OpenLoop.Service.Loop.LoopSessionHost.LoopLedgerPath = _previousLoopLedger;
            try { Directory.Delete(_dir, true); } catch { /* 临时目录清理失败不挡测试 */ }
        }

        private string PathOf(string workspace, string kind) => ChatHistory.PathFor(workspace, kind);

        private void WriteChat(string workspace, string kind, string user = "u")
            => ChatHistory.Write(workspace, kind, [new ChatEntry { User = user }]);

        private static void SetOld(string path)
        {
            var old = DateTime.UtcNow.AddHours(-2);
            File.SetLastWriteTimeUtc(path, old);
            File.SetCreationTimeUtc(path, old);
        }

        [Fact]
        public void Protected_names_follow_PathFor_hash_rule()
        {
            var protectedNames = ChatHistory.ProtectedFileNames([
                (_workspaceA, "sess-a"),
                (_workspaceB, "sess-b")
            ]);

            Assert.Contains(Path.GetFileName(PathOf(_workspaceA, "sess-a")), protectedNames);
            Assert.Contains(Path.GetFileName(PathOf(_workspaceB, "sess-b")), protectedNames);
            // 工作区大小写/斜杠写法不同也命中同一条（PathFor 里 GetFullPath + ToLowerInvariant）
            Assert.Contains(Path.GetFileName(PathOf(@"c:/WORK/project-a", "sess-a")), protectedNames);
            // 交叉组合宁多勿少：A 工作区 × B 会话 id 也算受保护
            Assert.Contains(Path.GetFileName(PathOf(_workspaceA, "sess-b")), protectedNames);
            // 空登记不算
            Assert.DoesNotContain(Path.GetFileName(PathOf(_workspaceA, "")), protectedNames);
        }

        [Fact]
        public void Orphan_name_must_match_hash_shape_and_not_be_reserved()
        {
            var names = ChatHistory.ProtectedFileNames([(_workspaceA, "sess-a")]);

            Assert.False(ChatHistory.IsOrphanName(Path.GetFileName(PathOf(_workspaceA, "sess-a")), names));
            Assert.False(ChatHistory.IsOrphanName("index.json", names));
            Assert.False(ChatHistory.IsOrphanName("lineage.json", names));
            Assert.False(ChatHistory.IsOrphanName("loops.json", names));
            Assert.False(ChatHistory.IsOrphanName("not-a-hash.json", names));
            Assert.False(ChatHistory.IsOrphanName("", names));
            Assert.True(ChatHistory.IsOrphanName("0123456789abcdef.json", names));
        }

        [Fact]
        public void Dry_run_lists_orphans_without_touching_disk()
        {
            // 登记还在的真实会话
            WriteChat(_workspaceA, "registered");
            ChatHistory.Touch(_workspaceA, "registered", "真实会话");
            string registeredFile = PathOf(_workspaceA, "registered");
            SetOld(registeredFile);

            // 真孤儿：磁盘上有文件，但没有任何登记反查到它
            string orphanFile = Path.Combine(_dir, "0123456789abcdef.json");
            File.WriteAllText(orphanFile, "[]", new UTF8Encoding(false));
            SetOld(orphanFile);

            var result = ChatHistory.PruneOrphans(dryRun: true);

            Assert.True(result.DryRun);
            Assert.Contains(result.Orphans, o => o.Path == orphanFile);
            Assert.DoesNotContain(result.Orphans, o => o.Path == registeredFile);
            Assert.True(File.Exists(orphanFile));                 // dry-run 不删
            Assert.True(File.Exists(registeredFile));
            Assert.False(Directory.Exists(Path.Combine(_dir, "pruned-backup"))); // 不建备份目录
            Assert.Single(ChatHistory.Index());                   // 索引没动
        }

        [Fact]
        public void Registered_session_is_never_pruned()
        {
            WriteChat(_workspaceA, "keep-me");
            ChatHistory.Touch(_workspaceA, "keep-me", "要留的会话");
            string registeredFile = PathOf(_workspaceA, "keep-me");
            SetOld(registeredFile);

            var result = ChatHistory.PruneOrphans(dryRun: false, grace: TimeSpan.Zero);

            Assert.Empty(result.Deleted);
            Assert.True(File.Exists(registeredFile));
            Assert.Contains(ChatHistory.Index(), e => e.Id == "keep-me");
        }

        [Fact]
        public void True_orphan_is_moved_to_backup_and_removed()
        {
            WriteChat(_workspaceA, "registered");
            ChatHistory.Touch(_workspaceA, "registered", "真实会话");
            string registeredFile = PathOf(_workspaceA, "registered");
            SetOld(registeredFile);

            string orphanFile = Path.Combine(_dir, "0123456789abcdef.json");
            File.WriteAllText(orphanFile, "[{\"user\":\"x\"}]", new UTF8Encoding(false));
            SetOld(orphanFile);

            string backup = Path.Combine(_dir, "backup-here");
            var result = ChatHistory.PruneOrphans(dryRun: false, backupDir: backup, grace: TimeSpan.Zero);

            Assert.Equal([orphanFile], result.Deleted);
            Assert.False(File.Exists(orphanFile));
            Assert.True(File.Exists(Path.Combine(backup, "0123456789abcdef.json"))); // 有备份，不是硬删
            Assert.Equal(backup, result.BackupDir);
            Assert.True(File.Exists(registeredFile));
            Assert.Contains(ChatHistory.Index(), e => e.Id == "registered");
        }

        [Fact]
        public void Fixed_metadata_files_are_never_pruned()
        {
            WriteChat(_workspaceA, "registered");
            ChatHistory.Touch(_workspaceA, "registered", "真实会话");
            foreach (var name in new[] { "lineage.json", "loops.json", "index.json" })
                File.WriteAllText(Path.Combine(_dir, name), "[]", new UTF8Encoding(false));

            var result = ChatHistory.PruneOrphans(dryRun: true, grace: TimeSpan.Zero);

            Assert.All(result.Orphans, o => Assert.Matches("^[0-9a-f]{16}\\.json$", o.Name));
            Assert.DoesNotContain(result.Orphans, o => o.Name is "lineage.json" or "loops.json" or "index.json");
        }

        [Fact]
        public void File_touched_within_grace_is_skipped()
        {
            // 刚写的哈希文件可能还没登记：宽限期内不算孤儿
            string fresh = Path.Combine(_dir, "fedcba9876543210.json");
            File.WriteAllText(fresh, "[]", new UTF8Encoding(false));

            var within = ChatHistory.PruneOrphans(dryRun: true);
            Assert.DoesNotContain(within.Orphans, o => o.Path == fresh);
            Assert.Contains(fresh, within.Recent);

            var after = ChatHistory.PruneOrphans(dryRun: true, grace: TimeSpan.Zero);
            Assert.Contains(after.Orphans, o => o.Path == fresh);
        }

        [Fact]
        public void Explicit_registrations_protect_without_reading_index()
        {
            string orphanFile = Path.Combine(_dir, "aaaaaaaaaaaaaaaa.json");
            File.WriteAllText(orphanFile, "[]", new UTF8Encoding(false));
            SetOld(orphanFile);

            string registeredFile = PathOf(_workspaceB, "only-registered");
            File.WriteAllText(registeredFile, "[{\"user\":\"u\"}]", new UTF8Encoding(false));
            SetOld(registeredFile);

            var result = ChatHistory.PruneOrphans(dryRun: true, grace: TimeSpan.Zero,
                registrations: [(_workspaceB, "only-registered")]);

            Assert.Contains(result.Orphans, o => o.Path == orphanFile);
            Assert.DoesNotContain(result.Orphans, o => o.Path == registeredFile);
        }
    }
}
