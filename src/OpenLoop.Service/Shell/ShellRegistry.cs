using System.Text;
using System.Text.Json;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Shell
{
    /// <summary>
    /// 在场壳清单（<c>%APPDATA%\OpenLoop\runtime\shells.json</c>）：正式壳与各个 Bot 壳各写一条。
    ///
    /// 两个用途：
    /// 1. A / I 的 <see cref="ParentWatch"/> 发现父壳退出时，从这份清单里找一个还活着的壳改守护
    ///    （否则「Bot 拉起 A 后 Bot 退出，正式壳还在用 A」会连带把 A 带走）；
    /// 2. 多壳共用 Puppet 时按 pid 精确找到自己的那个壳（<c>puppet.endpoint</c> 只有一份，会互相覆盖）。
    ///
    /// 条目 30 分钟没刷新按死条目清掉（与留言板的过期口径一致）。
    /// </summary>
    public static class ShellRegistry
    {
        private static readonly TimeSpan Stale = TimeSpan.FromMinutes(30);
        private static readonly object Gate = new();

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        /// <summary>清单路径（测试隔离可重定向；null = %APPDATA%\OpenLoop\runtime\shells.json）。</summary>
        public static string FilePathOverride { get; set; }

        public static string PathFor => FilePathOverride ?? Path.Combine(AppPaths.RuntimeDir, "shells.json");

        /// <summary>登记自己（壳启动时调用）；<paramref name="puppetEndpoint"/> 供 A/I 精确取用。</summary>
        public static void Register(string kind, string workspace, string name, string puppetEndpoint,
            string webEndpoint = null)
        {
            Mutate(list =>
            {
                list.RemoveAll(e => e.Pid == Environment.ProcessId);
                list.Add(new Entry
                {
                    Pid = Environment.ProcessId,
                    Kind = string.IsNullOrWhiteSpace(kind) ? "shell" : kind.Trim().ToLowerInvariant(),
                    Workspace = workspace ?? "",
                    Name = name ?? "",
                    PuppetEndpoint = puppetEndpoint ?? "",
                    WebEndpoint = webEndpoint ?? "",
                    Machine = Environment.MachineName,
                    At = DateTimeOffset.Now.ToString("O")
                });
                return list;
            });
        }

        /// <summary>
        /// 刷新自己的心跳/端点（定期调用；端点可能在启动后才知道）。
        /// 自己那条被当成死条目清掉过（别的壳清理、时钟跳变、测试写过清单）就补回来：
        /// 只刷不补的话，壳跑着跑着从清单里消失，A/I 与别的壳都再也找不到它。
        /// </summary>
        public static void Heartbeat(string puppetEndpoint = null, string kind = null,
            string workspace = null, string name = null, string webEndpoint = null)
        {
            Mutate(list =>
            {
                var mine = list.FirstOrDefault(e => e.Pid == Environment.ProcessId);
                if (mine == null)
                {
                    if (string.IsNullOrWhiteSpace(kind)) return list;
                    mine = new Entry
                    {
                        Pid = Environment.ProcessId,
                        Kind = kind.Trim().ToLowerInvariant(),
                        Workspace = workspace ?? "",
                        Name = name ?? "",
                        Machine = Environment.MachineName
                    };
                    list.Add(mine);
                }
                mine.At = DateTimeOffset.Now.ToString("O");
                if (!string.IsNullOrWhiteSpace(puppetEndpoint)) mine.PuppetEndpoint = puppetEndpoint;
                if (!string.IsNullOrWhiteSpace(webEndpoint)) mine.WebEndpoint = webEndpoint;
                return list;
            });
        }

        /// <summary>退出时摘掉自己那条（只删自己的，不影响别的壳）。</summary>
        public static void Unregister()
        {
            Mutate(list =>
            {
                list.RemoveAll(e => e.Pid == Environment.ProcessId);
                return list;
            });
        }

        /// <summary>
        /// 找一个**别人**的活壳 pid（给 ParentWatch 改守护用）；优先 <paramref name="preferKind"/>，
        /// 找不到返回 0。只看本机的条目：跨机器 pid 没有意义。
        /// </summary>
        public static int FindLiveShell(string preferKind = null)
        {
            try
            {
                var list = Read();
                var live = list
                    .Where(e => e.Pid > 0 && e.Pid != Environment.ProcessId)
                    .Where(e => string.Equals(e.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                    .Where(e => IsAlive(e.Pid))
                    .ToList();
                var preferred = string.IsNullOrWhiteSpace(preferKind)
                    ? null
                    : live.FirstOrDefault(e => string.Equals(e.Kind, preferKind, StringComparison.OrdinalIgnoreCase));
                return (preferred ?? live.FirstOrDefault())?.Pid ?? 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>按 pid 取那个壳的 Puppet 端点（A / I 用它找到自己父壳的 Puppet）。</summary>
        public static string PuppetEndpointOf(int pid)
        {
            if (pid <= 0) return null;
            try
            {
                return Read().FirstOrDefault(e => e.Pid == pid)?.PuppetEndpoint;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>按 pid 取那个壳的 Web 端点；没登记或为空返回 null。</summary>
        public static string WebEndpointOf(int pid)
        {
            if (pid <= 0) return null;
            try
            {
                string endpoint = Read().FirstOrDefault(e => e.Pid == pid)?.WebEndpoint;
                return string.IsNullOrWhiteSpace(endpoint) ? null : endpoint;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>这个端点是不是某个活壳的（<c>puppet.endpoint</c> 里可能留着已经退出的壳）。</summary>
        public static bool IsLiveEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return false;
            try
            {
                return Read().Any(e => !string.IsNullOrWhiteSpace(e.PuppetEndpoint)
                    && string.Equals(e.PuppetEndpoint.Trim(), endpoint.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>这个端点属于哪个在场壳（kind：shell / bot）；没有活壳登记它时返回 null。</summary>
        public static string KindOfEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return null;
            try
            {
                return Read()
                    .FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.PuppetEndpoint)
                        && string.Equals(e.PuppetEndpoint.Trim(), endpoint.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?.Kind;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 壳的 Puppet 实例名（DESIGN-BOT-MODE §2.6 第 3 条）：正式壳 <c>MainForm</c>，
        /// Bot 壳 <c>Bot-&lt;name&gt;</c>——多壳同时在场时不互相遮蔽。
        /// </summary>
        public static string InstanceName(string kind, string name)
            => string.Equals(kind, "bot", StringComparison.OrdinalIgnoreCase)
                ? "Bot-" + (string.IsNullOrWhiteSpace(name) ? "bot" : name.Trim())
                : "MainForm";

        /// <summary>按 pid 取在场壳的 Puppet 实例名；清单里没有这个 pid 的条目时返回 null。</summary>
        public static string InstanceNameOf(int pid)
        {
            if (pid <= 0) return null;
            try
            {
                var entry = Read().FirstOrDefault(e => e.Pid == pid);
                return entry == null ? null : InstanceName(entry.Kind, entry.Name);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>按 Puppet 端点取那个壳的实例名；没有活壳登记它时返回 null。</summary>
        public static string InstanceNameOfEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return null;
            try
            {
                var entry = Read().FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.PuppetEndpoint)
                    && string.Equals(e.PuppetEndpoint.Trim(), endpoint.Trim(), StringComparison.OrdinalIgnoreCase));
                return entry == null ? null : InstanceName(entry.Kind, entry.Name);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 在场壳清单里第一个还活着、且登记了 Puppet 端点的壳（多壳共存时 <c>puppet.endpoint</c> 只有一份，
        /// 会被互相覆盖；发现文件不在或被误删时靠它兜底）。没有可用条目返回 null。
        /// 默认只认正式壳（kind=shell）：Bot 壳（<see cref="BotShell"/>）也往这份清单登记，
        /// 取端点兜底时把 Bot 壳算进来，会把 A/I 的 Puppet 请求引到 Bot 壳上。
        /// <paramref name="exclude"/> 排除自己（壳退出时要把发现文件让给还活着的别的壳）。
        /// </summary>
        public static string LiveEndpoint(string preferKind = "shell", int exclude = 0)
        {
            try
            {
                var live = Read()
                    .Where(e => e.Pid != exclude && !string.IsNullOrWhiteSpace(e.PuppetEndpoint))
                    .ToList();
                var preferred = string.IsNullOrWhiteSpace(preferKind)
                    ? null
                    : live.FirstOrDefault(e => string.Equals(e.Kind, preferKind, StringComparison.OrdinalIgnoreCase));
                return (preferred ?? live.FirstOrDefault())?.PuppetEndpoint;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>活壳清单里第一个登记了 Web 端点的壳（默认优先正式壳）；没有返回 null。</summary>
        public static string LiveWebEndpoint(string preferKind = "shell", int exclude = 0)
        {
            try
            {
                var live = Read()
                    .Where(e => e.Pid != exclude && !string.IsNullOrWhiteSpace(e.WebEndpoint))
                    .ToList();
                var preferred = string.IsNullOrWhiteSpace(preferKind)
                    ? null
                    : live.FirstOrDefault(e => string.Equals(e.Kind, preferKind, StringComparison.OrdinalIgnoreCase));
                return (preferred ?? live.FirstOrDefault())?.WebEndpoint;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>这个 Web 端点是不是某个活壳的。</summary>
        public static bool IsLiveWebEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return false;
            try
            {
                return Read().Any(e => !string.IsNullOrWhiteSpace(e.WebEndpoint)
                    && string.Equals(e.WebEndpoint.Trim(), endpoint.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        public static IReadOnlyList<Entry> Read()
        {
            try
            {
                if (!File.Exists(PathFor)) return [];
                var list = JsonSerializer.Deserialize<List<Entry>>(
                    File.ReadAllText(PathFor, Encoding.UTF8), Json) ?? [];
                // 死条目 / 过期条目不算数
                return list.Where(e => e.Pid > 0 && IsAlive(e.Pid) && !IsStale(e)).ToList();
            }
            catch
            {
                return [];
            }
        }

        private static bool IsStale(Entry entry)
        {
            if (!DateTimeOffset.TryParse(entry.At, out var at)) return true;
            return DateTimeOffset.Now - at > Stale;
        }

        private static void Mutate(Func<List<Entry>, List<Entry>> change)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(PathFor) ?? AppPaths.RuntimeDir);
                    var list = change(ReadRaw());
                    // 顺手清死条目，别让文件无限长
                    list.RemoveAll(e => e.Pid <= 0 || (!IsAlive(e.Pid) && e.Pid != Environment.ProcessId) || IsStale(e));
                    // 正式壳与各 Bot 壳是不同进程，同时登记会撞同一个 .tmp：名字带 pid + 随机段
                    string temp = $"{PathFor}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                    File.WriteAllText(temp, JsonSerializer.Serialize(list, Json), new UTF8Encoding(false));
                    File.Move(temp, PathFor, overwrite: true);
                }
                catch
                {
                    // 清单只是发现辅助：写不了不影响本进程
                }
            }
        }

        private static List<Entry> ReadRaw()
        {
            try
            {
                if (!File.Exists(PathFor)) return [];
                return JsonSerializer.Deserialize<List<Entry>>(
                    File.ReadAllText(PathFor, Encoding.UTF8), Json) ?? [];
            }
            catch
            {
                return [];
            }
        }

        private static bool IsAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch
            {
                return false;
            }
        }

        public sealed class Entry
        {
            public int Pid { get; set; }

            /// <summary>shell（正式壳）| bot（Bot 壳）。</summary>
            public string Kind { get; set; }
            public string Workspace { get; set; }
            public string Name { get; set; }
            public string PuppetEndpoint { get; set; }
            public string WebEndpoint { get; set; }
            public string Machine { get; set; }
            public string At { get; set; }
        }
    }
}
