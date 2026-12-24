using System.Diagnostics;
using System.Text;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;

namespace OpenLoop.Service.Source
{
    public enum SourceState
    {
        Unknown,
        NoGit,
        Failed,
        UpToDate,
        Newer,
        Older
    }

    public sealed record SourceCheck(
        SourceState State, string Root, string SourceVersion, string RunningVersion, string Detail)
    {
        /// <summary>上游（origin）比本地工作树更新：只提示先更新源码，不阻止继续用本地代码迭代。</summary>
        public bool UpstreamNewer { get; init; }

        /// <summary>这个仓库的 origin 地址（fork 检测用）。</summary>
        public string Remote { get; init; } = "";

        /// <summary>origin 与清单里的地址不一致：用户已经把组件换成了自己的 fork。</summary>
        public bool Forked { get; init; }

        public override string ToString() =>
            $"{(UpstreamNewer ? "UpstreamNewer " : "")}{State} source={SourceVersion} running={RunningVersion} {Detail}".Trim();
    }

    /// <summary>
    /// 强制对齐官方最新源码的结果：成功了带上来源地址、提交号与拉到之后的源码版本；
    /// <see cref="Backup"/> 是留在本机的原 HEAD 分支，<see cref="Stashed"/> 说明本机改动进了 stash（都能找回）。
    /// </summary>
    public sealed record LatestPull(
        bool Ok, string Detail, string Url = "", string Commit = "", string Version = "",
        string Backup = "", bool Stashed = false);

    /// <summary>
    /// 启动时的源码同步：开发布局直接用同级组件仓库，安装布局才克隆/更新到 src\；
    /// 比较 OpenLoop 源码版本与运行版本（组件只报提交号）。
    /// 只 fetch 不 reset——工作树里可能有 Loop 的改动。
    /// 判定与执行分开：这里只回答「是什么状态」，迭代由 Loop 的迭代轮次负责。
    /// </summary>
    public static class SourceSync
    {
        public const string OpenLoopUrl = "https://github.com/xiaoyuvax/OpenLoop.git";
        public const string PuppetCoreUrl = "https://github.com/xiaoyuvax/PuppetCore.git";
        public const string ChatFlowUrl = "https://github.com/xiaoyuvax/ChatFlow.git";

        /// <summary>备用仓库（国内网络拉不动主仓库时用）：首次克隆失败就换它再试一次。</summary>
        public const string OpenLoopBackupUrl = "https://gitee.com/xiaoyuvax/OpenLoop.git";
        public const string PuppetCoreBackupUrl = "https://gitee.com/xiaoyuvax/PuppetCore.git";
        public const string ChatFlowBackupUrl = "https://gitee.com/xiaoyuvax/ChatFlow.git";

        /// <summary>
        /// 主仓库拉不下来时依次尝试的备用地址：只对官方地址有效（用户自己的 fork 没有镜像）。
        /// </summary>
        public static IReadOnlyList<string> Backups(string url)
        {
            if (ComponentCatalog.SameUrl(url, OpenLoopUrl)) return [OpenLoopBackupUrl];
            var spec = ComponentCatalog.Iterable().FirstOrDefault(c => SameAddress(c.Url, url));
            return spec?.Mirrors ?? [];
        }

        /// <summary>
        /// 一个仓库配置的镜像地址（如 Gitee）：组件看清单里的 mirrors，主仓库看清单顶层的 mirrors，
        /// 都没写才用内置镜像；内置镜像只在 origin 是官方地址时给（fork 没有官方镜像，推过去只会 403）。
        /// </summary>
        public static IReadOnlyList<string> MirrorsFor(string id, string origin = null) => MirrorsFor(id, origin, null);

        internal static IReadOnlyList<string> MirrorsFor(string id, string origin, string catalogPath)
        {
            var spec = ComponentCatalog.Find(id);
            if (spec != null) return spec.Mirrors;

            var declared = ComponentCatalog.RepoMirrors(id, catalogPath ?? ComponentCatalog.DefaultPath);
            if (declared.Count > 0) return declared;

            return string.Equals(id, "openloop", StringComparison.OrdinalIgnoreCase)
                   && (origin == null || origin.Length == 0 || ComponentCatalog.SameUrl(origin, OpenLoopUrl))
                ? [OpenLoopBackupUrl]
                : [];
        }

