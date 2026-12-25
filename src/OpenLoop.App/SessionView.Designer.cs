namespace OpenLoop.App
{
    partial class SessionView
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private TableLayoutPanel _header;
        private AntdUI.Label _lblTitle;
        private FlowLayoutPanel _headerRight;
        private AntdUI.Checkbox _chkSelect;
        private AntdUI.Dropdown _selMenu;
        private AntdUI.Button _btnPanel;
        private AntdUI.Button _btnSummary;
        private Panel _headerLine;
        private SplitContainer _upperSplit;
        private SplitContainer _targetSplit;
        private TargetPane _targetPane;
        private SidebarExplorer _explorer;
        private ChatFlow.ChatFlowControl _chat;
        private TableLayoutPanel _side;
        private AntdUI.Segmented _sideTabs;
        private AntdUI.Button _btnPendingSurveys;
        private Panel _sideHost;
        private FlowLayoutPanel _loopFlow;
        private FlowLayoutPanel _detailFlow;
        private SideWorkView _sideBtw;
        private FilePreviewView _fileView;
        private PuppetActionView _puppetView;
        private LoopAppView _loopAppView;
        private BrowserView _browser;
        private TableLayoutPanel _detailGrid;
        private FlowLayoutPanel _rowWorkspace;
        private FlowLayoutPanel _rowContext;
        private AntdUI.Button _btnOpenWorkspace;
        private AntdUI.Label _lblDWorkspace;
        private AntdUI.Label _lblDModel;
        private AntdUI.Label _lblDSessionId;
        private AntdUI.Label _lblDStarted;
        private AntdUI.Label _lblDEffort;
        private AntdUI.Label _lblDCtx;
        private AntdUI.Select _selDCtx;
        private AntdUI.Label _lblDRounds;
        private AntdUI.Label _lblDCost;
        private AntdUI.Label _lblDStatus;
    private AntdUI.Label _lblDOutside;
        private AntdUI.Switch _switchDOutside;
        private AntdUI.Label _lblDSensitive;
        private AntdUI.Switch _switchDSensitive;
        private FlowLayoutPanel _permBox;
        private TableLayoutPanel _permRowOutside;
        private TableLayoutPanel _permRowSensitive;
        private AntdUI.Label _lblDSecurityReview;
        private AntdUI.Switch _switchDSecurityReview;
        private TableLayoutPanel _permRowSecurityReview;
        private AntdUI.Button _btnTempCleanup;
        private AntdUI.Label _lblDef;
        private AntdUI.Label _lblTasks;
        private AntdUI.Label _lblTrace;
        private AntdUI.Label _lblStatus;
        private AntdUI.Label _lblEvolveHint;
        private AntdUI.Button _btnDrafts;
        private AntdUI.Button _btnReport;
        private AntdUI.Button _btnEvolve;
        private AntdUI.Button _btnRollback;
        private AntdUI.Button _btnRule;
        private AntdUI.Button _btnPrompt;
        private AntdUI.Button _btnAgents;
        private AntdUI.Button _btnWorkspaceConfig;
    private AntdUI.Button _btnTriage;
    private AntdUI.Button _btnSourceFindings;
    private AntdUI.Button _btnVerify;
    private SunkenSeparator _sepLedger;
        private AntdUI.Button _btnMode;
        private AntdUI.Label _lblCandidate;
        private TableLayoutPanel _inputArea;
        private AntdUI.Input _txtInput;
        private TableLayoutPanel _toolbar;
        private FlowLayoutPanel _toolbarRight;
        private AntdUI.Dropdown _btnAttach;
        private AntdUI.Label _lblAttach;
        private AntdUI.Select _selImage;
        private AntdUI.Button _btnImage;
        private AntdUI.Select _selProvider;
        private AntdUI.Select _selModel;
        private AntdUI.Select _selEffort;
        private AntdUI.Switch _freeSwitch;
        private AntdUI.Label _lblFree;
        private AntdUI.Progress _ctx;
        private AntdUI.Button _btnSend;
        private PendingQueueView _pending;
        private AntdUI.Label _lblPath;
        private ToolTip _tips;
        private CommandPopup _cmdPopup;

        internal void DetachSurveyEvents() => OpenLoop.Core.Store.SurveyStore.Changed -= OnSurveyChanged;

        protected override void Dispose(bool disposing)
        {
            if (disposing) StopSideIdle();
            if (disposing) _tips?.Dispose();
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();
            _cmdPopup = new CommandPopup();

            _root = new TableLayoutPanel();
            _header = new TableLayoutPanel();
            _lblTitle = new AntdUI.Label();
            _headerRight = new FlowLayoutPanel();
            _chkSelect = new AntdUI.Checkbox();
            _selMenu = new AntdUI.Dropdown();
            _btnPanel = new AntdUI.Button();
            _btnSummary = new AntdUI.Button();
            _headerLine = new Panel();
            _upperSplit = new SplitContainer();
            _targetSplit = new SplitContainer();
            _targetPane = new TargetPane();
            _explorer = new SidebarExplorer();
            _chat = new ChatFlow.ChatFlowControl();
            _side = new TableLayoutPanel();
            _sideTabs = new AntdUI.Segmented();
            _sideHost = new Panel();
            _loopFlow = new FlowLayoutPanel();
            _btnPendingSurveys = new AntdUI.Button();
            _detailFlow = new FlowLayoutPanel();
            _detailGrid = new TableLayoutPanel();
            _rowWorkspace = new FlowLayoutPanel();
            _rowContext = new FlowLayoutPanel();
            _btnOpenWorkspace = new AntdUI.Button();
            _lblDWorkspace = new AntdUI.Label();
            _lblDModel = new AntdUI.Label();
            _lblDSessionId = new AntdUI.Label();
            _lblDStarted = new AntdUI.Label();
            _lblDEffort = new AntdUI.Label();
            _lblDCtx = new AntdUI.Label();
            _selDCtx = new AntdUI.Select();
            _lblDRounds = new AntdUI.Label();
            _lblDCost = new AntdUI.Label();
            _lblDStatus = new AntdUI.Label();
            _lblDOutside = new AntdUI.Label();
            _switchDOutside = new AntdUI.Switch();
            _lblDSensitive = new AntdUI.Label();
            _switchDSensitive = new AntdUI.Switch();
            _permBox = new FlowLayoutPanel();
            _permRowOutside = new TableLayoutPanel();
            _permRowSensitive = new TableLayoutPanel();
            _lblDSecurityReview = new AntdUI.Label();
            _switchDSecurityReview = new AntdUI.Switch();
            _permRowSecurityReview = new TableLayoutPanel();
            _btnTempCleanup = new AntdUI.Button();
            _lblDef = new AntdUI.Label();
            _lblTasks = new AntdUI.Label();
            _lblTrace = new AntdUI.Label();
            _lblStatus = new AntdUI.Label();
            _lblEvolveHint = new AntdUI.Label();
            _btnDrafts = new AntdUI.Button();
            _btnReport = new AntdUI.Button();
            _btnEvolve = new AntdUI.Button();
            _btnTriage = new AntdUI.Button();
            _btnSourceFindings = new AntdUI.Button();
            _btnVerify = new AntdUI.Button();
            _sepLedger = new SunkenSeparator();
            _btnRollback = new AntdUI.Button();
            _btnRule = new AntdUI.Button();
            _btnPrompt = new AntdUI.Button();
            _btnAgents = new AntdUI.Button();
            _btnWorkspaceConfig = new AntdUI.Button();
            _btnMode = new AntdUI.Button();
            _lblCandidate = new AntdUI.Label();
            _inputArea = new TableLayoutPanel();
            _txtInput = new AntdUI.Input();
            _toolbar = new TableLayoutPanel();
            _toolbarRight = new FlowLayoutPanel();
            _selProvider = new AntdUI.Select();
            _selModel = new AntdUI.Select();
            _btnAttach = new AntdUI.Dropdown();
            _lblAttach = new AntdUI.Label();
            _selImage = new AntdUI.Select();
            _btnImage = new AntdUI.Button();
            _freeSwitch = new AntdUI.Switch();
            _lblFree = new AntdUI.Label();
            _selEffort = new AntdUI.Select();
            _ctx = new AntdUI.Progress();
            _btnSend = new AntdUI.Button();
            _pending = new PendingQueueView();
            _lblPath = new AntdUI.Label();

            SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)_upperSplit).BeginInit();
            _upperSplit.Panel1.SuspendLayout();
            _upperSplit.Panel2.SuspendLayout();
            _upperSplit.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)_targetSplit).BeginInit();
            _targetSplit.Panel1.SuspendLayout();
            _targetSplit.Panel2.SuspendLayout();
            _targetSplit.SuspendLayout();

            // root
            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 3;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 1F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.BackColor = UiStyle.Page;

            // session header
            _header.Dock = DockStyle.Fill;
            _header.ColumnCount = 3;
            _header.RowCount = 1;
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _header.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _header.BackColor = UiStyle.Surface;
            _header.Padding = new Padding(16, 0, 10, 0);

            _lblTitle.Name = "lblTitle";
            _lblTitle.Dock = DockStyle.Fill;
            _lblTitle.Text = Localization.T("会话");
            _lblTitle.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            _lblTitle.ForeColor = UiStyle.Text;
            _lblTitle.TextAlign = ContentAlignment.MiddleLeft;
            _lblTitle.AutoEllipsis = true;
            _lblTitle.Margin = new Padding(0);

            _headerRight.Dock = DockStyle.Fill;
            _headerRight.FlowDirection = FlowDirection.RightToLeft;
            _headerRight.WrapContents = false;
            _headerRight.AutoSize = true;
            _headerRight.Margin = new Padding(0);

            _chkSelect.Name = "chkSelect";
            _chkSelect.Text = Localization.T("选择");
            // AutoSize 会让勾选框比同排按钮高一截（250% DPI 下实测 78 vs 69），顶对齐就变成“下沉”；
            // 固定成和按钮一样的 30，整排才真正垂直居中。
            _chkSelect.AutoSize = false;
            _chkSelect.Width = 56;
            _chkSelect.Height = 30;
            _chkSelect.ForeColor = UiStyle.Muted;
            _chkSelect.Margin = new Padding(0, 5, 3, 5);
            _chkSelect.CheckedChanged += OnSelectModeChanged;

            _selMenu.Name = "selMenu";
            _selMenu.Text = Localization.T("操作");
            _selMenu.Width = 84;
            _selMenu.Height = 30;
            _selMenu.Ghost = true;
            _selMenu.Radius = 8;
            _selMenu.Margin = new Padding(0, 5, 8, 5);
            _selMenu.SelectedValueChanged += OnSelectAction;
            _selMenu.Items.Add(new AntdUI.SelectItem(Localization.T("复制")) { Tag = "copy" });
            _selMenu.Items.Add(new AntdUI.SelectItem(Localization.T("转给 Loop")) { Tag = "loop" });
            _selMenu.Items.Add(new AntdUI.SelectItem(Localization.T("删除")) { Tag = "delete" });

            _btnPanel.Name = "btnPanel";
            _btnPanel.Width = 36;
            _btnPanel.Height = 30;
            _btnPanel.Ghost = true;
            _btnPanel.Radius = 8;
            _btnPanel.IconSvg = UiIcons.Of(UiIcons.PanelOpen, UiStyle.Text);
            _btnPanel.Margin = new Padding(0, 5, 0, 5);
            _btnPanel.Click += OnToggleSide;

            _btnSummary.Name = "btnSummary";
            _btnSummary.Width = 30;
            _btnSummary.Height = 30;
            _btnSummary.Ghost = true;
            _btnSummary.Radius = 8;
            _btnSummary.IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Muted);
            _btnSummary.Margin = new Padding(0, 5, 6, 5);
            _btnSummary.Click += OnSummarize;

            // 「改进此页」已移除：上下文百分比右侧不再放按钮（右键菜单仍保留入口）

            _header.Controls.Add(_btnSummary, 0, 0);
            _header.Controls.Add(_lblTitle, 1, 0);
            _header.Controls.Add(_headerRight, 2, 0);

            _headerLine.Dock = DockStyle.Fill;
            _headerLine.BackColor = UiStyle.Border;
            _headerLine.Margin = new Padding(0);

            // 一个纵向拆分：左栏 = 聊天流 + 队列 + 输入区，右栏 = 详情/旁路/Loop/文件
            _upperSplit.Dock = DockStyle.Fill;
            _upperSplit.Orientation = Orientation.Vertical;
            _upperSplit.SplitterWidth = 8;
            _upperSplit.FixedPanel = FixedPanel.Panel2;
            _upperSplit.BackColor = UiStyle.Page;
            // 聊天区所在的 Panel1 显式铺聊天底色：留白、resize 时新露出的那一条都要与 ChatFlow 同色
            // （不设就用系统默认 Control 色，深色主题下是一块近黑，放大窗口时先看到它再被聊天区盖住）
            _upperSplit.Panel1.BackColor = UiStyle.Surface;
            // 右侧栏那一格同理：侧栏进出/收起时露出的底也是系统默认 Control 色，垫一档聊天底色
            _upperSplit.Panel2.BackColor = UiStyle.Surface;
            // 右侧栏默认收起
            _upperSplit.Panel2Collapsed = true;

            // 目标中心会话：左侧目标文本（只读渲染、可独立成窗），右侧仍是聊天与侧栏
            _targetSplit.Dock = DockStyle.Fill;
            _targetSplit.Orientation = Orientation.Vertical;
            _targetSplit.SplitterWidth = 8;
            _targetSplit.FixedPanel = FixedPanel.Panel1;
            _targetSplit.BackColor = UiStyle.Page;
            // 与上面同理：面板自己不设底色就用系统默认 Control 色，变大时新露出的那一条会闪一下
            _targetSplit.Panel2.BackColor = UiStyle.Page;
            // 左栏（侧栏浏览器 / TCF）：底色跟控件一致（浅色主题白、深色主题 Surface），不露系统灰
            _targetSplit.Panel1.BackColor = UiStyle.Surface;
            _targetSplit.Panel1Collapsed = true;
            _targetSplit.Panel1MinSize = 240;
            _targetPane.Dock = DockStyle.Fill;
            _explorer.Dock = DockStyle.Fill;
            _explorer.Visible = false;
            _targetSplit.Panel1.Controls.Add(_targetPane);
            _targetSplit.Panel1.Controls.Add(_explorer);
            _targetSplit.Panel2.Controls.Add(_upperSplit);

            _chat.Dock = DockStyle.Fill;
            _chat.BackColor = UiStyle.Surface;
            _chat.Margin = new Padding(0);
            _chat.ChatFont = AppFont.Chat();
            _upperSplit.Panel1.Controls.Add(_chat);

            _side.Dock = DockStyle.Fill;
            _side.ColumnCount = 1;
            _side.RowCount = 2;
            _side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _side.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _side.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _side.BackColor = UiStyle.Surface;
            _side.Padding = new Padding(14, 12, 10, 10);

            _sideTabs.Name = "sideTabs";
            _sideTabs.Dock = DockStyle.Fill;
            _sideTabs.Height = 32;
            _sideTabs.Margin = new Padding(0);
            _sideTabs.Items.Add(new AntdUI.SegmentedItem { Text = Localization.T("TabDetail") });
            // 「旁路」「Puppet」「LoopApp」页都不预置：分别是 /btw、/puppet、/loopapp 用到时才插
            _sideTabs.Items.Add(new AntdUI.SegmentedItem { Text = "Harness" });
            // 「网页」页不预置：只有 Agent 打开浏览器时才插入，用户点不出一个空 WebView
            _sideTabs.SelectIndex = 0;
            _sideTabs.SelectIndexChanged += OnSidePageChanged;
            _sideTabs.MouseUp += OnSideTabsMouseUp;

            _sideHost.Dock = DockStyle.Fill;
            _sideHost.Margin = new Padding(0, 8, 0, 0);

            _loopFlow.Dock = DockStyle.Fill;
            _loopFlow.FlowDirection = FlowDirection.TopDown;
            _loopFlow.WrapContents = false;
            _loopFlow.AutoScroll = true;
            _loopFlow.Layout += OnFlowLayout;

            _detailFlow.Dock = DockStyle.Fill;
            _detailFlow.FlowDirection = FlowDirection.TopDown;
            _detailFlow.WrapContents = false;
            _detailFlow.AutoScroll = true;
            _detailFlow.Layout += OnFlowLayout;
            _detailFlow.Visible = false;

            _sideBtw = new SideWorkView { Dock = DockStyle.Fill, Visible = false };
            _fileView = new FilePreviewView { Dock = DockStyle.Fill, Visible = false };
            _puppetView = new PuppetActionView { Dock = DockStyle.Fill, Visible = false };
            _loopAppView = new LoopAppView { Dock = DockStyle.Fill, Visible = false };

            // 多行说明：AutoSize 只按单行量高度，长句会被裁成一行（F-20ed0f28）；
            // 宽高由 SessionView.FitLoopLabels 按换行重算，与 trace / evolve 标签同一套做法
            _lblDef.AutoSize = false;
            _lblDef.TextMultiLine = true;
            _lblDef.MaximumSize = new Size(260, 0);
            _lblDef.Text = "def: —";
            _lblDef.Font = new Font("Segoe UI", 9F);
            _lblDef.ForeColor = UiStyle.Muted;
            _lblDef.Margin = new Padding(0, 0, 0, 8);
            _lblDef.Cursor = Cursors.Hand;
            _lblDef.Click += OnWorkspaceConfig;

            _lblTasks.AutoSize = false;
            _lblTasks.TextMultiLine = true;
            _lblTasks.MaximumSize = new Size(260, 0);
            _lblTasks.Text = Localization.T("考核题: —");
            _lblTasks.Font = new Font("Segoe UI", 9F);
            _lblTasks.ForeColor = UiStyle.Muted;
            _lblTasks.Margin = new Padding(0, 0, 0, 8);
            _lblTasks.Cursor = Cursors.Hand;
            _lblTasks.Click += OnShowTasks;

            _lblTrace.AutoSize = false;
            _lblTrace.Width = 236;
            _lblTrace.Height = 18;
            _lblTrace.TextMultiLine = true;
            _lblTrace.ShowTooltip = false;
            _lblTrace.Text = "trace: —";
            _lblTrace.Font = new Font("Segoe UI", 9F);
            _lblTrace.ForeColor = UiStyle.Muted;
            _lblTrace.Margin = new Padding(0, 0, 0, 8);
            _lblTrace.Cursor = Cursors.Hand;
            _lblTrace.Click += OnOpenTrace;

            _lblStatus.AutoSize = false;
            _lblStatus.TextMultiLine = true;
            _lblStatus.MaximumSize = new Size(260, 0);
            _lblStatus.Text = Localization.T("Status") + ": —";
            _lblStatus.Font = new Font("Segoe UI", 9F);
            _lblStatus.ForeColor = UiStyle.Text;
            _lblStatus.Margin = new Padding(0, 0, 0, 16);

            // 多行说明：AntdUI.Label 的 AutoSize 只按单行量高度，长句会被裁成一行；
            // 宽高改由 FitLoopLabels 按换行重算（与 trace 标签同一套做法）
            _lblEvolveHint.AutoSize = false;
            _lblEvolveHint.TextMultiLine = true;
            _lblEvolveHint.Width = 236;
            _lblEvolveHint.Height = 60;
            _lblEvolveHint.Text = Localization.T("Harness 只改当前工作区的可演进对象（Prompt / Skill / Rule / Limit / Guard）；")
                + Localization.T("系统提示词与 AGENTS.md 经目标会话由模型落盘；候选由真实任务评测对比后采纳。");
            _lblEvolveHint.Font = new Font("Segoe UI", 8F);
            _lblEvolveHint.ForeColor = UiStyle.Muted;
            // 放在按钮组下方：与上方按钮留一段距离，别贴着
            _lblEvolveHint.Margin = new Padding(0, 12, 0, 0);

            _btnMode.Name = "btnMode";
            _btnMode.Text = Localization.T("HarnessModeDirect");
            _btnMode.Radius = 8;
            _btnMode.Height = 34;
            _btnMode.Width = 236;
            _btnMode.IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Text);
            _btnMode.Margin = new Padding(0, 0, 0, 8);
            _btnMode.Click += OnToggleMode;

            _btnDrafts.Name = "btnDrafts";
            _btnDrafts.Text = Localization.T("TaskDrafts");
            _btnDrafts.Radius = 8;
            _btnDrafts.Height = 34;
            _btnDrafts.Width = 236;
            _btnDrafts.IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Text);
            _btnDrafts.Margin = new Padding(0, 0, 0, 8);
            _btnDrafts.Click += OnShowTasks;

            _btnReport.Name = "btnReport";
            _btnReport.Text = Localization.T("EvalReports");
            _btnReport.Radius = 8;
            _btnReport.Height = 34;
            _btnReport.Width = 236;
            _btnReport.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnReport.Margin = new Padding(0, 0, 0, 8);
            _btnReport.Click += OnOpenReports;

            _btnEvolve.Name = "btnEvolve";
            _btnEvolve.Text = Localization.T("LedgerHarnessFindings");
            _btnEvolve.Radius = 8;
            _btnEvolve.Height = 34;
            _btnEvolve.Width = 236;
            _btnEvolve.IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Text);
            _btnEvolve.Margin = new Padding(0, 0, 0, 8);
            _btnEvolve.Click += OnEvolve;

            // 「问题分诊」「源码问题」：与 Loop 侧 HarnessView 同一套，打开账本并直接落到对应页签
            _btnTriage.Name = "btnTriage";
            _btnTriage.Text = Localization.T("LedgerTriage");
            _btnTriage.Radius = 8;
            _btnTriage.Height = 34;
            _btnTriage.Width = 236;
            _btnTriage.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnTriage.Margin = new Padding(0, 0, 0, 8);
            _btnTriage.Click += OnOpenLedgerTab;

            _btnSourceFindings.Name = "btnSourceFindings";
            _btnSourceFindings.Text = Localization.T("LedgerSourceFindings");
            _btnSourceFindings.Radius = 8;
            _btnSourceFindings.Height = 34;
            _btnSourceFindings.Width = 236;
            _btnSourceFindings.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnSourceFindings.Margin = new Padding(0, 0, 0, 8);
            _btnSourceFindings.Click += OnOpenLedgerTab;

            _btnVerify.Name = "btnVerify";
            _btnVerify.Text = Localization.T("LedgerVerify");
            _btnVerify.Radius = 8;
            _btnVerify.Height = 34;
            _btnVerify.Width = 236;
            _btnVerify.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnVerify.Margin = new Padding(0, 0, 0, 8);
            _btnVerify.Click += OnOpenLedgerTab;

            _btnRollback.Name = "btnRollback";
            _btnRollback.Text = Localization.T("Rollback");
            _btnRollback.Radius = 8;
            _btnRollback.Height = 34;
            _btnRollback.Width = 236;
            _btnRollback.IconSvg = UiIcons.Of(UiIcons.Undo, UiStyle.Text);
            _btnRollback.Margin = new Padding(0, 0, 0, 4);
            _btnRollback.Click += OnRollback;

            _btnRule.Name = "btnRule";
            _btnRule.Text = Localization.T("新增规则");
            _btnRule.Radius = 8;
            _btnRule.Height = 34;
            _btnRule.Width = 236;
            _btnRule.IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Text);
            _btnRule.Margin = new Padding(0, 0, 0, 4);
            _btnRule.Click += OnAddRule;

            // 3D 下沉隔线（SunkenSeparator，与 Loop 侧 HarnessView 同一份样式）：只有上下两条边——
            // 上沿背光压暗、下沿比上沿浅（受光），没有槽底；端头 smoothstep 渐隐。
            // 上半是本工作区的可演进对象入口（直配：对象编辑；评测：演进/考核题），
            // 下半是两种模式都有的账本入口（问题分诊 / 源码问题）。
            // Tag="center" 让 FlowButtons.Center 把它相对按钮组居中。
            // 尺寸由控件自己按 DPI 算（DipWidth 118 DIP、Thickness 2 DIP = 上下沿各 1 DIP），
            // 这里不要再写死 Width/Height
            _sepLedger = new SunkenSeparator();
            _sepLedger.Tag = "center";
            _sepLedger.DipWidth = 118;              // 不超过按钮宽度（236）的一半
            _sepLedger.Thickness = 2;               // 2 DIP（上下沿各 1 DIP），控件按 DeviceDpi 换算成物理像素
            _sepLedger.Fade = 36;                   // 端头渐隐（DIP，同样按 DPI 换算）
            _sepLedger.Contrast = 0.4f;
            _sepLedger.BackColor = UiStyle.Surface;
            _sepLedger.Margin = new Padding(59, 4, 59, 8);   // 水平居中

            _btnPrompt.Name = "btnPrompt";
            _btnPrompt.Text = Localization.T("HarnessPromptObject");
            _btnPrompt.Radius = 8;
            _btnPrompt.Height = 34;
            _btnPrompt.Width = 236;
            _btnPrompt.IconSvg = UiIcons.Of(UiIcons.Edit, UiStyle.Text);
            _btnPrompt.Margin = new Padding(0, 0, 0, 8);
            _btnPrompt.Click += OnEditPrompt;

            _btnAgents.Name = "btnAgents";
            _btnAgents.Text = Localization.T("HarnessAgentsObject");
            _btnAgents.Radius = 8;
            _btnAgents.Height = 34;
            _btnAgents.Width = 236;
            _btnAgents.IconSvg = UiIcons.Of(UiIcons.Edit, UiStyle.Text);
            _btnAgents.Margin = new Padding(0, 0, 0, 4);
            _btnAgents.Click += OnEditAgents;

            //「Harness 配置」：与 Loop 侧同名同位——就在「编辑 AGENTS.md」下方
            _btnWorkspaceConfig.Name = "btnWorkspaceConfig";
            _btnWorkspaceConfig.Text = Localization.T("HarnessConfigObject");
            _btnWorkspaceConfig.Radius = 8;
            _btnWorkspaceConfig.Height = 34;
            _btnWorkspaceConfig.Width = 236;
            _btnWorkspaceConfig.IconSvg = UiIcons.Of(UiIcons.Settings, UiStyle.Text);
            _btnWorkspaceConfig.Margin = new Padding(0, 0, 0, 8);
            _btnWorkspaceConfig.Click += OnWorkspaceConfig;

            _lblCandidate.AutoSize = false;
            _lblCandidate.TextMultiLine = true;
            _lblCandidate.Width = 236;
            _lblCandidate.Height = 20;
            _lblCandidate.Text = Localization.T("HarnessEvalIntro");
            _lblCandidate.Font = new Font("Segoe UI", 8F);
            _lblCandidate.ForeColor = UiStyle.Muted;
            _lblCandidate.Margin = new Padding(0, 2, 0, 6);

            DetailRows.ConfigureGrid(_detailGrid);
            DetailRows.ConfigureHugLabel(_lblDWorkspace);
            DetailRows.ConfigureLabel(_lblDSessionId);
            _lblDSessionId.ShowTooltip = false;
            DetailRows.EnableSessionIdMenu(_lblDSessionId, () => Session?.Id, OpenSessionLink);
            DetailRows.ConfigureLabel(_lblDStarted);
            DetailRows.ConfigureLabel(_lblDModel);
            DetailRows.ConfigureLabel(_lblDEffort);
            DetailRows.ConfigureHugLabel(_lblDCtx);
            DetailRows.ConfigureLabel(_lblDRounds);
            DetailRows.ConfigureLabel(_lblDCost);
            DetailRows.ConfigureLabel(_lblDStatus);
            _lblDWorkspace.Text = Localization.T("Workspace") + ": —";
            _lblDWorkspace.ShowTooltip = false;   // 用 _tips 显示全路径，不要 AntdUI 自己的全文 tooltip
            _lblDSessionId.Text = Localization.T("SessionId") + ": —";
            _lblDStarted.Text = Localization.T("Start") + ": —";
            _lblDModel.Text = Localization.T("Model") + ": —";
            _lblDEffort.Text = Localization.T("Effort") + ": —";
            _lblDCtx.Text = Localization.T("Context") + ": —";
            _lblDRounds.Text = Localization.T("Rounds") + ": —";
            _lblDCost.Text = Localization.T("Cost") + ": —";
            _lblDStatus.Text = Localization.T("Status") + ": —";
            _lblDModel.ForeColor = UiStyle.Text;
            _lblDWorkspace.ForeColor = UiStyle.Text;
            _lblDSessionId.ForeColor = UiStyle.Text;
            _lblDStarted.ForeColor = UiStyle.Text;
            _lblDRounds.ForeColor = UiStyle.Text;
            _lblDStatus.ForeColor = UiStyle.Text;

            DetailRows.ConfigureRow(_rowWorkspace);
            DetailRows.ConfigureIconButton(_btnOpenWorkspace);
            DetailRows.ConfigureRow(_rowContext);
            DetailRows.ConfigureContextSelect(_selDCtx);
            _selDCtx.SelectedValueChanged += OnContextLimitChanged;

            _switchDOutside.CheckedChanged += OnDetailPermChanged;
            _switchDSensitive.CheckedChanged += OnDetailPermChanged;
            _switchDSecurityReview.CheckedChanged += OnDetailSecurityReviewChanged;

            PermissionRows.ConfigureLabel(_lblDOutside, "OutsideWriteWorkspace");
            PermissionRows.ConfigureSwitch(_switchDOutside);
            PermissionRows.ConfigureLabel(_lblDSensitive, "SensitiveWorkspace");
            PermissionRows.ConfigureSwitch(_switchDSensitive);
            PermissionRows.ConfigureLabel(_lblDSecurityReview, "SecurityReview");
            PermissionRows.ConfigureSwitch(_switchDSecurityReview);
            PermissionRows.ConfigureBox(_permBox);
            PermissionRows.ConfigureRow(_permRowOutside);
            _permRowOutside.Controls.Add(_lblDOutside, 0, 0);
            _permRowOutside.Controls.Add(_switchDOutside, 1, 0);
            PermissionRows.ConfigureRow(_permRowSensitive);
            _permRowSensitive.Controls.Add(_lblDSensitive, 0, 0);
            _permRowSensitive.Controls.Add(_switchDSensitive, 1, 0);
            PermissionRows.ConfigureRow(_permRowSecurityReview);
            _permRowSecurityReview.Controls.Add(_lblDSecurityReview, 0, 0);
            _permRowSecurityReview.Controls.Add(_switchDSecurityReview, 1, 0);
            _permBox.Controls.Add(_permRowOutside);
            _permBox.Controls.Add(_permRowSensitive);
            _permBox.Controls.Add(_permRowSecurityReview);

            // 「清理临时产物」：本会话工作区 .openloop\tmp 的盘点与清理（只动工作区内），
            // 放在审批开关下方，点开独立的非模态清理窗。
            _btnTempCleanup.Name = "btnTempCleanup";
            _btnTempCleanup.Text = Localization.T("CleanTempArtifacts");
            _btnTempCleanup.Radius = 8;
            _btnTempCleanup.Height = 34;
            _btnTempCleanup.Width = 236;
            _btnTempCleanup.IconSvg = UiIcons.Of(UiIcons.Trash, UiStyle.Text);
            _btnTempCleanup.Margin = new Padding(0, 12, 0, 0);
            _btnTempCleanup.Click += OnCleanTempArtifacts;

            _btnPendingSurveys.Text = Localization.T("待答 0");
            _btnPendingSurveys.Type = AntdUI.TTypeMini.Primary;
            _btnPendingSurveys.Ghost = true;
            _btnPendingSurveys.Radius = 8;
            _btnPendingSurveys.Width = 120;
            _btnPendingSurveys.Height = 30;
            _btnPendingSurveys.Margin = new Padding(0, 0, 0, 8);
            _btnPendingSurveys.Visible = false;
            _btnPendingSurveys.Click += OnOpenPendingSurveys;

            _btnOpenWorkspace.Name = "btnOpenWorkspace";
            _btnOpenWorkspace.IconSvg = UiIcons.Of(UiIcons.Folder, UiStyle.Text);
            _btnOpenWorkspace.Click += OnOpenWorkspace;

            _loopFlow.Controls.Add(_btnPendingSurveys);
            _loopFlow.Controls.Add(_lblDef);
            _loopFlow.Controls.Add(_lblTasks);
            _loopFlow.Controls.Add(_lblTrace);
            _loopFlow.Controls.Add(_lblStatus);
            _loopFlow.Controls.Add(_btnMode);
            _loopFlow.Controls.Add(_btnDrafts);
            _loopFlow.Controls.Add(_btnReport);
            _loopFlow.Controls.Add(_btnEvolve);
            _loopFlow.Controls.Add(_btnRollback);
            _loopFlow.Controls.Add(_btnRule);
            // 对象编辑入口（编辑系统提示词 / 编辑 AGENTS.md / Harness 配置）：直配模式下的主入口，放隔线上方
            _loopFlow.Controls.Add(_btnPrompt);
            _loopFlow.Controls.Add(_btnAgents);
            _loopFlow.Controls.Add(_btnWorkspaceConfig);
            _loopFlow.Controls.Add(_sepLedger);
            _loopFlow.Controls.Add(_btnTriage);
            _loopFlow.Controls.Add(_btnSourceFindings);
            _loopFlow.Controls.Add(_btnVerify);
            _loopFlow.Controls.Add(_lblCandidate);
            // 说明文字放最后：所有按钮之下，占住底部空白区
            _loopFlow.Controls.Add(_lblEvolveHint);

            _rowWorkspace.Controls.Add(_lblDWorkspace);
            _rowWorkspace.Controls.Add(_btnOpenWorkspace);
            _rowContext.Controls.Add(_lblDCtx);
            _rowContext.Controls.Add(_selDCtx);
            _detailGrid.Controls.Add(_rowWorkspace, 0, 0);
            _detailGrid.SetColumnSpan(_rowWorkspace, 2);
            _detailGrid.Controls.Add(_lblDSessionId, 0, 1);
            _detailGrid.Controls.Add(_lblDStarted, 1, 1);
            _detailGrid.Controls.Add(_lblDModel, 0, 2);
            _detailGrid.SetColumnSpan(_lblDModel, 2);
            _detailGrid.Controls.Add(_rowContext, 0, 3);
            _detailGrid.Controls.Add(_lblDEffort, 1, 3);
            _detailGrid.Controls.Add(_lblDRounds, 0, 4);
            _detailGrid.Controls.Add(_lblDCost, 1, 4);
            _detailGrid.Controls.Add(_lblDStatus, 0, 5);
            _detailGrid.SetColumnSpan(_lblDStatus, 2);
            _detailFlow.Controls.Add(_detailGrid);
            // 审批豁免是全局设置、不是动作按钮：放在按钮组下方，单独一组
            _detailFlow.Controls.Add(_permBox);
            _detailFlow.Controls.Add(_btnTempCleanup);

            _sideHost.Controls.Add(_loopFlow);
            _sideHost.Controls.Add(_detailFlow);
            _sideHost.Controls.Add(_sideBtw);
            _sideHost.Controls.Add(_fileView);
            _sideHost.Controls.Add(_puppetView);
            _sideHost.Controls.Add(_loopAppView);
            _side.Controls.Add(_sideTabs, 0, 0);
            _side.Controls.Add(_sideHost, 0, 1);
            _upperSplit.Panel2.Controls.Add(_side);

            // input area
            _inputArea.Dock = DockStyle.Bottom;
            _inputArea.Height = 196;
            _inputArea.ColumnCount = 1;
            _inputArea.RowCount = 2;
            _inputArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _inputArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _inputArea.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _inputArea.BackColor = UiStyle.Page;
            _inputArea.Padding = new Padding(16, 4, 16, 2);

            _txtInput.Name = "txtInput";
            _txtInput.Dock = DockStyle.Fill;
            _txtInput.Multiline = true;
            // AntdUI 只在 AutoScroll 打开时画滚动条，且自己按「文本高度超出可视区」决定显不显示
            _txtInput.AutoScroll = true;
            _txtInput.AcceptsTab = true;
            _txtInput.Radius = 10;
            _txtInput.BorderWidth = 1;
            _txtInput.BackColor = UiStyle.Surface;
            _txtInput.Font = new Font("Segoe UI", 10F);
            _txtInput.PlaceholderText = Localization.T("ComposerHint");
            _txtInput.KeyDown += OnInputKeyDown;
            _txtInput.TextChanged += OnInputTextChanged;

            _toolbar.Dock = DockStyle.Fill;
            _toolbar.ColumnCount = 3;
            _toolbar.RowCount = 1;
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _toolbar.Margin = new Padding(0, 4, 0, 0);

            _lblPath.Name = "lblPath";
            // 按文字量宽：定宽 220 时短路径留一大块空白（窄模式下工具条因此空出半截），
            // 长路径又会挤到右侧控件。AutoSize + 上限 220 设计单位：短名贴合文字、长名仍按省略号截断。
            _lblPath.AutoSize = true;
            _lblPath.MinimumSize = new Size(0, 30);   // 高度保住 30 的点击区，与同行下拉/按钮同高（30）
            _lblPath.MaximumSize = new Size(220, 0);
            _lblPath.Text = "";
            _lblPath.Font = new Font("Segoe UI", 8.5F);
            _lblPath.ForeColor = UiStyle.Muted;
            _lblPath.PrefixSvg = UiIcons.Of(UiIcons.Folder, UiStyle.Muted);
            _lblPath.TextAlign = ContentAlignment.MiddleLeft;
            _lblPath.AutoEllipsis = true;
            _lblPath.IconGap = 6;
            // Anchor 只给 Left 时表格按 AutoSize 的文字高度算居中位，MinimumSize 撑到 30 后又不再回算，
            // 实际落点比同行控件低一截（实测 230% DPI 下 Y=22、行高 83、控件高 69，底边被裁）。
            // Top|Left 让它与右侧下拉/按钮都贴在行顶，高度同为 30，文字基线才对得齐。
            _lblPath.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _lblPath.Margin = new Padding(0, 0, 6, 0);
            _lblPath.Cursor = Cursors.Hand;
            _lblPath.Click += OnOpenWorkspace;

            _btnAttach.Name = "btnAttach";
            _btnAttach.Width = 30;
            _btnAttach.Height = 30;
            _btnAttach.Ghost = true;
            _btnAttach.Radius = 8;
            _btnAttach.IconSvg = UiIcons.Of(UiIcons.Attach, UiStyle.Muted);
            _btnAttach.Margin = new Padding(4, 0, 4, 0);
            _btnAttach.MaxCount = 20;
            _btnAttach.SelectedValueChanged += OnAttachMenu;

            _lblAttach.Name = "lblAttach";
            _lblAttach.AutoSize = false;
            _lblAttach.Width = 56;
            _lblAttach.Height = 30;
            _lblAttach.Text = "";
            _lblAttach.Font = new Font("Segoe UI", 8.5F);
            _lblAttach.ForeColor = UiStyle.Muted;
            _lblAttach.TextAlign = ContentAlignment.MiddleLeft;
            _lblAttach.AutoEllipsis = true;
            _lblAttach.Visible = false;
            _lblAttach.Margin = new Padding(0);

            _toolbarRight.Dock = DockStyle.Fill;
            _toolbarRight.FlowDirection = FlowDirection.RightToLeft;
            _toolbarRight.WrapContents = false;
            _toolbarRight.Margin = new Padding(0);

            _selProvider.Name = "selProvider";
            _selProvider.Width = 160;
            _selProvider.Height = 30;
            _selProvider.Radius = 8;
            _selProvider.ListAutoWidth = true;
            _selProvider.PlaceholderText = Localization.T("Provider");
            _selProvider.Margin = new Padding(6, 0, 0, 0);
            _selProvider.SelectedValueChanged += OnProviderChanged;

            _selModel.Name = "selModel";
            _selModel.Width = 260;
            _selModel.Height = 30;
            _selModel.Radius = 8;
            _selModel.ListAutoWidth = true;
            _selModel.PlaceholderText = Localization.T("模型");
            _selModel.PrefixSvg = UiIcons.Of(UiIcons.Model, UiStyle.Muted);
            _selModel.Margin = new Padding(6, 0, 0, 0);
            _selModel.SelectedValueChanged += OnModelChanged;

            _selImage.Name = "selImage";
            _selImage.Width = 200;
            _selImage.Height = 30;
            _selImage.Radius = 8;
            _selImage.ListAutoWidth = true;
            _selImage.PlaceholderText = Localization.T("生图模型");
            _selImage.PrefixSvg = UiIcons.Of(UiIcons.Model, UiStyle.Muted);
            _selImage.Margin = new Padding(6, 0, 0, 0);
            _selImage.Visible = false;
            _selImage.SelectedValueChanged += OnImageModelChanged;

            _btnImage.Name = "btnImage";
            _btnImage.Width = 30;
            _btnImage.Height = 30;
            _btnImage.Ghost = true;
            _btnImage.Radius = 8;
            _btnImage.IconSvg = UiIcons.Of(UiIcons.Image, UiStyle.Muted);
            _btnImage.Margin = new Padding(6, 0, 0, 0);
            _btnImage.Visible = false;
            _btnImage.Click += OnToggleImagePicker;

            _freeSwitch.Name = "freeSwitch";
            _freeSwitch.Width = 40;
            _freeSwitch.Height = 22;
            _freeSwitch.Checked = true;
            _freeSwitch.Margin = new Padding(10, 4, 0, 0);
            _freeSwitch.CheckedChanged += OnFreeToggle;

            _lblFree.Name = "lblFree";
            _lblFree.AutoSize = true;
            _lblFree.Text = Localization.T("FreeOnly");
            _lblFree.Font = new Font("Segoe UI", 9F);
            _lblFree.ForeColor = UiStyle.Muted;
            _lblFree.Margin = new Padding(0, 7, 4, 0);

            _selEffort.Name = "selEffort";
            // 只放得下前缀图标 + 一个字的强度值：选中项本身一个字宽，超出的部分由下拉列表
            // （ListAutoWidth）与事项提示（SelectTips）补全，不必常年占 128 宽。
            _selEffort.Width = EffortSelect.Width;
            _selEffort.Height = 30;
            _selEffort.Radius = 8;
            _selEffort.ListAutoWidth = true;
            _selEffort.PrefixSvg = UiIcons.Of(UiIcons.Effort, UiStyle.Muted);
            _selEffort.Margin = new Padding(6, 0, 0, 0);
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortAuto")) { Tag = "" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortLow")) { Tag = "low" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortMedium")) { Tag = "medium" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortHigh")) { Tag = "high" });
            _selEffort.SelectedIndex = 0;
            _selEffort.SelectedValueChanged += OnEffortChanged;

            _ctx.Name = "ctx";
            _ctx.Width = 26;
            _ctx.Height = 26;
            _ctx.Shape = AntdUI.TShapeProgress.Circle;
            _ctx.TextUnit = "%";
            _ctx.Value = 0F;
            _ctx.Font = new Font("Segoe UI", 6F);
            _ctx.Radius = 3;
            _ctx.Margin = new Padding(0, 5, 8, 5);
            _ctx.Cursor = Cursors.Hand;
            _ctx.Click += OnContextClick;

            // RightToLeft：先加的靠右。可见顺序（左→右）与 Loop 页一致：选择 | 操作 | 上下文 | 侧栏
            _headerRight.Controls.Add(_btnPanel);
            _headerRight.Controls.Add(_ctx);
            _headerRight.Controls.Add(_selMenu);
            _headerRight.Controls.Add(_chkSelect);

            _btnSend.Name = "btnSend";
            _btnSend.Text = Localization.T("Send");
            _btnSend.Type = AntdUI.TTypeMini.Primary;
            _btnSend.Radius = 8;
            _btnSend.Width = 96;
            _btnSend.Height = 30;
            _btnSend.IconSvg = UiIcons.Of(UiIcons.Send, Color.White);
            _btnSend.Margin = new Padding(0);
            _btnSend.Click += OnSendClick;

            _tips.SetToolTip(_btnSend, Localization.T("Send"));

            // pending drawer：贴在聊天区下方、输入框上方，有排队文本时才出现
            _pending.Dock = DockStyle.Bottom;

            // RightToLeft：先加的靠右。可见顺序（左→右）与 Loop 页一致，整条工具条贴右
            _toolbarRight.Controls.Add(_lblAttach);
            _toolbarRight.Controls.Add(_btnAttach);
            _toolbarRight.Controls.Add(_selEffort);
            _toolbarRight.Controls.Add(_lblFree);
            _toolbarRight.Controls.Add(_freeSwitch);
            _toolbarRight.Controls.Add(_selImage);
            _toolbarRight.Controls.Add(_btnImage);
            _toolbarRight.Controls.Add(_selModel);
            _toolbarRight.Controls.Add(_selProvider);

            _toolbar.Controls.Add(_lblPath, 0, 0);
            _toolbar.Controls.Add(_toolbarRight, 1, 0);
            _toolbar.Controls.Add(_btnSend, 2, 0);

            _inputArea.Controls.Add(_txtInput, 0, 0);
            _inputArea.Controls.Add(_toolbar, 0, 1);

            // 左栏：聊天流 + 队列抽屉 + 输入区（后加的先贴底，输入区在最下面；联想列表是浮层，最后加）
            _upperSplit.Panel1.Controls.Add(_pending);
            _upperSplit.Panel1.Controls.Add(_inputArea);
            _upperSplit.Panel1.Controls.Add(_cmdPopup);

            _root.Controls.Add(_header, 0, 0);
            _root.Controls.Add(_headerLine, 0, 1);
            _root.Controls.Add(_targetSplit, 0, 2);

            // “/” 命令联想：浮在输入区上方，不占布局（旧做法占一行，命令多了会把输入框压成一条线）
            _cmdPopup.Name = "cmdPopup";
            _cmdPopup.Dock = DockStyle.None;
            _cmdPopup.Font = new Font("Microsoft YaHei UI", 9.5F);
            _cmdPopup.Accepted += OnCommandAccepted;

            // view
            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            Controls.Add(_root);
            Load += OnViewLoad;

            _upperSplit.Panel1.ResumeLayout(false);
            _upperSplit.Panel2.ResumeLayout(false);
            _upperSplit.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)_upperSplit).EndInit();
            _targetSplit.Panel1.ResumeLayout(false);
            _targetSplit.Panel2.ResumeLayout(false);
            _targetSplit.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)_targetSplit).EndInit();
            ResumeLayout(false);
        }
    }
}
