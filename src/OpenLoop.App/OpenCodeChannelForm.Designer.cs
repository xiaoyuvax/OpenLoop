namespace OpenLoop.App
{
    partial class OpenCodeChannelForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private AntdUI.Label _lblUrl;
        private AntdUI.Input _txtUrl;
        private AntdUI.Label _lblPassword;
        private AntdUI.Input _txtPassword;
        private AntdUI.Label _lblDiscovery;
        private AntdUI.Input _txtDiscovery;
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
            _lblUrl = new AntdUI.Label();
            _txtUrl = new AntdUI.Input();
            _lblPassword = new AntdUI.Label();
            _txtPassword = new AntdUI.Input();
            _lblDiscovery = new AntdUI.Label();
            _txtDiscovery = new AntdUI.Input();
            _lblHint = new AntdUI.Label();
            _buttons = new FlowLayoutPanel();
            _btnCancel = new AntdUI.Button();
            _btnOk = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 2;
            _root.RowCount = 5;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(16, 12, 16, 8);

            ConfigureLabel(_lblUrl, Localization.T("OpenCodeEndpointLabel"));
            ConfigureLabel(_lblPassword, Localization.T("OpenCodePasswordLabel"));
            ConfigureLabel(_lblDiscovery, Localization.T("OpenCodeDiscoveryLabel"));

            _txtUrl.Dock = DockStyle.Fill;
            _txtUrl.Radius = 8;
            _txtUrl.BorderWidth = 1;
            _txtUrl.PlaceholderText = Localization.T("OpenCodeEndpointPlaceholder");
            _txtUrl.Margin = new Padding(0, 6, 0, 6);

            _txtPassword.Dock = DockStyle.Fill;
            _txtPassword.Radius = 8;
            _txtPassword.BorderWidth = 1;
            _txtPassword.UseSystemPasswordChar = true;
            _txtPassword.PlaceholderText = Localization.T("OpenCodePasswordPlaceholder");
            _txtPassword.Margin = new Padding(0, 6, 0, 6);

            _txtDiscovery.Dock = DockStyle.Fill;
            _txtDiscovery.Radius = 8;
            _txtDiscovery.BorderWidth = 1;
            _txtDiscovery.PlaceholderText = Localization.T("OpenCodeDiscoveryPlaceholder");
            _txtDiscovery.Margin = new Padding(0, 6, 0, 6);

            _lblHint.AutoSize = false;
            _lblHint.Dock = DockStyle.Fill;
            _lblHint.Text = Localization.T("OpenCodeChannelHint");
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

            _root.Controls.Add(_lblUrl, 0, 0);
            _root.Controls.Add(_txtUrl, 1, 0);
            _root.Controls.Add(_lblPassword, 0, 1);
            _root.Controls.Add(_txtPassword, 1, 1);
            _root.Controls.Add(_lblDiscovery, 0, 2);
            _root.Controls.Add(_txtDiscovery, 1, 2);
            _root.Controls.Add(_lblHint, 0, 3);
            _root.SetColumnSpan(_lblHint, 2);
            _root.Controls.Add(_buttons, 0, 4);
            _root.SetColumnSpan(_buttons, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(580, 320);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("OpenCodeChannelTitle");
            Controls.Add(_root);

            ResumeLayout(false);
        }

        private static void ConfigureLabel(AntdUI.Label label, string text)
        {
            label.Dock = DockStyle.Fill;
            label.Text = text;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.ForeColor = UiStyle.Text;
            label.Margin = new Padding(0, 0, 8, 0);
        }
    }
}
