using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenLoop.Assets;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;

namespace OpenLoop.Service.Source
{
    /// <summary>一个部件在这一轮里的版本与动作，给确认弹框用。</summary>
    public sealed record RolePlan(string Role, string Label, string Current, string Target, bool Update, string Note);

    public sealed record ShellStage(string Dir, string Version);

    public sealed class IterationReport
    {
        public string At { get; set; } = DateTimeOffset.Now.ToString("O");
        public string Workspace { get; set; } = "";
        public string Version { get; set; } = "";
        public bool Ok { get; set; }
        public bool ShellRestarted { get; set; }
        public bool RolledBack { get; set; }
        /// <summary>本轮选定的发布形态（framework / selfcontained / aot）。</summary>
        public string PublishMode { get; set; }

        /// <summary>计划阶段记录的 A/I 现版本；结果窗口的「退回上一版本」按它退，不按 previous.json（自动回退后那里会指向坏版本）。</summary>
        public Dictionary<string, VersionEntry> Before { get; set; }

        /// <summary>壳的发布目录；有值就说明最后还需要重启壳。</summary>
        public string ShellDir { get; set; }

        /// <summary>本轮计划（哪些角色升版/重编）：结果窗口重启后仍要能说清「改了什么」。</summary>
        public List<RolePlan> Plan { get; set; }

        public List<Iteration.Step> Steps { get; set; } = [];
    }

    /// <summary>
    /// 一轮迭代的编排：先出计划 → 编译 →（壳）发布 → 换 A → A 启动后更新 I → 最后重启壳。
    /// A 与 I 不同时换；I 不能换自己，所以由刚换好的 A 接手（见 <see cref="LoopUpdater"/>）。
    /// 失败就停在原地，由调用方按迭代前的 current.json 回退。
    /// </summary>
    public static class IterationRunner
    {
        public static string RequestPath => Path.Combine(AppPaths.RuntimeDir, "loop-update.json");
        public static string ResultPath => Path.Combine(AppPaths.RuntimeDir, "loop-update-result.json");
        public static string ReportPath => Path.Combine(AppPaths.RuntimeDir, "iteration-report.json");
        public static string ShellFailedPath => Path.Combine(AppPaths.RuntimeDir, "iteration-shell-failed.txt");
        public static string ShellStartedPath => Path.Combine(AppPaths.RuntimeDir, "shell-started.json");
        public static string RestartLogPath => Path.Combine(AppPaths.RuntimeDir, "iteration-restart.log");

