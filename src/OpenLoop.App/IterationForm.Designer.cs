namespace OpenLoop.App
{
    partial class IterationForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private Panel _planScroll;
        private TableLayoutPanel _planHost;
        private AntdUI.Label _lblSummary;
        private AntdUI.Input _txtSummary;
        private AntdUI.Label _lblLog;
        private AntdUI.Input _txtLog;
        private AntdUI.Label _lblStatus;
        private FlowLayoutPanel _modeRow;
        private AntdUI.Select _selMode;
        private AntdUI.Checkbox _chkModeDefault;
        private TableLayoutPanel _buttons;
        private FlowLayoutPanel _buttonsRight;
        private AntdUI.Button _btnStart;
        private AntdUI.Button _btnShellOnly;
        private AntdUI.Button _btnRollback;
        private AntdUI.Button _btnCommit;
        private AntdUI.Button _btnPush;
        private AntdUI.Button _btnClose;
        private AntdUI.Button _btnImprove;
        private ToolTip _tips;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();

            _root = new TableLayoutPanel();
            _planScroll = new Panel();
            _planHost = new TableLayoutPanel();
            _lblSummary = new AntdUI.Label();
            _txtSummary = new AntdUI.Input();
            _lblLog = new AntdUI.Label();
            _txtLog = new AntdUI.Input();
            _lblStatus = new AntdUI.Label();
            _modeRow = new FlowLayoutPanel();
            _selMode = new AntdUI.Select();
            _chkModeDefault = new AntdUI.Checkbox();
            _buttons = new TableLayoutPanel();
            _buttonsRight = new FlowLayoutPanel();
            _btnStart = new AntdUI.Button();
            _btnShellOnly = new AntdUI.Button();
            _btnRollback = new AntdUI.Button();
            _btnCommit = new AntdUI.Button();
            _btnPush = new AntdUI.Button();
            _btnClose = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 8;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 220F));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 160F));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _root.Padding = new Padding(16, 12, 16, 8);
            _root.Margin = new Padding(0);

            // 部件会越来越多：固定高度 + 滚动，新增节点不必再调窗口布局
            _planScroll.Dock = DockStyle.Fill;
            _planScroll.AutoScroll = true;
            _planScroll.Margin = new Padding(0, 0, 0, 8);
            _planScroll.BackColor = Color.Transparent;

            _planHost.Dock = DockStyle.Top;
            _planHost.ColumnCount = 4;
            _planHost.RowCount = 1;
            _planHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            _planHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14F));
            _planHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14F));
            _planHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48F));
            _planHost.AutoSize = true;
            _planHost.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _planHost.Margin = new Padding(0);

            _lblSummary.AutoSize = true;
            _lblSummary.Text = Localization.T("IterSummary");
            _lblSummary.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblSummary.ForeColor = UiStyle.Text;
            _lblSummary.Margin = new Padding(0, 2, 0, 4);

            _txtSummary.Dock = DockStyle.Fill;
            _txtSummary.Multiline = true;
            _txtSummary.ReadOnly = true;
            _txtSummary.BorderWidth = 1;
            _txtSummary.Radius = 8;
            _txtSummary.Font = new Font("Consolas", 9F);
            _txtSummary.BackColor = UiStyle.Surface;
            _txtSummary.Margin = new Padding(0, 0, 0, 8);

            _lblLog.AutoSize = true;
            _lblLog.Text = Localization.T("IterLog");
            _lblLog.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblLog.ForeColor = UiStyle.Text;
            _lblLog.Margin = new Padding(0, 2, 0, 4);

            _txtLog.Dock = DockStyle.Fill;
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.BorderWidth = 1;
            _txtLog.Radius = 8;
            _txtLog.Font = new Font("Consolas", 9F);
            _txtLog.BackColor = UiStyle.Surface;
            _txtLog.Margin = new Padding(0, 0, 0, 6);

            _lblStatus.AutoSize = true;
            _lblStatus.Text = "";
            _lblStatus.Font = new Font("Segoe UI", 9F);
            _lblStatus.ForeColor = UiStyle.Muted;
            _lblStatus.Margin = new Padding(0, 2, 0, 6);

            // 发布形态：框架依赖（默认，三个 exe 共享系统那一份框架）／自带框架（各自带运行时）／
            // 壳自带框架 + A/I AOT（壳托管自带运行时，A/I 编成原生可执行文件）
            _modeRow.Dock = DockStyle.Top;
            _modeRow.AutoSize = true;
            _modeRow.WrapContents = false;
            _modeRow.Margin = new Padding(0, 0, 0, 4);

            _selMode.Width = 560;
            _selMode.Height = 32;
            _selMode.Margin = new Padding(0, 4, 0, 0);
            _selMode.Items.Add(new AntdUI.SelectItem(Localization.T("IterModeFramework"))
                { Tag = global::OpenLoop.Service.Source.Iteration.FrameworkMode });
            _selMode.Items.Add(new AntdUI.SelectItem(Localization.T("IterModeSelfContained"))
                { Tag = global::OpenLoop.Service.Source.Iteration.SelfContainedMode });
            _selMode.Items.Add(new AntdUI.SelectItem(Localization.T("IterModeAot"))
                { Tag = global::OpenLoop.Service.Source.Iteration.AotMode });
            _selMode.SelectedValue = global::OpenLoop.Service.Source.Iteration.AotMode;
            _selMode.SelectedValueChanged += OnModeSelectionChanged;

            _chkModeDefault.Text = Localization.T("IterModeDefault");
            _chkModeDefault.AutoSize = false;
            _chkModeDefault.Width = 120;
            _chkModeDefault.Height = 32;
            _chkModeDefault.ForeColor = UiStyle.Muted;
            _chkModeDefault.Margin = new Padding(8, 4, 0, 0);
            _chkModeDefault.CheckedChanged += OnModeDefaultChanged;
            _tips.SetToolTip(_chkModeDefault, Localization.T("IterModeDefaultTip"));

            _modeRow.Controls.Add(_selMode);
            _modeRow.Controls.Add(_chkModeDefault);

            // 底行三格：左格「改进此页」（贴左，与上方摘要/日志文本框左边界对齐）· 中间弹性空档 · 右格主操作簇（右到左排）。
            // 用 TableLayoutPanel 而不是 FlowLayoutPanel：后者忽略子控件的 Dock=Fill，
            // 右簇会缩成内容宽度、与左侧按钮挤在一起重叠（实测「提交」「提交并推送」被「改进此页」盖住）。
            _buttons.Dock = DockStyle.Fill;
            _buttons.ColumnCount = 3;
            _buttons.RowCount = 1;
            _buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _buttons.Margin = new Padding(0);

            _buttonsRight.AutoSize = true;
            _buttonsRight.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _buttonsRight.FlowDirection = FlowDirection.RightToLeft;
            _buttonsRight.WrapContents = false;
            _buttonsRight.Margin = new Padding(0);

            _btnStart.Text = Localization.T("IterStart");
            _btnStart.Type = AntdUI.TTypeMini.Primary;
            _btnStart.Radius = 8;
            // 宽度不写死、也不交给 AutoSize：运行时按文字实测（IterationForm.FitButtons）
            _btnStart.AutoSize = false;
            _btnStart.Height = 32;
            _btnStart.Margin = new Padding(8, 0, 0, 0);
            _btnStart.Click += OnStart;

            _btnShellOnly.Text = Localization.T("IterShellOnly");
            _btnShellOnly.Ghost = true;
            _btnShellOnly.Radius = 8;
            _btnShellOnly.AutoSize = false;
            _btnShellOnly.Height = 32;
            _btnShellOnly.Margin = new Padding(8, 0, 0, 0);
            _btnShellOnly.Click += OnStartShellOnly;

            _btnRollback.Text = Localization.T("IterRollback");
            _btnRollback.Ghost = true;
            _btnRollback.Radius = 8;
            _btnRollback.AutoSize = false;
            _btnRollback.Height = 32;
            _btnRollback.Margin = new Padding(0);
            _btnRollback.Visible = false;
            _btnRollback.Click += OnRollback;

            _btnCommit.Text = Localization.T("IterCommitOnly");
            _btnCommit.Ghost = true;
            _btnCommit.Radius = 8;
            _btnCommit.AutoSize = false;
            _btnCommit.Height = 32;
            _btnCommit.Margin = new Padding(8, 0, 0, 0);
            _btnCommit.Click += OnCommit;

            _btnPush.Text = Localization.T("IterCommitPush");
            _btnPush.Ghost = true;
            _btnPush.Radius = 8;
            _btnPush.AutoSize = false;
            _btnPush.Height = 32;
            _btnPush.Margin = new Padding(8, 0, 0, 0);
            _btnPush.Click += OnCommitPush;

            _btnClose.Text = Localization.T("SettingsCancel");
            _btnClose.Ghost = true;
            _btnClose.Radius = 8;
            _btnClose.AutoSize = false;
            _btnClose.Height = 32;
            _btnClose.Margin = new Padding(8, 0, 0, 0);
            _btnClose.Click += OnClose;

            _btnImprove.Ghost = true;
            _btnImprove.Radius = 8;
            // 纯图标按钮：固定正方形，不再按文字自适应
            _btnImprove.Width = 34;
            _btnImprove.Height = 32;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Muted);
            _btnImprove.Margin = new Padding(0, 0, 8, 0);
            _btnImprove.Click += OnImprovePage;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            _buttonsRight.Controls.Add(_btnStart);
            _buttonsRight.Controls.Add(_btnShellOnly);
            _buttonsRight.Controls.Add(_btnRollback);
            _buttonsRight.Controls.Add(_btnCommit);
            _buttonsRight.Controls.Add(_btnPush);
            _buttonsRight.Controls.Add(_btnClose);
            _buttons.Controls.Add(_btnImprove, 0, 0);
            _buttons.Controls.Add(_buttonsRight, 2, 0);

            _planScroll.Controls.Add(_planHost);
            _root.Controls.Add(_planScroll, 0, 0);
            _root.Controls.Add(_lblSummary, 0, 1);
            _root.Controls.Add(_txtSummary, 0, 2);
            _root.Controls.Add(_lblLog, 0, 3);
            _root.Controls.Add(_txtLog, 0, 4);
            _root.Controls.Add(_modeRow, 0, 5);
            _root.Controls.Add(_lblStatus, 0, 6);
            _root.Controls.Add(_buttons, 0, 7);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            ClientSize = new Size(900, 640);
            MinimumSize = new Size(700, 480);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Text = Localization.T("IterTitle");
            Controls.Add(_root);
            ResumeLayout(false);
        }
    }
}
