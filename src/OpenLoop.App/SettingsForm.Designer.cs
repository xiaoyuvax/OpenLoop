namespace OpenLoop.App
{
    partial class SettingsForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private AntdUI.Tabs _tabs;
        private AntdUI.TabPage _pageGeneral;
        private AntdUI.TabPage _pageSecurity;
        private AntdUI.TabPage _pageIterate;
        private TableLayoutPanel _iterate;
        private AntdUI.TabPage _pageModels;
        private TableLayoutPanel _tools;
        private AntdUI.Label _lblWebFetch;
        private AntdUI.Select _cboWebFetch;
        private AntdUI.Label _lblWebFetchHint;
        private AntdUI.Label _lblReadFileBoost;
        private FlowLayoutPanel _readFileBoostFlow;
        private AntdUI.Switch _switchReadFileBoost;
        private AntdUI.Label _lblReadFileBoostHint;
        private AntdUI.Label _lblToolOutputCompress;
        private FlowLayoutPanel _toolOutputCompressFlow;
        private AntdUI.Switch _switchToolOutputCompress;
        private AntdUI.Label _lblToolOutputCompressHint;
        private AntdUI.Label _lblToolsNote;
        private TableLayoutPanel _statsBox;
        private AntdUI.Label _lblStatsTitle;
        private AntdUI.Select _cboStatsSession;
        private AntdUI.Input _txtTokenStats;
        private FlowLayoutPanel _statsButtons;
        private AntdUI.Button _btnRefreshStats;
        private AntdUI.Button _btnClearStats;
        private AntdUI.TabPage _pageTools;
        private TableLayoutPanel _skills;
        private TableLayoutPanel _skillHeader;
        private AntdUI.Select _selSkillScope;
        private ComboBox _cboSkillWorkspace;
        private AntdUI.Label _lblSkillsPath;
        private AntdUI.Table _tblSkills;
        private AntdUI.Column _colSkillOn;
        private AntdUI.Column _colSkillName;
        private AntdUI.Column _colSkillFrom;
        private AntdUI.Column _colSkillDesc;
        private AntdUI.Label _lblSkillsHint;
        private FlowLayoutPanel _skillActions;
        private AntdUI.Button _btnSkillToggle;
        private AntdUI.Button _btnSkillInstall;
        private AntdUI.Button _btnSkillUninstall;
        private AntdUI.TabPage _pageSkills;
        private AntdUI.TabPage _pagePlugins;
        private AntdUI.TabPage _pageHooks;
        private AntdUI.TabPage _pageMcp;

        private TableLayoutPanel _general;
        private TableLayoutPanel _security;
        private AntdUI.Label _lblLanguage;
        private AntdUI.Select _cboLanguage;
        private AntdUI.Label _lblTheme;
        private AntdUI.Select _cboTheme;
        private AntdUI.Label _lblFontScale;
        private AntdUI.Select _cboFontScale;
        private AntdUI.Label _lblIdleRecycle;
        private AntdUI.Select _cboIdleRecycle;
        private AntdUI.Label _lblFullAccess;
        private FlowLayoutPanel _fullFlow;
        private AntdUI.Switch _switchFullAccess;
        private AntdUI.Label _lblFullAccessHint;
        private AntdUI.Label _lblAutoApprove;
        private FlowLayoutPanel _autoApproveFlow;
        private AntdUI.Switch _switchAutoApprove;
        private AntdUI.Label _lblAutoApproveHint;
        private AntdUI.Label _lblAgents;
        private FlowLayoutPanel _agentsFlow;
        private AntdUI.Switch _switchAgents;
        private AntdUI.Label _lblAgentsHint;
        private AntdUI.Label _lblThinking;
        private FlowLayoutPanel _thinkingFlow;
        private AntdUI.Switch _switchThinking;
        private AntdUI.Label _lblThinkingHint;
        private AntdUI.Label _lblStreamStyle;
        private AntdUI.Select _cboStreamStyle;
        private AntdUI.Label _lblStreamStyleHint;
        private FlowLayoutPanel _streamStyleFlow;
        private AntdUI.Label _lblNarrow;
        private FlowLayoutPanel _narrowFlow;
        private AntdUI.Switch _switchNarrow;
        private AntdUI.Label _lblNarrowHint;
        private AntdUI.Label _lblMarkdown;
        private FlowLayoutPanel _markdownFlow;
        private AntdUI.Switch _switchMarkdown;
        private AntdUI.Label _lblMarkdownHint;
        private AntdUI.Label _lblAutoEvolve;
        private FlowLayoutPanel _autoEvolveFlow;
        private AntdUI.Switch _switchAutoEvolve;
        private AntdUI.Label _lblAutoEvolveHint;
        private AntdUI.Label _lblEnableFindings;
        private FlowLayoutPanel _findingsFlow;
        private AntdUI.Switch _switchEnableFindings;
        private AntdUI.Label _lblEnableFindingsHint;
        private AntdUI.Label _lblAutoIterate;
        private FlowLayoutPanel _autoIterateFlow;
        private AntdUI.Switch _switchAutoIterate;
        private AntdUI.Label _lblAutoIterateHint;
        private AntdUI.Label _lblAutoVerify;
        private FlowLayoutPanel _autoVerifyFlow;
        private AntdUI.Switch _switchAutoVerify;
        private AntdUI.Label _lblAutoVerifyHint;
        private AntdUI.Button _btnRetryPush;
        private AntdUI.Input _txtPushStatus;
        private AntdUI.Label _lblGeneralNote;
        private AntdUI.Label _lblSecurityNote;
    private AntdUI.Label _lblOutsideWrite;
    private FlowLayoutPanel _outsideWriteFlow;
    private AntdUI.Switch _switchOutsideWrite;
    private AntdUI.Label _lblOutsideWriteHint;
    private AntdUI.Label _lblSecurityReview;
    private FlowLayoutPanel _securityReviewFlow;
    private AntdUI.Switch _switchSecurityReview;
    private AntdUI.Label _lblSecurityReviewHint;

        private TableLayoutPanel _models;
        private AntdUI.Label _lblProvider;
        private AntdUI.Select _cboProvider;
        private FlowLayoutPanel _providerButtons;
        private AntdUI.Button _btnAddProvider;
        private AntdUI.Button _btnRemoveProvider;
        private AntdUI.Label _lblName;
        private AntdUI.Input _txtName;
        private AntdUI.Label _lblUrl;
        private AntdUI.Input _txtUrl;
        private AntdUI.Label _lblKey;
        private AntdUI.Input _txtKey;
        private AntdUI.Label _lblHint;
        private FlowLayoutPanel _providerActions;
        private AntdUI.Button _btnFetch;
        private AntdUI.Button _btnTest;
        private AntdUI.Label _lblNativeShell;
        private AntdUI.Switch _switchDisableNativeShell;
        private AntdUI.Button _btnConfigureOpenCode;
        private AntdUI.Button _btnShowKey;
        private AntdUI.Label _lblStatus;
        private AntdUI.Label _lblModels;
        private FlowLayoutPanel _modelAdd;
        private AntdUI.Input _txtModelId;
        private AntdUI.Button _btnAddModel;
        private AntdUI.Button _btnClearModels;
        private AntdUI.Button _btnRemoveModel;
        private AntdUI.Button _btnModelProps;
        private FlowLayoutPanel _modelActions;
        private CheckedListBox _lstModels;

        private AntdUI.TabPage _pageCollab;
        private AntdUI.TabPage _pageLedger;
        private TableLayoutPanel _collab;
        private AntdUI.Label _lblEnableCollab;
        private FlowLayoutPanel _enableCollabFlow;
        private AntdUI.Switch _switchEnableCollab;
        private AntdUI.Label _lblEnableCollabHint;
        private AntdUI.Label _lblEnableOpenCodeTask;
        private FlowLayoutPanel _enableOpenCodeTaskFlow;
        private AntdUI.Switch _switchEnableOpenCodeTask;
        private AntdUI.Label _lblEnableOpenCodeTaskHint;
        private AntdUI.Button _btnConfigureOpenCodeTask;
        private AntdUI.Label _lblEnableDshTask;
        private FlowLayoutPanel _enableDshTaskFlow;
        private AntdUI.Switch _switchEnableDshTask;
        private AntdUI.Label _lblEnableDshTaskHint;
        private AntdUI.Button _btnConfigureDshTask;
        private AntdUI.Label _lblCollabPoll;
        private AntdUI.Select _cboCollabPoll;
        private AntdUI.Label _lblCollabReuse;
        private FlowLayoutPanel _collabReuseFlow;
        private AntdUI.Switch _switchCollabReuse;
        private AntdUI.Label _lblCollabReuseHint;
        private AntdUI.Label _lblCollabNote;
        private AntdUI.Label _lblCollabTaskNote;

        private FlowLayoutPanel _buttons;
        private TableLayoutPanel _footer;
        private AntdUI.Button _btnCancel;
        private AntdUI.Button _btnSave;
        private AntdUI.Button _btnAiConfig;
        private AntdUI.Button _btnImprove;
        private ToolTip _tips;

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tips?.Dispose();
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();

            _root = new TableLayoutPanel();
            _tabs = new AntdUI.Tabs();
            _pageGeneral = new AntdUI.TabPage();
            _pageSecurity = new AntdUI.TabPage();
            _pageIterate = new AntdUI.TabPage();
            _iterate = new TableLayoutPanel();
            _pageModels = new AntdUI.TabPage();
            _pageTools = new AntdUI.TabPage();
            _pageSkills = new AntdUI.TabPage();
            _pagePlugins = new AntdUI.TabPage();
            _pageHooks = new AntdUI.TabPage();
            _pageMcp = new AntdUI.TabPage();
            _pageCollab = new AntdUI.TabPage();
            _pageLedger = new AntdUI.TabPage();

            _skills = new TableLayoutPanel();
            _skillHeader = new TableLayoutPanel();
            _selSkillScope = new AntdUI.Select();
            _cboSkillWorkspace = new ComboBox();
            _lblSkillsPath = new AntdUI.Label();
            _tblSkills = new AntdUI.Table();
            _colSkillOn = new AntdUI.Column("On", Localization.T("Status"));
            _colSkillName = new AntdUI.Column("Name", Localization.T("TabSkills"));
            _colSkillFrom = new AntdUI.Column("From", Localization.T("ColFrom"));
            _colSkillDesc = new AntdUI.Column("Description", Localization.T("ColDescription"));
            _lblSkillsHint = new AntdUI.Label();
            _skillActions = new FlowLayoutPanel();
            _btnSkillToggle = new AntdUI.Button();
            _btnSkillInstall = new AntdUI.Button();
            _btnSkillUninstall = new AntdUI.Button();

            _general = new TableLayoutPanel();
            _security = new TableLayoutPanel();
            _lblLanguage = new AntdUI.Label();
            _cboLanguage = new AntdUI.Select();
            _lblTheme = new AntdUI.Label();
            _cboTheme = new AntdUI.Select();
            _lblFontScale = new AntdUI.Label();
            _cboFontScale = new AntdUI.Select();
            _lblIdleRecycle = new AntdUI.Label();
            _cboIdleRecycle = new AntdUI.Select();
            _lblFullAccess = new AntdUI.Label();
            _fullFlow = new FlowLayoutPanel();
            _switchFullAccess = new AntdUI.Switch();
            _lblFullAccessHint = new AntdUI.Label();
            _lblAutoApprove = new AntdUI.Label();
            _autoApproveFlow = new FlowLayoutPanel();
            _switchAutoApprove = new AntdUI.Switch();
            _lblAutoApproveHint = new AntdUI.Label();
            _tools = new TableLayoutPanel();
            _lblWebFetch = new AntdUI.Label();
            _cboWebFetch = new AntdUI.Select();
            _lblWebFetchHint = new AntdUI.Label();
            _lblToolsNote = new AntdUI.Label();
            _statsBox = new TableLayoutPanel();
            _lblStatsTitle = new AntdUI.Label();
            _cboStatsSession = new AntdUI.Select();
            _txtTokenStats = new AntdUI.Input();
            _statsButtons = new FlowLayoutPanel();
            _btnRefreshStats = new AntdUI.Button();
            _btnClearStats = new AntdUI.Button();
            _lblReadFileBoost = new AntdUI.Label();
            _readFileBoostFlow = new FlowLayoutPanel();
            _switchReadFileBoost = new AntdUI.Switch();
            _lblReadFileBoostHint = new AntdUI.Label();
            _lblToolOutputCompress = new AntdUI.Label();
            _toolOutputCompressFlow = new FlowLayoutPanel();
            _switchToolOutputCompress = new AntdUI.Switch();
            _lblToolOutputCompressHint = new AntdUI.Label();
            _lblAgents = new AntdUI.Label();
            _agentsFlow = new FlowLayoutPanel();
            _switchAgents = new AntdUI.Switch();
            _lblAgentsHint = new AntdUI.Label();
            _lblThinking = new AntdUI.Label();
            _thinkingFlow = new FlowLayoutPanel();
            _switchThinking = new AntdUI.Switch();
            _lblThinkingHint = new AntdUI.Label();
            _lblStreamStyle = new AntdUI.Label();
            _cboStreamStyle = new AntdUI.Select();
            _lblStreamStyleHint = new AntdUI.Label();
            _streamStyleFlow = new FlowLayoutPanel();
            _lblNarrow = new AntdUI.Label();
            _narrowFlow = new FlowLayoutPanel();
            _switchNarrow = new AntdUI.Switch();
            _lblNarrowHint = new AntdUI.Label();
            _lblMarkdown = new AntdUI.Label();
            _markdownFlow = new FlowLayoutPanel();
            _switchMarkdown = new AntdUI.Switch();
            _lblMarkdownHint = new AntdUI.Label();
            _lblAutoEvolve = new AntdUI.Label();
            _autoEvolveFlow = new FlowLayoutPanel();
            _switchAutoEvolve = new AntdUI.Switch();
            _lblAutoEvolveHint = new AntdUI.Label();
            _lblEnableFindings = new AntdUI.Label();
            _findingsFlow = new FlowLayoutPanel();
            _switchEnableFindings = new AntdUI.Switch();
            _lblEnableFindingsHint = new AntdUI.Label();
            _lblAutoIterate = new AntdUI.Label();
            _autoIterateFlow = new FlowLayoutPanel();
            _switchAutoIterate = new AntdUI.Switch();
            _lblAutoIterateHint = new AntdUI.Label();
            _lblAutoVerify = new AntdUI.Label();
            _autoVerifyFlow = new FlowLayoutPanel();
            _switchAutoVerify = new AntdUI.Switch();
            _lblAutoVerifyHint = new AntdUI.Label();
            _btnRetryPush = new AntdUI.Button();
            _txtPushStatus = new AntdUI.Input();
            _lblGeneralNote = new AntdUI.Label();
            _lblSecurityNote = new AntdUI.Label();
            _lblOutsideWrite = new AntdUI.Label();
            _outsideWriteFlow = new FlowLayoutPanel();
            _switchOutsideWrite = new AntdUI.Switch();
            _lblOutsideWriteHint = new AntdUI.Label();
            _lblSecurityReview = new AntdUI.Label();
            _securityReviewFlow = new FlowLayoutPanel();
            _switchSecurityReview = new AntdUI.Switch();
            _lblSecurityReviewHint = new AntdUI.Label();

            _collab = new TableLayoutPanel();
            _lblEnableCollab = new AntdUI.Label();
            _enableCollabFlow = new FlowLayoutPanel();
            _switchEnableCollab = new AntdUI.Switch();
            _lblEnableCollabHint = new AntdUI.Label();
            _lblEnableOpenCodeTask = new AntdUI.Label();
            _enableOpenCodeTaskFlow = new FlowLayoutPanel();
            _switchEnableOpenCodeTask = new AntdUI.Switch();
            _lblEnableOpenCodeTaskHint = new AntdUI.Label();
            _btnConfigureOpenCodeTask = new AntdUI.Button();
            _lblEnableDshTask = new AntdUI.Label();
            _enableDshTaskFlow = new FlowLayoutPanel();
            _switchEnableDshTask = new AntdUI.Switch();
            _lblEnableDshTaskHint = new AntdUI.Label();
            _btnConfigureDshTask = new AntdUI.Button();
            _lblCollabPoll = new AntdUI.Label();
            _cboCollabPoll = new AntdUI.Select();
            _lblCollabReuse = new AntdUI.Label();
            _collabReuseFlow = new FlowLayoutPanel();
            _switchCollabReuse = new AntdUI.Switch();
            _lblCollabReuseHint = new AntdUI.Label();
            _lblCollabNote = new AntdUI.Label();
            _lblCollabTaskNote = new AntdUI.Label();

            _models = new TableLayoutPanel();
            _lblProvider = new AntdUI.Label();
            _cboProvider = new AntdUI.Select();
            _providerButtons = new FlowLayoutPanel();
            _btnAddProvider = new AntdUI.Button();
            _btnRemoveProvider = new AntdUI.Button();
            _lblName = new AntdUI.Label();
            _txtName = new AntdUI.Input();
            _lblUrl = new AntdUI.Label();
            _txtUrl = new AntdUI.Input();
            _lblKey = new AntdUI.Label();
            _txtKey = new AntdUI.Input();
            _lblHint = new AntdUI.Label();
            _providerActions = new FlowLayoutPanel();
            _btnFetch = new AntdUI.Button();
            _btnTest = new AntdUI.Button();
            _lblNativeShell = new AntdUI.Label();
            _switchDisableNativeShell = new AntdUI.Switch();
            _btnConfigureOpenCode = new AntdUI.Button();
            _btnShowKey = new AntdUI.Button();
            _lblStatus = new AntdUI.Label();
            _lblModels = new AntdUI.Label();
            _modelAdd = new FlowLayoutPanel();
            _txtModelId = new AntdUI.Input();
            _btnAddModel = new AntdUI.Button();
            _btnClearModels = new AntdUI.Button();
            _btnRemoveModel = new AntdUI.Button();
            _btnModelProps = new AntdUI.Button();
            _modelActions = new FlowLayoutPanel();
            _lstModels = new CheckedListBox();

            _buttons = new FlowLayoutPanel();
            _footer = new TableLayoutPanel();
            _btnCancel = new AntdUI.Button();
            _btnSave = new AntdUI.Button();
            _btnAiConfig = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 2;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(12, 6, 12, 4);

            // 底栏两格：左「改进此页」（缩进对齐内容区最左 label 列：12 + 8）· 右侧操作簇（Dock=Fill + 右到左排）
            _footer.Dock = DockStyle.Fill;
            _footer.ColumnCount = 2;
            _footer.RowCount = 1;
            _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _footer.Margin = new Padding(0);

            _tabs.Name = "settingsTabs";   // 供 Puppet 测试面按名定位（AntdUI 页签无默认 Name，TestSurface 按文本会撞上别的 Tabs/按钮）
            _tabs.Dock = DockStyle.Fill;
            _tabs.Type = AntdUI.TabType.Card;   // 卡片型页签：页头有边框与底色区分，可切换性可见（与设置页、Harness 页同一套外观）
            _tabs.Margin = new Padding(0);
            _tabs.Gap = 18;

            _pageGeneral.Text = Localization.T("TabGeneral");
            _pageGeneral.ReadOnly = true;
            _pageGeneral.Dock = DockStyle.Fill;

            _pageSecurity.Text = Localization.T("TabSecurity");
            _pageSecurity.ReadOnly = true;
            _pageSecurity.Dock = DockStyle.Fill;

            _pageModels.Text = Localization.T("TabModels");
            _pageModels.ReadOnly = true;
            _pageModels.Dock = DockStyle.Fill;

            _pageIterate.Text = Localization.T("TabIterate");
            _pageIterate.ReadOnly = true;
            _pageIterate.Dock = DockStyle.Fill;

            _pageTools.Text = Localization.T("TabTools");
            _pageTools.ReadOnly = true;
            _pageTools.Dock = DockStyle.Fill;
            // 8 行固定高度合计约 514：窗口不够高时页签自己滚动，不把统计区压成一条缝
            _pageTools.AutoScroll = true;

            _pageSkills.Text = Localization.T("TabSkills");
            _pageSkills.ReadOnly = true;
            _pageSkills.Dock = DockStyle.Fill;

            _pagePlugins.Text = Localization.T("TabPlugins");
            _pagePlugins.ReadOnly = true;
            _pagePlugins.Dock = DockStyle.Fill;

            _pageHooks.Text = Localization.T("TabHooks");
            _pageHooks.ReadOnly = true;
            _pageHooks.Dock = DockStyle.Fill;

            _pageMcp.Text = Localization.T("TabMcp");
            _pageMcp.ReadOnly = true;
            _pageMcp.Dock = DockStyle.Fill;

            _pageCollab.Text = Localization.T("TabCollab");
            _pageCollab.ReadOnly = true;
            _pageCollab.Dock = DockStyle.Fill;

            _pageLedger.Text = Localization.T("TabLedger");
            _pageLedger.ReadOnly = true;
            _pageLedger.Dock = DockStyle.Fill;

            // 普通
            _general.Dock = DockStyle.Fill;
            _general.ColumnCount = 2;
            _general.RowCount = 10;
            _general.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            _general.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _general.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _general.Padding = new Padding(8, 16, 8, 8);

            ConfigureLabel(_lblLanguage, Localization.T("Language"));
            ConfigureLabel(_lblTheme, Localization.T("ThemeAccent"));
            ConfigureLabel(_lblFontScale, Localization.T("UiFontScale"));
            ConfigureLabel(_lblIdleRecycle, Localization.T("IdleRecycle"));
            // 同 _lblSecurityReview：绝对列宽不随 DPI 缩放，6 字标题 250% 下会被裁掉
            _lblIdleRecycle.Dock = DockStyle.None;
            _lblIdleRecycle.AutoSize = true;
            _lblIdleRecycle.Anchor = AnchorStyles.Left;
            ConfigureLabel(_lblFullAccess, Localization.T("FullAccess"));
            ConfigureLabel(_lblAutoApprove, Localization.T("AutoApprove"));
            ConfigureLabel(_lblAgents, "AGENTS.md");
            ConfigureLabel(_lblThinking, Localization.T("Thinking"));
            ConfigureLabel(_lblAutoEvolve, Localization.T("AutoEvolve"));
            ConfigureLabel(_lblAutoIterate, Localization.T("AutoIterate"));
            ConfigureLabel(_lblAutoVerify, Localization.T("AutoVerify"));
            ConfigureLabel(_lblOutsideWrite, Localization.T("OutsideWrite"));

            _cboLanguage.Dock = DockStyle.Fill;
            _cboLanguage.Radius = 8;
            _cboLanguage.Margin = new Padding(0, 6, 240, 6);
            _cboLanguage.Items.Add(new AntdUI.SelectItem(Localization.T("FollowSystem")) { Tag = "" });
            _cboLanguage.Items.Add(new AntdUI.SelectItem(Localization.T("Zh")) { Tag = "zh" });
            _cboLanguage.Items.Add(new AntdUI.SelectItem(Localization.T("En")) { Tag = "en" });

            _cboTheme.Dock = DockStyle.Fill;
            _cboTheme.Radius = 8;
            _cboTheme.Margin = new Padding(0, 6, 240, 6);
            _cboTheme.Items.Add(new AntdUI.SelectItem(Localization.T("ThemeLight")) { Tag = "light" });
            _cboTheme.Items.Add(new AntdUI.SelectItem(Localization.T("ThemeDark")) { Tag = "dark" });
            _cboTheme.Items.Add(new AntdUI.SelectItem(Localization.T("ThemeGrayBlue")) { Tag = "grayblue" });

            _cboFontScale.Dock = DockStyle.Fill;
            _cboFontScale.Radius = 8;
            _cboFontScale.Margin = new Padding(0, 6, 240, 6);
            _cboFontScale.Items.Add(new AntdUI.SelectItem(Localization.T("FontDefault")) { Tag = "default" });
            _cboFontScale.Items.Add(new AntdUI.SelectItem(Localization.T("FontLarge")) { Tag = "large" });

            _cboIdleRecycle.Dock = DockStyle.Fill;
            _cboIdleRecycle.Radius = 8;
            _cboIdleRecycle.Margin = new Padding(0, 6, 240, 6);
            _cboIdleRecycle.Items.Add(new AntdUI.SelectItem(Localization.T("IdleRecycle5")) { Tag = 5 });
            _cboIdleRecycle.Items.Add(new AntdUI.SelectItem(Localization.T("IdleRecycle15")) { Tag = 15 });
            _cboIdleRecycle.Items.Add(new AntdUI.SelectItem(Localization.T("IdleRecycle30")) { Tag = 30 });
            _cboIdleRecycle.Items.Add(new AntdUI.SelectItem(Localization.T("IdleRecycleNever")) { Tag = 0 });

            _fullFlow.Dock = DockStyle.Fill;
            _fullFlow.FlowDirection = FlowDirection.LeftToRight;
            _fullFlow.WrapContents = false;
            _fullFlow.Margin = new Padding(0);

            _switchFullAccess.Width = 44;
            _switchFullAccess.Height = 22;
            _switchFullAccess.Margin = new Padding(0, 9, 8, 0);

            _lblFullAccessHint.AutoSize = true;
            _lblFullAccessHint.Text = Localization.T("FullAccessHint");
            _lblFullAccessHint.Font = new Font("Segoe UI", 8.5F);
            _lblFullAccessHint.ForeColor = UiStyle.Error;
            _lblFullAccessHint.Margin = new Padding(0, 11, 0, 0);

            _fullFlow.Controls.Add(_switchFullAccess);
            _fullFlow.Controls.Add(_lblFullAccessHint);

            _autoApproveFlow.Dock = DockStyle.Fill;
            _autoApproveFlow.FlowDirection = FlowDirection.LeftToRight;
            _autoApproveFlow.WrapContents = false;
            _autoApproveFlow.Margin = new Padding(0);

            _switchAutoApprove.Width = 44;
            _switchAutoApprove.Height = 22;
            _switchAutoApprove.Margin = new Padding(0, 9, 8, 0);

            _lblAutoApproveHint.AutoSize = true;
            _lblAutoApproveHint.Text = Localization.T("AutoApproveHint");
            _lblAutoApproveHint.Font = new Font("Segoe UI", 8.5F);
            _lblAutoApproveHint.ForeColor = UiStyle.Muted;
            _lblAutoApproveHint.Margin = new Padding(0, 11, 0, 0);

            _autoApproveFlow.Controls.Add(_switchAutoApprove);
            _autoApproveFlow.Controls.Add(_lblAutoApproveHint);

            _agentsFlow.Dock = DockStyle.Fill;
            _agentsFlow.FlowDirection = FlowDirection.LeftToRight;
            _agentsFlow.WrapContents = false;
            _agentsFlow.Margin = new Padding(0);

            _switchAgents.Width = 44;
            _switchAgents.Height = 22;
            _switchAgents.Checked = true;
            _switchAgents.Margin = new Padding(0, 9, 8, 0);

            _lblAgentsHint.AutoSize = true;
            _lblAgentsHint.Text = Localization.T("AgentsHint");
            _lblAgentsHint.Font = new Font("Segoe UI", 8.5F);
            _lblAgentsHint.ForeColor = UiStyle.Muted;
            _lblAgentsHint.Margin = new Padding(0, 11, 0, 0);

            _agentsFlow.Controls.Add(_switchAgents);
            _agentsFlow.Controls.Add(_lblAgentsHint);

            _thinkingFlow.Dock = DockStyle.Fill;
            _thinkingFlow.FlowDirection = FlowDirection.LeftToRight;
            _thinkingFlow.WrapContents = false;
            _thinkingFlow.Margin = new Padding(0);

            _switchThinking.Width = 44;
            _switchThinking.Height = 22;
            _switchThinking.Margin = new Padding(0, 9, 8, 0);

            _lblThinkingHint.AutoSize = true;
            _lblThinkingHint.Text = Localization.T("ThinkingHint");
            _lblThinkingHint.Font = new Font("Segoe UI", 8.5F);
            _lblThinkingHint.ForeColor = UiStyle.Muted;
            _lblThinkingHint.Margin = new Padding(0, 11, 0, 0);

            _thinkingFlow.Controls.Add(_switchThinking);
            _thinkingFlow.Controls.Add(_lblThinkingHint);

            // 流式输出样式：按轮（工具行在思维区，旧行为）/ 按步 / 按步且工具行在正文
            ConfigureLabel(_lblStreamStyle, Localization.T("StreamStyle"));
            _lblStreamStyle.TextMultiLine = true;
            _streamStyleFlow.Dock = DockStyle.Fill;
            _streamStyleFlow.FlowDirection = FlowDirection.LeftToRight;
            _streamStyleFlow.WrapContents = false;
            _streamStyleFlow.Margin = new Padding(0);
            _cboStreamStyle.Width = 240;
            _cboStreamStyle.Height = 30;
            _cboStreamStyle.Radius = 8;
            _cboStreamStyle.Margin = new Padding(0, 8, 12, 0);
            _cboStreamStyle.Items.Add(new AntdUI.SelectItem(Localization.T("StreamStyleRound")) { Tag = "round" });
            _cboStreamStyle.Items.Add(new AntdUI.SelectItem(Localization.T("StreamStyleStep")) { Tag = "step" });
            _cboStreamStyle.Items.Add(new AntdUI.SelectItem(Localization.T("StreamStyleStepTools")) { Tag = "step-tools" });
            _lblStreamStyleHint.AutoSize = true;
            _lblStreamStyleHint.Text = Localization.T("StreamStyleHint");
            _lblStreamStyleHint.Font = new Font("Segoe UI", 8.5F);
            _lblStreamStyleHint.ForeColor = UiStyle.Muted;
            _lblStreamStyleHint.Margin = new Padding(0, 14, 0, 0);
            _streamStyleFlow.Controls.Add(_cboStreamStyle);
            _streamStyleFlow.Controls.Add(_lblStreamStyleHint);

            ConfigureLabel(_lblNarrow, Localization.T("NarrowMode"));
            _narrowFlow.Dock = DockStyle.Fill;
            _narrowFlow.FlowDirection = FlowDirection.LeftToRight;
            _narrowFlow.WrapContents = false;
            _narrowFlow.Margin = new Padding(0);

            _switchNarrow.Name = "switchNarrow";
            _switchNarrow.Width = 44;
            _switchNarrow.Height = 22;
            _switchNarrow.Margin = new Padding(0, 9, 8, 0);

            _lblNarrowHint.AutoSize = true;
            _lblNarrowHint.Text = Localization.T("NarrowModeHint");
            _lblNarrowHint.Font = new Font("Segoe UI", 8.5F);
            _lblNarrowHint.ForeColor = UiStyle.Muted;
            _lblNarrowHint.Margin = new Padding(0, 11, 0, 0);

            _narrowFlow.Controls.Add(_switchNarrow);
            _narrowFlow.Controls.Add(_lblNarrowHint);

            ConfigureLabel(_lblMarkdown, Localization.T("MarkdownEnabled"));
            ConfigureSwitchRow(_markdownFlow, _switchMarkdown, _lblMarkdownHint, Localization.T("MarkdownEnabledHint"));

            _autoEvolveFlow.Dock = DockStyle.Fill;
            _autoEvolveFlow.FlowDirection = FlowDirection.LeftToRight;
            _autoEvolveFlow.WrapContents = false;
            _autoEvolveFlow.Margin = new Padding(0);

            _switchAutoEvolve.Width = 44;
            _switchAutoEvolve.Height = 22;
            _switchAutoEvolve.Margin = new Padding(0, 9, 8, 0);

            _autoEvolveFlow.Controls.Add(_switchAutoEvolve);

            _findingsFlow.Dock = DockStyle.Fill;
            _findingsFlow.FlowDirection = FlowDirection.LeftToRight;
            _findingsFlow.WrapContents = false;
            _findingsFlow.Margin = new Padding(0);

            _switchEnableFindings.Width = 44;
            _switchEnableFindings.Height = 22;
            _switchEnableFindings.Margin = new Padding(0, 9, 8, 0);

            _findingsFlow.Controls.Add(_switchEnableFindings);

            _autoIterateFlow.Dock = DockStyle.Fill;
            _autoIterateFlow.FlowDirection = FlowDirection.LeftToRight;
            _autoIterateFlow.WrapContents = false;
            _autoIterateFlow.Margin = new Padding(0);

            _switchAutoIterate.Width = 44;
            _switchAutoIterate.Height = 22;
            _switchAutoIterate.Margin = new Padding(0, 9, 8, 0);

            _autoIterateFlow.Controls.Add(_switchAutoIterate);

            _autoVerifyFlow.Dock = DockStyle.Fill;
            _autoVerifyFlow.FlowDirection = FlowDirection.LeftToRight;
            _autoVerifyFlow.WrapContents = false;
            _autoVerifyFlow.Margin = new Padding(0);

            _switchAutoVerify.Width = 44;
            _switchAutoVerify.Height = 22;
            _switchAutoVerify.Margin = new Padding(0, 9, 8, 0);

            _autoVerifyFlow.Controls.Add(_switchAutoVerify);

            // 补推送：迭代推送失败后本地已有提交、工作树干净，「提交并推送」永久灰掉，这里补一个重试入口
            _btnRetryPush.Text = Localization.T("IterRetryPush");
            // 补推送是「有未推送提交才出现」的动作：默认不占位，检测到未推送时才显示；
            // 主色实底（非 Ghost 浅色）保证浅色主题下按钮不会被当成没有（2026-12-10 用户反馈）
            _btnRetryPush.Type = AntdUI.TTypeMini.Primary;
            _btnRetryPush.Radius = 8;
            // 固定尺寸：TableLayoutPanel 对初始隐藏的控件不分配尺寸，Visible=true 后不重布局会保持 0×0 画不出来
            //（2026-12-10 实测 Width=0/Height=0，用户看不到按钮就是这个）
            _btnRetryPush.Width = 112;
            _btnRetryPush.Height = 32;
            _btnRetryPush.Enabled = false;
            _btnRetryPush.Visible = false;
            _btnRetryPush.Margin = new Padding(0, 6, 8, 0);
            _btnRetryPush.Click += OnRetryPush;

            _txtPushStatus.Dock = DockStyle.Fill;
            _txtPushStatus.Multiline = true;
            _txtPushStatus.ReadOnly = true;
            _txtPushStatus.BorderWidth = 1;
            _txtPushStatus.Radius = 8;
            _txtPushStatus.Font = new Font("Consolas", 9F);
            _txtPushStatus.Margin = new Padding(0, 6, 0, 0);

            _lblGeneralNote.AutoSize = false;
            _lblGeneralNote.Dock = DockStyle.Fill;
            _lblGeneralNote.Text = Localization.T("GeneralNote");
            _lblGeneralNote.Font = new Font("Segoe UI", 8.5F);
            _lblGeneralNote.ForeColor = UiStyle.Muted;
            _lblGeneralNote.TextAlign = ContentAlignment.TopLeft;
            _lblGeneralNote.Margin = new Padding(0, 10, 0, 0);

            _lblSecurityNote.AutoSize = false;
            _lblSecurityNote.Dock = DockStyle.Fill;
            _lblSecurityNote.Text = Localization.T("SecurityNote");
            _lblSecurityNote.Font = new Font("Segoe UI", 8.5F);
            _lblSecurityNote.ForeColor = UiStyle.Muted;
            _lblSecurityNote.TextAlign = ContentAlignment.TopLeft;
            _lblSecurityNote.Margin = new Padding(0, 10, 0, 0);

            _outsideWriteFlow.Dock = DockStyle.Fill;
            _outsideWriteFlow.FlowDirection = FlowDirection.LeftToRight;
            _outsideWriteFlow.WrapContents = false;
            _outsideWriteFlow.Margin = new Padding(0);

            _switchOutsideWrite.Width = 44;
            _switchOutsideWrite.Height = 22;
            _switchOutsideWrite.Margin = new Padding(0, 9, 8, 0);

            _lblOutsideWriteHint.AutoSize = true;
            _lblOutsideWriteHint.Text = Localization.T("OutsideWriteHint");
            _lblOutsideWriteHint.Font = new Font("Segoe UI", 8.5F);
            _lblOutsideWriteHint.ForeColor = UiStyle.Error;
            _lblOutsideWriteHint.Margin = new Padding(0, 11, 0, 0);

            _outsideWriteFlow.Controls.Add(_switchOutsideWrite);
            _outsideWriteFlow.Controls.Add(_lblOutsideWriteHint);

            ConfigureLabel(_lblSecurityReview, Localization.T("SecurityReview"));
            // TableLayoutPanel 的绝对列宽不随 DPI 缩放，250% 下四字标题被裁掉；标题自己量宽，不靠列宽
            _lblSecurityReview.Dock = DockStyle.None;
            _lblSecurityReview.AutoSize = true;
            _lblSecurityReview.Anchor = AnchorStyles.Left;
            _securityReviewFlow.Dock = DockStyle.Fill;
            _securityReviewFlow.FlowDirection = FlowDirection.LeftToRight;
            _securityReviewFlow.WrapContents = false;
            _securityReviewFlow.Margin = new Padding(0);

            _switchSecurityReview.Width = 44;
            _switchSecurityReview.Height = 22;
            _switchSecurityReview.Margin = new Padding(0, 9, 8, 0);

            ConfigureHint(_lblSecurityReviewHint, Localization.T("SecurityReviewHint"));
            // FlowLayoutPanel 里子控件 Dock=Fill 会让 Width/Height 赋值失效，长文案被裁掉；
            // 改回 None，由 OnSecurityReviewFlowLayout 按行宽量出真实高度（同 HarnessView.FitWrapped）
            _lblSecurityReviewHint.Dock = DockStyle.None;
            _lblSecurityReviewHint.Margin = new Padding(0, 7, 0, 0);
            _securityReviewFlow.Controls.Add(_switchSecurityReview);
            _securityReviewFlow.Controls.Add(_lblSecurityReviewHint);
            _securityReviewFlow.Layout += OnSecurityReviewFlowLayout;
            // 行高重算不能只靠 Layout：FlowLayoutPanel 在子控件尺寸固定、WrapContents=false 时，
            // 自身宽度变化（1→实际列宽）不会再触发 Layout，首次布局量出的巨大行高（250% 下实测 2599px）会永久残留。
            // SizeChanged 在列宽分配时必然触发，用它兜底重算。
            _securityReviewFlow.SizeChanged += OnSecurityReviewFlowSizeChanged;

            _general.Controls.Add(_lblLanguage, 0, 0);
            _general.Controls.Add(_cboLanguage, 1, 0);
            _general.Controls.Add(_lblTheme, 0, 1);
            _general.Controls.Add(_cboTheme, 1, 1);
            _general.Controls.Add(_lblFontScale, 0, 2);
            _general.Controls.Add(_cboFontScale, 1, 2);
            // 会话行为
            _general.Controls.Add(_lblAgents, 0, 3);
            _general.Controls.Add(_agentsFlow, 1, 3);
            _general.Controls.Add(_lblThinking, 0, 4);
            _general.Controls.Add(_thinkingFlow, 1, 4);
            _general.Controls.Add(_lblStreamStyle, 0, 5);
            _general.Controls.Add(_streamStyleFlow, 1, 5);
            _general.Controls.Add(_lblNarrow, 0, 6);
            _general.Controls.Add(_narrowFlow, 1, 6);
            _general.Controls.Add(_lblMarkdown, 0, 7);
            _general.Controls.Add(_markdownFlow, 1, 7);
            _general.Controls.Add(_lblIdleRecycle, 0, 8);
            _general.Controls.Add(_cboIdleRecycle, 1, 8);
            _general.Controls.Add(_lblGeneralNote, 0, 9);
            _general.SetColumnSpan(_lblGeneralNote, 2);
            _pageGeneral.Controls.Add(_general);

            // 安全（许可 / 审批 / 访问 / 回顾，四个开关一组，按包含关系排列）
            _security.Dock = DockStyle.Fill;
            _security.ColumnCount = 2;
            _security.RowCount = 5;
            _security.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            _security.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _security.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _security.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _security.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _security.RowStyles.Add(new RowStyle(SizeType.Absolute, 60F));
            _security.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _security.Padding = new Padding(8, 16, 8, 8);
            _security.Controls.Add(_lblFullAccess, 0, 0);
            _security.Controls.Add(_fullFlow, 1, 0);
            _security.Controls.Add(_lblAutoApprove, 0, 1);
            _security.Controls.Add(_autoApproveFlow, 1, 1);
            _security.Controls.Add(_lblOutsideWrite, 0, 2);
            _security.Controls.Add(_outsideWriteFlow, 1, 2);
            _security.Controls.Add(_lblSecurityReview, 0, 3);
            _security.Controls.Add(_securityReviewFlow, 1, 3);
            _security.Controls.Add(_lblSecurityNote, 0, 4);
            _security.SetColumnSpan(_lblSecurityNote, 2);
            _pageSecurity.Controls.Add(_security);

            // 迭代：先「问题记账」（演进/迭代/核验的证据来源），再自动演进（改行为版本）
            // 与自动迭代（改程序版本），最后补推送一行
            _iterate.Dock = DockStyle.Fill;
            _iterate.ColumnCount = 2;
            _iterate.RowCount = 11;
            _iterate.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            _iterate.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Absolute, 110F));
            _iterate.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _iterate.Padding = new Padding(8, 8, 8, 8);

            ConfigureHint(_lblEnableFindingsHint, Localization.T("EnableFindingsHint"));
            ConfigureHint(_lblAutoEvolveHint, Localization.T("AutoEvolveHint"));
            ConfigureHint(_lblAutoIterateHint, Localization.T("AutoIterateHint"));
            ConfigureHint(_lblAutoVerifyHint, Localization.T("AutoVerifyHint"));

            _iterate.Controls.Add(_lblEnableFindings, 0, 0);
            _iterate.Controls.Add(_findingsFlow, 1, 0);
            _iterate.Controls.Add(_lblEnableFindingsHint, 0, 1);
            _iterate.SetColumnSpan(_lblEnableFindingsHint, 2);
            _iterate.Controls.Add(_lblAutoEvolve, 0, 2);
            _iterate.Controls.Add(_autoEvolveFlow, 1, 2);
            _iterate.Controls.Add(_lblAutoEvolveHint, 0, 3);
            _iterate.SetColumnSpan(_lblAutoEvolveHint, 2);
            _iterate.Controls.Add(_lblAutoIterate, 0, 4);
            _iterate.Controls.Add(_autoIterateFlow, 1, 4);
            _iterate.Controls.Add(_lblAutoIterateHint, 0, 5);
            _iterate.SetColumnSpan(_lblAutoIterateHint, 2);
            _iterate.Controls.Add(_lblAutoVerify, 0, 6);
            _iterate.Controls.Add(_autoVerifyFlow, 1, 6);
            _iterate.Controls.Add(_lblAutoVerifyHint, 0, 7);
            _iterate.SetColumnSpan(_lblAutoVerifyHint, 2);
            _iterate.Controls.Add(_btnRetryPush, 0, 8);
            _iterate.SetColumnSpan(_btnRetryPush, 2);
            _iterate.Controls.Add(_txtPushStatus, 0, 9);
            _iterate.SetColumnSpan(_txtPushStatus, 2);
            _pageIterate.Controls.Add(_iterate);

            // 工具：一行一个控件，说明文字折行排在控件下方（与 Web 设置页同一顺序与分组）
            _tools.Dock = DockStyle.Top;
            _tools.Height = 496;
            _tools.ColumnCount = 3;
            _tools.RowCount = 8;
            _tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            _tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            // 8 行固定高度合计约 480：与窗口可视高度（600 - 根 Padding - 底栏 - 页头 ≈ 504）对齐，不出现滚动条
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 32F));
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 32F));
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            // 两条长描述行给足 3 行高（250% DPI 下 8pt 每行约 27px）：AutoSize 行配 AntdUI.Label
            // 只会按单行测高，多行文案会被裁没（0.1.107 即因此丢描述），固定高度不受此影响
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 84F));
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 84F));
            // 第 7 行放统计区：固定高（统计标题 + 文本区两行，标题行 34、文本区余量），窗口不够高时由页签滚动，不把统计区压没
            _tools.RowStyles.Add(new RowStyle(SizeType.Absolute, 120F));
            _tools.Padding = new Padding(8, 8, 8, 8);

            ConfigureLabel(_lblWebFetch, "WebFetch");

            _cboWebFetch.Dock = DockStyle.Fill;
            _cboWebFetch.Radius = 8;
            _cboWebFetch.Margin = new Padding(0, 6, 240, 6);
            _cboWebFetch.Items.Add(new AntdUI.SelectItem(Localization.T("WebFetchAllow")) { Tag = "allow" });
            _cboWebFetch.Items.Add(new AntdUI.SelectItem(Localization.T("WebFetchAsk")) { Tag = "ask" });
            _cboWebFetch.Items.Add(new AntdUI.SelectItem(Localization.T("WebFetchOff")) { Tag = "off" });

            ConfigureHint(_lblWebFetchHint, Localization.T("WebFetchHint"), 8F);
            ConfigureHint(_lblToolsNote, Localization.T("ToolsNote"), 8F);

            // ReadFile 工具强化开关：开关要给死尺寸（与「普通」页一致）；Dock=Fill 放进 FlowLayoutPanel 会缩成 0 尺寸、看不见
            ConfigureLabel(_lblReadFileBoost, Localization.T("ReadFileBoost"));
            _lblReadFileBoost.TextMultiLine = true;      // 比 88 宽的标签列宽，折行而不是裁掉
            _lblToolOutputCompress.TextMultiLine = true;
            _readFileBoostFlow.Dock = DockStyle.Fill;
            _readFileBoostFlow.FlowDirection = FlowDirection.LeftToRight;
            _readFileBoostFlow.WrapContents = false;
            _readFileBoostFlow.Margin = new Padding(0);
            _switchReadFileBoost.Width = 44;
            _switchReadFileBoost.Height = 22;
            _switchReadFileBoost.Margin = new Padding(0, 9, 8, 0);
            _readFileBoostFlow.Controls.Add(_switchReadFileBoost);
            ConfigureHint(_lblReadFileBoostHint, Localization.T("ReadFileBoostHint"), 8F);

            // 工具输出压缩开关
            ConfigureLabel(_lblToolOutputCompress, Localization.T("ToolOutputCompress"));
            _toolOutputCompressFlow.Dock = DockStyle.Fill;
            _toolOutputCompressFlow.FlowDirection = FlowDirection.LeftToRight;
            _toolOutputCompressFlow.WrapContents = false;
            _toolOutputCompressFlow.Margin = new Padding(0);
            _switchToolOutputCompress.Width = 44;
            _switchToolOutputCompress.Height = 22;
            _switchToolOutputCompress.Margin = new Padding(0, 9, 8, 0);
            _toolOutputCompressFlow.Controls.Add(_switchToolOutputCompress);
            ConfigureHint(_lblToolOutputCompressHint, Localization.T("ToolOutputCompressHint"), 8F);

            // token 节省统计（常设探针展示）：标题 + 会话下拉 + 按钮同一行（下拉选会话、按钮刷新/清除），
            // 统计文本占满下一行，只读框可滚动
            _statsBox.Dock = DockStyle.Fill;
            _statsBox.ColumnCount = 2;
            _statsBox.RowCount = 2;
            _statsBox.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _statsBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _statsBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _statsBox.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _statsBox.Margin = new Padding(0);

            _lblStatsTitle.Text = Localization.T("TokenStatsTitle");
            _lblStatsTitle.AutoSize = true;
            _lblStatsTitle.Margin = new Padding(0, 0, 12, 0);
            _lblStatsTitle.Anchor = AnchorStyles.Left;

            _statsButtons.Dock = DockStyle.Fill;
            _statsButtons.FlowDirection = FlowDirection.LeftToRight;
            _statsButtons.WrapContents = false;
            _statsButtons.Margin = new Padding(0);

            _btnRefreshStats.Text = Localization.T("RefreshStats");
            _btnRefreshStats.Radius = 8;
            _btnRefreshStats.Size = new Size(88, 30);
            _btnRefreshStats.Margin = new Padding(0, 2, 8, 0);
            _btnRefreshStats.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnRefreshStats.Click += OnRefreshStats;

            _btnClearStats.Text = Localization.T("ClearStats");
            _btnClearStats.Radius = 8;
            _btnClearStats.Size = new Size(88, 30);
            _btnClearStats.Margin = new Padding(0, 2, 0, 0);
            _btnClearStats.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnClearStats.Click += OnClearStats;
            _statsButtons.Controls.Add(_btnRefreshStats);
            _statsButtons.Controls.Add(_btnClearStats);

            // 会话下拉与按钮排同一行：固定宽（FlowLayoutPanel 里 Dock=Fill 会缩成 0），标题长了靠下拉自己的截断
            _cboStatsSession.Width = 220;
            _cboStatsSession.Height = 30;
            _cboStatsSession.Radius = 8;
            _cboStatsSession.Margin = new Padding(8, 2, 0, 0);
            _cboStatsSession.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _cboStatsSession.SelectedValueChanged += OnStatsSessionChanged;
            _statsButtons.Controls.Add(_cboStatsSession);

            _txtTokenStats.Dock = DockStyle.Fill;
            _txtTokenStats.Multiline = true;
            _txtTokenStats.ReadOnly = true;
            _txtTokenStats.BorderWidth = 1;
            _txtTokenStats.Radius = 8;
            _txtTokenStats.Font = new Font("Consolas", 9F);
            _txtTokenStats.BackColor = UiStyle.Surface;
            _txtTokenStats.Text = "";
            _txtTokenStats.Margin = new Padding(0);

            _statsBox.Controls.Add(_lblStatsTitle, 0, 0);
            _statsBox.Controls.Add(_statsButtons, 1, 0);
            _statsBox.Controls.Add(_txtTokenStats, 0, 1);
            _statsBox.SetColumnSpan(_txtTokenStats, 2);

            _tools.Controls.Add(_lblWebFetch, 0, 0);
            _tools.Controls.Add(_cboWebFetch, 1, 0);
            _tools.Controls.Add(_lblWebFetchHint, 1, 1);
            _tools.Controls.Add(_lblToolsNote, 1, 2);
            _tools.Controls.Add(_lblReadFileBoost, 0, 3);
            _tools.Controls.Add(_readFileBoostFlow, 1, 3);
            _tools.Controls.Add(_lblReadFileBoostHint, 1, 4);
            _tools.Controls.Add(_lblToolOutputCompress, 0, 5);
            _tools.Controls.Add(_toolOutputCompressFlow, 1, 5);
            _tools.Controls.Add(_lblToolOutputCompressHint, 1, 6);
            _tools.Controls.Add(_statsBox, 1, 7);
            _pageTools.Controls.Add(_tools);

            // 模型
            _models.Dock = DockStyle.Fill;
            _models.ColumnCount = 3;
            _models.RowCount = 8;
            _models.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            _models.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _models.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _models.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _models.Padding = new Padding(8, 10, 8, 4);

            ConfigureLabel(_lblProvider, Localization.T("Provider"));
            ConfigureLabel(_lblName, Localization.T("Name"));
            ConfigureLabel(_lblUrl, Localization.T("SettingsBaseUrl"));
            ConfigureLabel(_lblKey, Localization.T("SettingsKey"));
            ConfigureLabel(_lblModels, Localization.T("SettingsModel"));

            _cboProvider.Dock = DockStyle.Fill;
            _cboProvider.Radius = 8;
            _cboProvider.Margin = new Padding(0, 4, 8, 4);
            _cboProvider.SelectedValueChanged += OnProviderChanged;

            _providerButtons.Dock = DockStyle.Fill;
            _providerButtons.FlowDirection = FlowDirection.LeftToRight;
            _providerButtons.WrapContents = false;
            _providerButtons.AutoSize = true;
            _providerButtons.Margin = new Padding(0, 4, 0, 4);

            _btnAddProvider.Text = Localization.T("Add");
            _btnAddProvider.Radius = 8;
            _btnAddProvider.Size = new Size(72, 30);
            _btnAddProvider.Margin = new Padding(0, 0, 6, 0);
            _btnAddProvider.IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Text);
            _btnAddProvider.Click += OnAddProvider;

            _btnRemoveProvider.Text = Localization.T("Remove");
            _btnRemoveProvider.Radius = 8;
            _btnRemoveProvider.Size = new Size(72, 30);
            _btnRemoveProvider.Margin = new Padding(0);
            _btnRemoveProvider.Click += OnRemoveProvider;

            _providerButtons.Controls.Add(_btnAddProvider);
            _providerButtons.Controls.Add(_btnRemoveProvider);

            _txtName.Dock = DockStyle.Fill;
            _txtName.Radius = 8;
            _txtName.Margin = new Padding(0, 4, 8, 4);
            _txtUrl.Dock = DockStyle.Fill;
            _txtUrl.Radius = 8;
            _txtUrl.Margin = new Padding(0, 4, 8, 4);
            _txtKey.Dock = DockStyle.Fill;
            _txtKey.Radius = 8;
            _txtKey.UseSystemPasswordChar = true;
            _txtKey.Margin = new Padding(0, 4, 8, 4);

            _btnShowKey.Text = Localization.T("ShowKey");
            _btnShowKey.Ghost = true;
            _btnShowKey.Radius = 8;
            _btnShowKey.Size = new Size(84, 30);
            _btnShowKey.IconSvg = UiIcons.Of(UiIcons.Eye, UiStyle.Text);
            _btnShowKey.Margin = new Padding(0, 4, 0, 4);
            _btnShowKey.MouseDown += OnShowKeyMouseDown;
            _btnShowKey.MouseUp += OnShowKeyEnd;
            _btnShowKey.MouseLeave += OnShowKeyEnd;

            _lblHint.AutoSize = false;
            _lblHint.Dock = DockStyle.Fill;
            _lblHint.Font = new Font("Segoe UI", 8.5F);
            _lblHint.ForeColor = UiStyle.Muted;
            _lblHint.TextAlign = ContentAlignment.MiddleLeft;
            _lblHint.Margin = new Padding(0);

            _providerActions.Dock = DockStyle.Fill;
            _providerActions.FlowDirection = FlowDirection.LeftToRight;
            _providerActions.WrapContents = false;
            _providerActions.AutoSize = true;
            _providerActions.Margin = new Padding(0, 3, 0, 3);

            _btnFetch.Text = Localization.T("FetchModels");
            _btnFetch.Radius = 8;
            _btnFetch.Size = new Size(100, 30);
            _btnFetch.IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Text);
            _btnFetch.Margin = new Padding(0, 0, 6, 0);
            _btnFetch.Click += OnFetchModels;

            _btnTest.Text = Localization.T("SettingsTest");
            _btnTest.Radius = 8;
            _btnTest.Size = new Size(100, 30);
            _btnTest.Margin = new Padding(0);
            _btnTest.Click += OnTestProvider;

            // 「禁用原生Shell」只对内置通道（OpenCode）有意义：非内置行整组隐藏
            _lblNativeShell.AutoSize = true;
            _lblNativeShell.Text = Localization.T("DisableNativeShell");
            _lblNativeShell.Font = new Font("Segoe UI", 8.5F);
            _lblNativeShell.ForeColor = UiStyle.Muted;
            _lblNativeShell.Margin = new Padding(12, 10, 4, 0);
            _switchDisableNativeShell.Width = 44;
            _switchDisableNativeShell.Height = 22;
            _switchDisableNativeShell.Margin = new Padding(0, 9, 8, 0);
            _tips.SetToolTip(_switchDisableNativeShell, Localization.T("DisableNativeShellHint"));

            _providerActions.Controls.Add(_btnFetch);
            _providerActions.Controls.Add(_btnTest);
            _providerActions.Controls.Add(_lblNativeShell);
            _providerActions.Controls.Add(_switchDisableNativeShell);
            // OpenCode 内置通道的端点配置入口（只对 kind=opencode 的内置行显示，与小窗同一实现）
            _btnConfigureOpenCode.Text = Localization.T("Configure");
            _btnConfigureOpenCode.Radius = 8;
            _btnConfigureOpenCode.Size = new Size(72, 30);
            _btnConfigureOpenCode.Margin = new Padding(0, 0, 0, 0);
            _btnConfigureOpenCode.Click += OnConfigureOpenCode;
            _providerActions.Controls.Add(_btnConfigureOpenCode);

            _lblStatus.AutoSize = true;
            _lblStatus.Font = new Font("Segoe UI", 8.5F);
            _lblStatus.ForeColor = UiStyle.Muted;
            _lblStatus.Margin = new Padding(12, 10, 0, 0);

            _txtModelId.Width = 300;
            _txtModelId.Height = 30;
            _txtModelId.Radius = 8;
            _txtModelId.PlaceholderText = Localization.T("ModelSearchHint");
            _txtModelId.Margin = new Padding(0, 4, 8, 4);
            _txtModelId.KeyDown += OnModelKeyDown;
            _txtModelId.TextChanged += OnModelSearchChanged;

            _btnAddModel.Text = Localization.T("Add");
            _btnAddModel.Radius = 8;
            _btnAddModel.Size = new Size(72, 30);
            _btnAddModel.Margin = new Padding(0, 0, 6, 0);
            _btnAddModel.Click += OnAddModel;

            _btnClearModels.Text = Localization.T("ClearModels");
            _btnClearModels.Radius = 8;
            _btnClearModels.Size = new Size(96, 30);
            _btnClearModels.Margin = new Padding(0);
            _btnClearModels.Click += OnClearModels;

            _modelAdd.Dock = DockStyle.Fill;
            _modelAdd.FlowDirection = FlowDirection.LeftToRight;
            _modelAdd.WrapContents = false;
            _modelAdd.Margin = new Padding(0, 4, 8, 4);
            _modelAdd.Controls.Add(_txtModelId);
            _modelAdd.Controls.Add(_btnAddModel);
            _modelAdd.Controls.Add(_btnClearModels);

            _btnRemoveModel.Text = Localization.T("RemoveSelected");
            _btnRemoveModel.Radius = 8;
            _btnRemoveModel.Size = new Size(100, 30);
            _btnRemoveModel.Margin = new Padding(0);
            _btnRemoveModel.Click += OnRemoveModel;

            _btnModelProps.Text = Localization.T("Properties");
            _btnModelProps.Radius = 8;
            _btnModelProps.Size = new Size(72, 30);
            _btnModelProps.Margin = new Padding(0, 0, 6, 0);
            _btnModelProps.Click += OnModelProps;

            _modelActions.Dock = DockStyle.Fill;
            _modelActions.FlowDirection = FlowDirection.LeftToRight;
            _modelActions.WrapContents = false;
            _modelActions.AutoSize = true;
            _modelActions.Margin = new Padding(0, 4, 0, 4);
            _modelActions.Controls.Add(_btnModelProps);
            _modelActions.Controls.Add(_btnRemoveModel);

            _lstModels.Dock = DockStyle.Fill;
            _lstModels.BorderStyle = BorderStyle.FixedSingle;
            _lstModels.IntegralHeight = false;
            _lstModels.Font = new Font("Segoe UI", 9F);
            _lstModels.BackColor = UiStyle.Surface;
            _lstModels.ForeColor = UiStyle.Text;
            _lstModels.Margin = new Padding(0, 2, 0, 0);
            // 只有点在勾选框本身才切换启用状态；点行文字只选中
            _lstModels.CheckOnClick = false;
            _lstModels.ItemCheck += OnModelChecked;
            _lstModels.SelectedIndexChanged += OnModelSelected;
            _lstModels.DoubleClick += OnModelProps;

            _models.Controls.Add(_lblProvider, 0, 0);
            _models.Controls.Add(_cboProvider, 1, 0);
            _models.Controls.Add(_providerButtons, 2, 0);
            _models.Controls.Add(_lblName, 0, 1);
            _models.Controls.Add(_txtName, 1, 1);
            _models.SetColumnSpan(_txtName, 2);
            _models.Controls.Add(_lblUrl, 0, 2);
            _models.Controls.Add(_txtUrl, 1, 2);
            _models.SetColumnSpan(_txtUrl, 2);
            _models.Controls.Add(_lblKey, 0, 3);
            _models.Controls.Add(_txtKey, 1, 3);
            _models.Controls.Add(_btnShowKey, 2, 3);
            _models.Controls.Add(_lblHint, 0, 4);
            _models.SetColumnSpan(_lblHint, 3);
            _models.Controls.Add(_providerActions, 0, 5);
            _models.SetColumnSpan(_providerActions, 2);
            _models.Controls.Add(_lblStatus, 2, 5);
            _models.Controls.Add(_lblModels, 0, 6);
            _models.Controls.Add(_modelAdd, 1, 6);
            _models.Controls.Add(_modelActions, 2, 6);
            _models.Controls.Add(_lstModels, 0, 7);
            _models.SetColumnSpan(_lstModels, 3);
            _pageModels.Controls.Add(_models);

            // 技能：全局 / 项目两套目录、同一套界面管理
            _skills.Dock = DockStyle.Fill;
            _skills.ColumnCount = 1;
            _skills.RowCount = 4;
            _skills.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _skills.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _skills.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _skills.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _skills.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _skills.Padding = new Padding(8, 12, 8, 8);

            _skillHeader.Dock = DockStyle.Fill;
            _skillHeader.ColumnCount = 3;
            _skillHeader.RowCount = 1;
            _skillHeader.Margin = new Padding(0);
            _skillHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132F));
            _skillHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260F));
            _skillHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            // 高度是物理像素（AntdUI 自绘），Dock=Fill 会被挤成行高减上下边距、又因最小高度顶到下方表格上：
            // 左右锚定保持整行宽，高度与表头行高交给 SettingsForm.FitSkillScope 按 PSize 校正
            _selSkillScope.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _selSkillScope.Radius = 8;
            _selSkillScope.Margin = new Padding(0, 6, 8, 6);
            _selSkillScope.Items.Add(new AntdUI.SelectItem(Localization.T("ScopeGlobal")) { Tag = "global" });
            _selSkillScope.Items.Add(new AntdUI.SelectItem(Localization.T("ScopeProject")) { Tag = "project" });
            _selSkillScope.SelectedValueChanged += OnSkillScopeChanged;

            // ComboBox 高度不随 Dock 拉伸：左右锚定才会在 44px 行里垂直居中（Dock=Fill 会顶到上边）
            _cboSkillWorkspace.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _cboSkillWorkspace.DropDownStyle = ComboBoxStyle.DropDown;
            _cboSkillWorkspace.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            _cboSkillWorkspace.AutoCompleteSource = AutoCompleteSource.ListItems;
            _cboSkillWorkspace.Font = new Font("Segoe UI", 9F);
            _cboSkillWorkspace.BackColor = UiStyle.Surface;
            _cboSkillWorkspace.ForeColor = UiStyle.Text;
            _cboSkillWorkspace.Margin = new Padding(0, 6, 8, 6);
            _cboSkillWorkspace.TextChanged += OnSkillWorkspaceChanged;
            _cboSkillWorkspace.Leave += OnSkillWorkspaceLeave;

            _lblSkillsPath.Dock = DockStyle.Fill;
            _lblSkillsPath.Font = new Font("Segoe UI", 9F);
            _lblSkillsPath.ForeColor = UiStyle.Muted;
            _lblSkillsPath.PrefixSvg = UiIcons.Of(UiIcons.Folder, UiStyle.Muted);
            _lblSkillsPath.IconGap = 6;
            _lblSkillsPath.TextAlign = ContentAlignment.MiddleLeft;
            _lblSkillsPath.AutoEllipsis = true;
            _lblSkillsPath.Margin = new Padding(0);

            _tblSkills.Dock = DockStyle.Fill;
            _tblSkills.Bordered = false;
            _tblSkills.VisibleHeader = true;
            _tblSkills.RowHeight = 40;
            _tblSkills.MultipleRows = true;
            _tblSkills.SelectIndexChanged += OnSkillSelectionChanged;
            _tblSkills.EmptyText = Localization.T("SkillsEmptyProject");
            _tblSkills.Margin = new Padding(0, 4, 0, 4);
            // 列宽跟内容、表宽跟窗体：Fill 按各列内容宽度等比撑满表格，内容总宽超过表宽时才出横向滚动条。
            // 长文本列要同时给 MaxWidth：Ellipsis 只负责截断显示，不封顶 Fill 量出来的内容宽
            //（实测技能描述能把单列撑到 2987px，整表就出横向滚动条了）。
            _tblSkills.AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;
            _colSkillOn.MinWidth = "90";
            _colSkillName.MinWidth = "180";
            _colSkillName.MaxWidth = "320";
            _colSkillFrom.MinWidth = "90";
            _colSkillFrom.MaxWidth = "160";
            _colSkillDesc.MinWidth = "360";
            _colSkillDesc.MaxWidth = "420";
            _colSkillDesc.Ellipsis = true;
            _tblSkills.Columns.Add(_colSkillOn);
            _tblSkills.Columns.Add(_colSkillName);
            _tblSkills.Columns.Add(_colSkillFrom);
            _tblSkills.Columns.Add(_colSkillDesc);

            _lblSkillsHint.Dock = DockStyle.Fill;
            _lblSkillsHint.Font = new Font("Segoe UI", 8.5F);
            _lblSkillsHint.ForeColor = UiStyle.Muted;
            _lblSkillsHint.AutoEllipsis = true;
            _lblSkillsHint.Margin = new Padding(0, 4, 0, 0);
            _lblSkillsHint.Text = Localization.T("SkillsHint");

            _skillActions.Dock = DockStyle.Fill;
            _skillActions.FlowDirection = FlowDirection.LeftToRight;
            _skillActions.WrapContents = false;
            _skillActions.Margin = new Padding(0);

            _btnSkillToggle.Text = Localization.T("SkillToggle");
            _btnSkillToggle.Type = AntdUI.TTypeMini.Primary;
            _btnSkillToggle.Radius = 8;
            _btnSkillToggle.Size = new Size(112, 30);
            _btnSkillToggle.Margin = new Padding(0, 2, 8, 0);
            _btnSkillToggle.Click += OnSkillToggle;

            _btnSkillInstall.Text = Localization.T("Install");
            _btnSkillInstall.Radius = 8;
            _btnSkillInstall.Size = new Size(88, 30);
            _btnSkillInstall.Margin = new Padding(0, 2, 8, 0);
            _btnSkillInstall.Click += OnSkillInstall;

            _btnSkillUninstall.Text = Localization.T("Uninstall");
            _btnSkillUninstall.Radius = 8;
            _btnSkillUninstall.Size = new Size(88, 30);
            _btnSkillUninstall.Margin = new Padding(0, 2, 0, 0);
            _btnSkillUninstall.Click += OnSkillUninstall;

            _skillActions.Controls.Add(_btnSkillToggle);
            _skillActions.Controls.Add(_btnSkillInstall);
            _skillActions.Controls.Add(_btnSkillUninstall);

            _skillHeader.Controls.Add(_selSkillScope, 0, 0);
            _skillHeader.Controls.Add(_cboSkillWorkspace, 1, 0);
            _skillHeader.Controls.Add(_lblSkillsPath, 2, 0);
            _skills.Controls.Add(_skillHeader, 0, 0);
            _skills.Controls.Add(_tblSkills, 0, 1);
            _skills.Controls.Add(_skillActions, 0, 2);
            _skills.Controls.Add(_lblSkillsHint, 0, 3);
            _pageSkills.Controls.Add(_skills);

            // 协作：发起方分解任务、起同工作区的平级会话，并把监测汇报插进它的队列
            _collab.Dock = DockStyle.Fill;
            _collab.ColumnCount = 2;
            _collab.RowCount = 8;
            _collab.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            _collab.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _collab.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _collab.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _collab.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            // 协作会话说明（多行折行）固定行高：AutoSize 行配 AntdUI.Label 只按单行测高，长文案会被裁没
            _collab.RowStyles.Add(new RowStyle(SizeType.Absolute, 96F));
            _collab.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _collab.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _collab.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _collab.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _collab.Padding = new Padding(8, 16, 8, 8);

            ConfigureLabel(_lblEnableCollab, Localization.T("EnableCollab"));
            ConfigureLabel(_lblCollabPoll, Localization.T("CollabPoll"));
            ConfigureLabel(_lblCollabReuse, Localization.T("CollabReuse"));
            ConfigureLabel(_lblEnableOpenCodeTask, Localization.T("EnableOpenCodeTask"));
            ConfigureLabel(_lblEnableDshTask, Localization.T("EnableDshTask"));

            _enableCollabFlow.Dock = DockStyle.Fill;
            _enableCollabFlow.FlowDirection = FlowDirection.LeftToRight;
            _enableCollabFlow.WrapContents = false;
            _enableCollabFlow.Margin = new Padding(0);

            _switchEnableCollab.Width = 44;
            _switchEnableCollab.Height = 22;
            _switchEnableCollab.Margin = new Padding(0, 9, 8, 0);

            _lblEnableCollabHint.AutoSize = true;
            _lblEnableCollabHint.Text = Localization.T("EnableCollabHint");
            _lblEnableCollabHint.Font = new Font("Segoe UI", 8.5F);
            _lblEnableCollabHint.ForeColor = UiStyle.Muted;
            _lblEnableCollabHint.Margin = new Padding(0, 11, 0, 0);

            _enableCollabFlow.Controls.Add(_switchEnableCollab);
            _enableCollabFlow.Controls.Add(_lblEnableCollabHint);

            ConfigureSwitchRow(_enableOpenCodeTaskFlow, _switchEnableOpenCodeTask, _lblEnableOpenCodeTaskHint,
                Localization.T("EnableOpenCodeTaskHint"));
            ConfigureSwitchRow(_enableDshTaskFlow, _switchEnableDshTask, _lblEnableDshTaskHint,
                Localization.T("EnableDshTaskHint"));
            ConfigureChannelButton(_enableOpenCodeTaskFlow, _btnConfigureOpenCodeTask, OnConfigureOpenCode);
            ConfigureChannelButton(_enableDshTaskFlow, _btnConfigureDshTask, OnConfigureAcpAgents);

            _cboCollabPoll.Dock = DockStyle.Fill;
            _cboCollabPoll.Radius = 8;
            _cboCollabPoll.Margin = new Padding(0, 6, 240, 6);
            _cboCollabPoll.Items.Add(new AntdUI.SelectItem(string.Format(Localization.T("IntervalSeconds"), 10)) { Tag = 10 });
            _cboCollabPoll.Items.Add(new AntdUI.SelectItem(string.Format(Localization.T("IntervalSeconds"), 30)) { Tag = 30 });
            _cboCollabPoll.Items.Add(new AntdUI.SelectItem(string.Format(Localization.T("IntervalMinutes"), 1)) { Tag = 60 });
            _cboCollabPoll.Items.Add(new AntdUI.SelectItem(string.Format(Localization.T("IntervalMinutes"), 2)) { Tag = 120 });
            _cboCollabPoll.Items.Add(new AntdUI.SelectItem(string.Format(Localization.T("IntervalMinutes"), 5)) { Tag = 300 });

            _collabReuseFlow.Dock = DockStyle.Fill;
            _collabReuseFlow.FlowDirection = FlowDirection.LeftToRight;
            _collabReuseFlow.WrapContents = false;
            _collabReuseFlow.Margin = new Padding(0);

            _switchCollabReuse.Width = 44;
            _switchCollabReuse.Height = 22;
            _switchCollabReuse.Checked = true;
            _switchCollabReuse.Margin = new Padding(0, 9, 8, 0);

            _lblCollabReuseHint.AutoSize = true;
            _lblCollabReuseHint.Text = Localization.T("CollabReuseHint");
            _lblCollabReuseHint.Font = new Font("Segoe UI", 8.5F);
            _lblCollabReuseHint.ForeColor = UiStyle.Muted;
            _lblCollabReuseHint.Margin = new Padding(0, 11, 0, 0);

            _collabReuseFlow.Controls.Add(_switchCollabReuse);
            _collabReuseFlow.Controls.Add(_lblCollabReuseHint);

            _lblCollabNote.AutoSize = false;
            _lblCollabNote.TextMultiLine = true;
            _lblCollabNote.Dock = DockStyle.Fill;
            _lblCollabNote.Text = Localization.T("CollabNote");
            _lblCollabNote.Font = new Font("Segoe UI", 8.5F);
            _lblCollabNote.ForeColor = UiStyle.Muted;
            _lblCollabNote.TextAlign = ContentAlignment.TopLeft;
            _lblCollabNote.Margin = new Padding(0, 6, 0, 0);

            _lblCollabTaskNote.AutoSize = false;
            _lblCollabTaskNote.TextMultiLine = true;
            _lblCollabTaskNote.Dock = DockStyle.Fill;
            _lblCollabTaskNote.Text = Localization.T("CollabTaskNote");
            _lblCollabTaskNote.Font = new Font("Segoe UI", 8.5F);
            _lblCollabTaskNote.ForeColor = UiStyle.Muted;
            _lblCollabTaskNote.TextAlign = ContentAlignment.TopLeft;
            _lblCollabTaskNote.Margin = new Padding(0, 6, 0, 0);

            _collab.Controls.Add(_lblEnableCollab, 0, 0);
            _collab.Controls.Add(_enableCollabFlow, 1, 0);
            _collab.Controls.Add(_lblCollabPoll, 0, 1);
            _collab.Controls.Add(_cboCollabPoll, 1, 1);
            _collab.Controls.Add(_lblCollabReuse, 0, 2);
            _collab.Controls.Add(_collabReuseFlow, 1, 2);
            _collab.Controls.Add(_lblCollabNote, 1, 3);
            _collab.Controls.Add(_lblEnableOpenCodeTask, 0, 4);
            _collab.Controls.Add(_enableOpenCodeTaskFlow, 1, 4);
            _collab.Controls.Add(_lblEnableDshTask, 0, 5);
            _collab.Controls.Add(_enableDshTaskFlow, 1, 5);
            _collab.Controls.Add(_lblCollabTaskNote, 1, 6);
            _pageCollab.Controls.Add(_collab);

            _tabs.Pages.Add(_pageGeneral);
            _tabs.Pages.Add(_pageSecurity);
            _tabs.Pages.Add(_pageIterate);
            _tabs.Pages.Add(_pageTools);
            _tabs.Pages.Add(_pageModels);
            _tabs.Pages.Add(_pageSkills);
            _tabs.Pages.Add(_pagePlugins);
            _tabs.Pages.Add(_pageHooks);
            _tabs.Pages.Add(_pageMcp);
            _tabs.Pages.Add(_pageCollab);
            _tabs.Pages.Add(_pageLedger);
            _tabs.SelectedIndexChanged += OnSelectedTabChanged;
            InitPluginsPage(_pagePlugins);
            InitExtensionPage(_pageHooks, OpenLoop.Core.Store.HarnessObjects.Hook);
            InitExtensionPage(_pageMcp, OpenLoop.Core.Store.HarnessObjects.Mcp);
            InitLedgerPage(_pageLedger);

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnSave.Text = Localization.T("SettingsSave");
            _btnSave.Type = AntdUI.TTypeMini.Primary;
            _btnSave.Radius = 8;
            _btnSave.Size = new Size(92, 34);
            _btnSave.Margin = new Padding(8, 6, 0, 6);
            _btnSave.Click += OnSave;

            _btnCancel.Text = Localization.T("SettingsCancel");
            _btnCancel.Radius = 8;
            _btnCancel.Size = new Size(84, 34);
            _btnCancel.Margin = new Padding(8, 6, 0, 6);
            _btnCancel.Click += OnCancel;

            //「让 AI 帮我配置」：关了设置页，把当前页交给 Loop 会话逐项问、逐项改
            _btnAiConfig.Text = Localization.T("AiConfig");
            _btnAiConfig.Radius = 8;
            _btnAiConfig.Size = new Size(148, 34);
            _btnAiConfig.Margin = new Padding(0, 6, 8, 6);
            _btnAiConfig.Click += OnAiConfig;

            //「改进此页」：对设置窗当前 Tab 页起改进 Loop 会话（输入框预填界面层次信息）；放在底栏最左，缩进对齐内容区 label 列
            _btnImprove.Ghost = true;
            _btnImprove.Radius = 8;
            _btnImprove.Size = new Size(34, 34);
            _btnImprove.Margin = new Padding(8, 4, 0, 4);
            _btnImprove.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Muted);
            _btnImprove.Click += OnImprovePage;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            _buttons.Controls.Add(_btnSave);
            _buttons.Controls.Add(_btnCancel);
            _buttons.Controls.Add(_btnAiConfig);

            _footer.Controls.Add(_btnImprove, 0, 0);
            _footer.Controls.Add(_buttons, 1, 0);
            _root.Controls.Add(_tabs, 0, 0);
            _root.Controls.Add(_footer, 0, 1);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(780, 600);
            MinimumSize = new Size(740, 560);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("SettingsTitle");
            Controls.Add(_root);

            UiStyle.ApplyCheckList(_lstModels);

            ResumeLayout(false);
        }

        private static void ConfigureLabel(AntdUI.Label label, string text)
        {
            label.Dock = DockStyle.Fill;
            label.Text = text;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.ForeColor = UiStyle.Text;
            label.Margin = new Padding(0);
        }

        /// <summary>开关 + 行内说明：与协作页「启用协作」同一行样式。</summary>
        private static void ConfigureSwitchRow(FlowLayoutPanel flow, AntdUI.Switch toggle, AntdUI.Label hint, string text)
        {
            flow.Dock = DockStyle.Fill;
            flow.FlowDirection = FlowDirection.LeftToRight;
            flow.WrapContents = false;
            flow.Margin = new Padding(0);

            toggle.Width = 44;
            toggle.Height = 22;
            toggle.Margin = new Padding(0, 9, 8, 0);

            hint.AutoSize = true;
            hint.Text = text;
            hint.Font = new Font("Segoe UI", 8.5F);
            hint.ForeColor = UiStyle.Muted;
            hint.Margin = new Padding(0, 11, 0, 0);

            flow.Controls.Add(toggle);
            flow.Controls.Add(hint);
        }

        /// <summary>开关行末尾的「配置」按钮：打开该通道配置小窗（协作页两个任务开关用）。</summary>
        private static void ConfigureChannelButton(FlowLayoutPanel flow, AntdUI.Button button, EventHandler onClick)
        {
            button.Text = Localization.T("Configure");
            button.Ghost = true;
            button.Radius = 8;
            button.Size = new Size(72, 30);
            button.Margin = new Padding(8, 5, 0, 0);
            button.Click += onClick;
            flow.Controls.Add(button);
        }

        /// <summary>说明文字：折行（AutoSize 的单行标签会把长文案撑出行宽、被裁掉半边）。</summary>
        private static void ConfigureHint(AntdUI.Label label, string text, float size = 8.5F)
        {
            label.AutoSize = false;
            label.TextMultiLine = true;
            label.Dock = DockStyle.Fill;
            label.Text = text;
            label.TextAlign = ContentAlignment.TopLeft;
            label.Font = new Font("Segoe UI", size);
            label.ForeColor = UiStyle.Muted;
            label.Margin = new Padding(0, 2, 0, 0);
        }
    }
}
