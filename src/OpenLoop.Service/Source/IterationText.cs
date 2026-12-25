using System.Globalization;
using System.Text.RegularExpressions;
using OpenLoop.Service.Config;

namespace OpenLoop.Service.Source
{
    /// <summary>
    /// 迭代进度、报告与计划文案的语言：跟设置里的界面语言（空 = 跟随系统），与壳的 Localization 同口径。
    /// Service 层没有 resx，这里用「中文原文 → 英文」规则表，在输出边界（进度行、报告、变更摘要、计划）统一翻译；
    /// 英文输出不匹配任何中文规则，重复调用无副作用。
    /// </summary>
    internal static class IterationText
    {
        private static bool? _cached;
        private static DateTime _cachedStamp;
        private static long _cachedLength = -1;

        /// <summary>测试用：固定语言判定；null = 按设置与系统语言。</summary>
        internal static bool? LanguageOverride { get; set; }

        internal static bool English
        {
            get
            {
                if (LanguageOverride.HasValue) return LanguageOverride.Value;
                string path = Path.Combine(AppSettings.GlobalDir, "settings.json");
                try
                {
                    var info = new FileInfo(path);
                    DateTime stamp = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
                    long length = info.Exists ? info.Length : -1;
                    if (_cached.HasValue && stamp == _cachedStamp && length == _cachedLength) return _cached.Value;
                    string lang = info.Exists ? AppSettings.Load().Language ?? "" : "";
                    if (string.IsNullOrWhiteSpace(lang))
                        lang = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "en" ? "en" : "zh";
                    _cached = lang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
                    _cachedStamp = stamp;
                    _cachedLength = length;
                    return _cached.Value;
                }
                catch
                {
                    return false;
                }
            }
        }

        internal static string T(string zh, string en) => English ? en : zh;

        /// <summary>版本图里的节点名与计划标签：中文名在英文界面下换成英文。</summary>
        internal static string Label(string label, bool? english = null) => (english ?? English)
            ? label switch
            {
                "Worker（A）" => "Worker (A)",
                "Loop（I）" => "Loop (I)",
                "壳" => "Shell",
                "Web 壳资产" => "Web shell assets",
                "openui 资产" => "openui assets",
                "TCF 资产" => "TCF assets",
                _ => label
            }
            : label;

        /// <summary>整段文本逐行翻译（保留缩进；英文/无匹配的行原样返回）。</summary>
        internal static string Localize(string text, bool? english = null)
        {
            if (!(english ?? English) || string.IsNullOrEmpty(text)) return text;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++) lines[i] = LocalizeLine(lines[i], english ?? true);
            return string.Join("\n", lines);
        }

        private static string LocalizeLine(string line, bool english)
        {
            int indent = 0;
            while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t')) indent++;
            string body = line[indent..];
            if (body.Length == 0) return line;
            foreach (var (pattern, eval) in Rules)
            {
                string next = pattern.Replace(body, eval);
                if (next != body) body = next;
            }
            return line[..indent] + body;
        }

        private static readonly List<(Regex Pattern, MatchEvaluator Eval)> Rules = BuildRules();

