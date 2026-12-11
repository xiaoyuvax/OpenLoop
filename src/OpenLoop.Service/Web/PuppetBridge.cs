using System.Text;
using Puppet.Core.Hub;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 进程内 Puppet 入口登记处。
    /// A/I 的 BusHost 与 WinForms 壳的 PuppetHost 在启动时把自己的 Hub 挂上来，
    /// 内部 Agent（Worker / Loop）用 Puppet 工具 target=self 时直接走 ProcessWebRequest，不经端口。
    /// 对端与壳只能走 HTTP（Puppet 接口），壳是被动服务方。
    /// </summary>
    public static class PuppetBridge
    {
        /// <summary>本进程的 Puppet 能力入口；未挂上（如测试、发布辅助进程）时为 null。</summary>
        public static PuppetHub LocalHub { get; set; }

        /// <summary>本进程角色：a / i / shell。</summary>
        public static string SelfRole { get; set; }

        /// <summary>
        /// A/I 的父壳 pid（<c>HeadlessHost</c> 从 <c>--parent</c> 填，改守护后跟着更新）。
        /// 多壳共存（正式壳 + Bot）时靠它精确取「自己那个壳」的端点，不看谁最后写了发现文件。
        /// </summary>
        public static int ParentShellPid { get; set; }

        /// <summary>壳进程自己的监听地址（<c>PuppetHost.Start</c> 填）：本进程找壳时直接用它，不看发现文件。</summary>
        public static string LocalShellEndpoint { get; set; }

        /// <summary>壳进程自己的 Puppet 实例名（<c>PuppetHost.Start</c> 填：正式壳 MainForm / Bot 壳 Bot-&lt;name&gt;）。</summary>
        public static string LocalShellInstance { get; set; }

        /// <summary>
        /// 当前壳在 Puppet 里的实例名（DESIGN-BOT-MODE §2.6 第 3 条）：壳进程用自己的，
        /// A/I 按父壳 pid 精确取，取不到再看端点对应的在场壳；都没有才退回 <c>MainForm</c>。
        /// </summary>
        public static string ShellInstance
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(LocalShellInstance)) return LocalShellInstance;
                string name = ShellRegistry.InstanceNameOf(ParentShellPid)
                    ?? ShellRegistry.InstanceNameOf(Environment.ProcessId)
                    ?? ShellRegistry.InstanceNameOfEndpoint(ShellEndpoint);
                return string.IsNullOrWhiteSpace(name) ? "MainForm" : name;
            }
        }

        /// <summary>壳写入的 Puppet 监听地址（A/I 探测壳用）。</summary>
        public static string ShellEndpointFile => Path.Combine(AppPaths.DataRoot, "puppet.endpoint");

        /// <summary>
        /// 当前壳的 Puppet 端点。多壳共存时 <c>puppet.endpoint</c> 只有一份、谁最后启动谁写、
        /// 谁退出谁删，因此按以下顺序取：
        /// 1. 自己就是壳：用自己的监听地址（别让别人的发现文件把自己指走）；
        /// 2. 自己父壳的端点（A/I 有 <see cref="ParentShellPid"/>，按 pid 精确取，不受别的壳覆盖）；
        /// 3. 发现文件里的端点（且它确实属于某个活壳，别连到已经退出的那个）；
        /// 4. 在场壳清单里任意活壳的端点（发现文件指向已退出的壳/被误删时的兜底）；
        /// 5. 都没有才退回发现文件里那份（宁可照它试，也别报「壳未运行」）。
        /// 取值顺序是纯函数（<see cref="PickEndpoint"/>）：测试不碰真实的共享文件。
        /// </summary>
        public static string ShellEndpoint
        {
            get
            {
                string file = ReadEndpointFile();
                return PickEndpoint(file,
                    ShellRegistry.PuppetEndpointOf(ParentShellPid),
                    ShellRegistry.PuppetEndpointOf(Environment.ProcessId),
                    LocalShellEndpoint,
                    ParentShellPid,
                    ShellRegistry.LiveEndpoint(),
                    ShellRegistry.IsLiveEndpoint(file));
            }
        }

        /// <summary>
        /// 取端点的顺序（纯函数，便于单测）：<paramref name="file"/> 是发现文件里的端点，
        /// 其余是几处可信来源。全部为空才返回 null。
        /// </summary>
        internal static string PickEndpoint(string file, string parentEndpoint, string ownEndpoint,
            string localEndpoint, int parentPid, string liveShellEndpoint, bool fileIsLive)
        {
            // 壳自己的进程：端点就是自己的监听地址
            if (parentPid <= 0 && !string.IsNullOrWhiteSpace(localEndpoint)) return localEndpoint;
            if (!string.IsNullOrWhiteSpace(ownEndpoint)) return ownEndpoint;
            if (!string.IsNullOrWhiteSpace(parentEndpoint)) return parentEndpoint;
            if (!string.IsNullOrWhiteSpace(file) && fileIsLive) return file;
            // 文件里那份指向已经退出的壳（Bot 被强杀就是这样）：清单里登记的活壳端点更可靠，
            // 别把 A/I 引到死端口上（F-ddaee96c）。
            if (!string.IsNullOrWhiteSpace(liveShellEndpoint)) return liveShellEndpoint;
            return file;
        }

        private static string ReadEndpointFile()
        {
            try
            {
                string path = ShellEndpointFile;
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>共享 Puppet key；每次现读，壳换钥后无需重启 A/I。</summary>
        public static string Key
        {
            get
            {
                try { return File.ReadAllText(AppPaths.PuppetKeyPath).Trim(); }
                catch (Exception) { return null; }
            }
        }

        public static void SaveShellEndpoint(string endpoint)
        {
            try
            {
                string path = ShellEndpointFile;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (string.IsNullOrWhiteSpace(endpoint))
                {
                    File.Delete(path);
                    return;
                }
                // 多壳同时写：先写临时文件再替换，避免读到写了一半的端点
                string temp = path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(temp, endpoint.Trim(), new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception)
            {
                // 探测文件写失败只影响 A/I 主动探测壳，不影响壳自身服务
            }
        }

        /// <summary>
        /// 发布自己的端点（壳启动与心跳节拍都走这里）。文件只有一份，按在场壳的优先级让：
        /// 正式壳可以接管 Bot 壳留下的（外部工具读这份文件找的就是正式壳），两个正式壳之间先到先得；
        /// Bot 壳一律不抢活壳的端点。文件没有或指向已经退出的壳时才写。
        /// </summary>
        public static void PublishShellEndpoint(string endpoint, string kind = null)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return;
            bool bot = string.Equals(kind, "bot", StringComparison.OrdinalIgnoreCase);
            string current = ReadEndpointFile();
            if (!string.IsNullOrWhiteSpace(current))
            {
                if (string.Equals(current, endpoint.Trim(), StringComparison.OrdinalIgnoreCase)) return;
                string owner = ShellRegistry.KindOfEndpoint(current);
                if (owner != null && (bot || string.Equals(owner, "shell", StringComparison.OrdinalIgnoreCase)))
                    return;
            }
            SaveShellEndpoint(endpoint);
        }

        /// <summary>
        /// 退出时把发现文件让给还活着的壳：文件里那份仍是活壳的就别动，指向已经退出的壳才覆盖。
        /// 只在「文件不存在」时写是不够的——Bot 被强杀时留下的是死端口，A/I 会一直连不上（F-ddaee96c）。
        /// </summary>
        public static void HandOverShellEndpoint(int exceptPid)
        {
            try
            {
                string other = PickHandOver(ReadEndpointFile(), ShellRegistry.IsLiveEndpoint(ReadEndpointFile()),
                    ShellRegistry.LiveEndpoint("shell", exceptPid), ShellRegistry.LiveEndpoint(null, exceptPid));
                if (!string.IsNullOrWhiteSpace(other)) SaveShellEndpoint(other);
            }
            catch (Exception)
            {
                // 交给在场壳清单的兜底路径
            }
        }

        /// <summary>
        /// 让渡时该写哪个端点（纯函数）：文件里那份仍是活壳的就返回 null（不动），
        /// 否则依次取正式壳、任意活壳的端点；都没有也返回 null。
        /// </summary>
        internal static string PickHandOver(string current, bool currentIsLive, string shellEndpoint, string anyEndpoint)
            => !string.IsNullOrWhiteSpace(current) && currentIsLive
                ? null
                : !string.IsNullOrWhiteSpace(shellEndpoint) ? shellEndpoint : anyEndpoint;

        /// <summary>
        /// 退出时摘掉自己的发现：多个壳共用一份文件，文件里的端点已经被别人换成它自己时**不能删**，
        /// 否则那个还活着的壳跟着一起从 A/I 眼里消失（Bot 壳退出把正式壳的端点删掉就是这条路）。
        /// </summary>
        public static void ClearShellEndpoint(string endpoint)
        {
            // 不知道自己端点是什么（Puppet 没起来）就什么都不做：这时文件里那份一定是别人的
            if (string.IsNullOrWhiteSpace(endpoint)) return;
            try
            {
                string path = ShellEndpointFile;
                if (!File.Exists(path)) return;
                string current = File.ReadAllText(path).Trim();
                if (!string.IsNullOrWhiteSpace(current)
                    && !string.Equals(current, endpoint.Trim(), StringComparison.OrdinalIgnoreCase))
                    return;
                File.Delete(path);
            }
            catch (Exception)
            {
                // 同上：清理失败只留下一份过期端点，由在场壳清单兜底
            }
        }
    }
}
