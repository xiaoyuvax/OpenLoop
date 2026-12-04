namespace OpenLoop.App
{
    partial class WorkspaceHarnessForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private AntdUI.Tabs _tabs;
        private AntdUI.TabPage _pageSkills;
        private AntdUI.TabPage _pageRules;
        private AntdUI.TabPage _pageLimits;
        private AntdUI.TabPage _pageGuards;
        private AntdUI.TabPage _pageHooks;
        private AntdUI.TabPage _pageMcp;
        private AntdUI.Label _lblPath;
        private AntdUI.Label _lblStatus;
        private TableLayoutPanel _footer;
        private FlowLayoutPanel _buttons;
        private AntdUI.Button _btnAiConfig;
        private AntdUI.Button _btnClose;
        private AntdUI.Button _btnImprove;
        private ToolTip _tips;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _cts?.Cancel();
                _cts?.Dispose();
                if (components != null) components.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();

            _root = new TableLayoutPanel();
            _tabs = new AntdUI.Tabs();
            _pageSkills = new AntdUI.TabPage();
            _pageRules = new AntdUI.TabPage();
            _pageLimits = new AntdUI.TabPage();
            _pageGuards = new AntdUI.TabPage();
            _pageHooks = new AntdUI.TabPage();
            _pageMcp = new AntdUI.TabPage();
            _lblPath = new AntdUI.Label();
            _lblStatus = new AntdUI.Label();
            _footer = new TableLayoutPanel();
            _buttons = new FlowLayoutPanel();
            _btnAiConfig = new AntdUI.Button();
            _btnClose = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 3;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(12, 8, 12, 6);

            _tabs.Dock = DockStyle.Fill;
            _tabs.Type = AntdUI.TabType.Card;   // 卡片型页签：页头有边框与底色区分，可切换性可见（与设置页、问题账本同一套外观）
            _tabs.Gap = 18;
            _tabs.Font = new Font("Microsoft YaHei UI", 8F);
            _tabs.Margin = new Padding(0);

            _pageSkills.Text = Localization.T("TabSkills");
            _pageSkills.Dock = DockStyle.Fill;
            _pageRules.Text = Localization.T("HarnessTabRules");
            _pageRules.Dock = DockStyle.Fill;
            _pageLimits.Text = Localization.T("HarnessTabLimits");
            _pageLimits.Dock = DockStyle.Fill;
            _pageGuards.Text = Localization.T("HarnessTabGuards");
            _pageGuards.Dock = DockStyle.Fill;
            _pageHooks.Text = Localization.T("HarnessTabHooks");
            _pageHooks.Dock = DockStyle.Fill;
            _pageMcp.Text = Localization.T("HarnessTabMcp");
            _pageMcp.Dock = DockStyle.Fill;

            _lblPath.AutoSize = false;
            _lblPath.Dock = DockStyle.Fill;
            _lblPath.Font = new Font("Microsoft YaHei UI", 8F);
            _lblPath.ForeColor = UiStyle.Muted;
            _lblPath.TextAlign = ContentAlignment.MiddleLeft;
            _lblPath.AutoEllipsis = true;
            _lblPath.Padding = new Padding(2, 0, 0, 0);
            _lblPath.Margin = new Padding(0);

            _lblStatus.AutoSize = false;
            _lblStatus.Dock = DockStyle.Fill;
            _lblStatus.Font = new Font("Microsoft YaHei UI", 8F);
            _lblStatus.ForeColor = UiStyle.Text;
            _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatus.AutoEllipsis = true;
            _lblStatus.Margin = new Padding(0);

            _footer.Dock = DockStyle.Fill;
            _footer.ColumnCount = 2;
            _footer.RowCount = 1;
            _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _footer.Margin = new Padding(0);

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnClose.Text = Localization.T("Close");
            _btnClose.Radius = 8;
            _btnClose.Font = new Font("Microsoft YaHei UI", 8F);
            _btnClose.Size = new Size(88, 34);
            _btnClose.Margin = new Padding(8, 6, 0, 6);
            _btnClose.Click += OnClose;

            //「让Agent辅助我配置」：和设置页同名同义——关了本窗体，把当前页交给 Loop 会话逐项问、逐项改
            _btnAiConfig.Text = Localization.T("AiConfig");
            _btnAiConfig.Radius = 8;
            _btnAiConfig.Font = new Font("Microsoft YaHei UI", 8F);
            _btnAiConfig.Size = new Size(148, 34);
            _btnAiConfig.Margin = new Padding(0, 6, 8, 6);
            _btnAiConfig.Click += OnAiConfig;

            //「改进此页」：对 Harness 配置窗体当前页起改进 Loop 会话（Owner 是 MainForm 时才可用）；
            // 独立放底行最左（与内容区最左 label 同一条左边界），右侧操作簇在第二格右到左排
            _btnImprove.Ghost = true;
            _btnImprove.Radius = 8;
            _btnImprove.Size = new Size(34, 34);
            _btnImprove.Margin = new Padding(2, 4, 0, 4);
            _btnImprove.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Muted);
            _btnImprove.Click += OnImprovePage;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            _buttons.Controls.Add(_btnClose);
            _buttons.Controls.Add(_btnAiConfig);

            _footer.Controls.Add(_btnImprove, 0, 0);
            _footer.Controls.Add(_buttons, 1, 0);

            // 页面必须显式登记到 Tabs.Pages：只 new 出来不 Add，窗体上就一个页签都没有
            _tabs.Pages.Add(_pageSkills);
            _tabs.Pages.Add(_pageRules);
            _tabs.Pages.Add(_pageLimits);
            _tabs.Pages.Add(_pageGuards);
            _tabs.Pages.Add(_pageHooks);
            _tabs.Pages.Add(_pageMcp);

            _root.Controls.Add(_tabs, 0, 0);
            _root.Controls.Add(_lblStatus, 0, 1);
            _root.Controls.Add(_footer, 0, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(860, 600);
            MinimumSize = new Size(780, 520);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("HarnessConfigTitle");
            Controls.Add(_root);

            ResumeLayout(false);
        }
    }
}
