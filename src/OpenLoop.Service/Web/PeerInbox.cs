using Puppet.Core;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 私信收取：私信写在目标会话所在的板上（Worker→@A、Loop→@I），
    /// 目标进程在自己的 AgentBook 里取出新私信，作为「协作提示」推进会话队列。
    /// 全程进程内（不经端口、不经 /api/*）：A/I 启动时各起一条。
    /// </summary>
    public static class PeerInbox
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
        private static readonly object Gate = new();
        private static long _lastSeq;
        private static string _role;
        private static Func<string, string, string, bool> _deliver;

        /// <summary>role 决定只收自己角色的留言（a 收 A-、i 收 I-）；deliver 把提示推进会话队列。</summary>
        public static void Start(string role, Func<string, string, string, bool> deliver)
        {
            lock (Gate)
            {
                _role = (role ?? "").Trim().ToLowerInvariant();
                _deliver = deliver;
                _lastSeq = AgentBook.GetChat().Select(m => m.Seq).DefaultIfEmpty(0).Max();
            }
            _ = Task.Run(LoopAsync);
        }

        /// <summary>测试用：不后台轮询，让调用方手动 <see cref="PumpOnce"/>（给传入 seq 之后的留言投递）。</summary>
        internal static void Begin(string role, Func<string, string, string, bool> deliver, long since)
        {
            lock (Gate)
            {
                _role = (role ?? "").Trim().ToLowerInvariant();
                _deliver = deliver;
                _lastSeq = since;
            }
        }

        /// <summary>手动跑一拍（测试用；不启动后台循环）。</summary>
        internal static void PumpOnce() => Pump();

        private static async Task LoopAsync()
        {
            while (true)
            {
                try
                {
                    Pump();
                }
                catch
                {
                    // 单次失败不影响下一拍
                }
                await Task.Delay(Interval).ConfigureAwait(false);
            }
        }

        private static void Pump()
        {
            string role;
            Func<string, string, string, bool> deliver;
            long since;
            lock (Gate)
            {
                role = _role;
                deliver = _deliver;
                since = _lastSeq;
            }
            if (string.IsNullOrEmpty(role) || deliver == null) return;

            string prefix = role == "a" ? "A-" : "I-";
            var agents = AgentBook.GetAll(includeStale: true)
                .ToDictionary(a => a.Id ?? "", a => a.Purpose ?? "");
            long last = since;
            foreach (var message in AgentBook.GetChat().Where(m => m.Seq > since).OrderBy(m => m.Seq))
            {
                last = Math.Max(last, message.Seq);
                if (message.Status) continue;
                string to = (message.To ?? "").Trim();
                if (to.Length > 2 && to.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(message.AgentId, to, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!SameWorkspace(agents, message.AgentId, to)) continue;
                    deliver(to[2..], PeerNoticeText.ForMessage(message.AgentId, message.Text), "mention");
                    continue;
                }
                // Agent广播（主动广播，say toAll=true）：to 为空、非状态行、来自某个会话 → 房间内参与的全部会话都收到
                if (to.Length > 0 || string.IsNullOrEmpty(message.AgentId)) continue;
                if (!message.AgentId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string room = WorkspaceOf(agents.GetValueOrDefault(message.AgentId));
                if (room.Length == 0) continue;
                foreach (var pair in agents)
                {
                    if (!pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(pair.Key, message.AgentId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(WorkspaceOf(pair.Value), room, StringComparison.OrdinalIgnoreCase)) continue;
                    deliver(pair.Key[2..], PeerNoticeText.ForBroadcast(message.AgentId, message.Text), "broadcast");
                }
            }
            lock (Gate) _lastSeq = Math.Max(_lastSeq, last);
        }

        /// <summary>同工作区才投：两块板上的 Purpose 都以「· 工作区」结尾，拿不到工作区时不拒绝。</summary>
        private static bool SameWorkspace(Dictionary<string, string> agents, string from, string to)
        {
            string a = WorkspaceOf(agents.GetValueOrDefault(from ?? ""));
            string b = WorkspaceOf(agents.GetValueOrDefault(to));
            return a.Length == 0 || b.Length == 0 || string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string WorkspaceOf(string purpose)
        {
            string text = purpose ?? "";
            int cut = text.LastIndexOf(" · ", StringComparison.Ordinal);
            return cut < 0 ? "" : SessionBoard.Normalize(text[(cut + 3)..]);
        }
    }
}
