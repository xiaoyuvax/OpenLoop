using System.Globalization;
using OpenLoop.Core.Store;
using OpenLoop.Service.Source;

namespace OpenLoop.App
{
    /// <summary>
    /// 设置页的「账本」页：清理账本。记忆账本里的「删除 / 清理已处理」只是把条目记成 dropped 并隐去，
    /// findings.jsonl 与 triage.jsonl 的原文还在长；这一页把它们整行删掉，回收磁盘。
    /// 一次盘点**全部已知工作区**（当前工作区、可见会话、已知项目、OpenLoop 自身），条目带工作区列，
    /// 清理按工作区分组执行——不再依赖「设置窗是从哪个会话打开的」，那一层隐式依赖正是
    /// 「明明删过却显示没有可清理条目」的来源。
    /// 条目与占用是懒加载的（切到本页才扫），scan 与 apply 都在后台线程上跑。
    /// </summary>
    internal sealed partial class SettingsForm
    {
        private sealed record LedgerCleanupRow(string Workspace, string Id, string At, string Summary, string Size);

        private LedgerCleanupPlan _ledgerPlan;
        private int _ledgerLoad;
        private bool _ledgerBusy;
        private TableLayoutPanel _ledger;
        private AntdUI.Label _lblLedgerPath;
        private AntdUI.Label _lblLedgerStatus;
        private AntdUI.Table _tblLedger;
        private AntdUI.Button _btnLedgerScan;
        private AntdUI.Button _btnLedgerClean;
        private AntdUI.Label _lblLedgerNote;

        /// <summary>已知工作区（账本页盘点、技能页工作区下拉共用）：当前工作区、可见会话的工作区、已知项目、OpenLoop 自身（去重）。</summary>
        private List<string> KnownWorkspaces()
        {
            var list = new List<string>();
            void Add(string ws)
            {
                if (string.IsNullOrWhiteSpace(ws)) return;
                if (list.Any(x => Paths.Same(x, ws))) return;
                list.Add(ws);
            }
            Add(string.IsNullOrWhiteSpace(_workspace) ? LoopScope.SourceRoot : _workspace);
            foreach (var option in _statsSessions) Add(option.Workspace);
            foreach (string project in _source.Projects ?? []) Add(project);
            Add(LoopScope.SourceRoot);
            return list;
        }

