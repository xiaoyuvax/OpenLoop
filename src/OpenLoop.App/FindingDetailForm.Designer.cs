namespace OpenLoop.App
{
    /// <summary>findings 详情窗：只读文本框 + 关闭按钮（非模态）。</summary>
    partial class FindingDetailForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private TextBox _txtDetail;
        private FlowLayoutPanel _buttons;
        private AntdUI.Button _btnClose;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();

            _root = new TableLayoutPanel();
            _txtDetail = new TextBox();
            _buttons = new FlowLayoutPanel();
            _btnClose = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 1;
            _root.RowCount = 2;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(12, 10, 12, 8);

            _txtDetail.Dock = DockStyle.Fill;
            _txtDetail.Multiline = true;
            _txtDetail.ReadOnly = true;
            _txtDetail.WordWrap = true;
            _txtDetail.ScrollBars = ScrollBars.Vertical;
            _txtDetail.Font = new Font("Microsoft YaHei UI", 9.5F);
            _txtDetail.BackColor = UiStyle.Page;
            _txtDetail.ForeColor = UiStyle.Text;
            _txtDetail.BorderStyle = BorderStyle.FixedSingle;
            _txtDetail.Margin = new Padding(0, 0, 0, 6);

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnClose.Text = Localization.T("Close");
            _btnClose.Radius = 8;
            _btnClose.Size = new Size(80, 32);
            _btnClose.Margin = new Padding(8, 6, 0, 0);
            _btnClose.Click += OnClose;

            _buttons.Controls.Add(_btnClose);

            _root.Controls.Add(_txtDetail, 0, 0);
            _root.Controls.Add(_buttons, 0, 1);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(720, 620);
            MinimumSize = new Size(480, 320);
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Controls.Add(_root);

            ResumeLayout(false);
        }
    }
}
