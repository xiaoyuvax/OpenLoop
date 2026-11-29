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

        public static string IdFor(string role, string sessionId) => role + "-" + sessionId;

        /// <summary>
        /// Loop 会话的留言板 id（I-会话id）：剥掉会话 id 的 "loop-" 前缀——角色前缀 I- 已经念过一遍，
        /// 不再重复（I-loop-… 是服务侧化时漏掉的老缺陷）；会话 id 与留言板 id 的映射见
        /// <see cref="OpenLoop.Service.Loop.LoopSessionHost"/> 的 EnqueueAuto（短 id 也要能解析回去）。
        /// 老的单例会话 id 固定为 "loop"，用工作区散列区分。
        /// </summary>
        public static string IdForLoop(string sessionId, string workspace = null)
        {
            string id = sessionId ?? "";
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