        /// <summary>
        /// 推送目标：origin（GitHub）在前，随后按清单顺序推镜像（Gitee）；同一个地址只推一次。
        /// 按完整地址去重——<see cref="ComponentCatalog.SameUrl"/> 忽略主机名，会把 Gitee 当成 GitHub。
        /// </summary>
        public static IReadOnlyList<string> PushTargets(string id, string origin) => PushTargets(id, origin, null);

        internal static IReadOnlyList<string> PushTargets(string id, string origin, string catalogPath)
        {
            var targets = new List<string>();
            if (!string.IsNullOrWhiteSpace(origin)) targets.Add(origin.Trim());
            foreach (string mirror in MirrorsFor(id, origin, catalogPath))
            {
                string url = (mirror ?? "").Trim();
                if (url.Length == 0 || targets.Any(t => SameAddress(t, url))) continue;
                targets.Add(url);
            }
            return targets;
        }

        private static string Address(string url)
        {
            string text = (url ?? "").Trim().TrimEnd('/');
            return text.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? text[..^4] : text;
        }

        private static bool SameAddress(string left, string right)
        {
            string address = Address(left);
            return address.Length > 0 && string.Equals(address, Address(right), StringComparison.OrdinalIgnoreCase);
        }

        private static readonly string OpenLoopVersionFile = VersionBump.FileFor("a");

        public static string SourceRoot
        {
            get
            {
                // 开发环境：当前目录就是 OpenLoop 仓库时直接用它，不再往安装目录里复制一份
                string dev = DevRoot;
                if (dev != null) return dev;

                // 壳重启后 cwd 变成安装目录：重启脚本把原来的源码根带过来，避免换成本地那份旧克隆
                string inherited = Environment.GetEnvironmentVariable("OPENLOOP_SOURCE");
                if (!string.IsNullOrWhiteSpace(inherited) &&
                    File.Exists(Path.Combine(inherited.Trim(), "OpenLoop.slnx")))
                    return inherited.Trim();

                return Path.Combine(InstallRoot, "src", "openloop");
            }
        }

