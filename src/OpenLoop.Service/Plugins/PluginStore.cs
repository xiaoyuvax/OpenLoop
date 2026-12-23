using System.Text.Json;
using System.Text.Json.Nodes;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Plugins
{
    /// <summary>
    /// 插件目录的增删改查：WinForms 设置页与 Web 设置页共用这一份，
    /// 扫描规则与 <see cref="PluginCatalog.Load"/> 一致（工作区优先、同名去重、无效清单跳过）。
    /// 只管清单与 key.txt，不托管插件进程。
    /// </summary>
    public static class PluginStore
    {
        public static string GlobalRoot => PluginCatalog.GlobalRoot;

        /// <summary>新建插件写到哪里：有工作区写工作区，没有就写全局。</summary>
        public static string RootFor(string workspace)
            => string.IsNullOrWhiteSpace(workspace)
                ? GlobalRoot
                : Path.Combine(workspace, ".openloop", "plugins");

        /// <summary>卸载不是直接删：整个目录搬到这儿，需要时捞得回来。</summary>
        public static string TrashRoot => Path.Combine(AppPaths.DataRoot, "plugins-trash");

        /// <summary>列表里的一行；可编辑的那几个字段是原始清单值（<c>{root}</c> 不展开）。</summary>
        public sealed class Row
        {
            public string Name { get; set; }
            public string Id { get; set; }
            public string Version { get; set; }
            public string Kind { get; set; }
            public string From { get; set; }
            public string Directory { get; set; }
            public int Providers { get; set; }
            public int Models { get; set; }
            public string BaseUrl { get; set; }
            public string ModelsUrl { get; set; }
            public string ModelPrefix { get; set; }

            /// <summary>类型：provider（模型）/ tool（工具）/ service（服务）。</summary>
            public string Type { get; set; }

            /// <summary>工具型 / 服务型的编辑预填字段。</summary>
            public string Command { get; set; }
            public List<string> Args { get; set; }
            public int TimeoutMs { get; set; }
            public string UrlPattern { get; set; }
            public string ToolName { get; set; }
            public string ToolDescription { get; set; }
            public string ToolParams { get; set; }
            public bool ToolReadOnly { get; set; }
        }

        public const string TypeProvider = "provider";
        public const string TypeTool = "tool";
        public const string TypeService = "service";

        /// <summary>保存用的那一行。</summary>
        public sealed class Item
        {
            /// <summary>空表示新建（目录名取 Id）。</summary>
            public string Directory { get; set; }
            public string Id { get; set; }
            public string Name { get; set; }
            public string BaseUrl { get; set; }
            public string ModelsUrl { get; set; }
            public string ModelPrefix { get; set; }
            /// <summary>空表示不动现有 key.txt。</summary>
            public string Key { get; set; }
            /// <summary>清单里声明了多少模型（只读，给对话框说明用）。</summary>
            public int Models { get; set; }

            /// <summary>清单里声明的模型 id；null 表示不改 models（编辑对话框）。</summary>
            public List<string> ModelList { get; set; }

            /// <summary>contributions.providers 里的下标（默认第一个）。</summary>
            public int ProviderIndex { get; set; }
            public string ProviderId { get; set; }

            /// <summary>插件类型：provider（模型）/ tool（工具）/ service（服务）；空 = 按现有清单判断。</summary>
            public string Type { get; set; }

            /// <summary>工具型（entry）或服务型（service）的启动命令、参数与超时。</summary>
            public string Command { get; set; }
            public List<string> Args { get; set; }
            public int TimeoutMs { get; set; }

            /// <summary>服务型：从 stdout 里认地址的正则。</summary>
            public string UrlPattern { get; set; }

            /// <summary>工具型：contributions.tools[0] 的字段。</summary>
            public string ToolName { get; set; }
            public string ToolDescription { get; set; }
            public string ToolParams { get; set; }
            public bool ToolReadOnly { get; set; }
        }

        public static List<Row> List(string workspace)
        {
            var rows = new List<Row>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (root, from) in Roots(workspace))
            {
                if (!Directory.Exists(root)) continue;

                List<string> dirs;
                try
                {
                    dirs = [.. Directory.EnumerateDirectories(root)];
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"插件目录读不了，已跳过 {root}：{ex.Message}");
                    continue;
                }

                foreach (string dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var manifest = PluginManifest.TryLoad(dir);
                    if (manifest == null)
                    {
                        AppLog.Warn("插件清单无效：" + dir);
                        continue;
                    }
                    if (!seen.Add(manifest.Id)) continue;
                    // 只有 mcp / hooks 的清单归全局扩展页管，不在插件列表里重复出现
                    if (!PluginCatalog.IsPlugin(manifest)) continue;

                    var items = ReadProviders(dir);
                    var raw = ReadRaw(dir);
                    int providers = manifest.Contributions?.Providers?.Count ?? 0;
                    rows.Add(new Row
                    {
                        Name = string.IsNullOrWhiteSpace(raw.Name) ? manifest.Id : raw.Name.Trim(),
                        Id = manifest.Id,
                        Version = manifest.Version ?? "",
                        Kind = Describe(manifest),
                        From = from,
                        Directory = dir,
                        Providers = providers,
                        Models = items.Sum(i => i.Models),
                        BaseUrl = raw.BaseUrl,
                        ModelsUrl = raw.ModelsUrl,
                        ModelPrefix = raw.ModelPrefix,
                        Type = raw.Type ?? TypeOf(manifest),
                        Command = raw.Command,
                        Args = raw.Args,
                        TimeoutMs = raw.TimeoutMs,
                        UrlPattern = raw.UrlPattern,
                        ToolName = raw.ToolName,
                        ToolDescription = raw.ToolDescription,
                        ToolParams = raw.ToolParams,
                        ToolReadOnly = raw.ToolReadOnly
                    });
                }
            }

            return rows;
        }

        /// <summary>读清单的原始字段（编辑对话框用）：按类型填 provider 或工具/服务字段。</summary>
        public static Item ReadRaw(string dir)
        {
            var item = ReadProviders(dir).FirstOrDefault() ?? new Item { Directory = dir };
            try
            {
                var doc = Parse(File.ReadAllText(Path.Combine(dir, "plugin.json")));
                string type = TypeOf(doc);
                item.Type = type;
                // provider 型的 Name 是 provider 自己的名字；工具/服务型才有清单级 name
                if (type != TypeProvider) item.Name = doc?["name"]?.ToString() ?? item.Name;
                if (type == TypeTool)
                {
                    readEntry(doc?["entry"]);
                }
                else if (type == TypeService)
                {
                    readEntry(doc?["service"]);
                }

                void readEntry(JsonNode node)
                {
                    if (node is not JsonObject obj) return;
                    item.Command = obj["command"]?.ToString() ?? "";
                    item.Args = (obj["args"] as JsonArray)?.Select(a => a?.ToString() ?? "").ToList() ?? [];
                    if (int.TryParse(obj["timeoutMs"]?.ToString(), out int ms)) item.TimeoutMs = ms;
                    item.UrlPattern = obj["urlPattern"]?.ToString() ?? "";
                }

                if (type == TypeTool && doc?["contributions"]?["tools"] is JsonArray { Count: > 0 } tools
                    && tools[0] is JsonObject tool)
                {
                    item.ToolName = tool["name"]?.ToString() ?? "";
                    item.ToolDescription = tool["description"]?.ToString() ?? "";
                    item.ToolParams = tool["params"]?.ToString() ?? "";
                    item.ToolReadOnly = tool["readOnly"] is JsonValue flag
                        && flag.TryGetValue<bool>(out bool ro) && ro;
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"插件清单读不了 {dir}：{ex.Message}");
            }
            return item;
        }

        /// <summary>读清单里全部 provider 的原始字段（模型页按插件提供商逐项管理）。</summary>
        public static List<Item> ReadProviders(string dir)
        {
            var items = new List<Item>();
            try
            {
                var doc = Parse(File.ReadAllText(Path.Combine(dir, "plugin.json")));
                string pluginId = doc?["id"]?.ToString() ?? "";
                if (doc?["contributions"]?["providers"] is not JsonArray providers) return items;

                for (int i = 0; i < providers.Count; i++)
                {
                    if (providers[i] is not JsonObject provider) continue;
                    items.Add(new Item
                    {
                        Directory = dir,
                        Id = pluginId,
                        ProviderIndex = i,
                        ProviderId = provider["id"]?.ToString() ?? "",
                        Name = provider["name"]?.ToString() ?? "",
                        BaseUrl = provider["baseUrl"]?.ToString() ?? "",
                        ModelsUrl = provider["modelsUrl"]?.ToString() ?? "",
                        ModelPrefix = provider["modelPrefix"]?.ToString() ?? "",
                        Models = (provider["models"] as JsonArray)?.Count ?? 0,
                        ModelList = (provider["models"] as JsonArray)?
                            .Select(node => node?.ToString())
                            .Where(id => !string.IsNullOrWhiteSpace(id))
                            .ToList() ?? []
                    });
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"插件清单读不了 {dir}：{ex.Message}");
            }
            return items;
        }

        /// <summary>
        /// 新建或更新插件清单：按 <see cref="Item.Type"/>（空则按现有清单判断）只写那一类贡献，
        /// 清单里别的字段原样写回；返回写入的目录。
        /// </summary>
        public static string Save(string workspace, Item item)
        {
            if (item == null) throw new InvalidOperationException("缺少插件内容");

            string id = (item.Id ?? "").Trim();
            if (id.Length == 0) throw new InvalidOperationException("插件 id 不能为空");
            if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException("插件 id 会当目录名用，不能含路径分隔符等字符");

            string dir;
            if (string.IsNullOrWhiteSpace(item.Directory))
            {
                dir = Path.Combine(RootFor(workspace), id);
                if (Directory.Exists(dir))
                    throw new InvalidOperationException($"{dir} 已存在，换个 id 或去列表里编辑它");
            }
            else
            {
                dir = Checked(item.Directory, workspace)
                      ?? throw new InvalidOperationException("只能改工作区或全局插件目录下的插件");
            }

            string file = Path.Combine(dir, "plugin.json");
            var doc = File.Exists(file) ? Parse(File.ReadAllText(file)) : null;
            string type = item.Type is TypeProvider or TypeTool or TypeService
                ? item.Type
                : doc != null ? TypeOf(doc) : TypeProvider;

            doc ??= Template(type);
            doc["id"] = id;

            switch (type)
            {
                case TypeTool:
                    SaveTool(doc, item);
                    break;
                case TypeService:
                    SaveService(doc, item);
                    SaveProvider(doc, item, id, dir);
                    break;
                default:
                    SaveProvider(doc, item, id, dir);
                    break;
            }

            Directory.CreateDirectory(dir);
            File.WriteAllText(file, doc.ToJsonString(Write));
            return dir;
        }

        private static void SaveProvider(JsonObject doc, Item item, string id, string dir)
        {
            var provider = ProviderAt(doc, item.ProviderIndex);
            if (provider == null)
            {
                if (doc["contributions"] is not JsonObject contributions)
                {
                    contributions = new JsonObject();
                    doc["contributions"] = contributions;
                }
                if (contributions["providers"] is not JsonArray providers)
                {
                    providers = new JsonArray();
                    contributions["providers"] = providers;
                }
                provider = new JsonObject();
                providers.Add(provider);
            }

            if (string.IsNullOrWhiteSpace(provider["id"]?.ToString())) provider["id"] = id;
            Set(provider, "name", item.Name);
            Set(provider, "baseUrl", item.BaseUrl);
            Set(provider, "modelsUrl", item.ModelsUrl);
            Set(provider, "modelPrefix", item.ModelPrefix);

            if (item.ModelList != null)
            {
                var models = new JsonArray();
                foreach (string modelId in item.ModelList
                             .Where(m => !string.IsNullOrWhiteSpace(m))
                             .Select(m => m.Trim())
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                    models.Add(modelId);
                provider["models"] = models;
            }

            string key = (item.Key ?? "").Trim();
            if (key.Length > 0)
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "key.txt"), key);
                provider["keyFile"] = "{root}/key.txt";
            }
        }

        private static void SaveTool(JsonObject doc, Item item)
        {
            Set(doc, "name", item.Name);

            if (doc["entry"] is not JsonObject entry)
            {
                entry = new JsonObject();
                doc["entry"] = entry;
            }
            Set(entry, "command", item.Command);
            SetArgs(entry, item.Args);
            if (item.TimeoutMs > 0) entry["timeoutMs"] = item.TimeoutMs;

            if (doc["contributions"] is not JsonObject contributions)
            {
                contributions = new JsonObject();
                doc["contributions"] = contributions;
            }
            if (contributions["tools"] is not JsonArray { Count: > 0 } tools)
            {
                tools = new JsonArray();
                contributions["tools"] = tools;
            }
            var tool = tools[0] as JsonObject;
            if (tool == null)
            {
                tool = new JsonObject();
                tools[0] = tool;
            }
            Set(tool, "name", item.ToolName);
            Set(tool, "description", item.ToolDescription);
            Set(tool, "params", item.ToolParams);
            if (item.ToolReadOnly) tool["readOnly"] = true;
            else tool.Remove("readOnly");
        }

        private static void SaveService(JsonObject doc, Item item)
        {
            Set(doc, "name", item.Name);

            if (doc["service"] is not JsonObject service)
            {
                service = new JsonObject();
                doc["service"] = service;
            }
            Set(service, "command", item.Command);
            SetArgs(service, item.Args);
            if (item.TimeoutMs > 0) service["timeoutMs"] = item.TimeoutMs;
            Set(service, "urlPattern", item.UrlPattern);
        }

        private static void SetArgs(JsonObject target, List<string> args)
        {
            if (args == null) return;
            var array = new JsonArray();
            foreach (string arg in args.Where(a => !string.IsNullOrWhiteSpace(a)))
                array.Add(arg.Trim());
            target["args"] = array;
        }

        /// <summary>卸载：把目录整个搬进 <see cref="TrashRoot"/>，不是直接抹掉。</summary>
        public static void Remove(string workspace, string dir)
        {
            string full = Checked(dir, workspace)
                          ?? throw new InvalidOperationException("只能卸载工作区或全局插件目录下的插件");
            if (!Directory.Exists(full)) throw new InvalidOperationException("目录不存在：" + full);

            Directory.CreateDirectory(TrashRoot);
            string target = Path.Combine(TrashRoot,
                Path.GetFileName(full) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Move(full, target);
        }

        // ---------------- 内部 ----------------

        private static readonly JsonSerializerOptions Write = new() { WriteIndented = true };
        private static readonly JsonDocumentOptions Read = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static IEnumerable<(string Root, string From)> Roots(string workspace)
        {
            if (!string.IsNullOrWhiteSpace(workspace))
                yield return (Path.Combine(workspace, ".openloop", "plugins"), "工作区");
            yield return (GlobalRoot, "全局");
        }

        /// <summary>目录必须是某一处插件根的直接子目录，否则不许改/删（防止越界写盘）。</summary>
        private static string Checked(string dir, string workspace)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;

            string full;
            try { full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar); }
            catch { return null; }

            foreach (var (root, _) in Roots(workspace))
            {
                string fullRoot;
                try { fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar); }
                catch { continue; }
                if (string.Equals(Path.GetDirectoryName(full), fullRoot, StringComparison.OrdinalIgnoreCase))
                    return full;
            }
            return null;
        }

        private static void Move(string from, string to)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (IOException)
            {
                // 插件根和回收目录不在同一个卷上时 Directory.Move 会拒绝：拷完再删
            }

            Copy(from, to);
            Directory.Delete(from, true);
        }

        private static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.EnumerateFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
            foreach (string dir in Directory.EnumerateDirectories(from))
                Copy(dir, Path.Combine(to, Path.GetFileName(dir)));
        }

        private static JsonObject Parse(string text)
            => JsonNode.Parse(text, null, Read) as JsonObject
               ?? throw new InvalidOperationException("plugin.json 顶层不是对象");

        private static JsonObject ProviderAt(JsonObject doc, int index)
        {
            if (doc?["contributions"] is not JsonObject contributions) return null;
            if (contributions["providers"] is not JsonArray { Count: > 0 } providers) return null;
            if (index <= 0) return providers[0] as JsonObject;
            return index < providers.Count ? providers[index] as JsonObject : null;
        }

        private static JsonObject Template(string type)
        {
            var doc = new JsonObject
            {
                ["id"] = "",
                ["version"] = "1.0.0"
            };
            switch (type)
            {
                case TypeTool:
                    doc["entry"] = new JsonObject
                    {
                        ["command"] = "",
                        ["args"] = new JsonArray()
                    };
                    doc["contributions"] = new JsonObject
                    {
                        ["tools"] = new JsonArray(new JsonObject
                        {
                            ["name"] = "",
                            ["description"] = "",
                            ["params"] = ""
                        })
                    };
                    break;
                case TypeService:
                    doc["service"] = new JsonObject
                    {
                        ["command"] = "",
                        ["args"] = new JsonArray()
                    };
                    doc["contributions"] = new JsonObject
                    {
                        ["providers"] = new JsonArray(new JsonObject
                        {
                            ["id"] = "",
                            ["name"] = "",
                            ["baseUrl"] = "auto",
                            ["models"] = new JsonArray()
                        })
                    };
                    break;
                default:
                    doc["contributions"] = new JsonObject
                    {
                        ["providers"] = new JsonArray(new JsonObject
                        {
                            ["id"] = "",
                            ["name"] = "",
                            ["baseUrl"] = "",
                            ["models"] = new JsonArray()
                        })
                    };
                    break;
            }
            return doc;
        }

        /// <summary>按清单判类型：有工具贡献 → tool；只有服务 + provider（baseUrl auto）→ service；否则 provider。</summary>
        private static string TypeOf(PluginManifest manifest)
            => (manifest.Contributions?.Tools?.Count ?? 0) > 0 ? TypeTool
                : manifest.Service?.Command != null
                    && (manifest.Contributions?.Providers?.Count ?? 0) > 0
                    && (manifest.Contributions?.Providers ?? []).Any(p =>
                        (p.BaseUrl ?? "").StartsWith("auto", StringComparison.OrdinalIgnoreCase))
                        ? TypeService
                        : TypeProvider;

        private static string TypeOf(JsonObject doc)
        {
            if (doc?["contributions"]?["tools"] is JsonArray { Count: > 0 }) return TypeTool;
            if (doc?["service"] is JsonObject
                && doc["contributions"]?["providers"] is JsonArray { Count: > 0 } providers
                && providers.Any(p => ((p as JsonObject)?["baseUrl"]?.ToString() ?? "")
                    .StartsWith("auto", StringComparison.OrdinalIgnoreCase)))
                return TypeService;
            return TypeProvider;
        }

        private static void Set(JsonObject target, string name, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) target.Remove(name);
            else target[name] = value.Trim();
        }

        private static string Describe(PluginManifest manifest)
        {
            var parts = new List<string>();
            int providers = manifest.Contributions?.Providers?.Count ?? 0;
            int tools = manifest.Contributions?.Tools?.Count ?? 0;
            if (providers > 0) parts.Add($"模型 {providers}");
            if (tools > 0) parts.Add($"工具 {tools}");
            if (manifest.Service != null) parts.Add("自带服务");
            return parts.Count == 0 ? "—" : string.Join(" · ", parts);
        }
    }
}