        /// <summary>新壳进到界面后写一次；重启脚本靠它判断「新壳真的起来了」，比只看进程存活可靠。</summary>
        public static void MarkShellStarted()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                File.WriteAllBytes(ShellStartedPath, JsonSerializer.SerializeToUtf8Bytes(new
                {
                    pid = Environment.ProcessId,
                    exe = Environment.ProcessPath,
                    at = DateTimeOffset.Now.ToString("O")
                }, BusProtocol.Json));
            }
            catch
            {
            }
        }

        /// <summary>
        /// 壳自己的可执行文件。计划由 I 计算，<c>Environment.ProcessPath</c> 是 I 的路径，
        /// 拿它当壳的现版本会让壳的号一路自己往上漂；这里按壳启动时写下的 pid / exe 反查。
        /// </summary>
        public static string RunningShellExe()
        {
            int pid = 0;
            try
            {
                if (File.Exists(ShellStartedPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(ShellStartedPath));
                    if (doc.RootElement.TryGetProperty("exe", out var exe))
                    {
                        string path = exe.GetString();
                        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
                    }
                    if (doc.RootElement.TryGetProperty("pid", out var id)) pid = id.GetInt32();
                }
            }
            catch
            {
            }

            try
            {
                return pid > 0 ? Process.GetProcessById(pid).MainModule?.FileName : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 节点的「现版本 → 目标版本」：先 restore（指纹取的是解析后的包闭包），
        /// 再按依赖图算指纹并级联升版。上游的内容或号一变，下游的指纹必然变，不需要另写级联规则。
        /// </summary>
        public static async Task<List<RolePlan>> PlanAsync(string shellExe = null, CancellationToken ct = default)
        {
            string root = SourceSync.SourceRoot;
            shellExe ??= RunningShellExe();
            // restore 失败不在这里拦：真正的错误由 build 给出，但指纹会退化成「没有包闭包」
            await Iteration.ExecAsync("dotnet",
                ["restore", "OpenLoop.slnx", "--nologo", "-v", "q"], root, ct);

            var state = VersionState.Read();
            var planned = VersionState.ReadFile(VersionState.PendingPath);
            var scan = new VersionScan();
            var pending = new Dictionary<string, NodeState>(StringComparer.OrdinalIgnoreCase);

            var plans = Decide(
                VersionScan.ActiveNodes(),
                state,
                planned,
                DeclaredVersion,
                (node, declared) => CurrentVersion(node.Id, declared, state, shellExe),
                scan.Fingerprint,
                (node, version) => VersionBump.WriteVersion(node.Id, null, version),
                (node, nodeState) => pending[node.Id] = nodeState,
                node => RunningBinaryVersion(node.Id, shellExe),
                // 冷启动节点（壳）补源码内容判据：上次发布的源码树 vs 当前工作树
                node => node.Id == "shell" && PublishedSourceChanged(node, "shell"));

            VersionState.SavePending(pending);
            await AnnotateForksAsync(plans, ct);

            // I 要更新就必须重启一次 A（A 才能接手），A 本身不一定重编
            if (plans.FirstOrDefault(p => p.Role == BusRoles.I)?.Update == true)
            {
                int index = plans.FindIndex(p => p.Role == BusRoles.A);
                if (index >= 0 && !plans[index].Update)
                    plans[index] = plans[index] with { Note = "只为接手 I 的更新而重启" };
            }

            return plans;
        }

        /// <summary>
        /// 计划判断本身（不碰 git、不碰 dotnet）：冷启动（没有基准）时，运行中的二进制报的号与源码声明的号一致就算干净，
        /// 其余节点算污染只升 patch；指纹或人工改过的号与基准不一致时也要重编。
        /// </summary>
        internal static List<RolePlan> Decide(
            IReadOnlyList<VersionNode> nodes,
            IReadOnlyDictionary<string, NodeState> state,
            IReadOnlyDictionary<string, NodeState> planned,
            Func<VersionNode, string> declaredOf,
            Func<VersionNode, string, string> currentOf,
            Func<VersionNode, IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>, NodeFingerprint> fingerprintOf,
            Action<VersionNode, string> write,
            Action<VersionNode, NodeState> record = null,
            Func<VersionNode, string> binaryOf = null,
            Func<VersionNode, bool> publishedChangedOf = null)
        {
            var plans = new List<RolePlan>();
            var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var fingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool cold = state == null || state.Count == 0;
            string at = DateTimeOffset.Now.ToString("O");

            foreach (var node in nodes ?? [])
            {
                string declared = declaredOf(node) ?? "";
                string current = currentOf(node, declared) ?? "";
                var fingerprint = fingerprintOf(node, fingerprints, versions);

                NodeState previous = null;
                bool known = !cold && state.TryGetValue(node.Id, out previous) && previous != null;
                bool polluted;
                if (!known)
                {
                    // 没有基准（冷启动）时靠二进制自己报的号判断：号一样就不算改过，别白升一版
                    // （库与外部组件没有自己的二进制，只能信源码声明的号）；
                    // 上游这轮动过的话，下游的二进制里装的还是旧上游，必须跟着重编。
                    string binary = binaryOf?.Invoke(node) ?? "";
                    bool binaryDiffers = binary.Length > 0 && !SourceSync.SameVersion(binary, declared);
                    bool upstreamMoved = plans.Any(p => p.Update
                        && (node.Upstream ?? []).Contains(p.Role, StringComparer.OrdinalIgnoreCase));
                    polluted = binaryDiffers || upstreamMoved;
                }
                else
                {
                    polluted = !string.Equals(previous.Fingerprint, fingerprint.Value, StringComparison.Ordinal)
                               // 号被人手工改过（没经过上一轮计划）：按新号重编，不能悄悄跳过
                               || !SourceSync.SameVersion(previous.Version, declared);
                }

                // 冷启动（state 缺席）的节点只看「运行二进制号 vs 声明号」，源码改了但没升号时
                // 永远判「没变」，迭代窗口无内容可迭代（F-7f6eb519）。对这类节点补两条不依赖基准的判据：
                // ① 当前 SourceDir 的 git 条目集合与「上次发布时 PinSource 记录的那份源码树」对比，
                // 条目变了就说明源码动过；② 壳另有「运行壳号 vs 声明号」——壳由壳自己异步覆盖安装根，
                // 换版没成功时只有它能纠回来（2026-12-17：P5 改了 MainForm，三次计划里壳都是「不变」，
                // 窗口停在原地不重启）。没有发布登记（current.json / source-ref.txt 缺失）退回只信声明号。
                if (!polluted && (!known || node.Id == "shell") && publishedChangedOf?.Invoke(node) == true)
                    polluted = true;
                if (!polluted && node.Id == "shell")
                {
                    string running = binaryOf?.Invoke(node) ?? "";
                    if (running.Length > 0 && declared.Length > 0 && !SourceSync.SameVersion(running, declared))
                        polluted = true;
                }

                string target = declared;
                if (polluted)
                {
                    // 上一轮计划过、但还没发布成功：沿用同一个号重试，不再往上跳。
                    // 「还没发布成功」指那个号还没出现在运行中的二进制上：上一轮判「不变」的节点也会把
                    // 运行版本写进 pending，只看号与声明号相同会让它原地不动（2026-12-17 实测）。
                    string running = binaryOf?.Invoke(node) ?? "";
                    bool retry = planned != null
                                 && planned.TryGetValue(node.Id, out var earlier) && earlier != null
                                 && string.Equals(earlier.Fingerprint, fingerprint.Value, StringComparison.Ordinal)
                                 && SourceSync.SameVersion(earlier.Version, declared)
                                 && !SourceSync.SameVersion(earlier.Version, running);
                    if (!retry)
                    {
                        target = VersionBump.NextVersion(declared, current) ?? declared;
                        if (target.Length > 0 && target != declared) write?.Invoke(node, target);
                    }
                }

                versions[node.Id] = target;
                fingerprints[node.Id] = fingerprint.Value;
                record?.Invoke(node, new NodeState
                {
                    Version = target,
                    Fingerprint = fingerprint.Value,
                    Deps = fingerprint.Deps,
                    At = at
                });
                plans.Add(new RolePlan(node.Id, node.Label, current, target, polluted, NoteFor(node.Id)));
            }

            return plans;
        }

        /// <summary>
        /// 冷启动判据（state 缺席的节点）：把「正在跑的那份二进制发布时的源码树」与「当前工作树
        /// 对应 SourceDir 的条目集合」对比，变了说明源码动过。发布时的源码树由 <see cref="Iteration.PinSource"/>
        /// 留在版本目录的 source-ref.txt 里（tree 行）；找不到发布登记时返回 false，退回只看声明号。
        /// </summary>
        internal static bool PublishedSourceChanged(
            VersionNode node, string role, VersionStore store = null, VersionScan scan = null)
        {
            try
            {
                if (node == null) return false;
                string publishedDir = PublishedDir(role, store);
                if (string.IsNullOrWhiteSpace(publishedDir)) return false;

                string refFile = Path.Combine(publishedDir, "source-ref.txt");
                if (!File.Exists(refFile)) return false;
                string publishedTree = null;
                foreach (string line in File.ReadAllLines(refFile))
                {
                    if (line.StartsWith("tree ", StringComparison.Ordinal))
                    {
                        publishedTree = line["tree ".Length..].Trim();
                        break;
                    }
                }
                if (string.IsNullOrWhiteSpace(publishedTree)) return false;

                string repo = SourceSync.SourceRoot;
                scan ??= new VersionScan();
                // 版本文件每轮都会被改写：拿它比内容会让「源码动过」永远成立，壳就会一轮一版地升
                string versionPath = (Path.IsPathRooted(node.VersionFile)
                        ? Path.GetRelativePath(node.RepoRoot, node.VersionFile)
                        : node.VersionFile)
                    .Replace('\\', '/').Trim('/');
                var after = scan.SourceEntries(node)
                    .Where(e => !string.Equals(e.Path, versionPath, StringComparison.OrdinalIgnoreCase)).ToList();
                if (after.Count == 0) return false;

                var before = OpenLoop.Core.Safety.Snapshots.ListTree(repo, publishedTree, node.SourceDir ?? "")
                    .Where(e => !string.Equals(e.Path, versionPath, StringComparison.OrdinalIgnoreCase)).ToList();
                if (before.Count != after.Count) return true;
                var map = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (sha, path) in before) map.Add(sha + " " + path);
                return after.Any(e => !map.Contains(e.Sha + " " + e.Path));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 角色的发布存档目录：优先 current.json 的登记；壳没有登记（current.json 只记 A/I，
        /// 壳是 helper 覆盖安装根、从不 Activate）就从 versions/&lt;role&gt;/ 里挑版本号与运行二进制
        /// 一致、且带 source-ref.txt 的最新目录——没有登记不等于没有发布过（F-7f6eb519 复发）。
        /// </summary>
        internal static string PublishedDir(string role, VersionStore store = null)
        {
            try
            {
                store ??= new VersionStore();
                var entry = store.Current(role);
                if (!string.IsNullOrWhiteSpace(entry?.Dir) && Directory.Exists(entry.Dir)) return entry.Dir;

                string running = role == "shell" ? ExeVersion(RunningShellExe()) : RoleVersion(role);
                return FindPublishedDir(store.Root, role, running);
            }
            catch
            {
                return "";
            }
        }

        /// <summary>versions/&lt;role&gt;/ 里挑版本号与运行二进制一致、且带 source-ref.txt 的最新目录（F-7f6eb519 复发根因：这里曾用 Directory.Exists 判文件恒为 false）。</summary>
        internal static string FindPublishedDir(string storeRoot, string role, string running)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(running)) return "";
                string root = Path.Combine(storeRoot ?? "", role ?? "");
                if (!Directory.Exists(root)) return "";
                return Directory.GetDirectories(root)
                    .Where(d => File.Exists(Path.Combine(d, "source-ref.txt")))
                    .Where(d => Path.GetFileName(d).StartsWith(running + "-", StringComparison.Ordinal))
                    .OrderByDescending(Directory.GetLastWriteTimeUtc)
                    .FirstOrDefault() ?? "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 组件的 origin 与清单地址不一致时，在计划里标明「已经换成 fork」：
        /// 推送会走 fork，components.json 需要同步成同一地址（由 Loop 改）。
        /// </summary>
        private static async Task AnnotateForksAsync(List<RolePlan> plans, CancellationToken ct)
        {
            for (int i = 0; i < plans.Count; i++)
            {
                var spec = ComponentCatalog.Find(plans[i].Role);
                if (spec == null) continue;
                string origin = await SourceSync.OriginAsync(SourceSync.ComponentRoot(spec.Dir), ct);
                if (origin.Length == 0 || ComponentCatalog.SameUrl(origin, spec.Url)) continue;
                plans[i] = plans[i] with { Note = $"origin 是 fork（{origin}）：推送走该地址，清单里仍是 {spec.Url}" };
            }
        }

        /// <summary>节点声明的版本（版本文件里那一行）；读不到返回空串。</summary>
        private static string DeclaredVersion(VersionNode node)
        {
            try
            {
                string path = Path.IsPathRooted(node.VersionFile)
                    ? node.VersionFile
                    : Path.Combine(node.RepoRoot, node.VersionFile);
                return File.Exists(path) ? SourceSync.ParseVersion(File.ReadAllText(path, Encoding.UTF8)) : "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 正在跑的二进制自己报的版本（A/I 看运行态、壳看它自己的 exe）；没有二进制的节点返回空串。
        /// 冷启动时靠它判断「源码号 = 二进制号」，免得存档丢了就白升一轮。
        /// </summary>
        private static string RunningBinaryVersion(string id, string shellExe) => id switch
        {
            BusRoles.A or BusRoles.I => RoleVersion(id),
            "shell" => ExeVersion(shellExe),
            _ => ""
        };

        /// <summary>现版本：A/I/壳看运行态，库与外部组件看基准；都读不到就用声明号（冷启动时它会被 patch+1）。</summary>
        private static string CurrentVersion(
            string id, string declared, IReadOnlyDictionary<string, NodeState> state, string shellExe)
        {
            string current = RunningBinaryVersion(id, shellExe);
            if (!string.IsNullOrWhiteSpace(current)) return current;
            if (state != null && state.TryGetValue(id, out var node) && !string.IsNullOrWhiteSpace(node?.Version))
                return node.Version;
            return declared;
        }

        private static string NoteFor(string id) => IterationText.English
            ? id switch
            {
                BusRoles.A => "Swap A first; it takes over the I update",
                BusRoles.I => "Updated by A after it starts",
                "shell" => "Restarted last; the UI exits",
                "core" or "service" => "Referenced library; rebuilt together with its dependents",
                _ => "Component repository; I maintains its version too"
            }
            : id switch
            {
                BusRoles.A => "先换 A，由它接管 I 的更新",
                BusRoles.I => "由启动后的 A 更新",
                "shell" => "最后重启，会退出界面",
                "core" or "service" => "被引用的库，随依赖方一起重编",
                _ => "组件仓库，版本号由 I 一并维护"
            };

        /// <summary>
        /// 「不是本轮计划写入」的未提交改动。计划每轮都会改写版本文件，那几个算正常；
        /// 其余改动说明工作树里还有别人的活儿——无窗口迭代不该顺手把它发到运行态。
        /// </summary>
        internal static List<string> UnexpectedChanges(IEnumerable<string> statusLines)
        {
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ShellVersion.props",
                "src\\OpenLoop.Core\\OpenLoop.Core.csproj",
                "src\\OpenLoop.Service\\OpenLoop.Service.csproj",
                "src\\OpenLoop.A\\OpenLoop.A.csproj",
                "src\\OpenLoop.I\\OpenLoop.I.csproj",
                // I 侧三个指纹文件随「资产拆成版本节点」迁移而删除（一次性，删除行也按计划内放行）
                "src\\OpenLoop.I\\OpenUiAssets.cs",
                "src\\OpenLoop.I\\WebShellAssets.cs",
                "src\\OpenLoop.I\\TcfAssets.cs",
                // 三资产与 Shell.Common 已是版本节点：它们的 csproj 承载 <Version>，迭代升版时会改写
                "src\\OpenLoop.Assets\\wwwroot\\OpenLoop.Assets.WwwRoot.csproj",
                "src\\OpenLoop.Assets\\openui\\OpenLoop.Assets.OpenUi.csproj",
                "src\\OpenLoop.Assets\\tcf\\OpenLoop.Assets.Tcf.csproj",
                "src\\OpenLoop.Shell.Common\\OpenLoop.Shell.Common.csproj"
            };
            // 资产目录整目录都算本轮计划内（版本节点内容变化 → 指纹变 → 该节点升版）
            string openUiSkill = "src\\OpenLoop.Assets\\openui\\";
            string tcfRuntime = "src\\OpenLoop.Assets\\tcf\\";
            string webShell = "src\\OpenLoop.Assets\\wwwroot\\";

            var offending = new List<string>();
            foreach (string line in statusLines ?? [])
            {
                if (string.IsNullOrWhiteSpace(line) || line.Length < 4) continue;
                string path = line.Substring(3).Trim();
                int arrow = path.LastIndexOf(" -> ", StringComparison.Ordinal);
                if (arrow >= 0) path = path[(arrow + 4)..];
                path = path.Trim('"').Replace('/', '\\');
                if (allowed.Contains(path)) continue;
                if (path.StartsWith(openUiSkill, StringComparison.OrdinalIgnoreCase)) continue;
                if (path.StartsWith(tcfRuntime, StringComparison.OrdinalIgnoreCase)) continue;
                if (path.StartsWith(webShell, StringComparison.OrdinalIgnoreCase)) continue;
                offending.Add(path);
            }
            return offending;
        }

        /// <summary>变更摘要：未提交文件、diff 规模、最近提交。给确认弹框用。</summary>
        public static async Task<string> ChangeSummaryAsync(CancellationToken ct = default)
        {
            string root = SourceSync.SourceRoot;
            var sb = new StringBuilder();

            // 源码根算错时不要往下跑 git：报「目录名称无效」这种原始错误没法让人判断
            if (!File.Exists(Path.Combine(root, Iteration.Solution)))
            {
                sb.AppendLine($"源码根不可用：{root}");
                sb.AppendLine("检查 <安装根>\\src\\openloop 是否存在，或用环境变量 OPENLOOP_SOURCE 指到源码工作树");
                return sb.ToString().TrimEnd();
            }

            var status = await Iteration.ExecAsync("git", ["-C", root, "status", "--porcelain"], root, ct);
            var files = status.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            sb.AppendLine(files.Count == 0 ? "工作树干净（按版本号判断）" : $"未提交改动：{files.Count} 个文件");
            foreach (string file in files.Take(8)) sb.AppendLine("  " + file);
            if (files.Count > 8) sb.AppendLine($"  …另有 {files.Count - 8} 个");

            var stat = await Iteration.ExecAsync("git", ["-C", root, "diff", "--stat"], root, ct);
            foreach (string line in stat.Output.Split('\n').TakeLast(2))
                if (line.Trim().Length > 0) sb.AppendLine(line.Trim());

            var log = await Iteration.ExecAsync("git", ["-C", root, "log", "--oneline", "-3"], root, ct);
            if (log.Ok && log.Output.Trim().Length > 0)
            {
                sb.AppendLine("最近提交：");
                foreach (string line in log.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(3))
                    sb.AppendLine("  " + line.Trim());
            }

            return IterationText.Localize(sb.ToString().TrimEnd());
        }

        /// <summary>
        /// 执行整轮（不含重启壳，那一步会把界面关掉，由调用方做）。
        /// 失败就停在原地并回传已完成的步骤，由调用方回退与报告。
        /// </summary>
        public static async Task<IterationReport> RunAsync(
            List<RolePlan> plan, string workspace, Action<string> progress, CancellationToken ct = default,
            string publishMode = null, string[] skipPromote = null)
        {
            plan ??= [];
            var report = new IterationReport
            {
                Workspace = workspace,
                Version = UpdatedVersionText(plan),
                PublishMode = Iteration.NormalizeMode(publishMode)
            };
            string VersionOf(string role) => plan.FirstOrDefault(p => p.Role == role)?.Target ?? "";
            void Add(Iteration.Step step)
            {
                report.Steps.Add(step);
                progress?.Invoke(step.ToString());
            }

            bool needA = plan.FirstOrDefault(p => p.Role == BusRoles.A)?.Update == true;
            bool needI = plan.FirstOrDefault(p => p.Role == BusRoles.I)?.Update == true;
            bool needShell = plan.FirstOrDefault(p => p.Role == "shell")?.Update == true;

            // 构建前把工作树定格成一个 tree 对象：发布后把 refs/openloop/version/… 指回它，
            // 这样每个版本目录都能追到「究竟是哪份源码编出来的」（不需要提交）
            string sourceTree = OpenLoop.Core.Safety.Snapshots.Tree(SourceSync.SourceRoot);

            // 发布前自检（只提示、不拦）：框架依赖形态的 A/I 需要 ASP.NET Core 共享框架（F-84b9c715）
            string runtimeHint = Iteration.SharedRuntimeHint(publishMode);
            if (runtimeHint != null)
                Add(new Iteration.Step("selfcheck", true,
                    runtimeHint + (Iteration.HasAspNetSharedRuntime() ? "" : "（本机未检测到该共享框架）")));

            // 源码不在的组件按包编译：packageVersion 只是下限，实际取 nuget.org 最新版，最新版编不过再退回参考版本
            var packages = PackageFallback.Plans();
            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in packages)
                properties[package.Property] = await PackageFallback.LatestAsync(package.PackageId, package.Reference, ct);
            if (packages.Count > 0)
                Add(new Iteration.Step("fallback", true, DescribePackages(packages, properties)));

            var build = await Iteration.BuildAsync(ct, properties);
            Add(build);
            if (!build.Ok && packages.Any(p => Differs(properties[p.Property], p.Reference)))
            {
                foreach (var package in packages) properties[package.Property] = package.Reference;
                Add(new Iteration.Step("fallback", true,
                    "最新版编不过，退回参考版本：" + DescribePackages(packages, properties)));
                build = await Iteration.BuildAsync(ct, properties);
                Add(build);
            }
            if (!build.Ok) return Finish(report, false);

            if (needShell)
            {
                var publish = await PublishShellAsync(VersionOf("shell"), publishMode, ct, properties);
                Add(publish);
                if (!publish.Ok) return Finish(report, false);
                report.ShellDir = publish.Detail;
                Iteration.PinSource(publish.Detail, "shell", VersionOf("shell"), sourceTree);
            }

            if (needA || needI)
            {
                var publish = await Iteration.PublishAsync(BusRoles.A, VersionOf(BusRoles.A), publishMode, ct, properties);
                Add(publish);
                if (!publish.Ok) return Finish(report, false);
                Iteration.PinSource(publish.Detail, BusRoles.A, VersionOf(BusRoles.A), sourceTree);

                var stage = await Iteration.StageAsync(BusRoles.A, publish.Detail, VersionOf(BusRoles.A), publishMode, ct);
                Add(stage);
                if (!stage.Ok) return Finish(report, false);

                // 交接单：A 起来以后自己发布 / 登记 / 重启 I
                if (needI) WriteLoopUpdate(VersionOf(BusRoles.I), sourceTree, publishMode);
                else ClearLoopUpdate();

                int previousPid = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(BusRoles.A))?.Pid ?? 0;
                var restart = await Iteration.RestartAsync(BusRoles.A, ct);
                Add(restart);
                if (!restart.Ok) return Finish(report, false);

                // 必须等到「新 pid」报到：旧 A 在退出前还活着，只看到活进程会误判成已经换好
                var back = await WaitRestartedAsync(BusRoles.A, previousPid, TimeSpan.FromSeconds(45), ct,
                    VersionOf(BusRoles.A));
                Add(back);
                if (!back.Ok) return Finish(report, false);

                if (needI)
                {
                    var loop = await WaitLoopUpdateAsync(TimeSpan.FromMinutes(6), ct);
                    Add(loop);
                    if (!loop.Ok) return Finish(report, false);
                }
            }

            // 技能资产随二进制一起发布：LoopApp(create) 从全局技能库复制运行时与 SKILL.md，
            // 不同步的话迭代后部署态仍是旧样式（2026-11-27 反馈：app 里是旧 css）。
            // openui 资产已搬到版本节点库（src/OpenLoop.Assets/openui，SKILL.md + references/runtime）。
            int skillFiles = LoopAppPaths.SyncSkill(
                Path.Combine(SourceSync.SourceRoot, "src", "OpenLoop.Assets", "openui"),
                AppSettings.GlobalSkillsPath, out string skillError);
            Add(new Iteration.Step("openui", skillError == null,
                skillError ?? $"已同步 openui 技能 {skillFiles} 个文件到 {AppSettings.GlobalSkillsPath}"));

            // TCF 预览页资产同一路径：壳内预览从 %APPDATA%\OpenLoop\tcf\runtime 加载。
            // tcf 资产已搬到版本节点库（src/OpenLoop.Assets/tcf）。
            int tcfFiles = TcfPaths.SyncRuntime(
                Path.Combine(SourceSync.SourceRoot, "src", "OpenLoop.Assets", "tcf"),
                AppPaths.TcfRuntimeDir, out string tcfError);
            Add(new Iteration.Step("tcf", tcfError == null,
                tcfError ?? $"已同步 TCF 预览资产 {tcfFiles} 个文件到 {AppPaths.TcfRuntimeDir}"));

            // 整轮成功才把本轮指纹提升为基准；失败保持旧基准，下一轮按同一个号重试。
            // 本轮没有任何节点真正发布（全 update=false 的空转轮）时不挪基准：否则未发布的
            // 源码版本会被记成「已发布」，下一轮 Decide 按它判「未污染」就再也不升这个节点
            // （2026-12-07：state.json 超前于 current.json/产物，迭代窗口全部「不变」）。
            if (plan.Any(p => p.Update))
                VersionState.Promote(skipPromote ?? []);
            return Finish(report, true);
        }

        /// <summary>「Vax-FCTB 2.19.0.236（参考 2.19.0.233）」这样一行，写进迭代步骤。</summary>
        private static string DescribePackages(
            IReadOnlyList<PackageFallbackPlan> packages, IReadOnlyDictionary<string, string> versions)
            => string.Join("；", packages.Select(p => p.PackageId + " " + versions[p.Property] +
                (Differs(versions[p.Property], p.Reference) ? $"（参考 {p.Reference}）" : "")));

        private static bool Differs(string left, string right)
            => !string.Equals((left ?? "").Trim(), (right ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>迭代前 current.json 里、迭代中确实换过、且旧目录还在的角色。</summary>
        internal static List<string> RolesToRollback(
            IReadOnlyDictionary<string, VersionEntry> before, VersionStore store)
        {
            var roles = new List<string>();
            foreach (string role in new[] { BusRoles.I, BusRoles.A })
            {
                if (before == null || !before.TryGetValue(role, out var previous)) continue;
                if (string.IsNullOrWhiteSpace(previous?.Dir) || !Directory.Exists(previous.Dir)) continue;
                if (string.Equals(store.Current(role)?.Dir, previous.Dir, StringComparison.OrdinalIgnoreCase))
                    continue;
                roles.Add(role);
            }
            return roles;
        }

        /// <summary>失败回退：把换过的角色重新登记回旧目录再重启（先 I 后 A）。</summary>
        /// <param name="local">
        /// 壳内手动退回用：不依赖目标进程的 /bus/stage、/bus/restart（/bus 故障时退回也能成功，F-5a627be8），
        /// 改为直接写更新交接单让壳的 Supervisor 装回存档并拉起，装完等新进程报到；进程没在跑就直接装回 backends。
        /// </param>
        public static async Task<List<Iteration.Step>> RollbackAsync(
            IReadOnlyDictionary<string, VersionEntry> before, Action<string> progress,
            CancellationToken ct = default, VersionStore store = null, bool local = false)
        {
            store ??= new VersionStore();
            var steps = new List<Iteration.Step>();
            var roles = RolesToRollback(before, store);
            if (roles.Count == 0)
            {
                steps.Add(new("rollback", true, "没有换过版本，无需回退"));
                progress?.Invoke(steps[^1].ToString());
                return steps;
            }

            foreach (string role in roles)
            {
                var previous = before[role];
                var step = local
                    ? await LocalRollbackAsync(role, previous, ct, store)
                    : await BusRollbackAsync(role, previous, ct);
                steps.Add(step);
                progress?.Invoke(step.ToString());
            }
            return steps;
        }

        private static async Task<Iteration.Step> BusRollbackAsync(
            string role, VersionEntry previous, CancellationToken ct)
        {
            var stage = await Iteration.StageAsync(role, previous.Dir, previous.Version, previous.PublishMode, ct);
            if (!stage.Ok) return stage;
            return await Iteration.RestartAsync(role, ct);
        }

        /// <summary>
        /// 不依赖 /bus JSON 的退回（F-5a627be8）：目标进程在跑就写交接单并关掉它（/bus/shutdown 只是尽力而为，
        /// 不成就杀 pid），壳的 Supervisor 的 OnExited 看到交接单会装回 backends 再拉起；没在跑就直接装回 backends。
        /// 最后等新 pid 报到（报的是目标版本）才算成功。
        /// </summary>
        private static async Task<Iteration.Step> LocalRollbackAsync(
            string role, VersionEntry previous, CancellationToken ct, VersionStore store)
        {
            string name = "rollback " + role;
            string exe = VersionStore.ExePath(previous.Dir, role);
            if (string.IsNullOrWhiteSpace(previous.Dir) || !File.Exists(exe))
                return new(name, false, "存档目录缺少可执行文件：" + exe);

            string runDir = Path.Combine(AppContext.BaseDirectory, "backends");
            var runtime = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            bool alive = runtime is { IsAlive: true };
            if (!alive)
            {
                // 没在跑：直接装回 backends 并登记，壳下一次探活会用新文件拉起
                try
                {
                    string backup = Path.Combine(AppPaths.VersionsDir, role, "rollback-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    ShellUpdate.Copy(previous.Dir, runDir, backup);
                    store.Activate(role, previous, rememberPrevious: false);
                    return new(name, true, $"已装回 backends（{previous.Version}，旧文件备份 {backup}）");
                }
                catch (Exception ex)
                {
                    return new(name, false, "装回 backends 失败：" + ex.Message);
                }
            }

            int previousPid = runtime!.Pid;
            string mode = Iteration.ProbeMode(previous.Dir, role) ?? Iteration.NormalizeMode(previous.PublishMode);
            new UpdateRequest
            {
                Role = role,
                Version = previous.Version,
                Dir = previous.Dir,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe))).ToLowerInvariant(),
                RequestedBy = "rollback",
                At = DateTimeOffset.Now.ToString("O"),
                PublishMode = mode
            }.Save();

            // 先礼貌地请它退出；/bus 自身故障时请求会报错（但 shutdown 回调在写响应前已触发），超时再强杀
            try
            {
                using var client = new BusClient(runtime.Bus, KeyFile.ReadOrCreate(AppPaths.BusKeyPath));
                await client.ShutdownAsync("rollback").WaitAsync(TimeSpan.FromSeconds(3), ct);
            }
            catch
            {
            }
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
            while (DateTime.UtcNow < deadline && RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role)) is { IsAlive: true })
                await Task.Delay(200, ct);
            if (RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role)) is { IsAlive: true } still)
            {
                try
                {
                    using var process = Process.GetProcessById(still.Pid);
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    return new(name, false, $"结束旧进程失败（pid {still.Pid}）：{ex.Message}");
                }
            }

            var back = await WaitRestartedAsync(role, previousPid, TimeSpan.FromSeconds(45), ct, version: previous.Version);
            return back.Ok
                ? new(name, true, $"已退回 {previous.Version} 并重启（{back.Detail}）")
                : new(name, false, back.Detail);
        }

        public static string RollbackFailureDetail(IReadOnlyList<Iteration.Step> steps)
        {
            if (steps == null) return "";
            var failed = steps.Where(s => !s.Ok).ToList();
            if (failed.Count == 0) return "";
            return string.Join("；", failed.Select(s => string.IsNullOrWhiteSpace(s.Detail) ? s.Name : s.Detail));
        }

        /// <summary>报告头里的版本：本次真正要更新的角色各自的目标版本（三个组件版本可以各不相同）。</summary>
        private static string UpdatedVersionText(List<RolePlan> plan)
        {
            var versions = plan.Where(p => p.Update && !string.IsNullOrWhiteSpace(p.Target))
                .Select(p => p.Target.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return versions.Count > 0 ? string.Join(" / ", versions) : plan.FirstOrDefault()?.Target ?? "";
        }

        /// <summary>纯文本报告：进度框与重启后的结果窗口共用。</summary>
        public static string ReportText(IterationReport report)
        {
            if (report == null) return "";
            var sb = new StringBuilder();
            sb.AppendLine($"版本 {report.Version} · {report.At}");
            sb.AppendLine(report.Ok ? "结果：成功" : "结果：失败");
            if (!string.IsNullOrWhiteSpace(report.PublishMode))
                sb.AppendLine("发布形态：" + PublishModeText(report.PublishMode));
            if (report.ShellRestarted) sb.AppendLine("壳：已重启到新版本");
            if (report.RolledBack) sb.AppendLine("已自动回退到迭代前的版本");

            if (report.Plan != null)
            {
                var updates = report.Plan.Where(p => p.Update).ToList();
                sb.AppendLine("本轮更新：");
                if (updates.Count == 0) sb.AppendLine("  没有版本变化");
                foreach (var p in updates)
                    sb.AppendLine($"  {p.Label} {p.Current} → {p.Target}（{(p.Current == p.Target ? "重编" : "升版")}）");
            }

            if (report.Steps.Count > 0)
            {
                int ok = report.Steps.Count(s => s.Ok);
                sb.AppendLine($"步骤：共 {report.Steps.Count} 步，成功 {ok}、失败 {report.Steps.Count - ok}");
                foreach (var step in report.Steps)
                {
                    sb.AppendLine($"  {(step.Ok ? "✓" : "✗")} {StepText(step.Name)}");
                    foreach (string line in (step.Detail ?? "")
                                 .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        sb.AppendLine("      " + line);
                }
            }
            return IterationText.Localize(sb.ToString().TrimEnd());
        }

        /// <summary>发布形态的用户可读名，与确认窗口的选项同口径。</summary>
        public static string PublishModeText(string mode) => mode switch
        {
            Iteration.AotMode => IterationText.T("本机 AOT（A/I 原生，壳自带框架）", "Native AOT (A/I native; the shell carries its framework)"),
            Iteration.SelfContainedMode => IterationText.T("自带框架（各自带运行时）", "Self-contained (each carries its runtime)"),
            _ => IterationText.T("框架依赖（需本机装 .NET）", "Framework-dependent (.NET required on this machine)")
        };

        /// <summary>步骤名翻成用户能读的话：内部名是 build / publish a / restart i 这类英文短名。</summary>
        private static string StepText(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            if (name.StartsWith("publish ", StringComparison.Ordinal)) return IterationText.T("发布 ", "Publish ") + RoleText(name[8..]);
            if (name.StartsWith("restart ", StringComparison.Ordinal)) return IterationText.T("重启 ", "Restart ") + RoleText(name[8..]);
            if (name.StartsWith("stage ", StringComparison.Ordinal)) return IterationText.T("登记 ", "Stage ") + RoleText(name[6..]);
            return name switch
            {
                "build" => IterationText.T("编译", "Build"),
                "selfcheck" => IterationText.T("发布前自检", "Pre-publish self-check"),
                "update i" => IterationText.T("由新 A 更新 I", "Update I from the new A"),
                "rollback" => IterationText.T("回退到迭代前的版本", "Roll back to the pre-iteration version"),
                _ => name
            };
        }

        /// <summary>进度行（"OK 步骤名 详情" / "FAIL 步骤名 详情"）里的步骤名翻成用户可读名：原生名带 publish a / restart i 这类角色。</summary>
        public static string ProgressLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return line;
            string prefix, rest;
            if (line.StartsWith("OK ", StringComparison.Ordinal)) { prefix = "OK "; rest = line[3..]; }
            else if (line.StartsWith("FAIL ", StringComparison.Ordinal)) { prefix = "FAIL "; rest = line[5..]; }
            else return IterationText.Localize(line);

            int first = rest.IndexOf(' ');
            string head = first < 0 ? rest : rest[..first];
            int nameEnd = first < 0 ? rest.Length : first;
            if (first >= 0 && head is "publish" or "stage" or "restart" or "update")
            {
                int second = rest.IndexOf(' ', first + 1);
                nameEnd = second < 0 ? rest.Length : second;
            }
            string name = rest[..nameEnd];
            string detail = nameEnd >= rest.Length ? "" : rest[(nameEnd + 1)..];
            string shown = StepText(name);
            string text = string.IsNullOrEmpty(detail) ? prefix + shown : prefix + shown + " " + detail;
            return IterationText.Localize(text);
        }

        private static string RoleText(string role) => role switch
        {
            "a" => IterationText.T("A（Worker）", "A (Worker)"),
            "i" => IterationText.T("I（Loop）", "I (Loop)"),
            "shell" => IterationText.T("壳", "shell"),
            _ => role
        };

        /// <summary>把壳的发布产物放到 versions/shell/&lt;版本-sha8&gt;；运行目录等最后一步再覆盖。</summary>
        public static async Task<Iteration.Step> PublishShellAsync(
            string version, string publishMode = null, CancellationToken ct = default,
            IReadOnlyDictionary<string, string> properties = null)
        {
            string root = SourceSync.SourceRoot;
            string project = Path.Combine("src", OperatingSystem.IsWindows() ? "OpenLoop.App" : "OpenLoop.Shell");
            string temp = Path.Combine(Path.GetTempPath(), "openloop-shell-" + Guid.NewGuid().ToString("N"));
            try
            {
                var (ok, output) = await Iteration.ExecAsync("dotnet",
                    ["publish", project, .. Iteration.PublishArgs(publishMode, temp, properties, "shell")],
                    root, ct);
                if (!ok) return new("publish shell", false, Iteration.Tail(output, 12));

                string exe = Path.Combine(temp, OperatingSystem.IsWindows() ? "OpenLoop.exe" : "OpenLoop");
                if (!File.Exists(exe)) return new("publish shell", false, "没有产物 " + exe);

                string dir = Path.Combine(AppPaths.VersionsDir, "shell",
                    Iteration.VersionDirName(version, VersionManifest.ComputeFilesSha256(temp)));
                Directory.CreateDirectory(dir);
                foreach (string file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(dir, Path.GetRelativePath(temp, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, true);
                }
                return new("publish shell", true, dir);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new("publish shell", false, ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>
        /// 起一个 helper：它等本进程退出后把发布目录覆盖到运行目录并重新拉起。
        /// 只覆盖新壳带的文件（不 purge），覆盖前把会被覆盖的旧文件备份；新壳 8 秒内退出就从备份还原并起旧壳。
        /// 报告先落盘，新壳起来后读它把结果弹出来。
        /// 返回 false 表示 helper 没起来（发布目录不可用等）：调用方**不能**再退出，否则没人接手。
        /// </summary>
        public static bool LaunchRestarter(ShellStage shell, string workspace)
        {
            if (string.IsNullOrWhiteSpace(shell?.Dir) || !Directory.Exists(shell.Dir))
            {
                LogRestart("壳重启跳过：发布目录不存在 " + (shell?.Dir ?? ""));
                return false;
            }

            string install = AppContext.BaseDirectory.TrimEnd('\\', '/');
            string from = Path.GetFullPath(shell.Dir).TrimEnd('\\', '/');

            if (string.Equals(from, Path.GetFullPath(install), StringComparison.OrdinalIgnoreCase))
            {
                LogRestart("壳重启跳过：发布目录就是安装目录 " + from);
                return false;
            }

            PruneShell(shell.Dir);

            try
            {
                string exe = Path.Combine(from, OperatingSystem.IsWindows() ? "OpenLoop.exe" : "OpenLoop");
                var start = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    WorkingDirectory = from
                };
                start.ArgumentList.Add(ShellUpdate.Flag);
                start.ArgumentList.Add(install);
                start.ArgumentList.Add("--apply-shell-pid");
                start.ArgumentList.Add(Environment.ProcessId.ToString());
                if (!string.IsNullOrWhiteSpace(workspace))
                {
                    start.ArgumentList.Add("--apply-shell-workspace");
                    start.ArgumentList.Add(workspace.Trim());
                }
                // 新壳的 cwd 会变成安装目录：把源码根带给它，后续迭代仍对着同一份源码
                start.Environment["OPENLOOP_SOURCE"] = SourceSync.SourceRoot;
                var helper = Process.Start(start);
                LogRestart("壳重启 helper 已启动 pid=" + helper?.Id + " 从 " + from);
                return helper != null;
            }
            catch (Exception ex)
            {
                LogRestart("壳重启 helper 启动失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 重启当前壳（同一份二进制，不换版本）：helper 就是安装目录里的这个 exe，先起它再退出。
        /// 返回 false 表示 helper 没起来——调用方**不能**再退出，否则没人接手。
        /// </summary>
        public static bool LaunchShellRestart(string workspace)
        {
            string install = AppContext.BaseDirectory.TrimEnd('\\', '/');
            try
            {
                var start = ShellUpdate.RestartStart(install, Environment.ProcessId, workspace);
                if (!File.Exists(start.FileName))
                {
                    LogRestart("壳重启跳过：找不到 " + start.FileName);
                    return false;
                }
                var helper = Process.Start(start);
                LogRestart("壳重启 helper（同版本）已启动 pid=" + helper?.Id + " " + install);
                return helper != null;
            }
            catch (Exception ex)
            {
                LogRestart("壳重启 helper 启动失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>重启链路的同步痕迹（WimaLogger 是异步的，退出时会把缓冲丢掉）。</summary>
        private static void LogRestart(string line)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                File.AppendAllText(RestartLogPath,
                    $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}", Encoding.UTF8);
            }
            catch
            {
            }
        }

        /// <summary>壳的发布目录与回退备份都占空间：只留最近几份。</summary>
        internal static void PruneShell(string keepDir, int keepVersions = 3, int keepBackups = 2)
        {
            try
            {
                string root = Path.Combine(AppPaths.VersionsDir, "shell");
                if (!Directory.Exists(root)) return;
                string keep = Path.GetFullPath(keepDir ?? "");

                foreach (var (pattern, keepCount) in new[] { ("rollback-*", keepBackups), ("*", keepVersions) })
                {
                    var old = Directory.GetDirectories(root, pattern)
                        .Where(d => pattern != "*" ||
                                    !Path.GetFileName(d).StartsWith("rollback-", StringComparison.OrdinalIgnoreCase))
                        .Where(d => !string.Equals(Path.GetFullPath(d), keep, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(Directory.GetLastWriteTimeUtc)
                        .Skip(keepCount);
                    foreach (string dir in old)
                    {
                        try { Directory.Delete(dir, true); } catch { }
                    }
                }
            }
            catch
            {
            }
        }

        public static void WriteReport(IterationReport report)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                string temp = ReportPath + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(report, BusProtocol.Json));
                File.Move(temp, ReportPath, true);
            }
            catch
            {
            }
        }

        /// <summary>取启动前留下的报告（10 分钟内才算这次重启的），取走即删。</summary>
        public static IterationReport TakeReport(TimeSpan? maxAge = null)
        {
            try
            {
                if (!File.Exists(ReportPath)) return null;
                var report = JsonSerializer.Deserialize<IterationReport>(File.ReadAllBytes(ReportPath), BusProtocol.Json);
                File.Delete(ReportPath);
                if (report == null) return null;
                if (DateTimeOffset.TryParse(report.At, out var at) &&
                    DateTimeOffset.Now - at > (maxAge ?? TimeSpan.FromMinutes(10)))
                    return null;
                return report;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>重启脚本发现新壳没起来并已回退：启动后要把它算作失败。</summary>
        public static bool TakeShellFailure()
        {
            try
            {
                if (!File.Exists(ShellFailedPath)) return false;
                File.Delete(ShellFailedPath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// A 启动时读交接单。请求在结果写出来之前不删：A 在发布 I 途中被杀（发布是分钟级）时，
        /// 下次 A 启动还能接着做，否则等待方只能拿到「没有结果」并把刚发布的东西回滚掉。
        /// </summary>
        public static (string Version, string SourceTree, string PublishMode, bool Present) TakeLoopUpdate()
        {
            try
            {
                if (!File.Exists(RequestPath)) return ("", "", "", false);
                var request = JsonSerializer.Deserialize<LoopUpdateRequest>(File.ReadAllBytes(RequestPath), BusProtocol.Json);
                return (request?.Version ?? "", request?.SourceTree ?? "", request?.PublishMode ?? "", true);
            }
            catch
            {
                return ("", "", "", false);
            }
        }

        public static void WriteLoopResult(Iteration.Step step, string version)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                var payload = new LoopUpdateResult
                {
                    Ok = step.Ok,
                    Version = version,
                    Detail = step.Detail,
                    Steps = [step]
                };
                File.WriteAllBytes(ResultPath, JsonSerializer.SerializeToUtf8Bytes(payload, BusProtocol.Json));
                // 结果已落盘，交接单才算消费完（先写结果再删，中途被杀可重试）
                try { File.Delete(RequestPath); } catch { }
            }
            catch
            {
            }
        }

        private static void WriteLoopUpdate(string version, string sourceTree, string publishMode)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.RuntimeDir);
                // 上一轮的 result 必须清掉，否则 WaitLoopUpdateAsync 会立刻读到旧报告、以为 I 已经更完
                File.Delete(ResultPath);
                File.WriteAllBytes(RequestPath,
                    JsonSerializer.SerializeToUtf8Bytes(new LoopUpdateRequest
                    {
                        Version = version,
                        SourceTree = sourceTree,
                        PublishMode = publishMode
                    }, BusProtocol.Json));
            }
            catch
            {
            }
        }

        private static void ClearLoopUpdate()
        {
            try { File.Delete(RequestPath); } catch { }
            try { File.Delete(ResultPath); } catch { }
        }

        private static IterationReport Finish(IterationReport report, bool ok)
        {
            report.Ok = ok;
            report.At = DateTimeOffset.Now.ToString("O");
            if (!ok) ClearLoopUpdate();
            return report;
        }

        /// <summary>等到一个新 pid 报到；只看到活进程不够（旧进程退出前也活着）。</summary>
        public static async Task<Iteration.Step> WaitRestartedAsync(
            string role, int previousPid, TimeSpan timeout, CancellationToken ct = default, string version = null)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                var info = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
                if (info is { IsAlive: true } && info.Pid != previousPid)
                {
                    if (string.IsNullOrWhiteSpace(version) || SourceSync.SameVersion(info.Version, version))
                        return new("restart " + role, true, $"pid={info.Pid} version={info.Version}");

                    // 进程换了但报的还是旧号：安装没生效（壳已按 rollback 备份还原），这一轮不能算成功
                    return new("restart " + role, false,
                        $"pid={info.Pid} 报的是 {info.Version}，不是 {version}（安装没生效）");
                }
                await Task.Delay(500, ct);
            }
            return new("restart " + role, false, $"{(int)timeout.TotalSeconds}s 内没等到新进程（壳会按更新单回退）");
        }

        private static async Task<Iteration.Step> WaitLoopUpdateAsync(TimeSpan timeout, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    if (File.Exists(ResultPath))
                    {
                        var result = JsonSerializer.Deserialize<LoopUpdateResult>(
                            File.ReadAllBytes(ResultPath), BusProtocol.Json);
                        if (result != null)
                            return new("update i", result.Ok, result.Detail ?? "");
                    }
                }
                catch
                {
                }
                await Task.Delay(700, ct);
            }
            return new("update i", false, $"{(int)timeout.TotalMinutes} 分钟内 A 没回音");
        }

        public static string RoleVersion(string role)
        {
            var runtime = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            if (!string.IsNullOrWhiteSpace(runtime?.Version)) return runtime.Version;

            var store = new VersionStore();
            string exe = store.Exe(role);
            if (string.IsNullOrWhiteSpace(exe))
                exe = Path.Combine(AppContext.BaseDirectory, "backends", VersionStore.ExeName(role));
            return ExeVersion(exe);
        }

        public static string ExeVersion(string exe)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return "";
                string raw = FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "";
                return SourceSync.ParseVersion(raw);
            }
            catch
            {
                return "";
            }
        }

        private sealed class LoopUpdateRequest
        {
            public string Version { get; set; }
            /// <summary>本次构建的源码树（refs/openloop/version/i/&lt;版本&gt; 要指向它）。</summary>
            public string SourceTree { get; set; }
            /// <summary>这一轮选定的发布形态（framework / selfcontained）。</summary>
            public string PublishMode { get; set; }
        }

        private sealed class LoopUpdateResult
        {
            public bool Ok { get; set; }
            public string Version { get; set; }
            public string Detail { get; set; }
            public List<Iteration.Step> Steps { get; set; } = [];
        }
    }
}
