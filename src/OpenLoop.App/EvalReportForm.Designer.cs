namespace OpenLoop.App
{
    partial class EvalReportForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private TableLayoutPanel _left;
        private ComboBox _cmbFilter;
        private ListBox _lstReports;
        private TableLayoutPanel _detail;
        private TableLayoutPanel _header;
        private AntdUI.Label _lblTitle;
        private AntdUI.Label _lblStatus;
        private AntdUI.Label _lblSummary;
        private AntdUI.Label _lblConclusion;
        private AntdUI.Table _table;
        private TableLayoutPanel _issues;
        private AntdUI.Label _lblIssues;
        private ListBox _lstIssues;
        private FlowLayoutPanel _buttons;
        private AntdUI.Button _btnOpenFolder;
        private AntdUI.Button _btnOpenA;
        private AntdUI.Button _btnOpenB;
        private AntdUI.Button _btnAdopt;
        private AntdUI.Button _btnClose;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();

            _root = new TableLayoutPanel();
            _left = new TableLayoutPanel();
            _cmbFilter = new ComboBox();
            _lstReports = new ListBox();
            _detail = new TableLayoutPanel();
            _header = new TableLayoutPanel();
            _lblTitle = new AntdUI.Label();
            _lblStatus = new AntdUI.Label();
            _lblSummary = new AntdUI.Label();
            _lblConclusion = new AntdUI.Label();
            _table = new AntdUI.Table();
            _issues = new TableLayoutPanel();
            _lblIssues = new AntdUI.Label();
            _lstIssues = new ListBox();
            _buttons = new FlowLayoutPanel();
            _btnOpenFolder = new AntdUI.Button();
            _btnOpenA = new AntdUI.Button();
            _btnOpenB = new AntdUI.Button();
            _btnAdopt = new AntdUI.Button();
            _btnClose = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 2;
            _root.RowCount = 1;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(12, 10, 12, 8);

            _left.Dock = DockStyle.Fill;
            _left.ColumnCount = 1;
            _left.RowCount = 3;
            _left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _left.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _left.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _left.RowStyles.Add(new RowStyle(SizeType.Absolute, 150F));
            _left.Margin = new Padding(0, 0, 10, 0);

            _cmbFilter.Dock = DockStyle.Fill;
            _cmbFilter.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbFilter.Font = new Font("Segoe UI", 9F);
            _cmbFilter.Margin = new Padding(0, 0, 0, 6);
            _cmbFilter.SelectedIndexChanged += OnFilterChanged;

            _lstReports.Dock = DockStyle.Fill;
            _lstReports.IntegralHeight = false;
            _lstReports.Font = new Font("Segoe UI", 9F);
            _lstReports.Margin = new Padding(0);
            _lstReports.SelectedIndexChanged += OnReportSelected;

            _left.Controls.Add(_cmbFilter, 0, 0);
            _left.Controls.Add(_lstReports, 0, 1);

            _detail.Dock = DockStyle.Fill;
            _detail.ColumnCount = 1;
            _detail.RowCount = 5;
            _detail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
            _detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 78F));
            _detail.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 110F));
            _detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 50F));
            _detail.Margin = new Padding(0);

            _header.Dock = DockStyle.Fill;
            _header.ColumnCount = 1;
            _header.RowCount = 2;
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _header.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));
            _header.RowStyles.Add(new RowStyle(SizeType.Absolute, 20F));
            _header.Margin = new Padding(0);

            _lblTitle.Dock = DockStyle.Fill;
            _lblTitle.Text = Localization.T("EvalReports");
            _lblTitle.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            _lblTitle.ForeColor = UiStyle.Text;
            _lblTitle.TextAlign = ContentAlignment.MiddleLeft;
            _lblTitle.Margin = new Padding(0);

            _lblStatus.Dock = DockStyle.Fill;
            _lblStatus.AutoEllipsis = true;
            _lblStatus.Font = new Font("Segoe UI", 8.5F);
            _lblStatus.ForeColor = UiStyle.Muted;
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatus.Margin = new Padding(0);

            _header.Controls.Add(_lblTitle, 0, 0);
            _header.Controls.Add(_lblStatus, 0, 1);

            _lblSummary.Dock = DockStyle.Fill;
            _lblSummary.Font = new Font("Segoe UI", 8.5F);
            _lblSummary.ForeColor = UiStyle.Text;
            _lblSummary.TextAlign = ContentAlignment.TopLeft;
            _lblSummary.Margin = new Padding(0, 8, 0, 0);

            _lblConclusion.Dock = DockStyle.Fill;
            _lblConclusion.Font = new Font("Segoe UI", 9F);
            _lblConclusion.ForeColor = UiStyle.Text;
            _lblConclusion.TextAlign = ContentAlignment.TopLeft;
            _lblConclusion.AutoEllipsis = true;
            _lblConclusion.Margin = new Padding(0, 0, 0, 4);

            // 肩并肩对比表：列固定为 项目 / 基线 / 候选 / Δ / 说明，
            // task-eval 填 Dimensions[]，旧 Gate 报告填 Tasks[]（同一套列，不另做一套界面）。
            _table.Name = "tblEvalCompare";
            _table.Dock = DockStyle.Fill;
            _table.Font = new Font("Microsoft YaHei UI", 9F);
            _table.Bordered = false;
            _table.VisibleHeader = true;
            _table.RowHeight = 34;
            _table.MultipleRows = false;
            _table.ShowTip = true;
            _table.EmptyText = Localization.T("EvalCompareEmpty");
            _table.AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;
            _table.Margin = new Padding(0, 4, 0, 6);
            _table.Columns.Add(new AntdUI.Column("Name", Localization.T("EvalCompareItem")) { MinWidth = "140" });
            _table.Columns.Add(new AntdUI.Column("Baseline", Localization.T("EvalCompareBaseline")) { MinWidth = "90" });
            _table.Columns.Add(new AntdUI.Column("Candidate", Localization.T("EvalCompareCandidate")) { MinWidth = "90" });
            _table.Columns.Add(new AntdUI.Column("Delta", "Δ") { MinWidth = "70" });
            _table.Columns.Add(new AntdUI.Column("Note", Localization.T("EvalCompareNote")));

            _issues.Dock = DockStyle.Fill;
            _issues.ColumnCount = 1;
            _issues.RowCount = 2;
            _issues.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _issues.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));
            _issues.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _issues.Margin = new Padding(0);

            _lblIssues.Dock = DockStyle.Fill;
            _lblIssues.Text = Localization.T("EvalIssues");
            _lblIssues.Font = new Font("Segoe UI", 8.5F);
            _lblIssues.ForeColor = UiStyle.Muted;
            _lblIssues.TextAlign = ContentAlignment.MiddleLeft;
            _lblIssues.Margin = new Padding(0);

            _lstIssues.Dock = DockStyle.Fill;
            _lstIssues.IntegralHeight = false;
            _lstIssues.Font = new Font("Segoe UI", 9F);
            _lstIssues.Margin = new Padding(0);
            _lstIssues.DoubleClick += OnIssueDoubleClick;

            _issues.Controls.Add(_lblIssues, 0, 0);
            _issues.Controls.Add(_lstIssues, 0, 1);

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnClose.Text = Localization.T("Close");
            _btnClose.Radius = 8;
            _btnClose.Size = new Size(80, 32);
            _btnClose.Margin = new Padding(8, 6, 0, 0);
            _btnClose.Click += OnClose;

            _btnOpenFolder.Text = Localization.T("OpenFolder");
            _btnOpenFolder.Radius = 8;
            _btnOpenFolder.Size = new Size(132, 32);
            _btnOpenFolder.Margin = new Padding(8, 6, 0, 0);
            _btnOpenFolder.Click += OnOpenFolder;

            _btnOpenA.Text = Localization.T("打开 A 会话");
            _btnOpenA.Radius = 8;
            _btnOpenA.Size = new Size(120, 32);
            _btnOpenA.Margin = new Padding(8, 6, 0, 0);
            _btnOpenA.Enabled = false;
            _btnOpenA.Click += OnOpenSessionA;

            _btnOpenB.Text = Localization.T("打开 B 会话");
            _btnOpenB.Radius = 8;
            _btnOpenB.Size = new Size(120, 32);
            _btnOpenB.Margin = new Padding(8, 6, 0, 0);
            _btnOpenB.Enabled = false;
            _btnOpenB.Click += OnOpenSessionB;

            _buttons.Controls.Add(_btnClose);
            _buttons.Controls.Add(_btnAdopt);
            _buttons.Controls.Add(_btnOpenFolder);
            _buttons.Controls.Add(_btnOpenB);
            _buttons.Controls.Add(_btnOpenA);

            _btnAdopt.Text = Localization.T("EvalAdoptButton");
            _btnAdopt.Radius = 8;
            _btnAdopt.Size = new Size(150, 32);
            _btnAdopt.Margin = new Padding(8, 6, 0, 0);
            _btnAdopt.Enabled = false;
            _btnAdopt.Click += OnAdopt;

            _detail.Controls.Add(_header, 0, 0);
            _detail.Controls.Add(_lblConclusion, 0, 1);
            _detail.Controls.Add(_table, 0, 2);
            _detail.Controls.Add(_issues, 0, 3);
            _detail.Controls.Add(_buttons, 0, 4);

            _left.Controls.Add(_lblSummary, 0, 2);

            _root.Controls.Add(_left, 0, 0);
            _root.Controls.Add(_detail, 1, 0);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(1100, 720);
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("EvalReports");
            Controls.Add(_root);

            ResumeLayout(false);
        }
    }
}
