using System.Text.Json;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;

namespace OpenLoop.Service.Host
{
    /// <summary>A/I 共用的无头宿主入口：起 bus、向对端握手、等退出信号。</summary>
    public static class HeadlessHost
    {
        /// <summary>是否为发布辅助命令（--info / --write-manifest）；这类命令不该挂 Puppet、探测环境。</summary>
        public static bool IsManageCommand(string[] args) =>
            args != null && (args.Any(a => string.Equals(a, "--info", StringComparison.OrdinalIgnoreCase)) ||
                             Array.IndexOf(args, "--write-manifest") >= 0);

        public static int Run(string role, string defaultEndpoint, string[] args, Action<BusHost> configure = null)
        {
            if (TryManage(args, role, out int exitCode)) return exitCode;

            int parent = IntArg(args, "--parent");
            string bind = StringArg(args, "--bind") ?? defaultEndpoint;

            // 单实例互斥（F-5b062a6b 补充）：同一角色同一端口只允许一个进程起 bus。
            // 命名 Mutex 按「角色 + 端口」区分，A 与 I 互不干扰；换版时旧实例退出会释放 Mutex，
            // 新实例短等它交接，拿不到（旧实例还活着且不退）就退出，由壳的探活/重启路径收拾。
            // 比"起来发现端口被占再退出"更早拦截第二个实例。
            string mutexName = "OpenLoop.Bus." + role + "." + bind.Replace(':', '_').Replace('.', '_');
            using var single = new Mutex(initiallyOwned: false, mutexName);
            bool hasSingle = false;
            try
            {
                // 等 3 秒：旧实例换版退出/交接的时间窗；超时拿不到说明真有一个活着的同角色实例
                hasSingle = single.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (AbandonedMutexException)
            {
                // 持有人在没释放的情况下退出（崩了）：Mutex 状态被放弃，我们有权接管
                hasSingle = true;
            }
            if (!hasSingle)
            {
                Console.Error.WriteLine($"[{role}] 已有同角色实例在运行（{mutexName}），本进程退出");
                return 1;
            }

            using var host = new BusHost(role, bind);
            host.VersionDir = StringArg(args, "--version-dir") ?? AppContext.BaseDirectory;
            configure?.Invoke(host);
            if (!host.Start())
            {
                Console.Error.WriteLine($"[{role}] bus 启动失败（{bind}）");
                return 1;
            }

            Console.WriteLine($"[{role}] bus {host.Self.Bus} · 协议 {host.Self.Protocol} · 版本 {host.Self.Version}");
            HelloPeer(role, host.Self);

            var stop = new ManualResetEventSlim();
            host.ShutdownRequested += stop.Set;
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };

            // 自己那个壳的 pid：多壳共存（正式壳 + Bot）时按它精确取端点，不看谁最后写了发现文件
            OpenLoop.Service.Web.PuppetBridge.ParentShellPid = parent;
            using var watch = parent > 0
                ? ParentWatch.Start(parent, () =>
                {
                    Say($"[{role}] 父进程 {parent} 已退出，随之退出");
                    OpenLoop.Service.Web.PuppetBridge.ParentShellPid = 0;
                    host.Dispose();
                    Environment.Exit(0);
                }, () =>
                {
                    // 只换壳：旧壳交代过由新壳接手，就不跟着退出，改守护新壳
                    int next = ShellHandoff.NextShellPid(parent);
                    if (next > 0)
                    {
                        Say($"[{role}] 壳已重启，改守护新壳 pid {next}");
                        // 发现文件可能被顺延端口存活的假实例覆盖过：改守护时重写自己的登记（F-5b062a6b）
                        OpenLoop.Service.Web.PuppetBridge.ParentShellPid = next;
                        try { host.Reannounce(); } catch { }
                        return next;
                    }

                    // 多个壳共用同一个 A（正式壳 + 若干 Bot）：拉起自己的壳退出了，但别的壳还在用我，
                    // 就改守护那个壳而不是跟着死（§2.5）。找不到别的活壳才退出。
                    int other = OpenLoop.Service.Shell.ShellRegistry.FindLiveShell("shell");
                    if (other > 0)
                    {
                        Say($"[{role}] 拉起我的壳已退出，改守护在场的另一个壳 pid {other}");
                        OpenLoop.Service.Web.PuppetBridge.ParentShellPid = other;
                        try { host.Reannounce(); } catch { }
                        return other;
                    }
                    OpenLoop.Service.Web.PuppetBridge.ParentShellPid = 0;
                    return 0;
                })
                : null;
            if (parent > 0) Console.WriteLine($"[{role}] 守护父进程 {parent}");

            stop.Wait();
            return 0;
        }

