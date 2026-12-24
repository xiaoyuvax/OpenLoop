using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Plugins
{
    /// <summary>
    /// 工作区 + 用户级插件目录的清单集合。工作区同名插件优先，清单无效的目录跳过。
    /// 只读清单不启动进程；第一次调用工具时才拉起，运行结束 Dispose 收摊。
    /// </summary>
    public sealed class PluginCatalog : IDisposable
    {
        private readonly List<PluginManifest> _plugins;
        private readonly Dictionary<string, PluginHost> _hosts = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        private PluginCatalog(string workspace, List<PluginManifest> plugins)
        {
            Workspace = workspace ?? "";
            _plugins = plugins;
        }

        public string Workspace { get; }
        public IReadOnlyList<PluginManifest> Plugins => _plugins;

        /// <summary>
        /// 这个清单还算不算「插件」：有工具或提供商贡献才算。
        /// 只有 <c>mcp</c> / <c>hooks</c> 段的清单属于全局安装的扩展（见 <see cref="ExtensionCatalog"/>），
        /// 不再列进插件页、也不在这里起进程。
        /// </summary>
        public static bool IsPlugin(PluginManifest manifest)
            => manifest != null
               && ((manifest.Contributions?.Tools?.Count ?? 0) > 0
                   || (manifest.Contributions?.Providers?.Count ?? 0) > 0);

        public static string GlobalRoot
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT");
                return string.IsNullOrWhiteSpace(custom)
                    ? Path.Combine(AppPaths.DataRoot, "plugins")
                    : Path.GetFullPath(custom);
            }
        }

        private sealed class CachedCatalog
        {
            public string Fingerprint;
            public List<PluginManifest> Plugins;
        }

        private static readonly object CacheGate = new();
        private static readonly Dictionary<string, CachedCatalog> Cached = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, (DateTimeOffset At, string Fingerprint)> FingerprintMemo =
            new(StringComparer.Ordinal);
        private static readonly TimeSpan FingerprintTtl = TimeSpan.FromMilliseconds(1500);

        /// <summary>
        /// 指纹结果本身也按 1.5 秒缓存：一次下拉重建会对每个模型调 BareModel → Load → Fingerprint，
        /// 每次都扫一遍插件目录 + stat 每个 plugin.json 是主要耗时（实测 606 个模型 421ms，其中几乎全在这里）。
        /// 1.5 秒内复用同一份指纹（清单改动最迟 1.5 秒后生效），换版/装插件后首次读取仍会重扫。
        /// </summary>
        private static string Fingerprint(string workspace, string globalRoot, bool includeGlobal)
        {
            string memoKey = (workspace ?? "") + "\u001f" + (globalRoot ?? "") + "\u001f" + includeGlobal;
            lock (CacheGate)
            {
                if (FingerprintMemo.TryGetValue(memoKey, out var memo)
                    && DateTimeOffset.UtcNow - memo.At < FingerprintTtl)
                    return memo.Fingerprint;
            }

            string computed = ComputeFingerprint(workspace, globalRoot, includeGlobal);
            lock (CacheGate) FingerprintMemo[memoKey] = (DateTimeOffset.UtcNow, computed);
            return computed;
        }

        private static string ComputeFingerprint(string workspace, string globalRoot, bool includeGlobal)
        {
            var builder = new StringBuilder();
            try
            {
                foreach (string root in Roots(workspace, globalRoot, includeGlobal))
                {
                    builder.Append(root).Append('\u001e');
                    if (!Directory.Exists(root)) continue;
                    var dirs = Directory.GetDirectories(root);
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    foreach (string dir in dirs)
                    {
                        string file = Path.Combine(dir, "plugin.json");
                        var info = new FileInfo(file);
                        builder.Append(Path.GetFileName(dir)).Append('\u001d');
                        if (!info.Exists) continue;
                        builder.Append(info.LastWriteTimeUtc.Ticks).Append(':').Append(info.Length).Append('\u001d');
                    }
                    builder.Append('\u001e');
                }
            }
            catch
            {
                // 指纹读不出来就不走缓存，按老路重读
                return null;
            }
            return builder.ToString();
        }

        public static PluginCatalog Load(string workspace, string globalRoot = null, bool includeGlobal = true)
        {
            var found = new List<PluginManifest>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string cacheKey = (workspace ?? "") + "\u001f" + (globalRoot ?? "") + "\u001f" + includeGlobal;
            string fingerprint = Fingerprint(workspace, globalRoot, includeGlobal);
            lock (CacheGate)
            {
                if (fingerprint != null && Cached.TryGetValue(cacheKey, out var cached)
                    && cached.Fingerprint == fingerprint)
                    return new PluginCatalog(workspace, cached.Plugins);
            }

            foreach (string root in Roots(workspace, globalRoot, includeGlobal))
            {
                if (!Directory.Exists(root)) continue;

                List<string> dirs;
                try
                {
                    dirs = Directory.EnumerateDirectories(root).ToList();
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"插件目录读不了，已跳过 {root}：{ex.Message}");
                    continue;
                }

                foreach (string dir in dirs)
                {
                    var manifest = PluginManifest.TryLoad(dir);
                    if (manifest == null)
                    {
                        AppLog.Warn("插件清单无效，已跳过：" + dir);
                        continue;
                    }
                    if (!ids.Add(manifest.Id)) continue;
                    // 只有 mcp / hooks 的清单不再是插件：它们走全局安装的 hooks\ / mcp\ 目录
                    //（旧清单仍被 ExtensionCatalog 只读兼容，见那里的说明）
                    if (!IsPlugin(manifest)) continue;
                    found.Add(manifest);

                    // 清单声明的窗口：静态模型（/models 里没有或没报窗口）靠它，免得落回默认值
                    foreach (var provider in manifest.Contributions?.Providers ?? [])
                        ModelWindows.Declare(provider.ModelPrefix, provider.Models, provider.ContextWindow);
                }
            }

            if (fingerprint != null)
            {
                lock (CacheGate) Cached[cacheKey] = new CachedCatalog { Fingerprint = fingerprint, Plugins = found };
            }
            return new PluginCatalog(workspace, found);
        }

        /// <summary>
        /// 按工作区 Harness 装配：工作区插件总在，全局插件看账本 limit.global_plugins。
        /// Worker 与 Loop 共用这一条，不要各自拼目录。
        /// </summary>
        public static PluginCatalog For(string workspace, AgentPolicy policy)
            => Load(workspace, includeGlobal: policy?.GlobalPlugins ?? true);

        /// <summary>
        /// 解析 provider 的地址：字面量直接用；写 <c>auto</c> 表示「用这个插件自己的服务」
        /// （清单里 <c>service</c> 描述怎么起、怎么从 stdout 认地址）。
        /// </summary>
        private string Endpoint(PluginManifest plugin, PluginProviderContribution provider, string suffix,
            bool start = false)
        {
            string value = suffix == null ? provider.BaseUrl : provider.ModelsUrl;
            if (string.IsNullOrWhiteSpace(value)) return value;

            bool isAuto = value.Equals("auto", StringComparison.OrdinalIgnoreCase);
            bool isAutoPath = value.StartsWith("auto/", StringComparison.OrdinalIgnoreCase);
            if (!isAuto && !isAutoPath) return value;

            // 真要用它（发一轮对话）才允许阻塞等握手；列清单/填下拉走后台预热
            string baseUrl = start
                ? LocalServices.BaseUrl(plugin.Id, plugin.Service, Workspace, plugin.Root)
                : WarmAndKnown(plugin);
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;
            if (isAutoPath) return baseUrl + value[4..];
            return baseUrl + (suffix ?? "/v1");
        }

        /// <summary>界面路径：服务没起就在后台起，这一轮先不列它的模型。</summary>
        private string WarmAndKnown(PluginManifest plugin)
        {
            LocalServices.Warm(plugin.Id, plugin.Service, Workspace, plugin.Root);
            return LocalServices.Known(plugin.Id);
        }

        /// <summary>按模型名找贡献了它的提供商（工作区优先）：先看清单 models，再看 modelsUrl 拉到的目录。</summary>
        public bool TryProvider(string model, out PluginProviderContribution provider)
        {
            string id = model?.Trim();
            provider = null;
            if (string.IsNullOrEmpty(id)) return false;

            foreach (var plugin in _plugins)
            {
                foreach (var candidate in plugin.Contributions?.Providers ?? [])
                {
                    string prefix = candidate.ModelPrefix ?? "";
                    bool byPrefix = prefix.Length > 0 && id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                    string bare = byPrefix ? id[prefix.Length..] : id;

                    bool declared = (candidate.Models ?? [])
                        .Any(m => string.Equals(m, bare, StringComparison.OrdinalIgnoreCase));
                    // 前缀就是归属声明：认得前缀就归它，哪怕模型目录还没拉到（服务刚起、目录为空）
                    bool discovered = !byPrefix && !declared && !string.IsNullOrWhiteSpace(candidate.ModelsUrl) &&
                        Discover(Endpoint(plugin, candidate, "/v1/models", start: true), candidate.ResolveKey(), wait: true)
                            .Any(m => string.Equals(m, bare, StringComparison.OrdinalIgnoreCase));
                    if (!byPrefix && !declared && !discovered) continue;

                    string baseUrl = Endpoint(plugin, candidate, null, start: true);
                    if (string.IsNullOrWhiteSpace(baseUrl))
                    {
                        AppLog.Warn($"服务型插件 {plugin.Id} 没有就绪，模型 {id} 用不了");
                        candidate.BaseUrl = "";
                        provider = candidate;
                        return true;
                    }

                    candidate.BaseUrl = baseUrl;
                    provider = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>所有 provider 贡献的模型 id（含发现结果、带界面前缀），给模型选择器用。</summary>
        public IReadOnlyList<string> Models()
        {
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var plugin in _plugins)
            {
                foreach (var provider in plugin.Contributions?.Providers ?? [])
                {
                    foreach (string id in All(plugin, provider))
                        if (!string.IsNullOrWhiteSpace(id) && seen.Add(id)) ids.Add(id);
                }
            }
            return ids;
        }

        /// <summary>某个 provider 的完整模型清单（声明的 + modelsUrl 拉到的，统一加界面前缀）。</summary>
        private IEnumerable<string> All(PluginManifest plugin, PluginProviderContribution provider)
        {
            string prefix = provider.ModelPrefix ?? "";
            return (provider.Models ?? [])
                .Concat(Discover(Endpoint(plugin, provider, "/v1/models"), provider.ResolveKey()))
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? id : prefix + id);
        }

        /// <summary>后台还有服务预热或模型目录刷新在跑：界面填完下拉后据此决定要不要过一会儿重填。</summary>
        public static bool AnyPending
        {
            get
            {
                if (LocalServices.AnyStarting) return true;
                lock (DiscoveryLock) return Discovering.Count > 0;
            }
        }

        /// <summary>给提供商下拉用的分组：插件声明的 provider 名 + 它的模型，选中后只列这些模型。</summary>
        public IReadOnlyList<(string Name, List<string> Models)> ProviderGroups()
        {
            var groups = new List<(string, List<string>)>();
            foreach (var plugin in _plugins)
            {
                foreach (var provider in plugin.Contributions?.Providers ?? [])
                {
                    var ids = All(plugin, provider)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (ids.Count == 0) continue;
                    groups.Add((string.IsNullOrWhiteSpace(provider.Name) ? provider.Id : provider.Name, ids));
                }
            }
            return groups;
        }

        /// <summary>
        /// 设置页「模型」用的一行：插件名 + 贡献的 provider，带上原始清单字段（回写用）与解析后的地址/模型。
        /// Key 只在内存里给拉取/测试用，界面不要回传。
        /// </summary>
        public sealed class PluginProviderEntry
        {
            public string PluginId { get; set; }
            public string PluginName { get; set; }
            public string DisplayName { get; set; }
            public string Directory { get; set; }
            public int Index { get; set; }
            public string ProviderId { get; set; }
            public string Name { get; set; }
            public string BaseUrl { get; set; }
            public string ModelsUrl { get; set; }
            public string ModelPrefix { get; set; }
            public string ResolvedBaseUrl { get; set; }
            public bool Ready { get; set; }
            public string Key { get; set; }
            /// <summary>清单里声明的模型（不含 modelsUrl 发现）；写回 plugin.json 时用它区分。</summary>
            public List<string> Declared { get; set; } = [];
            public List<string> Models { get; set; } = [];
        }

        public IReadOnlyList<PluginProviderEntry> ProviderEntries()
        {
            var entries = new List<PluginProviderEntry>();
            foreach (var plugin in _plugins)
            {
                var raw = PluginStore.ReadProviders(plugin.Root);
                var providers = plugin.Contributions?.Providers ?? [];
                for (int i = 0; i < providers.Count; i++)
                {
                    var provider = providers[i];
                    var item = raw.FirstOrDefault(r => r.ProviderIndex == i);
                    string resolved = Endpoint(plugin, provider, null) ?? "";
                    string pluginName = string.IsNullOrWhiteSpace(plugin.Name) ? plugin.Id : plugin.Name.Trim();
                    string providerName = string.IsNullOrWhiteSpace(item?.Name) ? provider.Name : item.Name;
                    string label = string.IsNullOrWhiteSpace(providerName)
                                    || string.Equals(providerName, pluginName, StringComparison.OrdinalIgnoreCase)
                        ? pluginName
                        : pluginName + " · " + providerName;
                    entries.Add(new PluginProviderEntry
                    {
                        PluginId = plugin.Id,
                        PluginName = pluginName,
                        DisplayName = label + "（插件）",
                        Directory = plugin.Root,
                        Index = i,
                        ProviderId = item?.ProviderId ?? provider.Id,
                        Name = providerName,
                        BaseUrl = item?.BaseUrl ?? provider.BaseUrl,
                        ModelsUrl = item?.ModelsUrl ?? provider.ModelsUrl,
                        ModelPrefix = item?.ModelPrefix ?? provider.ModelPrefix,
                        ResolvedBaseUrl = resolved,
                        Ready = !string.IsNullOrWhiteSpace(resolved),
                        Key = provider.ResolveKey(),
                        Declared = (item?.ModelList ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                        Models = All(plugin, provider).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    });
                }
            }
            return entries;
        }

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
        private static readonly object DiscoveryLock = new();
        private static readonly Dictionary<string, (DateTimeOffset At, List<string> Ids)> Discovered =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Discovering = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan DiscoveryTtl = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan EmptyDiscoveryTtl = TimeSpan.FromSeconds(20);

        /// <summary>
        /// 拉一次 <c>/v1/models</c>；失败也缓存（空清单），免得每次调用都等超时。
        /// <paramref name="wait"/> 为假时（界面路径）只给缓存，过期就后台刷，绝不在调用方线程上等 HTTP。
        /// </summary>
        private static List<string> Discover(string url, string key, bool wait = false)
        {
            if (string.IsNullOrWhiteSpace(url)) return [];

            lock (DiscoveryLock)
            {
                if (Discovered.TryGetValue(url, out var cached) &&
                    DateTimeOffset.Now - cached.At < (cached.Ids.Count == 0 ? EmptyDiscoveryTtl : DiscoveryTtl))
                    return cached.Ids;
            }

            if (wait) Fetch(url, key);

            // 界面路径（列模型、填下拉）不能等 HTTP：过期就后台刷，先给旧值，没有就空
            else WarmDiscovery(url, key);

            lock (DiscoveryLock)
                return Discovered.TryGetValue(url, out var stale) ? stale.Ids : [];
        }

        /// <summary>
        /// 只读已缓存的目录（不发 HTTP、不读密钥文件、不触发后台刷新）：热路径匹配用。
        /// 缓存没有或已过期就返回空——刷新交给界面路径的 Discover(…, wait:false)。
        /// </summary>
        private static List<string> CachedDiscovery(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return [];
            lock (DiscoveryLock)
            {
                if (Discovered.TryGetValue(url, out var cached) &&
                    DateTimeOffset.Now - cached.At < (cached.Ids.Count == 0 ? EmptyDiscoveryTtl : DiscoveryTtl))
                    return cached.Ids;
                return [];
            }
        }

        /// <summary>后台刷新某个模型目录（同一地址只刷一份）。</summary>
        private static void WarmDiscovery(string url, string key)
        {
            lock (DiscoveryLock)
            {
                if (!Discovering.Add(url)) return;
            }

            _ = Task.Run(() =>
            {
                try { Fetch(url, key); }
                catch (Exception ex) { AppLog.Warn($"插件模型目录刷新失败：{url} {ex.Message}"); }
                finally { lock (DiscoveryLock) Discovering.Remove(url); }
            });
        }

        private static void Fetch(string url, string key)
        {
            var ids = new List<string>();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(key))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = Http.Send(request);
                if (response.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(response.Content.ReadAsStringAsync()
                        .ConfigureAwait(false).GetAwaiter().GetResult());
                    if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                        foreach (var item in data.EnumerateArray())
                            if (item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                            {
                                ids.Add(id.GetString());
                                ModelWindows.Report(id.GetString(), ModelWindows.Read(item));
                            }
                }
                else
                {
                    AppLog.Warn($"插件模型目录不可用：{url} HTTP {(int)response.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"插件模型目录不可用：{url} {ex.Message}");
            }

            lock (DiscoveryLock) Discovered[url] = (DateTimeOffset.Now, ids);
        }

        /// <summary>
        /// 只按清单静态归属找 provider（模型前缀或清单声明的模型）：读清单、不发 HTTP、不起子进程、不等握手。
        /// 界面热路径（<c>AppSettings.BareModel</c> / <c>EndpointFor</c>）走这条：一次下拉重建会对每个模型调一次，
        /// 走 <see cref="TryProvider(string, out PluginProviderContribution)"/> 会在调用线程上同步拉 modelsUrl
        /// （3 秒超时）或起插件服务（最长 timeoutMs），一次填表把 UI 线程卡住几十秒。
        /// 完整解析（含 modelsUrl 发现）留给 <see cref="TryProvider(string, out PluginProviderContribution)"/>。
        /// </summary>
        /// <summary>
        /// 静态归属表的一行：插件 + 它的 provider 贡献 + 解析好的前缀/声明模型/目录地址。
        /// 热路径按指纹复用整张表，逐模型匹配不再 Load 清单、不再逐次解析 modelsUrl（那会每次 File.Exists/锁 Gate）。
        /// </summary>
        private sealed class ProviderBinding
        {
            public PluginManifest Plugin;
            public PluginProviderContribution Provider;
            public string Prefix;
            public HashSet<string> Models;
            public string ModelsUrl;
            /// <summary>解析好的接口地址（auto 端点取已知实例并后台预热，不启动进程）。</summary>
            public string BaseUrl;
        }

        private static readonly Dictionary<string, (string Fingerprint, List<ProviderBinding> Bindings)> BindingCache =
            new(StringComparer.Ordinal);

        private static List<ProviderBinding> Bindings(string workspace, string globalRoot)
        {
            string key = (workspace ?? "") + "\u001f" + (globalRoot ?? "");
            string fingerprint = Fingerprint(workspace, globalRoot, includeGlobal: true);
            if (fingerprint != null)
            {
                lock (CacheGate)
                {
                    if (BindingCache.TryGetValue(key, out var hit) && hit.Fingerprint == fingerprint)
                        return hit.Bindings;
                }
            }

            var list = new List<ProviderBinding>();
            using (var catalog = Load(workspace, globalRoot))
            {
                foreach (var plugin in catalog._plugins)
                {
                    foreach (var provider in plugin.Contributions?.Providers ?? [])
                    {
                        list.Add(new ProviderBinding
                        {
                            Plugin = plugin,
                            Provider = provider,
                            Prefix = provider.ModelPrefix ?? "",
                            Models = new HashSet<string>(provider.Models ?? [], StringComparer.OrdinalIgnoreCase),
                            // 只解析一次（auto 端点取已知实例并后台预热），绝不启动进程
                            ModelsUrl = string.IsNullOrWhiteSpace(provider.ModelsUrl)
                                ? null
                                : catalog.Endpoint(plugin, provider, "/v1/models"),
                            BaseUrl = catalog.Endpoint(plugin, provider, null)
                        });
                    }
                }
            }
            if (fingerprint != null)
            {
                lock (CacheGate) BindingCache[key] = (fingerprint, list);
            }
            return list;
        }

        public static bool TryDeclaredProvider(string workspace, string model, out PluginProviderContribution provider,
            string globalRoot = null, bool resolveEndpoint = false)
        {
            provider = null;
            string id = model?.Trim();
            if (string.IsNullOrEmpty(id)) return false;

            foreach (var binding in Bindings(workspace, globalRoot))
            {
                string prefix = binding.Prefix;
                bool byPrefix = prefix.Length > 0 && id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                string bare = byPrefix ? id[prefix.Length..] : id;
                bool declared = binding.Models.Contains(bare);
                bool discovered = !byPrefix && !declared && binding.ModelsUrl != null
                    && CachedDiscovery(binding.ModelsUrl)
                        .Any(m => string.Equals(m, bare, StringComparison.OrdinalIgnoreCase));
                if (!byPrefix && !declared && !discovered) continue;

                if (resolveEndpoint) binding.Provider.BaseUrl = binding.BaseUrl ?? "";
                provider = binding.Provider;
                return true;
            }
            return false;
        }

        /// <summary>静态归属匹配（前缀 / 清单声明 / 已缓存的 modelsUrl 目录）；<paramref name="resolveEndpoint"/> 为真时补上地址（auto 只取已知实例，后台预热）。</summary>
        public bool TryDeclaredProvider(string model, out PluginProviderContribution provider,
            bool resolveEndpoint = false)
        {
            string id = model?.Trim();
            provider = null;
            if (string.IsNullOrEmpty(id)) return false;

            foreach (var plugin in _plugins)
            {
                foreach (var candidate in plugin.Contributions?.Providers ?? [])
                {
                    string prefix = candidate.ModelPrefix ?? "";
                    bool byPrefix = prefix.Length > 0 && id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                    string bare = byPrefix ? id[prefix.Length..] : id;
                    bool declared = (candidate.Models ?? [])
                        .Any(m => string.Equals(m, bare, StringComparison.OrdinalIgnoreCase));
                    // 只读已缓存的目录，绝不在这里等 HTTP、起服务、读密钥文件：
                    // 非插件模型（下拉里 400 个）每个都会走到这里，旧写法每次都 ResolveKey（读盘+解析 JSON）
                    // 并触发后台刷新，一次下拉重建就是几百次磁盘读（F-c9f510ea）。
                    string modelsUrl = !byPrefix && !declared && !string.IsNullOrWhiteSpace(candidate.ModelsUrl)
                        ? Endpoint(plugin, candidate, "/v1/models")
                        : null;
                    bool discovered = modelsUrl != null && CachedDiscovery(modelsUrl)
                        .Any(m => string.Equals(m, bare, StringComparison.OrdinalIgnoreCase));
                    if (!byPrefix && !declared && !discovered) continue;

                    if (resolveEndpoint) candidate.BaseUrl = Endpoint(plugin, candidate, null) ?? "";
                    provider = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>一次查询用：读清单、找模型，不启动任何进程。</summary>
        public static bool TryProvider(string workspace, string model, out PluginProviderContribution provider,
            string globalRoot = null)
        {
            using var catalog = Load(workspace, globalRoot);
            return catalog.TryProvider(model, out provider);
        }

        public IEnumerable<ITool> Tools()
        {
            foreach (var plugin in _plugins)
            {
                foreach (var spec in plugin.Contributions?.Tools ?? [])
                {
                    if (string.IsNullOrWhiteSpace(spec.Name)) continue;
                    yield return new PluginTool(plugin, spec, Host(plugin), Workspace);
                }
            }
        }

        private PluginHost Host(PluginManifest plugin)
        {
            if (_hosts.TryGetValue(plugin.Id, out var host)) return host;
            host = new PluginHost(plugin);
            _hosts[plugin.Id] = host;
            return host;
        }

        private static IEnumerable<string> Roots(string workspace, string globalRoot, bool includeGlobal)
        {
            if (!string.IsNullOrWhiteSpace(workspace))
                yield return Path.Combine(workspace, ".openloop", "plugins");
            if (includeGlobal) yield return globalRoot ?? GlobalRoot;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var host in _hosts.Values) host.Dispose();
            _hosts.Clear();
        }
    }

    /// <summary>把一次工具调用转给插件进程；宿主不认识具体工具，只转发。</summary>
    public sealed class PluginTool : ITool
    {
        private readonly PluginToolContribution _spec;
        private readonly PluginHost _host;
        private readonly string _workspace;

        public PluginTool(PluginManifest plugin, PluginToolContribution spec, PluginHost host, string workspace)
        {
            _spec = spec;
            _host = host;
            _workspace = workspace ?? "";
        }

        public string Name => _spec.Name;
        public string Description => _spec.Description ?? "";
        public string ParamsSchema => _spec.Params ?? "";
        public bool IsReadOnly => _spec.ReadOnly;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
            => _host.CallToolAsync(_spec.Name, args.Raw, _workspace, ct);
    }
}
