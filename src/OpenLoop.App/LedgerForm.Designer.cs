using OpenLoop.Core.Store;

namespace OpenLoop.App
{
    partial class LedgerForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private TableLayoutPanel _header;
        private AntdUI.Label _lblTitle;
        private FlowLayoutPanel _modelBar;
        private FlowLayoutPanel _decisionBar;
        private AntdUI.Select _selProvider;
        private AntdUI.Select _selModel;
        private AntdUI.Switch _freeSwitch;
        private AntdUI.Label _lblFree;
        private AntdUI.Select _selEffort;
        private AntdUI.Label _lblModel;
        private AntdUI.Label _lblDecision;
        private AntdUI.Select _selDecisionProvider;
        private AntdUI.Select _selDecisionModel;
        private AntdUI.Switch _decisionFreeSwitch;
        private AntdUI.Label _lblDecisionFree;
        private AntdUI.Label _lblDecisionHint;
        private AntdUI.Tabs _tabs;
        private AntdUI.TabPage _tabUnknown;
        private AntdUI.TabPage _tabSource;
        private AntdUI.TabPage _tabHarness;
        private AntdUI.TabPage _tabSecurity;
        private AntdUI.TabPage _tabVerifyManual;
        private AntdUI.TabPage _tabVerifyPuppet;
        private AntdUI.Button _btnImprove;
        private ToolTip _tips;
        private TableLayoutPanel _pageSource;
        private TableLayoutPanel _pageHarness;
        private TableLayoutPanel _pageSecurity;
        private TableLayoutPanel _pageUnknown;
        private FlowLayoutPanel _filterSource;
        private FlowLayoutPanel _filterHarness;
        private FlowLayoutPanel _filterSecurity;
        private FlowLayoutPanel _filterUnknown;
        private AntdUI.Input _txtSearchSource;
        private AntdUI.Input _txtSearchHarness;
        private AntdUI.Input _txtSearchSecurity;
        private AntdUI.Input _txtSearchUnknown;
        private AntdUI.Select _cboTypeSource;
        private AntdUI.Select _cboTypeHarness;
        private AntdUI.Select _cboTypeUnknown;
        private AntdUI.Select _cboStatusSource;
        private AntdUI.Select _cboStatusHarness;
        private AntdUI.Select _cboStatusSecurity;
        private AntdUI.Select _cboStatusUnknown;
        private AntdUI.Select _cboLevelSource;
        private AntdUI.Select _cboLevelHarness;
        private AntdUI.Select _cboLevelSecurity;
        private AntdUI.Select _cboLevelUnknown;
        private CheckedListBox _lstSource;
        private CheckedListBox _lstHarness;
        private CheckedListBox _lstSecurity;
        private CheckedListBox _lstUnknown;
        private TableLayoutPanel _barSource;
        private TableLayoutPanel _barHarness;
        private TableLayoutPanel _barSecurity;
        private TableLayoutPanel _barUnknown;
        private FlowLayoutPanel _groupSourceLeft;
        private FlowLayoutPanel _groupSourceRight;
        private FlowLayoutPanel _groupHarnessLeft;
        private FlowLayoutPanel _groupHarnessRight;
        private FlowLayoutPanel _groupSecurityLeft;
        private FlowLayoutPanel _groupSecurityRight;
        private FlowLayoutPanel _groupUnknownLeft;
        private FlowLayoutPanel _groupUnknownRight;
        private AntdUI.Button _btnSelectAllSource;
        private AntdUI.Button _btnSelectAllHarness;
        private AntdUI.Button _btnSelectAllSecurity;
        private AntdUI.Button _btnSelectAllUnknown;
        private AntdUI.Button _btnDeleteSource;
        private AntdUI.Button _btnDeleteHarness;
        private AntdUI.Button _btnDeleteSecurity;
        private AntdUI.Button _btnDeleteUnknown;
        private AntdUI.Checkbox _chkHideDoneSource;
        private AntdUI.Checkbox _chkHideDoneHarness;
        private AntdUI.Button _btnCleanupSource;
        private AntdUI.Button _btnCleanupHarness;
        private AntdUI.Button _btnSourceStart;
        private AntdUI.Button _btnSourceRefresh;
        private AntdUI.Button _btnSecurityStart;
        private AntdUI.Button _btnSecurityRefresh;
        private AntdUI.Button _btnGenerate;
        private AntdUI.Button _btnHarnessRefresh;
        private AntdUI.Button _btnUnknownRefresh;
        private AntdUI.Button _btnTriageStart;
        private AntdUI.Label _lblCandidate;
        private TextBox _txtLog;
        private System.Windows.Forms.Timer _timer;

        // 回归核验两页（筛选行 + 列表 + 操作条；筛选行左侧搜索 + 状态，说明文字靠右）
        private TableLayoutPanel _pageVerifyManual;
        private TableLayoutPanel _pageVerifyPuppet;
        private AntdUI.Label _lblVerifyManualHint;
        private AntdUI.Label _lblVerifyPuppetHint;
        private FlowLayoutPanel _filterVerifyManual;
        private FlowLayoutPanel _filterVerifyPuppet;
        private AntdUI.Input _txtSearchVerifyManual;
        private AntdUI.Input _txtSearchVerifyPuppet;
        private AntdUI.Select _cboStatusVerifyManual;
        private AntdUI.Select _cboStatusVerifyPuppet;
        private CheckedListBox _lstVerifyManual;
        private CheckedListBox _lstVerifyPuppet;
        private TableLayoutPanel _barVerifyManual;
        private TableLayoutPanel _barVerifyPuppet;
        private FlowLayoutPanel _groupVerifyManualLeft;
        private FlowLayoutPanel _groupVerifyManualRight;
        private FlowLayoutPanel _groupVerifyPuppetLeft;
        private FlowLayoutPanel _groupVerifyPuppetRight;
        private AntdUI.Button _btnSelectAllVerifyManual;
        private AntdUI.Button _btnSelectAllVerifyPuppet;
        private AntdUI.Button _btnDeleteVerifyManual;
        private AntdUI.Button _btnDeleteVerifyPuppet;
        private AntdUI.Button _btnPassVerifyManual;
        private AntdUI.Button _btnPassVerifyPuppet;
        private AntdUI.Button _btnClassifyVerify;
        private AntdUI.Button _btnManualAssist;
        private AntdUI.Button _btnVerifyStart;
        private AntdUI.Button _btnVerifyManualRefresh;
        private AntdUI.Button _btnVerifyPuppetRefresh;
        private AntdUI.Select _cboKindVerifyManual;
        private AntdUI.Select _cboKindVerifyPuppet;
        private AntdUI.Checkbox _chkHideVerifiedManual;
        private AntdUI.Checkbox _chkHideVerifiedPuppet;
        private AntdUI.TabPage _tabMemory;
        private TableLayoutPanel _pageMemory;
        private FlowLayoutPanel _filterMemory;
        private AntdUI.Input _txtSearchMemory;
        private AntdUI.Select _cboStatusMemory;
        private CheckedListBox _lstMemory;
        private TableLayoutPanel _barMemory;
        private FlowLayoutPanel _groupMemoryLeft;
        private FlowLayoutPanel _groupMemoryRight;
        private AntdUI.Button _btnSelectAllMemory;
        private AntdUI.Button _btnDeleteMemory;
        private AntdUI.Button _btnMemoryRefresh;
        private AntdUI.Button _btnMemoryOrganize;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer?.Stop();
                if (components != null) components.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();

