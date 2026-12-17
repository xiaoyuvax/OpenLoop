using System.Text.Json;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Shell
{
    /// <summary>
    /// 工作区租约（&lt;workspace&gt;/.openloop/owner.json）：登记「谁在当这个工作区的 harness 宿主」。
    ///
    /// 只防一件事：**同一工作区起两个 Bot**（纯浪费，且两个 Bot 会各写各的会话历史）。
    /// v4 起正式壳不参与租约——Bot 与正式壳可以同时跑，配置并发写由 Ledger 的跨进程锁 + 撞版本重试
    /// 保证是「逐次合并」而不是覆盖（docs/DESIGN-BOT-MODE.md §7）。
    ///
    /// 有效 = pid 存活 且 心跳在 5 分钟内 且 machine 是本机（跨机器没有共享 pid 命名空间，别机的租约一律算残留）。
    /// </summary>
    public static class WorkspaceLease
    {
        public const string Bot = "bot";
        public const string Shell = "shell";

        private static readonly TimeSpan Valid = TimeSpan.FromMinutes(5);
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public static string PathFor(string workspace)
            => Path.Combine(Path.GetFullPath(workspace.Trim()), ".openloop", "owner.json");

        /// <summary>取一份租约；已被别的 Bot 有效持有时返回 null（<paramref name="holder"/> 说明是谁）。</summary>
        public static LeaseRecord Acquire(string workspace, string kind, string name, out string holder)
        {
            holder = null;
            if (string.IsNullOrWhiteSpace(workspace)) return null;

            var current = Read(workspace);
            if (current != null && IsValid(current))
            {
                // 同一工作区第二个 Bot：拒绝（唯一硬拦的情形）
                if (string.Equals(current.Kind, Bot, StringComparison.OrdinalIgnoreCase)
                    && current.Pid != Environment.ProcessId)
                {
                    holder = $"{current.Name ?? "Bot"}（pid {current.Pid}，心跳 {current.Heartbeat}）";
                    return null;
                }
                // kind=shell 的旧记录（v3 时代留下的）：v4 起正式壳不再持租约，视为残留直接覆盖
            }

            var record = new LeaseRecord
            {
                Kind = string.IsNullOrWhiteSpace(kind) ? Bot : kind.Trim().ToLowerInvariant(),
                Pid = Environment.ProcessId,
                Name = name ?? "",
                Machine = Environment.MachineName,
                Since = current is { Kind: not null } && IsValid(current) && current.Pid == Environment.ProcessId
                    ? current.Since
                    : DateTimeOffset.Now.ToString("O"),
                Heartbeat = DateTimeOffset.Now.ToString("O")
            };
            Write(workspace, record);
            return record;
        }

        /// <summary>刷新心跳（30 秒一次）。租约已不属于自己时不再写，避免抢回别人的。</summary>
        public static void Heartbeat(string workspace)
        {
            var current = Read(workspace);
            if (current == null || current.Pid != Environment.ProcessId) return;
            current.Heartbeat = DateTimeOffset.Now.ToString("O");
            Write(workspace, current);
        }

        /// <summary>正常退出时释放（只删自己的）。</summary>
        public static void Release(string workspace)
        {
            try
            {
                var current = Read(workspace);
                if (current == null || current.Pid != Environment.ProcessId) return;
                File.Delete(PathFor(workspace));
            }
            catch
            {
            }
        }

        /// <summary>当前有效持有者的一句话描述；无人持有返回空串。</summary>
        public static string HolderText(string workspace)
        {
            var current = Read(workspace);
            return current != null && IsValid(current)
                ? $"{current.Kind} {current.Name}（pid {current.Pid}）"
                : "";
        }

        public static LeaseRecord Read(string workspace)
        {
            try
            {
                string path = PathFor(workspace);
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<LeaseRecord>(File.ReadAllText(path), Json);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>租约是否仍然有效：本机 + pid 存活 + 心跳新鲜。</summary>
        public static bool IsValid(LeaseRecord record)
        {
            if (record == null || record.Pid <= 0) return false;
            if (!string.Equals(record.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                return false;   // 别机留下的：两台机器的 pid 不互通，一律算残留

            if (!DateTimeOffset.TryParse(record.Heartbeat, out var beat)) return false;
            if (DateTimeOffset.Now - beat > Valid) return false;

            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(record.Pid);
                return !process.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private static void Write(string workspace, LeaseRecord record)
        {
            try
            {
                string path = PathFor(workspace);
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? "");
                string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(record, Json));
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                // 租约写不进去不该让 Bot 起不来：最坏是少一层保护（真实冲突仍由 Ledger 锁兜住）
            }
        }

        public sealed class LeaseRecord
        {
            public string Kind { get; set; }
            public int Pid { get; set; }
            public string Name { get; set; }
            public string Machine { get; set; }
            public string Since { get; set; }
            public string Heartbeat { get; set; }
        }
    }
}
