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

        public static string PathFor => Path.Combine(AppPaths.RuntimeDir, "shells.json");

        /// <summary>登记自己（壳启动时调用）；<paramref name="puppetEndpoint"/> 供 A/I 精确取用。</summary>
        public static void Register(string kind, string workspace, string name, string puppetEndpoint)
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
                    Machine = Environment.MachineName,
                    At = DateTimeOffset.Now.ToString("O")
                });
                return list;
            });
        }

        /// <summary>刷新自己的心跳/端点（定期调用；端点可能在启动后才知道）。</summary>
        public static void Heartbeat(string puppetEndpoint = null)
        {
            Mutate(list =>
            {
                var mine = list.FirstOrDefault(e => e.Pid == Environment.ProcessId);
                if (mine == null) return list;
                mine.At = DateTimeOffset.Now.ToString("O");
                if (!string.IsNullOrWhiteSpace(puppetEndpoint)) mine.PuppetEndpoint = puppetEndpoint;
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
                    Directory.CreateDirectory(AppPaths.RuntimeDir);
                    var list = change(ReadRaw());
                    // 顺手清死条目，别让文件无限长
                    list.RemoveAll(e => e.Pid <= 0 || (!IsAlive(e.Pid) && e.Pid != Environment.ProcessId) || IsStale(e));
                    string temp = PathFor + ".tmp";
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
            public string Machine { get; set; }
            public string At { get; set; }
        }
    }
}
