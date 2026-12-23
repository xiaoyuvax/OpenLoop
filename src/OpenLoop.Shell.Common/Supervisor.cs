using System.Diagnostics;
using System.Text;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;

namespace OpenLoop.Shell.Common
{
    /// <summary>
    /// 壳的进程监管：拉起 A/I、盯退出、按防抖重启、处理更新交接、退出时收摊。
    /// 壳是唯一 spawner——A/I 自己不会拉起对方，避免互相拉起成环；
    /// 更新也只是「写下交接单然后退出」，换不换、换成什么由壳决定。
    /// </summary>
    public sealed class Supervisor : IDisposable
    {
        private readonly Dictionary<string, Process> _children = new();
        private readonly Dictionary<string, string> _exePaths = new();

        /// <summary>
        /// 自己 Spawn 的子进程（退出时**要**收掉）。不在集合里的就是 Adopt 来的——别人拉起的 A，
        /// 我们只是借用，退出时只解除监护、不 shutdown（否则关一个 Bot 会把正式壳的 A 掐掉，§2.5）。
        /// </summary>
        private readonly HashSet<string> _owned = new();
        private readonly HashSet<string> _updating = new();
        private readonly RestartGuard _guard = new(3, TimeSpan.FromMinutes(1));
        private readonly RestartGuard _probeGuard = new(3, TimeSpan.FromMinutes(2));
        private readonly RestartGuard _updates = new(2, TimeSpan.FromMinutes(10));
        private readonly Dictionary<string, DateTime> _started = new();
        private readonly Dictionary<string, int> _shortLived = new();
        private static readonly TimeSpan ShortLife = TimeSpan.FromSeconds(20);
        private const int FlapLimit = 3;
        private readonly object _lock = new();
        private readonly Dictionary<string, object> _spawnGates = new();
        private readonly Action<string> _log;
        private readonly bool _logToFile;
        private readonly VersionStore _store;
        private readonly string _runDir;
        private bool _stopping;

        private readonly Action<string, string> _alert;
        private readonly HashSet<string> _alerted = new();
        /// <summary>
        /// 探活循环的取消源。不能把 Task 当 IDisposable 存着——它没跑完就 Dispose 会抛
        /// InvalidOperationException（壳退出收摊时 exit.log 里两次都是这条）。
        /// </summary>
        private CancellationTokenSource _watchCts;

        public Supervisor(Action<string> log = null, VersionStore store = null, string runDir = null,
            Action<string, string> alert = null)
        {
            // 没接日志回调的是无窗壳（OpenLoop.Shell）：没有控制台也没有 AppLog，只能自己写文件
            _logToFile = log == null;
            _log = log ?? Console.WriteLine;
            _alert = alert;
            _store = store ?? new VersionStore();
            _runDir = string.IsNullOrWhiteSpace(runDir)
                ? Path.Combine(AppContext.BaseDirectory, "backends")
                : Path.GetFullPath(runDir);
        }

        /// <summary>
        /// 运行目录：A/I 的二进制一律从这里启动（与壳同处安装目录）；<c>versions\</c> 只是版本存档与回退源。
        /// </summary>
        public string RunDir => _runDir;

        /// <summary>
        /// 启动时清一次存档：每个角色只留「当前 + 上一版」。A/I 按登记排除正在跑与可回退的，
        /// 壳没有登记（它从安装目录跑），按最新两份留。
        /// </summary>
        public void PruneArchives()
        {
            foreach (string role in new[] { BusRoles.A, BusRoles.I, "shell" })
            {
                try { _store.Prune(role); } catch { }
            }
        }

