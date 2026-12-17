using System.Text;
using System.Text.Json;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Loop
{
    public sealed class EvalReportTask
    {
        public string Id { get; set; }
        public string Fingerprint { get; set; }
        public bool BaselinePassed { get; set; }
        public bool CandidatePassed { get; set; }
        public int BaselineSteps { get; set; }
        public int CandidateSteps { get; set; }
        public decimal? BaselineCost { get; set; }
        public decimal? CandidateCost { get; set; }
        public string BaselineDetail { get; set; }
        public string CandidateDetail { get; set; }
        public string BaselineEvidence { get; set; }
        public string CandidateEvidence { get; set; }
    }

    /// <summary>
    /// 一次评估的持久化结果（docs/DESIGN-HARNESS-EVOLUTION.md §7.1）：
    /// 旧 Gate 的逐题对比（Tasks[]）保留兼容；真实任务评测用 Kind=task-eval + CaseId/CandidateId + 逐维度对比 + issues。
    /// </summary>
    public sealed class EvalReport
    {
        public string Id { get; set; }
        public string At { get; set; }
        public string Binary { get; set; }

        /// <summary>gate（旧 Gate，历史记录）/ task-eval（真实任务评测，§6.6）。</summary>
        public string Kind { get; set; } = "gate";
        public string CaseId { get; set; }
        public string CandidateId { get; set; }

        public VersionNumber BaselineVersion { get; set; }
        public VersionNumber? CandidateVersion { get; set; }
        public bool Adopted { get; set; }
        public string Reason { get; set; }
        public int BaselinePassed { get; set; }
        public int CandidatePassed { get; set; }
        public int Total { get; set; }
        public decimal? Cost { get; set; }
        public bool BuildOk { get; set; } = true;
        public string BuildDetail { get; set; }
        public IReadOnlyList<ConformanceItem> Conformance { get; set; } = [];
        public List<EvalReportTask> Tasks { get; set; } = [];

        /// <summary>valid / invalid（附 InvalidReason）。旧记录为空按 valid 看。</summary>
        public string Status { get; set; } = "valid";
        public string InvalidReason { get; set; }

        /// <summary>A 面源轮次会话 / B 面评测会话 id（评测报告可打开两会话）。</summary>
        public EvalSessions Sessions { get; set; } = new();

        /// <summary>逐维度对比（统计 + diff 摘要 + 评语）与胜者（A 胜/B 胜/平）。</summary>
        public List<EvalDimension> Dimensions { get; set; } = [];
        public string Winner { get; set; }

        /// <summary>评测中发现的 harness 问题（write-back findings 的 id）。</summary>
        public List<string> Issues { get; set; } = [];

        /// <summary>相对工作区的报告目录，例如 eval/reports/r-...。</summary>
        public string DirectoryPath { get; set; }
    }

    public sealed class EvalSessions
    {
        /// <summary>源轮次会话（Worker A）。</summary>
        public string A { get; set; }
        public int Turn { get; set; }

        /// <summary>B 面评测会话（沙箱 Worker）。</summary>
        public string B { get; set; }
    }

    /// <summary>肩并肩对比的一个维度：基线 / 候选 / 差值与评语。</summary>
    public sealed class EvalDimension
    {
        public string Name { get; set; }
        public string Baseline { get; set; }
        public string Candidate { get; set; }
        public string Delta { get; set; }
        public string Note { get; set; }
    }

    /// <summary><workspace>/.openloop/eval/reports/&lt;id&gt;/{report.json,report.md}。</summary>
    public static class EvalReportStore
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string Root(string workspace)
            => Path.Combine(workspace, ".openloop", "eval", "reports");

        public static EvalReport Save(string workspace, EvalReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            report.Id = string.IsNullOrWhiteSpace(report.Id) ? NewId() : report.Id;
            report.At = string.IsNullOrWhiteSpace(report.At) ? DateTimeOffset.UtcNow.ToString("O") : report.At;
            report.Total = report.Tasks.Count;

            string dir = Path.Combine(Root(workspace), report.Id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "report.json"),
                JsonSerializer.Serialize(report, Json), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, "report.md"), RenderMarkdown(report), new UTF8Encoding(false));

            report.DirectoryPath = Path.GetRelativePath(workspace, dir).Replace('\\', '/');
            OpenLoop.Core.Store.StateWriteNotify.Raise(workspace, "eval-report");
            return report;
        }

        public static IReadOnlyList<EvalReport> List(string workspace)
        {
            string root = Root(workspace);
            if (!Directory.Exists(root)) return [];
            var list = new List<EvalReport>();
            foreach (string dir in Directory.GetDirectories(root).OrderByDescending(d => d, StringComparer.Ordinal))
            {
                string file = Path.Combine(dir, "report.json");
                if (!File.Exists(file)) continue;
                try
                {
                    var report = JsonSerializer.Deserialize<EvalReport>(File.ReadAllText(file, Encoding.UTF8), Json);
                    if (report == null) continue;
                    report.DirectoryPath = Path.GetRelativePath(workspace, dir).Replace('\\', '/');
                    list.Add(report);
                }
                catch
                {
                    // 坏报告跳过，不阻塞列表。
                }
            }
            return list;
        }

        /// <summary>某候选的有效 task-eval 报告（按时间倒序）。</summary>
        public static List<EvalReport> ForCandidate(string workspace, string candidateId)
            => ForCandidate(List(workspace), candidateId);

        /// <summary>同上，从已读出的报告列表里筛（循环里按候选统计时先 List 一次，别每个候选都全量反序列化）。</summary>
        public static List<EvalReport> ForCandidate(IEnumerable<EvalReport> all, string candidateId)
            => (all ?? [])
                .Where(r => r != null && r.Kind == "task-eval"
                            && string.Equals(r.CandidateId, candidateId, StringComparison.OrdinalIgnoreCase)
                            && (r.Status ?? "valid") == "valid")
                .OrderByDescending(r => r.At, StringComparer.Ordinal)
                .ToList();

        public static string FullDirectory(string workspace, EvalReport report)
            => Path.Combine(workspace, (report.DirectoryPath ?? "").Replace('/', Path.DirectorySeparatorChar));

        private static string NewId()
            => "r-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];

        private static string RenderMarkdown(EvalReport report)
        {
            var sb = new StringBuilder();
            sb.Append("# 评估报告 ").Append(report.Id).AppendLine();
            sb.AppendLine();
            sb.Append("- 时间：").AppendLine(report.At ?? "");
            if (report.Kind == "task-eval")
            {
                sb.Append("- 类型：真实任务评测（case ").Append(report.CaseId ?? "—")
                  .Append("，候选 ").Append(report.CandidateId ?? "—").AppendLine("）");
                sb.Append("- 胜者：").AppendLine(report.Winner ?? "—");
                sb.Append("- 状态：").Append(report.Status ?? "valid")
                  .AppendLine(string.IsNullOrWhiteSpace(report.InvalidReason) ? "" : "（" + report.InvalidReason + "）");
                sb.Append("- 基线 v").Append(report.BaselineVersion)
                  .Append(" · 候选 v").Append(report.CandidateVersion?.ToString() ?? "—").AppendLine();
                if (report.Dimensions.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("## 肩并肩对比");
                    sb.AppendLine();
                    sb.AppendLine("| 维度 | 基线 | 候选 | Δ | 评语 |");
                    sb.AppendLine("|---|---|---|---|---|");
                    foreach (var d in report.Dimensions)
                        sb.Append("| ").Append(d.Name).Append(" | ").Append(d.Baseline ?? "—")
                          .Append(" | ").Append(d.Candidate ?? "—").Append(" | ").Append(d.Delta ?? "—")
                          .Append(" | ").Append((d.Note ?? "").Replace("|", "/")).AppendLine(" |");
                }
                if (report.Issues.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("## 发现的问题");
                    sb.AppendLine();
                    foreach (string issue in report.Issues) sb.Append("- ").AppendLine(issue);
                }
                sb.AppendLine();
                sb.AppendLine("## 理由");
                sb.AppendLine();
                sb.AppendLine(report.Reason ?? "");
                return sb.ToString();
            }

            sb.Append("- 结论：").AppendLine(report.Adopted
                ? $"采纳 v{report.CandidateVersion}"
                : $"保留 v{report.BaselineVersion}");
            sb.Append("- 通过：").Append("基线 ").Append(report.BaselinePassed)
              .Append('/').Append(report.Total)
              .Append("，候选 ").Append(report.CandidatePassed)
              .Append('/').Append(report.Total).AppendLine();
            sb.Append("- 成本：").AppendLine(report.Cost?.ToString("0.0000") ?? "—");
            sb.Append("- 二进制：").AppendLine(report.Binary ?? "—");
            sb.AppendLine();
            sb.AppendLine("## 理由");
            sb.AppendLine();
            sb.AppendLine(report.Reason ?? "");
            sb.AppendLine();

            if (!report.BuildOk)
            {
                sb.AppendLine("## 构建未通过");
                sb.AppendLine();
                sb.AppendLine(report.BuildDetail ?? "");
                sb.AppendLine();
            }

            sb.AppendLine("## 逐题对比");
            sb.AppendLine();
            sb.AppendLine("| 题目 | 基线 | 候选 | 基线步数 | 候选步数 |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var task in report.Tasks)
            {
                sb.Append("| ").Append(task.Id)
                  .Append(" | ").Append(task.BaselinePassed ? "通过" : "失败")
                  .Append(" | ").Append(task.CandidatePassed ? "通过" : "失败")
                  .Append(" | ").Append(task.BaselineSteps)
                  .Append(" | ").Append(task.CandidateSteps)
                  .AppendLine(" |");
            }
            sb.AppendLine();

            sb.AppendLine("## 证据");
            sb.AppendLine();
            foreach (var task in report.Tasks)
            {
                sb.Append("- ").Append(task.Id).Append("：基线 ").AppendLine(task.BaselineEvidence ?? "—");
                sb.Append("  候选 ").AppendLine(task.CandidateEvidence ?? "—");
                if (!string.IsNullOrWhiteSpace(task.BaselineDetail) || !string.IsNullOrWhiteSpace(task.CandidateDetail))
                {
                    sb.Append("  基线说明：").AppendLine(task.BaselineDetail ?? "—");
                    sb.Append("  候选说明：").AppendLine(task.CandidateDetail ?? "—");
                }
            }
            return sb.ToString();
        }
    }
}
