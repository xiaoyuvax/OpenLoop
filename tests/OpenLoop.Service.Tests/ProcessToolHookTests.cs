using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Plugins;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 真进程回归：samples/plugins/fold-hooks 在 before 拒一次、after 折一次。
    /// 没装 Node 的机器直接跳过（与 EchoPluginTests 同一口径）。
    /// </summary>
    public class ProcessToolHookTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "openloop-hooks-" + Guid.NewGuid().ToString("N"));
        private readonly string _workspace;

        public ProcessToolHookTests()
        {
            _workspace = Path.Combine(_root, "ws");
            Directory.CreateDirectory(_workspace);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        /// <summary>把样例钩子装成全局钩子清单（hook.json），返回安装根。</summary>
        private string InstallGlobal()
        {
            string root = Path.Combine(_root, "hooks");
            string target = Path.Combine(root, "fold-hooks");
            Directory.CreateDirectory(target);
            string from = Path.Combine(RepoRoot() ?? "", "samples", "plugins", "fold-hooks");
            foreach (string file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);

            var manifest = PluginManifest.TryLoad(target);
            var args = System.Text.Json.JsonSerializer.Serialize(manifest.Hooks.Args ?? []);
            File.WriteAllText(Path.Combine(target, "hook.json"), $$"""
            {
              "id": "fold-hooks",
              "command": {{System.Text.Json.JsonSerializer.Serialize(manifest.Hooks.Command)}},
              "args": {{args}},
              "timeoutMs": {{manifest.Hooks.TimeoutMs}}
            }
            """);
            return root;
        }

        [Fact]
        public async Task Before_can_deny_and_after_can_fold()
        {
            if (!HasNode()) return;
            string root = InstallGlobal();
            using var catalog = ExtensionCatalog.Load(null, ["fold-hooks"], null, hooksRoot: root);
            var hook = Assert.Single(catalog.Hooks());

            var denied = await hook.BeforeAsync(new ToolHookCall
            {
                Tool = "Grep",
                Args = new Dictionary<string, object> { ["pattern"] = "x", ["path"] = "../外面" }
            }, CancellationToken.None);
            Assert.Equal("钩子拒绝：Grep 的 path 不许越出工作区", denied.DenyReason);

            var allowed = await hook.BeforeAsync(new ToolHookCall
            {
                Tool = "ReadFile",
                Args = new Dictionary<string, object> { ["path"] = "a.cs" }
            }, CancellationToken.None);
            Assert.Null(allowed);

            string longText = new string('a', 150) + "…中间…" + new string('z', 150);
            string folded = await hook.AfterAsync(new ToolHookCall { Tool = "ReadFile" },
                AgentToolResult.Success(longText), CancellationToken.None);

            Assert.NotNull(folded);
            Assert.Contains("钩子折叠", folded);
            Assert.True(folded.Length < longText.Length);
        }

        [Fact]
        public async Task Broken_hook_manifest_does_not_break_catalog()
        {
            string root = Path.Combine(_root, "dead-hooks");
            string dir = Path.Combine(root, "dead-hooks");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "hook.json"),
                """{ "id": "dead-hooks", "command": "definitely-not-a-command" }""");

            using var catalog = ExtensionCatalog.Load(null, ["dead-hooks"], null, hooksRoot: root);
            var hook = catalog.Hooks().Single();
            Assert.Equal("dead-hooks", ((ProcessToolHook)hook).Id);

            // 起不来的钩子当放行，不抛。
            Assert.Null(await hook.BeforeAsync(new ToolHookCall { Tool = "ReadFile" }, CancellationToken.None));
        }

        private static bool HasNode()
        {
            string name = OperatingSystem.IsWindows() ? "node.exe" : "node";
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                if (File.Exists(Path.Combine(dir.Trim('"'), name))) return true;
            }
            return false;
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenLoop.slnx"))) dir = dir.Parent;
            return dir?.FullName;
        }
    }
}
