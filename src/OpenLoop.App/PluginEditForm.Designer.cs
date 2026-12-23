namespace OpenLoop.App
{
    /// <summary>典型插件的最小编辑器：按类型编辑 provider / tool / service 三种清单，只动各自的字段。</summary>
    partial class PluginEditForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _grid;
        private AntdUI.Label _lblId;
        private AntdUI.Input _txtId;
        private AntdUI.Label _lblName;
        private AntdUI.Input _txtName;
        private AntdUI.Label _lblUrl;
        private AntdUI.Input _txtUrl;
        private AntdUI.Label _lblModelsUrl;
        private AntdUI.Input _txtModelsUrl;
        private AntdUI.Label _lblPrefix;
        private AntdUI.Input _txtPrefix;
        private AntdUI.Label _lblKey;
        private AntdUI.Input _txtKey;
        private AntdUI.Label _lblCommand;
        private AntdUI.Input _txtCommand;
        private AntdUI.Label _lblArgs;
        private AntdUI.Input _txtArgs;
        private AntdUI.Label _lblTimeout;
        private AntdUI.Input _txtTimeout;
        private AntdUI.Label _lblUrlPattern;
        private AntdUI.Input _txtUrlPattern;
        private AntdUI.Label _lblToolName;
        private AntdUI.Input _txtToolName;
        private AntdUI.Label _lblToolDesc;
        private AntdUI.Input _txtToolDesc;
        private AntdUI.Label _lblToolParams;
        private AntdUI.Input _txtToolParams;
        private AntdUI.Checkbox _chkToolReadOnly;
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
            _lblModelsUrl = new AntdUI.Label();
            _txtModelsUrl = new AntdUI.Input();
            _lblPrefix = new AntdUI.Label();
            _txtPrefix = new AntdUI.Input();
            _lblKey = new AntdUI.Label();
            _txtKey = new AntdUI.Input();
            _lblCommand = new AntdUI.Label();
            _txtCommand = new AntdUI.Input();
            _lblArgs = new AntdUI.Label();
            _txtArgs = new AntdUI.Input();
            _lblTimeout = new AntdUI.Label();
            _txtTimeout = new AntdUI.Input();
            _lblUrlPattern = new AntdUI.Label();
            _txtUrlPattern = new AntdUI.Input();
            _lblToolName = new AntdUI.Label();
            _txtToolName = new AntdUI.Input();
            _lblToolDesc = new AntdUI.Label();
            _txtToolDesc = new AntdUI.Input();
            _lblToolParams = new AntdUI.Label();
            _txtToolParams = new AntdUI.Input();
            _chkToolReadOnly = new AntdUI.Checkbox();
            _lblNote = new AntdUI.Label();
            _buttons = new FlowLayoutPanel();
            _btnCancel = new AntdUI.Button();
            _btnSave = new AntdUI.Button();

            SuspendLayout();

            _grid.Dock = DockStyle.Fill;
            _grid.ColumnCount = 2;
            _grid.RowCount = 16;
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 14; i++)
                _grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            _grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
            _grid.BackColor = UiStyle.Surface;
            _grid.Padding = new Padding(16, 12, 16, 8);

            ConfigureLabel(_lblId, Localization.T("PluginIdLabel"));
            ConfigureLabel(_lblName, Localization.T("Name"));
            ConfigureLabel(_lblUrl, "BaseUrl");
            ConfigureLabel(_lblModelsUrl, "ModelsUrl");
            ConfigureLabel(_lblPrefix, Localization.T("PluginPrefixLabel"));
            ConfigureLabel(_lblKey, Localization.T("SettingsKey"));
            ConfigureLabel(_lblCommand, Localization.T("ExtensionCommand"));
            ConfigureLabel(_lblArgs, Localization.T("ExtensionArgs"));
            ConfigureLabel(_lblTimeout, Localization.T("ExtensionTimeout"));
            ConfigureLabel(_lblUrlPattern, Localization.T("PluginUrlPatternLabel"));
            ConfigureLabel(_lblToolName, Localization.T("PluginToolName"));
            ConfigureLabel(_lblToolDesc, Localization.T("PluginToolDesc"));
            ConfigureLabel(_lblToolParams, Localization.T("PluginToolParams"));

            ConfigureInput(_txtId, Localization.T("PluginIdPlaceholder"));
            ConfigureInput(_txtName, Localization.T("PluginNamePlaceholder"));
            ConfigureInput(_txtUrl, Localization.T("PluginUrlPlaceholder"));
            ConfigureInput(_txtModelsUrl, Localization.T("PluginModelsUrlPlaceholder"));
            ConfigureInput(_txtPrefix, Localization.T("PluginPrefixPlaceholder"));
            ConfigureInput(_txtKey, Localization.T("PluginKeyPlaceholder"));
            _txtKey.UseSystemPasswordChar = true;
            ConfigureInput(_txtCommand, Localization.T("PluginCommandPlaceholder"));
            ConfigureInput(_txtArgs, Localization.T("ExtensionArgsPlaceholder"));
            ConfigureInput(_txtTimeout, "60000");
            ConfigureInput(_txtUrlPattern, Localization.T("PluginUrlPatternPlaceholder"));
            ConfigureInput(_txtToolName, Localization.T("PluginToolNamePlaceholder"));
            ConfigureInput(_txtToolDesc, Localization.T("PluginToolDescPlaceholder"));
            ConfigureInput(_txtToolParams, Localization.T("PluginToolParamsPlaceholder"));
            _txtArgs.Multiline = true;
            _txtArgs.Dock = DockStyle.Fill;
            _txtArgs.Margin = new Padding(0, 4, 0, 4);
            _txtTimeout.Margin = new Padding(0, 5, 0, 5);

            _chkToolReadOnly.AutoSize = false;
            _chkToolReadOnly.Height = 30;
            _chkToolReadOnly.Text = Localization.T("PluginToolReadOnly");
            _chkToolReadOnly.ForeColor = UiStyle.Text;
            _chkToolReadOnly.Margin = new Padding(0, 5, 0, 5);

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

            int row = 0;
            _grid.Controls.Add(_lblId, 0, row);
            _grid.Controls.Add(_txtId, 1, row++);
            _grid.Controls.Add(_lblName, 0, row);
            _grid.Controls.Add(_txtName, 1, row++);
            _grid.Controls.Add(_lblUrl, 0, row);
            _grid.Controls.Add(_txtUrl, 1, row++);
            _grid.Controls.Add(_lblModelsUrl, 0, row);
            _grid.Controls.Add(_txtModelsUrl, 1, row++);
            _grid.Controls.Add(_lblPrefix, 0, row);
            _grid.Controls.Add(_txtPrefix, 1, row++);
            _grid.Controls.Add(_lblKey, 0, row);
            _grid.Controls.Add(_txtKey, 1, row++);
            _grid.Controls.Add(_lblCommand, 0, row);
            _grid.Controls.Add(_txtCommand, 1, row++);
            _grid.Controls.Add(_lblArgs, 0, row);
            _grid.Controls.Add(_txtArgs, 1, row++);
            _grid.Controls.Add(_lblTimeout, 0, row);
            _grid.Controls.Add(_txtTimeout, 1, row++);
            _grid.Controls.Add(_lblUrlPattern, 0, row);
            _grid.Controls.Add(_txtUrlPattern, 1, row++);
            _grid.Controls.Add(_lblToolName, 0, row);
            _grid.Controls.Add(_txtToolName, 1, row++);
            _grid.Controls.Add(_lblToolDesc, 0, row);
            _grid.Controls.Add(_txtToolDesc, 1, row++);
            _grid.Controls.Add(_lblToolParams, 0, row);
            _grid.Controls.Add(_txtToolParams, 1, row++);
            _grid.Controls.Add(_chkToolReadOnly, 1, row++);
            _grid.Controls.Add(_lblNote, 0, row);
            _grid.SetColumnSpan(_lblNote, 2);
            _grid.Controls.Add(_buttons, 0, row + 1);
            _grid.SetColumnSpan(_buttons, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(600, 460);
            MinimumSize = new Size(560, 420);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("PluginEditTitle");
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