            _root = new TableLayoutPanel();
            _header = new TableLayoutPanel();
            _lblTitle = new AntdUI.Label();
            _modelBar = new FlowLayoutPanel();
            _decisionBar = new FlowLayoutPanel();
            _selProvider = new AntdUI.Select();
            _selModel = new AntdUI.Select();
            _freeSwitch = new AntdUI.Switch();
            _lblFree = new AntdUI.Label();
            _selEffort = new AntdUI.Select();
            _lblModel = new AntdUI.Label();
            _lblDecision = new AntdUI.Label();
            _selDecisionProvider = new AntdUI.Select();
            _selDecisionModel = new AntdUI.Select();
            _decisionFreeSwitch = new AntdUI.Switch();
            _lblDecisionFree = new AntdUI.Label();
            _lblDecisionHint = new AntdUI.Label();
            _tabs = new AntdUI.Tabs();
            _tabUnknown = new AntdUI.TabPage();
            _tabSource = new AntdUI.TabPage();
            _tabHarness = new AntdUI.TabPage();
            _tabSecurity = new AntdUI.TabPage();
            _tabVerifyManual = new AntdUI.TabPage();
            _tabVerifyPuppet = new AntdUI.TabPage();
            _pageVerifyManual = new TableLayoutPanel();
            _pageVerifyPuppet = new TableLayoutPanel();
            _lblVerifyManualHint = new AntdUI.Label();
            _lblVerifyPuppetHint = new AntdUI.Label();
            _filterVerifyManual = new FlowLayoutPanel();
            _filterVerifyPuppet = new FlowLayoutPanel();
            _txtSearchVerifyManual = new AntdUI.Input();
            _txtSearchVerifyPuppet = new AntdUI.Input();
            _cboStatusVerifyManual = new AntdUI.Select();
            _cboStatusVerifyPuppet = new AntdUI.Select();
            _lstVerifyManual = new CheckedListBox();
            _lstVerifyPuppet = new CheckedListBox();
            _barVerifyManual = new TableLayoutPanel();
            _barVerifyPuppet = new TableLayoutPanel();
            _groupVerifyManualLeft = new FlowLayoutPanel();
            _groupVerifyManualRight = new FlowLayoutPanel();
            _groupVerifyPuppetLeft = new FlowLayoutPanel();
            _groupVerifyPuppetRight = new FlowLayoutPanel();
            _btnSelectAllVerifyManual = new AntdUI.Button();
            _btnSelectAllVerifyPuppet = new AntdUI.Button();
            _btnDeleteVerifyManual = new AntdUI.Button();
            _btnDeleteVerifyPuppet = new AntdUI.Button();
            _btnPassVerifyManual = new AntdUI.Button();
            _btnPassVerifyPuppet = new AntdUI.Button();
            _btnClassifyVerify = new AntdUI.Button();
            _btnManualAssist = new AntdUI.Button();
            _btnVerifyStart = new AntdUI.Button();
            _btnVerifyManualRefresh = new AntdUI.Button();
            _btnVerifyPuppetRefresh = new AntdUI.Button();
            _cboKindVerifyManual = new AntdUI.Select();
            _cboKindVerifyPuppet = new AntdUI.Select();
            _chkHideVerifiedManual = new AntdUI.Checkbox();
            _chkHideVerifiedPuppet = new AntdUI.Checkbox();
            _tabMemory = new AntdUI.TabPage();
            _pageMemory = new TableLayoutPanel();
            _filterMemory = new FlowLayoutPanel();
            _txtSearchMemory = new AntdUI.Input();
            _cboStatusMemory = new AntdUI.Select();
            _lstMemory = new CheckedListBox();
            _barMemory = new TableLayoutPanel();
            _groupMemoryLeft = new FlowLayoutPanel();
            _groupMemoryRight = new FlowLayoutPanel();
            _btnSelectAllMemory = new AntdUI.Button();
            _btnDeleteMemory = new AntdUI.Button();
            _btnMemoryRefresh = new AntdUI.Button();
            _btnMemoryOrganize = new AntdUI.Button();
            _pageSource = new TableLayoutPanel();
            _pageHarness = new TableLayoutPanel();
            _pageSecurity = new TableLayoutPanel();
            _pageUnknown = new TableLayoutPanel();
            _filterSource = new FlowLayoutPanel();
            _filterHarness = new FlowLayoutPanel();
            _filterSecurity = new FlowLayoutPanel();
            _filterUnknown = new FlowLayoutPanel();
            _txtSearchSource = new AntdUI.Input();
            _txtSearchHarness = new AntdUI.Input();
            _txtSearchSecurity = new AntdUI.Input();
            _txtSearchUnknown = new AntdUI.Input();
            _cboTypeSource = new AntdUI.Select();
            _cboTypeHarness = new AntdUI.Select();
            _cboTypeUnknown = new AntdUI.Select();
            _cboStatusSource = new AntdUI.Select();
            _cboStatusHarness = new AntdUI.Select();
            _cboStatusSecurity = new AntdUI.Select();
            _cboStatusUnknown = new AntdUI.Select();
            _cboLevelSource = new AntdUI.Select();
            _cboLevelHarness = new AntdUI.Select();
            _cboLevelSecurity = new AntdUI.Select();
            _cboLevelUnknown = new AntdUI.Select();
            _lstSource = new CheckedListBox();
            _lstHarness = new CheckedListBox();
            _lstSecurity = new CheckedListBox();
            _lstUnknown = new CheckedListBox();
            _barSource = new TableLayoutPanel();
            _barHarness = new TableLayoutPanel();
            _barSecurity = new TableLayoutPanel();
            _barUnknown = new TableLayoutPanel();
            _groupSourceLeft = new FlowLayoutPanel();
            _groupSourceRight = new FlowLayoutPanel();
            _groupHarnessLeft = new FlowLayoutPanel();
            _groupHarnessRight = new FlowLayoutPanel();
            _groupSecurityLeft = new FlowLayoutPanel();
            _groupSecurityRight = new FlowLayoutPanel();
            _groupUnknownLeft = new FlowLayoutPanel();
            _groupUnknownRight = new FlowLayoutPanel();
            _btnSelectAllSource = new AntdUI.Button();
            _btnSelectAllHarness = new AntdUI.Button();
            _btnSelectAllSecurity = new AntdUI.Button();
            _btnSelectAllUnknown = new AntdUI.Button();
            _btnDeleteSource = new AntdUI.Button();
            _btnDeleteHarness = new AntdUI.Button();
            _btnDeleteSecurity = new AntdUI.Button();
            _btnDeleteUnknown = new AntdUI.Button();
            _chkHideDoneSource = new AntdUI.Checkbox();
            _chkHideDoneHarness = new AntdUI.Checkbox();
            _btnCleanupSource = new AntdUI.Button();
            _btnCleanupHarness = new AntdUI.Button();
            _btnSourceStart = new AntdUI.Button();
            _btnSourceRefresh = new AntdUI.Button();
            _btnSecurityStart = new AntdUI.Button();
            _btnSecurityRefresh = new AntdUI.Button();
            _btnGenerate = new AntdUI.Button();
            _btnHarnessRefresh = new AntdUI.Button();
            _btnUnknownRefresh = new AntdUI.Button();
            _btnTriageStart = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();
            _lblCandidate = new AntdUI.Label();
            _txtLog = new TextBox();
            _timer = new System.Windows.Forms.Timer(components);

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 3;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 150F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(12, 10, 12, 8);

