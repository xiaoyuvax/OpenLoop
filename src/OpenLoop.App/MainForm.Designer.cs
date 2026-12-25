namespace OpenLoop.App
{
    partial class MainForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private TableLayoutPanel _topBar;
        private AntdUI.Button _btnMenu;
        private FlowLayoutPanel _titleFlow;
        private AntdUI.Label _lblTitle;
        private AntdUI.Label _lblSub;
        private FlowLayoutPanel _rightFlow;
        private AntdUI.Button _btnSettings;
        private AntdUI.Button _btnNotifications;
        private AntdUI.Button _btnImprove;
        private SunkenSeparator _sepWindowControls;
        private AntdUI.Button _btnMin;
        private AntdUI.Button _btnMax;
        private AntdUI.Button _btnClose;
        private ToolTip _tips;
        private Panel _line;
        private TabStrip _tabs;
        private AntdUI.TabPage _overviewPage;
        private SessionOverview _overview;
        private SidebarExplorer _sidebarExplorer;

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
            _topBar = new TableLayoutPanel();
            _btnMenu = new AntdUI.Button();
            _titleFlow = new FlowLayoutPanel();
            _lblTitle = new AntdUI.Label();
            _lblSub = new AntdUI.Label();
            _rightFlow = new FlowLayoutPanel();
            _btnSettings = new AntdUI.Button();
        _btnNotifications = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();
            _sepWindowControls = new SunkenSeparator();
            _btnMin = new AntdUI.Button();
            _btnMax = new AntdUI.Button();
            _btnClose = new AntdUI.Button();
            _line = new Panel();
            _tabs = new TabStrip();
            _overviewPage = new AntdUI.TabPage();
            _overview = new SessionOverview();
            _sidebarExplorer = new SidebarExplorer();

            SuspendLayout();

            // root
            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 2;
            _root.RowCount = 3;
            // 列 0 = 侧栏视图的工作区/会话浏览器（仅侧栏视图显示，宽度置 0 即收起）；列 1 = 页签内容
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 1F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.BackColor = UiStyle.Page;

            // top bar
            _topBar.Dock = DockStyle.Fill;
            _topBar.ColumnCount = 3;
            _topBar.RowCount = 1;
            // 列0 菜单 · 列1 标题 · 列2 右侧功能/窗口按钮（「改进此页」在右侧，位于分隔线与设置之间）
            _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46F));
            _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _topBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _topBar.BackColor = UiStyle.Surface;
            _topBar.Padding = new Padding(10, 0, 10, 0);

            _btnMenu.Name = "btnMenu";
            _btnMenu.Width = 38;
            _btnMenu.Height = 34;
            _btnMenu.Dock = DockStyle.Fill;
            _btnMenu.Margin = new Padding(0, 10, 6, 10);
            _btnMenu.Ghost = true;
            _btnMenu.Radius = 8;
            _btnMenu.IconSvg = UiIcons.Of(UiIcons.Menu, UiStyle.Text);
            _btnMenu.Click += OnMenuClick;

            _titleFlow.Dock = DockStyle.Fill;
            _titleFlow.FlowDirection = FlowDirection.LeftToRight;
            _titleFlow.WrapContents = false;
            _titleFlow.Margin = new Padding(0);

            _lblTitle.Name = "lblTitle";
            _lblTitle.AutoSize = true;
            _lblTitle.Text = Localization.T("AppTitle");
            _lblTitle.Font = new Font("Segoe UI", 13F, FontStyle.Bold);
            _lblTitle.ForeColor = UiStyle.Text;
            _lblTitle.Margin = new Padding(0, 14, 10, 0);

            _lblSub.Name = "lblSub";
            _lblSub.AutoSize = true;
            _lblSub.Text = Localization.T("AppSubtitle");
            _lblSub.Font = new Font("Segoe UI", 9F);
            _lblSub.ForeColor = UiStyle.Muted;
            _lblSub.Margin = new Padding(0, 18, 0, 0);

            _rightFlow.Dock = DockStyle.Fill;
            _rightFlow.FlowDirection = FlowDirection.RightToLeft;
            _rightFlow.WrapContents = false;
            _rightFlow.AutoSize = true;
            _rightFlow.Margin = new Padding(0);

            _btnSettings.Name = "btnSettings";
            _btnSettings.Width = 38;
            _btnSettings.Height = 34;
            _btnSettings.Ghost = true;
            _btnSettings.Radius = 8;
            _btnSettings.IconSvg = UiIcons.Of(UiIcons.Settings, UiStyle.Text);
            _btnSettings.Margin = new Padding(0, 10, 4, 10);
            _btnSettings.Click += OnSettings;

            _btnNotifications.Name = "btnNotifications";
            _btnNotifications.Width = 38;
            _btnNotifications.Height = 34;
            _btnNotifications.Ghost = true;
            _btnNotifications.Radius = 8;
            _btnNotifications.IconSvg = UiIcons.Of(UiIcons.Bell, UiStyle.Text);
            _btnNotifications.Margin = new Padding(0, 10, 4, 10);
            _btnNotifications.Click += OnNotifications;

            _btnImprove.Name = "btnImprove";
            _btnImprove.Width = 38;
            _btnImprove.Height = 34;
            _btnImprove.Ghost = true;
            _btnImprove.Radius = 8;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Muted);
            _btnImprove.Margin = new Padding(0, 10, 4, 10);
            _btnImprove.Click += OnImprove;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            // 功能按钮（通知/设置）与窗口控制区（最小化/最大化/关闭）之间的 3D 下沉短隔线（竖线）：
            // 左沿背光压暗、右沿比左沿浅，端头渐隐；DipWidth 是线长（DIP），高度按 DPI 换算
            _sepWindowControls.Vertical = true;
            _sepWindowControls.DipWidth = 20;
            _sepWindowControls.Thickness = 2;
            _sepWindowControls.Fade = 6;
            _sepWindowControls.Contrast = 0.4f;
            _sepWindowControls.BackColor = UiStyle.Surface;
            _sepWindowControls.Margin = new Padding(6, 17, 6, 17);

            _btnMin.Name = "btnMin";
            _btnMin.Width = 38;
            _btnMin.Height = 34;
            _btnMin.Ghost = true;
            _btnMin.Radius = 8;
            _btnMin.IconSvg = UiIcons.Of(UiIcons.Minimize, UiStyle.Text);
            _btnMin.Margin = new Padding(2, 10, 2, 10);
            _btnMin.Click += OnMinimize;

            _btnMax.Name = "btnMax";
            _btnMax.Width = 38;
            _btnMax.Height = 34;
            _btnMax.Ghost = true;
            _btnMax.Radius = 8;
            _btnMax.IconSvg = UiIcons.Of(UiIcons.Maximize, UiStyle.Text);
            _btnMax.Margin = new Padding(2, 10, 2, 10);
            _btnMax.Click += OnToggleMaximize;

            _btnClose.Name = "btnClose";
            _btnClose.Width = 38;
            _btnClose.Height = 34;
            _btnClose.Ghost = true;
            _btnClose.Radius = 8;
            _btnClose.IconSvg = UiIcons.Of(UiIcons.Close, UiStyle.Text);
            _btnClose.Margin = new Padding(2, 10, 0, 10);
            _btnClose.Click += OnCloseWindow;

            // 右到左：关闭在最右，其次最大化/最小化/隔线/「改进此页」/设置/通知
            _rightFlow.Controls.Add(_btnClose);
            _rightFlow.Controls.Add(_btnMax);
            _rightFlow.Controls.Add(_btnMin);
            _rightFlow.Controls.Add(_sepWindowControls);
            _rightFlow.Controls.Add(_btnImprove);
            _rightFlow.Controls.Add(_btnSettings);
            _rightFlow.Controls.Add(_btnNotifications);

            _topBar.Controls.Add(_btnMenu, 0, 0);
            _topBar.Controls.Add(_titleFlow, 1, 0);
            _topBar.Controls.Add(_rightFlow, 2, 0);
            _titleFlow.Controls.Add(_lblTitle);
            _titleFlow.Controls.Add(_lblSub);

            // 无标题栏：Banner（及标题文字）拖动整窗
            _topBar.MouseDown += OnBannerMouseDown;
            _titleFlow.MouseDown += OnBannerMouseDown;
            _lblTitle.MouseDown += OnBannerMouseDown;
            _lblSub.MouseDown += OnBannerMouseDown;

            // divider
            _line.Dock = DockStyle.Fill;
            _line.BackColor = UiStyle.Border;
            _line.Margin = new Padding(0);

            // tabs
            _tabs.Name = "tabs";
            _tabs.Dock = DockStyle.Fill;
            _tabs.Type = AntdUI.TabType.Card;
            _tabs.Style = new AntdUI.Tabs.StyleCard { Closable = true };
            _tabs.CloseDisposePage = false;
            _tabs.Margin = new Padding(0);
            _tabs.DragOrder = true;
            _tabs.ClosingPage += OnClosingPage;
            _tabs.MouseUp += OnTabMouseUp;
            _tabs.MouseDown += OnTabTiledDragDown;
            _tabs.MouseUp += OnTabTiledDragUp;
            _tabs.MouseMove += OnTabTiledDragMove;
            _tabs.Draw += OnTabsPaintDropHint;
            _tabs.SelectedIndexChanged += OnSelectedTabChanged;

            _overviewPage.Name = "overviewPage";
            _overviewPage.Text = Localization.T("TabOverview");
            _overviewPage.ReadOnly = true;
            _overviewPage.Dock = DockStyle.Fill;
            _overviewPage.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Muted);

            _overview.Name = "overview";
            _overview.Dock = DockStyle.Fill;
            _overviewPage.Controls.Add(_overview);

            _tabs.Pages.Add(_overviewPage);

            _sidebarExplorer.Name = "sidebarExplorer";
            _sidebarExplorer.Dock = DockStyle.Fill;
            _sidebarExplorer.Visible = false;
            _sidebarExplorer.Margin = new Padding(0);

            _root.Controls.Add(_topBar, 0, 0);
            _root.SetColumnSpan(_topBar, 2);
            _root.Controls.Add(_line, 0, 1);
            _root.SetColumnSpan(_line, 2);
            _root.Controls.Add(_sidebarExplorer, 0, 2);
            _root.Controls.Add(_tabs, 1, 2);

            // form
            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            ClientSize = new Size(1280, 840);
            MinimumSize = new Size(980, 640);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            Text = "OpenLoop";
            Controls.Add(_root);
            Load += OnFormLoad;
            Shown += OnFormShown;
            Resize += OnWindowResize;
            FormClosing += OnFormClosing;

            ResumeLayout(false);
        }
    }
}
