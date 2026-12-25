namespace OpenLoop.App
{
    partial class SidebarExplorer
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private AntdUI.Label _lblProjects;
        private TreeView _tree;
        private AntdUI.Label _lblRecent;
        private ListBox _recent;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _root = new TableLayoutPanel();
            _lblProjects = new AntdUI.Label();
            _tree = new TreeView();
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

            _lblProjects.Dock = DockStyle.Fill;
            _lblProjects.Text = Localization.T("工作区");
            _lblProjects.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            _lblProjects.ForeColor = UiStyle.Muted;
            _lblProjects.TextAlign = ContentAlignment.MiddleLeft;
            _lblProjects.Margin = new Padding(0);

            _tree.Name = "sidebarProjects";
            _tree.Dock = DockStyle.Fill;
            _tree.BorderStyle = BorderStyle.None;
            _tree.HideSelection = false;
            _tree.ShowLines = true;
            _tree.ShowRootLines = true;
            _tree.FullRowSelect = true;
            _tree.ShowNodeToolTips = true;
            _tree.ItemHeight = 36;
            _tree.BackColor = UiStyle.Surface;
            _tree.ForeColor = UiStyle.Text;
            _tree.Font = new Font("Microsoft YaHei UI", 9F);
            _tree.Margin = new Padding(0, 2, 0, 6);
            _tree.NodeMouseDoubleClick += OnTreeNodeDoubleClick;
            _tree.NodeMouseClick += OnTreeNodeClick;
            _tree.MouseUp += OnTreeMouseUp;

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
            _recent.DoubleClick += OnRecentDoubleClick;

            _root.Controls.Add(_lblProjects, 0, 0);
            _root.Controls.Add(_tree, 0, 1);
            _root.Controls.Add(_lblRecent, 0, 2);
            _root.Controls.Add(_recent, 0, 3);
            Controls.Add(_root);

            ResumeLayout(false);
        }
    }
}
