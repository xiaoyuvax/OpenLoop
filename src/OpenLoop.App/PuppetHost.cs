using System.Net;
using System.Net.Sockets;
using System.Text;
using Puppet.Core;
using Puppet.Core.Web;
using Puppet.Core.WinForms;

namespace OpenLoop.App
{
    /// <summary>
    /// Puppet 接入：A 面（/agent/*，开发期 Agent 自调试）+ B 面（/appagent/*，用户 Agent 按具名 Action 操作）。
    /// key 取 OPENLOOP_PUPPET_KEY，其次取 %APPDATA%\OpenLoop\puppet.key；都没有就生成并落盘，
    /// 因此 Puppet 默认在 loopback 上启用，其他 agent 读同一个 key 文件即可协作。
    /// B 面的凭证是框架写入用户档案的发现文件（%LOCALAPPDATA%\Puppet.AppAgents\OpenLoop.json）。
    /// </summary>
    internal static class PuppetHost
    {
        public const string KeyVariable = "OPENLOOP_PUPPET_KEY";
        public const string EndpointVariable = "OPENLOOP_PUPPET_ENDPOINT";

        /// <summary>
        /// Puppet 实例名（DESIGN-BOT-MODE §2.6 第 3 条）：正式壳 <c>MainForm</c>，Bot 壳 <c>Bot-&lt;name&gt;</c>。
        /// 在 <see cref="Start"/> 里按启动参数定，避免多壳同时在场时互相遮蔽。
        /// </summary>
        public static string InstanceName { get; private set; } = "MainForm";

        /// <summary>B 面 ProductName（§2.6 第 4 条）：正式壳 <c>OpenLoop</c>，Bot 壳 <c>OpenLoop Bot &lt;name&gt;</c>。</summary>
        public static string ProductName { get; private set; } = "OpenLoop";

        /// <summary>
        /// Puppet 端口池：从 9090 起找第一个空闲的。数量按账本 <c>limit.puppet_ports</c> 走（默认 100），
        /// 支持「正式壳 + 一批 Bot」同时在场；全占则告警降级，不阻断启动。
        /// </summary>
        private static int[] Ports
        {
            get
            {
                var ports = new int[PortCount()];
                for (int i = 0; i < ports.Length; i++) ports[i] = 9090 + i;
                return ports;
            }
        }

        /// <summary>
        /// 端口池大小：读 OpenLoop 自身工作区账本的 <c>limit.puppet_ports</c>（可演进），
        /// 读不到用 100。下限 10（原来的固定数量），上限 500 防止手滑写成天文数字。
        /// </summary>
        private static int PortCount()
        {
            try
            {
                string workspace = OpenLoop.Service.Source.LoopScope.SourceRoot;
                if (string.IsNullOrWhiteSpace(workspace)) return 100;
                var ledger = OpenLoop.Core.Store.Ledger.Open(workspace);
                int value = OpenLoop.Core.Store.FeatureCatalog.ValueOf(
                    ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal),
                    OpenLoop.Core.Store.FeatureCatalog.PuppetPorts, 100);
                return Math.Clamp(value, 10, 500);
            }
            catch
            {
                return 100;
            }
        }

        private static PuppetWebServer _server;
        private static System.Threading.Timer _keySync;
        private static System.Threading.Timer _shellBeat;
        private static readonly object KeyFileLock = new();
        private static string _writtenKey;

        public static bool Enabled => _server != null;
        public static string Endpoint { get; private set; }

        /// <summary>共享 key 文件（用户配置目录，不进仓库）；其他 agent 读它接入同一个 Puppet。</summary>
        public static string KeyPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenLoop", "puppet.key");

        public static void Start(MainForm form)
        {
            string botName = (form.BotName ?? "").Trim();
            InstanceName = form.BotMode
                ? OpenLoop.Service.Shell.ShellRegistry.InstanceName("bot", botName)
                : "MainForm";
            ProductName = form.BotMode
                ? (botName.Length == 0 ? "OpenLoop Bot" : "OpenLoop Bot " + botName)
                : "OpenLoop";

            string key = ResolveKey();

            string endpoint = Environment.GetEnvironmentVariable(EndpointVariable);
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                int port = Array.Find(Ports, IsFree);
                if (port == 0)
                {
                    AppLog.Warn($"Puppet 未启动：{Ports[0]}-{Ports[^1]} 均被占用");
                    return;
                }
                endpoint = $"127.0.0.1:{port}";
            }

