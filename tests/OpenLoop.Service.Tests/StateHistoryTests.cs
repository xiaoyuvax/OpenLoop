using System.Diagnostics;
using System.Text;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    [Collection("chat-index")]
    public class StateHistoryTests : IDisposable
    {
        private readonly string _previousRoot;
        private readonly string _previousGit;
        private readonly string _baseDir;
        private readonly string _root;

        public StateHistoryTests()
        {
            _previousRoot = StateHistory.RootOverride;
            _previousGit = StateHistory.GitDirRootOverride;
            _baseDir = Path.Combine(Path.GetTempPath(), "openloop-state-" + Guid.NewGuid().ToString("N")[..12]);
            _root = Path.Combine(_baseDir, "data");
            Directory.CreateDirectory(_root);
            StateHistory.RootOverride = _root;
            StateHistory.GitDirRootOverride = Path.Combine(_baseDir, "git");
        }

        public void Dispose()
        {
            StateHistory.RootOverride = _previousRoot;
            StateHistory.GitDirRootOverride = _previousGit;
            try { Directory.Delete(_baseDir, true); } catch { }
        }

        [Fact]
        public void Snapshot_commits_whitelist_and_excludes_other_files()
        {
            if (!GitAvailable()) return;
            File.WriteAllText(Path.Combine(_root, "settings.json"), "{\"model\":\"a\"}");
            File.WriteAllText(Path.Combine(_root, "loops.json"), "[]");
            Directory.CreateDirectory(Path.Combine(_root, "chats"));
            File.WriteAllText(Path.Combine(_root, "chats", "index.json"), "{}");
            File.WriteAllText(Path.Combine(_root, "bus.key"), "secret");
            File.WriteAllText(Path.Combine(_root, "chats", "session.json"), "{\"turns\":[]}");

            Assert.True(StateHistory.SnapshotNow("test"));

            string tracked = Git("ls-files");
            Assert.Contains("settings.json", tracked);
            Assert.Contains("loops.json", tracked);
            Assert.Contains("chats/index.json", tracked);
            Assert.DoesNotContain("bus.key", tracked);
            Assert.DoesNotContain("session.json", tracked);
            Assert.Equal("{\"model\":\"a\"}", File.ReadAllText(Path.Combine(_root, "settings.json")));
        }

        [Fact]
        public void Second_snapshot_with_no_change_is_a_noop()
        {
            if (!GitAvailable()) return;
            File.WriteAllText(Path.Combine(_root, "settings.json"), "{}");
            Assert.True(StateHistory.SnapshotNow("first"));
            Assert.False(StateHistory.SnapshotNow("second"));
            Assert.Equal("1", Git("rev-list", "--count", "HEAD").Trim());
        }

        [Fact]
        public void Nothing_to_archive_does_not_create_repo()
        {
            Assert.False(StateHistory.SnapshotNow("empty"));
            Assert.False(File.Exists(Path.Combine(_root, ".git")));
        }

        [Fact]
        public void Earlier_good_version_survives_later_corruption()
        {
            if (!GitAvailable()) return;
            string file = Path.Combine(_root, "settings.json");
            string original = "{\r\n  \"a\": 1\r\n}\r\n";
            File.WriteAllText(file, original);
            Assert.True(StateHistory.SnapshotNow("v1"));

            // 存档只记字节、不校验内容：坏版本照样进历史，上一个好版本仍可取回
            File.WriteAllText(file, "{broken");
            Assert.True(StateHistory.SnapshotNow("v2"));

            Assert.Equal(original, Git("show", "HEAD~1:settings.json"));
        }

        [Fact]
        public void TryReadLatestValid_skips_corrupt_newer_commit()
        {
            if (!GitAvailable()) return;
            string file = Path.Combine(_root, "settings.json");
            File.WriteAllText(file, "{\"Model\":\"good\"}");
            Assert.True(StateHistory.SnapshotNow("v1"));
            File.WriteAllText(file, "{broken");
            Assert.True(StateHistory.SnapshotNow("v2"));

            Assert.True(StateHistory.TryReadLatestValid(_root, "settings.json",
                text => text.Contains("\"Model\""), out string content, out string revision));
            Assert.Contains("good", content);
            Assert.False(string.IsNullOrWhiteSpace(revision));
        }

        private static bool GitAvailable()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("--version");
                using var process = Process.Start(psi);
                if (process == null) return false;
                process.WaitForExit(5000);
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private string Git(params string[] args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = _root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            Assert.NotNull(process);
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(15000);
            Assert.True(process.ExitCode == 0, "git " + string.Join(" ", args) + " 失败：" + stderr);
            return stdout;
        }
    }
}
