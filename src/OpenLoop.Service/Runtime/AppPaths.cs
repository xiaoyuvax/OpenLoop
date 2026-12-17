namespace OpenLoop.Service.Runtime
{
    /// <summary>
    /// 用户级路径。运行态（runtime/、versions/）不进仓库，也不进工作区。
    /// Unix 上 SpecialFolder.ApplicationData 映射到 XDG 配置目录。
    /// </summary>
    public static class AppPaths
    {
        public static string DataRoot { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenLoop");

        public static string RuntimeDir => Path.Combine(DataRoot, "runtime");
        public static string VersionsDir => Path.Combine(DataRoot, "versions");

        /// <summary>状态存档的 gitdir 根（本机、不随 %APPDATA% 漫游；docs/DESIGN-STATE-HISTORY.md）。</summary>
        public static string StateGitDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenLoop", "state-git");

        /// <summary>TCF 预览页资产（viewer.html / viewer.js / viewer.css），由迭代末尾的同步步骤从 src/TCF/runtime 发布。</summary>
        public static string TcfRuntimeDir => Path.Combine(DataRoot, "tcf", "runtime");

        /// <summary>挂钩与 MCP 的全局安装根（各一个子目录，清单在目录里）。可用环境变量覆盖，便于测试与便携部署。</summary>
        public static string HooksRoot { get; } = ResolveExtensionRoot("hooks");
        public static string McpRoot { get; } = ResolveExtensionRoot("mcp");

        private static string ResolveExtensionRoot(string name)
        {
            string custom = Environment.GetEnvironmentVariable("OPENLOOP_" + name.ToUpperInvariant() + "_ROOT");
            return string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(DataRoot, name)
                : Path.GetFullPath(custom);
        }
        public static string BusKeyPath => Path.Combine(DataRoot, "bus.key");

        /// <summary>壳 Web 宿主发现文件（默认壳 host:port；多壳精确路由走 shells.json 的 WebEndpoint）。</summary>
        public static string WebEndpointPath => Path.Combine(RuntimeDir, "web.endpoint");

        /// <summary>Puppet 共享 key（与 WinForms 壳同一份，其他 agent 读它接入）。</summary>
        public static string PuppetKeyPath => Path.Combine(DataRoot, "puppet.key");

        /// <summary>
        /// 宿主投递箱：Bot 这类成品部署里没有 OpenLoop 工作区，ReportHost 把观察投到这里，
        /// 正式 OpenLoop 启动时扫一遍并入自己的账本（<c>DrainHostInbox</c>）。
        /// 放用户级目录而不是工作区/安装目录：跨工作区可达、不污染任何一边。
        /// </summary>
        public static string HostInboxDir => Path.Combine(DataRoot, "host-inbox");

        /// <summary>静态界面：与可执行文件同目录的 wwwroot（A/I 各自带一份）。可用环境变量覆盖。</summary>
        public static string WwwRoot { get; } = ResolveWwwRoot();

        private static string ResolveWwwRoot()
        {
            string custom = Environment.GetEnvironmentVariable("OPENLOOP_WWWROOT");
            return string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(AppContext.BaseDirectory, "wwwroot")
                : Path.GetFullPath(custom);
        }

        public static string RuntimeFile(string role) => Path.Combine(RuntimeDir, role + ".json");

        internal static void EnsureDirectory(string path) => Directory.CreateDirectory(path);
    }
}
