using System.Diagnostics;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// 评估报告页（docs/DESIGN-HARNESS-EVOLUTION.md §7.2）：左侧按时间倒序的列表（可按候选筛选）+ 候选维度汇总，
    /// 右侧结论 + 肩并肩对比表（Dimensions[] / 旧 Gate 的 Tasks[] 同一套列）+ issues（双击跳账本）+ 采纳按钮。
    /// </summary>
    internal sealed partial class EvalReportForm : Form
    {
        /// <summary>WS_EX_COMPOSITED：整窗离屏合成后再显示，消除 showing 白块（无 ChatFlow/WebView2，无兼容副作用；非反射 AOT 安全）。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED
                return cp;
            }
        }

        private readonly string _workspace;
        private List<EvalReport> _reports = [];
        private readonly List<CompareRow> _rows = [];
        private readonly List<IssueItem> _issueItems = [];
        private Dictionary<string, string> _findingSummary;
        private string _candidateFilter = "";

        /// <summary>双击 issue 跳到账本（打开方注入：账本还要模型/设置/通知等宿主件；为空则只展示不跳）。</summary>
        internal Action<string> OpenFinding { get; set; }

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
            RefreshFilter(all);
            _reports = string.IsNullOrEmpty(_candidateFilter)
                ? all
                : all.Where(r => string.Equals(r.CandidateId, _candidateFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            _lstReports.Items.Clear();
            foreach (var report in _reports)
                _lstReports.Items.Add(new ReportItem(report));
            if (_lstReports.Items.Count > 0) _lstReports.SelectedIndex = 0;
            else
            {
                _lblConclusion.Text = Localization.T("ReportsEmpty");
                _rows.Clear();
                _table.DataSource = null;
                _issueItems.Clear();
                _lstIssues.Items.Clear();
                _btnOpenFolder.Enabled = false;
            }
            RefreshSummary(all);
        }

        /// <summary>左栏候选筛选下拉：首项「全部候选」，其余是报告里出现过的候选 id（保持选中项）。</summary>
        private void RefreshFilter(List<EvalReport> all)
        {
            var ids = all.Where(r => !string.IsNullOrWhiteSpace(r.CandidateId))
                .Select(r => r.CandidateId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!string.IsNullOrEmpty(_candidateFilter)
                && !ids.Contains(_candidateFilter, StringComparer.OrdinalIgnoreCase))
                ids.Insert(0, _candidateFilter);

            _cmbFilter.SelectedIndexChanged -= OnFilterChanged;
            _cmbFilter.Items.Clear();
            _cmbFilter.Items.Add(Localization.T("全部候选"));
            foreach (string id in ids) _cmbFilter.Items.Add(id);
            int index = string.IsNullOrEmpty(_candidateFilter)
                ? 0
                : ids.FindIndex(id => string.Equals(id, _candidateFilter, StringComparison.OrdinalIgnoreCase)) + 1;
            _cmbFilter.SelectedIndex = index < 0 ? 0 : index;
            _cmbFilter.SelectedIndexChanged += OnFilterChanged;
        }

        private void OnFilterChanged(object sender, EventArgs e)
        {
            _candidateFilter = _cmbFilter.SelectedIndex <= 0 ? "" : _cmbFilter.SelectedItem as string ?? "";
            RefreshList();
        }

        private void RefreshSummary(List<EvalReport> all)
        {
            var taskEvals = all.Where(r => r.Kind == "task-eval").ToList();
            if (taskEvals.Count == 0)
            {
                _lblSummary.Text = "";
                return;
            }
            var lines = new List<string> { Localization.T("EvalCandidateSummary") };
            foreach (var group in taskEvals.GroupBy(r => r.CandidateId ?? "").OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var valid = group.Where(r => (r.Status ?? "valid") == "valid").ToList();
                int wins = 0, losses = 0, ties = 0;
                foreach (var r in valid)
                {
                    string w = (r.Winner ?? "").Trim().ToLowerInvariant();
                    if (w == "b") wins++;
                    else if (w == "a") losses++;
                    else ties++;
                }
                string sample = valid.Count < 5 ? " · " + Localization.T("EvalSampleInsufficient") : "";
                lines.Add(string.Format(Localization.T("EvalCandidateSummaryLine"),
                    group.Key, "v" + group.First().BaselineVersion, wins, losses, ties, valid.Count, sample));
            }
            _lblSummary.Text = string.Join("\n", lines);
        }

        private void OnReportSelected(object sender, EventArgs e)
        {
            var report = Selected;
            _btnOpenFolder.Enabled = report != null;
            _btnOpenA.Enabled = !string.IsNullOrWhiteSpace(report?.Sessions?.A);
            _btnOpenB.Enabled = !string.IsNullOrWhiteSpace(report?.Sessions?.B);
            _btnAdopt.Enabled = report != null
                && report.Kind == "task-eval"
                && !string.IsNullOrEmpty(report.CandidateId)
                && (report.Status ?? "valid") == "valid";
            if (report == null) return;

            _lblConclusion.Text = Conclusion(report);
            _lblStatus.Text = report.DirectoryPath ?? "";
            FillRows(report);
            FillIssues(report);
        }

        /// <summary>右上结论：胜者/平局、候选与基线、A 运行激活版本、状态与理由（§7.2）。</summary>
        private string Conclusion(EvalReport report)
        {
            var lines = new List<string>();
            if (report.Kind == "task-eval")
            {
                string status = (report.Status ?? "valid") == "valid"
                    ? Localization.T("EvalValid")
                    : Localization.T("EvalInvalid")
                      + (string.IsNullOrWhiteSpace(report.InvalidReason) ? "" : "（" + report.InvalidReason + "）");
                lines.Add(string.Format(Localization.T("EvalTaskConclusion"),
                    report.CandidateId, report.CandidateVersion?.ToString() ?? "—", report.BaselineVersion,
                    WinnerText(report.Winner), status, Short(report.At)));
                var item = EvalCaseStore.Read(_workspace, report.CaseId);
                if (item != null)
                    lines.Add(string.Format(Localization.T("EvalTaskManifest"), item.ActivationAtSource, item.Id,
                        item.ActivationAtSource == report.BaselineVersion ? "" : Localization.T("EvalActivationDiffers")));
            }
            else
            {
                lines.Add(report.Adopted
                    ? string.Format(Localization.T("EvalVerdictAdopted"), report.CandidateVersion)
                    : string.Format(Localization.T("EvalVerdictKept"), report.BaselineVersion));
                lines.Add(string.Format(Localization.T("EvalPassedLine"),
                    report.BaselinePassed, report.Total, report.CandidatePassed, report.Total));
            }
            lines.Add(Localization.T("理由: ") + (report.Reason ?? ""));
            return string.Join("\n", lines);
        }

        private static string WinnerText(string winner) => (winner ?? "").Trim().ToLowerInvariant() switch
        {
            "b" => Localization.T("EvalWinnerCandidate"),
            "a" => Localization.T("EvalWinnerBaseline"),
            _ => Localization.T("EvalWinnerTie")
        };

        private static string Short(string at)
            => string.IsNullOrEmpty(at) ? "" : (at.Length >= 16 ? at[..16].Replace('T', ' ') : at);

        /// <summary>肩并肩对比表：task-eval 填 Dimensions[]，旧 Gate 报告填 Tasks[]（同一套列）。</summary>
        private void FillRows(EvalReport report)
        {
            _rows.Clear();
            if (report.Kind == "task-eval")
            {
                foreach (var d in report.Dimensions ?? [])
                    _rows.Add(new CompareRow(d.Name, d.Baseline, d.Candidate, d.Delta, d.Note));
            }
            else
            {
                foreach (var task in report.Tasks ?? [])
                    _rows.Add(new CompareRow(task.Id,
                        task.BaselinePassed ? Localization.T("通过") : Localization.T("失败"),
                        task.CandidatePassed ? Localization.T("通过") : Localization.T("失败"),
                        task.BaselineSteps + " → " + task.CandidateSteps,
                        task.CandidateDetail ?? task.BaselineDetail ?? ""));
            }
            _table.DataSource = null;
            _table.DataSource = _rows;
        }

        /// <summary>Issues（评测时写回账本的 finding id + 摘要）：双击跳账本；没有 issue 时整块收起。</summary>
        private void FillIssues(EvalReport report)
        {
            _issueItems.Clear();
            if (report.Kind == "task-eval" && (report.Issues?.Count ?? 0) > 0)
            {
                var map = FindingSummaries();
                foreach (string id in report.Issues)
                    _issueItems.Add(new IssueItem(id, map.TryGetValue(id, out string summary) ? summary : ""));
            }
            _lstIssues.BeginUpdate();
            _lstIssues.Items.Clear();
            foreach (var issue in _issueItems) _lstIssues.Items.Add(issue.ToString());
            _lstIssues.EndUpdate();

            bool has = _issueItems.Count > 0;
            _issues.Visible = has;
            _detail.RowStyles[3].Height = has ? 110 : 0;
        }

        /// <summary>finding id → 摘要：一次读全量账本，页面存活期内复用。</summary>
        private Dictionary<string, string> FindingSummaries()
        {
            if (_findingSummary != null) return _findingSummary;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var record in FindingsLog.Read(_workspace))
                    if (!string.IsNullOrWhiteSpace(record.Id)) map[record.Id] = record.Summary ?? "";
            }
            catch
            {
                // 账本读失败只少个摘要，不挡报告页
            }
            return _findingSummary = map;
        }

        private void OnIssueDoubleClick(object sender, EventArgs e)
        {
            int index = _lstIssues.SelectedIndex;
            if (index < 0 || index >= _issueItems.Count) return;
            var open = OpenFinding;
            if (open == null) return;
            try { open(_issueItems[index].Id); }
            catch (Exception ex) { _lblStatus.Text = ex.Message; }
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
                    string.Format(Localization.T("EvalAdoptConfirm"), meta.Id, "v" + meta.Version),
                    Localization.T("EvalAdoptTitle"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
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

        private void OnOpenSessionA(object sender, EventArgs e) => OpenSession(Selected?.Sessions?.A, "A");

        private void OnOpenSessionB(object sender, EventArgs e) => OpenSession(Selected?.Sessions?.B, "B");

        /// <summary>「打开 A/B 会话」：按会话 id 交给主窗（Worker/Loop 同一入口；B 在沙箱工作区也按 id 找）。</summary>
        private void OpenSession(string sessionId, string side)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                _lblStatus.Text = Localization.T("这份报告没有记录会话：") + side;
                return;
            }
            var main = Owner as MainForm ?? Application.OpenForms.OfType<MainForm>().FirstOrDefault();
            if (main != null && main.OpenSessionById(sessionId))
            {
                _lblStatus.Text = Localization.T("已打开会话：") + sessionId;
                return;
            }
            _lblStatus.Text = Localization.T("找不到会话：") + sessionId;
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
                    string status = (Report.Status ?? "valid") == "valid" ? Localization.T("EvalValid") : Localization.T("EvalInvalid");
                    return string.Format(Localization.T("EvalReportRow"),
                        Report.CandidateId, Report.CandidateVersion?.ToString() ?? "—", Report.BaselineVersion,
                        WinnerText(Report.Winner), status, Short(Report.At));
                }
                string verdict = Report.Adopted ? Localization.T("采纳") : Localization.T("保留");
                return $"{verdict} · v{Report.BaselineVersion}→v{Report.CandidateVersion?.ToString() ?? "-"}"
                     + $" · {Report.CandidatePassed}/{Report.Total} · {Short(Report.At)}";
            }

            private static string Short(string at)
                => string.IsNullOrEmpty(at) ? "" : (at.Length >= 16 ? at[..16].Replace('T', ' ') : at);
        }

        /// <summary>对比表一行（AntdUI.Table 按属性名取列）。</summary>
        private sealed class CompareRow
        {
            public CompareRow(string name, string baseline, string candidate, string delta, string note)
            {
                Name = name;
                Baseline = baseline;
                Candidate = candidate;
                Delta = delta;
                Note = note;
            }

            public string Name { get; init; }
            public string Baseline { get; init; }
            public string Candidate { get; init; }
            public string Delta { get; init; }
            public string Note { get; init; }
        }

        /// <summary>Issues 列表项：finding id + 摘要。</summary>
        private sealed class IssueItem
        {
            public IssueItem(string id, string summary)
            {
                Id = id;
                Summary = summary;
            }

            public string Id { get; }
            public string Summary { get; }

            public override string ToString()
                => string.IsNullOrWhiteSpace(Summary) ? Id : Id + " · " + Summary;
        }
    }
}
