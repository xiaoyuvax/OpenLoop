namespace OpenLoop.App
{
    partial class AcpAgentsForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private AntdUI.Label _lblAgents;
        private AntdUI.Input _txtAgents;
        private AntdUI.Label _lblHint;
        private FlowLayoutPanel _buttons;
        private AntdUI.Button _btnCancel;
        private AntdUI.Button _btnOk;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();

            _root = new TableLayoutPanel();
            _lblAgents = new AntdUI.Label();
            _txtAgents = new AntdUI.Input();
            _lblHint = new AntdUI.Label();
            _buttons = new FlowLayoutPanel();
            _btnCancel = new AntdUI.Button();
            _btnOk = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 2;
            _root.RowCount = 3;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(16, 12, 16, 8);

            ConfigureLabel(_lblAgents, Localization.T("AcpAgentsLabel"));

            _txtAgents.Dock = DockStyle.Fill;
            _txtAgents.Radius = 8;
            _txtAgents.BorderWidth = 1;
            _txtAgents.Multiline = true;
            _txtAgents.PlaceholderText = Localization.T("AcpAgentsPlaceholder");
            _txtAgents.Margin = new Padding(0, 6, 0, 6);

            _lblHint.AutoSize = false;
            _lblHint.Dock = DockStyle.Fill;
            _lblHint.Text = Localization.T("AcpAgentsHint");
            _lblHint.Font = new Font("Segoe UI", 8.5F);
            _lblHint.ForeColor = UiStyle.Muted;
            _lblHint.TextAlign = ContentAlignment.TopLeft;
            _lblHint.Margin = new Padding(0, 4, 0, 0);

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnOk.Text = Localization.T("SettingsSave");
            _btnOk.Type = AntdUI.TTypeMini.Primary;
            _btnOk.Radius = 8;
            _btnOk.Size = new Size(92, 34);
            _btnOk.Margin = new Padding(8, 6, 0, 0);
            _btnOk.Click += OnOk;

            _btnCancel.Text = Localization.T("SettingsCancel");
            _btnCancel.Radius = 8;
            _btnCancel.Size = new Size(84, 34);
            _btnCancel.Margin = new Padding(8, 6, 0, 0);
            _btnCancel.Click += OnCancel;

            _buttons.Controls.Add(_btnOk);
            _buttons.Controls.Add(_btnCancel);

            _root.Controls.Add(_lblAgents, 0, 0);
            _root.Controls.Add(_txtAgents, 1, 0);
            _root.Controls.Add(_lblHint, 0, 1);
            _root.SetColumnSpan(_lblHint, 2);
            _root.Controls.Add(_buttons, 0, 2);
            _root.SetColumnSpan(_buttons, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(580, 340);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("AcpAgentsTitle");
            Controls.Add(_root);

            ResumeLayout(false);
        }

        private static void ConfigureLabel(AntdUI.Label label, string text)
        {
            label.Dock = DockStyle.Fill;
            label.Text = text;
            label.TextAlign = ContentAlignment.TopLeft;
            label.ForeColor = UiStyle.Text;
            label.Margin = new Padding(0, 8, 8, 0);
        }
    }
}