        /// <summary>换版前把会被覆盖的文件存进 versions\&lt;role&gt;\rollback-&lt;时间&gt;，安装失败时用它还原。</summary>
        private static string BackupDir(string role)
            => Path.Combine(AppPaths.VersionsDir, role, "rollback-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        /// <summary>把存档目录覆盖进运行目录（旧文件先进备份）；返回备份目录，安装失败时交给 <see cref="ShellUpdate.Restore"/>。</summary>
        internal static string InstallToRunDir(string archive, string runDir, string backup)
        {
            ShellUpdate.Copy(archive, runDir, backup);
            return backup;
        }

        /// <summary>监督日志：WinForms 壳把它接到 AppLog（logs\shell\OpenLoop_*.log），
        /// 无窗壳没有别处落盘，仍自己写一份 logs\shell.log。</summary>
        private void Log(string message)
        {
            if (_logToFile) Capture(RoleLog("shell"), message);
            try { _log(message); } catch { }
        }

        public RuntimeInfo Ensure(string role, string exePath, TimeSpan? wait = null)
        {
            _exePaths[role] = exePath;

            var existing = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            if (existing is { IsAlive: true })
            {
                Log($"[shell] {role} 已在运行（pid {existing.Pid}，{existing.Bus}）");
                Adopt(role, existing);
                return existing;
            }

            RuntimeInfo.RemoveStale(AppPaths.RuntimeFile(role));
            return Spawn(role, exePath, wait ?? TimeSpan.FromSeconds(15));
        }

        /// <summary>
        /// 子进程的额外启动参数（Bot 壳用它给 A 传 <c>--bot-workspace</c>）。
        /// 只在 spawn 时生效；Adopt 已有实例时忽略（那个 A 是别人拉起的，形态由它自己定）。
        /// </summary>
        public IReadOnlyList<string> ExtraArgs { get; set; } = [];

        /// <summary>
        /// 启动后持续探活 A/I 的 bus：进程还在但 bus 卡死/端口异常也算不健康。
        /// 每个角色独立计数，连续三次静默重启仍失败就告警并停手（交给用户关掉重启）。
        /// 只有壳在 spawner，A/I 不互相拉起，避免成环。
        /// </summary>
        public void StartHealthWatch(IEnumerable<string> roles = null)
        {
            var watch = roles?.ToArray() ?? new[] { BusRoles.A, BusRoles.I };
            var cts = new CancellationTokenSource();
            _watchCts = cts;
            _ = Task.Run(async () =>
            {
                while (!_stopping && !cts.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(8), cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    if (_stopping) return;
                    foreach (string role in watch)
                    {
                        if (_stopping || cts.IsCancellationRequested) return;
                        CheckHealth(role);
                    }
                }
            });
        }

        private void CheckHealth(string role)
        {
            if (_stopping) return;
            string exe;
            lock (_lock)
            {
                if (_updating.Contains(role) || !_exePaths.TryGetValue(role, out exe)) return;
            }

            // 迭代换版在途（交接单已写、旧进程已退出或正要退出）时不做静默重启：
            // 探活先把旧版拉起会占用 backends 的 exe，让 ApplyUpdate 安装撞文件锁而失败
            // （2026-12-07 两轮迭代都在 restart a 后报「安装没生效」/ install failed）。
            if (UpdateRequest.TryLoad(role) != null)
            {
                Log($"[shell] {role} 有更新交接单，跳过探活重启（换版流程在途）");
                return;
            }

            var info = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            bool healthy = false;
            if (info is { IsAlive: true } && !string.IsNullOrWhiteSpace(info.Bus))
            {
                try
                {
                    using var client = new BusClient(info.Bus);
                    var probe = client.HealthAsync();
                    // Wait 超时返回 false 不抛异常：必须看返回值，否则 bus 卡死会被当成健康（F-38929c28）
                    healthy = probe.Wait(3000) && probe.IsCompletedSuccessfully && probe.Result != null;
                    if (!healthy && !probe.IsCompleted)
                        Log($"[shell] {role} bus 探活超时（{info.Bus}）");
                }
                catch (Exception ex)
                {
                    Log($"[shell] {role} bus 探活失败（{info.Bus}）：{ex.Message}");
                }
            }

            if (healthy)
            {
                bool alerted;
                lock (_lock) alerted = _alerted.Remove(role);
                if (_probeGuard.ResetIfSeen(role) || alerted)
                    Log($"[shell] {role} bus 已恢复" + (alerted ? "（告警已复位）" : ""));
                return;
            }

            lock (_lock)
            {
                if (_alerted.Contains(role)) return;
            }
            if (!_probeGuard.Allow(role))
            {
                Alert(role, exe);
                return;
            }

            int attempt = _probeGuard.Count(role);
            // 进程还在但 bus 不通：先真正结束这个坏进程再拉，否则 SpawnCore 会「跳过重复 spawn」，
            // 计数却照加，3 次后永久告警（F-38929c28）。
            bool alive = info is { IsAlive: true };
            if (!alive)
            {
                lock (_lock) alive = _children.TryGetValue(role, out var child) && !child.HasExited;
            }
            Log(alive
                ? $"[shell] {role} 不健康（进程存活 pid {info?.Pid}，但 bus 探活失败），第 {attempt}/3 次静默重启：先结束旧进程再拉起"
                : $"[shell] {role} 不健康，第 {attempt}/3 次静默重启");
            lock (_lock) _updating.Add(role);
            try
            {
                if (alive) KillUnhealthy(role, info);
                RuntimeInfo.RemoveStale(AppPaths.RuntimeFile(role));
                Restart(role, exe);
            }
            finally
            {
                lock (_lock) _updating.Remove(role);
            }
        }

        /// <summary>结束仍在运行但 bus 探活的实例（F-38929c28）：只杀进程，_children 交给随后的 Spawn 覆盖，
        /// 期间 OnExited 因 _updating 不再重复拉起。</summary>
        private void KillUnhealthy(string role, RuntimeInfo info)
        {
            Process known = null;
            lock (_lock) _children.TryGetValue(role, out known);
            if (known != null)
            {
                try
                {
                    if (!known.HasExited)
                    {
                        known.Kill(entireProcessTree: true);
                        known.WaitForExit(3000);
                    }
                }
                catch (Exception ex)
                {
                    Log($"[shell] {role} 结束旧进程失败（pid {known.Id}）：{ex.Message}");
                }
            }
            if (info is { IsAlive: true })
            {
                try
                {
                    using var process = Process.GetProcessById(info.Pid);
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(3000);
                    }
                }
                catch (Exception ex)
                {
                    Log($"[shell] {role} 结束旧进程失败（pid {info.Pid}）：{ex.Message}");
                }
            }
        }

