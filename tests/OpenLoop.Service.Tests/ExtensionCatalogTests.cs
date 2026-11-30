using OpenLoop.Core.Store;
using OpenLoop.Service.Plugins;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 挂钩与 MCP 是全局安装、按工作区激活的：装了什么不重要，激活集里没列的就不接。
    /// 这里用假清单（不真跑进程）验过滤与去重，不联网、不起子进程。
    /// </summary>
    public class ExtensionCatalogTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "openloop-ext-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        private string Install(string kind, string id, string json)
        {
            string dir = Path.Combine(_root, kind, id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, ExtensionStore.FileName(kind)), json);
            return dir;
        }

        private string HookRoot => Path.Combine(_root, HarnessObjects.Hook);
        private string McpRoot => Path.Combine(_root, HarnessObjects.Mcp);

        [Fact]
        public void Only_ids_in_the_activation_set_are_loaded()
        {
            Install(HarnessObjects.Hook, "fold", """{"id":"fold","command":"node","args":["a.js"]}""");
            Install(HarnessObjects.Hook, "other", """{"id":"other","command":"node","args":["b.js"]}""");
            Install(HarnessObjects.Mcp, "puppet", """{"id":"puppet","url":"http://127.0.0.1:9/mcp"}""");

            using var catalog = ExtensionCatalog.Load(null, ["fold"], ["puppet"],
                hooksRoot: HookRoot, mcpRoot: McpRoot);

            Assert.Equal(["fold"], catalog.ActiveHooks.Select(h => h.Id));
            Assert.Equal(["puppet"], catalog.McpServers.Select(m => m.Id));
        }

        [Fact]
        public void Nothing_is_loaded_without_activation()
        {
            Install(HarnessObjects.Hook, "fold", """{"id":"fold","command":"node"}""");
            Install(HarnessObjects.Mcp, "puppet", """{"id":"puppet","url":"http://127.0.0.1:9/mcp"}""");

            using var catalog = ExtensionCatalog.Load(null, null, null,
                hooksRoot: HookRoot, mcpRoot: McpRoot);

            Assert.Empty(catalog.ActiveHooks);
            Assert.Empty(catalog.McpServers);
            Assert.Empty(catalog.Tools());
            Assert.Empty(catalog.Hooks());
        }

        [Fact]
        public void Activation_ids_come_from_the_ledger_prefix()
        {
            var activation = new ActivationRecord
            {
                Version = 1,
                Features =
                [
                    new FeatureRef { Id = "hook.fold" },
                    new FeatureRef { Id = "mcp.puppet" },
                    new FeatureRef { Id = "limit.steps" },
                    new FeatureRef { Id = "hook." }
                ]
            };

            Assert.Equal(["fold"], ExtensionCatalog.ActiveIds(activation, HarnessObjects.Hook));
            Assert.Equal(["puppet"], ExtensionCatalog.ActiveIds(activation, HarnessObjects.Mcp));
            Assert.Empty(ExtensionCatalog.ActiveIds(null, HarnessObjects.Hook));
        }

        [Fact]
        public void Store_writes_an_independent_manifest_and_rejects_paths_outside_the_root()
        {
            string root = McpRoot;
            string dir = ExtensionStore.Save(HarnessObjects.Mcp, new ExtensionStore.Row
            {
                Id = "puppet",
                Name = "Puppet",
                Url = "http://127.0.0.1:19190/mcp",
                KeyEnv = "PUPPET_KEY",
                TimeoutMs = 1234
            }, root);

            // 只写清单，不带 args / command（url 与 command 二选一）
            string text = File.ReadAllText(Path.Combine(dir, "mcp.json"));
            Assert.Contains("\"url\"", text);
            Assert.DoesNotContain("\"command\"", text);

            var row = Assert.Single(ExtensionStore.List(HarnessObjects.Mcp, root));
            Assert.Equal("puppet", row.Id);
            Assert.Equal(1234, row.TimeoutMs);
            Assert.Equal("http://127.0.0.1:19190/mcp", row.Target);

            Assert.Throws<InvalidOperationException>(() =>
                ExtensionStore.Remove(HarnessObjects.Mcp, Path.Combine(_root, "elsewhere"), root));
        }

        [Fact]
        public void Hook_without_a_command_is_rejected()
        {
            Assert.Throws<InvalidOperationException>(() =>
                ExtensionStore.Save(HarnessObjects.Hook, new ExtensionStore.Row { Id = "fold" }, HookRoot));
        }
    }
}
