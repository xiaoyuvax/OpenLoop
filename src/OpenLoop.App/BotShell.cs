using System.Diagnostics;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Sessions;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Web;
using OpenLoop.Shell.Common;

namespace OpenLoop.App
{
    /// <summary>
    /// Bot 模式（<c>OpenLoop.exe -BotMode</c>）：单会话窗口 + 只拉 A。
    ///
    /// 与前缀匹配同一套思路（docs/DESIGN-BOT-MODE.md）：
    /// - 只起 A（不起 I）：I 自带演进/迭代且端口全机单实例，Bot 抢不到也不该有；
    /// - 工作区 = 启动路径；拿「同工作区第二个 Bot」租约（§7.1）；
    /// - 每次启动开**新**会话（§5.1），旧会话留在 &lt;workspace&gt;/.openloop/chats；
    /// - 界面复用 MainForm 的单会话形态（§5）。
    /// </summary>
    internal static class BotShell
    {
        public static bool IsRequested(string[] args)
            => args != null && args.Any(a =>
                string.Equals(a, "-BotMode", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--bot", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--bot-mode", StringComparison.OrdinalIgnoreCase));

        /// <summary>启动路径（或 --workspace 指定）。</summary>
        public static string ResolveWorkspace(string[] args)
        {
            for (int i = 0; i < (args?.Length ?? 0) - 1; i++)
            {
                if (string.Equals(args[i], "--workspace", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(args[i + 1]);
            }
            return Path.GetFullPath(Directory.GetCurrentDirectory());
        }

        public static string ResolveName(string[] args, string workspace)
        {
            for (int i = 0; i < (args?.Length ?? 0) - 1; i++)
            {
                if (string.Equals(args[i], "--name", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(args[i + 1]))
                    return args[i + 1].Trim();
            }
            string name = Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar));
            return string.IsNullOrWhiteSpace(name) ? "Bot" : name;
        }

        private static string ResolveA(string[] args)
        {
            for (int i = 0; i < (args?.Length ?? 0) - 1; i++)
            {
                if (string.Equals(args[i], "--a-path", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(args[i + 1]);
            }

            string env = Environment.GetEnvironmentVariable("OPENLOOP_A_PATH");
            if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);

            var store = new VersionStore();
            string current = store.Exe(BusRoles.A);
            if (!string.IsNullOrWhiteSpace(current)) return Path.GetFullPath(current);

            string exe = VersionStore.ExeName(BusRoles.A);
            foreach (string dir in new[] { Path.Combine(AppContext.BaseDirectory, "backends"), AppContext.BaseDirectory })
            {
                string candidate = Path.Combine(dir, exe);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        public static void Run(string[] args)
        {
            string workspace = ResolveWorkspace(args);
            string name = ResolveName(args, workspace);

            // 同工作区第二个 Bot：拒绝（唯一硬拦的情形，§7.1）
            var lease = WorkspaceLease.Acquire(workspace, WorkspaceLease.Bot, name, out string holder);
            if (lease == null)
            {
                string message = holder == null
                    ? "该工作区被占用（拿不到租约）"
                    : "该工作区已有 Bot 在跑：" + holder;
                AppLog.Warn("Bot 启动被拒：" + message);
                ExitTrace.Write("Bot 启动被拒：" + message);
                if (Environment.UserInteractive)
                    MessageBox.Show(message + Environment.NewLine + Environment.NewLine +
                                    "先退出那个 Bot，或等它的心跳过期（5 分钟）。",
                        "OpenBot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else Console.Error.WriteLine(message);
                return;
            }

            // 单实例键按工作区（同一工作区一个 Bot）：与租约互补，防"双击两次"
            using var single = new Mutex(initiallyOwned: false, "OpenLoop.Bot." + Hash(workspace));
            bool owned;
            try
            {
                owned = single.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }
            if (!owned)
            {
                WorkspaceLease.Release(workspace);
                AppLog.Warn("同一工作区已有 Bot 实例在运行，本进程退出");
                ExitTrace.Write("退出：同一工作区已有 Bot 实例");
                return;
            }

            try
            {
                RunBot(args, workspace, name);
            }
            finally
            {
                WorkspaceLease.Release(workspace);
                try { single.ReleaseMutex(); } catch { }
            }
        }

        private static void RunBot(string[] args, string workspace, string name)
        {
            ApplicationConfiguration.Initialize();
            SelectHitArea.Install();
            BrowserLockFilter.Install();
            SystemMenuImprove.Install();

            var startup = AppSettings.Load();
            Localization.Apply(startup.Language);
            UiStyle.Apply(UiStyle.Parse(startup.Theme));
            UiStyle.InstallBackgroundDefaults();
            AppFont.Initialize(startup.UiFontScale);

            // 临时测试开关（bot 命令行注入，用于对比 WS_EX_COMPOSITED / ChatFlow 双缓冲的表现，测完可去掉）
            //  --composed 0/1  主窗体是否用 WS_EX_COMPOSITED（默认 1）
            //  --nobuffer      关闭 ChatFlowControl 自身双缓冲（交给整窗合成）
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--composed" && i + 1 < args.Length && args[i + 1] == "0") UiStyle.ComposeWindow = false;
                if (args[i] == "--nobuffer") ChatFlow.ChatFlowControl.DisableOwnDoubleBuffer = true;
                if (args[i] == "--noinherit") UiStyle.NoInheritBackground = true;
            }

            // 身份登记（不含会话 id：每次启动都开新会话）
            var identity = BotIdentity.Load(workspace) ?? new BotIdentity
            {
                Name = name,
                CreatedAt = DateTimeOffset.Now.ToString("O")
            };
            if (string.IsNullOrWhiteSpace(identity.Name)) identity.Name = name;
            identity.LaunchCount++;
            identity.Save(workspace);

            AppLog.Info($"OpenBot 启动：{identity.Name}（{workspace}，第 {identity.LaunchCount} 次）");
            ExitTrace.Write("启动 Bot：" + Environment.ProcessPath + " " + string.Join(" ", args));

            // 只拉 A（不拉 I）：A 已健康就认领，否则自拉起
            string aExe = ResolveA(args);
            using var supervisor = new Supervisor(message => AppLog.Info(message),
                alert: (title, text) => AppLog.Error("连接异常告警： " + title + " " + text))
            {
                // Bot 专用的 A：Web 单会话页据此裁界面（§5.4）。Adopt 已有 A 时忽略（别人拉起的形态由它定）
                ExtraArgs = ["--bot-workspace", workspace, "--bot-name", name ?? ""]
            };
            RuntimeInfo info = null;
            if (!string.IsNullOrWhiteSpace(aExe))
            {
                try
                {
                    info = supervisor.Ensure(BusRoles.A, aExe);
                }
                catch (Exception ex)
                {
                    AppLog.Error("启动 Worker 失败", ex);
                }
            }
            if (info == null)
                AppLog.Error("Worker 未就绪，Bot 无法执行任务：A 路径 = " + (aExe ?? "(未找到)"));
            else
                supervisor.StartHealthWatch([BusRoles.A]);

            // 心跳：每 30 秒刷新一次租约，别让别的 Bot 把有效租约当残留抢走
            using var beat = new System.Threading.Timer(
                _ => WorkspaceLease.Heartbeat(workspace), null,
                TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

            // 在场壳清单：A/I 父壳退出时据此改守护另一个壳（§2.5）。心跳带上本进程 Puppet 端点：
            // 不带端点的那条对 A/I 没用（LiveEndpoint 只认登记了端点的活壳），Bot 退出时也就无从让渡。
            ShellRegistry.Register("bot", workspace, identity.Name, "");
            using var shellBeat = new System.Threading.Timer(
                _ => ShellRegistry.Heartbeat(PuppetHost.Endpoint, "bot", workspace, identity.Name), null,
                TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));

            using var form = new MainForm(botMode: true, botWorkspace: workspace, botName: identity.Name);

            // 自愈看门狗（§5.2）：停滞 / 发呆 / 连续失败 → 重启本进程（重启即开新会话，§5.1）
            using var watchdog = new BotWatchdog(workspace, form.BotSessionId,
                restart: () => RestartSelf(workspace, identity.Name),
                notify: text =>
                {
                    AppLog.Warn(text);
                    try { form.ShowBotNotice(text); } catch { }
                });
            form.SessionObserved = (state, steps, answered, failed) =>
                watchdog.Observe(state, steps, answered, failed);
            form.UserActed = () => watchdog.UserActed();
            watchdog.Start();

            Application.Run(form);
            ShellRegistry.Unregister();
            AppLog.Info("OpenBot 退出");
        }

        /// <summary>
        /// 重启本壳：起一个脱离自己的新 Bot 进程（同一工作区、同一名字），然后退出本进程。
        /// 与「关窗即退出」不同——这里是有意的进程级自愈，新进程会开一个新会话。
        /// </summary>
        private static void RestartSelf(string workspace, string name)
        {
            try
            {
                string exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return;
                var info = new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                info.ArgumentList.Add("-BotMode");
                info.ArgumentList.Add("--workspace");
                info.ArgumentList.Add(workspace);
                info.ArgumentList.Add("--name");
                info.ArgumentList.Add(name ?? "");
                // 新进程要等本进程退出后才能拿到租约与单实例锁：交给它自己重试即可
                System.Diagnostics.Process.Start(info);
            }
            catch (Exception ex)
            {
                AppLog.Error("拉起新的 Bot 进程失败", ex);
                return;
            }

            // 本进程退场（关窗流程负责收摊、释放租约）
            Environment.Exit(0);
        }

        private static string Hash(string text)
        {
            byte[] bytes = System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes((text ?? "").ToLowerInvariant()));
            return Convert.ToHexString(bytes)[..8].ToLowerInvariant();
        }
    }
}
