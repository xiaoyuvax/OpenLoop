namespace OpenLoop.App
{
    /// <summary>单个模型的属性页；返回值交给设置页写进逐模型覆盖。</summary>
    public partial class ModelPropsForm : Form
    {
        /// <summary>WS_EX_COMPOSITED：整窗离屏合成后再显示，消除 showing 白块（无 ChatFlow/WebView2，无兼容副作用；非反射 AOT 安全）。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED
                return cp;
            }
        }

        /// <summary>下拉里的常用窗口；第一项 0 表示自动。</summary>
        private static readonly (string Label, int Value)[] Choices =
        [
            (Localization.T("ModelCtxAutoChoice"), 0),
            ("32K", 32768),
            ("64K", 65536),
            ("128K", 131072),
            ("200K", 200000),
            ("256K", 262144),
            ("512K", 524288),
            ("1M", 1000000)
        ];

        /// <summary>模型类型：空 = 未判定（决策模型探测会试），chat = 文本对话，decision = 决策模型。</summary>
        private static readonly (string Label, string Value)[] TypeChoices =
        [
            (Localization.T("ModelTypeAuto"), ""),
            (Localization.T("ModelTypeChat"), "chat"),
            (Localization.T("ModelTypeDecision"), "decision")
        ];

        private string _autoText = "";

        public ModelPropsForm() => InitializeComponent();

        /// <summary>模型 id、显示名称、已保存的上下文覆盖、类型；autoLimit 是当前自动解析出来的值。</summary>
        public void Initialize(string modelId, string displayName, int contextLimit, int autoLimit, string type = "",
            int callsPerMinute = 0)
        {
            _txtId.Text = modelId ?? "";
            _txtName.Text = displayName ?? "";
            _autoText = autoLimit > 0 ? autoLimit.ToString("N0") : Localization.T("Unknown");
            _numRate.Value = Math.Clamp(callsPerMinute, 0, 100000);

            foreach (var (label, value) in Choices)
                _selCtx.Items.Add(new AntdUI.SelectItem(label) { Tag = value });
            int index = Array.FindIndex(Choices, c => c.Value == contextLimit);
            _selCtx.SelectedIndex = index >= 0 ? index : 0;
            _selCtx.SelectedIndexChanged += (_, _) => UpdateHint();
            UpdateHint();

            foreach (var (label, value) in TypeChoices)
                _selType.Items.Add(new AntdUI.SelectItem(label) { Tag = value });
            int typeIndex = Array.FindIndex(TypeChoices,
                c => c.Value == (type ?? "").Trim().ToLowerInvariant());
            _selType.SelectedIndex = typeIndex >= 0 ? typeIndex : 0;
        }

        public string ModelId => _txtId.Text.Trim();

        public string DisplayName => _txtName.Text.Trim();

        public int ContextLimit => _selCtx.SelectedValue is int value ? value : 0;

        public string ModelType => _selType.SelectedValue as string ?? "";

        /// <summary>调用频率限制（次/分）；0 = 不限制。</summary>
        public int CallsPerMinute => Math.Max(0, (int)_numRate.Value);

        private void UpdateHint()
        {
            _lblHint.Text = ContextLimit > 0
                ? string.Format(Localization.T("ModelCtxFixed"), ContextLimit.ToString("N0"), _autoText)
                : string.Format(Localization.T("ModelCtxAutoHint"), _autoText);
        }

        private void OnSave(object sender, EventArgs e)
        {
            if (ModelId.Length == 0)
            {
                AppNotify.warn(this, Localization.T("MissingModelId"), Localization.T("MissingModelIdBody"), AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            DialogResult = DialogResult.OK;
        }

        private void OnCancel(object sender, EventArgs e) => DialogResult = DialogResult.Cancel;
    }
}
