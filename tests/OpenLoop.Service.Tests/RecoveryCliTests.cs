using OpenLoop.Service.Bus;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 命令行恢复（界面起不来时的两条出路）：参数识别与「有没有可退回的上一版本」的判定。
    /// 这两个都是纯逻辑，真正动 backends 的部分只在人工/真实环境验证。
    /// </summary>
    public class RecoveryCliTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "recovery-" + Guid.NewGuid().ToString("N"));

        public RecoveryCliTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        [Theory]
        [InlineData("--recover-rollback", true)]
        [InlineData("-recover-rollback", false)]
        [InlineData("--recover-latest", true)]
        [InlineData("--recover", false)]
        public void IsRequested_recognizes_both_recovery_switches(string flag, bool expected)
            => Assert.Equal(expected, RecoveryCli.IsRequested([flag]));

        [Fact]
        public void IsRequested_ignores_an_empty_command_line()
            => Assert.False(RecoveryCli.IsRequested(null));

        [Fact]
        public void WorkspaceArg_reads_the_path_after_the_flag()
        {
            string path = Path.Combine(_root, "ws");

            Assert.Equal(Path.GetFullPath(path),
                RecoveryCli.WorkspaceArg(["--recover-latest", "--workspace", path]));
            Assert.Equal("", RecoveryCli.WorkspaceArg(["--recover-latest"]));
        }

        [Fact]
        public void RollbackTargets_skips_roles_without_a_usable_previous_archive()
        {
            var store = new VersionStore(_root);

            Assert.Empty(RecoveryCli.RollbackTargets(store));

            // 存档目录没了：不算可退回
            string missing = Path.Combine(_root, "missing");
            WritePrevious(store, BusRoles.A, "0.1.0", missing);
            Assert.Empty(RecoveryCli.RollbackTargets(store));
        }

        [Fact]
        public void RollbackTargets_offers_the_previous_archive_and_skips_the_current_one()
        {
            var store = new VersionStore(_root);
            string previous = Archive(BusRoles.A, "0.1.0");
            string current = Archive(BusRoles.A, "0.1.1");

            // 当前已经是 previous：不该再退回同一份
            store.Activate(BusRoles.A, new VersionEntry { Version = "0.1.1", Dir = current });
            WritePrevious(store, BusRoles.A, "0.1.1", current);
            Assert.Empty(RecoveryCli.RollbackTargets(store));

            // 上一版指向另一份存档：可退回
            WritePrevious(store, BusRoles.A, "0.1.0", previous);
            var targets = RecoveryCli.RollbackTargets(store);
            Assert.Single(targets);
            Assert.Equal(BusRoles.A, targets[0].Role);
            Assert.Equal(previous, targets[0].Entry.Dir);
        }

        private string Archive(string role, string version)
        {
            string dir = Path.Combine(_root, role, version);
            Directory.CreateDirectory(dir);
            File.WriteAllText(VersionStore.ExePath(dir, role), "stub");
            return dir;
        }

        private static void WritePrevious(VersionStore store, string role, string version, string dir)
        {
            var entry = new VersionEntry { Version = version, Dir = dir };
            var all = new Dictionary<string, VersionEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [role] = entry
            };
            File.WriteAllBytes(store.PreviousPath,
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(all, BusProtocol.Json));
        }
    }
}
