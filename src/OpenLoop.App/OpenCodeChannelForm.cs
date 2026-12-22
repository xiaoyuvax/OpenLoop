namespace OpenLoop.App
{
    /// <summary>OpenCode 内置通道配置小窗：端点 URL / Basic 密码 / 发现文件。</summary>
    internal sealed partial class OpenCodeChannelForm : Form
    {
        public OpenCodeChannelForm(string url, string password, string discoveryFile)
        {
            InitializeComponent();
            UiStyle.CloakOnShow(this);
            Icon = UiIcons.App;
            _txtUrl.Text = url ?? "";
            _txtPassword.Text = password ?? "";
            _txtDiscovery.Text = discoveryFile ?? "";
        }

        public string Url => _txtUrl.Text.Trim();
        public string Password => _txtPassword.Text;
        public string DiscoveryFile => _txtDiscovery.Text.Trim();

        private void OnOk(object sender, EventArgs e) => DialogResult = DialogResult.OK;

        private void OnCancel(object sender, EventArgs e) => DialogResult = DialogResult.Cancel;
    }
}
