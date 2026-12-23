using OpenLoop.Service.Plugins;

namespace OpenLoop.App
{
    /// <summary>
    /// 典型插件的最小编辑器：按类型（provider / tool / service）编辑对应清单字段，
    /// 清单里别的字段（其他贡献、权限等）原样写回。读写都走 <see cref="PluginStore"/>，
    /// 与 Web 设置页同一份规则。
    /// </summary>
    internal sealed partial class PluginEditForm : Form
    {
        private readonly string _workspace;
        private readonly PluginStore.Item _item;
        private readonly bool _creating;
        private readonly string _type;

        private PluginEditForm(string workspace, string dir, string type)
        {
            _workspace = workspace;
            _creating = string.IsNullOrWhiteSpace(dir);
            _item = _creating ? new PluginStore.Item { Type = type } : PluginStore.ReadRaw(dir);
            if (!string.IsNullOrWhiteSpace(type)) _item.Type = type;
            _type = _item.Type is PluginStore.TypeTool or PluginStore.TypeService
                ? _item.Type
                : PluginStore.TypeProvider;
            _item.Type = _type;
            if (_creating && _type == PluginStore.TypeService) _item.BaseUrl = "auto";

            InitializeComponent();
            UiStyle.CloakOnShow(this);
            Fill();
            ApplyType();
            Text = Localization.T(_creating
                ? _type switch
                {
                    PluginStore.TypeTool => "PluginAddToolTitle",
                    PluginStore.TypeService => "PluginAddServiceTitle",
                    _ => "PluginAddTitle"
                }
                : "PluginEditTitle");
        }

        public static PluginEditForm Edit(string workspace, string dir) => new(workspace, dir, null);

        public static PluginEditForm Create(string workspace, string type) => new(workspace, null, type);

        private void Fill()
        {
            _txtId.Text = _item.Id ?? "";
            _txtName.Text = _item.Name ?? "";
            _txtUrl.Text = _item.BaseUrl ?? "";
            _txtModelsUrl.Text = _item.ModelsUrl ?? "";
            _txtPrefix.Text = _item.ModelPrefix ?? "";
            _txtCommand.Text = _item.Command ?? "";
            _txtArgs.Text = string.Join("\n", _item.Args ?? []);
            _txtTimeout.Text = (_item.TimeoutMs > 0 ? _item.TimeoutMs
                : _type == PluginStore.TypeTool ? 60000 : 15000).ToString();
            _txtUrlPattern.Text = _item.UrlPattern ?? "";
            _txtToolName.Text = _item.ToolName ?? "";
            _txtToolDesc.Text = _item.ToolDescription ?? "";
            _txtToolParams.Text = _item.ToolParams ?? "";
            _chkToolReadOnly.Checked = _item.ToolReadOnly;
            _lblNote.Text = _creating
                ? string.Format(Localization.T(_type switch
                {
                    PluginStore.TypeTool => "PluginNoteCreateTool",
                    PluginStore.TypeService => "PluginNoteCreateService",
                    _ => "PluginNoteCreate"
                }), PluginStore.RootFor(_workspace) + Path.DirectorySeparatorChar + "<id>")
                : string.Format(Localization.T(_type == PluginStore.TypeProvider
                    ? "PluginNoteEdit" : "PluginNoteEditOther"), _item.Models, "{root}");
        }

        private void ApplyType()
        {
            bool provider = _type == PluginStore.TypeProvider;
            bool tool = _type == PluginStore.TypeTool;
            bool service = _type == PluginStore.TypeService;

            _lblUrl.Visible = _txtUrl.Visible = provider || service;
            _lblModelsUrl.Visible = _txtModelsUrl.Visible = provider;
            _lblPrefix.Visible = _txtPrefix.Visible = provider;
            _lblKey.Visible = _txtKey.Visible = provider;
            _lblCommand.Visible = _txtCommand.Visible = tool || service;
            _lblArgs.Visible = _txtArgs.Visible = tool || service;
            _lblTimeout.Visible = _txtTimeout.Visible = tool || service;
            _lblUrlPattern.Visible = _txtUrlPattern.Visible = service;
            _lblToolName.Visible = _txtToolName.Visible = tool;
            _lblToolDesc.Visible = _txtToolDesc.Visible = tool;
            _lblToolParams.Visible = _txtToolParams.Visible = tool;
            _chkToolReadOnly.Visible = tool;

            // 隐藏的行压成 0 高：TableLayoutPanel 不折叠不可见控件的行
            SetRowHeight(2, provider || service);
            SetRowHeight(3, provider);
            SetRowHeight(4, provider);
            SetRowHeight(5, provider);
            SetRowHeight(6, tool || service);
            SetRowHeight(7, tool || service, 64);
            SetRowHeight(8, tool || service);
            SetRowHeight(9, service);
            SetRowHeight(10, tool);
            SetRowHeight(11, tool);
            SetRowHeight(12, tool);
            SetRowHeight(13, tool);

            _txtUrl.PlaceholderText = service ? "auto" : Localization.T("PluginUrlPlaceholder");
            _txtCommand.PlaceholderText = service
                ? Localization.T("PluginServiceCommandPlaceholder")
                : Localization.T("PluginCommandPlaceholder");
            _txtTimeout.PlaceholderText = tool ? "60000" : "15000";
            _txtId.Enabled = _creating;
        }

        private void SetRowHeight(int row, bool visible, float height = 40F)
        {
            if (row < 0 || row >= _grid.RowStyles.Count) return;
            _grid.RowStyles[row].Height = visible ? height : 0F;
        }

        private void OnCancel(object sender, EventArgs e) => DialogResult = DialogResult.Cancel;

        private void OnSave(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_txtId.Text))
            {
                AppNotify.warn(this, Localization.T("MissingPluginId"), Localization.T("MissingPluginIdBody"), AntdUI.TAlignFrom.TR, null, 4);
                return;
            }

            _item.Type = _type;
            _item.Id = _txtId.Text.Trim();
            _item.Name = _txtName.Text.Trim();
            _item.BaseUrl = _txtUrl.Text.Trim();
            _item.ModelsUrl = _txtModelsUrl.Text.Trim();
            _item.ModelPrefix = _txtPrefix.Text.Trim();
            _item.Key = _txtKey.Text.Trim();
            _item.Command = _txtCommand.Text.Trim();
            _item.Args = (_txtArgs.Text ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim())
                .Where(a => a.Length > 0)
                .ToList();
            _item.TimeoutMs = int.TryParse(_txtTimeout.Text?.Trim(), out int ms) && ms > 0 ? ms : 0;
            _item.UrlPattern = _txtUrlPattern.Text.Trim();
            _item.ToolName = _txtToolName.Text.Trim();
            _item.ToolDescription = _txtToolDesc.Text.Trim();
            _item.ToolParams = _txtToolParams.Text.Trim();
            _item.ToolReadOnly = _chkToolReadOnly.Checked;

            try
            {
                PluginStore.Save(_workspace, _item);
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
