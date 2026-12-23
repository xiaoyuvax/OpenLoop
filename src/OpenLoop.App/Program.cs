using OpenLoop.Service.Bus;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Shell;
using OpenLoop.Shell.Common;

namespace OpenLoop.App
{
    internal static class Program
    {
        /// <summary>壳异常退出前的兜底保存；MainForm 建好后挂上来（没挂就是空操作）。</summary>
        internal static Action EmergencySave { get; set; }

        /// <summary>监管进程发的连接异常告警：MainForm 起来后挂上来，没起来就只落盘。</summary>
        internal static Action<string, string> HealthAlert { get; set; } = (title, text) =>
            AppLog.Error("连接异常告警：" + title + " " + text);

        /// <summary>退出兜底（强制退出前）收掉 Supervisor 拉起的 A/I：Environment.Exit 不走 using 的 Dispose，
        /// 不调它会让「退出后壳没了、A/I 还在」（F-54e50989）。</summary>
        internal static Action StopWorkers { get; set; }

        [STAThread]
        private static void Main(string[] args)
        {
            LogRole.Use("shell");
            // 壳自更新 helper：新壳把自己这份覆盖到安装目录，成功/失败都不用脚本
            // 两个 helper 都带等待横幅：旧壳退出到新壳进界面之间用户看不到任何进度
            if (ShellUpdate.IsRequested(args))
            {
                ShellRestartUi.Run(args, restart: false);
                return;
            }
            // 同版本重启 helper：等旧壳退出再把安装目录里的壳拉起来
            if (ShellUpdate.IsRestartRequested(args))
            {
                ShellRestartUi.Run(args, restart: true);
                return;
            }
            // 命令行恢复：界面起不来时的两条出路（退回上一版本 / 拉最新官方源码迭代一版）。
            // 必须排在窗体、单实例 Mutex 之前——正是「界面进不去」时用，不能在启动阶段拦下它。
            if (RecoveryCli.IsRequested(args))
            {
                Environment.ExitCode = RecoveryCli.Run(args);
                return;
            }
            // 工作区初始化：--init 初始化工作区，--init bot 初始化 Bot（做完就退出，不开窗口）
            // 设计见 docs/DESIGN-INIT.md；--init bot 直接复用 BotInit.Run
            if (OpenLoop.Service.Shell.WorkspaceInit.IsRequested(args))
            {
                string workspace = BotShell.ResolveWorkspace(args);
                string verb = OpenLoop.Service.Shell.WorkspaceInit.ParseVerb(args, out string verbError);
                if (verb == null)
                {
                    Console.Error.WriteLine("✗ " + verbError);
                    Environment.ExitCode = 2;
                    return;
                }
                Environment.ExitCode = verb == "bot"
                    ? OpenLoop.Service.Shell.BotInit.Run(
                        workspace, OpenLoop.Service.Shell.BotInit.IsPortable(args))
                    : OpenLoop.Service.Shell.WorkspaceInit.Run(
                        workspace, OpenLoop.Service.Shell.WorkspaceInit.IsForce(args));
                return;
            }
            // Bot 模式：单会话窗口 + 只拉 A（docs/DESIGN-BOT-MODE.md）
            if (BotShell.IsRequested(args))
            {
                BotShell.Run(args);
                return;
            }

            // 正式壳单实例（F-5b062a6b 同源问题）：壳是唯一的 Supervisor，两个壳会各拉起一套 A/I、
            // 抢同一批端口与 runtime 文件。helper 分支在上面已返回，只有正式壳会走到这里持锁。
            // 换版/重启时旧壳先退出再拉新壳（helper WaitExit 保证），Mutex 已释放，新壳可正常获得。
            using (var single = new Mutex(initiallyOwned: false, "OpenLoop.Shell"))
            {
                bool owned;
                try
                {
                    owned = single.WaitOne(TimeSpan.FromSeconds(3));
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // 持有人在未释放时退出（崩了）：接管
                }
                if (!owned)
                {
                    // 第二次启动：把已在运行的壳窗口唤回前台，而不是静默退出（用户以为重启没反应，
                    // 转去任务管理器把壳/A/I 全部强杀 → 运行中的轮次丢尾巴，F-54e50989）
                    if (ShellActivate.Signal())
                    {
                        ExitTrace.Write("退出：已有壳实例在运行（单实例 Mutex），已唤回其窗口");
                        return;
                    }
                    AppLog.Warn("已有 OpenLoop 壳实例在运行，本进程退出");
                    ExitTrace.Write("退出：已有壳实例在运行（单实例 Mutex），唤回窗口失败");
                    try
                    {
                        MessageBox.Show(
                            "OpenLoop 已在运行（可能缩在系统托盘）：请在任务栏托盘区双击图标显示窗口，右键菜单可退出或重启。",
                            "OpenLoop", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch { }
                    return;
                }

                try
                {
                    RunShell(args);
                }
                finally
                {
                    try { single.ReleaseMutex(); } catch { }
                }
            }
        }

        /// <summary>正式壳主体：初始化 UI、拉起 A/I、进消息循环。持壳级 Mutex 期间运行。</summary>
        private static void RunShell(string[] args)
        {
            // 唤回窗口的事件必须在建窗体之前就存在：MainForm 构造期间（加载历史会话）第二次启动
            // 来唤回时会找不到事件而静默退出，用户以为「重启没反应」（F-54e50989）。
            using var activate = ShellActivate.Create();
            ApplicationConfiguration.Initialize();
            SelectHitArea.Install();
            BrowserLockFilter.Install();
            SystemMenuImprove.Install();
            Startup.Parse(args);

            var startup = AppSettings.Load();
            Localization.Apply(startup.Language);
            UiStyle.Apply(UiStyle.Parse(startup.Theme));
            UiStyle.InstallBackgroundDefaults();
            AppFont.Initialize(startup.UiFontScale);

            Application.ThreadException += (_, e) =>
            {
                // 先把界面里跑着的会话落一次盘：A 只保 Worker 的历史，Loop 的正文没有别人替它保存
                try { EmergencySave?.Invoke(); } catch { }
                AppLog.Error("未处理的界面异常", e.Exception);
                ExitTrace.Write("未处理的界面异常：" + e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                AppLog.Error("未处理的异常", e.ExceptionObject as Exception);
                ExitTrace.Write("未处理的异常（进程即将退出）：" + e.ExceptionObject);
            };
            // 正常退出（关窗 / Application.Exit）与「被外部杀掉」在这里分开记：后者不会留下任何一行
            Application.ApplicationExit += (_, _) =>
            {
                ExitTrace.Write("退出：ApplicationExit（正常退出流程）");
                OpenLoop.Service.Storage.StateHistory.SnapshotNow("exit");
                if (!string.IsNullOrWhiteSpace(startup.Workspace))
                    OpenLoop.Service.Storage.StateHistory.Snapshot(OpenLoop.Service.Storage.StateScope.Workspace, startup.Workspace, "exit");
            };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => ExitTrace.Write("退出：ProcessExit");

            AppLog.Info("OpenLoop 启动");
            ExitTrace.Write("启动：" + Environment.ProcessPath + " " + string.Join(" ", args));
            // 状态存档（docs/DESIGN-STATE-HISTORY.md）：启动后留全局与当前工作区快照，顺手老化 pruned-backup
            OpenLoop.Service.Storage.StateHistory.Install();
            _ = Task.Run(() =>
            {
                OpenLoop.Service.Storage.StateHistory.SnapshotNow("startup");
                if (!string.IsNullOrWhiteSpace(startup.Workspace))
                    OpenLoop.Service.Storage.StateHistory.Snapshot(OpenLoop.Service.Storage.StateScope.Workspace, startup.Workspace, "startup");
                OpenLoop.Service.Storage.ChatHistory.AgePrunedBackups();
            });

            // 壳只负责拉起 A（Worker）。界面是它的客户端，不再在自己的进程里跑 Agent。
            var store = new VersionStore();
            // 只换壳的交接：公开本进程 pid，留在旧壳下的 A/I 认领后改守护这里，重启前后的会话不断
            ShellHandoff.PublishShell();
            // 在场壳清单：A/I 的父壳退出时据此改守护在场的另一个壳（正式壳 + Bot 共用同一个 A，§2.5）。
            // 端点不在这一处登记：本进程的 Puppet 还没起来，写进去的就是一条「有壳无端点」的条目，
            // 别的壳退出时 HandOver 找不到它、A/I 也取不到端点。登记与心跳统一在 PuppetHost.Start（拿到端点之后）。
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { ShellRegistry.Unregister(); } catch { } };
            using var supervisor = new Supervisor(message => AppLog.Info(message), store,
                alert: (title, text) => HealthAlert(title, text));
            StopWorkers = supervisor.StopAll;
            supervisor.PruneArchives();
            try
            {
                string exe = Environment.GetEnvironmentVariable("OPENLOOP_A_PATH");
                if (string.IsNullOrWhiteSpace(exe)) exe = InstalledExe(store, BusRoles.A);
                if (supervisor.Ensure(BusRoles.A, exe) == null)
                    AppLog.Error("Worker 未就绪，任务将无法执行：" + exe);

                string loopExe = Environment.GetEnvironmentVariable("OPENLOOP_I_PATH");
                if (string.IsNullOrWhiteSpace(loopExe)) loopExe = InstalledExe(store, BusRoles.I);
                if (supervisor.Ensure(BusRoles.I, loopExe) == null)
                    AppLog.Error("Loop 未就绪，演进/回滚将不可用：" + loopExe);

                supervisor.StartHealthWatch();
            }
            catch (Exception ex)
            {
                AppLog.Error("启动 Worker 失败", ex);
            }

            using var form = new MainForm();
            if (activate != null)
            {
                var activateThread = new Thread(() =>
                {
                    while (!form.IsDisposed)
                    {
                        try
                        {
                            if (!activate.WaitOne(500)) continue;
                            if (form.IsDisposed) break;
                            form.BeginInvoke(new Action(form.ShowFromTray));
                        }
                        catch
                        {
                            break;
                        }
                    }
                }) { IsBackground = true, Name = "shell-activate" };
                activateThread.Start();
            }
            Application.Run(form);
            ExitTrace.Write("退出：Application.Run 返回");
            AppLog.Info("OpenLoop 退出");
        }

        /// <summary>
        /// A/I 一律从安装目录的 <c>backends\</c> 启动（与壳同处安装目录）；<c>versions\</c> 只是版本存档与回退源。
        /// 只有 backends 缺文件（旧布局或裁剪安装）时才退回登记版本，免得整机起不来。
        /// </summary>
        private static string InstalledExe(VersionStore store, string role)
        {
            string exe = Path.Combine(AppContext.BaseDirectory, "backends", VersionStore.ExeName(role));
            return File.Exists(exe) ? exe : store.Exe(role) ?? exe;
        }
        private static void Dump(string kind, Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenLoop");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.log"),
                    $"[{DateTime.Now:O}] {kind}\n{ex}\n\n");
            }
            catch { }
        }

        /// <summary>第二次启动壳时唤回已在运行的那个窗口（跨进程命名事件，不走 UI 自动化）。</summary>
        private static class ShellActivate
        {
            private const string EventName = "OpenLoop.Shell.Activate";

            public static System.Threading.EventWaitHandle Create()
            {
                try { return new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, EventName); }
                catch { return null; }
            }

            public static bool Signal()
            {
                try
                {
                    using var handle = System.Threading.EventWaitHandle.OpenExisting(EventName);
                    handle.Set();
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }
    }
}
