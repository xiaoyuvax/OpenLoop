namespace OpenLoop.App
{
    partial class SessionOverview
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private Panel _left;
        private TableLayoutPanel _leftLayout;
        private TableLayoutPanel _leftHeader;
        private AntdUI.Label _lblProjects;
        private AntdUI.Button _btnAddProject;
        private AntdUI.Button _btnRemoveProject;
        private AntdUI.Menu _menu;
        private FlowLayoutPanel _leftFooter;
        private AntdUI.Button _btnLoop;
        private AntdUI.Button _btnPuppet;
        private AntdUI.Button _btnSettings;
        private Panel _right;
        private TableLayoutPanel _rightLayout;
        private TableLayoutPanel _rightBar;
        private AntdUI.Input _txtSearch;
        private AntdUI.Button _btnDelete;
        private AntdUI.Button _btnNewSession;
        private AntdUI.Button _btnImprove;
        /// <summary>全文搜索按钮（放大镜 + 文档）：点一下按输入框当前关键字检索一次。</summary>
        private AntdUI.Button _btnFullText;
        /// <summary>清除搜索（X）：清空关键字并退出全文搜索。</summary>
        private AntdUI.Button _btnClear;
        private ToolTip _tips;
        private TableLayoutPanel _pathBar;
        private AntdUI.Button _btnOpenPath;
        private AntdUI.Label _lblProjectPath;
        private AntdUI.Table _table;
        private AntdUI.ColumnCheck _colCheck;
        private AntdUI.Column _colState;
        private AntdUI.Column _colTitle;
        private AntdUI.Column _colStarted;
        private AntdUI.Column _colSteps;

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
            _left = new Panel();
            _leftLayout = new TableLayoutPanel();
            _leftHeader = new TableLayoutPanel();
            _lblProjects = new AntdUI.Label();
            _btnAddProject = new AntdUI.Button();
            _btnRemoveProject = new AntdUI.Button();
            _menu = new AntdUI.Menu();
            _leftFooter = new FlowLayoutPanel();
            _btnLoop = new AntdUI.Button();
            _btnPuppet = new AntdUI.Button();
            _btnSettings = new AntdUI.Button();
            _right = new Panel();
            _rightLayout = new TableLayoutPanel();
            _rightBar = new TableLayoutPanel();
            _txtSearch = new AntdUI.Input();
            _btnDelete = new AntdUI.Button();
            _btnNewSession = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();
            _btnFullText = new AntdUI.Button();
            _btnClear = new AntdUI.Button();
            _pathBar = new TableLayoutPanel();
            _btnOpenPath = new AntdUI.Button();
            _lblProjectPath = new AntdUI.Label();
            _table = new AntdUI.Table();
            _colCheck = new AntdUI.ColumnCheck("Selected");
            _colState = new AntdUI.Column("State", Localization.T("ColState"));
            _colTitle = new AntdUI.Column("Title", Localization.T("ColSession"));
            _colStarted = new AntdUI.Column("Started", Localization.T("ColStarted"));
            _colSteps = new AntdUI.Column("StepsText", Localization.T("ColSteps"));

            SuspendLayout();

            // root: 项目栏 / 会话区
            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 2;
            _root.RowCount = 1;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.BackColor = UiStyle.Page;
            _root.Padding = new Padding(0);

            // left
            _left.Dock = DockStyle.Fill;
            _left.BackColor = UiStyle.Surface;
            _left.Padding = new Padding(10, 12, 10, 10);

            _leftLayout.Dock = DockStyle.Fill;
            _leftLayout.ColumnCount = 1;
            _leftLayout.RowCount = 3;
            _leftLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _leftLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            _leftLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _leftLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 112F));

            _leftHeader.Dock = DockStyle.Fill;
            _leftHeader.ColumnCount = 3;
            _leftHeader.RowCount = 1;
            _leftHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _leftHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34F));
            _leftHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34F));
            _leftHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _leftHeader.Margin = new Padding(0);

            _lblProjects.Dock = DockStyle.Fill;
            _lblProjects.Text = Localization.T("Workspace");
            _lblProjects.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblProjects.ForeColor = UiStyle.Muted;
            _lblProjects.TextAlign = ContentAlignment.MiddleLeft;
            _lblProjects.Margin = new Padding(6, 0, 0, 0);

            _btnAddProject.Name = "btnAddProject";
            _btnAddProject.Dock = DockStyle.Fill;
            _btnAddProject.Ghost = true;
            _btnAddProject.Radius = 6;
            _btnAddProject.IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Text);
            _btnAddProject.Margin = new Padding(0, 2, 0, 2);
            _btnAddProject.Click += OnAddProject;

            _btnRemoveProject.Name = "btnRemoveProject";
            _btnRemoveProject.Dock = DockStyle.Fill;
            _btnRemoveProject.Ghost = true;
            _btnRemoveProject.Radius = 6;
            _btnRemoveProject.IconSvg = UiIcons.Of(UiIcons.Trash, UiStyle.Muted);
            _btnRemoveProject.Margin = new Padding(0, 2, 0, 2);
            _btnRemoveProject.Click += OnRemoveProject;

            _leftHeader.Controls.Add(_lblProjects, 0, 0);
            _leftHeader.Controls.Add(_btnAddProject, 1, 0);
            _leftHeader.Controls.Add(_btnRemoveProject, 2, 0);

            _menu.Name = "menuProjects";
            _menu.Dock = DockStyle.Fill;
            _menu.Mode = AntdUI.TMenuMode.Vertical;
            _menu.Indent = false;
            _menu.Gap = 2;
            _menu.itemMargin = 4;
            _menu.BackColor = UiStyle.Surface;
            _menu.Margin = new Padding(0, 2, 0, 0);
            _menu.SelectChanged += OnProjectSelect;
            _menu.MouseRightCtrl = true;
            _menu.ItemClick += OnProjectItemClick;

            _leftFooter.Dock = DockStyle.Fill;
            _leftFooter.FlowDirection = FlowDirection.TopDown;
            _leftFooter.WrapContents = false;
            _leftFooter.Margin = new Padding(0);

            _btnLoop.Name = "btnLoop";
            _btnLoop.Text = "[Loop]";
            _btnLoop.Ghost = true;
            _btnLoop.Radius = 8;
            _btnLoop.Height = 34;
            _btnLoop.Width = 250;
            _btnLoop.IconSvg = UiIcons.Dot(UiStyle.Loop);
            _btnLoop.ForeColor = UiStyle.Muted;
            _btnLoop.Margin = new Padding(0, 0, 0, 2);
            _btnLoop.Click += OnLoopOverview;
        _btnLoop.MouseUp += OnLoopButtonMouseUp;

            _btnPuppet.Name = "btnPuppet";
            _btnPuppet.Text = "[Puppet]";
            _btnPuppet.Ghost = true;
            _btnPuppet.Radius = 8;
            _btnPuppet.Height = 34;
            _btnPuppet.Width = 250;
            _btnPuppet.IconSvg = UiIcons.Dot(UiStyle.Puppet);
            _btnPuppet.ForeColor = UiStyle.Muted;
            _btnPuppet.Margin = new Padding(0, 0, 0, 2);
            _btnPuppet.Click += OnPuppetOverview;

            _btnSettings.Name = "btnSettings";
            _btnSettings.Text = Localization.T("Settings");
            _btnSettings.Ghost = true;
            _btnSettings.Radius = 8;
            _btnSettings.Height = 34;
            _btnSettings.Width = 250;
            _btnSettings.IconSvg = UiIcons.Of(UiIcons.Settings, UiStyle.Muted);
            _btnSettings.ForeColor = UiStyle.Muted;
            _btnSettings.Margin = new Padding(0, 0, 0, 2);
            _btnSettings.Click += OnSettings;

            _leftFooter.Controls.Add(_btnLoop);
            _leftFooter.Controls.Add(_btnPuppet);
            _leftFooter.Controls.Add(_btnSettings);

            _leftLayout.Controls.Add(_leftHeader, 0, 0);
            _leftLayout.Controls.Add(_menu, 0, 1);
            _leftLayout.Controls.Add(_leftFooter, 0, 2);
            _left.Controls.Add(_leftLayout);

            // right
            _right.Dock = DockStyle.Fill;
            _right.BackColor = UiStyle.Page;
            _right.Padding = new Padding(24, 14, 0, 0);

            _rightLayout.Dock = DockStyle.Fill;
            _rightLayout.ColumnCount = 1;
            _rightLayout.RowCount = 3;
            _rightLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _rightLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));
            _rightLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));
            _rightLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            _rightBar.Dock = DockStyle.Fill;
            _rightBar.ColumnCount = 3;
            _rightBar.RowCount = 1;
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110F));
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130F));
            _rightBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _rightBar.Margin = new Padding(0, 0, 0, 8);

            _txtSearch.Name = "txtSearch";
            _txtSearch.Dock = DockStyle.Fill;
            _txtSearch.Radius = 8;
            _txtSearch.PlaceholderText = Localization.T("SearchSessions");
            _txtSearch.PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted);
            _txtSearch.Margin = new Padding(0, 9, 12, 9);
            _txtSearch.TextChanged += OnSearchChanged;

            _btnDelete.Name = "btnDelete";
            _btnDelete.Text = Localization.T("删除选中");
            _btnDelete.Ghost = true;
            _btnDelete.Type = AntdUI.TTypeMini.Error;
            _btnDelete.Radius = 8;
            _btnDelete.Dock = DockStyle.Fill;
            _btnDelete.IconSvg = UiIcons.Of(UiIcons.Trash, UiStyle.Error);
            _btnDelete.Margin = new Padding(0, 9, 12, 9);
            _btnDelete.Click += OnDelete;

            _btnNewSession.Name = "btnNewSession";
            _btnNewSession.Text = Localization.T("NewSession");
            _btnNewSession.Type = AntdUI.TTypeMini.Primary;
            _btnNewSession.Radius = 8;
            _btnNewSession.Dock = DockStyle.Fill;
            _btnNewSession.IconSvg = UiIcons.Of(UiIcons.Edit, Color.White);
            _btnNewSession.Margin = new Padding(0, 9, 0, 9);
            _btnNewSession.Click += OnNewSession;

            //「改进此页」：对会话总览页起改进 Loop 会话（宿主是 MainForm 时才可用）
            _btnImprove.Name = "btnImprove";
            _btnImprove.Ghost = true;
            _btnImprove.Radius = 8;
            _btnImprove.Dock = DockStyle.Fill;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Muted);
            _btnImprove.Margin = new Padding(8, 9, 0, 9);
            _btnImprove.Click += OnImprovePage;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            // 清除搜索（X）：输入框里有字才显示，点了清空并退出全文搜索
            _btnClear.Name = "btnClear";
            _btnClear.Ghost = true;
            _btnClear.Radius = 8;
            _btnClear.Dock = DockStyle.Fill;
            _btnClear.IconSvg = UiIcons.Of(UiIcons.Close, UiStyle.Muted);
            _btnClear.Margin = new Padding(0, 9, 8, 9);
            _btnClear.Visible = false;
            _btnClear.Click += OnClearSearch;
            _tips.SetToolTip(_btnClear, Localization.T("清除搜索"));

            _btnFullText.Name = "btnFullText";
            _btnFullText.Ghost = true;
            _btnFullText.Radius = 8;
            _btnFullText.Dock = DockStyle.Fill;
            _btnFullText.IconSvg = UiIcons.Of(UiIcons.FullText, UiStyle.Muted);
            _btnFullText.Margin = new Padding(0, 9, 8, 9);
            _btnFullText.Click += OnFullTextClick;
            _tips.SetToolTip(_btnFullText, SearchRows.ButtonHint(false));

            _rightBar.Controls.Add(_txtSearch, 0, 0);
            _rightBar.Controls.Add(_btnClear, 1, 0);
            _rightBar.Controls.Add(_btnFullText, 2, 0);
            _rightBar.Controls.Add(_btnDelete, 3, 0);
            _rightBar.Controls.Add(_btnNewSession, 4, 0);
            _rightBar.Controls.Add(_btnImprove, 5, 0);

            _rightBar.ColumnCount = 6;
            _rightBar.ColumnStyles.Clear();
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38F));
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38F));
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110F));
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130F));
            // 「改进此页」是纯图标按钮：列宽只给图标所需（与主窗口标题栏同宽 38），不再撑一整列
            _rightBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38F));

            _table.Name = "tableSessions";
            _table.Dock = DockStyle.Fill;
            _table.Bordered = false;
            _table.MultipleRows = true;
            _table.VisibleHeader = true;
            _table.RowHeight = 46;
            _table.EmptyText = Localization.T("EmptySessions");
            _table.Margin = new Padding(0);
            _table.CellClick += OnCellClick;

            // 列宽跟内容、表宽跟窗体：Fill 按各列内容宽度等比撑满表格（原来靠 OnTableResize 手工算标题列宽，
            // 窗口拉宽时左侧固定列不变、右侧留白；交给控件自己按 DPI 与表宽分配）。
            _table.AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;

            _colTitle.Ellipsis = true;
            _colCheck.Width = "48";
            _colCheck.SetFixed();
            // 勾选状态写回 Session.Selected（AntdUI 只有在 SetRender 提供 OUT 时才回写记录）
            _colCheck.SetRender(value => value is true, value => value);
            _colState.MinWidth = "56";
            _colTitle.MinWidth = "240";
            _colStarted.MinWidth = "150";
            _colSteps.MinWidth = "70";
            _colTitle.MaxWidth = "1200";
            // 表头点击排序：AntdUI 只切 SortMode/画箭头，行顺序由 RefreshRows 按 _sortColumn/_sortDesc 排
            _colState.SetSortOrder(true);
            _colTitle.SetSortOrder(true);
            _colStarted.SetSortOrder(true);
            _colSteps.SetSortOrder(true);
            _table.Columns.Add(_colCheck);
            _table.Columns.Add(_colState);
            _table.Columns.Add(_colTitle);
            _table.Columns.Add(_colStarted);
            _table.Columns.Add(_colSteps);

            _pathBar.Dock = DockStyle.Fill;
            _pathBar.ColumnCount = 2;
            _pathBar.RowCount = 1;
            _pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 26F));
            _pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _pathBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _pathBar.Margin = new Padding(0, 0, 0, 8);

            _btnOpenPath.Name = "btnOpenPath";
            _btnOpenPath.Dock = DockStyle.Fill;
            _btnOpenPath.Ghost = true;
            _btnOpenPath.Radius = 4;
            _btnOpenPath.IconSvg = UiIcons.Of(UiIcons.Folder, UiStyle.Muted);
            _btnOpenPath.Margin = new Padding(0, 0, 6, 0);
            _btnOpenPath.Click += OnProjectPathClick;
            _tips.SetToolTip(_btnOpenPath, Localization.T("打开工作区路径"));

            _lblProjectPath.Name = "lblProjectPath";
            _lblProjectPath.Dock = DockStyle.Fill;
            _lblProjectPath.Text = "";
            _lblProjectPath.Font = new Font("Segoe UI", 8.5F);
            _lblProjectPath.ForeColor = UiStyle.Muted;
            _lblProjectPath.TextAlign = ContentAlignment.MiddleLeft;
            _lblProjectPath.AutoEllipsis = true;
            _lblProjectPath.Margin = new Padding(0);

            _pathBar.Controls.Add(_btnOpenPath, 0, 0);
            _pathBar.Controls.Add(_lblProjectPath, 1, 0);

            _rightLayout.Controls.Add(_rightBar, 0, 0);
            _rightLayout.Controls.Add(_pathBar, 0, 1);
            _rightLayout.Controls.Add(_table, 0, 2);
            _right.Controls.Add(_rightLayout);

            _root.Controls.Add(_left, 0, 0);
            _root.Controls.Add(_right, 1, 0);

            // overview
            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            Controls.Add(_root);
            Load += OnOverviewLoad;
            ResumeLayout(false);
        }
    }
}