        /// <summary>开发检出根：当前目录就是 OpenLoop 仓库；安装布局下为 null。</summary>
        public static string DevRoot
        {
            get
            {
                try
                {
                    string cwd = Directory.GetCurrentDirectory();
                    return File.Exists(Path.Combine(cwd, "OpenLoop.slnx")) ? cwd : null;
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>与给定源码根同级、且参与编译的组件仓库路径（只拼路径，不判断存在）。</summary>
        public static string SiblingOf(string devRoot, string folder)
        {
            if (string.IsNullOrWhiteSpace(devRoot) || string.IsNullOrWhiteSpace(folder)) return null;
            string parent = Path.GetDirectoryName(devRoot.TrimEnd(Path.DirectorySeparatorChar));
            return string.IsNullOrEmpty(parent) ? null : Path.Combine(parent, folder);
        }

        /// <summary>组件仓库根：与源码根同级。开发布局是同级检出，安装布局正好是 <c>src\</c> 下的克隆。</summary>
        public static string ComponentRoot(string folder)
            => SiblingOf(SourceRoot, folder) ?? Path.Combine(InstallRoot, "src", folder);

        /// <summary>
        /// 安装根：可执行文件所在目录（可用 <c>OPENLOOP_HOME</c> 覆盖）。
        /// 源码跟二进制放在一起，权限随安装位置——装在私有目录源码就是私有的，
        /// 装在公共目录源码就是公有的；不会出现「源码在私有目录、二进制在公共目录」的跨用户竞争。
        /// </summary>
        public static string InstallRoot
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("OPENLOOP_HOME");
                if (!string.IsNullOrWhiteSpace(custom)) return Path.GetFullPath(custom.Trim());

                string exe = Environment.ProcessPath;
                return InstallRootOf(Path.GetDirectoryName(string.IsNullOrWhiteSpace(exe) ? AppContext.BaseDirectory : exe)
                                     ?? AppContext.BaseDirectory);
            }
        }

        /// <summary>
        /// A/I 的二进制装在 <c>&lt;安装根&gt;\worker\</c> 下：从 exe 目录推安装根时要退一层，
        /// 否则源码根会算成 <c>worker\src\openloop</c>（不存在，git 直接报目录无效）。
        /// </summary>
        internal static string InstallRootOf(string exeDir)
        {
            if (string.IsNullOrWhiteSpace(exeDir)) return exeDir;
            string dir = Path.GetFullPath(exeDir);
            string trimmed = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string leaf = Path.GetFileName(trimmed);
            if (!string.Equals(leaf, "worker", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(leaf, "backends", StringComparison.OrdinalIgnoreCase)) return dir;
            return Path.GetDirectoryName(trimmed) ?? dir;
        }

        public static Task<SourceCheck> CheckAsync(CancellationToken ct = default)
            => CheckRepoAsync(OpenLoopUrl, SourceRoot, OpenLoopVersionFile, ct);

        /// <summary>
        /// 清单里的组件逐个同步：同级已有检出就只报提交号（不联网），没有才 clone。
        /// 清单缺条目时由 <see cref="ComponentCatalog"/> 补回内置默认项，所以老安装也能跑。
        /// </summary>
        public static async Task<IReadOnlyList<(ComponentSpec Spec, SourceCheck Check)>> CheckComponentsAsync(
            CancellationToken ct = default)
        {
            var result = new List<(ComponentSpec, SourceCheck)>();
            foreach (var spec in ComponentCatalog.Iterable())
                result.Add((spec, await CheckComponentAsync(spec, ct)));
            return result;
        }

        /// <summary>
        /// 组件仓库：同级位置已有检出（开发布局的同级仓库，或安装布局的 src\ 克隆）就直接用，
        /// 不 fetch，避免把 Loop 的改动冲掉；没有才克隆到同级位置。
        /// 清单里的地址拉不下来（写错的 fork）时退回内置官方地址再试一次。
        /// </summary>
        private static async Task<SourceCheck> CheckComponentAsync(ComponentSpec spec, CancellationToken ct)
        {
            string root = ComponentRoot(spec.Dir);
            if (File.Exists(Path.Combine(root, spec.Marker)))
                return await ReportHeadAsync(spec, root, ct);

            // 新加的 fork 条目只留了目录名：没地址就别去 clone，直接说清楚缺什么
            if (string.IsNullOrWhiteSpace(spec.Url))
                return Unavailable(spec, root, "清单没有仓库地址：把地址写进 components.json 的 url 再重试");

            var check = await CheckCommitAsync(spec, root, ct);
            string official = ComponentCatalog.DefaultUrl(spec.Id);
            if (check.State != SourceState.Failed || official.Length == 0
                || ComponentCatalog.SameUrl(official, spec.Url))
                return check;

            var fallback = await CheckCommitAsync(spec with { Url = official }, root, ct);
            return fallback.State == SourceState.Failed
                ? Unavailable(spec, root, $"清单地址 {spec.Url} 与官方地址 {official} 都拉不下来：{fallback.Detail}")
                : fallback with { Detail = $"清单地址 {spec.Url} 不可用，已按官方地址克隆：{fallback.Detail}" };
        }

        /// <summary>
        /// 源码拿不到：有包兜底就说明「消费方按同名包编译、该组件本轮不参与迭代」，没有才是硬失败。
        /// </summary>
        internal static SourceCheck Unavailable(ComponentSpec spec, string root, string reason)
        {
            string package = (spec.PackageId ?? "").Trim();
            if (package.Length == 0) return new(SourceState.Failed, root, "", "", reason);
            string version = (spec.PackageVersion ?? "").Trim();
            return new(SourceState.Unknown, root, "", "",
                $"{reason}；已退回 NuGet 包 {package}（参考 {version}，实际取 nuget.org 最新版；该组件不参与迭代）");
        }

        /// <summary>可迭代组件仓库：只同步 + 报提交号。</summary>
        private static async Task<SourceCheck> CheckCommitAsync(ComponentSpec spec, string root, CancellationToken ct)
        {
            if (!await GitOkAsync(ct))
                return new(SourceState.NoGit, root, "", "", "找不到 git");

            try
            {
                var sync = await SyncAsync(spec.Url, root, ct);
                if (sync != null) return sync;

                return await ReportHeadAsync(spec, root, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new(SourceState.Failed, root, "", "", ex.Message);
            }
        }

        /// <summary>报 HEAD 提交号；origin 与清单地址不一致时一并说明（用户已经把组件换成 fork）。</summary>
        private static async Task<SourceCheck> ReportHeadAsync(ComponentSpec spec, string root, CancellationToken ct)
        {
            if (!await GitOkAsync(ct))
                return new(SourceState.NoGit, root, "", "", "找不到 git");

            try
            {
                string head = (await GitTextAsync(["-C", root, "rev-parse", "--short", "HEAD"], ct)).Trim();
                string origin = await OriginAsync(root, ct);
                bool forked = spec.Url.Length > 0 && origin.Length > 0 && !ComponentCatalog.SameUrl(origin, spec.Url);
                string detail = head.Length == 0 ? "读不到提交号" : "提交 " + head;
                if (forked)
                    detail += $"；origin 指向 {origin}（清单里是 {spec.Url}）：改动会提交到你的 fork，" +
                              "把 fork 地址交给 Loop 更新 components.json";
                return new(SourceState.UpToDate, root, head, "", detail) { Remote = origin, Forked = forked };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new(SourceState.Failed, root, "", "", ex.Message);
            }
        }

        /// <summary>仓库的 origin 地址；读不到返回空串。</summary>
        public static async Task<string> OriginAsync(string root, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(root)) return "";
            try { return (await GitTextAsync(["-C", root, "remote", "get-url", "origin"], ct)).Trim(); }
            catch { return ""; }
        }

        /// <summary>
        /// git 是否可用：可用返回版本行，找不到返回空串（环境自足判定用，调用方据此写进提示词）。
        /// </summary>
        public static async Task<string> GitVersionAsync(CancellationToken ct = default)
        {
            var result = await GitAsync(["version"], ct, TimeSpan.FromSeconds(20));
            return result.Ok ? FirstLine(result.Out) : "";
        }

        /// <summary>
        /// 这个仓库能不能推出去。
        /// <paramref name="verify"/> = false 只看本地配置（没有 origin 才算「只有本地副本」）；
        /// true 时对官方地址再做一次 <c>push --dry-run</c> 实测——作者能推、非作者会 403，
        /// 光看 origin 地址分辨不出来。只在迭代计划这种显式动作里付这次网络开销。
        /// 超时是第三种结果：网络没通，推不推得出去根本没测出来，不能当成权限问题。
        /// </summary>
        public static async Task<(bool Ok, bool TimedOut, string Detail)> CanPushAsync(
            string root, bool verify = false, CancellationToken ct = default)
        {
            string origin = await OriginAsync(root, ct);
            if (origin.Length == 0)
                return (false, false, "没有配置远端（origin）");
            if (!ComponentCatalog.SameUrl(origin, OpenLoopUrl)) return (true, false, origin);
            if (!verify) return (true, false, origin);

            var dry = await GitAsync(["-C", root, "push", "--dry-run", "origin", "HEAD"], ct, TimeSpan.FromSeconds(PushVerifySeconds));
            if (dry.Ok) return (true, false, origin);
            if (dry.TimedOut)
                return (false, true, $"push --dry-run 超过 {PushVerifySeconds} 秒没连上 {origin}，" +
                    "多半是网络或代理问题——推送权限这次没验证，不代表没有权限");
            string why = FirstLine(dry.Error);
            return (false, false, $"origin 指向官方仓库 {origin}，非作者没有推送权限（{why}）");
        }

        /// <summary>计划阶段实测推送能力的超时秒数（说明文字里也用它，别写两份）。</summary>
        private const int PushVerifySeconds = 8;

        /// <summary>
        /// 官方源码地址的尝试顺序（GitHub 在前，Gitee 镜像在后）：只对「拖最新原仓源码」用，
        /// 不受本机 origin 是 fork 的影响——这个动作要的就是官方最新代码。
        /// </summary>
        internal static IReadOnlyList<string> LatestCandidates()
        {
            var list = new List<string> { OpenLoopUrl };
            foreach (string url in Backups(OpenLoopUrl))
                if (!SameAddress(list[0], url)) list.Add(url);
            return list;
        }

        /// <summary>
        /// 把本机源码工作树强制对齐到官方最新代码（GitHub 拉不动就换 Gitee）。
        /// 当前版本已经不能用时用它：本机改动先进 stash、原 HEAD 留一个备份分支，然后 hard reset，
        /// 所以拉完可以完整找回；两个官方地址都拉不动才失败，且失败时不改工作树。
        /// </summary>
        public static async Task<LatestPull> PullLatestAsync(CancellationToken ct = default)
        {
            string root = SourceRoot;
            if (!await GitOkAsync(ct))
                return new(false, "找不到 git：装上 git 并在 PATH 里后再试");
            if (!Directory.Exists(Path.Combine(root, ".git")))
                return new(false, $"源码目录不是 git 工作树（{root}）：这里不动手，请重新安装或手动克隆后再试");

            string fetched = "";
            var failures = new List<string>();
            foreach (string url in LatestCandidates())
            {
                var fetch = await GitAsync(["-C", root, "fetch", "--depth", "1", url, "HEAD"],
                    ct, TimeSpan.FromMinutes(5));
                if (fetch.Ok)
                {
                    fetched = url;
                    break;
                }
                failures.Add($"{url}：{FirstLine(fetch.Error)}");
            }
            if (fetched.Length == 0)
                return new(false, "官方最新源码拉不下来（" + string.Join("；", failures) + "）");

            string backup = "openloop-backup-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
            string head = (await GitAsync(["-C", root, "rev-parse", "--verify", "HEAD"], ct)).Out.Trim();
            bool hasHead = head.Length > 0;
            if (hasHead)
                await GitAsync(["-C", root, "branch", "-f", backup, "HEAD"], ct);

            bool stashed = false;
            var stash = await GitAsync(["-C", root, "stash", "push", "--include-untracked",
                "-m", "拖最新源码前的本机改动"], ct, TimeSpan.FromMinutes(2));
            if (stash.Ok && !stash.Out.Contains("No local changes", StringComparison.OrdinalIgnoreCase))
                stashed = true;

            var reset = await GitAsync(["-C", root, "reset", "--hard", "FETCH_HEAD"], ct, TimeSpan.FromMinutes(2));
            if (!reset.Ok)
                return new(false, "拉下来了但切不过去：" + FirstLine(reset.Error), fetched,
                    Keep(backup, hasHead), "", Keep(backup, hasHead), stashed);

            string commit = (await GitAsync(["-C", root, "rev-parse", "--short", "HEAD"], ct)).Out.Trim();
            string version = SourceVersion(root);
            string detail = $"已对齐 {fetched} 的 {commit}" + (version.Length > 0 ? $"（源码版本 {version}）" : "")
                            + (stashed ? "；本机改动已存进 git stash" : "")
                            + (hasHead ? $"；原 HEAD 备份分支 {backup}" : "");
            return new(true, detail, fetched, commit, version, hasHead ? backup : "", stashed);
        }

        private static string Keep(string backup, bool hasHead) => hasHead ? backup : "";

        /// <summary>克隆或 fetch 一个仓库；失败时返回具体的失败状态，成功返回 null。</summary>
        private static async Task<SourceCheck> SyncAsync(string url, string root, CancellationToken ct)
        {
            if (!Directory.Exists(Path.Combine(root, ".git")))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(root)!);
                var clone = await GitAsync(["clone", "--depth", "1", url, root], ct, TimeSpan.FromMinutes(3));
                if (clone.Ok) return null;

                // 主仓库拉不下来就换备用仓库再试一次（国内网络到 GitHub 常常不通）
                string first = FirstLine(clone.Error);
                foreach (string backup in Backups(url))
                {
                    var retry = await GitAsync(["clone", "--depth", "1", backup, root], ct, TimeSpan.FromMinutes(3));
                    if (retry.Ok) return null;
                    first += $"；备用地址 {backup} 也失败：{FirstLine(retry.Error)}";
                }
                return new(SourceState.Failed, root, "", "", "克隆失败：" + first);
            }

            // 只 fetch：工作树里可能有 Loop 的改动，绝不 reset/checkout。
            // fetch 失败不改变本地判定：二进制照常运行，拉不动的说明留给迭代窗口。
            // 短超时：这是「上游有新源码」的提示，GitHub 拉不动时快速失败，不能拖垮本地迭代计划。
            await GitAsync(["-C", root, "fetch", "--depth", "1", "origin"], ct, TimeSpan.FromSeconds(8));
            return null;
        }