        private static List<(Regex, MatchEvaluator)> BuildRules()
        {
            var rules = new List<(Regex, MatchEvaluator)>();
            void Add(string pattern, Func<Match, string> eval) =>
                rules.Add((new Regex(pattern, RegexOptions.CultureInvariant), m => eval(m)));

            // ---- 报告结构行 ----
            Add(@"^版本 (.+) · (.+)$", m => $"Version {m.Groups[1].Value} · {m.Groups[2].Value}");
            Add(@"^结果：成功$", _ => "Result: success");
            Add(@"^结果：失败$", _ => "Result: failed");
            Add(@"^发布形态：(.+)$", m => $"Publish mode: {m.Groups[1].Value}");
            Add(@"^壳：已重启到新版本$", _ => "Shell: restarted on the new version");
            Add(@"^已自动回退到迭代前的版本$", _ => "Automatically rolled back to the pre-iteration version");
            Add(@"^本轮更新：$", _ => "Updated this round:");
            Add(@"^没有版本变化$", _ => "no version changes");
            Add(@"^(.+?) (\S+) → (\S+)（重编）$", m => $"{Label(m.Groups[1].Value)} {m.Groups[2].Value} → {m.Groups[3].Value} (rebuilt)");
            Add(@"^(.+?) (\S+) → (\S+)（升版）$", m => $"{Label(m.Groups[1].Value)} {m.Groups[2].Value} → {m.Groups[3].Value} (bumped)");
            Add(@"^步骤：共 (\d+) 步，成功 (\d+)、失败 (\d+)$", m => $"Steps: {m.Groups[1].Value} total, {m.Groups[2].Value} ok, {m.Groups[3].Value} failed");

            // ---- 计划行（plan ... | ...） ----
            Add(@"^plan (.+)$", m => "plan " + string.Join(" | ", m.Groups[1].Value.Split(" | ").Select(PlanItem)));

            // ---- 变更摘要 ----
            Add(@"^源码根不可用：(.+)$", m => $"Source root unavailable: {m.Groups[1].Value}");
            Add(@"^检查 <安装根>\\src\\openloop 是否存在，或用环境变量 OPENLOOP_SOURCE 指到源码工作树$",
                _ => @"Check that <install root>\src\openloop exists, or point OPENLOOP_SOURCE at the source worktree");
            Add(@"^工作树干净（按版本号判断）$", _ => "Worktree clean (judged by version)");
            Add(@"^未提交改动：(\d+) 个文件$", m => $"Uncommitted changes: {m.Groups[1].Value} file(s)");
            Add(@"^…另有 (\d+) 个$", m => $"…and {m.Groups[1].Value} more");
            Add(@"^最近提交：$", _ => "Recent commits:");

            // ---- 自检 / 包回退 / 资产同步 ----
            Add(@"提示：框架依赖形态的 A/I 需要本机安装 ASP\.NET Core 共享框架（Microsoft\.AspNetCore\.App，Puppet\.Core 的内建 Web 服务要用）；只装 \.NET Desktop Runtime 的机器会启动失败。改用「自带框架」或「本机 AOT」形态，或给目标机装上 ASP\.NET Core Runtime。",
                _ => "Note: framework-dependent A/I needs the ASP.NET Core shared framework (Microsoft.AspNetCore.App, used by Puppet.Core's built-in web server); machines with only the .NET Desktop Runtime will fail to start. Use \"Self-contained\" or \"Native AOT\", or install the ASP.NET Core Runtime on the target machine.");
            Add(@"（本机未检测到该共享框架）", _ => " (shared framework not found on this machine)");
            Add(@"^最新版编不过，退回参考版本：(.+)$", m => $"Latest version failed to build; falling back to the reference version: {m.Groups[1].Value}");
            Add(@"^已同步 openui 技能 (\d+) 个文件到 (.+)$", m => $"Synced {m.Groups[1].Value} openui skill file(s) to {m.Groups[2].Value}");
            Add(@"^已同步 TCF 预览资产 (\d+) 个文件到 (.+)$", m => $"Synced {m.Groups[1].Value} TCF preview asset file(s) to {m.Groups[2].Value}");

            // ---- 回退与重启 ----
            Add(@"^没有换过版本，无需回退$", _ => "No version was swapped; nothing to roll back");
            Add(@"^存档目录缺少可执行文件：(.+)$", m => $"Archive directory is missing the executable: {m.Groups[1].Value}");
            Add(@"^已装回 backends（(.+?)，旧文件备份 (.+?)）$", m => $"Restored backends ({m.Groups[1].Value}, old files backed up to {m.Groups[2].Value})");
            Add(@"^装回 backends 失败：(.+)$", m => $"Failed to restore backends: {m.Groups[1].Value}");
            Add(@"^结束旧进程失败（pid (\d+)）：(.+)$", m => $"Failed to stop the old process (pid {m.Groups[1].Value}): {m.Groups[2].Value}");
            Add(@"^已退回 (.+) 并重启（(.+)）$", m => $"Rolled back to {m.Groups[1].Value} and restarted ({m.Groups[2].Value})");
            Add(@"^pid=(\d+) 报的是 (.+?)，不是 (.+?)（安装没生效）$", m => $"pid={m.Groups[1].Value} reports {m.Groups[2].Value}, not {m.Groups[3].Value} (the install did not take effect)");
            Add(@"^(\d+)s 内没等到新进程（壳会按更新单回退）$", m => $"No new process within {m.Groups[1].Value}s (the shell rolls back from the update request)");
            Add(@"^(\d+) 分钟内 A 没回音$", m => $"No reply from A within {m.Groups[1].Value} minute(s)");
            Add(@"^I 已是 (.+?)，跳过重复发布$", m => $"I is already {m.Groups[1].Value}; skipping the duplicate publish");
            Add(@"^已登记并重启 I（(.+?)）：(.+)$", m => $"Staged and restarted I ({m.Groups[1].Value}): {m.Groups[2].Value}");

            // ---- 构建 / 发布细节 ----
            Add(@"^找不到 (.+)$", m => $"Not found: {m.Groups[1].Value}");
            Add(@"^工作树曾在外部变动，等待稳定后重编：(.+)$", m => $"The worktree changed externally; waited for it to settle and rebuilt: {m.Groups[1].Value}");
            Add(@"^没有产物 (.+)$", m => $"No output artifact: {m.Groups[1].Value}");
            Add(@"^写清单失败：(.+)$", m => $"Failed to write the manifest: {m.Groups[1].Value}");
            Add(@"^worker 未运行$", _ => "worker is not running");
            Add(@"^缺少 bus\.key$", _ => "bus.key is missing");
            Add(@"^无法启动 (.+)$", m => $"Cannot start {m.Groups[1].Value}");
            Add(@"^协议号不一致，两边一起升级$", _ => "Protocol version mismatch; upgrade both sides together");
            Add(@"^协议号不一致（包 (.+?)，本进程 (.+?)），两边一起升级$", m => $"Protocol version mismatch (package {m.Groups[1].Value}, this process {m.Groups[2].Value}); upgrade both sides together");
            Add(@"^目录无效$", _ => "Invalid directory");
            Add(@"^缺少可执行文件：(.+)$", m => $"Missing executable: {m.Groups[1].Value}");
            Add(@"^sha256 不匹配$", _ => "sha256 mismatch");

            // ---- 迭代服务状态 ----
            Add(@"^已有迭代在跑$", _ => "An iteration is already running");
            Add(@"^还没有计划：先算一次计划$", _ => "No plan yet: generate a plan first");
            Add(@"^失败，回退到迭代前的版本…$", _ => "Failed; rolling back to the pre-iteration version…");
            Add(@"^已取消$", _ => "Cancelled");
            Add(@" 没有结果$", _ => " no result");
            Add(@"^回退：完成$", _ => "Rollback: done");
            Add(@"^回退：未全部成功$", _ => "Rollback: not fully successful");
            Add(@"^换 I 后没拿到成功结果$", _ => "No successful result after updating I");
            Add(@"^等迭代结果超时$", _ => "Timed out waiting for the iteration result");
            Add(@"^上游有更新，请先更新源码。$", _ => "Upstream has updates; update the source first.");
            Add(@"^源码 (\S+) 低于运行版本 (\S+)：可以保持现状继续用本地代码迭代，也可以让 Loop 以当前二进制为参考自愈补源码（反编译现有 exe，会消耗大量 token）。$",
                m => $"Source {m.Groups[1].Value} is older than the running version {m.Groups[2].Value}: keep the current state and iterate with the local code, or let Loop rebuild the missing source against the current binary (decompiling the exe costs a lot of tokens).");
            Add(@"^工作树有未提交改动（不是本轮版本文件）：(.+?)。无窗口迭代不发这些改动，请用窗口版确认后再跑。$",
                m => $"The worktree has uncommitted changes (not this round's version files): {m.Groups[1].Value}. A windowless iteration does not ship them; confirm in the window version first.");

            // ---- 只换壳与计划备注 ----
            Add(@"^本轮不换：(.+)$", m => $"Not updated this round: {m.Groups[1].Value}");
            Add(@"^FAIL 只换壳：(.+)$", m => $"FAIL shell only: {m.Groups[1].Value}");
            Add(@"^壳已发布但没切过去：(.+)$", m => $"The shell was published but not switched: {m.Groups[1].Value}");
            Add(@"^只为接手 I 的更新而重启$", _ => "Restarting only to take over the I update");
            Add(@"^先换 A，由它接管 I 的更新$", _ => "Swap A first; it takes over the I update");
            Add(@"^由启动后的 A 更新$", _ => "Updated by A after it starts");
            Add(@"^最后重启，会退出界面$", _ => "Restarted last; the UI exits");
            Add(@"^被引用的库，随依赖方一起重编$", _ => "Referenced library; rebuilt together with its dependents");
            Add(@"^组件仓库，版本号由 I 一并维护$", _ => "Component repository; I maintains its version too");
            Add(@"^origin 是 fork（(.+?)）：推送走该地址，清单里仍是 (.+)$", m => $"origin is a fork ({m.Groups[1].Value}): pushes go there, while the manifest still lists {m.Groups[2].Value}");

            // ---- 环境自足 / 推送 / 源码细节（确认窗口的进度框直接显示这些字段） ----
            Add(@"^没有配置远端（origin）$", _ => "No remote (origin) configured");
            Add(@"^push --dry-run 超过 (\d+) 秒没连上 (.+?)，多半是网络或代理问题——推送权限这次没验证，不代表没有权限$",
                m => $"push --dry-run could not reach {m.Groups[2].Value} within {m.Groups[1].Value}s — usually a network or proxy problem; push permission was not verified this time, which does not mean you lack permission");
            Add(@"^origin 指向官方仓库 (.+?)，非作者没有推送权限（(.+?)）$",
                m => $"origin points to the official repository {m.Groups[1].Value}; non-authors have no push permission ({m.Groups[2].Value})");
            Add(@"^没有配置远端：只能本地提交；要推送请先在远程建仓库并把 origin 指过去$",
                _ => "No remote configured: commits stay local; to push, create a remote repository and point origin at it");
            Add(@"^读不到源码版本$", _ => "Cannot read the source version");
            Add(@"^读不到提交号$", _ => "Cannot read the commit id");
            Add(@"^克隆失败：(.+)$", m => $"Clone failed: {m.Groups[1].Value}");

            // ---- 包版本备注与分隔符 ----
            Add(@"（参考 ([^）]+)）", m => $" (reference {m.Groups[1].Value})");
            Add(@"；", _ => "; ");
            return rules;
        }

        private static string PlanItem(string item)
        {
            Match match = Regex.Match(item, @"^(.+?) (\S+)→(\S+) (升版|不变)$", RegexOptions.CultureInvariant);
            if (!match.Success) return item;
            return $"{Label(match.Groups[1].Value)} {match.Groups[2].Value}→{match.Groups[3].Value} "
                + (match.Groups[4].Value == "升版" ? "bump" : "unchanged");
        }
    }
}