        /// <summary>这一页也整体在代码里搭，Designer 里只多挂一个空 TabPage。</summary>
        private void InitLedgerPage(AntdUI.TabPage page)
        {
            _ledger = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(8, 12, 8, 8)
            };
            _ledger.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _ledger.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _ledger.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _ledger.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _ledger.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));

            _lblLedgerPath = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9F),
                ForeColor = UiStyle.Muted,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Margin = new Padding(0),
                Text = Localization.T("LedgerAllWorkspaces")
            };

            _btnLedgerScan = new AntdUI.Button
            {
                Text = Localization.T("LedgerScan"),
                Radius = 8,
                Size = new Size(112, 30),
                Margin = new Padding(0, 6, 0, 6)
            };
            _btnLedgerScan.Click += OnLedgerScan;

            var headerFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = new Padding(0)
            };
            headerFlow.Controls.Add(_btnLedgerScan);

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(_lblLedgerPath, 0, 0);
            header.Controls.Add(headerFlow, 1, 0);

            _tblLedger = new AntdUI.Table
            {
                Dock = DockStyle.Fill,
                Bordered = false,
                VisibleHeader = true,
                EmptyHeader = true,          // 空表也画表头：否则整块退化成一行灰字，看不出这是个表格
                RowHeight = 40,
                MultipleRows = false,
                EmptyText = Localization.T("LedgerScanHint"),
                Margin = new Padding(0, 4, 0, 4)
            };
            _tblLedger.Columns.Add(new AntdUI.Column("Workspace", Localization.T("ColWorkspace")) { MinWidth = "110", MaxWidth = "200" });
            _tblLedger.Columns.Add(new AntdUI.Column("Id", "id") { MinWidth = "90", MaxWidth = "160" });
            _tblLedger.Columns.Add(new AntdUI.Column("At", Localization.T("ColTime")) { MinWidth = "130", MaxWidth = "170" });
            _tblLedger.Columns.Add(new AntdUI.Column("Summary", Localization.T("ColSummary")) { Ellipsis = true, MinWidth = "220", MaxWidth = "900" });
            _tblLedger.Columns.Add(new AntdUI.Column("Size", Localization.T("ColDiskSize")) { MinWidth = "80", MaxWidth = "120" });

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };

            _btnLedgerClean = new AntdUI.Button
            {
                Text = Localization.T("LedgerClean"),
                Type = AntdUI.TTypeMini.Error,
                Radius = 8,
                Size = new Size(96, 30),
                Margin = new Padding(0, 2, 12, 0),
                Enabled = false
            };
            _btnLedgerClean.Click += OnLedgerClean;

            _lblLedgerStatus = new AntdUI.Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI", 9F),
                ForeColor = UiStyle.Muted,
                Margin = new Padding(0, 9, 0, 0),
                Text = Localization.T("LedgerScanHint")
            };

            actions.Controls.Add(_btnLedgerClean);
            actions.Controls.Add(_lblLedgerStatus);

            _lblLedgerNote = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = UiStyle.Muted,
                AutoSize = false,
                AutoEllipsis = false,
                TextMultiLine = true,
                Margin = new Padding(0, 4, 0, 0),
                Text = Localization.T("LedgerCleanNote")
            };
            _ledger.SizeChanged += (_, _) => FitLedgerHint();
            _lblLedgerNote.TextChanged += (_, _) => FitLedgerHint();

            _ledger.Controls.Add(header, 0, 0);
            _ledger.Controls.Add(_tblLedger, 0, 1);
            _ledger.Controls.Add(actions, 0, 2);
            _ledger.Controls.Add(_lblLedgerNote, 0, 3);
            page.Controls.Add(_ledger);
            FitLedgerHint();
            BindLedgerPlan(null);
        }

        private void FitLedgerHint()
        {
            if (_lblLedgerNote == null || _ledger == null || _ledger.IsDisposed) return;
            int width = _ledger.ClientSize.Width - _ledger.Padding.Horizontal;
            if (width <= 0) return;
            int height = TextRenderer.MeasureText(
                _lblLedgerNote.Text ?? "",
                _lblLedgerNote.Font,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak).Height;
            height = Math.Max(18, height + 2);
            var row = _ledger.RowStyles.Count > 3 ? _ledger.RowStyles[3] : null;
            int rowHeight = height + _lblLedgerNote.Margin.Vertical;
            if (row != null && Math.Abs(row.Height - rowHeight) > 0.5f) row.Height = rowHeight;
        }

        /// <summary>把盘点结果贴到界面上；null = 还没扫（懒加载，切到本页才扫）。</summary>
        private void BindLedgerPlan(LedgerCleanupPlan plan)
        {
            _ledgerPlan = plan;
            if (_tblLedger == null || _tblLedger.IsDisposed) return;

            var workspaces = KnownWorkspaces();
            var names = WorkspaceNames.Map(workspaces);
            string Label(string ws)
                => names.TryGetValue(Paths.Normalize(ws), out string name)
                    ? name
                    : string.IsNullOrWhiteSpace(ws) ? "" : ws;

            var rows = (plan?.Items ?? [])
                .Select(item => new LedgerCleanupRow(
                    Label(item.Workspace), item.Id, LocalTime(item.At), item.Summary ?? "", FormatBytes(item.Bytes)))
                .ToList();
            _tblLedger.DataSource = null;
            _tblLedger.DataSource = rows;

            _btnLedgerClean.Enabled = !_ledgerBusy && rows.Count > 0;

            if (plan == null)
            {
                _lblLedgerPath.Text = Localization.T("LedgerAllWorkspaces");
                _tblLedger.EmptyText = Localization.T("LedgerScanHint");
                _lblLedgerStatus.Text = Localization.T("LedgerScanHint");
                return;
            }

            int scanned = workspaces.Count(ws => Directory.Exists(FindingsLog.DirectoryPath(ws)));
            _lblLedgerPath.Text = string.Format(Localization.T("LedgerScannedWorkspaces"),
                workspaces.Count, scanned);
            if (rows.Count == 0)
            {
                _tblLedger.EmptyText = Localization.T("LedgerNoDropped");
                _lblLedgerStatus.Text = _tblLedger.EmptyText;
            }
            else
            {
                _tblLedger.EmptyText = "";
                _lblLedgerStatus.Text = string.Format(Localization.T("LedgerCleanStatus"),
                    rows.Count, FormatBytes(plan.FreeBytes), FormatBytes(plan.TotalBytes));
            }
        }

        /// <summary>切到「账本」页才扫（懒加载：打开设置不读账本）；每次切回来重扫一次，账本可能在别处变过。</summary>
        private void EnsureLedgerScanned()
        {
            if (_ledgerBusy) return;
            if (_btnLedgerScan == null || _tblLedger == null) return;   // 页签还没搭完
            OnLedgerScan(null, EventArgs.Empty);
        }

        private async void OnLedgerScan(object sender, EventArgs e)
        {
            if (_ledgerBusy) return;
            var workspaces = KnownWorkspaces();
            int load = ++_ledgerLoad;
            _ledgerBusy = true;
            _btnLedgerScan.Enabled = false;
            _btnLedgerClean.Enabled = false;
            _lblLedgerStatus.Text = Localization.T("LedgerScanning");

            LedgerCleanupPlan plan;
            try
            {
                plan = await Task.Run(() => LedgerCleanup.PlanMany(workspaces));
            }
            catch (Exception ex)
            {
                if (load != _ledgerLoad || IsDisposed) return;
                _ledgerBusy = false;
                _btnLedgerScan.Enabled = true;
                _lblLedgerStatus.Text = Localization.T("LedgerScanFailed") + ex.Message;
                return;
            }

            if (load != _ledgerLoad || IsDisposed) return;
            _ledgerBusy = false;
            _btnLedgerScan.Enabled = true;
            BindLedgerPlan(plan);
        }

        /// <summary>真删：二次确认后整行移除 dropped 条目，按工作区分组重写账本，回收磁盘。</summary>
        private async void OnLedgerClean(object sender, EventArgs e)
        {
            if (_ledgerBusy) return;
            var plan = _ledgerPlan;
            if (plan == null || plan.Count == 0) return;

            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerCleanConfirm"), plan.Count, FormatBytes(plan.FreeBytes)),
                    Localization.T("LedgerClean"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            var workspaces = plan.Items
                .Select(item => item.Workspace)
                .Where(ws => !string.IsNullOrWhiteSpace(ws))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            int load = ++_ledgerLoad;
            _ledgerBusy = true;
            _btnLedgerScan.Enabled = false;
            _btnLedgerClean.Enabled = false;

            LedgerCleanupResult result;
            try
            {
                result = await Task.Run(() => LedgerCleanup.ApplyMany(workspaces));
            }
            catch (Exception ex)
            {
                if (load != _ledgerLoad || IsDisposed) return;
                _ledgerBusy = false;
                _btnLedgerScan.Enabled = true;
                BindLedgerPlan(_ledgerPlan);
                AppNotify.error(this, Localization.T("LedgerCleanFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            if (load != _ledgerLoad || IsDisposed) return;
            _ledgerBusy = false;
            _btnLedgerScan.Enabled = true;
            BindLedgerPlan(new LedgerCleanupPlan());
            _lblLedgerStatus.Text = string.Format(Localization.T("LedgerCleanDone"),
                result.Removed, FormatBytes(result.FreedBytes));
            AppLog.Info($"账本清理：删除 {result.Removed} 条 dropped 条目，回收 {result.FreedBytes} 字节" +
                        $"（{string.Join("、", workspaces)}）");
        }

        private static string LocalTime(string at)
            => DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when)
                ? when.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : at ?? "";

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0.0") + " KB";
            double mb = kb / 1024.0;
            return mb < 1024 ? mb.ToString("0.0") + " MB" : (mb / 1024.0).ToString("0.00") + " GB";
        }
    }
}