        public static async Task<SourceCheck> CheckRepoAsync(
            string url, string root, string versionFile, CancellationToken ct = default)
        {
            string running = RunningVersion();

            if (!await GitOkAsync(ct))
                return new(SourceState.NoGit, root, "", running, "找不到 git");

            try
            {
                var sync = await SyncAsync(url, root, ct);
                if (sync != null) return sync with { RunningVersion = running };

                string localPath = Path.Combine(root, versionFile);
                string localVersion = File.Exists(localPath)
                    ? ParseVersion(File.ReadAllText(localPath, Encoding.UTF8))
                    : "";

                // 开发检出（含 OPENLOOP_SOURCE 指定的工作树）里本地工作树就是要编译的源码，
                // 远端版本落后不该算「源码过旧」；安装布局的克隆也先认本地工作树（迭代的升版还没提交），
                // 远端只用来发现「上游确实有更新的源码」。
                bool local = !IsInstallClone(root);
                string remote = local
                    ? ""
                    : ParseVersion(await GitTextAsync(
                        ["-C", root, "show", "FETCH_HEAD:" + versionFile.Replace('\\', '/')], ct));

                bool upstreamNewer = !local
                                     && localVersion.Length > 0 && remote.Length > 0
                                     && Classify(remote, localVersion) == SourceState.Newer;

                string source = PickSourceVersion(localVersion, remote, local);
                if (source.Length == 0)
                    return new(SourceState.Unknown, root, "", running, "读不到源码版本");

                var state = Classify(source, running);
                string detail = upstreamNewer
                    ? $"上游有更新（origin {remote} 高于本地工作树 {localVersion}）：请先更新源码；仍可用本地代码继续迭代"
                    : state switch
                    {
                        SourceState.Newer => "源码比运行版本新：可以迭代",
                        SourceState.Older => "源码比运行版本旧：更新源码、放弃迭代，或用 Puppet 自愈",
                        SourceState.UpToDate => "源码与运行版本一致",
                        _ => "版本号无法比较"
                    };
                return new(state, root, source, running, detail) { UpstreamNewer = upstreamNewer };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new(SourceState.Failed, root, "", running, ex.Message);
            }
        }

