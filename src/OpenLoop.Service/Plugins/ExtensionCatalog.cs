using System.Text.Json;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Plugins
{
    /// <summary>
    /// 全局安装的挂钩与 MCP 服务端的运行时集合，按工作区激活集过滤。
    ///
    /// 与 <see cref="PluginCatalog"/> 的分工：插件贡献工具与提供商，按工作区目录安装；
    /// 挂钩与 MCP 是**全局安装、按工作区启用**的设施——同一个挂钩程序不存在「这个工作区的版本」，
    /// 只有「这个工作区用不用它」。所以清单只在全局一份（<see cref="ExtensionStore"/>），
    /// 启用与否写在各工作区账本的激活集里（<c>hook.&lt;id&gt;</c> / <c>mcp.&lt;id&gt;</c>）。
    ///
    /// 旧插件清单里的 <c>mcp</c> / <c>hooks</c> 段仍被读入（只读兼容，按 url/command 去重），
    /// 但不出现在插件页；迁移由用户自己决定。
    /// </summary>
    public sealed class ExtensionCatalog : IDisposable
    {
        private readonly List<HookManifest> _hooks = [];
        private readonly List<McpManifest> _mcp = [];
        private readonly Dictionary<string, ProcessToolHook> _hookInstances = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, McpClient> _clients = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _workspace;
        private bool _disposed;

        private ExtensionCatalog(string workspace)
        {
            _workspace = workspace ?? "";
        }

        /// <summary>已激活的挂钩清单（清单顺序）。</summary>
        public IReadOnlyList<HookManifest> ActiveHooks => _hooks;

        /// <summary>已激活的 MCP 服务端（清单顺序）。</summary>
        public IReadOnlyList<McpManifest> McpServers => _mcp;

        /// <summary>
        /// 按激活集装载：<paramref name="activeHooks"/> / <paramref name="activeMcp"/> 里没有的 id 一个都不接。
        /// 传 null 表示「不启用任何」——拿不到激活集时与本轮其余 harness 同口径（全部关闭）。
        /// </summary>
        public static ExtensionCatalog Load(
            string workspace,
            IEnumerable<string> activeHooks,
            IEnumerable<string> activeMcp,
            string hooksRoot = null,
            string mcpRoot = null)
        {
            var catalog = new ExtensionCatalog(workspace);
            var hookIds = Wanted(activeHooks);
            var mcpIds = Wanted(activeMcp);

            if (hookIds.Count > 0)
            {
                foreach (var hook in HookManifest.LoadAll(hooksRoot))
                    if (hookIds.Contains(hook.Id)) catalog._hooks.Add(hook);
                catalog.AddLegacyHooks(hookIds);
            }

            if (mcpIds.Count > 0)
            {
                foreach (var mcp in McpManifest.LoadAll(mcpRoot))
                    if (mcpIds.Contains(mcp.Id)) catalog._mcp.Add(mcp);
                catalog.AddLegacyMcp(mcpIds);
            }

            return catalog;
        }

        /// <summary>激活集里的 <c>hook.&lt;id&gt;</c> / <c>mcp.&lt;id&gt;</c> 去掉前缀后的 id 集合。</summary>
        public static HashSet<string> ActiveIds(ActivationRecord activation, string kind)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (activation?.Features == null) return ids;
            string prefix = kind + ".";
            foreach (var reference in activation.Features)
            {
                string id = reference?.Id;
                if (id == null || !id.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string name = id[prefix.Length..];
                if (name.Length > 0) ids.Add(name);
            }
            return ids;
        }

        private static HashSet<string> Wanted(IEnumerable<string> ids)
            => new((ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>旧插件清单里的 hooks 段：只读兼容，按命令去重（新清单里已有同一个程序就不再列）。</summary>
        private void AddLegacyHooks(HashSet<string> wanted)
        {
            foreach (var manifest in Legacy())
            {
                if (string.IsNullOrWhiteSpace(manifest.Hooks?.Command)) continue;
                if (!wanted.Contains(manifest.Id)) continue;
                // 同一个 id 只留一份：已从旧清单迁到 hook.json 的，不该在这里再挂一遍
                if (_hooks.Any(h => string.Equals(h.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))) continue;
                if (_hooks.Any(h => Same(h.Command, manifest.Hooks.Command, h.Args, manifest.Hooks.Args))) continue;
                _hooks.Add(new HookManifest
                {
                    Id = manifest.Id,
                    Name = manifest.Id,
                    Command = manifest.Hooks.Command,
                    Args = manifest.Hooks.Args ?? [],
                    TimeoutMs = manifest.Hooks.TimeoutMs,
                    Root = manifest.Root
                });
            }
        }

        private void AddLegacyMcp(HashSet<string> wanted)
        {
            foreach (var manifest in Legacy())
            {
                var mcp = manifest.Mcp;
                if (mcp == null || (string.IsNullOrWhiteSpace(mcp.Url) && string.IsNullOrWhiteSpace(mcp.Command))) continue;
                if (!wanted.Contains(manifest.Id)) continue;
                // 同一个 id 只留一份：已迁到 mcp.json 的以新清单为准（改过 url 也不重复挂）
                if (_mcp.Any(m => string.Equals(m.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))) continue;
                if (_mcp.Any(m => Same(m.Url, mcp.Url, m.Args, mcp.Args)
                                  || Same(m.Command, mcp.Command, m.Args, mcp.Args))) continue;
                _mcp.Add(new McpManifest
                {
                    Id = manifest.Id,
                    Name = manifest.Id,
                    Url = mcp.Url,
                    Command = mcp.Command,
                    Args = mcp.Args ?? [],
                    KeyEnv = mcp.KeyEnv,
                    KeyFile = mcp.KeyFile,
                    TimeoutMs = mcp.TimeoutMs,
                    Root = manifest.Root
                });
            }
        }

        private static bool Same(string left, string right, List<string> leftArgs, List<string> rightArgs)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            if (!string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            return string.Join("\u0001", leftArgs ?? []) == string.Join("\u0001", rightArgs ?? []);
        }

        private IEnumerable<PluginManifest> Legacy()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(_workspace))
                roots.Add(Path.Combine(_workspace, ".openloop", "plugins"));
            roots.Add(Path.Combine(AppPaths.DataRoot, "plugins"));

            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                string[] dirs;
                try
                {
                    dirs = Directory.GetDirectories(root);
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"插件目录读不了，已跳过 {root}：{ex.Message}");
                    continue;
                }

                foreach (string dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var manifest = PluginManifest.TryLoad(dir);
                    if (manifest == null || !seen.Add(manifest.Id)) continue;
                    yield return manifest;
                }
            }
        }

        /// <summary>已激活 MCP 服务端贡献的工具；拉不到清单的服务端只记日志，不影响其它工具。</summary>
        public IEnumerable<ITool> Tools()
        {
            foreach (var server in _mcp)
            {
                var client = Client(server);
                foreach (var spec in client.ListTools())
                    yield return new McpTool(client, spec);
            }
        }

        /// <summary>已激活的挂钩（一个清单一个常驻子进程）。</summary>
        public IEnumerable<IToolHook> Hooks()
        {
            foreach (var hook in _hooks)
            {
                if (_hookInstances.TryGetValue(hook.Id, out var instance))
                {
                    yield return instance;
                    continue;
                }

                var created = new ProcessToolHook(hook.ToContribution(), hook.Root, hook.Id);
                _hookInstances[hook.Id] = created;
                yield return created;
            }
        }

        private McpClient Client(McpManifest server)
        {
            if (_clients.TryGetValue(server.Id, out var client)) return client;
            client = new McpClient(server.ToContribution(), _workspace);
            _clients[server.Id] = client;
            return client;
        }

        // ---- 账本侧：把安装的扩展登记成休眠特征，并按安装现状收敛激活集 ----

        /// <summary>把已安装的挂钩 / MCP 登记为特征（不激活）。已存在的 id 跳过。</summary>
        public static void RegisterFeatures(Ledger ledger, string kind, IEnumerable<ExtensionStore.Row> rows)
        {
            if (ledger == null || rows == null) return;
            foreach (var row in rows)
            {
                string id = FeatureId(kind, row.Id);
                if (ledger.FindFeature(id) != null) continue;
                try
                {
                    ledger.AppendFeature(new FeatureRecord
                    {
                        Id = id,
                        Kind = kind,
                        Problem = string.IsNullOrWhiteSpace(row.Target)
                            ? $"{kind} {row.Id}"
                            : $"{kind} {row.Id} · {row.Target}",
                        Payload = JsonSerializer.SerializeToElement(new { name = row.Name, target = row.Target }),
                        Source = "user",
                        CreatedAt = DateTimeOffset.UtcNow.ToString("O")
                    });
                }
                catch (InvalidOperationException)
                {
                    // id 已被并发登记：视为已存在
                }
            }
        }

        /// <summary>
        /// 安装现状收敛激活集：卸载掉的扩展，它的引用从激活集里清掉（否则每轮都报「已卸载」）。
        /// 新装的**不自动启用**——挂钩与 MCP 会跑外部进程 / 连外部端点，装不等于用。
        /// </summary>
        public static void Prune(Ledger ledger, string kind, IEnumerable<ExtensionStore.Row> rows)
        {
            if (ledger?.Current == null) return;
            var installed = new HashSet<string>((rows ?? []).Select(r => FeatureId(kind, r.Id)),
                StringComparer.OrdinalIgnoreCase);
            string prefix = kind + ".";
            var refs = (ledger.Current.Features ?? []).ToList();
            int removed = refs.RemoveAll(r => r?.Id != null
                                               && r.Id.StartsWith(prefix, StringComparison.Ordinal)
                                               && !installed.Contains(r.Id));
            if (removed > 0 && refs.Count > 0)
                ledger.Activate(refs, "user", $"清理已卸载的{KindName(kind)}");
        }

        public static string FeatureId(string kind, string id) => kind + "." + id;

        private static string KindName(string kind) => kind switch
        {
            HarnessObjects.Hook => "挂钩",
            HarnessObjects.Mcp => "MCP",
            _ => kind
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var client in _clients.Values) client.Dispose();
            _clients.Clear();
            foreach (var hook in _hookInstances.Values) hook.Dispose();
            _hookInstances.Clear();
        }
    }
}
