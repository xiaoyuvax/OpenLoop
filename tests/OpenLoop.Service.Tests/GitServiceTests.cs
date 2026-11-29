using System.Diagnostics;
using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    public class GitServiceTests
    {
        [Fact]
        public void ParsePorcelain_keeps_renames_to_the_new_path_only()
        {
            var files = GitService.ParsePorcelain(" M a.cs\0R  new.cs\0old.cs\0?? b.txt\0");

            Assert.Equal(["a.cs", "new.cs", "b.txt"], files.Select(f => f.Path));
            Assert.Equal("R ", files[1].Status);
        }

        [Fact]
        public void Token_depends_on_the_file_set_not_on_order()
        {
            var one = new List<GitFile> { new() { Status = " M", Path = "a" }, new() { Status = "??", Path = "b" } };
            var two = new List<GitFile> { new() { Status = "??", Path = "b" }, new() { Status = " M", Path = "a" } };
            var changed = new List<GitFile> { new() { Status = " M", Path = "a" } };

            Assert.Equal(GitService.TokenOf(one), GitService.TokenOf(two));
            Assert.NotEqual(GitService.TokenOf(one), GitService.TokenOf(changed));
        }

        [Fact]
        public void Commit_rejects_a_stale_token_and_accepts_the_previewed_one()
        {
            string root = Temp();
            try
            {
                Run(root, "init", "-q");
                Run(root, "config", "user.email", "test@example.com");
                Run(root, "config", "user.name", "test");
                File.WriteAllText(Path.Combine(root, "a.txt"), "1");

                var preview = GitService.ReadRepo("test", root);
                var request = new GitCommitRequest { Message = "test", Tokens = new(StringComparer.OrdinalIgnoreCase) { ["test"] = "stale" } };

                var rejected = GitService.CommitOne("test", root, request);
                Assert.False(rejected.Ok);
                Assert.Contains("重新预览", rejected.Error);

                request.Tokens["test"] = preview.Token;
                var accepted = GitService.CommitOne("test", root, request);
                Assert.True(accepted.Ok, accepted.Error);
                Assert.False(string.IsNullOrWhiteSpace(accepted.Commit));

                Assert.Empty(GitService.ReadRepo("test", root).Files);
            }
            finally
            {
                // git 的对象文件是只读的，直接递归删会被拒绝
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        [Fact]
        public void Commit_refuses_repos_outside_the_whitelist()
        {
            var result = GitService.Commit(new GitCommitRequest
            {
                Repos = ["C:\\Windows"],
                Tokens = new(StringComparer.OrdinalIgnoreCase)
            }, lastRunFailed: false);

            Assert.False(result.Repos.Single().Ok);
            Assert.Contains("白名单", result.Repos.Single().Error);
        }

        [Fact]
        public void CommitOne_skips_staged_deletions_that_no_longer_exist()
        {
            // 删除已跟踪文件后 status --porcelain 给 `D  path`；该路径在工作树里已不存在，
            // 之前把它也塞进 add 的 pathspec 文件会让整个提交失败：
            // "fatal: pathspec '...' did not match any files"。
            string root = Temp();
            try
            {
                Run(root, "init", "-q");
                Run(root, "config", "user.email", "test@example.com");
                Run(root, "config", "user.name", "test");
                string gone = Path.Combine(root, "gone.txt");
                File.WriteAllText(gone, "1");
                Run(root, "add", "-A");
                Run(root, "commit", "-m", "init");
                File.Delete(gone);

                var preview = GitService.ReadRepo("test", root);
                var request = new GitCommitRequest
                {
                    Message = "test",
                    Tokens = new(StringComparer.OrdinalIgnoreCase) { ["test"] = preview.Token }
                };

                var result = GitService.CommitOne("test", root, request);
                Assert.True(result.Ok, result.Error);
            }
            finally
            {
                // git 的对象文件是只读的，直接递归删会被拒绝
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static string Temp()
        {
            string root = Path.Combine(Path.GetTempPath(), "ol-git-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static void Run(string root, params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            process.WaitForExit(30_000);
        }
    }
}