        /// <summary>源码工作树里的版本号（迭代发布时用作新版本名）。</summary>
        public static string SourceVersion(string root)
            => RoleSourceVersion("a", root);

        /// <summary>某个角色自己的源码版本（各组件版本可以不一致）；读不到返回空串。</summary>
        public static string RoleSourceVersion(string role, string root = null)
        {
            try
            {
                string relative = VersionBump.FileFor(role);
                if (relative == null) return "";
                string path = Path.Combine(string.IsNullOrWhiteSpace(root) ? SourceRoot : root, relative);
                return File.Exists(path) ? ParseVersion(File.ReadAllText(path, Encoding.UTF8)) : "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>安装布局的克隆（<c>InstallRoot\src\...</c>）：只有这种副本才用远端版本判断有没有新源码。</summary>
        private static bool IsInstallClone(string root)
        {
            try
            {
                string clone = Path.GetFullPath(Path.Combine(InstallRoot, "src")) + Path.DirectorySeparatorChar;
                return Path.GetFullPath(root).StartsWith(clone, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 取哪个版本号当「源码版本」：本地工作树就是要编译的源码，优先它；
        /// 只有远端更高（上游确实有新源码可拉）才算远端，否则安装布局会把迭代刚写进工作树的号误判成过旧。
        /// </summary>
        internal static string PickSourceVersion(string local, string remote, bool localCheckout)
        {
            if (string.IsNullOrEmpty(local)) return remote ?? "";
            if (localCheckout || string.IsNullOrEmpty(remote)) return local;
            return Classify(remote, local) == SourceState.Newer ? remote : local;
        }

        /// <summary>比较两个版本号；无法解析返回 <see cref="SourceState.Unknown"/>。</summary>
        public static SourceState Classify(string sourceVersion, string runningVersion)
        {
            if (!Version.TryParse(Clean(sourceVersion), out var source) ||
                !Version.TryParse(Clean(runningVersion), out var running))
                return SourceState.Unknown;

            int compare = Pad(source).CompareTo(Pad(running));
            return compare > 0 ? SourceState.Newer : compare < 0 ? SourceState.Older : SourceState.UpToDate;
        }

        /// <summary>同一版本的不同写法（0.1.2 与 0.1.2.0）算相等。</summary>
        public static bool SameVersion(string left, string right)
            => Version.TryParse(Clean(left), out var a) && Version.TryParse(Clean(right), out var b) && Pad(a) == Pad(b);

        /// <summary>System.Version 把缺的段当 -1，0.1.2 与 0.1.2.0 会比出不相等；补齐成 0 再比。</summary>
        private static Version Pad(Version version)
            => new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

        /// <summary>从 csproj/AssemblyInformationalVersion 文本里取版本号（去掉 +sha / -preview）。</summary>
        public static string ParseVersion(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";

            int tag = text.IndexOf("<Version>", StringComparison.OrdinalIgnoreCase);
            if (tag >= 0)
            {
                int start = tag + "<Version>".Length;
                int end = text.IndexOf("</Version>", start, StringComparison.OrdinalIgnoreCase);
                if (end > start) return Clean(text[start..end]);
            }

            // 没有标签时只接受「裸版本号」：整份文件内容当版本号会一路传到迭代计划里显示出来
            string bare = Clean(text.Trim());
            return Version.TryParse(bare, out _) ? bare : "";
        }

        private static string Clean(string value)
        {
            string text = (value ?? "").Trim();
            int plus = text.IndexOf('+');
            if (plus >= 0) text = text[..plus];
            int dash = text.IndexOf('-');
            if (dash > 0 && Version.TryParse(text[..dash], out _)) text = text[..dash];
            return text;
        }

        /// <summary>运行版本：优先 versions/current.json 里 A 的版本，其次 backends 目录里的 A 版本。</summary>
        public static string RunningVersion()
        {
            try
            {
                var current = new VersionStore().Current("a");
                if (!string.IsNullOrWhiteSpace(current?.Version)) return Clean(current.Version);
            }
            catch
            {
            }

            try
            {
                string worker = Path.Combine(
                    AppContext.BaseDirectory, "backends",
                    OperatingSystem.IsWindows() ? "OpenLoop.A.exe" : "OpenLoop.A");
                if (File.Exists(worker))
                {
                    string product = FileVersionInfo.GetVersionInfo(worker).ProductVersion ?? "";
                    string value = Clean(product);
                    if (value.Length > 0) return value;
                }
            }
            catch
            {
            }

            var assembly = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
            return assembly == null ? "" : Clean($"{assembly.Major}.{assembly.Minor}.{assembly.Build}");
        }

        private static async Task<bool> GitOkAsync(CancellationToken ct)
            => (await GitAsync(["version"], ct, TimeSpan.FromSeconds(20))).Ok;

        private sealed record GitResult(bool Ok, string Out, string Error, bool TimedOut = false);

        private static async Task<GitResult> GitAsync(
            string[] args, CancellationToken ct, TimeSpan? timeout = null)
        {
            var info = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GCM_INTERACTIVE"] = "never";

            using var process = new Process { StartInfo = info };
            try
            {
                if (!process.Start()) return new(false, "", "git 启动失败");
            }
            catch (Exception ex)
            {
                return new(false, "", ex.Message);
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout is { } limit) cts.CancelAfter(limit);

            Task<string> stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            Task<string> stderr = process.StandardError.ReadToEndAsync(cts.Token);

            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return new(false, "", "git 超时", TimedOut: true);
            }

            return new(process.ExitCode == 0, await stdout, await stderr);
        }

        private static async Task<string> GitTextAsync(string[] args, CancellationToken ct)
            => (await GitAsync(args, ct, TimeSpan.FromMinutes(1))).Out;

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            int newline = text.IndexOf('\n');
            return (newline < 0 ? text : text[..newline]).Trim();
        }
    }
}