            try
            {
                PuppetKeyVault.SetKey(key);
                PuppetRegistry.Register(form);
                _server = new PuppetWebServer()
                    .UseFormControls()
                    .UseAppAgentWithUiText(o => o.ProductName = ProductName);
                if (!_server.Start(endpoint))
                {
                    AppLog.Warn($"Puppet 启动失败：{endpoint} 不可用");
                    _server = null;
                    // 没有端点也要登记：A/I 父壳退出时靠这份清单改守护，不看端点
                    RegisterShell(form, null);
                    return;
                }

                Endpoint = endpoint;
                // 内部 Agent（Loop/旁路）直调本进程 Puppet 用同一 Hub；A/I 靠发现文件走 HTTP 探测壳
                OpenLoop.Service.Web.PuppetBridge.LocalHub = _server.Hub;
                OpenLoop.Service.Web.PuppetBridge.SelfRole = "shell";
                OpenLoop.Service.Web.PuppetBridge.LocalShellEndpoint = endpoint;
                OpenLoop.Service.Web.PuppetBridge.LocalShellInstance = InstanceName;
                // 端点写两份：发现文件（单份、会被别的壳覆盖）+ 在场壳清单里自己的那条（按 pid 精确取，
                // 多壳共存时不互相踩，§2.5 / §2.6）。发现文件已经有活壳的就别抢，外面那个照样能用。
                // 先登记清单再发布端点：发布时要用清单判断「文件里那份是不是活壳的」。
                RegisterShell(form, endpoint);
                OpenLoop.Service.Web.PuppetBridge.PublishShellEndpoint(
                    endpoint, form.BotMode ? "bot" : "shell");
                // 同伴可能调用 /agent/key/refresh 换 key：把运行中的 key 持续同步到文件，保证别人读到的永远可用
                _keySync = new System.Threading.Timer(_ => SyncKeyFile(), null, 2000, 2000);
                // 在场清单心跳：不刷的话 30 分钟后自己那条被当死条目清掉，别的壳/A/I 就找不到这个壳
                // （正式壳原先只在启动时登记一次，Bot 壳退出清理时正是把它一并清掉的那条路）
                _shellBeat = new System.Threading.Timer(_ =>
                {
                    RegisterShell(form, Endpoint);
                    // 发现文件被别的壳退出时删掉、或指向已经退出的壳：顺手补回来（有活的就不抢）
                    OpenLoop.Service.Web.PuppetBridge.PublishShellEndpoint(
                        Endpoint, form.BotMode ? "bot" : "shell");
                }, null, 5000, 30000);
                AppLog.Info($"Puppet A/B 面已启动：{endpoint}（实例 {InstanceName}，key 见 {KeyPath}）");
            }
            catch (Exception ex)
            {
                AppLog.Error("Puppet 启动异常", ex);
                _server = null;
            }
        }

        /// <summary>
        /// 在场壳清单里登记本进程（正式壳 / Bot 壳共用这一处）：<paramref name="endpoint"/> 为空时
        /// 只留一条「有壳无端点」的条目——HandOver 与 ParentWatch 用它找活壳，取 Puppet 端点时才需要端点。
        /// 不受 Bot 语义影响的一步：Bot 没起 Puppet 也要能被 A 认成父壳。
        /// </summary>
        private static void RegisterShell(MainForm form, string endpoint)
            => OpenLoop.Service.Shell.ShellRegistry.Heartbeat(
                endpoint,
                form.BotMode ? "bot" : "shell",
                form.BotMode ? form.BotWorkspace : "",
                form.BotMode ? form.BotName : "OpenLoop");

        /// <summary>环境变量优先（并同步落盘）；否则用已保存的 key；都没有就生成一个。</summary>
        private static string ResolveKey()
        {
            string key = Environment.GetEnvironmentVariable(KeyVariable)?.Trim();
            if (!string.IsNullOrEmpty(key))
            {
                SaveKey(key);
                return key;
            }

            try
            {
                lock (KeyFileLock)
                {
                    if (File.Exists(KeyPath))
                    {
                        string saved = File.ReadAllText(KeyPath).Trim();
                        if (saved.Length > 0)
                        {
                            _writtenKey = saved;
                            return saved;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取 Puppet key 失败：" + ex.Message);
            }

            string generated = Guid.NewGuid().ToString("N");
            SaveKey(generated);
            return generated;
        }

        private static void SaveKey(string key)
        {
            lock (KeyFileLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(KeyPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(KeyPath, key, new UTF8Encoding(false));
                    _writtenKey = key;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("保存 Puppet key 失败：" + ex.Message);
                }
            }
        }

        /// <summary>把运行中的全局 key（可能已被 /agent/key/refresh 换掉）同步到共享文件。</summary>
        private static void SyncKeyFile()
        {
            try
            {
                string key = PuppetKeyVault.GlobalKey;
                if (!string.IsNullOrEmpty(key) && key != _writtenKey) SaveKey(key);
            }
            catch (Exception ex)
            {
                AppLog.Warn("同步 Puppet key 失败：" + ex.Message);
            }
        }

        private static bool IsFree(int port)
        {
            try
            {
                var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                probe.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        public static void Stop()
        {
            try
            {
                _keySync?.Dispose();
                _keySync = null;
                _shellBeat?.Dispose();
                _shellBeat = null;
                string mine = Endpoint;
                OpenLoop.Service.Web.PuppetBridge.LocalHub = null;
                OpenLoop.Service.Web.PuppetBridge.LocalShellEndpoint = null;
                OpenLoop.Service.Web.PuppetBridge.LocalShellInstance = null;
                // 先摘自己那条（让 HandOver 只看得到别的壳），再处理发现文件
                OpenLoop.Service.Shell.ShellRegistry.Unregister();
                // 只摘自己的发现：文件里已经是别人的端点时不能删（否则那个活着的壳跟着一起失踪）
                OpenLoop.Service.Web.PuppetBridge.ClearShellEndpoint(mine);
                // 文件被删掉了、还有别的活壳：把它的端点补回文件（A/I 与外部工具都读这一份）
                OpenLoop.Service.Web.PuppetBridge.HandOverShellEndpoint(Environment.ProcessId);
                PuppetRegistry.Unregister(InstanceName);
                _server?.Stop();
                _server = null;
                Endpoint = null;
                AppLog.Info("Puppet 已停止");
            }
            catch (Exception ex)
            {
                AppLog.Error("Puppet 停止异常", ex);
            }
        }
    }
}