            _header.Dock = DockStyle.Fill;
            _header.ColumnCount = 2;
            _header.RowCount = 3;
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            // 第二列必须给绝对宽度：AutoSize 列 + Dock=Fill 的子控件没有 preferred size，列宽会被算成 0，
            // 「改进此页」按钮因此被挤没（用户报告被右侧遮挡、几乎看不到）。
            // 按钮是纯图标：列宽只给图标所需（与主窗口标题栏同宽 38）
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38F));
            _header.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
            _header.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            _header.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            _header.Margin = new Padding(0);

            _lblTitle.Dock = DockStyle.Fill;
            _lblTitle.Text = Localization.T("记忆账本");
            _lblTitle.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            _lblTitle.ForeColor = UiStyle.Text;
            _lblTitle.TextAlign = ContentAlignment.MiddleLeft;
            _lblTitle.AutoEllipsis = true;
            _lblTitle.Margin = new Padding(0);

            // 「改进此页」：对当前账本页签起改进 Loop 会话（Owner 是 MainForm 时才可用），贴标题行右侧
            _btnImprove.Name = "btnImprove";
            _btnImprove.Dock = DockStyle.Fill;
            _btnImprove.Ghost = true;
            _btnImprove.Radius = 8;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Muted);
            _btnImprove.Margin = new Padding(6, 4, 0, 0);
            _btnImprove.Click += OnImprovePage;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            _header.Controls.Add(_lblTitle, 0, 0);
            _header.Controls.Add(_btnImprove, 1, 0);

            // 处理 findings 用的模型（不写回设置，只作用于本窗口启动的会话）
            _modelBar.Dock = DockStyle.Fill;
            _modelBar.FlowDirection = FlowDirection.LeftToRight;
            _modelBar.WrapContents = false;
            _modelBar.Margin = new Padding(0, 2, 0, 0);

            // 与下方「决策引擎」同一位置、同一字号：两行模型各自带一个说明标签，语义与视觉对齐
            _lblModel.Name = "ledgerModelLabel";
            _lblModel.AutoSize = true;
            _lblModel.Text = Localization.T("处理引擎");
            _lblModel.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblModel.ForeColor = UiStyle.Text;
            _lblModel.Margin = new Padding(0, 7, 8, 0);

            _selProvider.Name = "ledgerProvider";
            _selProvider.Width = 160;
            _selProvider.Height = 30;
            _selProvider.Radius = 8;
            _selProvider.ListAutoWidth = true;
            _selProvider.PlaceholderText = Localization.T("Provider");
            _selProvider.Margin = new Padding(0, 0, 8, 0);
            _selProvider.SelectedValueChanged += OnProviderChanged;

            _selModel.Name = "ledgerModel";
            _selModel.Width = 300;
            _selModel.Height = 30;
            _selModel.Radius = 8;
            _selModel.ListAutoWidth = true;
            _selModel.PlaceholderText = Localization.T("模型");
            _selModel.PrefixSvg = UiIcons.Of(UiIcons.Model, UiStyle.Muted);
            _selModel.Margin = new Padding(0, 0, 8, 0);
            _selModel.SelectedValueChanged += OnModelChanged;

            _freeSwitch.Name = "ledgerFreeSwitch";
            _freeSwitch.Width = 40;
            _freeSwitch.Height = 22;
            _freeSwitch.Margin = new Padding(0, 4, 0, 0);
            _freeSwitch.CheckedChanged += OnFreeToggle;

            _lblFree.Name = "ledgerFreeLabel";
            _lblFree.AutoSize = true;
            _lblFree.Text = Localization.T("FreeOnly");
            _lblFree.Font = new Font("Segoe UI", 9F);
            _lblFree.ForeColor = UiStyle.Muted;
            _lblFree.Margin = new Padding(0, 7, 8, 0);

            _selEffort.Name = "ledgerEffort";
            // 与 Worker / Loop 页同一口径：只放得下图标 + 一个字的强度值，展开列表靠 ListAutoWidth 补全
            _selEffort.Width = EffortSelect.Width;
            _selEffort.Height = 30;
            _selEffort.Radius = 8;
            _selEffort.ListAutoWidth = true;
            _selEffort.PrefixSvg = UiIcons.Of(UiIcons.Effort, UiStyle.Muted);
            _selEffort.Margin = new Padding(0);
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortAuto")) { Tag = "" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortLow")) { Tag = "low" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortMedium")) { Tag = "medium" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("EffortHigh")) { Tag = "high" });
            _selEffort.SelectedIndex = 0;
            _selEffort.SelectedValueChanged += OnEffortChanged;

            _modelBar.Controls.Add(_lblModel);
            _modelBar.Controls.Add(_selProvider);
            _modelBar.Controls.Add(_selModel);
            _modelBar.Controls.Add(_freeSwitch);
            _modelBar.Controls.Add(_lblFree);
            _modelBar.Controls.Add(_selEffort);
            _header.Controls.Add(_modelBar, 0, 1);

            // 决策引擎（快速分诊模型）：与文本模型并列的一行；分诊会话优先用它，没有可用项回落文本模型
            _decisionBar.Dock = DockStyle.Fill;
            _decisionBar.FlowDirection = FlowDirection.LeftToRight;
            _decisionBar.WrapContents = false;
            _decisionBar.Margin = new Padding(0, 2, 0, 0);

            _lblDecision.Name = "ledgerDecisionLabel";
            _lblDecision.AutoSize = true;
            _lblDecision.Text = Localization.T("决策引擎");
            _lblDecision.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblDecision.ForeColor = UiStyle.Text;
            _lblDecision.Margin = new Padding(0, 7, 8, 0);

            _selDecisionProvider.Name = "ledgerDecisionProvider";
            _selDecisionProvider.Width = 160;
            _selDecisionProvider.Height = 30;
            _selDecisionProvider.Radius = 8;
            _selDecisionProvider.ListAutoWidth = true;
            _selDecisionProvider.PlaceholderText = Localization.T("Provider");
            _selDecisionProvider.Margin = new Padding(0, 0, 8, 0);
            _selDecisionProvider.SelectedValueChanged += OnDecisionProviderChanged;

            _selDecisionModel.Name = "ledgerDecisionModel";
            _selDecisionModel.Width = 300;
            _selDecisionModel.Height = 30;
            _selDecisionModel.Radius = 8;
            _selDecisionModel.ListAutoWidth = true;
            _selDecisionModel.PlaceholderText = Localization.T("决策模型");
            _selDecisionModel.PrefixSvg = UiIcons.Of(UiIcons.Model, UiStyle.Muted);
            _selDecisionModel.Margin = new Padding(0, 0, 8, 0);
            _selDecisionModel.SelectedValueChanged += OnDecisionModelChanged;

            _decisionFreeSwitch.Name = "ledgerDecisionFreeSwitch";
            _decisionFreeSwitch.Width = 40;
            _decisionFreeSwitch.Height = 22;
            _decisionFreeSwitch.Margin = new Padding(0, 4, 0, 0);
            _decisionFreeSwitch.CheckedChanged += OnDecisionFreeToggle;

            _lblDecisionFree.Name = "ledgerDecisionFreeLabel";
            _lblDecisionFree.AutoSize = true;
            _lblDecisionFree.Text = Localization.T("FreeOnly");
            _lblDecisionFree.Font = new Font("Segoe UI", 9F);
            _lblDecisionFree.ForeColor = UiStyle.Muted;
            _lblDecisionFree.Margin = new Padding(0, 7, 8, 0);

            _lblDecisionHint.Name = "ledgerDecisionHint";
            _lblDecisionHint.AutoSize = true;
            _lblDecisionHint.Text = Localization.T("分诊优先用该模型；未选回落文本模型");
            _lblDecisionHint.Font = new Font("Segoe UI", 8.5F);
            _lblDecisionHint.ForeColor = UiStyle.Muted;
            _lblDecisionHint.Margin = new Padding(0, 8, 0, 0);

            _decisionBar.Controls.Add(_lblDecision);
            _decisionBar.Controls.Add(_selDecisionProvider);
            _decisionBar.Controls.Add(_selDecisionModel);
            _decisionBar.Controls.Add(_decisionFreeSwitch);
            _decisionBar.Controls.Add(_lblDecisionFree);
            _decisionBar.Controls.Add(_lblDecisionHint);
            _header.Controls.Add(_decisionBar, 0, 2);

            _tabs.Dock = DockStyle.Fill;
            _tabs.Type = AntdUI.TabType.Card;   // 卡片型页签：页头有边框与底色区分，可切换性可见（与设置页、Harness 页同一套外观）
            _tabs.Gap = 18;
            _tabs.Font = new Font("Segoe UI", 9F);
            _tabs.Margin = new Padding(0, 4, 0, 6);
            // 页签头右键与列表右键同一份菜单（OnTabHeaderMouseUp 复用 ShowListMenu）
            _tabs.MouseUp += OnTabHeaderMouseUp;
            // 页签数字是精简格式「待处置/总数」，悬停解释一次
            _tips.SetToolTip(_tabs, Localization.T("LedgerTabCountHint"));

            _tabUnknown.Text = Localization.T("未分诊");
            _tabUnknown.Padding = new Padding(6);
            _tabUnknown.Dock = DockStyle.Fill;

            _tabSource.Text = Localization.T("源码");
            _tabSource.Padding = new Padding(6);
            _tabSource.Dock = DockStyle.Fill;

            _tabHarness.Text = Localization.T("Harness 方案");
            _tabHarness.Padding = new Padding(6);
            _tabHarness.Dock = DockStyle.Fill;

            _tabSecurity.Text = Localization.T("LedgerSecurityTab");
            _tabSecurity.Padding = new Padding(6);
            _tabSecurity.Dock = DockStyle.Fill;

            _pageSource.Dock = DockStyle.Fill;
            _pageSource.ColumnCount = 1;
            _pageSource.RowCount = 3;
            _pageSource.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _pageSource.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            _pageSource.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _pageSource.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _pageSource.Margin = new Padding(0);

            _pageHarness.Dock = DockStyle.Fill;
            _pageHarness.ColumnCount = 1;
            _pageHarness.RowCount = 3;
            _pageHarness.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _pageHarness.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            _pageHarness.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _pageHarness.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _pageHarness.Margin = new Padding(0);

            _pageSecurity.Dock = DockStyle.Fill;
            _pageSecurity.ColumnCount = 1;
            _pageSecurity.RowCount = 3;
            _pageSecurity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _pageSecurity.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            _pageSecurity.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _pageSecurity.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _pageSecurity.Margin = new Padding(0);

            _pageUnknown.Dock = DockStyle.Fill;
            _pageUnknown.ColumnCount = 1;
            _pageUnknown.RowCount = 3;
            _pageUnknown.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _pageUnknown.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            _pageUnknown.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _pageUnknown.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _pageUnknown.Margin = new Padding(0);

            _filterSource.Dock = DockStyle.Fill;
            _filterSource.FlowDirection = FlowDirection.LeftToRight;
            _filterSource.WrapContents = false;
            _filterSource.Margin = new Padding(0);

            _filterHarness.Dock = DockStyle.Fill;
            _filterHarness.FlowDirection = FlowDirection.LeftToRight;
            _filterHarness.WrapContents = false;
            _filterHarness.Margin = new Padding(0);

            _filterSecurity.Dock = DockStyle.Fill;
            _filterSecurity.FlowDirection = FlowDirection.LeftToRight;
            _filterSecurity.WrapContents = false;
            _filterSecurity.Margin = new Padding(0);

            _filterUnknown.Dock = DockStyle.Fill;
            _filterUnknown.FlowDirection = FlowDirection.LeftToRight;
            _filterUnknown.WrapContents = false;
            _filterUnknown.Margin = new Padding(0);

            _txtSearchSource.Size = new Size(260, 30);
            _txtSearchSource.Name = "txtSearchSource";
            _txtSearchSource.Radius = 8;
            _txtSearchSource.BorderWidth = 1;
            _txtSearchSource.PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted);
            _txtSearchSource.PlaceholderText = Localization.T("搜索编号 / 摘要 / 证据");
            _txtSearchSource.Margin = new Padding(0, 4, 8, 0);
            _txtSearchSource.Tag = _lstSource;
            _txtSearchSource.TextChanged += OnFilterChanged;

            _txtSearchHarness.Size = new Size(260, 30);
            _txtSearchHarness.Name = "txtSearchHarness";
            _txtSearchHarness.Radius = 8;
            _txtSearchHarness.BorderWidth = 1;
            _txtSearchHarness.PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted);
            _txtSearchHarness.PlaceholderText = Localization.T("搜索编号 / 摘要 / 证据");
            _txtSearchHarness.Margin = new Padding(0, 4, 8, 0);
            _txtSearchHarness.Tag = _lstHarness;
            _txtSearchHarness.TextChanged += OnFilterChanged;

            _txtSearchSecurity.Size = new Size(260, 30);
            _txtSearchSecurity.Name = "txtSearchSecurity";
            _txtSearchSecurity.Radius = 8;
            _txtSearchSecurity.BorderWidth = 1;
            _txtSearchSecurity.PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted);
            _txtSearchSecurity.PlaceholderText = Localization.T("搜索编号 / 摘要 / 证据");
            _txtSearchSecurity.Margin = new Padding(0, 4, 8, 0);
            _txtSearchSecurity.Tag = _lstSecurity;
            _txtSearchSecurity.TextChanged += OnFilterChanged;

            _txtSearchUnknown.Size = new Size(260, 30);
            _txtSearchUnknown.Name = "txtSearchUnknown";
            _txtSearchUnknown.Radius = 8;
            _txtSearchUnknown.BorderWidth = 1;
            _txtSearchUnknown.PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted);
            _txtSearchUnknown.PlaceholderText = Localization.T("搜索编号 / 摘要 / 证据");
            _txtSearchUnknown.Margin = new Padding(0, 4, 8, 0);
            _txtSearchUnknown.Tag = _lstUnknown;
            _txtSearchUnknown.TextChanged += OnFilterChanged;

            _cboTypeSource.Name = "cboTypeSource";
            _cboTypeSource.Width = 116;
            _cboTypeSource.Height = 30;
            _cboTypeSource.Radius = 8;
            _cboTypeSource.ListAutoWidth = true;
            _cboTypeSource.Margin = new Padding(0, 4, 8, 0);
            _cboTypeSource.Tag = _lstSource;
            _cboTypeSource.SelectedValueChanged += OnFilterChanged;

            _cboTypeHarness.Name = "cboTypeHarness";
            _cboTypeHarness.Width = 116;
            _cboTypeHarness.Height = 30;
            _cboTypeHarness.Radius = 8;
            _cboTypeHarness.ListAutoWidth = true;
            _cboTypeHarness.Margin = new Padding(0, 4, 8, 0);
            _cboTypeHarness.Tag = _lstHarness;
            _cboTypeHarness.SelectedValueChanged += OnFilterChanged;

            _cboTypeUnknown.Name = "cboTypeUnknown";
            _cboTypeUnknown.Width = 116;
            _cboTypeUnknown.Height = 30;
            _cboTypeUnknown.Radius = 8;
            _cboTypeUnknown.ListAutoWidth = true;
            _cboTypeUnknown.Margin = new Padding(0, 4, 8, 0);
            _cboTypeUnknown.Tag = _lstUnknown;
            _cboTypeUnknown.SelectedValueChanged += OnFilterChanged;

            _cboStatusSource.Name = "cboStatusSource";
            _cboStatusSource.Width = 116;
            _cboStatusSource.Height = 30;
            _cboStatusSource.Radius = 8;
            _cboStatusSource.ListAutoWidth = true;
            _cboStatusSource.Margin = new Padding(0, 4, 8, 0);
            _cboStatusSource.Tag = _lstSource;
            _cboStatusSource.SelectedValueChanged += OnFilterChanged;

            _cboStatusHarness.Name = "cboStatusHarness";
            _cboStatusHarness.Width = 116;
            _cboStatusHarness.Height = 30;
            _cboStatusHarness.Radius = 8;
            _cboStatusHarness.ListAutoWidth = true;
            _cboStatusHarness.Margin = new Padding(0, 4, 8, 0);
            _cboStatusHarness.Tag = _lstHarness;
            _cboStatusHarness.SelectedValueChanged += OnFilterChanged;

            _cboStatusSecurity.Name = "cboStatusSecurity";
            _cboStatusSecurity.Width = 116;
            _cboStatusSecurity.Height = 30;
            _cboStatusSecurity.Radius = 8;
            _cboStatusSecurity.ListAutoWidth = true;
            _cboStatusSecurity.Margin = new Padding(0, 4, 8, 0);
            _cboStatusSecurity.Tag = _lstSecurity;
            _cboStatusSecurity.SelectedValueChanged += OnFilterChanged;

            _cboStatusUnknown.Name = "cboStatusUnknown";
            _cboStatusUnknown.Width = 116;
            _cboStatusUnknown.Height = 30;
            _cboStatusUnknown.Radius = 8;
            _cboStatusUnknown.ListAutoWidth = true;
            _cboStatusUnknown.Margin = new Padding(0, 4, 8, 0);
            _cboStatusUnknown.Tag = _lstUnknown;
            _cboStatusUnknown.SelectedValueChanged += OnFilterChanged;

            _cboLevelSource.Name = "cboLevelSource";
            _cboLevelSource.Width = 108;
            _cboLevelSource.Height = 30;
            _cboLevelSource.Radius = 8;
            _cboLevelSource.ListAutoWidth = true;
            _cboLevelSource.Margin = new Padding(0, 4, 8, 0);
            _cboLevelSource.Tag = _lstSource;
            _cboLevelSource.SelectedValueChanged += OnFilterChanged;

            _cboLevelHarness.Name = "cboLevelHarness";
            _cboLevelHarness.Width = 108;
            _cboLevelHarness.Height = 30;
            _cboLevelHarness.Radius = 8;
            _cboLevelHarness.ListAutoWidth = true;
            _cboLevelHarness.Margin = new Padding(0, 4, 8, 0);
            _cboLevelHarness.Tag = _lstHarness;
            _cboLevelHarness.SelectedValueChanged += OnFilterChanged;

            _cboLevelSecurity.Name = "cboLevelSecurity";
            _cboLevelSecurity.Width = 108;
            _cboLevelSecurity.Height = 30;
            _cboLevelSecurity.Radius = 8;
            _cboLevelSecurity.ListAutoWidth = true;
            _cboLevelSecurity.Margin = new Padding(0, 4, 8, 0);
            _cboLevelSecurity.Tag = _lstSecurity;
            _cboLevelSecurity.SelectedValueChanged += OnFilterChanged;

            _cboLevelUnknown.Name = "cboLevelUnknown";
            _cboLevelUnknown.Width = 108;
            _cboLevelUnknown.Height = 30;
            _cboLevelUnknown.Radius = 8;
            _cboLevelUnknown.ListAutoWidth = true;
            _cboLevelUnknown.Margin = new Padding(0, 4, 8, 0);
            _cboLevelUnknown.Tag = _lstUnknown;
            _cboLevelUnknown.SelectedValueChanged += OnFilterChanged;

            _cboTypeSource.Items.Add(new AntdUI.SelectItem(Localization.T("全部类型")) { Tag = "" });
            _cboTypeSource.Items.Add(new AntdUI.SelectItem("prompt") { Tag = "prompt" });
            _cboTypeSource.Items.Add(new AntdUI.SelectItem("skill") { Tag = "skill" });
            _cboTypeSource.Items.Add(new AntdUI.SelectItem("rule") { Tag = "rule" });
            _cboTypeSource.Items.Add(new AntdUI.SelectItem("limit") { Tag = "limit" });
            _cboTypeSource.Items.Add(new AntdUI.SelectItem("guard") { Tag = "guard" });
            _cboTypeSource.Items.Add(new AntdUI.SelectItem("code") { Tag = "code" });
            _cboTypeSource.Items.Add(new AntdUI.SelectItem("other") { Tag = "other" });
            _cboTypeSource.SelectedIndex = 0;

            _cboTypeHarness.Items.Add(new AntdUI.SelectItem(Localization.T("全部类型")) { Tag = "" });
            _cboTypeHarness.Items.Add(new AntdUI.SelectItem("prompt") { Tag = "prompt" });
            _cboTypeHarness.Items.Add(new AntdUI.SelectItem("skill") { Tag = "skill" });
            _cboTypeHarness.Items.Add(new AntdUI.SelectItem("rule") { Tag = "rule" });
            _cboTypeHarness.Items.Add(new AntdUI.SelectItem("limit") { Tag = "limit" });
            _cboTypeHarness.Items.Add(new AntdUI.SelectItem("guard") { Tag = "guard" });
            _cboTypeHarness.Items.Add(new AntdUI.SelectItem("code") { Tag = "code" });
            _cboTypeHarness.Items.Add(new AntdUI.SelectItem("other") { Tag = "other" });
            _cboTypeHarness.SelectedIndex = 0;

            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("全部类型")) { Tag = "" });
            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem("prompt") { Tag = "prompt" });
            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem("skill") { Tag = "skill" });
            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem("rule") { Tag = "rule" });
            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem("limit") { Tag = "limit" });
            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem("guard") { Tag = "guard" });
            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem("code") { Tag = "code" });
            _cboTypeUnknown.Items.Add(new AntdUI.SelectItem("other") { Tag = "other" });
            _cboTypeUnknown.SelectedIndex = 0;

            _cboStatusSource.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            _cboStatusSource.Items.Add(new AntdUI.SelectItem(Localization.T("待处置")) { Tag = FindingTriage.Open });
            _cboStatusSource.Items.Add(new AntdUI.SelectItem(Localization.T("处理中")) { Tag = FindingTriage.Processing });
            _cboStatusSource.Items.Add(new AntdUI.SelectItem(Localization.T("已派单")) { Tag = FindingTriage.Dispatched });
            _cboStatusSource.Items.Add(new AntdUI.SelectItem(Localization.T("已分诊")) { Tag = FindingTriage.Triaged });
            _cboStatusSource.Items.Add(new AntdUI.SelectItem(Localization.T("已处理")) { Tag = FindingTriage.Done });
            _cboStatusSource.SelectedIndex = 0;

            _cboStatusHarness.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            _cboStatusHarness.Items.Add(new AntdUI.SelectItem(Localization.T("待处置")) { Tag = FindingTriage.Open });
            _cboStatusHarness.Items.Add(new AntdUI.SelectItem(Localization.T("处理中")) { Tag = FindingTriage.Processing });
            _cboStatusHarness.Items.Add(new AntdUI.SelectItem(Localization.T("已派单")) { Tag = FindingTriage.Dispatched });
            _cboStatusHarness.Items.Add(new AntdUI.SelectItem(Localization.T("已分诊")) { Tag = FindingTriage.Triaged });
            _cboStatusHarness.Items.Add(new AntdUI.SelectItem(Localization.T("已处理")) { Tag = FindingTriage.Done });
            _cboStatusHarness.SelectedIndex = 0;

            _cboStatusSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            _cboStatusSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("待处置")) { Tag = FindingTriage.Open });
            _cboStatusSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("处理中")) { Tag = FindingTriage.Processing });
            _cboStatusSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("已处理")) { Tag = FindingTriage.Done });
            _cboStatusSecurity.SelectedIndex = 0;

            _cboStatusUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            _cboStatusUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("待处置")) { Tag = FindingTriage.Open });
            _cboStatusUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("处理中")) { Tag = FindingTriage.Processing });
            _cboStatusUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("已派单")) { Tag = FindingTriage.Dispatched });
            _cboStatusUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("已分诊")) { Tag = FindingTriage.Triaged });
            _cboStatusUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("已处理")) { Tag = FindingTriage.Done });
            _cboStatusUnknown.SelectedIndex = 0;

            _cboLevelSource.Items.Add(new AntdUI.SelectItem(Localization.T("全部级别")) { Tag = "" });
            _cboLevelSource.Items.Add(new AntdUI.SelectItem("high") { Tag = "high" });
            _cboLevelSource.Items.Add(new AntdUI.SelectItem("warn") { Tag = "warn" });
            _cboLevelSource.Items.Add(new AntdUI.SelectItem("info") { Tag = "info" });
            _cboLevelSource.SelectedIndex = 0;

            _cboLevelHarness.Items.Add(new AntdUI.SelectItem(Localization.T("全部级别")) { Tag = "" });
            _cboLevelHarness.Items.Add(new AntdUI.SelectItem("high") { Tag = "high" });
            _cboLevelHarness.Items.Add(new AntdUI.SelectItem("warn") { Tag = "warn" });
            _cboLevelHarness.Items.Add(new AntdUI.SelectItem("info") { Tag = "info" });
            _cboLevelHarness.SelectedIndex = 0;

            _cboLevelSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerSecurityGradeAll")) { Tag = "" });
            _cboLevelSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerSecurityHigh")) { Tag = FindingTriage.SecurityHigh });
            _cboLevelSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerSecurityMedium")) { Tag = FindingTriage.SecurityMedium });
            _cboLevelSecurity.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerSecurityLow")) { Tag = FindingTriage.SecurityLow });
            _cboLevelSecurity.SelectedIndex = 0;

            _cboLevelUnknown.Items.Add(new AntdUI.SelectItem(Localization.T("全部级别")) { Tag = "" });
            _cboLevelUnknown.Items.Add(new AntdUI.SelectItem("high") { Tag = "high" });
            _cboLevelUnknown.Items.Add(new AntdUI.SelectItem("warn") { Tag = "warn" });
            _cboLevelUnknown.Items.Add(new AntdUI.SelectItem("info") { Tag = "info" });
            _cboLevelUnknown.SelectedIndex = 0;

            _filterSource.Controls.Add(_txtSearchSource);
            _filterSource.Controls.Add(_cboTypeSource);
            _filterSource.Controls.Add(_cboStatusSource);
            _filterSource.Controls.Add(_cboLevelSource);

            _filterHarness.Controls.Add(_txtSearchHarness);
            _filterHarness.Controls.Add(_cboTypeHarness);
            _filterHarness.Controls.Add(_cboStatusHarness);
            _filterHarness.Controls.Add(_cboLevelHarness);

            _filterSecurity.Controls.Add(_txtSearchSecurity);
            _filterSecurity.Controls.Add(_cboStatusSecurity);
            _filterSecurity.Controls.Add(_cboLevelSecurity);

            _filterUnknown.Controls.Add(_txtSearchUnknown);
            _filterUnknown.Controls.Add(_cboTypeUnknown);
            _filterUnknown.Controls.Add(_cboStatusUnknown);
            _filterUnknown.Controls.Add(_cboLevelUnknown);

            foreach (var list in new[] { _lstSource, _lstHarness, _lstSecurity, _lstUnknown })
            {
                list.Dock = DockStyle.Fill;
                list.Name = list == _lstSource ? "lstSource"
                    : list == _lstHarness ? "lstHarness"
                    : list == _lstSecurity ? "lstSecurity"
                    : "lstUnknown";
                list.IntegralHeight = false;
                // 点行任意位置即切换勾选：默认 false 时要先点一下选中、再点一次才切换
                list.CheckOnClick = true;
                // CheckedListBox 只支持 SelectionMode.One（设 MultiExtended 直接抛异常，整个窗体建不起来）；
                // Shift 连选由 OnItemCheck 按勾选状态做区间勾选，不依赖行多选。
                list.Font = new Font("Segoe UI", 9F);
                list.BorderStyle = BorderStyle.FixedSingle;
                list.Margin = new Padding(0);
                list.ItemCheck += OnItemCheck;
                list.MouseDown += OnListMouseDown;
                list.MouseUp += OnListMouseUp;
            }

            // 底部操作条：贴列表左右边界各一组。左组 = 次要操作与状态（全选 / 删除 / 隐藏已处理 / 清理已处理 / 刷新状态），
            // 右组 = 主操作（启动处理会话 / 处理并生成候选集 / 启动分诊），中间是弹性空档（Harness 栏显示当前候选集版本）。
            // 每栏都是三格：左组（AutoSize）· 中间弹性空档 · 右组（AutoSize）。
            foreach (var bar in new[] { _barSource, _barHarness, _barSecurity, _barUnknown })
            {
                bar.Dock = DockStyle.Fill;
                bar.ColumnCount = 3;
                bar.RowCount = 1;
                bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                bar.Margin = new Padding(0);
            }

            foreach (var group in new[] { _groupSourceLeft, _groupSourceRight, _groupHarnessLeft, _groupHarnessRight, _groupSecurityLeft, _groupSecurityRight, _groupUnknownLeft, _groupUnknownRight })
            {
                group.AutoSize = true;
                group.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                group.WrapContents = false;
                group.Margin = new Padding(0);
            }
            _groupSourceLeft.FlowDirection = FlowDirection.LeftToRight;
            _groupHarnessLeft.FlowDirection = FlowDirection.LeftToRight;
            _groupSecurityLeft.FlowDirection = FlowDirection.LeftToRight;
            _groupUnknownLeft.FlowDirection = FlowDirection.LeftToRight;
            // 右组从右往左排：第一个加进去的贴最右，加序即「主操作在前」
            _groupSourceRight.FlowDirection = FlowDirection.RightToLeft;
            _groupHarnessRight.FlowDirection = FlowDirection.RightToLeft;
            _groupSecurityRight.FlowDirection = FlowDirection.RightToLeft;
            _groupUnknownRight.FlowDirection = FlowDirection.RightToLeft;

            _btnSelectAllSource.Text = Localization.T("全选");
            _btnSelectAllSource.Radius = 8;
            _btnSelectAllSource.Size = new Size(72, 32);
            _btnSelectAllSource.Margin = new Padding(0, 6, 8, 0);
            _btnSelectAllSource.Tag = _lstSource;
            _btnSelectAllSource.Click += OnSelectAll;

            _btnSelectAllHarness.Text = Localization.T("全选");
            _btnSelectAllHarness.Radius = 8;
            _btnSelectAllHarness.Size = new Size(72, 32);
            _btnSelectAllHarness.Margin = new Padding(0, 6, 8, 0);
            _btnSelectAllHarness.Tag = _lstHarness;
            _btnSelectAllHarness.Click += OnSelectAll;

            _btnSelectAllSecurity.Text = Localization.T("全选");
            _btnSelectAllSecurity.Radius = 8;
            _btnSelectAllSecurity.Size = new Size(72, 32);
            _btnSelectAllSecurity.Margin = new Padding(0, 6, 8, 0);
            _btnSelectAllSecurity.Tag = _lstSecurity;
            _btnSelectAllSecurity.Click += OnSelectAll;

            _btnSelectAllUnknown.Text = Localization.T("全选");
            _btnSelectAllUnknown.Radius = 8;
            _btnSelectAllUnknown.Size = new Size(72, 32);
            _btnSelectAllUnknown.Margin = new Padding(0, 6, 8, 0);
            _btnSelectAllUnknown.Tag = _lstUnknown;
            _btnSelectAllUnknown.Click += OnSelectAll;

            _btnDeleteSource.Text = Localization.T("删除");
            _btnDeleteSource.Radius = 8;
            _btnDeleteSource.Size = new Size(72, 32);
            _btnDeleteSource.Margin = new Padding(0, 6, 8, 0);
            _btnDeleteSource.Tag = _lstSource;
            _btnDeleteSource.Click += OnDelete;

            _btnDeleteHarness.Text = Localization.T("删除");
            _btnDeleteHarness.Radius = 8;
            _btnDeleteHarness.Size = new Size(72, 32);
            _btnDeleteHarness.Margin = new Padding(0, 6, 8, 0);
            _btnDeleteHarness.Tag = _lstHarness;
            _btnDeleteHarness.Click += OnDelete;

            _btnDeleteSecurity.Text = Localization.T("删除");
            _btnDeleteSecurity.Radius = 8;
            _btnDeleteSecurity.Size = new Size(72, 32);
            _btnDeleteSecurity.Margin = new Padding(0, 6, 8, 0);
            _btnDeleteSecurity.Tag = _lstSecurity;
            _btnDeleteSecurity.Click += OnDelete;

            _btnDeleteUnknown.Text = Localization.T("删除");
            _btnDeleteUnknown.Radius = 8;
            _btnDeleteUnknown.Size = new Size(72, 32);
            _btnDeleteUnknown.Margin = new Padding(0, 6, 8, 0);
            _btnDeleteUnknown.Tag = _lstUnknown;
            _btnDeleteUnknown.Click += OnDelete;

            // 已分诊的 findings 是终态条目（done 也留在源码/Harness 栏），给两个开关与清理命令
            _chkHideDoneSource.Text = Localization.T("隐藏已处理");
            _chkHideDoneSource.AutoSize = false;
            _chkHideDoneSource.Width = 110;
            // 与同排按钮同高（32）：原先 30 比按钮矮 2 DIP，整条上下不齐
            _chkHideDoneSource.Height = 32;
            _chkHideDoneSource.ForeColor = UiStyle.Muted;
            _chkHideDoneSource.Margin = new Padding(0, 6, 8, 0);
            _chkHideDoneSource.Tag = _lstSource;
            _chkHideDoneSource.CheckedChanged += OnHideDoneChanged;
            // 默认隐藏已处理：账本打开时直接看待处置条目（用户可随时切换回显示）
            _chkHideDoneSource.Checked = true;

            _chkHideDoneHarness.Text = Localization.T("隐藏已处理");
            _chkHideDoneHarness.AutoSize = false;
            _chkHideDoneHarness.Width = 110;
            // 与同排按钮同高（32）：原先 30 比按钮矮 2 DIP，文字/勾选框整体偏上
            _chkHideDoneHarness.Height = 32;
            _chkHideDoneHarness.ForeColor = UiStyle.Muted;
            _chkHideDoneHarness.Margin = new Padding(0, 6, 8, 0);
            _chkHideDoneHarness.Tag = _lstHarness;
            _chkHideDoneHarness.CheckedChanged += OnHideDoneChanged;
            // 默认隐藏已处理：与源码栏同一口径（用户可随时切换回显示）
            _chkHideDoneHarness.Checked = true;

            _btnCleanupSource.Text = Localization.T("清理已处理");
            _btnCleanupSource.Radius = 8;
            _btnCleanupSource.Size = new Size(110, 32);
            _btnCleanupSource.Margin = new Padding(0, 6, 8, 0);
            _btnCleanupSource.Tag = _lstSource;
            _btnCleanupSource.Click += OnCleanupDone;

            _btnCleanupHarness.Text = Localization.T("清理已处理");
            _btnCleanupHarness.Radius = 8;
            _btnCleanupHarness.Size = new Size(110, 32);
            _btnCleanupHarness.Margin = new Padding(0, 6, 8, 0);
            _btnCleanupHarness.Tag = _lstHarness;
            _btnCleanupHarness.Click += OnCleanupDone;

            // 主操作（每页最右那颗）用高亮色，与输入区的发送按钮同一套样式
            _btnSourceStart.Type = AntdUI.TTypeMini.Primary;
            _btnSourceStart.Text = Localization.T("启动处理会话");
            _btnSourceStart.Radius = 8;
            _btnSourceStart.Size = new Size(150, 32);
            _btnSourceStart.Margin = new Padding(0, 6, 8, 0);
            _btnSourceStart.Click += OnSourceStart;

            _btnSourceRefresh.Text = Localization.T("刷新状态");
            _btnSourceRefresh.Radius = 8;
            _btnSourceRefresh.Size = new Size(110, 32);
            _btnSourceRefresh.Margin = new Padding(0, 6, 8, 0);
            _btnSourceRefresh.Click += OnRefresh;

            _btnSecurityStart.Type = AntdUI.TTypeMini.Primary;
            _btnSecurityStart.Text = Localization.T("启动处理会话");
            _btnSecurityStart.Radius = 8;
            _btnSecurityStart.Size = new Size(150, 32);
            _btnSecurityStart.Margin = new Padding(0, 6, 8, 0);
            _btnSecurityStart.Click += OnSecurityStart;

            _btnSecurityRefresh.Text = Localization.T("刷新状态");
            _btnSecurityRefresh.Radius = 8;
            _btnSecurityRefresh.Size = new Size(110, 32);
            _btnSecurityRefresh.Margin = new Padding(0, 6, 8, 0);
            _btnSecurityRefresh.Click += OnRefresh;

            _btnGenerate.Type = AntdUI.TTypeMini.Primary;
            _btnGenerate.Text = Localization.T("处理并生成候选集");
            _btnGenerate.Radius = 8;
            _btnGenerate.Size = new Size(168, 32);
            _btnGenerate.Click += OnGenerate;

            _btnHarnessRefresh.Text = Localization.T("刷新状态");
            _btnHarnessRefresh.Radius = 8;
            _btnHarnessRefresh.Size = new Size(110, 32);
            _btnHarnessRefresh.Margin = new Padding(0, 6, 8, 0);
            _btnHarnessRefresh.Click += OnRefresh;

            _btnUnknownRefresh.Text = Localization.T("刷新状态");
            _btnUnknownRefresh.Radius = 8;
            _btnUnknownRefresh.Size = new Size(110, 32);
            _btnUnknownRefresh.Margin = new Padding(0, 6, 8, 0);
            _btnUnknownRefresh.Click += OnRefresh;

            _btnTriageStart.Type = AntdUI.TTypeMini.Primary;
            _btnTriageStart.Text = Localization.T("启动分诊");
            _btnTriageStart.Radius = 8;
            _btnTriageStart.Size = new Size(120, 32);
            _btnTriageStart.Margin = new Padding(0, 6, 8, 0);
            _btnTriageStart.Click += OnTriageStart;

            _lblCandidate.Dock = DockStyle.Fill;
            _lblCandidate.AutoSize = false;
            _lblCandidate.AutoEllipsis = true;
            _lblCandidate.TextMultiLine = false;
            _lblCandidate.Text = "—";
            _lblCandidate.TextAlign = ContentAlignment.MiddleLeft;
            _lblCandidate.Font = new Font("Segoe UI", 8.5F);
            _lblCandidate.ForeColor = UiStyle.Text;
            // 上下留 6，与同排按钮（高 32、上边距 6）同一垂直带，文字垂直居中对齐
            _lblCandidate.Margin = new Padding(8, 6, 0, 6);

            _txtLog.Dock = DockStyle.Fill;
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.WordWrap = true;
            _txtLog.Font = new Font("Consolas", 9F);
            _txtLog.BackColor = UiStyle.Page;
            _txtLog.ForeColor = UiStyle.Text;
            _txtLog.BorderStyle = BorderStyle.FixedSingle;
            _txtLog.Margin = new Padding(0, 2, 0, 0);

            // 左组（次要操作与状态）贴列表左边界：全选 → 删除 → 隐藏已处理 → 清理已处理 → 刷新状态
            _groupSourceLeft.Controls.Add(_btnSelectAllSource);
            _groupSourceLeft.Controls.Add(_btnDeleteSource);
            _groupSourceLeft.Controls.Add(_chkHideDoneSource);
            _groupSourceLeft.Controls.Add(_btnCleanupSource);
            _groupSourceLeft.Controls.Add(_btnSourceRefresh);
            // 右组（主操作）贴列表右边界
            _groupSourceRight.Controls.Add(_btnSourceStart);
            _barSource.Controls.Add(_groupSourceLeft, 0, 0);
            _barSource.Controls.Add(_groupSourceRight, 2, 0);

            _groupHarnessLeft.Controls.Add(_btnSelectAllHarness);
            _groupHarnessLeft.Controls.Add(_btnDeleteHarness);
            _groupHarnessLeft.Controls.Add(_chkHideDoneHarness);
            _groupHarnessLeft.Controls.Add(_btnCleanupHarness);
            _groupHarnessLeft.Controls.Add(_btnHarnessRefresh);
            _groupHarnessRight.Controls.Add(_btnGenerate);
            _barHarness.Controls.Add(_groupHarnessLeft, 0, 0);
            _barHarness.Controls.Add(_lblCandidate, 1, 0);
            _barHarness.Controls.Add(_groupHarnessRight, 2, 0);

            _groupSecurityLeft.Controls.Add(_btnSelectAllSecurity);
            _groupSecurityLeft.Controls.Add(_btnDeleteSecurity);
            _groupSecurityLeft.Controls.Add(_btnSecurityRefresh);
            _groupSecurityRight.Controls.Add(_btnSecurityStart);
            _barSecurity.Controls.Add(_groupSecurityLeft, 0, 0);
            _barSecurity.Controls.Add(_groupSecurityRight, 2, 0);

            _groupUnknownLeft.Controls.Add(_btnSelectAllUnknown);
            _groupUnknownLeft.Controls.Add(_btnDeleteUnknown);
            _groupUnknownLeft.Controls.Add(_btnUnknownRefresh);
            _groupUnknownRight.Controls.Add(_btnTriageStart);
            _barUnknown.Controls.Add(_groupUnknownLeft, 0, 0);
            _barUnknown.Controls.Add(_groupUnknownRight, 2, 0);

            // 右组从右往左排，间距要放在左边（右组最外侧贴边，不留空）
            foreach (var button in new[] { _btnSourceStart, _btnSecurityStart, _btnGenerate, _btnTriageStart })
                button.Margin = new Padding(8, 6, 0, 0);

            _pageSource.Controls.Add(_filterSource, 0, 0);
            _pageSource.Controls.Add(_lstSource, 0, 1);
            _pageSource.Controls.Add(_barSource, 0, 2);

            _pageHarness.Controls.Add(_filterHarness, 0, 0);
            _pageHarness.Controls.Add(_lstHarness, 0, 1);
            _pageHarness.Controls.Add(_barHarness, 0, 2);

            _pageSecurity.Controls.Add(_filterSecurity, 0, 0);
            _pageSecurity.Controls.Add(_lstSecurity, 0, 1);
            _pageSecurity.Controls.Add(_barSecurity, 0, 2);

            _pageUnknown.Controls.Add(_filterUnknown, 0, 0);
            _pageUnknown.Controls.Add(_lstUnknown, 0, 1);
            _pageUnknown.Controls.Add(_barUnknown, 0, 2);

            _tabUnknown.Controls.Add(_pageUnknown);
            _tabSource.Controls.Add(_pageSource);
            _tabHarness.Controls.Add(_pageHarness);
            _tabSecurity.Controls.Add(_pageSecurity);

            _tabMemory.Text = Localization.T("记忆");
            _tabMemory.Padding = new Padding(6);
            _tabMemory.Dock = DockStyle.Fill;

            _pageMemory.Dock = DockStyle.Fill;
            _pageMemory.ColumnCount = 1;
            _pageMemory.RowCount = 3;
            _pageMemory.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _pageMemory.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            _pageMemory.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _pageMemory.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _pageMemory.Margin = new Padding(0);

            _filterMemory.Dock = DockStyle.Fill;
            _filterMemory.FlowDirection = FlowDirection.LeftToRight;
            _filterMemory.WrapContents = false;
            _filterMemory.Margin = new Padding(0);

            _txtSearchMemory.Size = new Size(260, 30);
            _txtSearchMemory.Name = "txtSearchMemory";
            _txtSearchMemory.Radius = 8;
            _txtSearchMemory.BorderWidth = 1;
            _txtSearchMemory.PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted);
            _txtSearchMemory.PlaceholderText = Localization.T("搜索编号 / 摘要 / 证据");
            _txtSearchMemory.Margin = new Padding(0, 4, 8, 0);
            _txtSearchMemory.Tag = _lstMemory;
            _txtSearchMemory.TextChanged += OnFilterChanged;

            _cboStatusMemory.Name = "cboStatusMemory";
            _cboStatusMemory.Width = 116;
            _cboStatusMemory.Height = 30;
            _cboStatusMemory.Radius = 8;
            _cboStatusMemory.ListAutoWidth = true;
            _cboStatusMemory.Margin = new Padding(0, 4, 8, 0);
            _cboStatusMemory.Tag = _lstMemory;
            _cboStatusMemory.SelectedValueChanged += OnFilterChanged;
            _cboStatusMemory.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            _cboStatusMemory.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerStatusActive")) { Tag = FindingTriage.Open });
            _cboStatusMemory.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerStatusExpired")) { Tag = FindingTriage.Expired });
            _cboStatusMemory.SelectedIndex = 0;

            _filterMemory.Controls.Add(_txtSearchMemory);
            _filterMemory.Controls.Add(_cboStatusMemory);

            _lstMemory.Dock = DockStyle.Fill;
            _lstMemory.Name = "lstMemory";
            _lstMemory.IntegralHeight = false;
            _lstMemory.CheckOnClick = true;
            _lstMemory.Font = new Font("Segoe UI", 9F);
            _lstMemory.BorderStyle = BorderStyle.FixedSingle;
            _lstMemory.Margin = new Padding(0);
            _lstMemory.ItemCheck += OnItemCheck;
            _lstMemory.MouseDown += OnListMouseDown;
            _lstMemory.MouseUp += OnListMouseUp;

            _barMemory.Dock = DockStyle.Fill;
            _barMemory.ColumnCount = 3;
            _barMemory.RowCount = 1;
            _barMemory.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _barMemory.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _barMemory.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _barMemory.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _barMemory.Margin = new Padding(0);

            foreach (var group in new[] { _groupMemoryLeft, _groupMemoryRight })
            {
                group.AutoSize = true;
                group.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                group.WrapContents = false;
                group.Margin = new Padding(0);
            }
            _groupMemoryLeft.FlowDirection = FlowDirection.LeftToRight;
            _groupMemoryRight.FlowDirection = FlowDirection.RightToLeft;

            _btnSelectAllMemory.Text = Localization.T("全选");
            _btnSelectAllMemory.Radius = 8;
            _btnSelectAllMemory.Size = new Size(72, 32);
            _btnSelectAllMemory.Margin = new Padding(0, 6, 8, 0);
            _btnSelectAllMemory.Tag = _lstMemory;
            _btnSelectAllMemory.Click += OnSelectAll;

            _btnDeleteMemory.Text = Localization.T("删除");
            _btnDeleteMemory.Radius = 8;
            _btnDeleteMemory.Size = new Size(72, 32);
            _btnDeleteMemory.Margin = new Padding(0, 6, 8, 0);
            _btnDeleteMemory.Tag = _lstMemory;
            _btnDeleteMemory.Click += OnDelete;

            _btnMemoryRefresh.Text = Localization.T("刷新状态");
            _btnMemoryRefresh.Radius = 8;
            _btnMemoryRefresh.Size = new Size(110, 32);
            _btnMemoryRefresh.Margin = new Padding(0, 6, 8, 0);
            _btnMemoryRefresh.Click += OnRefresh;

            _btnMemoryOrganize.Type = AntdUI.TTypeMini.Primary;
            _btnMemoryOrganize.Text = Localization.T("整理记忆");
            _btnMemoryOrganize.Radius = 8;
            _btnMemoryOrganize.Size = new Size(120, 32);
            _btnMemoryOrganize.Margin = new Padding(8, 6, 0, 0);
            _btnMemoryOrganize.Click += OnMemoryOrganize;

            _groupMemoryLeft.Controls.Add(_btnSelectAllMemory);
            _groupMemoryLeft.Controls.Add(_btnDeleteMemory);
            _groupMemoryLeft.Controls.Add(_btnMemoryRefresh);
            _groupMemoryRight.Controls.Add(_btnMemoryOrganize);
            _barMemory.Controls.Add(_groupMemoryLeft, 0, 0);
            _barMemory.Controls.Add(_groupMemoryRight, 2, 0);

            _pageMemory.Controls.Add(_filterMemory, 0, 0);
            _pageMemory.Controls.Add(_lstMemory, 0, 1);
            _pageMemory.Controls.Add(_barMemory, 0, 2);
            _tabMemory.Controls.Add(_pageMemory);

            _tabs.Pages.Add(_tabUnknown);
            _tabs.Pages.Add(_tabSource);
            _tabs.Pages.Add(_tabHarness);
            _tabs.Pages.Add(_tabSecurity);
            _tabs.Pages.Add(_tabVerifyManual);
            _tabs.Pages.Add(_tabVerifyPuppet);
            _tabs.Pages.Add(_tabMemory);
            BuildVerifyPages();

            _root.Controls.Add(_header, 0, 0);
            _root.Controls.Add(_tabs, 0, 1);
            _root.Controls.Add(_txtLog, 0, 2);

            _timer.Interval = 5000;
            _timer.Tick += OnTick;

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(1000, 720);
            // Harness 栏左侧组（全选/删除/隐藏/清理/刷新 约 514 DIP）+ 右侧组（处理并生成候选集 约 176 DIP）合计约 690 DIP，
            // 决策引擎那一行（含末尾提示文字）约 830 DIP；窗口再窄两组会叠在一起、提示文字被裁，最小宽度按后者给足
            MinimumSize = new Size(900, 520);
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("记忆账本");

            Controls.Add(_root);

            // 选中行自绘：浅/深蓝底 + 正常前景字，蓝底黑字看不清的问题全局修掉（全部账本栏同一口径）。
            foreach (var list in new[] { _lstSource, _lstHarness, _lstSecurity, _lstUnknown, _lstVerifyManual, _lstVerifyPuppet, _lstMemory })
                UiStyle.ApplyCheckList(list);

            ResumeLayout(false);
        }

        /// <summary>
        /// 回归核验两页：结构相同（筛选行 + 列表 + 操作条），只有最右主操作不同
        /// （人工页「筛选可Puppet核验项」、Puppet 页「启动核验会话」），统一在这里装配。
        /// </summary>
        private void BuildVerifyPages()
        {
            _btnClassifyVerify.Name = "btnClassifyVerify";
            _btnManualAssist.Name = "btnManualAssist";
            _btnVerifyStart.Name = "btnVerifyStart";
            SyncClassifyButton();
            _btnClassifyVerify.Click += OnVerifyClassify;
            _btnManualAssist.Text = Localization.T("让AI辅助我核验");
            _btnManualAssist.Click += OnManualAssist;
            _btnVerifyStart.Text = Localization.T("启动核验会话");
            _btnVerifyStart.Click += OnVerifyStart;

            // 人工核验页主操作 = 「让AI辅助我核验」；筛选可Puppet核验项退为次级按钮
            BuildVerifyPage(_tabVerifyManual, _pageVerifyManual, _lblVerifyManualHint, _lstVerifyManual,
                _filterVerifyManual, _txtSearchVerifyManual, _cboStatusVerifyManual, puppet: false,
                _barVerifyManual, _groupVerifyManualLeft, _groupVerifyManualRight,
                _btnSelectAllVerifyManual, _btnDeleteVerifyManual, _btnPassVerifyManual,
                _btnVerifyManualRefresh, _btnManualAssist, _cboKindVerifyManual, _chkHideVerifiedManual);
            _btnClassifyVerify.Type = AntdUI.TTypeMini.Default;
            _btnClassifyVerify.Radius = 8;
            // 文案改长（筛选可Puppet核验项）：宽度给到能容下 7 个汉字 + "Puppet"
            _btnClassifyVerify.Size = new Size(170, 32);
            _btnClassifyVerify.Margin = new Padding(8, 6, 0, 0);
            _groupVerifyManualRight.Controls.Add(_btnClassifyVerify);
            _groupVerifyManualRight.Controls.SetChildIndex(_btnClassifyVerify, 1);
            BuildVerifyPage(_tabVerifyPuppet, _pageVerifyPuppet, _lblVerifyPuppetHint, _lstVerifyPuppet,
                _filterVerifyPuppet, _txtSearchVerifyPuppet, _cboStatusVerifyPuppet, puppet: true,
                _barVerifyPuppet, _groupVerifyPuppetLeft, _groupVerifyPuppetRight,
                _btnSelectAllVerifyPuppet, _btnDeleteVerifyPuppet, _btnPassVerifyPuppet,
                _btnVerifyPuppetRefresh, _btnVerifyStart, _cboKindVerifyPuppet, _chkHideVerifiedPuppet);
        }

        private void BuildVerifyPage(
            AntdUI.TabPage tab, TableLayoutPanel page, AntdUI.Label hint, CheckedListBox list,
            FlowLayoutPanel filter, AntdUI.Input search, AntdUI.Select status, bool puppet,
            TableLayoutPanel bar, FlowLayoutPanel left, FlowLayoutPanel right,
            AntdUI.Button selectAll, AntdUI.Button delete, AntdUI.Button pass,
            AntdUI.Button refresh, AntdUI.Button primary,
            AntdUI.Select kindFilter, AntdUI.Checkbox hideVerified)
        {
            string role = puppet ? "VerifyPuppet" : "VerifyManual";
            tab.Name = "tab" + role;
            page.Name = "page" + role;
            hint.Name = "lbl" + role + "Hint";
            filter.Name = "filter" + role;
            bar.Name = "bar" + role;
            left.Name = "group" + role + "Left";
            right.Name = "group" + role + "Right";
            selectAll.Name = "btnSelectAll" + role;
            delete.Name = "btnDelete" + role;
            pass.Name = "btnPass" + role;
            refresh.Name = "btnRefresh" + role;
            primary.Name = string.IsNullOrEmpty(primary.Name) ? "btnPrimary" + role : primary.Name;
            hideVerified.Name = "chkHideVerified" + role;
            tab.Padding = new Padding(6);
            tab.Dock = DockStyle.Fill;


            page.Dock = DockStyle.Fill;
            page.ColumnCount = 1;
            page.RowCount = 3;
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            page.Margin = new Padding(0);

            // 说明文字与选框同一行：左侧搜索 + 状态，右侧说明贴窗体右边，与列表、操作条右缘对齐
            var head = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            head.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            hint.Dock = DockStyle.Fill;
            hint.AutoSize = false;
            hint.AutoEllipsis = true;
            hint.TextMultiLine = false;
            hint.TextAlign = ContentAlignment.MiddleRight;
            hint.Font = new Font("Segoe UI", 8.5F);
            hint.ForeColor = UiStyle.Muted;
            hint.Margin = new Padding(8, 0, 0, 0);

            // 状态只列这一栏实际会出现的几种：待处置 / 核验中 / 已核验 / 未通过。人工核验是默认归属，
            // 「待分类」不再存在；第 1/2 轮标签由「分类」下拉筛选
            filter.AutoSize = true;
            filter.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            filter.FlowDirection = FlowDirection.LeftToRight;
            filter.WrapContents = false;
            filter.Margin = new Padding(0);

            // 三个筛选控件都带 Name：Puppet 按文本找控件时，账本六个页签里「全部状态」这类
            // 文本在隐藏页上重复，按文本会命错页签的控件（筛了没反应的样子）
            string prefix = puppet ? "cboVerifyPuppet" : "cboVerifyManual";
            search.Name = prefix + "Search";
            search.Size = new Size(260, 30);
            search.Radius = 8;
            search.BorderWidth = 1;
            search.PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted);
            search.PlaceholderText = Localization.T("搜索编号 / 摘要 / 证据");
            search.Margin = new Padding(0, 4, 8, 0);
            search.Tag = list;
            search.TextChanged += OnFilterChanged;

            // 与旁边「状态」下拉同宽同高（116×30），两个筛选框在同一行看起来是一对
            kindFilter.Name = prefix + "Kind";
            kindFilter.Width = 116;
            kindFilter.Height = 30;
            kindFilter.Radius = 8;
            kindFilter.ListAutoWidth = true;
            kindFilter.Margin = new Padding(0, 4, 8, 0);
            kindFilter.Tag = list;
            kindFilter.SelectedValueChanged += OnFilterChanged;
            kindFilter.Items.Add(new AntdUI.SelectItem(Localization.T("全部分类")) { Tag = "" });
            kindFilter.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerKindVisual")) { Tag = "kind:" + FindingTriage.VerifyKindVisual });
            kindFilter.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerKindNonVisual")) { Tag = "kind:" });
            kindFilter.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerGateVersion")) { Tag = "gate:" + FindingTriage.VerifyGateVersion });
            kindFilter.Items.Add(new AntdUI.SelectItem(Localization.T("LedgerGateNow")) { Tag = "gate:" });
            kindFilter.SelectedIndex = 0;

            status.Name = prefix + "Status";
            status.Width = 116;
            status.Height = 30;
            status.Radius = 8;
            status.ListAutoWidth = true;
            status.Margin = new Padding(0, 4, 8, 0);
            status.Tag = list;
            status.SelectedValueChanged += OnFilterChanged;
            status.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            status.Items.Add(new AntdUI.SelectItem(Localization.T("待处置")) { Tag = FindingTriage.Open });
            status.Items.Add(new AntdUI.SelectItem(Localization.T("核验中")) { Tag = FindingTriage.Processing });
            status.Items.Add(new AntdUI.SelectItem(Localization.T("已核验")) { Tag = VerifyStatePassed });
            status.Items.Add(new AntdUI.SelectItem(Localization.T("未通过")) { Tag = VerifyStateFailed });
            status.SelectedIndex = 0;

            filter.Controls.Add(search);
            filter.Controls.Add(kindFilter);
            filter.Controls.Add(status);

            head.Controls.Add(filter, 0, 0);
            head.Controls.Add(hint, 1, 0);

            list.Dock = DockStyle.Fill;
            list.Name = prefix + "List";
            list.IntegralHeight = false;
            // 点行任意位置即切换勾选（与三栏同一口径）
            list.CheckOnClick = true;
            list.Font = new Font("Segoe UI", 9F);
            list.BorderStyle = BorderStyle.FixedSingle;
            list.Margin = new Padding(0);
            list.ItemCheck += OnItemCheck;
            list.MouseDown += OnListMouseDown;
            list.MouseUp += OnListMouseUp;

            bar.Dock = DockStyle.Fill;
            bar.ColumnCount = 3;
            bar.RowCount = 1;
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            bar.Margin = new Padding(0);

            foreach (var group in new[] { left, right })
            {
                group.AutoSize = true;
                group.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                group.WrapContents = false;
                group.Margin = new Padding(0);
            }
            left.FlowDirection = FlowDirection.LeftToRight;
            // 右组从右往左排：第一个加进去的贴最右，加序即「主操作在前」
            right.FlowDirection = FlowDirection.RightToLeft;

            selectAll.Text = Localization.T("全选");
            selectAll.Radius = 8;
            selectAll.Size = new Size(72, 32);
            selectAll.Margin = new Padding(0, 6, 8, 0);
            selectAll.Tag = list;
            selectAll.Click += OnSelectAll;

            delete.Text = Localization.T("删除");
            delete.Radius = 8;
            delete.Size = new Size(72, 32);
            delete.Margin = new Padding(0, 6, 8, 0);
            delete.Tag = list;
            delete.Click += OnDelete;

            pass.Text = Localization.T("核验通过");
            pass.Radius = 8;
            pass.Size = new Size(110, 32);
            pass.Margin = new Padding(8, 6, 0, 0);
            pass.Tag = list;
            pass.Click += OnVerifyPass;

            refresh.Text = Localization.T("刷新状态");
            refresh.Radius = 8;
            refresh.Size = new Size(110, 32);
            refresh.Margin = new Padding(0, 6, 8, 0);
            refresh.Click += OnRefresh;

            hideVerified.Text = Localization.T("LedgerHideVerified");
            hideVerified.AutoSize = false;
            hideVerified.Width = 110;
            // 与同排按钮同高（32），与账本各栏「隐藏已处理」同一口径
            hideVerified.Height = 32;
            hideVerified.ForeColor = UiStyle.Muted;
            hideVerified.Margin = new Padding(0, 6, 8, 0);
            // 默认勾选：已核验（通过/未通过）的条目不占列表，取消勾选可回看
            hideVerified.Checked = true;
            hideVerified.CheckedChanged += OnHideVerifiedChanged;

            primary.Type = AntdUI.TTypeMini.Primary;
            primary.Radius = 8;
            primary.Size = new Size(150, 32);
            primary.Margin = new Padding(8, 6, 0, 0);

            left.Controls.Add(selectAll);
            left.Controls.Add(delete);
            left.Controls.Add(refresh);
            left.Controls.Add(hideVerified);
            right.Controls.Add(primary);
            right.Controls.Add(pass);
            bar.Controls.Add(left, 0, 0);
            bar.Controls.Add(right, 2, 0);

            page.Controls.Add(head, 0, 0);
            page.Controls.Add(list, 0, 1);
            page.Controls.Add(bar, 0, 2);
            tab.Controls.Add(page);
        }
    }
}
