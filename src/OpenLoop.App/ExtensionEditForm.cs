using OpenLoop.Core.Store;
using OpenLoop.Service.Plugins;

namespace OpenLoop.App
{
    /// <summary>
    /// 全局扩展（挂钩 / MCP）的最小编辑器：一份清单、一个目录。
    /// 读写都走 <see cref="ExtensionStore"/>，与 Web 设置页同一份规则。
    /// </summary>
    internal sealed partial class ExtensionEditForm : Form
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

        private readonly string _kind;
        private readonly ExtensionStore.Row _row;
        private readonly bool _creating;

        private ExtensionEditForm(string kind, string dir)
        {
            _kind = kind;
            _creating = string.IsNullOrWhiteSpace(dir);
            _row = _creating ? new ExtensionStore.Row() : ExtensionStore.ReadRaw(kind, dir)
                   ?? new ExtensionStore.Row();
            _row.Directory = _creating ? null : dir;

            InitializeComponent();
            bool hook = string.Equals(kind, HarnessObjects.Hook, StringComparison.Ordinal);
            Text = Localization.T(hook
                ? (_creating ? "HookAddTitle" : "HookEditTitle")
                : (_creating ? "McpAddTitle" : "McpEditTitle"));

            // 挂钩只有「命令」一种入口；MCP 可以是服务地址，也可以是本地 stdio 命令
            _lblUrl.Visible = _txtUrl.Visible = !hook;
            _lblKeyEnv.Visible = _txtKeyEnv.Visible = !hook;
            _lblKeyFile.Visible = _txtKeyFile.Visible = !hook;
            _txtUrl.PlaceholderText = hook ? "" : Localization.T("McpUrlPlaceholder");
            _txtCommand.PlaceholderText = hook
                ? Localization.T("HookCommandPlaceholder")
                : Localization.T("McpCommandPlaceholder");
            _lblNote.Text = string.Format(Localization.T("ExtensionNote"), ExtensionStore.RootFor(kind));

            Fill();
        }

        public static ExtensionEditForm Edit(string kind, string dir) => new(kind, dir);

        public static ExtensionEditForm Create(string kind) => new(kind, null);

        private void Fill()
        {
            _txtId.Text = _row.Id ?? "";
            _txtId.Enabled = _creating;
            _txtName.Text = _row.Name ?? "";
            _txtUrl.Text = _row.Url ?? "";
            _txtCommand.Text = _row.Command ?? "";
            _txtArgs.Text = _row.ArgsText;
            _txtKeyEnv.Text = _row.KeyEnv ?? "";
            _txtKeyFile.Text = _row.KeyFile ?? "";
            _txtTimeout.Text = (_row.TimeoutMs > 0 ? _row.TimeoutMs : ExtensionStore.DefaultTimeout(_kind))
                .ToString();
        }

        private void OnCancel(object sender, EventArgs e) => DialogResult = DialogResult.Cancel;

        private void OnSave(object sender, EventArgs e)
        {
            _row.Id = _txtId.Text.Trim();
            _row.Name = _txtName.Text.Trim();
            _row.Url = _txtUrl.Text.Trim();
            _row.Command = _txtCommand.Text.Trim();
            _row.Args = (_txtArgs.Text ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim())
                .Where(a => a.Length > 0)
                .ToList();
            _row.KeyEnv = _txtKeyEnv.Text.Trim();
            _row.KeyFile = _txtKeyFile.Text.Trim();
            _row.TimeoutMs = int.TryParse(_txtTimeout.Text?.Trim(), out int ms) && ms > 0
                ? ms
                : ExtensionStore.DefaultTimeout(_kind);

            try
            {
                ExtensionStore.Save(_kind, _row);
            }
            catch (Exception ex)
            {
                AppNotify.error(this, Localization.T("SaveFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            DialogResult = DialogResult.OK;
        }
    }
}
