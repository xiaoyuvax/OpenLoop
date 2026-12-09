namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 「这个 A 是给 Bot 用的」的运行期标记（docs/DESIGN-BOT-MODE.md §5.4）。
    ///
    /// 由 Bot 壳拉起 A 时用 <c>--bot-workspace &lt;路径&gt; --bot-name &lt;名字&gt;</c> 传入，
    /// A 记在内存里供 <c>GET /api/capabilities</c> 返回（Web 单会话页据此裁界面）。
    /// 注意它**不影响**会话行为：会话按自己的 <c>mode</c> 走，共用同一个 A 时两者互不干扰。
    /// </summary>
    public static class BotRuntime
    {
        private static readonly object Gate = new();

        private static string _workspace;
        private static string _name;

        public static string Workspace
        {
            get { lock (Gate) return _workspace; }
        }

        public static string Name
        {
            get { lock (Gate) return _name; }
        }

        /// <summary>是不是 Bot 专用的 A（Bot 壳拉起的）。</summary>
        public static bool Active => !string.IsNullOrWhiteSpace(Workspace);

        /// <summary>从命令行参数里取 <c>--bot-workspace</c> / <c>--bot-name</c>；没有就清空。</summary>
        public static void Parse(string[] args)
        {
            string workspace = Arg(args, "--bot-workspace");
            string name = Arg(args, "--bot-name");
            lock (Gate)
            {
                _workspace = workspace;
                _name = name;
            }
        }

        private static string Arg(string[] args, string name)
        {
            for (int i = 0; i < (args?.Length ?? 0) - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(args[i + 1]))
                    return args[i + 1].Trim();
            }
            return null;
        }
    }
}
