using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Eval
{
    /// <summary>
    /// 缺号自愈（docs/DESIGN-HARNESS-EVOLUTION.md §4.3）：打开账本时扫引用——
    /// 活跃指针（Ledger.EnsureCurrentPointer 已处理）、候选 parent、评估报告、verdict；
    /// 引用了不存在的版本文件的，删掉引用方（候选目录 / 报告目录这对可删的），verdict 为追加账本只记消息。
    /// 只在显式写入口调用（如 LoopService.LoadActivation），读路径不扫不写。
    /// </summary>
    public static class EvalSelfHeal
    {
        public sealed class Result
        {
            public List<string> Removed { get; } = [];
            public List<string> Messages { get; } = [];
            public bool Changed => Removed.Count > 0;
        }

        public static Result Sweep(string workspace, TimeSpan? orphanGrace = null)
        {
            var result = new Result();
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return result;

            var ledger = Ledger.Open(workspace);
            var existing = ledger.Activations().Select(a => a.Version).ToHashSet();
            if (existing.Count == 0) return result;   // 一个版本都没有 = 未初始化，不扫

            // 候选：parentVersion 指向不存在的版本 → 删候选目录
            foreach (var meta in CandidateStore.List(workspace))
            {
                if (meta.ParentVersion == VersionNumber.None || existing.Contains(meta.ParentVersion)) continue;
                string dir = CandidateStore.CandidateDirectory(workspace, meta.Id);
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                    result.Removed.Add("candidate:" + meta.Id);
                    result.Messages.Add($"候选 {meta.Id} 引用了不存在的 parent v{meta.ParentVersion}，已清理");
                }
                catch (Exception ex)
                {
                    result.Messages.Add($"候选 {meta.Id} 引用缺失版本且清理失败：{ex.Message}");
                }
            }

            // 孤儿占位（F-b60241fb）：PrepareCandidate 先落 meta 再写 activation.json，中途失败/进程退出留下的
            // draft 只有 meta.json。超过宽限期还没补齐就清掉，否则 Latest 会把它选成 parent，整条线卡死在
            // 「该线最新候选文件缺失」。宽限期给正在生成的占位留出写 activation 的时间。
            TimeSpan grace = orphanGrace ?? TimeSpan.FromMinutes(10);
            foreach (var meta in CandidateStore.List(workspace))
            {
                if (!CandidateStore.IsOrphanPlaceholder(workspace, meta)) continue;
                if (DateTimeOffset.TryParse(meta.CreatedAt, out var created)
                    && DateTimeOffset.UtcNow - created < grace) continue;
                string dir = CandidateStore.CandidateDirectory(workspace, meta.Id);
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                    result.Removed.Add("candidate:" + meta.Id);
                    result.Messages.Add($"候选 {meta.Id} 只有 meta.json 没有 activation.json（生成中断的占位），已清理");
                }
                catch (Exception ex)
                {
                    result.Messages.Add($"候选 {meta.Id} 是孤儿占位且清理失败：{ex.Message}");
                }
            }

            // 评估报告：BaselineVersion 指向不存在的版本 → 删报告目录。
            // CandidateVersion 是候选预配目标号，采纳前本来就没有 defs 文件，不按现存版本校验。
            foreach (var report in EvalReportStore.List(workspace))
            {
                bool badBaseline = report.BaselineVersion != VersionNumber.None && !existing.Contains(report.BaselineVersion);
                if (!badBaseline) continue;
                string dir = EvalReportStore.FullDirectory(workspace, report);
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                    result.Removed.Add("report:" + report.Id);
                    result.Messages.Add($"报告 {report.Id} 引用了不存在的基线版本 v{report.BaselineVersion}，已清理");
                }
                catch (Exception ex)
                {
                    result.Messages.Add($"报告 {report.Id} 引用缺失版本且清理失败：{ex.Message}");
                }
            }

            // verdict 是追加账本不能删行：只记消息（基线/结果版本不存在）
            foreach (var verdict in ledger.Verdicts())
            {
                bool badResult = verdict.ResultVersion != VersionNumber.None && !existing.Contains(verdict.ResultVersion);
                bool badBaseline = verdict.BaselineVersion != VersionNumber.None && !existing.Contains(verdict.BaselineVersion);
                if (!badResult && !badBaseline) continue;
                result.Messages.Add($"裁决 {verdict.Id} 引用了不存在的版本（基线 v{verdict.BaselineVersion}，结果 v{verdict.ResultVersion}）；账本只追加，未删行");
            }

            // 活跃指针悬空 → 回退现存最高号（写入口自愈）
            if (ledger.EnsureCurrentPointer())
            {
                result.Removed.Add("pointer");
                result.Messages.Add($"活跃指针悬空，已回退到现存最高版本 v{ledger.Current?.Version}");
            }

            return result;
        }
    }
}