        private void Alert(string role, string exe)
        {
            lock (_lock)
            {
                if (!_alerted.Add(role)) return;
            }
            string text = $"{role} 连续 3 次静默重启仍无法连接，请关闭 OpenLoop 后重新启动。可执行文件：{exe}";
            Log("[shell] 告警：" + text);
            try
            {
                string dir = Path.Combine(AppPaths.DataRoot, "runtime");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "health-alert.txt"),
                    $"{DateTime.Now:O} {text}{Environment.NewLine}", new UTF8Encoding(false));
            }
            catch { }
            try { _alert?.Invoke("OpenLoop 连接异常", text); } catch { }
        }

        public void StopAll()
        {
            _stopping = true;
            try { _watchCts?.Cancel(); } catch { }
            _watchCts?.Dispose();
            _watchCts = null;

            // 只换壳：旧壳退出前写过交接标记，A/I 留在原地等新壳接手（新壳启动时发布 pid，它们改守护它）
            if (ShellHandoff.IsOwnedByCurrent())
            {
                Log("[shell] 壳交接重启：A/I 保持运行，等新壳接手");
                lock (_lock) _children.Clear();
                return;
            }

            // Adopt 来的 A/I 是别的壳拉起的（正式壳/另一个 Bot 在用），退出时不停它（§2.5）；
            // 但没有别的壳在场时它们就是本机全部实例，退出必须一起收掉，否则「退出」后 A/I 仍在
            // （F-54e50989）。
            List<KeyValuePair<string, Process>> snapshot;
            List<string> adopted;
            lock (_lock)
            {
                snapshot = _children.Where(p => _owned.Contains(p.Key)).ToList();
                adopted = _children.Where(p => !_owned.Contains(p.Key)).Select(p => p.Key).ToList();
            }
            if (adopted.Count > 0)
            {
                if (ShellRegistry.FindLiveShell() == 0)
                {
                    lock (_lock)
                    {
                        foreach (string role in adopted)
                            if (_children.TryGetValue(role, out var process))
                                snapshot.Add(new KeyValuePair<string, Process>(role, process));
                    }
                    Log($"[shell] 没有别的壳在场，退出时一并收掉接手的 {string.Join("、", adopted)}");
                }
                else
                {
                    Log($"[shell] 这些是别的壳拉起的，保持运行：{string.Join("、", adopted)}");
                }
            }
            lock (_lock) _children.Clear();

            string key = KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            foreach (var (role, process) in snapshot)
            {
                try
                {
                    var info = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
                    if (info is { IsAlive: true })
                        using (var client = new BusClient(info.Bus, key))
                            client.ShutdownAsync("shell exit").Wait(2000);
                }
                catch (Exception ex)
                {
                    Log($"[shell] {role} 优雅退出失败：{ex.Message}");
                }
            }

            foreach (var (role, process) in snapshot)
            {
                try
                {
                    if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    Log($"[shell] {role} 结束失败：{ex.Message}");
                }
            }

            lock (_lock) _children.Clear();
        }

        /// <summary>
        /// 接手上一个壳留下的 A/I（只换壳的交接）：它们还活着就直接用，但要补上退出监护，
        /// 否则它们以后崩了没人重启。
        /// </summary>
        private void Adopt(string role, RuntimeInfo info)
        {
            lock (_lock)
            {
                if (_children.ContainsKey(role)) return;
            }

            string exe = _exePaths.TryGetValue(role, out var known) ? known : null;
            try
            {
                var process = Process.GetProcessById(info.Pid);
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) => OnExited(role, process, exe);
                lock (_lock)
                {
                    _children[role] = process;
                    _started[role] = process.StartTime.ToUniversalTime();
                    _owned.Remove(role);   // Adopt 来的：不是自己拉起的，退出时不停它
                }
                Log($"[shell] {role} 已接手（pid {info.Pid}）");
            }
            catch (Exception ex)
            {
                Log($"[shell] {role} 接手失败：{ex.Message}");
            }
        }

        private RuntimeInfo Spawn(string role, string exePath, TimeSpan wait)
        {
            // F-5b062a6b：CheckHealth 心跳与 OnExited 在进程退出瞬间并发时，两边都会走到这里。
            // 原有的「查重」与「_children 登记」分属两个锁区间，中间隔着 runtime 探活与 Process.Start，
            // 并发下双方都能通过查重再各拉一个。按角色串行化整段拉起，后来的自然撞上已登记的实例。
            object gate;
            lock (_lock)
            {
                if (!_spawnGates.TryGetValue(role, out gate))
                    _spawnGates[role] = gate = new object();
            }
            lock (gate)
            {
                return SpawnCore(role, exePath, wait);
            }
        }

        /// <summary>
        /// 各角色的约定 bus 端口：与 A/I 的 HeadlessHost.Run 默认端点同源（A 19180 / I 19181）。
        /// 角色端口必须独占，BusHost 顺延即失败退出，所以约定端口上的活实例就是同角色的真身。
        /// </summary>
        private static string ConventionPort(string role)
            => string.Equals(role, BusRoles.A, StringComparison.OrdinalIgnoreCase)
                ? "127.0.0.1:19180"
                : "127.0.0.1:19181";

        /// <summary>
        /// 探约定端口上有没有活着的同角色实例：有就返回它的登记（/bus/health 回 RuntimeInfo），
        /// 连不上或不是本角色返回 null。绝不 Kill——它可能是别的壳拉起的（F-b746bbf2）。
        /// </summary>
        private RuntimeInfo ProbeConventionPort(string role)
        {
            string ep = ConventionPort(role);
            try
            {
                using var client = new BusClient(ep, KeyFile.ReadOrCreate(AppPaths.BusKeyPath));
                var info = client.HealthAsync().GetAwaiter().GetResult();
                if (info != null && string.Equals(info.Role, role, StringComparison.OrdinalIgnoreCase))
                    return info;
            }
            catch (Exception ex)
            {
                Log($"[shell] {role} 约定端口探活失败（{ep}）：{ex.Message}");
            }
            return null;
        }

        private RuntimeInfo SpawnCore(string role, string exePath, TimeSpan wait)
        {
            // 拉起前查重（F-5b062a6b）：同一角色可能已被别的路径拉起（CheckHealth 心跳与 OnExited
            // 事件在进程退出瞬间并发，各 spawn 一次）；已有健康存活实例就直接复用，不再拉第二个。
            lock (_lock)
            {
                if (_children.TryGetValue(role, out var alive) && !alive.HasExited)
                {
                    Log($"[shell] {role} 已有存活进程（pid {alive.Id}），跳过重复 spawn（不另起第二个，等它就绪）");
                    return RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
                }
            }
            var existing = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            if (existing is { IsAlive: true } && !string.IsNullOrWhiteSpace(existing.Bus))
            {
                // runtime 文件里有个活着的同角色实例（可能是别的壳/本次会话早先拉起的）：
                // 先探活它的 bus，能通就直接接管，不再拉第二个。
                try
                {
                    using var client = new BusClient(existing.Bus);
                    var probe = client.HealthAsync();
                    // Wait 超时返回 false：超时不能算健康，否则会把卡死的实例接管过来（F-38929c28）
                    if (probe.Wait(1500) && probe.IsCompletedSuccessfully && probe.Result != null)
                    {
                        Log($"[shell] {role} 已有健康实例（pid {existing.Pid}，{existing.Bus}），接管而非重复 spawn");
                        Adopt(role, existing);
                        return existing;
                    }
                    Log($"[shell] {role} runtime 里的实例探活未通（pid {existing.Pid}，{existing.Bus}），不接管");
                }
                catch (Exception ex)
                {
                    Log($"[shell] {role} runtime 里的实例探活失败（pid {existing.Pid}，{existing.Bus}）：{ex.Message}");
                }
            }

            // runtime 文件没记到（已死/缺失），但约定端口上可能还占着一个活着的同角色实例——
            // 那是别处拉起的孤儿/顺延存活实例（F-b746bbf2：12-06 壳崩遗留的 A 占着 19180，壳却再拉一个
            // 起在 19182）。约定端口被健康实例占着就接管它，不 spawn 第二个；只有端口也空才自己拉。
            RuntimeInfo occupant = ProbeConventionPort(role);
            if (occupant != null)
            {
                Log($"[shell] {role} 约定端口 {ConventionPort(role)} 上有健康实例（pid {occupant.Pid}，{occupant.Bus}），接管而非重复 spawn");
                Adopt(role, occupant);
                return occupant;
            }

            if (!File.Exists(exePath))
                throw new FileNotFoundException($"找不到 {role} 的可执行文件：{exePath}");

            // 坏包不交给操作系统去执行：非 PE/ELF 的文件在这里就判死，走回滚路径。
            if (!LooksRunnable(exePath))
                throw new InvalidOperationException($"不是可执行文件：{exePath}");

            var startInfo = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                // 壳是 GUI 进程，子进程是控制台程序：不隐藏就会各弹一个黑窗口，用户随手关掉就砸了 Worker
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("--parent");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            startInfo.ArgumentList.Add("--version-dir");
            startInfo.ArgumentList.Add(Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? "");
            foreach (string extra in ExtraArgs ?? [])
                if (!string.IsNullOrWhiteSpace(extra)) startInfo.ArgumentList.Add(extra);

            // A/I 的 exe 在 <安装根>\worker 或 versions\<角色>\ 下，自己推不出源码根；
            // 由壳把这一份源码根传下去，避免它们算成 <exe 目录>\src\openloop
            startInfo.Environment["OPENLOOP_SOURCE"] = SourceSync.SourceRoot;

            RuntimeInfo.RemoveStale(AppPaths.RuntimeFile(role));

            Log($"[shell] {role} spawn: {exePath}");
            var process = Process.Start(startInfo);
            if (process == null) throw new InvalidOperationException($"无法启动 {exePath}");
            Log($"[shell] {role} spawn ok: pid {process.Id}");
            lock (_lock) _started[role] = DateTime.UtcNow;

            string log = RoleLog(role);
            Capture(log, $"[shell] {role} 启动 {exePath}（pid {process.Id}，{DateTime.Now:HH:mm:ss}）");
            process.OutputDataReceived += (_, e) => { if (e.Data != null && !NativeLogged(role, e.Data)) Capture(log, e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null && !NativeLogged(role, e.Data)) Capture(log, e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            lock (_lock)
            {
                _children[role] = process;
                _owned.Add(role);      // 自己拉起的：退出时收掉
            }
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => OnExited(role, process, exePath);

            var deadline = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < deadline)
            {
                var info = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
                if (info != null && info.Pid == process.Id)
                {
                    Log($"[shell] {role} 已启动（pid {info.Pid}，{info.Bus}，{Path.GetFileName(Path.GetDirectoryName(exePath))}）");
                    return info;
                }
                if (process.HasExited) break;
                Thread.Sleep(100);
            }

            Log(process.HasExited
                ? $"[shell] {role} 没起来就退出（pid {process.Id}，code {SafeExitCode(process)}）"
                : $"[shell] {role} 未在 {wait.TotalSeconds:0}s 内就绪（pid {process.Id}）");
            return null;
        }

        /// <summary>
        /// A/I 的 stdout/stderr 落到 logs/&lt;role&gt;.log：GUI 壳没有控制台，不留日志就只能猜。
        /// 应用日志本身走 Wima 的 Native 文件（logs\&lt;role&gt;\&lt;logger&gt;_&lt;yymmdd&gt;_&lt;HH&gt;.log，按小时），
        /// 这里只补它们之外的东西：`[a] bus …`、握手、启动失败，以及只打控制台、没有 Native 文件的
        /// ASP.NET 日志（Wima.Web 给它们建的是 Console 模式）。
        /// </summary>
        // shortcut: 日志不轮转，长跑会一直涨；要控体积时再加按大小截断
        private static string RoleLog(string role)
            => Path.Combine(AppPaths.DataRoot, "logs", role + ".log");

        /// <summary>
        /// 这一行是不是已经落在 logs\&lt;role&gt;\ 的 Native 文件里了：Wima 的 Console 行形如
        /// 「Logger\t时间\t级别\t…」，能反推出它该写进哪个文件；同名 logger 当小时的文件在，就说明有。
        /// 不写死 logger 名单，以后加 logger 不用改这里。
        /// </summary>
        internal static bool NativeLogged(string role, string line)
        {
            string[] parts = line.Split('\t');
            if (parts.Length < 3) return false;
            string logger = parts[0], time = parts[1];
            if (logger.Length == 0 || logger.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            if (time.Length != 17 || time[2] != '-' || time[8] != ' ') return false;
            if (parts[2] is not ("TRACE" or "DEBUG" or "INFO" or "WARN" or "ERROR" or "FATAL")) return false;
            // 「26-11-29 10:43:10」→ OpenLoop_261129_10.log
            string name = $"{logger}_{time.Substring(0, 2)}{time.Substring(3, 2)}{time.Substring(6, 2)}_{time.Substring(9, 2)}.log";
            return File.Exists(Path.Combine(AppPaths.DataRoot, "logs", role, name));
        }

        /// <summary>PE / ELF / shebang 才当可执行文件；坏包不交给操作系统，免得卡在 Process.Start 里。</summary>
        private static bool LooksRunnable(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                var head = new byte[4];
                if (stream.Read(head, 0, head.Length) < head.Length) return false;
                if (OperatingSystem.IsWindows()) return head[0] == (byte)'M' && head[1] == (byte)'Z';
                if (head[0] == 0x7f && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F') return true;
                return head[0] == (byte)'#' && head[1] == (byte)'!';
            }
            catch
            {
                return false;
            }
        }

        private static void Capture(string path, string line)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                lock (_logGate) File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private static readonly object _logGate = new();

        private void OnExited(string role, Process process, string exePath)
        {
            Log($"[shell] {role} 进程退出（pid {process.Id}，code {SafeExitCode(process)}）");
            lock (_lock)
            {
                if (_children.TryGetValue(role, out var current) && current == process)
                    _children.Remove(role);

                // 更新流程自己在盯这个进程：起没起来由 ApplyUpdate 判断，这里不要再抢着重启
                if (_updating.Contains(role)) return;
            }

            if (_stopping) return;

            RuntimeInfo.RemoveStale(AppPaths.RuntimeFile(role));

            var update = UpdateRequest.TryLoad(role);
            if (update != null)
            {
                ApplyUpdate(role, exePath, update);
                return;
            }

            // 起来就退（20 秒内、非 0 退出）连算三次：判这个版本坏了，回退到换版前的目录。
            if (CountsAsCrash(role, process) && RollbackToPrevious(role)) return;

            if (!_guard.Allow(role))
            {
                Log($"[shell] {role} 反复退出，停止自动重启（崩溃循环保护）");
                return;
            }

            Log($"[shell] {role} 退出（code {process.ExitCode}），1s 后重启");
            Task.Delay(1000).ContinueWith(_ => Restart(role, exePath));
        }

        /// <summary>短命且非正常退出算一次「坏包」；连到 <see cref="FlapLimit"/> 次就回退。</summary>
        private bool CountsAsCrash(string role, Process process)
        {
            DateTime started;
            lock (_lock)
            {
                if (!_started.TryGetValue(role, out started)) return false;
            }

            bool shortLived = DateTime.UtcNow - started < ShortLife;
            bool failed = !string.Equals(SafeExitCode(process), "0", StringComparison.Ordinal);
            if (!shortLived || !failed)
            {
                lock (_lock) _shortLived[role] = 0;
                return false;
            }

            int count;
            lock (_lock)
            {
                count = _shortLived.TryGetValue(role, out int previous) ? previous + 1 : 1;
                _shortLived[role] = count;
            }
            Log($"[shell] {role} 起来 {(DateTime.UtcNow - started).TotalSeconds:0.0}s 就退（第 {count} 次）");
            return count >= FlapLimit;
        }

        /// <summary>
        /// 回退到上一个好版本：把它的存档覆盖回 backends，再重新登记成 current 并拉起；
        /// 没有可回退的就返回 false 交给防抖。
        /// </summary>
        private bool RollbackToPrevious(string role)
        {
            var current = _store.Current(role);
            var previous = _store.Previous(role);
            if (previous == null || string.IsNullOrWhiteSpace(previous.Dir)) return false;

            if (!File.Exists(VersionStore.ExePath(previous.Dir, role))) return false;
            if (current?.Dir != null && string.Equals(
                    Path.GetFullPath(current.Dir).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(previous.Dir).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                InstallToRunDir(previous.Dir, _runDir, BackupDir(role));
            }
            catch (Exception ex)
            {
                Log($"[shell] {role} 回退时安装到 backends 失败：{ex.Message}");
                return false;
            }

            string exe = VersionStore.ExePath(_runDir, role);
            Log($"[shell] {role} 连续 {FlapLimit} 次起来就退，回退到上一版本 {previous.Version}（装回 backends，存档 {previous.Dir}）");
            _store.Log(role, "rollback", previous.Version, previous.Dir, "crash loop fallback");
            _store.Activate(role, previous, rememberPrevious: false);
            _store.Prune(role);
            lock (_lock)
            {
                _shortLived[role] = 0;
                _exePaths[role] = exe;
            }
            Restart(role, exe);
            return true;
        }

        /// <summary>
        /// 换版本：把交接单里的存档覆盖进 backends，再从 backends 拉起；10 秒内报到就记账、清交接单、剪旧存档；
        /// 起不来就还原备份并拉起原版本，current.json 不动。
        /// </summary>
        private void ApplyUpdate(string role, string previousExe, UpdateRequest update)
        {
            if (!_updates.Allow(role))
            {
                Log($"[shell] {role} 10 分钟内更新过多次，跳过本次（{update.Version}）");
                _store.Log(role, "skipped", update.Version, update.Dir, "too many updates");
                GiveUp(role, previousExe, null);
                return;
            }

            bool archiveOk = !string.IsNullOrWhiteSpace(update.Dir) &&
                             File.Exists(VersionStore.ExePath(update.Dir, role));
            if (!archiveOk)
            {
                Log($"[shell] {role} 交接单里的目录不可用：{update.Dir}，退回原版本");
                _store.Log(role, "rollback", update.Version, update.Dir, "missing executable");
                GiveUp(role, previousExe, null);
                return;
            }

            // 安装前清掉仍存活的同角色实例：交接单是旧进程临死前写的，但探活节拍可能与
            // restart a 重合、先拉起一个旧版替身占着 backends 的 exe（2026-12-07 两轮迭代
            // 都因替身占锁 install failed）。目标版本此刻只在 versions\ 存档里，backends 里
            // 还活着的必然是旧版，直接优雅关掉再安装。
            RuntimeInfo.RemoveStale(AppPaths.RuntimeFile(role));
            var occupant = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            if (occupant is { IsAlive: true })
            {
                try
                {
                    Log($"[shell] {role} 安装前发现仍存活的实例（pid {occupant.Pid}，{occupant.Bus}），先关掉再装新版");
                    using var client = new BusClient(occupant.Bus, KeyFile.ReadOrCreate(AppPaths.BusKeyPath));
                    client.ShutdownAsync("iteration replace").Wait(2000);
                }
                catch (Exception ex)
                {
                    Log($"[shell] {role} 关掉旧实例失败：{ex.Message}");
                }
                var gone = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                while (DateTime.UtcNow < gone && RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role)) is { IsAlive: true })
                    Thread.Sleep(200);
            }

            string backup = BackupDir(role);
            try
            {
                // 旧进程已经退出（交接单是它临死前写的），这里覆盖 backends 不会撞文件锁
                InstallToRunDir(update.Dir, _runDir, backup);
            }
            catch (Exception ex)
            {
                Log($"[shell] {role} 安装到 backends 失败：{ex.Message}，退回原版本");
                _store.Log(role, "rollback", update.Version, update.Dir, "install failed: " + ex.Message);
                GiveUp(role, previousExe, backup);
                return;
            }

            string target = VersionStore.ExePath(_runDir, role);
            Log($"[shell] {role} 换到 {update.Version}（装进 backends，存档 {update.Dir}）");
            RuntimeInfo info;
            lock (_lock) _updating.Add(role);
            try
            {
                info = TrySpawn(role, target, TimeSpan.FromSeconds(10));
            }
            finally
            {
                lock (_lock) _updating.Remove(role);
            }
            if (info != null)
            {
                _exePaths[role] = target;
                _store.Activate(role, new VersionEntry
                {
                    Version = update.Version,
                    Dir = update.Dir,
                    Sha256 = update.Sha256,
                    PublishMode = update.PublishMode,
                    At = DateTimeOffset.Now.ToString("O")
                });
                _store.Log(role, "ok", update.Version, update.Dir);
                UpdateRequest.Clear(role);
                _store.Prune(role);
                // 换版成功即证明安装生效：清掉防抖计数，让紧跟的下一轮换版（迭代流程的 A→I→回退链）不被上一轮误伤
                _updates.Reset(role);
                return;
            }

            Log($"[shell] {role} 新版本没起来，退回原版本");
            _store.Log(role, "rollback", update.Version, update.Dir, "did not report within 10s");
            GiveUp(role, previousExe, backup);
        }

        /// <summary>
        /// 换版失败收尾：清交接单 → 按备份还原 → 剪掉失败留在 versions 里的多余目录 → 拉起原版本。
        /// 剪枝不能只在成功时做，否则每次失败都会多留一份（版本目录只增不减）。
        /// </summary>
        private void GiveUp(string role, string previousExe, string backup)
        {
            UpdateRequest.Clear(role);
            if (!string.IsNullOrWhiteSpace(backup))
            {
                try { ShellUpdate.Restore(backup, _runDir); } catch { }
            }
            _store.Prune(role);
            _exePaths[role] = previousExe;
            Restart(role, previousExe);
        }

        private RuntimeInfo TrySpawn(string role, string exe, TimeSpan wait)
        {
            try
            {
                return Spawn(role, exe, wait);
            }
            catch (Exception ex)
            {
                Log($"[shell] {role} 启动失败：{ex.Message}");
                return null;
            }
        }

        private static string SafeExitCode(Process process)
        {
            try { return process.ExitCode.ToString(); } catch { return "?"; }
        }

        private void Restart(string role, string exe)
        {
            if (_stopping) return;
            try
            {
                Spawn(role, exe, TimeSpan.FromSeconds(15));
            }
            catch (Exception ex)
            {
                Log($"[shell] {role} 重启失败：{ex.Message}");
            }
        }

        public void Dispose() => StopAll();
    }
}
