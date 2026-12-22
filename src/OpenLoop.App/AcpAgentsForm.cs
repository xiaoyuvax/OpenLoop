using OpenLoop.Service.Config;

namespace OpenLoop.App
{
    /// <summary>外部 ACP agent 条目配置小窗：每行 name | command args | modelPrefix。</summary>
    internal sealed partial class AcpAgentsForm : Form
    {
        public AcpAgentsForm(string text)
        {
            InitializeComponent();
            UiStyle.CloakOnShow(this);
            Icon = UiIcons.App;
            _txtAgents.Text = text ?? "";
        }

        public string AgentsText => _txtAgents.Text ?? "";

        /// <summary>未改动（与打开时一致）返回 null，表示原样保留源列表；否则按共用解析器解析。</summary>
        public List<AcpAgentEntry> ParseOrKeep(IReadOnlyList<AcpAgentEntry> source, string originalText)
        {
            if (string.Equals(AgentsText.Trim(), (originalText ?? "").Trim(), StringComparison.Ordinal))
                return [.. (source ?? [])];
            return AppSettings.ParseAcpAgents(AgentsText);
        }

        private void OnOk(object sender, EventArgs e) => DialogResult = DialogResult.OK;

        private void OnCancel(object sender, EventArgs e) => DialogResult = DialogResult.Cancel;
    }
}
