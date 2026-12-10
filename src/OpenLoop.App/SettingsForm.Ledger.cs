using System.Globalization;
using OpenLoop.Core.Store;
using OpenLoop.Service.Source;

namespace OpenLoop.App
{
    /// <summary>
    /// 设置页的「账本」页：清理账本。问题账本里的「删除 / 清理已处理」只是把条目记成 dropped 并隐去，
    /// findings.jsonl 与 triage.jsonl 的原文还在长；这一页把它们整行删掉，回收磁盘。
    /// 工作区由页内下拉显式选择（默认设置窗打开时所在的工作区）：设置窗从哪个会话打开，扫描的就是那个工作区，
    /// 不选一下就不知道在扫谁——之前「明明删了却显示没有可清理条目」就是这么来的。
    /// 条目与占用是懒加载的（切到本页才扫），scan 与 apply 都在后台线程上跑。
    /// </summary>
    internal sealed partial class SettingsForm
    {
        private sealed record LedgerCleanupRow(string Id, string At, string Summary, string Size);

        private LedgerCleanupPlan _ledgerPlan;
        private int _ledgerLoad;
        private bool _ledgerBusy;
        private string _ledgerWs = "";
        private TableLayoutPanel _ledger;
        private AntdUI.Select _cboLedgerWs;
        private AntdUI.Label _lblLedgerPath;
        private AntdUI.Label _lblLedgerStatus;
        private AntdUI.Table _tblLedger;
        private AntdUI.Button _btnLedgerScan;
        private AntdUI.Button _btnLedgerClean;
        private AntdUI.Label _lblLedgerNote;

        /// <summary>本页扫描的工作区：页内下拉选过的优先，否则跟设置窗打开时的那个会话工作区。</summary>
        private string LedgerWorkspace => !string.IsNullOrWhiteSpace(_ledgerWs)
            ? _ledgerWs
            : string.IsNullOrWhiteSpace(_workspace) ? LoopScope.SourceRoot : _workspace;

        /// <summary>候选工作区：当前 + 可见会话 + 已知项目 + OpenLoop 自身，按插入顺序去重。</summary>
        private List<string> LedgerWorkspaces()
        {
            var list = new List<string>();
            void Add(string ws)
            {
                if (string.IsNullOrWhiteSpace(ws)) return;
                if (list.Any(x => Paths.Same(x, ws))) return;
                list.Add(ws);
            }
            Add(LedgerWorkspace);
            foreach (var option in _statsSessions) Add(option.Workspace);
            foreach (string project in _source.Projects ?? []) Add(project);
            Add(LoopScope.SourceRoot);
            return list;
        }

        private string LedgerDisplayName(string workspace, IReadOnlyDictionary<string, string> names)
            => names.TryGetValue(Paths.Normalize(workspace), out string name) ? name : workspace;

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

            // 工作区下拉：这一页扫哪个工作区的账本，用户自己要能看见、能改
            _cboLedgerWs = new AntdUI.Select
            {
                Width = 220,
                Height = 30,
                Radius = 8,
                Margin = new Padding(0, 6, 12, 6)
            };
            _cboLedgerWs.SelectedValueChanged += OnLedgerWorkspaceChanged;

