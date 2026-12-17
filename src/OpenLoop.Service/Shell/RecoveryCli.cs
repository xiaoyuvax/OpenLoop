using System.Runtime.InteropServices;
using System.Text;
using OpenLoop.Core.Safety;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;

namespace OpenLoop.Service.Shell
{
    /// <summary>
    /// 命令行恢复入口：WinForms 壳起不来（进不了界面、够不到「关于」窗口）时的两条出路——
    /// <c>--recover-rollback</c> 退回上一版本、<c>--recover-latest</c> 拉最新官方源码迭代一版。
    /// 两条都**不启动窗体**：不开 Supervisor、不进消息循环，处理完就退出，
    /// 由用户下次正常启动 OpenLoop 时把 A/I 拉起来（换壳那一步交给交接 helper）。
    /// 结果同时写到 stdout（WinExe 要 AttachConsole 才看得见）与 runtime\recovery-last.txt。
    /// </summary>
    public static class RecoveryCli
    {
        public const string RollbackFlag = "--recover-rollback";
        public const string LatestFlag = "--recover-latest";
        public const string WorkspaceFlag = "--workspace";
        private const string ShellMutexName = "OpenLoop.Shell";

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleOutputCP(uint codePage);

        private const int AttachParentProcess = -1;

        public static bool IsRequested(string[] args)
            => Has(args, RollbackFlag) || Has(args, LatestFlag);

        internal static bool Has(string[] args, string flag)
            => args != null && args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

