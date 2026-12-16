using System.Text;
using System.Text.RegularExpressions;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Eval
{
    /// <summary>
    /// 真实任务评测（case）的资格判定（docs/DESIGN-HARNESS-EVOLUTION.md §6.1）：
    /// 只对 Worker 会话、只在 HarnessMode.Eval；无交互、正常收尾、工具白名单、非评测会话、有起点快照。
    /// </summary>
    public static class EvalEligibility
    {
        /// <summary>工具白名单：内置文件工具 + 只读 WebFetch + 生图 + LoopApp。</summary>
        public static readonly IReadOnlySet<string> AllowedTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ReadFile", "WriteFile", "EditFile", "ListDir", "Grep",
            "WebFetch", "image_generate", "image_edit", "LoopApp"
        };

        /// <summary>工具行形如「 >> Name[args] · 3ms」（原生调用带「 > 」前缀）；取出全部工具名。</summary>
        private static readonly Regex ToolLine = new(@"^\s*>>\s*(?:>\s*)?([A-Za-z_][A-Za-z0-9_]*)\s*\[", RegexOptions.Multiline);

        public static IEnumerable<string> ToolNames(string toolLines)
        {
            if (string.IsNullOrWhiteSpace(toolLines)) yield break;
            foreach (Match match in ToolLine.Matches(toolLines))
                yield return match.Groups[1].Value;
        }

        public static bool ToolWhitelistOk(string toolLines, out string offending)
        {
            offending = null;
            foreach (string name in ToolNames(toolLines))
            {
                if (!AllowedTools.Contains(name))
                {
                    offending = name;
                    return false;
                }
            }
            return true;
        }

        /// <summary>一轮是否可作考题；不可时 reason 给出原因（给人看）。</summary>
        public static bool Check(
            string workspace, string outcome, bool notice, string noticeKind,
            string toolLines, bool hasPrompts, bool evalSession, string checkpoint, out string reason)
            => Check(HarnessMode.IsEval(workspace), outcome, notice, noticeKind,
                toolLines, hasPrompts, evalSession, checkpoint, out reason);

        /// <summary>同上，评测模式由调用方先判好（快照逐轮判资格时别每轮都读 harness.json）。</summary>
        public static bool Check(
            bool evalMode, string outcome, bool notice, string noticeKind,
            string toolLines, bool hasPrompts, bool evalSession, string checkpoint, out string reason)
        {
            reason = null;
            if (!evalMode) { reason = "当前不是 A/B 评测模式"; return false; }
            if (evalSession) { reason = "评测会话不触发征询"; return false; }
            if (notice || !string.IsNullOrWhiteSpace(noticeKind)) { reason = "宿主提示/协作轮不算考题"; return false; }
            if (outcome != "ok") { reason = $"本轮收尾不是 ok（{outcome}）"; return false; }
            if (hasPrompts) { reason = "本轮有审批/确认交互"; return false; }
            if (string.IsNullOrWhiteSpace(checkpoint)) { reason = "本轮没有起点快照"; return false; }
            if (!ToolWhitelistOk(toolLines, out string offending))
            {
                reason = $"本轮调用了白名单外的工具：{offending}";
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// 评测快照 ref 与清理（docs/DESIGN-HARNESS-EVOLUTION.md §6.2 / §11 EvalStore + EvalCleanup）：
    /// <c>refs/openloop/eval/&lt;sessionId&gt;-&lt;turnIndex&gt;-start|end</c>；时间窗清理；历史 <c>refs/openloop/&lt;stamp&gt;</c> 清理。
    /// </summary>
    public static class EvalStore
    {
        public const string RefPrefix = "refs/openloop/eval/";
        public const string HistoryPrefix = "refs/openloop/";
        public const int DefaultSnapshotDays = 7;
        public const int DefaultKeepHistory = 200;

        public static string StartRef(string sessionId, int turnIndex)
            => $"{RefPrefix}{sessionId}-{turnIndex}-start";

        public static string EndRef(string sessionId, int turnIndex)
            => $"{RefPrefix}{sessionId}-{turnIndex}-end";

        /// <summary>该轮终点快照的 ref 是否仍在（图标按「快照 ref 存活」实时算）。</summary>
        public static bool RefExists(string workspace, string refName)
            => Snapshots.RefExists(workspace, refName);

        /// <summary>
        /// ref 创建时间索引（<c>.openloop/eval/ref-times.json</c>）：ref 名 → UTC ISO 时间。
        /// 不能靠 ref 文件 mtime：<c>git pack-refs</c> 会把 ref 打进 packed-refs，mtime 全部变成打包时刻，
        /// 过期 ref 会被误判为新鲜而永不清理（F-5b68999f）。
        /// </summary>
        public static string TimesPath(string workspace)
            => Path.Combine(workspace, ".openloop", "eval", "ref-times.json");

        public static Dictionary<string, string> ReadTimes(string workspace)
        {
            try
            {
                string path = TimesPath(workspace);
                if (!File.Exists(path)) return new(StringComparer.Ordinal);
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                           File.ReadAllText(path, Encoding.UTF8))
                       ?? new(StringComparer.Ordinal);
            }
            catch
            {
                return new(StringComparer.Ordinal);
            }
        }

        /// <summary>pin 一个 eval ref 并记下创建时间（原子写索引）。</summary>
        public static bool Pin(string workspace, string refName, string tree)
        {
            if (!Snapshots.Pin(workspace, refName, tree)) return false;
            try
            {
                lock (TimeGate)
                {
                    var times = ReadTimes(workspace);
                    times[refName] = DateTime.UtcNow.ToString("O");
                    string path = TimesPath(workspace);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                    File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(times,
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                    File.Move(temp, path, true);
                }
            }
            catch
            {
            }
            return true;
        }

        private static readonly object TimeGate = new();

        private static void WriteTimes(string workspace, Dictionary<string, string> times)
        {
            try
            {
                string path = TimesPath(workspace);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(times,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            catch
            {
            }
        }

        /// <summary>扫所有 <c>refs/openloop/eval/</c> 下的 ref（名字 → tree）。</summary>
        public static List<(string Ref, string Tree)> ListEvalRefs(string workspace)
            => Snapshots.ListRefs(workspace, RefPrefix);

        /// <summary>历史 <c>refs/openloop/&lt;stamp&gt;</c>（不含 eval/ 与 pre-restore-）。</summary>
        public static List<(string Ref, string Tree)> ListHistoryRefs(string workspace)
            => Snapshots.ListRefs(workspace, HistoryPrefix)
                .Where(r => !r.Ref.StartsWith(RefPrefix, StringComparison.Ordinal)
                            && !r.Ref.StartsWith(HistoryPrefix + "pre-restore-", StringComparison.Ordinal))
                .ToList();

        /// <summary>
        /// 清理过期 eval 快照 ref：保留被 case 引用（起点/终点 tree）的，以及创建时间索引（<see cref="TimesPath"/>）
        /// 里落在时间窗内的；索引缺失的旧 ref（无法得知创建时间）按过期处理。其余用 <c>git update-ref -d</c> 删除。
        /// 返回删除的 ref 名。
        /// </summary>
        public static List<string> CleanupEvalRefs(string workspace, int snapshotDays, DateTime? nowUtc = null)
        {
            lock (TimeGate)
            {
                return CleanupEvalRefsCore(workspace, snapshotDays, nowUtc);
            }
        }

        private static List<string> CleanupEvalRefsCore(string workspace, int snapshotDays, DateTime? nowUtc)
        {
            var keepTrees = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in EvalCaseStore.List(workspace))
            {
                if (!string.IsNullOrWhiteSpace(item.StartTree)) keepTrees.Add(item.StartTree);
                if (!string.IsNullOrWhiteSpace(item.EndTree)) keepTrees.Add(item.EndTree);
            }

            DateTime now = nowUtc ?? DateTime.UtcNow;
            var cutoff = TimeSpan.FromDays(Math.Max(0, snapshotDays));
            var times = ReadTimes(workspace);
            var removed = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (refName, tree) in ListEvalRefs(workspace))
            {
                seen.Add(refName);
                if (keepTrees.Contains(tree)) continue;
                // 优先用索引里的创建时间；索引缺失（旧 ref）按过期处理：
                // ref 文件/ packed-refs 的 mtime 在 git pack-refs 后全部变成打包时刻，信它会永不清理（F-5b68999f）；
                // 被 case 引用的 tree 上面已跳过，未索引的旧 ref 早清比永留安全。
                DateTime at = times.TryGetValue(refName, out string iso) && DateTime.TryParse(iso, out var parsed)
                    ? parsed.ToUniversalTime()
                    : DateTime.MinValue;
                if (now - at < cutoff) continue;
                if (Snapshots.DeleteRef(workspace, refName))
                {
                    removed.Add(refName);
                    times.Remove(refName);
                }
            }
            // 索引里残留已不存在的 ref 条目一并剪掉（避免索引无限增长）
            bool pruned = false;
            foreach (string key in times.Keys.ToList())
            {
                if (seen.Contains(key)) continue;
                times.Remove(key);
                pruned = true;
            }
            if (removed.Count > 0 || pruned) WriteTimes(workspace, times);
            return removed;
        }

        /// <summary>
        /// 清理历史 <c>refs/openloop/&lt;stamp&gt;</c>：保留被任何会话轮次 Checkpoint 引用的 + 最近 keep 个未被引用的；
        /// 其余删除。返回删除的 ref 名。
        /// </summary>
        public static List<string> CleanupHistoryRefs(string workspace, IEnumerable<string> referencedTrees, int keep = DefaultKeepHistory)
        {
            var referenced = new HashSet<string>(referencedTrees ?? [], StringComparer.Ordinal);
            var history = ListHistoryRefs(workspace)
                .OrderByDescending(r => r.Ref, StringComparer.Ordinal)
                .ToList();
            int kept = 0;
            var removed = new List<string>();
            foreach (var (refName, tree) in history)
            {
                if (referenced.Contains(tree)) continue;
                if (kept < Math.Max(0, keep)) { kept++; continue; }
                if (Snapshots.DeleteRef(workspace, refName)) removed.Add(refName);
            }
            return removed;
        }
    }

    /// <summary>B 面沙箱（docs/DESIGN-HARNESS-EVOLUTION.md §6.5）：把起点的 git tree 还原到独立目录。</summary>
    public static class EvalSandbox
    {
        public static string Root(string workspace)
            => Path.Combine(workspace, ".openloop", "eval", "sandboxes");

        public static string PathFor(string workspace, string caseId)
            => Path.Combine(Root(workspace), caseId ?? "");

        /// <summary>
        /// 用起点 tree 还原出一个沙箱工作区（git read-tree + checkout-index --prefix 到独立目录，不碰真实工作区）。
        /// 失败返回 null。
        /// </summary>
        public static string Create(string workspace, string caseId, string tree)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(tree)) return null;
            string dir = PathFor(workspace, caseId);
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                Directory.CreateDirectory(dir);
                return Snapshots.ExportTree(workspace, tree, dir) ? dir : null;
            }
            catch
            {
                return null;
            }
        }

        public static bool Delete(string workspace, string caseId)
        {
            try
            {
                string dir = PathFor(workspace, caseId);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