            _lblLedgerPath = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9F),
                ForeColor = UiStyle.Muted,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Margin = new Padding(0),
                Text = FindingsLog.DirectoryPath(LedgerWorkspace)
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
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(_cboLedgerWs, 0, 0);
            header.Controls.Add(_lblLedgerPath, 1, 0);
            header.Controls.Add(headerFlow, 2, 0);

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
            FillLedgerWorkspaces();
            FitLedgerHint();
            BindLedgerPlan(null);
        }

        /// <summary>填工作区下拉：选中项就是本页正在扫的那个工作区。</summary>
        private void FillLedgerWorkspaces()
        {
            if (_cboLedgerWs == null || _cboLedgerWs.IsDisposed) return;
            var workspaces = LedgerWorkspaces();
            var names = WorkspaceNames.Map(workspaces);
            string current = Paths.Normalize(LedgerWorkspace);

            _cboLedgerWs.Items.Clear();
            int selected = -1;
            for (int i = 0; i < workspaces.Count; i++)
            {
                string ws = workspaces[i];
                _cboLedgerWs.Items.Add(new AntdUI.SelectItem(LedgerDisplayName(ws, names)) { Tag = ws });
                if (selected < 0 && Paths.Same(ws, current)) selected = i;
            }
            _cboLedgerWs.SelectedIndex = selected;
        }

        private void OnLedgerWorkspaceChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (sender is not AntdUI.Select select) return;
            if (select.SelectedValue is not string workspace || string.IsNullOrWhiteSpace(workspace)) return;
            if (Paths.Same(workspace, LedgerWorkspace)) return;
            _ledgerWs = workspace;
            _lblLedgerPath.Text = FindingsLog.DirectoryPath(workspace);
            BindLedgerPlan(null);
            OnLedgerScan(select, EventArgs.Empty);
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

            var rows = (plan?.Items ?? [])
                .Select(item => new LedgerCleanupRow(item.Id, LocalTime(item.At), item.Summary ?? "", FormatBytes(item.Bytes)))
                .ToList();
            _tblLedger.DataSource = null;
            _tblLedger.DataSource = rows;

            string workspace = LedgerWorkspace;
            var names = WorkspaceNames.Map(LedgerWorkspaces());
            string label = LedgerDisplayName(workspace, names);
            bool hasLedger = Directory.Exists(FindingsLog.DirectoryPath(workspace));

            _btnLedgerClean.Enabled = !_ledgerBusy && rows.Count > 0;
            if (plan == null)
            {
                _tblLedger.EmptyText = Localization.T("LedgerScanHint");
                _lblLedgerStatus.Text = Localization.T("LedgerScanHint");
            }
            else if (!hasLedger)
            {
                _tblLedger.EmptyText = string.Format(Localization.T("LedgerNoLedger"), label);
                _lblLedgerStatus.Text = _tblLedger.EmptyText;
            }
            else if (rows.Count == 0)
            {
                _tblLedger.EmptyText = string.Format(Localization.T("LedgerNoDropped"), label);
                _lblLedgerStatus.Text = _tblLedger.EmptyText;
            }
            else
            {
                _tblLedger.EmptyText = "";
                _lblLedgerStatus.Text = string.Format(Localization.T("LedgerCleanStatus"),
                    rows.Count, FormatBytes(plan.FreeBytes), FormatBytes(plan.TotalBytes)) + " · " + label;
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
            string workspace = LedgerWorkspace;
            int load = ++_ledgerLoad;
            _ledgerBusy = true;
            _btnLedgerScan.Enabled = false;
            _btnLedgerClean.Enabled = false;
            _lblLedgerStatus.Text = Localization.T("LedgerScanning");

            LedgerCleanupPlan plan;
            try
            {
                plan = await Task.Run(() => LedgerCleanup.Plan(workspace));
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
            _lblLedgerPath.Text = FindingsLog.DirectoryPath(workspace);
            BindLedgerPlan(plan);
        }

        /// <summary>真删：二次确认后整行移除 dropped 条目，回收磁盘。</summary>
        private async void OnLedgerClean(object sender, EventArgs e)
        {
            if (_ledgerBusy) return;
            var plan = _ledgerPlan;
            if (plan == null || plan.Count == 0) return;

            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerCleanConfirm"), plan.Count, FormatBytes(plan.FreeBytes)),
                    Localization.T("LedgerClean"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            string workspace = LedgerWorkspace;
            int load = ++_ledgerLoad;
            _ledgerBusy = true;
            _btnLedgerScan.Enabled = false;
            _btnLedgerClean.Enabled = false;

            LedgerCleanupResult result;
            try
            {
                result = await Task.Run(() => LedgerCleanup.Apply(workspace));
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
            AppLog.Info($"账本清理：删除 {result.Removed} 条 dropped 条目，回收 {result.FreedBytes} 字节（{workspace}）");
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
