using System.Reflection;
using Puppet.Core.Hub;
using Puppet.Core.Web;
using Wima.Web;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Web;

namespace OpenLoop.Service.Bus
{
    /// <summary>
    /// 一个进程的 HTTP 宿主：只承载 /bus/*（后续 M2 再加 /api/* 与静态资源）。
    /// 端口被占用时由 Puppet 引擎自动顺延，实际地址写进发现文件。
    /// </summary>
    public sealed class BusHost : IDisposable
    {
        private readonly string _role;
        private readonly string _listen;
        private readonly string _key;
        private readonly List<Func<WebRequest, bool>> _handlers = new();
        private PuppetWebServer _server;
        private bool _disposed;

        public BusHost(string role, string listen)
        {
            _role = role;
            _listen = listen;
            _key = KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            Version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        public string Version { get; }
        public RuntimeInfo Self { get; private set; }

        /// <summary>
        /// 重新写一次发现文件（F-5b062a6b）：壳只换壳时 A/I 改守护新壳，但 runtime 文件可能被
        /// 顺延端口存活下来的假实例覆盖过；改守护成功时重写自己的登记，让新壳 Ensure 读到真身。
        /// 只在 Self 已经写好（本进程正常持有约定端口）时才重写，端口被占的假活走不到这里。
        /// </summary>
        public void Reannounce()
        {
            if (Self == null || _server == null) return;
            Self.Pid = Environment.ProcessId;
            Self.Bus = _server.Endpoint;
            Self.Save(AppPaths.RuntimeFile(_role));
        }

        /// <summary>忙闲判定（A：有会话在跑；I：有演进在跑）。/bus/restart 忙时回 409。</summary>
        public Func<bool> Busy { get; set; }

        /// <summary>自己所在的版本目录，写进 runtime/&lt;role&gt;.json 供对端定位可执行文件。</summary>
        public string VersionDir { get; set; }

        /// <summary>收到 /bus/shutdown 时触发（由宿主决定怎么退出）。</summary>
        public event Action ShutdownRequested;

        /// <summary>进程内 Puppet 能力入口：内部 Agent 直调 ProcessWebRequest，不经过端口。</summary>
        public PuppetHub Hub => _server?.Hub;

        /// <summary>挂接业务端点（/api/*）。必须在 <see cref="Start"/> 之前调用。</summary>
        public BusHost Use(Func<WebRequest, bool> handler)
        {
            if (handler != null) _handlers.Add(handler);
            return this;
        }

        public bool Start()
        {
            AppPaths.EnsureDirectory(AppPaths.RuntimeDir);

            var handler = new BusHandler(
                () => Self,
                () => Peer(),
                _key,
                () => ShutdownRequested?.Invoke(),
                _role,
                () => Busy?.Invoke() == true);

            _server = new PuppetWebServer().UseHandler(handler.Handle);
            foreach (var extra in _handlers) _server.UseHandler(extra);
            if (!_server.Start(_listen))
            {
                _server = null;
                return false;
            }

            // 角色端口必须独占：PuppetWebServer 端口被占时自动顺延（FindFree），但 A/I 的 bus 端口是
            // 壳与对端按约定地址连接的，顺延到别的端口只会让第二个实例「假活」（抢不到约定端口却不退出）。
            // 顺延说明本角色的约定端口已被同角色占用，直接判启动失败，由壳的探活/重启路径收拾。
            if (!string.Equals(_server.Endpoint, _listen, StringComparison.OrdinalIgnoreCase))
            {
                AppLog.Warn($"[{_role}] 端口 {_listen} 被占用，实际顺延到 {_server.Endpoint}：同一角色已有实例在跑，本进程退出");
                _server.Stop();
                _server = null;
                return false;
            }

            // 写发现文件前校验：runtime/<role>.json 里已有一个活着的同角色实例时，本进程是后来者，
            // 不覆盖它的登记（否则壳会按错 pid 探活/重启，F-5b062a6b 的 23380 覆盖 63112 就是这么来的）。
            var prior = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(_role));
            if (prior is { IsAlive: true })
            {
                AppLog.Warn($"[{_role}] runtime/{_role}.json 已有存活实例（pid {prior.Pid}），本进程不覆盖登记，退出");
                _server.Stop();
                _server = null;
                return false;
            }

            Self = new RuntimeInfo
            {
                Role = _role,
                Pid = Environment.ProcessId,
                Version = Version,
                Protocol = BusProtocol.Version,
                Bus = _server.Endpoint,
                Web = "",
                Dir = VersionDir ?? AppContext.BaseDirectory,
                StartedAt = DateTimeOffset.Now.ToString("O")
            };
            Self.Save(AppPaths.RuntimeFile(_role));

            // 内部 Agent 直调 Puppet 用同一个 Hub；对端/壳才走 HTTP
            PuppetBridge.LocalHub = _server.Hub;
            PuppetBridge.SelfRole = _role;
            return true;
        }

        private RuntimeInfo Peer()
        {
            var peer = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(BusRoles.Other(_role)));
            return peer is { IsAlive: true } ? peer : null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { Self?.RemoveOwn(AppPaths.RuntimeFile(_role)); } catch { }
            if (ReferenceEquals(PuppetBridge.LocalHub, _server?.Hub)) PuppetBridge.LocalHub = null;
            try { _server?.Stop(); } catch { }
            _server = null;
        }
    }
}
