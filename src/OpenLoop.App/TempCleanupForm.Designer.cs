namespace OpenLoop.App
{
    /// <summary>「清理临时产物」非模态窗：类目列表 + 合计 + 全选/清理/关闭（勾选在 CheckedListBox 里）。</summary>
    partial class TempCleanupForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private CheckedListBox _list;
        private AntdUI.Label _lblTotal;
        private FlowLayoutPanel _buttons;
        private AntdUI.Button _btnClose;
        private AntdUI.Button _btnClean;
        private AntdUI.Button _btnSelectAll;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();

            _root = new TableLayoutPanel();
            _list = new CheckedListBox();
            _lblTotal = new AntdUI.Label();
            _buttons = new FlowLayoutPanel();
            _btnClose = new AntdUI.Button();
            _btnClean = new AntdUI.Button();
            _btnSelectAll = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 3;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(12, 10, 12, 8);

            _list.Dock = DockStyle.Fill;
            _list.IntegralHeight = false;
            // 这一页的目的就是勾选，点行即切换比「只点勾选框」顺手
            _list.CheckOnClick = true;
            _list.Font = new Font("Segoe UI", 9F);
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.Margin = new Padding(0, 0, 0, 6);

            _lblTotal.AutoSize = false;
            _lblTotal.Dock = DockStyle.Fill;
            _lblTotal.TextAlign = ContentAlignment.MiddleLeft;
            _lblTotal.Font = new Font("Segoe UI", 9F);
            _lblTotal.ForeColor = UiStyle.Muted;
            _lblTotal.Margin = new Padding(0, 0, 0, 4);

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnClose.Text = Localization.T("Close");
            _btnClose.Radius = 8;
            _btnClose.Size = new Size(80, 32);
            _btnClose.Margin = new Padding(8, 6, 0, 0);
            _btnClose.Click += OnClose;

            _btnClean.Text = Localization.T("TempCleanSelected");
            _btnClean.Type = AntdUI.TTypeMini.Primary;
            _btnClean.Radius = 8;
            _btnClean.Size = new Size(110, 32);
            _btnClean.Margin = new Padding(8, 6, 0, 0);
            _btnClean.Click += OnClean;

            _btnSelectAll.Text = Localization.T("全选");
            _btnSelectAll.Radius = 8;
            _btnSelectAll.Size = new Size(80, 32);
            _btnSelectAll.Margin = new Padding(8, 6, 0, 0);
            _btnSelectAll.Click += OnSelectAll;

            _buttons.Controls.Add(_btnClose);
            _buttons.Controls.Add(_btnClean);
            _buttons.Controls.Add(_btnSelectAll);

            _root.Controls.Add(_list, 0, 0);
            _root.Controls.Add(_lblTotal, 0, 1);
            _root.Controls.Add(_buttons, 0, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(560, 520);
            MinimumSize = new Size(420, 320);
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Controls.Add(_root);

            UiStyle.ApplyCheckList(_list);

            ResumeLayout(false);
        }
    }
}
