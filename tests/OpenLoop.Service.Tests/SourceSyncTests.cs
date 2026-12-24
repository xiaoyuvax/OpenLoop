using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>源码版本比较与 Loop 的读写边界（章程 §2/§3）。</summary>
    public class SourceSyncTests
    {
        [Theory]
        [InlineData("0.2.0", "0.1.0", SourceState.Newer)]
        [InlineData("0.1.0", "0.1.0", SourceState.UpToDate)]
        [InlineData("0.0.9", "0.1.0", SourceState.Older)]
        [InlineData("", "0.1.0", SourceState.Unknown)]
        public void Classify_compares_versions(string source, string running, SourceState expected)
            => Assert.Equal(expected, SourceSync.Classify(source, running));

        [Fact]
        public void ParseVersion_reads_the_version_tag()
            => Assert.Equal("0.3.1", SourceSync.ParseVersion("<Project><Version>0.3.1</Version></Project>"));

        [Fact]
        public void ParseVersion_strips_build_metadata_and_prerelease()
        {
            Assert.Equal("0.1.0", SourceSync.ParseVersion("<Version>0.1.0+0636bd3</Version>"));
            Assert.Equal("1.2.3", SourceSync.ParseVersion("1.2.3-preview.4"));
        }

        [Theory]
        [InlineData("0.1.2", "0.1.0", true, "0.1.2")]   // 本地工作树：本地说了算（远端落后不算过旧）
        [InlineData("", "0.1.0", true, "0.1.0")]        // 本地没版本号才回退远端
        [InlineData("0.1.2", "0.1.5", false, "0.1.5")]  // 安装布局：远端更高，说明有更新的源码
        [InlineData("0.1.6", "0.1.5", false, "0.1.6")]  // 安装布局：迭代刚写进工作树的本地号不能被远端旧号盖掉
        [InlineData("0.1.2", "", false, "0.1.2")]       // 远端读不到才回退本地
        public void PickSourceVersion_uses_the_local_working_tree_when_building_from_it(
            string local, string remote, bool localCheckout, string expected)
            => Assert.Equal(expected, SourceSync.PickSourceVersion(local, remote, localCheckout));

        [Theory]
        [InlineData("0.1.2", "0.1.2.0")]
        [InlineData("0.1.2.0", "0.1.2")]
        [InlineData("1.0", "1.0.0")]
        public void SameVersion_ignores_missing_trailing_parts(string left, string right)
        {
            Assert.True(SourceSync.SameVersion(left, right));
            Assert.Equal(SourceState.UpToDate, SourceSync.Classify(left, right));
        }

        [Fact]
        public void LatestCandidates_puts_github_first_then_the_gitee_mirror_once()
        {
            var urls = SourceSync.LatestCandidates();

            Assert.Equal([SourceSync.OpenLoopUrl, SourceSync.OpenLoopBackupUrl], urls);
        }

        [Fact]
        public void Loop_reads_only_its_session_workspace_and_never_writes_other_workspaces()
        {
            string sessionRoot = Path.Combine(Path.GetTempPath(), "loop-workspace-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionRoot);
            string outside = Path.Combine(Path.GetTempPath(), "loop-scope-" + Guid.NewGuid().ToString("N"));
            var (read, write) = LoopScope.Create(sessionWorkspace: sessionRoot);

            Assert.True(read.TryResolve(Path.Combine(sessionRoot, "notes", "a.md"), out _, out _));
            Assert.True(read.TryResolve(Path.Combine(AppPaths.DataRoot, "puppet.key"), out _, out _));
            Assert.False(read.TryResolve(outside, out _, out _));
            Assert.False(write.TryResolve(outside, out _, out _));
            Assert.False(write.TryResolve(Path.Combine(sessionRoot, "notes", "a.md"), out _, out _));
        }

        [Fact]
        public void Loop_allowOutside_opens_other_workspaces_for_read_only()
        {
            string sessionRoot = Path.Combine(Path.GetTempPath(), "loop-workspace-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionRoot);
            string outside = Path.Combine(Path.GetTempPath(), "loop-scope-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(outside);

            // 默认：工作区外不可读（既有边界）
            var (readDeny, _) = LoopScope.Create(sessionWorkspace: sessionRoot);
            Assert.False(readDeny.TryResolve(Path.Combine(outside, "notes", "a.md"), out _, out _));

            // 全局配置许可放开：工作区外可读（本次修复点）
            var (readAllow, _) = LoopScope.Create(sessionWorkspace: sessionRoot, allowOutside: true);
            Assert.True(readAllow.TryResolve(Path.Combine(outside, "notes", "a.md"), out _, out _));
        }

        [Fact]
        public void Missing_source_with_a_package_falls_back_instead_of_failing()
        {
            var spec = new ComponentSpec
            {
                Id = "fctb", Dir = "FastColoredTextBox", PackageId = "Vax-FCTB", PackageVersion = "2.19.0.233"
            };

            var degraded = SourceSync.Unavailable(spec, @"C:\x", "克隆失败：nope");
            Assert.Equal(SourceState.Unknown, degraded.State);
            Assert.Contains("Vax-FCTB", degraded.Detail);
            Assert.Contains("2.19.0.233", degraded.Detail);

            // 没有包兜底就是硬失败：编不过这件事留给用户决定怎么处理
            var failed = SourceSync.Unavailable(spec with { PackageId = "" }, @"C:\x", "克隆失败：nope");
            Assert.Equal(SourceState.Failed, failed.State);
            Assert.DoesNotContain("NuGet", failed.Detail);
        }

        [Fact]
        public void SiblingOf_places_component_next_to_the_source_root()
        {
            string dev = Path.Combine(Path.GetTempPath(), "ol-dev", "OpenLoop");
            Assert.Equal(Path.Combine(Path.GetTempPath(), "ol-dev", "ChatFlow"),
                SourceSync.SiblingOf(dev, "ChatFlow"));
            Assert.Null(SourceSync.SiblingOf(null, "ChatFlow"));
            Assert.Null(SourceSync.SiblingOf("", "ChatFlow"));
        }

        [Fact]
        public void InstallRootOf_steps_out_of_the_worker_subfolder()
        {
            string install = Path.Combine(Path.GetTempPath(), "ol-install");
            Assert.Equal(Path.GetFullPath(install),
                SourceSync.InstallRootOf(Path.Combine(install, "worker")));
            // 不在 worker/ 下就别动：安装根就是 exe 目录
            Assert.Equal(Path.GetFullPath(install),
                SourceSync.InstallRootOf(install));
            Assert.Equal(Path.GetFullPath(Path.Combine(install, "worker", "nested")),
                SourceSync.InstallRootOf(Path.Combine(install, "worker", "nested")));
            // 部署布局：A/I 装在 <安装根>\backends，同样要退一层，否则源码根会算成 backends\src\openloop
            Assert.Equal(Path.GetFullPath(install),
                SourceSync.InstallRootOf(Path.Combine(install, "backends")));
        }

        [Fact]
        public void Loop_writes_dev_component_repos_but_nothing_else_outside()
        {
            string temp = Path.Combine(Path.GetTempPath(), "loop-components-" + Guid.NewGuid().ToString("N"));
            string sibling = Path.Combine(temp, "ChatFlow");
            var (_, write) = LoopScope.Create(writableComponents: [sibling]);

            Assert.True(write.TryResolve(Path.Combine(sibling, "ChatFlow", "ChatMessageRow.cs"), out _, out _));
            Assert.False(write.TryResolve(Path.Combine(temp, "elsewhere", "a.cs"), out _, out _));
        }

        [Fact]
        public void Loop_writes_its_tmp_but_not_evidence_or_binaries()
        {
            var (read, write) = LoopScope.Create();
            string root = LoopScope.SourceRoot;
            string tmp = Path.Combine(root, ".openloop", "tmp", "images", "a.png");

            Assert.True(write.TryResolve(tmp, out _, out _));
            Assert.True(read.TryResolve(tmp, out _, out _));
            Assert.False(write.TryResolve(Path.Combine(root, ".openloop", "loop", "findings.jsonl"), out _, out _));

            string exe = Path.Combine(SourceSync.InstallRoot, "backends", "OpenLoop.A.exe");
            Assert.True(read.TryResolve(exe, out _, out _));
            Assert.False(write.TryResolve(exe, out _, out _));
        }
    }
}