        /// <summary>父进程（壳）退出后标准输出已经断了：写不出来也不能让日志把进程带走。</summary>
        private static void Say(string line)
        {
            try { Console.WriteLine(line); } catch { }
        }

        /// <summary>
        /// 发布辅助（不起 bus）：
        /// <c>--info</c> 打印本二进制的 role/version/protocol；
        /// <c>--write-manifest &lt;dir&gt; [--manifest-version X]</c> 把清单写进版本目录，顺带校验二进制版本与发布版本一致。
        /// </summary>
        private static bool TryManage(string[] args, string role, out int exitCode)
        {
            exitCode = 0;
            bool info = args != null && args.Any(a => string.Equals(a, "--info", StringComparison.OrdinalIgnoreCase));
            string manifestDir = StringArg(args, "--write-manifest");
            if (!info && string.IsNullOrWhiteSpace(manifestDir)) return false;

            string version = SelfVersion();
            if (!string.IsNullOrWhiteSpace(manifestDir))
            {
                string expected = StringArg(args, "--manifest-version");
                if (!string.IsNullOrWhiteSpace(expected) && !SourceSync.SameVersion(version, expected))
                {
                    Console.Error.WriteLine(
                        $"[{role}] 二进制版本 {version} 与发布版本 {expected} 不一致：先把 csproj <Version> 改成 {expected} 再发布");
                    exitCode = 2;
                    return true;
                }

                string dir = Path.GetFullPath(manifestDir.Trim());
                if (!File.Exists(VersionStore.ExePath(dir, role)))
                {
                    Console.Error.WriteLine($"[{role}] 版本目录里没有可执行文件：{dir}");
                    exitCode = 3;
                    return true;
                }

                var manifest = VersionManifest.Write(dir, role, version, BusProtocol.Version);
                Console.WriteLine(ManifestJson(manifest));
                return true;
            }

            Console.WriteLine(InfoJson(role, version, BusProtocol.Version));
            return true;
        }

        private static string InfoJson(string role, string version, int protocol)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteString("role", role);
                w.WriteString("version", version);
                w.WriteNumber("protocol", protocol);
                w.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }

        private static string ManifestJson(VersionManifest manifest)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteString("role", manifest.Role);
                w.WriteString("version", manifest.Version);
                w.WriteNumber("protocol", manifest.Protocol);
                w.WriteString("exeSha256", manifest.ExeSha256);
                w.WriteString("filesSha256", manifest.FilesSha256);
                w.WriteString("at", manifest.At);
                w.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>入口程序集自己的版本（A/I 各自 csproj 的 &lt;Version&gt;），去掉 +sha。</summary>
        private static string SelfVersion()
        {
            var assembly = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(HeadlessHost).Assembly;
            string raw = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                              .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                              .FirstOrDefault()?.InformationalVersion
                         ?? assembly.GetName().Version?.ToString(3)
                         ?? "unknown";
            string clean = SourceSync.ParseVersion(raw);
            return clean.Length > 0 ? clean : raw;
        }

        private static void HelloPeer(string role, RuntimeInfo self)
        {
            var peer = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(BusRoles.Other(role)));
            if (peer is not { IsAlive: true }) return;

            try
            {
                using var client = new BusClient(peer.Bus);
                client.HelloAsync(self).Wait(3000);
                Console.WriteLine($"[{role}] 已与 {peer.Role} 握手（{peer.Bus}）");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{role}] 握手失败（{peer.Bus}）：{ex.Message}");
            }
        }

        private static string StringArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            return null;
        }

        private static int IntArg(string[] args, string name)
            => int.TryParse(StringArg(args, name), out int value) && value > 0 ? value : 0;
    }
}
