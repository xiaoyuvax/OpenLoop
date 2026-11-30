namespace OpenLoop.App
{
    /// <summary>全局扩展（挂钩 / MCP）的最小编辑器：编辑已有目录，或在扩展根下新建一个。</summary>
    partial class ExtensionEditForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _grid;
        private AntdUI.Label _lblId;
        private AntdUI.Input _txtId;
        private AntdUI.Label _lblName;
        private AntdUI.Input _txtName;
        private AntdUI.Label _lblUrl;
        private AntdUI.Input _txtUrl;
        private AntdUI.Label _lblCommand;
        private AntdUI.Input _txtCommand;
        private AntdUI.Label _lblArgs;
        private AntdUI.Input _txtArgs;
        private AntdUI.Label _lblKeyEnv;
        private AntdUI.Input _txtKeyEnv;
        private AntdUI.Label _lblKeyFile;
        private AntdUI.Input _txtKeyFile;
        private AntdUI.Label _lblTimeout;
        private AntdUI.Input _txtTimeout;
        private AntdUI.Label _lblNote;
        private FlowLayoutPanel _buttons;
        private AntdUI.Button _btnCancel;
        private AntdUI.Button _btnSave;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();

            _grid = new TableLayoutPanel();
            _lblId = new AntdUI.Label();
            _txtId = new AntdUI.Input();
            _lblName = new AntdUI.Label();
            _txtName = new AntdUI.Input();
            _lblUrl = new AntdUI.Label();
            _txtUrl = new AntdUI.Input();
            _lblCommand = new AntdUI.Label();
            _txtCommand = new AntdUI.Input();
            _lblArgs = new AntdUI.Label();
            _txtArgs = new AntdUI.Input();
            _lblKeyEnv = new AntdUI.Label();
            _txtKeyEnv = new AntdUI.Input();
            _lblKeyFile = new AntdUI.Label();
            _txtKeyFile = new AntdUI.Input();
            _lblTimeout = new AntdUI.Label();
            _txtTimeout = new AntdUI.Input();
            _lblNote = new AntdUI.Label();
            _buttons = new FlowLayoutPanel();
            _btnCancel = new AntdUI.Button();
            _btnSave = new AntdUI.Button();

            SuspendLayout();

            _grid.Dock = DockStyle.Fill;
            _grid.ColumnCount = 2;
            _grid.RowCount = 11;
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 9; i++)
                _grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
            _grid.BackColor = UiStyle.Surface;
            _grid.Padding = new Padding(16, 12, 16, 8);

            ConfigureLabel(_lblId, "id");
            ConfigureLabel(_lblName, Localization.T("Name"));
            ConfigureLabel(_lblUrl, "url");
            ConfigureLabel(_lblCommand, Localization.T("ExtensionCommand"));
            ConfigureLabel(_lblArgs, Localization.T("ExtensionArgs"));
            ConfigureLabel(_lblKeyEnv, Localization.T("ExtensionKeyEnv"));
            ConfigureLabel(_lblKeyFile, Localization.T("ExtensionKeyFile"));
            ConfigureLabel(_lblTimeout, Localization.T("ExtensionTimeout"));

            ConfigureInput(_txtId, Localization.T("ExtensionIdPlaceholder"));
            ConfigureInput(_txtName, Localization.T("ExtensionNamePlaceholder"));
            ConfigureInput(_txtUrl, Localization.T("McpUrlPlaceholder"));
            ConfigureInput(_txtCommand, Localization.T("McpCommandPlaceholder"));
            ConfigureInput(_txtArgs, Localization.T("ExtensionArgsPlaceholder"));
            ConfigureInput(_txtKeyEnv, Localization.T("ExtensionKeyEnvPlaceholder"));
            ConfigureInput(_txtKeyFile, Localization.T("ExtensionKeyFilePlaceholder"));
            ConfigureInput(_txtTimeout, "5000 / 60000");

            _lblNote.AutoSize = false;
            _lblNote.Dock = DockStyle.Fill;
            _lblNote.Font = new Font("Segoe UI", 8.5F);
            _lblNote.ForeColor = UiStyle.Muted;
            _lblNote.TextAlign = ContentAlignment.TopLeft;
            _lblNote.TextMultiLine = true;
            _lblNote.Margin = new Padding(0, 8, 0, 0);

            _buttons.Dock = DockStyle.Fill;
            _buttons.FlowDirection = FlowDirection.RightToLeft;
            _buttons.WrapContents = false;
            _buttons.Margin = new Padding(0);

            _btnSave.Text = Localization.T("SettingsSave");
            _btnSave.Type = AntdUI.TTypeMini.Primary;
            _btnSave.Radius = 8;
            _btnSave.Size = new Size(92, 34);
            _btnSave.Margin = new Padding(8, 6, 0, 0);
            _btnSave.Click += OnSave;

            _btnCancel.Text = Localization.T("SettingsCancel");
            _btnCancel.Radius = 8;
            _btnCancel.Size = new Size(84, 34);
            _btnCancel.Margin = new Padding(8, 6, 0, 0);
            _btnCancel.Click += OnCancel;

            _buttons.Controls.Add(_btnSave);
            _buttons.Controls.Add(_btnCancel);

            _grid.Controls.Add(_lblId, 0, 0);
            _grid.Controls.Add(_txtId, 1, 0);
            _grid.Controls.Add(_lblName, 0, 1);
            _grid.Controls.Add(_txtName, 1, 1);
            _grid.Controls.Add(_lblUrl, 0, 2);
            _grid.Controls.Add(_txtUrl, 1, 2);
            _grid.Controls.Add(_lblCommand, 0, 3);
            _grid.Controls.Add(_txtCommand, 1, 3);
            _grid.Controls.Add(_lblArgs, 0, 4);
            _grid.Controls.Add(_txtArgs, 1, 4);
            _grid.Controls.Add(_lblKeyEnv, 0, 5);
            _grid.Controls.Add(_txtKeyEnv, 1, 5);
            _grid.Controls.Add(_lblKeyFile, 0, 6);
            _grid.Controls.Add(_txtKeyFile, 1, 6);
            _grid.Controls.Add(_lblTimeout, 0, 7);
            _grid.Controls.Add(_txtTimeout, 1, 7);
            _grid.Controls.Add(_lblNote, 0, 9);
            _grid.SetColumnSpan(_lblNote, 2);
            _grid.Controls.Add(_buttons, 0, 10);
            _grid.SetColumnSpan(_buttons, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(640, 520);
            MinimumSize = new Size(560, 460);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("ExtensionEditTitle");
            Controls.Add(_grid);

            ResumeLayout(false);
        }

        private static void ConfigureLabel(AntdUI.Label label, string text)
        {
            label.Dock = DockStyle.Fill;
            label.Text = text;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.ForeColor = UiStyle.Text;
            label.Margin = new Padding(0);
        }

        private static void ConfigureInput(AntdUI.Input input, string placeholder)
        {
            input.Dock = DockStyle.Fill;
            input.Radius = 8;
            input.BorderWidth = 1;
            input.PlaceholderText = placeholder;
            input.Margin = new Padding(0, 5, 0, 5);
        }
    }
}
