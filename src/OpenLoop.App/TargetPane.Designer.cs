namespace OpenLoop.App
{
    partial class TargetPane
    {
        private System.ComponentModel.IContainer components = null;
        private System.Windows.Forms.TableLayoutPanel _bar;
        private AntdUI.Label _lblTitle;
        private AntdUI.Segmented _segMode;
        private AntdUI.Button _btnBack;
        private AntdUI.Button _btnForward;
        private AntdUI.Button _btnSave;
        private AntdUI.Button _btnUndock;
        private AntdUI.Button _btnClose;
        private System.Windows.Forms.TableLayoutPanel _bannerBar;
        private System.Windows.Forms.Label _banner;
        private AntdUI.Button _btnBannerClose;
        private FastColoredTextBoxNS.FastColoredTextBox _text;
        private AntdUI.Button _btnView;
        private System.Windows.Forms.ToolTip _tips;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (components != null) components.Dispose();
                _treeIcons?.Dispose();
                _treeFolderFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _bar = new System.Windows.Forms.TableLayoutPanel();
            _lblTitle = new AntdUI.Label();
            _segMode = new AntdUI.Segmented();
            _btnSave = new AntdUI.Button();
            _btnView = new AntdUI.Button();
            _btnBack = new AntdUI.Button();
            _btnForward = new AntdUI.Button();
            _btnUndock = new AntdUI.Button();
            _btnClose = new AntdUI.Button();
            _bannerBar = new System.Windows.Forms.TableLayoutPanel();
            _banner = new System.Windows.Forms.Label();
            _btnBannerClose = new AntdUI.Button();
            _text = new FastColoredTextBoxNS.FastColoredTextBox();
            _tips = new System.Windows.Forms.ToolTip(components);
            _bar.SuspendLayout();
            _bannerBar.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)_text).BeginInit();
            SuspendLayout();

            _bar.Name = "targetBar";
            _bar.Dock = System.Windows.Forms.DockStyle.Top;
            _bar.Height = 36;
            _bar.Margin = new System.Windows.Forms.Padding(0);
            _bar.Padding = new System.Windows.Forms.Padding(0);
            _bar.ColumnCount = 8;
            _bar.RowCount = 1;
            // 列 0 = 视图切换按钮（最左、自成一组），列 1 = 标题（占满），列 2-3 = 后退/前进，列 4 起是右侧按钮簇
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bar.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));

            _lblTitle.Name = "targetTitle";
            _lblTitle.Dock = System.Windows.Forms.DockStyle.Fill;
            _lblTitle.AutoSize = false;
            _lblTitle.AutoEllipsis = true;
            _lblTitle.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            _lblTitle.ForeColor = UiStyle.Text;
            _lblTitle.Margin = new System.Windows.Forms.Padding(0);

            _segMode.Name = "targetMode";
            _segMode.Dock = System.Windows.Forms.DockStyle.Fill;
            _segMode.Height = 28;
            _segMode.Margin = new System.Windows.Forms.Padding(4, 0, 4, 0);
            _segMode.Items.Add(new AntdUI.SegmentedItem { Text = Localization.T("TargetTabTemplate") });
            _segMode.Items.Add(new AntdUI.SegmentedItem { Text = Localization.T("TargetTabActual") });
            _segMode.SelectIndex = 0;
            _segMode.SelectIndexChanged += OnModeChanged;

            // 工具栏一律图标化（tooltip 说明），省掉多语种文案；保存按钮同时承载四态状态
            _btnSave.Name = "targetSave";
            _btnSave.Ghost = true;
            _btnSave.Radius = 6;
            _btnSave.IconSvg = UiIcons.Of(UiIcons.Save, UiStyle.Muted);
            _btnSave.Height = 28;
            _btnSave.Width = 28;
            _btnSave.Margin = new System.Windows.Forms.Padding(0);
            _btnSave.Click += OnSave;
            _tips.SetToolTip(_btnSave, Localization.T("TargetTipClean"));

            // md 目标的「Markdown 渲染 / FCTB 源码」切换按钮（图标化，tooltip 说明；非 md 目标隐藏）
            _btnView.Name = "targetView";
            _btnView.Ghost = true;
            _btnView.Radius = 6;
            _btnView.IconSvg = UiIcons.Of(UiIcons.Eye, UiStyle.Text);
            _btnView.Height = 28;
            _btnView.Width = 28;
            // 最左侧自成一组：右边留一个间距与标题分开，不并入右侧按钮簇
            _btnView.Margin = new System.Windows.Forms.Padding(0, 0, 6, 0);
            _btnView.Visible = false;
            _btnView.Click += OnToggleView;
            _tips.SetToolTip(_btnView, Localization.T("TargetTipViewMarkdown"));

            // 后退/前进：浏览历史导航（有未保存改动会先问）；无历史时置灰
            _btnBack.Name = "targetBack";
            _btnBack.Ghost = true;
            _btnBack.Radius = 6;
            _btnBack.IconSvg = UiIcons.Of(UiIcons.PanelOpen, UiStyle.Muted);
            _btnBack.Height = 28;
            _btnBack.Width = 28;
            _btnBack.Margin = new System.Windows.Forms.Padding(0, 0, 2, 0);
            _btnBack.Enabled = false;
            _btnBack.Click += OnBack;
            _tips.SetToolTip(_btnBack, Localization.T("TargetTipBack"));

            _btnForward.Name = "targetForward";
            _btnForward.Ghost = true;
            _btnForward.Radius = 6;
            _btnForward.IconSvg = UiIcons.Of(UiIcons.PanelClose, UiStyle.Muted);
            _btnForward.Height = 28;
            _btnForward.Width = 28;
            _btnForward.Margin = new System.Windows.Forms.Padding(0, 0, 6, 0);
            _btnForward.Enabled = false;
            _btnForward.Click += OnForward;
            _tips.SetToolTip(_btnForward, Localization.T("TargetTipForward"));

            _btnUndock.Name = "targetUndock";
            _btnUndock.Ghost = true;
            _btnUndock.Radius = 6;
            _btnUndock.IconSvg = UiIcons.Of(UiIcons.Undock, UiStyle.Text);
            _btnUndock.Height = 28;
            _btnUndock.Width = 28;
            _btnUndock.Margin = new System.Windows.Forms.Padding(4, 0, 0, 0);
            _btnUndock.Click += OnUndock;
            _tips.SetToolTip(_btnUndock, Localization.T("TargetTipUndock"));

            _btnClose.Name = "targetClose";
            _btnClose.Ghost = true;
            _btnClose.Radius = 6;
            _btnClose.IconSvg = UiIcons.Of(UiIcons.Close, UiStyle.Text);
            _btnClose.Height = 28;
            _btnClose.Width = 28;
            _btnClose.Margin = new System.Windows.Forms.Padding(4, 0, 0, 0);
            _btnClose.Click += OnClose;
            _tips.SetToolTip(_btnClose, Localization.T("TargetTipClose"));

            _bannerBar.Name = "targetBannerBar";
            _bannerBar.Dock = System.Windows.Forms.DockStyle.Top;
            _bannerBar.BackColor = UiStyle.AutoInsertBack;
            _bannerBar.Margin = new System.Windows.Forms.Padding(0);
            _bannerBar.Padding = new System.Windows.Forms.Padding(0);
            _bannerBar.ColumnCount = 2;
            _bannerBar.RowCount = 1;
            _bannerBar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            _bannerBar.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            _bannerBar.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
            _bannerBar.Visible = false;

            _banner.Name = "targetBanner";
            _banner.Dock = System.Windows.Forms.DockStyle.Fill;
            _banner.AutoSize = false;
            _banner.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
            _banner.Padding = new System.Windows.Forms.Padding(10, 6, 4, 6);
            _banner.Margin = new System.Windows.Forms.Padding(0);
            _banner.Font = new System.Drawing.Font("Microsoft YaHei UI", 8F);
            _banner.BackColor = UiStyle.AutoInsertBack;
            _banner.ForeColor = UiStyle.Text;

            // 提示条右侧的关闭按钮：提示只是说明，用户看过就该能收掉（下次打开目标面板再出现）
            _btnBannerClose.Name = "targetBannerClose";
            _btnBannerClose.Ghost = true;
            _btnBannerClose.Radius = 6;
            _btnBannerClose.IconSvg = UiIcons.Of(UiIcons.Close, UiStyle.Muted);
            _btnBannerClose.Height = 22;
            _btnBannerClose.Width = 22;
            _btnBannerClose.Anchor = System.Windows.Forms.AnchorStyles.None;   // 行高随折行变化：垂直居中，不贴顶
            _btnBannerClose.Margin = new System.Windows.Forms.Padding(0, 2, 6, 2);
            _btnBannerClose.Click += OnBannerClose;
            _tips.SetToolTip(_btnBannerClose, Localization.T("TargetBannerCloseTip"));

            _text.Name = "targetText";
            _text.Dock = System.Windows.Forms.DockStyle.Fill;
            _text.ReadOnly = true;
            // 面板不抢焦点（用户还在聊天输入框），但失焦时也要绘制选区：
            // FCTB 画选区的条件是 Focused || !HideSelection，默认 HideSelection=true 会让编辑后的高亮不可见。
            _text.HideSelection = false;
            _text.ShowLineNumbers = false;
            _text.WordWrap = true;
            _text.BorderStyle = System.Windows.Forms.BorderStyle.None;
            _text.BackColor = UiStyle.Surface;
            _text.ForeColor = UiStyle.Text;
            _text.AllowProportionalFont = true; // 目标正文用比例字体（FCTB 2.19.2 起必须显式开启，否则 SetFont 抛异常、整个会话页构造失败）
            _text.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);
            // 内边距与左侧边条按 DPI 在构造函数里设（设计器的固定像素在高 DPI 下等于贴边）
            // FCTB 是可编辑的唯一缓冲；Bind 时按目标扩展名重设语言（md 默认 Markdown，
            // 用户可点工具栏按钮切到 MarkdownTextBox 渲染视图看排版）。
            _text.Language = FastColoredTextBoxNS.Text.Language.Markdown;
            _text.HighlightingRangeType = FastColoredTextBoxNS.HighlightingRangeType.AllTextRange;

            _bar.Controls.Add(_btnView, 0, 0);
            _bar.Controls.Add(_lblTitle, 1, 0);
            _bar.Controls.Add(_btnBack, 2, 0);
            _bar.Controls.Add(_btnForward, 3, 0);
            _bar.Controls.Add(_segMode, 4, 0);
            _bar.Controls.Add(_btnSave, 5, 0);
            _bar.Controls.Add(_btnUndock, 6, 0);
            _bar.Controls.Add(_btnClose, 7, 0);

            _bannerBar.Controls.Add(_banner, 0, 0);
            _bannerBar.Controls.Add(_btnBannerClose, 1, 0);

            Controls.Add(_text);
            Controls.Add(_bannerBar);
            Controls.Add(_bar);
            Name = "TargetPane";
            BackColor = UiStyle.Surface;

            _bar.ResumeLayout(false);
            _bannerBar.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)_text).EndInit();
            ResumeLayout(false);
        }
    }
}
