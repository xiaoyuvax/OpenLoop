namespace OpenLoop.App
{
    /// <summary>单个模型的属性页：id / 显示名称 / 上下文上限 / 类型（保存到设置的逐模型覆盖）。</summary>
    partial class ModelPropsForm
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private AntdUI.Label _lblId;
        private AntdUI.Input _txtId;
        private AntdUI.Label _lblName;
        private AntdUI.Input _txtName;
        private AntdUI.Label _lblCtx;
        private AntdUI.Select _selCtx;
        private AntdUI.Label _lblType;
        private AntdUI.Select _selType;
        private AntdUI.Label _lblRate;
        private AntdUI.InputNumber _numRate;
        private AntdUI.Label _lblHint;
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

            _root = new TableLayoutPanel();
            _lblId = new AntdUI.Label();
            _txtId = new AntdUI.Input();
            _lblName = new AntdUI.Label();
            _txtName = new AntdUI.Input();
            _lblCtx = new AntdUI.Label();
            _selCtx = new AntdUI.Select();
            _lblType = new AntdUI.Label();
            _selType = new AntdUI.Select();
            _lblRate = new AntdUI.Label();
            _numRate = new AntdUI.InputNumber();
            _lblHint = new AntdUI.Label();
            _buttons = new FlowLayoutPanel();
            _btnCancel = new AntdUI.Button();
            _btnSave = new AntdUI.Button();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 2;
            _root.RowCount = 7;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
            _root.BackColor = UiStyle.Surface;
            _root.Padding = new Padding(16, 12, 16, 8);

            ConfigureLabel(_lblId, Localization.T("ModelIdLabel"));
            ConfigureLabel(_lblName, Localization.T("DisplayNameLabel"));
            ConfigureLabel(_lblCtx, Localization.T("Context"));
            ConfigureLabel(_lblType, Localization.T("ModelType"));
            ConfigureLabel(_lblRate, Localization.T("ModelCallsPerMinute"));
            _txtId.Dock = DockStyle.Fill;
            _txtId.Radius = 8;
            _txtId.BorderWidth = 1;
            _txtId.PlaceholderText = Localization.T("ModelIdPlaceholder");
            _txtId.Margin = new Padding(0, 6, 0, 6);

            _txtName.Dock = DockStyle.Fill;
            _txtName.Radius = 8;
            _txtName.BorderWidth = 1;
            _txtName.PlaceholderText = Localization.T("ModelNamePlaceholder");
            _txtName.Margin = new Padding(0, 6, 0, 6);

            _selCtx.Dock = DockStyle.Fill;
            _selCtx.Radius = 8;
            _selCtx.Margin = new Padding(0, 6, 0, 6);

            _selType.Dock = DockStyle.Fill;
            _selType.Radius = 8;
            _selType.Margin = new Padding(0, 6, 0, 6);

            _numRate.Dock = DockStyle.Fill;
            _numRate.Radius = 8;
            _numRate.Minimum = 0;
            _numRate.Maximum = 100000;
            _numRate.Increment = 1;
            _numRate.DecimalPlaces = 0;
            _numRate.ShowControl = false;
            _numRate.KeyboardModifyEnabled = false;
            _numRate.WheelModifyEnabled = false;
            _numRate.PlaceholderText = Localization.T("ModelCallsPerMinuteHint");
            _numRate.Margin = new Padding(0, 6, 0, 6);

            _lblHint.AutoSize = false;
            _lblHint.Dock = DockStyle.Fill;
            _lblHint.Font = new Font("Segoe UI", 8.5F);
            _lblHint.ForeColor = UiStyle.Muted;
            _lblHint.TextAlign = ContentAlignment.TopLeft;
            _lblHint.Margin = new Padding(0, 8, 0, 0);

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

            _root.Controls.Add(_lblId, 0, 0);
            _root.Controls.Add(_txtId, 1, 0);
            _root.Controls.Add(_lblName, 0, 1);
            _root.Controls.Add(_txtName, 1, 1);
            _root.Controls.Add(_lblCtx, 0, 2);
            _root.Controls.Add(_selCtx, 1, 2);
            _root.Controls.Add(_lblType, 0, 3);
            _root.Controls.Add(_selType, 1, 3);
            _root.Controls.Add(_lblRate, 0, 4);
            _root.Controls.Add(_numRate, 1, 4);
            _root.Controls.Add(_lblHint, 0, 5);
            _root.SetColumnSpan(_lblHint, 2);
            _root.Controls.Add(_buttons, 0, 6);
            _root.SetColumnSpan(_buttons, 2);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(620, 400);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Text = Localization.T("ModelPropsTitle");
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
