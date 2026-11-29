namespace OpenLoop.App
{
    partial class NotificationsForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private AntdUI.Label _lblTitle;
        private AntdUI.Table _table;
        private FlowLayoutPanel _buttons;
        private AntdUI.Button _btnClear;
        private AntdUI.Button _btnClose;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                NotificationLog.Changed -= RefreshLog;
                if (components != null) components.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();

            _root = new TableLayoutPanel();
            _lblTitle = new AntdUI.Label();
            _table = new AntdUI.Table();
            _buttons = new FlowLayoutPanel();
            _btnClear = new AntdUI.Button();
            _btnClose = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 3;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
            _root.BackColor = UiStyle.Page;
            _root.Padding = new Padding(12, 10, 12, 8);

            _lblTitle.Dock = DockStyle.Fill;
            _lblTitle.Text = Localization.T("NotificationLogTitle");
            _lblTitle.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            _lblTitle.ForeColor = UiStyle.Text;
            _lblTitle.TextAlign = ContentAlignment.MiddleLeft;
            _lblTitle.Margin = new Padding(0);

            // AntdUI.Column.Width 是 DIP，由控件自己按 DPI 缩放。
            // 列宽跟内容、表宽跟窗体：Fill 模式按各列内容宽度等比撑满表格；内容总宽超过表宽时才出横向滚动条。
            _table.Name = "tblNotifications";
            _table.Dock = DockStyle.Fill;
            _table.Font = new Font("Microsoft YaHei UI", 9F);
            _table.Bordered = false;
            _table.VisibleHeader = true;
            _table.RowHeight = 34;
            _table.MultipleRows = false;
            _table.ShowTip = true;
            _table.EmptyText = Localization.T("NotificationEmpty");
            _table.AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;
            _table.Margin = new Padding(0, 4, 0, 6);
            _table.Columns.Add(new AntdUI.Column("Time", Localization.T("NotificationTime")) { MinWidth = "130" });
            _table.Columns.Add(new AntdUI.Column("Level", Localization.T("NotificationLevel")) { MinWidth = "56" });
            _table.Columns.Add(new AntdUI.Column("Source", Localization.T("NotificationSource")) { MinWidth = "120" });
            _table.Columns.Add(new AntdUI.Column("Title", Localization.T("NotificationTitle")) { MinWidth = "110" });
            _table.Columns.Add(new AntdUI.Column("Text", Localization.T("NotificationMessage")));

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnClose.Text = Localization.T("Close");
            _btnClose.Radius = 8;
            _btnClose.Size = new Size(80, 32);
            _btnClose.Margin = new Padding(8, 6, 0, 0);
            _btnClose.Click += OnClose;

            _btnClear.Text = Localization.T("NotificationClear");
            _btnClear.Radius = 8;
            _btnClear.Size = new Size(80, 32);
            _btnClear.Margin = new Padding(8, 6, 0, 0);
            _btnClear.Click += OnClear;

            _buttons.Controls.Add(_btnClose);
            _buttons.Controls.Add(_btnClear);

            _root.Controls.Add(_lblTitle, 0, 0);
            _root.Controls.Add(_table, 0, 1);
            _root.Controls.Add(_buttons, 0, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            ClientSize = new Size(900, 580);
            MinimumSize = new Size(640, 360);
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("NotificationLogTitle");
            Controls.Add(_root);

            ResumeLayout(false);
        }
    }
}
