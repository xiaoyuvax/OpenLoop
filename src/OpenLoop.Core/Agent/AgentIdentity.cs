namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 当前运行会话在宿主留言板上的身份。工具执行与提示词构建都在同一个异步上下文里，
    /// 用 AsyncLocal 传递，避免把会话 id 一路塞进每个工具构造函数。
    /// </summary>
    public static class AgentIdentity
    {
        private sealed class Frame
        {
            public string Id;
            public string BoardTarget;
            public string Workspace;
        }

        private static readonly AsyncLocal<Frame> Current = new();

        /// <summary>本会话的留言板 id（A-会话id / I-会话id）；未登记时为 null。</summary>
        public static string Id => Current.Value?.Id;

        /// <summary>留言板所在的 Puppet 目标：A/I 进程内为 self（各写自己的板），壳内过渡期回退为 a。</summary>
        public static string BoardTarget => Current.Value?.BoardTarget ?? "self";

        /// <summary>本会话的工作区：定向留言只投给同工作区的会话。</summary>
        public static string Workspace => Current.Value?.Workspace;

        /// <summary>
        /// 板身份 = 会话 id（一套命名）：新会话 id 自带角色前缀（A- / I-），原样返回；
        /// 旧会话（Worker 裸短 id、Loop 的 loop- 前缀 / 老单例 loop）在这里归一成 A- / I- 形态。
        /// </summary>
        public static string IdFor(string role, string sessionId)
        {
            string id = sessionId ?? "";
            string prefix = role + "-";
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return prefix + id[prefix.Length..];
            return prefix + id;
        }

        /// <summary>
        /// 剥掉会话 id 的角色前缀（I- / A- / 旧 loop-，循环剥，兼容 loop-I-… 历史形态），留裸短 id。
        /// ReadSession 与留言板私信（to / @）的归一共用：各种写法都落到同一会话（F-4609a2f3）。
        /// </summary>
        public static string Bare(string id)
        {
            string s = id ?? "";
            while (true)
            {
                if (s.StartsWith("loop-", StringComparison.OrdinalIgnoreCase)) { s = s[5..]; continue; }
                if (s.StartsWith("I-", StringComparison.OrdinalIgnoreCase)) { s = s[2..]; continue; }
                if (s.StartsWith("A-", StringComparison.OrdinalIgnoreCase)) { s = s[2..]; continue; }
                break;
            }
            return s;
        }

        /// <summary>
        /// 这个会话 id 是 Loop 会话？旧版字面量 loop、旧哈希 loop-xxx、新版板身份 I-xxx。
        /// Worker 的会话清单与索引过滤共用这一份判据：Loop 会话只登记 loops.json，
        /// 漏进 chats/index.json 也不能被当成 Worker 会话列出/恢复。
        /// </summary>
        public static bool IsLoopSessionId(string id)
            => string.Equals(id, "loop", StringComparison.OrdinalIgnoreCase)
               || id?.StartsWith("loop-", StringComparison.OrdinalIgnoreCase) == true
               || id?.StartsWith("I-", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// Loop 会话的留言板 id（I-会话id）：新会话 id 已是 I- 形态（原样返回）；
        /// 旧 loop- 前缀剥掉——角色前缀 I- 已经念过一遍，不再重复（I-loop-… 是服务侧化时漏掉的老缺陷）；
        /// 老的单例会话 id 固定为 "loop"，用工作区散列区分。
        /// </summary>
        public static string IdForLoop(string sessionId, string workspace = null)
        {
            string id = sessionId ?? "";
            if (id.StartsWith("I-", StringComparison.OrdinalIgnoreCase)) return IdFor("I", id);
            if (id.StartsWith("loop-", StringComparison.OrdinalIgnoreCase))
                id = id["loop-".Length..];
            if (string.Equals(id, "loop", StringComparison.Ordinal))
                id += "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes((workspace ?? "").ToLowerInvariant())))[..6].ToLowerInvariant();
            return IdFor("I", id);
        }

        public static IDisposable Begin(string id, string boardTarget, string workspace = null)
        {
            var previous = Current.Value;
            Current.Value = new Frame { Id = id, BoardTarget = boardTarget, Workspace = workspace };
            return new Scope(previous);
        }

        private sealed class Scope : IDisposable
        {
            private readonly Frame _previous;
            public Scope(Frame previous) => _previous = previous;
            public void Dispose() => Current.Value = _previous;
        }
    }
}
