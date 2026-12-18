using System.Text;
using OpenLoop.Core.Store;

namespace OpenLoop.App
{
    /// <summary>
    /// findings 详情窗（非模态、只读）：列表里一行装不下的字段（摘要 / 证据 / 建议 / 分诊备注）
    /// 在这里完整展示，供用户看清再决定怎么处置。
    /// </summary>
    internal sealed partial class FindingDetailForm : Form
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

        private static FindingDetailForm _open;

        private FindingDetailForm()
        {
            InitializeComponent();
            Icon = UiIcons.App;
        }

        /// <summary>
        /// 打开（或换内容并激活已开的）详情窗：一条或一批条目拼成一份只读文本。
        /// 全程序只留一个实例：详情是只读的，反复右键不会堆一屏窗口。
        /// </summary>
        internal static void Show(Form owner, IReadOnlyList<FindingEntry> entries)
        {
            if (entries == null || entries.Count == 0) return;
            var form = _open;
            if (form == null || form.IsDisposed)
            {
                form = new FindingDetailForm();
                _open = form;
                form.FormClosed += (_, _) =>
                {
                    if (ReferenceEquals(_open, form)) _open = null;
                    form.Dispose();
                };
            }

            form.Text = entries.Count == 1
                ? Localization.T("详情") + " · " + entries[0].Finding.Id
                : Localization.T("详情") + " · " + string.Format(Localization.T("LedgerDetailCount"), entries.Count);
            form._txtDetail.Text = Format(entries);
            form._txtDetail.SelectionStart = 0;
            form._txtDetail.SelectionLength = 0;

            // 已经开着且被最小化/藏到后面：一律还原并置前，否则用户点了没反应
            WindowFocus.ShowOrActivate(form, owner);
        }

        /// <summary>一条条目的完整字段；多条之间空一行分隔（顺序与列表一致）。</summary>
        internal static string Format(IReadOnlyList<FindingEntry> entries)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < entries.Count; i++)
            {
                if (i > 0) sb.AppendLine().AppendLine(new string('─', 40)).AppendLine();
                AppendEntry(sb, entries[i]);
            }
            return sb.ToString().TrimEnd();
        }

        private static void AppendEntry(StringBuilder sb, FindingEntry entry)
        {
            var finding = entry.Finding;
            sb.AppendLine("ID: " + (finding.Id ?? ""));
            sb.AppendLine(Localization.T("时间: ") + (finding.At ?? ""));
            sb.AppendLine(Localization.T("来源: ") + (finding.Source ?? ""));
            sb.AppendLine(Localization.T("状态: ") + StatusText(entry));
            sb.AppendLine(Localization.T("类型: ") + (finding.Object ?? "other"));
            sb.AppendLine(Localization.T("级别: ") + (finding.Severity ?? "info"));
            sb.AppendLine(Localization.T("方向: ") + (entry.Triaged
                ? (entry.Target ?? FindingTriage.Unknown)
                : (entry.Target ?? FindingTriage.Unknown) + Localization.T("LedgerSelfReportedSuffix")));
            if (finding.Regression)
            {
                sb.AppendLine(Localization.T("核验: ") + VerifyText(entry));
                if (string.Equals(entry.VerifyKind, FindingTriage.VerifyKindVisual, StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine(Localization.T("核验类型: ") + Localization.T("LedgerKindVisual"));
                if (string.Equals(entry.VerifyGate, FindingTriage.VerifyGateVersion, StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine(Localization.T("核验门槛: ") + Localization.T("LedgerGateVersion"));
            }
            if (finding.Regression && !string.IsNullOrWhiteSpace(entry.VerifyVersion))
                sb.AppendLine(Localization.T("换版目标版本号: ") + entry.VerifyVersion);
            if (!string.IsNullOrWhiteSpace(entry.Batch))
                sb.AppendLine(Localization.T("批次: ") + entry.Batch);
            if (!string.IsNullOrWhiteSpace(finding.Kind))
                sb.AppendLine(Localization.T("类别: ") + finding.Kind);
            if (!string.IsNullOrWhiteSpace(entry.Note))
                sb.AppendLine(Localization.T("备注: ") + entry.Note);
            sb.AppendLine();
            sb.AppendLine(Localization.T("摘要"));
            sb.AppendLine(finding.Summary ?? "");
            sb.AppendLine();
            sb.AppendLine(Localization.T("证据"));
            sb.AppendLine(string.IsNullOrWhiteSpace(finding.Evidence) ? "—" : finding.Evidence);
            sb.AppendLine();
            sb.AppendLine(Localization.T("建议"));
            sb.AppendLine(string.IsNullOrWhiteSpace(finding.Suggestion) ? "—" : finding.Suggestion);
        }

        private static string StatusText(FindingEntry entry) => entry.Status switch
        {
            FindingTriage.Open => Localization.T("LedgerStatusOpen"),
            FindingTriage.Processing => Localization.T("LedgerStatusProcessing"),
            FindingTriage.Dispatched => Localization.T("LedgerStatusDispatched"),
            FindingTriage.Triaged => Localization.T("LedgerStatusTriaged"),
            FindingTriage.Done => Localization.T("LedgerStatusDone"),
            FindingTriage.Dropped => Localization.T("LedgerStatusDropped"),
            FindingTriage.Verified => Localization.T("LedgerStatusVerified"),
            _ => entry.Status ?? ""
        };

        private static string VerifyText(FindingEntry entry) => entry.Verify switch
        {
            FindingTriage.VerifyPuppet => Localization.T("Puppet 核验"),
            FindingTriage.VerifyManual => Localization.T("人工核验"),
            FindingTriage.VerifyPassed => Localization.T("已通过"),
            FindingTriage.VerifyFailed => Localization.T("未通过"),
            _ => Localization.T("人工核验")
        };

        private void OnClose(object sender, EventArgs e) => Close();
    }
}
