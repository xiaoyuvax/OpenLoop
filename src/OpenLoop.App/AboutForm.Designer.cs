namespace OpenLoop.App
{
    partial class AboutForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private Panel _side;
        private PictureBox _picLogo;
        private AntdUI.Label _lblTitle;
        private AntdUI.Label _lblSub;
        private AntdUI.Button _btnRepo;
        private TableLayoutPanel _right;
        private AntdUI.Tabs _tabs;
        private AntdUI.TabPage _tabVersions;
        private AntdUI.TabPage _tabReadme;
        private AntdUI.Input _txtVersions;
        private AntdUI.Button _btnRollback;
        private AntdUI.Button _btnPullLatest;
        private FlowLayoutPanel _actions;
        private AntdUI.Label _lblStatus;
        private Panel _readmeHost;
        private ToolTip _tips;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _picLogo?.Image?.Dispose();
                _tips?.Dispose();
            }
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();

            _root = new TableLayoutPanel();
            _side = new Panel();
            _picLogo = new PictureBox();
            _lblTitle = new AntdUI.Label();
            _lblSub = new AntdUI.Label();
            _btnRepo = new AntdUI.Button();
            _right = new TableLayoutPanel();
            _tabs = new AntdUI.Tabs();
            _tabVersions = new AntdUI.TabPage();
            _tabReadme = new AntdUI.TabPage();
            _txtVersions = new AntdUI.Input();
            _btnRollback = new AntdUI.Button();
            _lblStatus = new AntdUI.Label();
            _readmeHost = new Panel();
            _btnPullLatest = new AntdUI.Button();
            _actions = new FlowLayoutPanel();

            SuspendLayout();

            // 左栏（logo + 标题）固定宽，右侧版本与按钮占满
            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 2;
            _root.RowCount = 1;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.Padding = new Padding(20, 16, 20, 12);
            _root.BackColor = UiStyle.Page;

            _side.Dock = DockStyle.Fill;
            _side.Margin = new Padding(0);
            _side.BackColor = Color.Transparent;

            // 程序图标最大分辨率（OpenLoop.ico 带 256×256 帧）
            _picLogo.Dock = DockStyle.Top;
            _picLogo.Size = new Size(160, 160);
            _picLogo.SizeMode = PictureBoxSizeMode.Zoom;
            _picLogo.BackColor = Color.Transparent;
            _picLogo.Margin = new Padding(0);

            _lblTitle.AutoSize = true;
            _lblTitle.Dock = DockStyle.Top;
            _lblTitle.TextAlign = ContentAlignment.MiddleCenter;
            _lblTitle.Font = new Font("Segoe UI", 14F, FontStyle.Bold);
            _lblTitle.ForeColor = UiStyle.Text;
            _lblTitle.Margin = new Padding(0, 12, 0, 0);
            _lblTitle.Padding = new Padding(0);

            _lblSub.AutoSize = true;
            _lblSub.Dock = DockStyle.Top;
            _lblSub.TextAlign = ContentAlignment.MiddleCenter;
            _lblSub.Font = new Font("Segoe UI", 9F);
            _lblSub.ForeColor = UiStyle.Muted;
            _lblSub.Margin = new Padding(0, 2, 0, 0);
            _lblSub.Padding = new Padding(0);

            // Logo 下方：跳转项目仓库（origin 优先，官方地址兜底）
            _btnRepo.Dock = DockStyle.None;
            _btnRepo.IconSvg = UiIcons.Of(UiIcons.External, UiStyle.Accent);
            _btnRepo.Text = Localization.T("AboutRepo");
            _btnRepo.Ghost = true;
            _btnRepo.Radius = 8;
            _btnRepo.AutoSize = true;
            _btnRepo.MinimumSize = new Size(150, 30);
            _btnRepo.Click += OnOpenRepo;

            _right.Dock = DockStyle.Fill;
            _right.ColumnCount = 1;
            _right.RowCount = 3;
            _right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _right.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _right.Margin = new Padding(16, 0, 0, 0);

            // 组件版本 / 自述文件两个页签；与设置页、Harness 页同一套卡片外观
            _tabs.Dock = DockStyle.Fill;
            _tabs.Type = AntdUI.TabType.Card;
            _tabs.Gap = 18;
            _tabs.Font = new Font("Segoe UI", 9F);
            _tabs.Margin = new Padding(0);

            _tabVersions.Text = Localization.T("AboutVersions");
            _tabVersions.Padding = new Padding(4);
            _tabVersions.Dock = DockStyle.Fill;

            _tabReadme.Text = Localization.T("AboutReadme");
            _tabReadme.Padding = new Padding(4);
            _tabReadme.Dock = DockStyle.Fill;

            _txtVersions.Dock = DockStyle.Fill;
            _txtVersions.Multiline = true;
            _txtVersions.ReadOnly = true;
            _txtVersions.BorderWidth = 1;
            _txtVersions.Radius = 8;
            _txtVersions.Font = new Font("Consolas", 10F);
            _txtVersions.BackColor = UiStyle.Surface;
            _txtVersions.Margin = new Padding(0);

            _readmeHost.Dock = DockStyle.Fill;
            _readmeHost.BackColor = UiStyle.Surface;
            _readmeHost.Margin = new Padding(0);

            _btnRollback.IconSvg = UiIcons.Of(UiIcons.Undo, UiStyle.Text);
            _btnRollback.Ghost = true;
            _btnRollback.Radius = 8;
            // 宽度不交给 AutoSize：AntdUI 的 PSize 用 MeasureText 估宽，中文文案会少算一截被截字。
            // 运行时按 TextRenderer 实测（AboutForm.FitActionButtons），这里只留高度与最小宽度。
            _btnRollback.AutoSize = false;
            _btnRollback.MinimumSize = new Size(172, 32);
            _btnRollback.Margin = new Padding(0, 0, 0, 0);
            _btnRollback.Click += OnRollback;

            // 当前版本已经不能用时用：从 GitHub / Gitee 拉最新官方源码，再走迭代换版
            _btnPullLatest.Text = Localization.T("AboutPullLatest");
            _btnPullLatest.Ghost = true;
            _btnPullLatest.Radius = 8;
            _btnPullLatest.AutoSize = false;
            _btnPullLatest.MinimumSize = new Size(172, 32);
            _btnPullLatest.Margin = new Padding(8, 0, 0, 0);
            _btnPullLatest.Click += OnPullLatest;

            // 两个按钮同一行：退回在左、拉最新在右，换行由 FlowLayoutPanel 负责
            _actions.AutoSize = true;
            _actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _actions.WrapContents = false;
            _actions.FlowDirection = FlowDirection.LeftToRight;
            _actions.Margin = new Padding(0);

            _lblStatus.AutoSize = true;
            _lblStatus.Font = new Font("Segoe UI", 9F);
            _lblStatus.ForeColor = UiStyle.Muted;
            _lblStatus.Margin = new Padding(0, 8, 0, 0);

            // 左栏从下往上叠：副标题在标题上面会被 Top 停靠顺序反转，这里按 按钮→副标题→标题→logo 加
            _side.Controls.Add(_btnRepo);
            _side.Controls.Add(_lblSub);
            _side.Controls.Add(_lblTitle);
            _side.Controls.Add(_picLogo);
            // GitHub 按钮在左栏水平居中、垂直贴底，与右栏「退回上一个版本」按钮对齐。
            // 右栏按钮位置随窗口尺寸变化，root / right 每次布局后重算（幂等，位置没变不触发新一轮布局）。
            _root.Layout += (_, _) => AlignRepoButton();
            _right.Layout += (_, _) => AlignRepoButton();

            // 版本页签：文本占满，下方退回与状态
            _tabVersions.Controls.Add(_txtVersions);

            _tabReadme.Controls.Add(_readmeHost);

            _tabs.Pages.Add(_tabVersions);
            _tabs.Pages.Add(_tabReadme);

            _right.Controls.Add(_tabs, 0, 0);
            _actions.Controls.Add(_btnRollback);
            _actions.Controls.Add(_btnPullLatest);
            _right.Controls.Add(_actions, 0, 1);
            _right.Controls.Add(_lblStatus, 0, 2);

            _root.Controls.Add(_side, 0, 0);
            _root.Controls.Add(_right, 1, 0);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            ClientSize = new Size(680, 420);
            MinimumSize = new Size(560, 360);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Text = Localization.T("MenuAbout");
            Controls.Add(_root);
            ResumeLayout(false);
            PerformLayout();
        }

        /// <summary>GitHub 按钮在左栏水平居中、垂直贴底，与右栏「退回上一个版本」按钮顶部对齐。</summary>
        internal void AlignRepoButton()
        {
            if (!IsHandleCreated || _btnRollback.IsDisposed || !_btnRollback.IsHandleCreated || !_btnRollback.Visible) return;
            int left = (_side.ClientSize.Width - _btnRepo.Width) / 2;
            // 把按钮行换算到 _side 客户区，取两者垂直中心一致（跨 TableLayoutPanel 层级，兼容高度差）。
            var r = _side.PointToClient(_actions.PointToScreen(Point.Empty));
            int top = r.Y + (_actions.Height - _btnRepo.Height) / 2;
            int bottomMargin = _side.ClientSize.Height - (_btnRepo.Height + (int)Math.Round(12 * DeviceDpi / 96.0));
            top = Math.Min(Math.Max(top, 0), Math.Max(0, bottomMargin));
            // 只在真的变了才设：否则在 Layout 事件里改 Location 会再触发一次布局。
            if (_btnRepo.Left != left) _btnRepo.Left = left;
            if (_btnRepo.Top != top) _btnRepo.Top = top;
        }

        /// <summary>取 ico 里最大的帧（OpenLoop.ico 带 256×256 PNG 帧）；失败退回原始 Icon，界面不空。</summary>
        private static Image LargestIconFrame(Icon app)
        {
            try
            {
                foreach (int size in new[] { 256, 128, 96, 64, 48 })
                {
                    using var frame = new Icon(app, size, size);
                    if (frame.Width >= size) return new Bitmap(frame.ToBitmap());
                }
            }
            catch
            {
            }
            return app.ToBitmap();
        }
    }
}
