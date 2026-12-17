using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Web;
using OpenLoop.Shell.Common;

namespace OpenLoop.Shell
{
    /// <summary>
    /// 启动壳（非 Windows 形态）：拉起 I 与 A，等退出信号，退出时收摊。
    /// Windows 形态由 OpenLoop.App 提供同一套 Supervisor，只是多了 WinForms 界面。
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (ShellUpdate.IsRequested(args))
                return ShellUpdate.Run(args);
            if (ShellUpdate.IsRestartRequested(args))
                return ShellUpdate.Restart(args);

            // 命令行恢复（与 Windows 壳同一份实现）：界面/服务起不来时的两条出路
            if (RecoveryCli.IsRequested(args))
                return RecoveryCli.Run(args);

            // 状态存档（docs/DESIGN-STATE-HISTORY.md）：启动后与退出前各留全局与当前工作区快照，启动顺手老化 pruned-backup
            string stateWorkspace = OpenLoop.Service.Config.AppSettings.Load()?.Workspace ?? "";
            OpenLoop.Service.Storage.StateHistory.Install();
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                OpenLoop.Service.Storage.StateHistory.SnapshotNow("startup");
                if (!string.IsNullOrWhiteSpace(stateWorkspace))
                    OpenLoop.Service.Storage.StateHistory.Snapshot(OpenLoop.Service.Storage.StateScope.Workspace, stateWorkspace, "startup");
                OpenLoop.Service.Storage.ChatHistory.AgePrunedBackups();
            });
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                OpenLoop.Service.Storage.StateHistory.SnapshotNow("exit");
                if (!string.IsNullOrWhiteSpace(stateWorkspace))
                    OpenLoop.Service.Storage.StateHistory.Snapshot(OpenLoop.Service.Storage.StateScope.Workspace, stateWorkspace, "exit");
            };

            // 更新过的版本记在 current.json：先看它，再看随包 backends/（与 Windows 壳一致）
            var store = new VersionStore();

            // 工作区初始化（docs/DESIGN-INIT.md）：--init 初始化工作区，--init bot 初始化 Bot
            if (WorkspaceInit.IsRequested(args))
            {
                string verb = WorkspaceInit.ParseVerb(args, out string verbError);
                if (verb == null)
                {
                    Console.Error.WriteLine("✗ " + verbError);
                    return 2;
                }
                string initWorkspace = ResolveWorkspaceArg(args);
                if (verb == "bot")
                    return BotInit.Run(initWorkspace, BotInit.IsPortable(args));
                return WorkspaceInit.Run(initWorkspace, WorkspaceInit.IsForce(args));
            }

            // Bot 无头形态（docs/DESIGN-BOT-MODE.md §5.4）：只起 A，不开 I；界面走 A 的 /?key=
            if (IsBotRequested(args))
                return RunBotHeadless(args, store);

            string aPath = Resolve(args, "--a", "OPENLOOP_A_PATH", BusRoles.A, store);
            string iPath = Resolve(args, "--i", "OPENLOOP_I_PATH", BusRoles.I, store);            if (aPath == null || iPath == null)
            {
                Console.Error.WriteLine(
                    "找不到 A/I 可执行文件。用 --a/--i 或 OPENLOOP_A_PATH/OPENLOOP_I_PATH 指定路径；" +
                    "默认在壳所在目录及其 backends/ 下找 " + ExeName(BusRoles.A) + " 与 " + ExeName(BusRoles.I) + "。");
                return 2;
            }

            using var supervisor = new Supervisor();
            var infoI = supervisor.Ensure(BusRoles.I, iPath);
            var infoA = supervisor.Ensure(BusRoles.A, aPath);
            supervisor.StartHealthWatch();
            // 壳自更新的 helper 靠这个标记判断「新壳真的起来了」
            OpenLoop.Service.Source.IterationRunner.MarkShellStarted();

            using var web = new WebShellHost(new WebShellOptions { Mode = WebShellMode.Formal });
            bool webStarted = web.Start();
            if (webStarted) ShellRegistry.Register("shell", "", "OpenLoop", null, web.Endpoint);
            using var shellBeat = webStarted
                ? new System.Threading.Timer(_ => ShellRegistry.Heartbeat(null, null, null, null, web.Endpoint), null, 5000, 30000)
                : null;

            if (infoA != null && infoI != null)
            {
                Console.WriteLine($"[OpenLoop] A {infoA.Bus} · I {infoI.Bus}");
                // 浏览器入口：?key= 换 Cookie（Web 界面与 bus 用同一把 key）。
                string key = KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
                if (webStarted)
                    Console.WriteLine($"[OpenLoop] 界面 http://{web.Endpoint}/?key={key}");
                else
                    Console.WriteLine("[OpenLoop] Web 宿主未启动，看上面的日志");
                Console.WriteLine("[OpenLoop] Ctrl+C / SIGTERM 退出");
            }
            else
            {
                Console.WriteLine("[OpenLoop] 有进程未就绪，看上面的日志");
            }

            var stop = new ManualResetEventSlim();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { web.Stop(); ShellRegistry.Unregister(); supervisor.StopAll(); };
            using var sigterm = OperatingSystem.IsWindows()
                ? null
                : System.Runtime.InteropServices.PosixSignalRegistration.Create(
                    System.Runtime.InteropServices.PosixSignal.SIGTERM, context =>
                    {
                        context.Cancel = true;
                        stop.Set();
                    });

            stop.Wait();
            web.Stop();
            ShellRegistry.Unregister();
            return 0;
        }

        private static string Resolve(string[] args, string argName, string variable, string role, VersionStore store)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], argName, StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(args[i + 1]);
            }

            string fromEnv = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(fromEnv)) return Path.GetFullPath(fromEnv);

            string current = store?.Exe(role);
            if (!string.IsNullOrWhiteSpace(current)) return Path.GetFullPath(current);

            // 与 Windows 壳一致的布局：A/I 在 backends/ 子目录（各自带依赖），也可与壳并排。
            foreach (string dir in new[] { Path.Combine(AppContext.BaseDirectory, "backends"), AppContext.BaseDirectory })
            {
                string candidate = Path.Combine(dir, ExeName(role));
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private static string ExeName(string role)
        {
            string name = "OpenLoop." + role.ToUpperInvariant();
            return OperatingSystem.IsWindows() ? name + ".exe" : name;
        }

        /// <summary>初始化用的工作区：--workspace 指定，否则启动路径（与 BotShell.ResolveWorkspace 同口径）。</summary>
        private static string ResolveWorkspaceArg(string[] args)
        {
            for (int i = 0; i < (args?.Length ?? 0) - 1; i++)
            {
                if (string.Equals(args[i], "--workspace", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(args[i + 1]);
            }
            return Path.GetFullPath(Directory.GetCurrentDirectory());
        }

        private static bool IsBotRequested(string[] args)
            => args != null && args.Any(a =>
                string.Equals(a, "-BotMode", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--bot", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--bot-mode", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Bot 无头形态：只起 A（不起 I），工作区 = 启动路径，界面在浏览器里（A 的 wwwroot，
        /// /api/capabilities 返回 bot=true，前端走单会话页）。
        /// </summary>
        private static int RunBotHeadless(string[] args, VersionStore store)
        {
            string workspace = Directory.GetCurrentDirectory();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--workspace", StringComparison.OrdinalIgnoreCase))
                    workspace = Path.GetFullPath(args[i + 1]);
            }

            // 同一工作区第二个 Bot：全套进程都拒绝（与 Bot 壳同一口径，§7.1）
            var lease = OpenLoop.Service.Shell.WorkspaceLease.Acquire(
                workspace, OpenLoop.Service.Shell.WorkspaceLease.Bot,
                Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar)), out string holder);
            if (lease == null)
            {
                Console.Error.WriteLine("该工作区已有 Bot 在跑：" + (holder ?? "(拿不到租约)"));
                return 3;
            }

            try
            {
                string aPath = Resolve(args, "--a", "OPENLOOP_A_PATH", BusRoles.A, store);
                if (aPath == null)
                {
                    Console.Error.WriteLine("找不到 A 可执行文件（--a / OPENLOOP_A_PATH / backends/）。");
                    return 2;
                }

                using var supervisor = new Supervisor
                {
                    // A 据此在 /api/capabilities 里回报 bot=true（Web 单会话页）
                    ExtraArgs = ["--bot-workspace", workspace, "--bot-name",
                        Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar))]
                };
                var infoA = supervisor.Ensure(BusRoles.A, aPath);
                supervisor.StartHealthWatch([BusRoles.A]);
                if (infoA == null)
                {
                    Console.Error.WriteLine("[OpenBot] A 未就绪，看上面的日志");
                    return 1;
                }

                string botName = Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar));
                using var web = new WebShellHost(new WebShellOptions
                {
                    Mode = WebShellMode.Bot,
                    BotWorkspace = workspace,
                    BotName = botName
                });
                bool webStarted = web.Start();
                if (webStarted) ShellRegistry.Register("bot", workspace, botName, null, web.Endpoint);
                using var shellBeat = webStarted
                    ? new System.Threading.Timer(_ => ShellRegistry.Heartbeat(null, null, null, null, web.Endpoint), null, 5000, 30000)
                    : null;

                string key = KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
                Console.WriteLine($"[OpenBot] A {infoA.Bus}");
                if (webStarted)
                    Console.WriteLine($"[OpenBot] 界面 http://{web.Endpoint}/?key={key}");
                else
                    Console.WriteLine("[OpenBot] Web 宿主未启动，看上面的日志");
                Console.WriteLine($"[OpenBot] 工作区 {workspace}");
                Console.WriteLine("[OpenBot] Ctrl+C / SIGTERM 退出");

                var stop = new ManualResetEventSlim();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
                AppDomain.CurrentDomain.ProcessExit += (_, _) => { web.Stop(); ShellRegistry.Unregister(); supervisor.StopAll(); ReleaseLease(workspace); };
                using var sigterm = OperatingSystem.IsWindows()
                    ? null
                    : System.Runtime.InteropServices.PosixSignalRegistration.Create(
                        System.Runtime.InteropServices.PosixSignal.SIGTERM, context =>
                        {
                            context.Cancel = true;
                            stop.Set();
                        });

                stop.Wait();
                web.Stop();
                ShellRegistry.Unregister();
                ReleaseLease(workspace);
                return 0;
            }
            finally
            {
                ReleaseLease(workspace);
            }
        }

        private static void ReleaseLease(string workspace)
        {
            try { OpenLoop.Service.Shell.WorkspaceLease.Release(workspace); } catch { }
        }
    }
}