        /// <summary>入口：返回进程退出码（0 成功；1 操作失败；2 参数不对/已有壳在跑）。</summary>
        public static int Run(string[] args, TextWriter output = null)
        {
            var console = output ?? Console.Out;
            var lines = new List<string>();
            void Say(string text)
            {
                lines.Add(text);
                try { console.WriteLine(text); console.Flush(); } catch { }
            }

            if (output == null) AttachToParentConsole();

            bool latest = Has(args, LatestFlag);
            bool rollback = Has(args, RollbackFlag);
            if (latest && rollback)
            {
                Say("X 两个参数不能同时用：" + RollbackFlag + " / " + LatestFlag);
                Flush(lines);
                return 2;
            }

            Say("OpenLoop 恢复模式（不启动界面）：" + DateTimeOffset.Now.ToString("O"));
            Say(latest ? "动作：拉最新官方源码并迭代一版" : "动作：退回上一版本");

            string blocked = ShellRunningReason();
            if (blocked.Length > 0)
            {
                Say("[X] " + blocked);
                Flush(lines);
                return 2;
            }

            int code;
            try
            {
                code = (latest ? LatestAsync(args, Say) : RollbackAsync(Say)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Say("X 恢复中断：" + ex.Message);
                AppLog.Error("命令行恢复失败", ex);
                code = 1;
            }

            Flush(lines);
            return code;
        }

        /// <summary>
        /// 上一版本候选：previous.json 有登记、存档目录还在、且不是当前跑的那份
        /// （与「关于」窗口的退回按钮同一口径）。
        /// </summary>
        internal static List<(string Role, VersionEntry Entry)> RollbackTargets(VersionStore store)
        {
            store ??= new VersionStore();
            var targets = new List<(string, VersionEntry)>();
            foreach (string role in new[] { BusRoles.I, BusRoles.A })
            {
                var entry = store.Previous(role);
                if (entry == null || string.IsNullOrWhiteSpace(entry.Dir)) continue;
                if (!File.Exists(VersionStore.ExePath(entry.Dir, role))) continue;
                if (string.Equals(store.Current(role)?.Dir, entry.Dir, StringComparison.OrdinalIgnoreCase)) continue;
                targets.Add((role, entry));
            }
            return targets;
        }

        /// <summary>退回上一版本：先停掉还在跑的 A/I，再把存档装回 backends 并重新登记（不启动界面）。</summary>
        private static async Task<int> RollbackAsync(Action<string> say)
        {
            var store = new VersionStore();
            var targets = RollbackTargets(store);
            if (targets.Count == 0)
            {
                say("X 没有可退回的上一版本：versions\\previous.json 没有登记、存档目录已删，或当前已经是它。");
                return 1;
            }

            string runDir = Path.Combine(AppContext.BaseDirectory, "backends");
            foreach (var (role, entry) in targets)
                say($"- {role.ToUpperInvariant()} 目标：{entry.Version}（{entry.Dir}）");

            foreach (var (role, entry) in targets)
            {
                await StopAsync(role, say);
                string backup = Path.Combine(AppPaths.VersionsDir, role, "rollback-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                try
                {
                    ShellUpdate.Copy(entry.Dir, runDir, backup);
                }
                catch (Exception ex)
                {
                    say($"[X] {role.ToUpperInvariant()} 装回 backends 失败：{ex.Message}");
                    return 1;
                }

                store.Activate(role, entry, rememberPrevious: false);
                say($"[OK] {role.ToUpperInvariant()} 已退回 {entry.Version}（装进 backends，旧文件备份 {backup}）");
            }

            // 下一轮按「未发布」重编当前源码版本；与界面上的退回按钮同一处理
            VersionState.Forget(targets.Select(t => t.Role));
            say("完成：重新启动 OpenLoop 即可（A/I 下次由壳拉起）。");
            return 0;
        }

        /// <summary>
        /// 拉最新官方源码并迭代一版：对齐官方工作树 → 编译 → 发布 A/I 并装进 backends → 发布壳并交给交接 helper。
        /// 全程不启动界面；壳那一步如果 helper 起来了，本进程退出后由它覆盖安装目录并拉起新壳。
        /// </summary>
        private static async Task<int> LatestAsync(string[] args, Action<string> say)
        {
            var pull = await SourceSync.PullLatestAsync();
            say((pull.Ok ? "[OK] " : "[X] ") + pull.Detail);
            if (!pull.Ok) return 1;

            string root = SourceSync.SourceRoot;
            string runDir = Path.Combine(AppContext.BaseDirectory, "backends");
            string tree = Snapshots.Tree(root);

            var build = await Iteration.BuildAsync();
            say((build.Ok ? "[OK] " : "[X] ") + "编译：" + Report(build.Detail));
            if (!build.Ok) return 1;

            var store = new VersionStore();
            foreach (string role in new[] { BusRoles.A, BusRoles.I })
            {
                string version = SourceSync.RoleSourceVersion(role, root);
                if (string.IsNullOrWhiteSpace(version)) version = SourceSync.SourceVersion(root);

                var publish = await Iteration.PublishAsync(role, version);
                say((publish.Ok ? "[OK] " : "[X] ") + "发布 " + role.ToUpperInvariant() + "：" + Report(publish.Detail));
                if (!publish.Ok) return 1;

                Iteration.PinSource(publish.Detail, role, version, tree);
                await StopAsync(role, say);

                string backup = Path.Combine(AppPaths.VersionsDir, role, "rollback-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                try
                {
                    ShellUpdate.Copy(publish.Detail, runDir, backup);
                }
                catch (Exception ex)
                {
                    say($"[X] {role.ToUpperInvariant()} 装进 backends 失败：{ex.Message}");
                    return 1;
                }

                store.Activate(role, new VersionEntry
                {
                    Version = version,
                    Dir = publish.Detail,
                    Sha256 = Sha256(VersionStore.ExePath(publish.Detail, role)),
                    PublishMode = Iteration.FrameworkMode,
                    At = DateTimeOffset.Now.ToString("O")
                });
                say($"[OK] {role.ToUpperInvariant()} 已换到 {version}（旧文件备份 {backup}）");
            }

            // A/I 都换过：把这两个节点从基准里去掉，下一轮按新源码重算（与界面上迭代后的处理一致）
            VersionState.Forget([BusRoles.A, BusRoles.I]);

            string shellVersion = SourceSync.RoleSourceVersion("shell", root);
            var shell = await IterationRunner.PublishShellAsync(shellVersion);
            if (!shell.Ok)
            {
                say("[X] 发布壳失败（A/I 已换好）：" + Report(shell.Detail));
                return 1;
            }
            Iteration.PinSource(shell.Detail, "shell", shellVersion, tree);

            string workspace = WorkspaceArg(args);
            if (IterationRunner.LaunchRestarter(new ShellStage(shell.Detail, shellVersion), workspace))
            {
                say("[OK] 壳已发布：本进程退出后由交接 helper 覆盖安装目录并拉起新壳（新壳 8 秒内起不来会还原旧壳）");
            }
            else
            {
                say("- 壳没有换（helper 没起来）：A/I 已是新版本，重新启动 OpenLoop 用的还是当前这份壳");
            }

            say("完成。");
            return 0;
        }

        private static string Arg(string[] args, string flag)
        {
            for (int i = 0; i < (args?.Length ?? 0) - 1; i++)
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            return "";
        }

        /// <summary>`--workspace &lt;路径&gt;`：给交接 helper 的壳带回来，新壳仍对着同一个工作区。</summary>
        internal static string WorkspaceArg(string[] args)
        {
            string value = (Arg(args, WorkspaceFlag) ?? "").Trim();
            if (value.Length == 0) return "";
            try { return Path.GetFullPath(value); } catch { return value; }
        }

        /// <summary>让 WinExe 也能看到 stdout：附着到调用方的控制台（从资源管理器双击时静默失败）。</summary>
        private static void AttachToParentConsole()
        {
            if (!OperatingSystem.IsWindows()) return;
            try
            {
                if (!AttachConsole(AttachParentProcess)) return;
                // 附着到的控制台可能还是父进程的码页：中文结果不能因此变成乱码
                SetConsoleOutputCP(65001);
                var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
                {
                    AutoFlush = true
                };
                Console.SetOut(stdout);
            }
            catch
            {
            }
        }

        /// <summary>结果落一份到 runtime：cmd 里 WinExe 的输出可能压根看不到。</summary>
        private static void Flush(IReadOnlyList<string> lines)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                File.WriteAllLines(RecoveryLogPath, lines, new UTF8Encoding(false));
            }
            catch
            {
            }
            AppLog.Info("命令行恢复：" + string.Join(" | ", lines.Take(3)));
        }

        public static string RecoveryLogPath => Path.Combine(AppPaths.RuntimeDir, "recovery-last.txt");

        /// <summary>已经有一个壳在跑时不能动 backends（文件被占）：让用户先退出它。</summary>
        private static string ShellRunningReason()
        {
            if (!OperatingSystem.IsWindows()) return "";
            try
            {
                using var mutex = new Mutex(initiallyOwned: false, ShellMutexName, out _);
                try
                {
                    if (mutex.WaitOne(TimeSpan.Zero, false))
                    {
                        mutex.ReleaseMutex();
                        return "";
                    }
                }
                catch (AbandonedMutexException)
                {
                    return "";   // 持有人崩了：可以接管
                }
                return "已有一个 OpenLoop 壳在运行：先在任务管理器里结束它（它可能已经没有窗口了），再执行本命令";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>停掉还在跑的本角色实例（没有就算了）：装新文件前必须让出 backends 里的 exe。</summary>
        private static async Task StopAsync(string role, Action<string> say)
        {
            var info = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            if (info is not { IsAlive: true })
            {
                RuntimeInfo.RemoveStale(AppPaths.RuntimeFile(role));
                return;
            }

            say($"- 先停掉还在跑的 {role.ToUpperInvariant()}（pid {info.Pid}）");
            try
            {
                using var client = new BusClient(info.Bus);
                await client.ShutdownAsync("recover cli");
            }
            catch (Exception ex)
            {
                say($"- 优雅关闭 {role.ToUpperInvariant()} 失败（{ex.Message}），按进程已退出处理");
            }

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (DateTime.UtcNow < deadline && RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role)) is { IsAlive: true })
                await Task.Delay(300);
            RuntimeInfo.RemoveStale(AppPaths.RuntimeFile(role));
        }

        private static string Report(string detail)
        {
            string text = (detail ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length > 400 ? "…" + text[^400..] : text;
        }

        private static string Sha256(string path)
        {
            try
            {
                return File.Exists(path)
                    ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))
                        .ToLowerInvariant()
                    : "";
            }
            catch
            {
                return "";
            }
        }
    }
}
