using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenLoop.Core.Store;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Plugins
{
    /// <summary>
    /// 全局安装的扩展：钩子（<c>hooks/&lt;id&gt;/hook.json</c>）与 MCP（<c>mcp/&lt;id&gt;/mcp.json</c>）。
    /// 与插件不同，它们**没有工作区副本**——一个钩子程序、一个 MCP 端点不存在「这个工作区的版本」，
    /// 只有「这个工作区用不用它」；启停由各工作区的激活集决定（<c>hook.&lt;id&gt;</c> / <c>mcp.&lt;id&gt;</c>）。
    /// 这里只管清单的增删改查，不托管进程。
    /// </summary>
    public static class ExtensionStore
    {
        public static string RootFor(string kind)
            => string.Equals(kind, HarnessObjects.Hook, StringComparison.Ordinal)
                ? AppPaths.HooksRoot
                : AppPaths.McpRoot;

        /// <summary>卸载不是直接删：整个目录搬到这儿，需要时捞得回来（与插件回收目录同一套路）。</summary>
        public static string TrashRoot(string kind, string root = null) => (root ?? RootFor(kind)) + "-trash";

        public static string FileName(string kind)
            => string.Equals(kind, HarnessObjects.Hook, StringComparison.Ordinal) ? "hook.json" : "mcp.json";

        /// <summary>列表里的一行，也是保存用的那一行（编辑对话框直接改它）。</summary>
        public sealed class Row
        {
            /// <summary>空表示新建（目录名取 Id）。</summary>
            public string Directory { get; set; }
            public string Id { get; set; }
            public string Name { get; set; }

            /// <summary>MCP：Streamable HTTP 地址（与 Command 二选一）。</summary>
            public string Url { get; set; }

            /// <summary>钩子：要跑的程序；MCP stdio：启动命令。</summary>
            public string Command { get; set; }

            public List<string> Args { get; set; } = [];

            /// <summary>MCP：密钥环境变量 / 密钥文件（二选一，可都不填）。</summary>
            public string KeyEnv { get; set; }
            public string KeyFile { get; set; }

            /// <summary>单次调用上限（毫秒）；钩子默认 5 秒、MCP 默认 60 秒。</summary>
            public int TimeoutMs { get; set; }

            /// <summary>给人看的一行（表格「地址 / 命令」列）。</summary>
            public string Target => !string.IsNullOrWhiteSpace(Url) ? Url : Command ?? "";

            /// <summary>参数一行文本（编辑对话框用：每行一个）。</summary>
            public string ArgsText => string.Join("\n", Args ?? []);
        }

        public static List<Row> List(string kind, string root = null)
        {
            var rows = new List<Row>();
            root ??= RootFor(kind);
            if (!Directory.Exists(root)) return rows;

            List<string> dirs;
            try
            {
                dirs = [.. Directory.EnumerateDirectories(root)];
            }
            catch (Exception ex)
            {
                AppLog.Warn($"扩展目录读不了，已跳过 {root}：{ex.Message}");
                return rows;
            }

            foreach (string dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var row = ReadRaw(kind, dir);
                if (row == null)
                {
                    AppLog.Warn($"扩展清单无效，已跳过：{dir}");
                    continue;
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>读一份清单；文件不在或无效返回 null（目录因此不会出现在列表里）。</summary>
        public static Row ReadRaw(string kind, string dir)
        {
            try
            {
                string file = Path.Combine(dir, FileName(kind));
                if (!File.Exists(file)) return null;
                var doc = JsonNode.Parse(File.ReadAllText(file), null, Read) as JsonObject;
                if (doc == null) return null;

                var row = new Row
                {
                    Directory = Path.GetFullPath(dir),
                    Id = Text(doc["id"]),
                    Name = Text(doc["name"]),
                    Url = Text(doc["url"]),
                    Command = Text(doc["command"]),
                    KeyEnv = Text(doc["keyEnv"]),
                    KeyFile = Text(doc["keyFile"]),
                    TimeoutMs = doc["timeoutMs"] is JsonValue timeout && timeout.TryGetValue<int>(out int ms) ? ms : 0,
                    Args = (doc["args"] as JsonArray)?
                        .Select(node => node?.ToString())
                        .Where(a => !string.IsNullOrWhiteSpace(a))
                        .ToList() ?? []
                };
                if (string.IsNullOrWhiteSpace(row.Id)) row.Id = Path.GetFileName(row.Directory);
                if (string.IsNullOrWhiteSpace(row.Name)) row.Name = row.Id;
                if (row.TimeoutMs <= 0) row.TimeoutMs = DefaultTimeout(kind);
                return row;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"扩展清单读不了 {dir}：{ex.Message}");
                return null;
            }
        }

        public static int DefaultTimeout(string kind)
            => string.Equals(kind, HarnessObjects.Hook, StringComparison.Ordinal) ? 5000 : 60000;

        /// <summary>新建或更新一份清单；返回写入的目录。<paramref name="root"/> 只在测试里指定。</summary>
        public static string Save(string kind, Row row, string root = null)
        {
            if (row == null) throw new InvalidOperationException("缺少扩展内容");

            string id = (row.Id ?? "").Trim();
            if (id.Length == 0) throw new InvalidOperationException("id 不能为空");
            if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidOperationException("id 会当目录名用，不能含路径分隔符等字符");

            bool hook = string.Equals(kind, HarnessObjects.Hook, StringComparison.Ordinal);
            bool hasUrl = !string.IsNullOrWhiteSpace(row.Url);
            bool hasCommand = !string.IsNullOrWhiteSpace(row.Command);
            if (hook && !hasCommand) throw new InvalidOperationException("钩子必须写要跑的命令");
            if (!hook && !hasUrl && !hasCommand)
                throw new InvalidOperationException("MCP 要么写服务地址，要么写启动命令");

            string dir;
            if (string.IsNullOrWhiteSpace(row.Directory))
            {
                dir = Path.Combine(root ?? RootFor(kind), id);
                if (Directory.Exists(dir))
                    throw new InvalidOperationException($"{dir} 已存在，换个 id 或去列表里编辑它");
            }
            else
            {
                dir = Checked(kind, row.Directory, root)
                      ?? throw new InvalidOperationException("只能改全局扩展目录下的扩展");
            }

            var doc = new JsonObject
            {
                ["id"] = id,
                ["name"] = string.IsNullOrWhiteSpace(row.Name) ? id : row.Name.Trim()
            };

            // 钩子只有命令这一种传输；MCP 的 url 与 command 二选一（写 url 就不带 command）
            if (hasUrl)
            {
                doc["url"] = row.Url.Trim();
                doc.Remove("command");
            }
            else
            {
                doc["command"] = row.Command.Trim();
                doc.Remove("url");
            }

            var args = new JsonArray();
            foreach (string argument in (row.Args ?? []).Where(a => !string.IsNullOrWhiteSpace(a)))
                args.Add(argument.Trim());
            if (args.Count > 0) doc["args"] = args;

            if (!string.IsNullOrWhiteSpace(row.KeyEnv)) doc["keyEnv"] = row.KeyEnv.Trim();
            if (!string.IsNullOrWhiteSpace(row.KeyFile)) doc["keyFile"] = row.KeyFile.Trim();
            doc["timeoutMs"] = row.TimeoutMs > 0 ? row.TimeoutMs : DefaultTimeout(kind);

            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, FileName(kind)), doc.ToJsonString(Write), new UTF8Encoding(false));
            return dir;
        }

        /// <summary>卸载：把目录整个搬进回收目录，不是直接抹掉。</summary>
        public static void Remove(string kind, string dir, string root = null)
        {
            string full = Checked(kind, dir, root)
                          ?? throw new InvalidOperationException("只能卸载全局扩展目录下的扩展");
            if (!Directory.Exists(full)) throw new InvalidOperationException("目录不存在：" + full);

            string trash = TrashRoot(kind, root);
            Directory.CreateDirectory(trash);
            string target = Path.Combine(trash,
                Path.GetFileName(full) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));

            try
            {
                Directory.Move(full, target);
            }
            catch (IOException)
            {
                // 与回收目录不在同一个卷上时 Directory.Move 会拒绝：拷完再删
                Copy(full, target);
                Directory.Delete(full, true);
            }
        }

        /// <summary>目录必须是全局扩展根的直接子目录，否则不许改/删（防止越界写盘）。</summary>
        private static string Checked(string kind, string dir, string root = null)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;

            string full, fullRoot;
            try
            {
                full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
                fullRoot = Path.GetFullPath(root ?? RootFor(kind)).TrimEnd(Path.DirectorySeparatorChar);
            }
            catch
            {
                return null;
            }

            return string.Equals(Path.GetDirectoryName(full), fullRoot, StringComparison.OrdinalIgnoreCase)
                ? full
                : null;
        }

        private static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.EnumerateFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
            foreach (string child in Directory.EnumerateDirectories(from))
                Copy(child, Path.Combine(to, Path.GetFileName(child)));
        }

        private static string Text(JsonNode node)
            => node is JsonValue value && value.TryGetValue<string>(out string text) ? text : "";

        private static readonly JsonDocumentOptions Read = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly JsonSerializerOptions Write = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
    }

    /// <summary>
    /// 一份全局钩子清单：<c>%APPDATA%\OpenLoop\hooks\&lt;id&gt;\hook.json</c>。
    /// 字段与插件清单里的 <c>hooks</c> 段同形，运行时用同一个 <see cref="ProcessToolHook"/>。
    /// </summary>
    public sealed class HookManifest
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Command { get; set; }
        public List<string> Args { get; set; } = [];
        public int TimeoutMs { get; set; } = 5000;

        /// <summary>清单所在目录（钩子进程的工作目录）。</summary>
        public string Root { get; set; }

        public PluginHooksContribution ToContribution()
            => new() { Command = Command, Args = Args ?? [], TimeoutMs = TimeoutMs };

        public static List<HookManifest> LoadAll(string root = null)
            => Load(root, "hook.json").Select(pair => new HookManifest
            {
                Id = pair.Row.Id,
                Name = pair.Row.Name,
                Command = pair.Row.Command,
                Args = pair.Row.Args,
                TimeoutMs = pair.Row.TimeoutMs,
                Root = pair.Row.Directory
            }).ToList();

        internal static List<(ExtensionStore.Row Row, string Dir)> Load(string root, string fileName)
        {
            var list = new List<(ExtensionStore.Row, string)>();
            string kind = fileName == "hook.json" ? HarnessObjects.Hook : HarnessObjects.Mcp;
            foreach (string dir in Directories(root ?? ExtensionStore.RootFor(kind)))
            {
                var row = ExtensionStore.ReadRaw(kind, dir);
                if (row != null) list.Add((row, dir));
            }
            return list;
        }

        internal static IEnumerable<string> Directories(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) yield break;
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(root);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"扩展目录读不了，已跳过 {root}：{ex.Message}");
                yield break;
            }
            foreach (string dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase)) yield return dir;
        }
    }

    /// <summary>
    /// 一份全局 MCP 清单：<c>%APPDATA%\OpenLoop\mcp\&lt;id&gt;\mcp.json</c>。
    /// <c>url</c> 走 Streamable HTTP，<c>command</c> 走本地 stdio 子进程；字段与插件清单的 <c>mcp</c> 段同形。
    /// </summary>
    public sealed class McpManifest
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public string Command { get; set; }
        public List<string> Args { get; set; } = [];
        public string KeyEnv { get; set; }
        public string KeyFile { get; set; }
        public int TimeoutMs { get; set; } = 60000;

        /// <summary>清单所在目录（<c>{root}</c> 指向它）。</summary>
        public string Root { get; set; }

        public PluginMcpContribution ToContribution() => new()
        {
            Url = Url,
            Command = Command,
            Args = Args ?? [],
            KeyEnv = KeyEnv,
            KeyFile = string.IsNullOrWhiteSpace(KeyFile) || string.IsNullOrWhiteSpace(Root)
                ? KeyFile
                : KeyFile.Replace("{root}", Root, StringComparison.OrdinalIgnoreCase),
            TimeoutMs = TimeoutMs
        };

        public static List<McpManifest> LoadAll(string root = null)
            => HookManifest.Load(root, "mcp.json").Select(pair => new McpManifest
            {
                Id = pair.Row.Id,
                Name = pair.Row.Name,
                Url = pair.Row.Url,
                Command = pair.Row.Command,
                Args = pair.Row.Args,
                KeyEnv = pair.Row.KeyEnv,
                KeyFile = pair.Row.KeyFile,
                TimeoutMs = pair.Row.TimeoutMs,
                Root = pair.Dir
            }).ToList();
    }
}
