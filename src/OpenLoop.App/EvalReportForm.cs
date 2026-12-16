using System.Diagnostics;
using System.Text;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// 评估报告页（docs/DESIGN-HARNESS-EVOLUTION.md §7.2）：左侧按时间倒序的列表（可按候选筛选），
    /// 右侧结论 + 肩并肩对比表 + 逐项明细 + issues + 「采纳该候选为新基线」；
    /// 候选维度汇总按候选聚合胜/负/平与样本数。
    /// </summary>
    internal sealed partial class EvalReportForm : Form
    {
        private readonly string _workspace;
        private List<EvalReport> _reports = [];
        private string _candidateFilter = "";

        public EvalReportForm(string workspace)
        {
            _workspace = workspace;
            InitializeComponent();
            Icon = UiIcons.App;
            RefreshList();
        }

        private EvalReport Selected => (_lstReports.SelectedItem as ReportItem)?.Report;

        private void RefreshList()
        {
            var all = EvalReportStore.List(_workspace).ToList();
            _reports = string.IsNullOrEmpty(_candidateFilter)
                ? all
                : all.Where(r => string.Equals(r.CandidateId, _candidateFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            _lstReports.Items.Clear();
            foreach (var report in _reports)
                _lstReports.Items.Add(new ReportItem(report));
            if (_lstReports.Items.Count > 0) _lstReports.SelectedIndex = 0;
            else
            {
                _txtPreview.Text = Localization.T("ReportsEmpty");
                _btnOpenFolder.Enabled = false;
            }
            RefreshSummary(all);
        }

        private void RefreshSummary(List<EvalReport> all)
        {
            var taskEvals = all.Where(r => r.Kind == "task-eval").ToList();
            if (taskEvals.Count == 0)
            {
                _lblSummary.Text = "";
                return;
            }
            var lines = new List<string>();
            foreach (var group in taskEvals.GroupBy(r => r.CandidateId ?? "").OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                int wins = 0, losses = 0, ties = 0;
                foreach (var r in group)
                {
                    if ((r.Status ?? "valid") != "valid") continue;
                    string w = (r.Winner ?? "").Trim().ToLowerInvariant();
                    if (w == "b") wins++;
                    else if (w == "a") losses++;
                    else ties++;
                }
                string sample = group.Count() < 5 ? Localization.T("EvalSampleInsufficient") : "";
                lines.Add($"{group.Key} · 胜 {wins} / 负 {losses} / 平 {ties} · 有效 {group.Count()} {sample}");
            }
            _lblSummary.Text = string.Join("\n", lines);
        }

        private void OnReportSelected(object sender, EventArgs e)
        {
            var report = Selected;
            _btnOpenFolder.Enabled = report != null;
            _btnAdopt.Enabled = report != null
                && report.Kind == "task-eval"
                && !string.IsNullOrEmpty(report.CandidateId)
                && (report.Status ?? "valid") == "valid";
            if (report == null) return;

            string dir = EvalReportStore.FullDirectory(_workspace, report);
            string markdown = Path.Combine(dir, "report.md");
            _txtPreview.Text = File.Exists(markdown)
                ? File.ReadAllText(markdown, Encoding.UTF8)
                : Format(report);
            _lblStatus.Text = report.DirectoryPath ?? "";
        }

        private static string Format(EvalReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Localization.T("报告: ") + report.Id);
            sb.AppendLine(Localization.T("时间: ") + report.At);
            if (report.Kind == "task-eval")
            {
                sb.AppendLine(Localization.T("类型: 真实任务评测") + " · case " + report.CaseId + " · 候选 " + report.CandidateId);
                sb.AppendLine(Localization.T("胜者: ") + (report.Winner ?? "—"));
                sb.AppendLine(Localization.T("状态: ") + (report.Status ?? "valid")
                              + (string.IsNullOrWhiteSpace(report.InvalidReason) ? "" : "（" + report.InvalidReason + "）"));
                sb.AppendLine(Localization.T("基线: v") + report.BaselineVersion + " → 候选 v" + (report.CandidateVersion?.ToString() ?? "—"));
                sb.AppendLine();
                foreach (var d in report.Dimensions)
                    sb.AppendLine($"- {d.Name}: 基线 {d.Baseline} / 候选 {d.Candidate} / Δ {d.Delta} {d.Note}");
                if (report.Issues.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(Localization.T("发现的问题: "));
                    foreach (string issue in report.Issues) sb.AppendLine("- " + issue);
                }
                sb.AppendLine();
                sb.AppendLine(Localization.T("理由: ") + report.Reason);
                return sb.ToString();
            }

            sb.AppendLine(report.Adopted
                ? string.Format(Localization.T("EvalVerdictAdopted"), report.CandidateVersion)
                : string.Format(Localization.T("EvalVerdictKept"), report.BaselineVersion));
            sb.AppendLine(string.Format(Localization.T("EvalPassedLine"),
                report.BaselinePassed, report.Total, report.CandidatePassed, report.Total));
            sb.AppendLine(Localization.T("理由: ") + report.Reason);
            sb.AppendLine();
            foreach (var task in report.Tasks)
            {
                sb.Append("- ").Append(task.Id)
                  .Append(Localization.T("：基线 ")).Append(task.BaselinePassed ? Localization.T("通过") : Localization.T("失败"))
                  .Append(Localization.T("，候选 ")).Append(task.CandidatePassed ? Localization.T("通过") : Localization.T("失败"))
                  .AppendLine();
                if (!string.IsNullOrWhiteSpace(task.BaselineDetail)) sb.Append(Localization.T("  基线: ")).AppendLine(task.BaselineDetail);
                if (!string.IsNullOrWhiteSpace(task.CandidateDetail)) sb.Append(Localization.T("  候选: ")).AppendLine(task.CandidateDetail);
            }
            return sb.ToString();
        }

        /// <summary>底部按钮「采纳该候选为新基线」（§7.2）：任何有有效 task-eval 报告的候选都能点。</summary>
        private async void OnAdopt(object sender, EventArgs e)
        {
            var report = Selected;
            if (report == null || string.IsNullOrWhiteSpace(report.CandidateId)) return;
            var meta = CandidateStore.ReadMeta(_workspace, report.CandidateId);
            if (meta == null)
            {
                _lblStatus.Text = Localization.T("候选不存在：") + report.CandidateId;
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerAdoptConfirm"), meta.Id, "v" + meta.Version),
                    Localization.T("LedgerAdoptTitle"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            try
            {
                using var client = new LoopApiClient(timeout: TimeSpan.FromMinutes(1));
                var version = await client.AdoptCandidateAsync(_workspace, meta.Id);
                _lblStatus.Text = Localization.T("已采纳 v") + version;
                RefreshList();
            }
            catch (Exception ex)
            {
                _lblStatus.Text = ex.Message;
            }
        }

        private void OnOpenFolder(object sender, EventArgs e)
        {
            var report = Selected;
            if (report == null) return;
            try
            {
                string dir = EvalReportStore.FullDirectory(_workspace, report);
                if (!Directory.Exists(dir)) return;
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _lblStatus.Text = ex.Message;
            }
        }

        private void OnClose(object sender, EventArgs e) => Close();

        private sealed class ReportItem
        {
            public ReportItem(EvalReport report) => Report = report;

            public EvalReport Report { get; }

            public override string ToString()
            {
                if (Report.Kind == "task-eval")
                {
                    string winner = (Report.Winner ?? "").ToLowerInvariant() switch
                    {
                        "b" => "候选胜",
                        "a" => "基线胜",
                        _ => "平"
                    };
                    string status = (Report.Status ?? "valid") == "valid" ? "" : " · 无效";
                    return $"{Report.CandidateId} v{Report.CandidateVersion?.ToString() ?? "—"} · {winner}{status} · {Short(Report.At)}";
                }
                string verdict = Report.Adopted ? Localization.T("采纳") : Localization.T("保留");
                return $"{verdict} · v{Report.BaselineVersion}→v{Report.CandidateVersion?.ToString() ?? "-"}"
                     + $" · {Report.CandidatePassed}/{Report.Total} · {Short(Report.At)}";
            }

            private static string Short(string at)
                => string.IsNullOrEmpty(at) ? "" : (at.Length >= 16 ? at[..16].Replace('T', ' ') : at);
        }
    }
}
