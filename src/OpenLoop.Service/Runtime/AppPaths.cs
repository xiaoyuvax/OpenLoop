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

        /// <summary>Puppet 共享 key（与 WinForms 壳同一份，其他 agent 读它接入）。</summary>
        public static string PuppetKeyPath => Path.Combine(DataRoot, "puppet.key");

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
