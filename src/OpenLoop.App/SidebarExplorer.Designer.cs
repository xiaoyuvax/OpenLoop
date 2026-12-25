namespace OpenLoop.App
{
    partial class SidebarExplorer
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private TableLayoutPanel _projectsHeader;
        private AntdUI.Label _lblProjects;
        private AntdUI.Button _btnNewSession;
        private AntdUI.Button _btnClose;
        private BufferedListBox _projects;
        private AntdUI.Label _lblRecent;
        private ListBox _recent;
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
            _projectsHeader = new TableLayoutPanel();
            _lblProjects = new AntdUI.Label();
            _btnNewSession = new AntdUI.Button();
            _btnClose = new AntdUI.Button();
            _projects = new BufferedListBox();
            _lblRecent = new AntdUI.Label();
            _recent = new BufferedListBox();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 4;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 60F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 40F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(10, 8, 10, 8);
            BackColor = UiStyle.Surface;

            _projectsHeader.Dock = DockStyle.Fill;
            _projectsHeader.ColumnCount = 3;
            _projectsHeader.RowCount = 1;
            _projectsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _projectsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34F));
            _projectsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34F));
            _projectsHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _projectsHeader.Margin = new Padding(0);

            _lblProjects.Dock = DockStyle.Fill;
            _lblProjects.Text = Localization.T("工作区");
            _lblProjects.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            _lblProjects.ForeColor = UiStyle.Muted;
            _lblProjects.TextAlign = ContentAlignment.MiddleLeft;
            _lblProjects.Margin = new Padding(0);

            _btnNewSession.Name = "btnNewSessionSidebar";
            _btnNewSession.Text = "";
            _btnNewSession.Dock = DockStyle.Fill;
            _btnNewSession.Ghost = true;
            _btnNewSession.Radius = 8;
            _btnNewSession.Type = AntdUI.TTypeMini.Default;
            _btnNewSession.ForeColor = UiStyle.Muted;
            _btnNewSession.IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Muted);
            _btnNewSession.Margin = new Padding(0);
            _btnNewSession.Click += OnNewSessionClick;
            _tips.SetToolTip(_btnNewSession, Localization.T("NewSession"));

            _btnClose.Name = "btnCloseSidebar";
            _btnClose.Text = "";
            _btnClose.Dock = DockStyle.Fill;
            _btnClose.Ghost = true;
            _btnClose.Radius = 8;
            _btnClose.Type = AntdUI.TTypeMini.Default;
            _btnClose.ForeColor = UiStyle.Muted;
            _btnClose.IconSvg = UiIcons.Of(UiIcons.Close, UiStyle.Muted);
            _btnClose.Margin = new Padding(0);
            _btnClose.Click += OnCloseSidebarClick;
            _tips.SetToolTip(_btnClose, Localization.T("退出侧栏视图"));

            _projects.Name = "sidebarProjects";
            _projects.Dock = DockStyle.Fill;
            _projects.BorderStyle = BorderStyle.None;
            _projects.IntegralHeight = false;
            _projects.BackColor = UiStyle.Surface;
            _projects.ForeColor = UiStyle.Text;
            _projects.Font = new Font("Microsoft YaHei UI", 9F);
            _projects.Margin = new Padding(0, 2, 0, 6);
            _projects.DrawMode = DrawMode.OwnerDrawFixed;
            _projects.ItemHeight = 36;
            _projects.DrawItem += OnProjectDrawItem;
            _projects.MouseClick += OnProjectMouseClick;
            _projects.MouseUp += OnProjectMouseUp;

            _lblRecent.Dock = DockStyle.Fill;
            _lblRecent.Text = Localization.T("最近会话");
            _lblRecent.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            _lblRecent.ForeColor = UiStyle.Muted;
            _lblRecent.TextAlign = ContentAlignment.MiddleLeft;
            _lblRecent.Margin = new Padding(0);

            _recent.Name = "sidebarRecent";
            _recent.Dock = DockStyle.Fill;
            _recent.BorderStyle = BorderStyle.None;
            _recent.IntegralHeight = false;
            _recent.BackColor = UiStyle.Surface;
            _recent.ForeColor = UiStyle.Text;
            _recent.Font = new Font("Microsoft YaHei UI", 9F);
            _recent.Margin = new Padding(0, 2, 0, 0);
            _recent.DrawMode = DrawMode.OwnerDrawFixed;
            _recent.ItemHeight = 30;
            _recent.DrawItem += OnRecentDrawItem;
            _recent.MouseClick += OnRecentMouseClick;

            _projectsHeader.Controls.Add(_lblProjects, 0, 0);
            _projectsHeader.Controls.Add(_btnNewSession, 1, 0);
            _projectsHeader.Controls.Add(_btnClose, 2, 0);

            _root.Controls.Add(_projectsHeader, 0, 0);
            _root.Controls.Add(_projects, 0, 1);
            _root.Controls.Add(_lblRecent, 0, 2);
            _root.Controls.Add(_recent, 0, 3);
            Controls.Add(_root);

            ResumeLayout(false);
        }
    }
}
