using System.Diagnostics;
using System.Text;

namespace OpenLoop.Service.Source
{
    /// <summary>
    /// 本机环境自足的现场判定：缺 git、源码比运行版本旧、源码拉不下来、仓库只有本地副本。
    /// 判定只用本地 git 命令（不打网络），结果拼成系统提示词的固定分节，让 agent 去敦促用户补环境。
    /// </summary>
    public sealed record EnvironmentFacts
    {
        public bool GitAvailable { get; init; } = true;
        public string GitDetail { get; init; } = "";
        /// <summary>dotnet SDK 是否可用：编译与换版依赖它（有运行时但没有 SDK 也算不可用）。</summary>
        public bool DotnetAvailable { get; init; } = true;
        public string DotnetDetail { get; init; } = "";
        /// <summary>本机是否有可用的源码树（存在 OpenLoop.slnx）：没有源码就没法改进/迭代。</summary>
        public bool SourcePresent { get; init; } = true;
        public string SourceRoot { get; init; } = "";
        public SourceState SourceState { get; init; } = SourceState.Unknown;
        public string SourceVersion { get; init; } = "";
        public string RunningVersion { get; init; } = "";
        public string Remote { get; init; } = "";
        public bool SourceUnavailable { get; init; }
        public string SourceDetail { get; init; } = "";
        public bool PushBlocked { get; init; }
        public string PushDetail { get; init; } = "";

        /// <summary>有需要用户拍板的缺口：会话开场要按宿主消息提示一次。</summary>
        public bool HasGap => !GitAvailable || SourceState == SourceState.Older || SourceUnavailable || PushBlocked;

        /// <summary>
        /// 能不能在本机改进/迭代源码（编译、提交、换版）：只认阻断性的硬条件——
        /// 缺 git、缺 dotnet SDK、本机没有源码树。源码过旧/拉不下来/推送无效都能继续迭代，不算这里的不满足。
        /// </summary>
        public bool CanIterate => GitAvailable && DotnetAvailable && SourcePresent;
    }

    /// <summary>
    /// 环境自足：把「环境不满足」写进系统提示词，促使 agent 请用户补齐，而不是自己动手改系统环境。
    /// 只描述现场，不做任何补救动作（装 git、反编译补源码都要用户拍板）。
    /// </summary>
    public static class EnvironmentGuide
    {
        /// <summary>
        /// 复用的迭代前提判定：能迭代返回空串；否则返回给用户看的阻断原因（一句话）。
        /// 壳的「改进此页」与迭代入口都用它，避免各处各写一套检查。
        /// </summary>
        public static string BlockReason(EnvironmentFacts facts)
        {
            if (facts == null) return "";
            if (!facts.GitAvailable) return "没有找到 git：编译、提交与换版都依赖它。安装 git 并加进 PATH 后重启 OpenLoop。";
            if (!facts.DotnetAvailable) return "没有找到 dotnet SDK：编译与换版依赖它。安装 .NET SDK 后重启 OpenLoop。";
            if (!facts.SourcePresent) return "本机找不到 OpenLoop 源码树（缺 OpenLoop.slnx）：改进与迭代都需要源码。检出源码后重启 OpenLoop。";
            return "";
        }

        /// <summary>探测本机环境；失败一律当作「没发现问题」，不阻断会话。</summary>
        public static async Task<EnvironmentFacts> ProbeAsync(CancellationToken ct = default)
        {
            lock (CacheGate)
            {
                if (_cache != null && DateTime.UtcNow - _cachedAt < CacheFor) return _cache;
            }

            var facts = await ProbeCoreAsync(ct);
            lock (CacheGate)
            {
                _cache = facts;
                _cachedAt = DateTime.UtcNow;
            }
            return facts;
        }

        private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
        private static readonly object CacheGate = new();
        private static EnvironmentFacts _cache;
        private static DateTime _cachedAt;

        /// <summary>
        /// 最近一次探测结果（进程启动时预热一次）：会话开场要同步取它决定插不插宿主提示。
        /// 探过就一直用到下次 <see cref="ProbeAsync"/> 刷新——每轮会话都会探一次，所以它至多旧一轮；
        /// 在这里按时间过期会让开场提示时有时无。
        /// </summary>
        public static EnvironmentFacts Cached
        {
            get
            {
                lock (CacheGate) return _cache;
            }
        }

        /// <summary>进程启动时预热一次：失败不管，下一轮探测会自己补。</summary>
        public static void Warmup() => _ = Task.Run(async () =>
        {
            try { await ProbeAsync(); } catch { }
        });

        /// <summary>丢掉缓存（测试与「刚改完环境」的重探用）。</summary>
        internal static void ResetCache()
        {
            lock (CacheGate) _cache = null;
        }

        private static async Task<EnvironmentFacts> ProbeCoreAsync(CancellationToken ct)
        {
            string root = SourceSync.SourceRoot;
            var facts = new EnvironmentFacts
            {
                SourceRoot = root,
                RunningVersion = SourceSync.RunningVersion(),
                SourcePresent = Directory.Exists(root) && File.Exists(Path.Combine(root, "OpenLoop.slnx"))
            };
            try
            {
                // 先 git 后 dotnet，两个都探测、互不跳过：git 影响所有会话的撤回与版本管理（更基本），
                // dotnet 只牵涉 OpenLoop 自身的编译/换版。任一缺失即返回——源码状态检查依赖 git，
                // 缺了做不了——但两个缺口都要带出去，不能因先失败而吞掉另一个。
                string git = await SourceSync.GitVersionAsync(ct);
                if (git.Length == 0)
                    facts = facts with { GitAvailable = false, GitDetail = "找不到 git" };
                string dotnet = await DotnetSdkVersionAsync(ct);
                if (dotnet.Length == 0)
                    facts = facts with { DotnetAvailable = false, DotnetDetail = "找不到 dotnet SDK" };
                if (!facts.GitAvailable || !facts.DotnetAvailable)
                    return facts;

                string source = SourceSync.RoleSourceVersion("a", root);
                string remote = await SourceSync.OriginAsync(root, ct);
                // 只看本地配置（不联网）：没有 origin 才算「只有本地副本」。
                // origin 指向官方仓库时作者能推、非作者不能，要靠迭代计划里的 push --dry-run 实测。
                var push = await SourceSync.CanPushAsync(root, ct: ct);
                return facts with
                {
                    SourceVersion = source,
                    SourceState = source.Length == 0 ? SourceState.Unknown : SourceSync.Classify(source, facts.RunningVersion),
                    Remote = remote,
                    SourceUnavailable = source.Length == 0,
                    SourceDetail = source.Length == 0 ? "读不到源码版本" : "",
                    PushBlocked = !push.Ok,
                    PushDetail = push.Detail
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return facts;
            }
        }

        /// <summary>
        /// dotnet SDK 是否可用：跑 <c>dotnet --version</c>，有输出即认为有 SDK（只有运行时会失败）。
        /// </summary>
        private static async Task<string> DotnetSdkVersionAsync(CancellationToken ct)
        {
            var info = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            info.ArgumentList.Add("--version");
            using var process = new Process { StartInfo = info };
            try
            {
                if (!process.Start()) return "";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                string text = await process.StandardOutput.ReadToEndAsync(cts.Token);
                await process.WaitForExitAsync(cts.Token);
                return process.ExitCode == 0 && text.Trim().Length > 0 ? text.Trim() : "";
            }
            catch
            {
                try { process.Kill(true); } catch { }
                return "";
            }
        }

        /// <summary>系统提示词里的「环境自足」分节：没有缺口时返回空串（不占提示词）。</summary>
        /// <param name="workspace">本会话的工作区：源码过旧/拉不下来/推送无效只对 OpenLoop 自身工作区有意义。</param>
        public static string Text(EnvironmentFacts facts, string workspace = null)
        {
            if (facts == null || !facts.HasGap) return "";
            var lines = Lines(facts, workspace);
            if (lines.Count == 0) return "";

            var sb = new StringBuilder();
            sb.AppendLine("# 环境自足");
            sb.AppendLine("- 下面几条是宿主探测到的环境缺口。发现它们时先向用户说明、请用户选择，不要静默绕过，也不要自行改系统环境。");
            foreach (string line in lines) sb.AppendLine("- " + line);
            return sb.ToString();
        }

        /// <summary>会话开场的宿主提示（noticeKind=host，界面按宿主消息折行显示）；没有缺口返回空串。</summary>
        public static string Notice(EnvironmentFacts facts, string workspace = null)
        {
            if (facts == null || !facts.HasGap) return "";
            // 只在需要用户拍板时才打断会话：源码拉不下来要「静默」（二进制照常跑，说明放迭代窗口），
            // 只有本地副本也只在迭代窗口提醒——这两条进提示词就够了，不该每次开新会话都弹一遍
            var lines = Lines(facts, workspace, actionable: true);
            return lines.Count == 0
                ? ""
                : "【环境自足】" + string.Join("；", lines) +
                  "。请先向用户说明并请其决定，确认前不要自行安装、反编译或改系统环境。";
        }

        /// <summary>
        /// 这个工作区是不是 OpenLoop 自身：源码类缺口（源码过旧、拉不下来、只有本地副本）只对它成立。
        /// 用户项目工作区里的 Worker 会话只关心 git（撤回与版本溯源依赖它）。
        /// </summary>
        private static bool IsOwnWorkspace(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            try
            {
                string own = Path.GetFullPath(SourceSync.SourceRoot)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string mine = Path.GetFullPath(workspace.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(own, mine, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <param name="actionable">只要「需要用户现在拍板」的那几条（缺 git、源码过旧）：开场提示用；
        /// false 时连同「静默类」（源码拉不下来、只有本地副本，说明只在迭代窗口）一起给，进系统提示词。</param>
        private static List<string> Lines(EnvironmentFacts facts, string workspace, bool actionable = false)
        {
            var lines = new List<string>();
            if (!facts.GitAvailable)
                lines.Add("这台机器上没有 git（" + facts.GitDetail + "）：源码管理、迭代与版本溯源都依赖它。" +
                          "先问用户要不要现在就装 git（装好并加进 PATH 后重启 OpenLoop 生效）；不要自己下载安装包、不要改系统 PATH。");
            // 下面三条只对 OpenLoop 自身工作区成立：用户项目工作区里说「源码过旧」是纯噪音
            if (!IsOwnWorkspace(workspace)) return lines;

            if (facts.SourceState == SourceState.Older)
                lines.Add($"源码版本 {facts.SourceVersion} 低于运行中的二进制 {facts.RunningVersion}：" +
                          "两条路都交给用户选——保持现状（能跑，但据此迭代出来的东西可能比运行版本旧），" +
                          "或以当前二进制为参考自愈补源码（反编译现有 exe 补足缺的部分，会消耗大量 token）。" +
                          "第二条交给 Loop 会话调 SelfHealSources 生成 selfheal-report.md（只出报告、不改源码），" +
                          "按报告确认确实缺哪段再补；先 git pull，上游有更新就不要用反编译产物覆盖。" +
                          "先把这两条讲清楚、等用户拍板，不要自己动手反编译。");
            if (actionable) return lines;

            if (facts.SourceUnavailable)
                lines.Add("源码仓库拉不下来（" + facts.SourceDetail + "）：二进制照常运行，不要反复重试拉取；" +
                          "迭代相关操作会在窗口里给出同样的说明。");
            if (facts.PushBlocked)
                lines.Add("仓库推不出去（" + facts.PushDetail + "）：迭代窗口里的「提交并推送」只会本地提交。" +
                          "提示用户把本地仓库提交到自己的远程仓库（或 fork 后由 Loop 改 components.json 的 url）。");
            return lines;
        }
    }
}
