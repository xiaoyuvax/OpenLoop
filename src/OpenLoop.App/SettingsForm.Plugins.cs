using System.Diagnostics;
using OpenLoop.Service.Plugins;

namespace OpenLoop.App
{
    /// <summary>
    /// 设置页的「插件」页：读写两处 plugin.json（&lt;工作区&gt;/.openloop/plugins 与 %APPDATA%\OpenLoop\plugins），
    /// 不托管插件进程。清单的增删改查都在 <see cref="PluginStore"/>，Web 设置页用的也是那一份。
    /// </summary>
    internal sealed partial class SettingsForm
    {
        private List<PluginStore.Row> _pluginRows = [];
        private int _pluginLoad;
        private TableLayoutPanel _plugins;
        private AntdUI.Label _lblPluginsPath;
        private AntdUI.Table _tblPlugins;
        private AntdUI.Button _btnPluginRefresh;
        private AntdUI.Dropdown _btnPluginAdd;
        private AntdUI.Button _btnPluginEdit;
        private AntdUI.Button _btnPluginOpen;
        private AntdUI.Button _btnPluginRemove;
        private AntdUI.Label _lblPluginsHint;

        /// <summary>这一页整体在代码里搭，Designer 里只多挂一个空 TabPage，省得动那 800 行。</summary>
        private void InitPluginsPage(AntdUI.TabPage page)
        {
            _plugins = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(8, 12, 8, 8)
            };
            _plugins.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _plugins.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            _plugins.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _plugins.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            // 说明文字长度随文案与窗口宽度变：行高在 FitPluginsHint 里按实测高度写回，不钉死（钉死会把末几行裁掉）
            _plugins.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));

            _lblPluginsPath = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9F),
                ForeColor = UiStyle.Muted,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Margin = new Padding(0),
                Text = PluginStore.GlobalRoot
            };

            _btnPluginRefresh = new AntdUI.Button
            {
                Text = Localization.T("Refresh"),
                Radius = 8,
                Size = new Size(88, 30),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 5, 0, 5)
            };
            _btnPluginRefresh.Click += OnPluginRefresh;

            _tblPlugins = new AntdUI.Table
            {
                Dock = DockStyle.Fill,
                Bordered = false,
                VisibleHeader = true,
                RowHeight = 40,
                MultipleRows = false,
                EmptyText = Localization.T("NoPlugins"),
                Margin = new Padding(0, 4, 0, 4)
            };
            _tblPlugins.SelectIndexChanged += OnPluginSelectionChanged;
            // 列宽跟内容、表宽跟窗体：Fill 按各列内容宽度等比撑满表格，内容总宽超过表宽时才出横向滚动条
            _tblPlugins.AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;
            _tblPlugins.Columns.Add(new AntdUI.Column("Name", Localization.T("Name")) { MinWidth = "180", MaxWidth = "280" });
            _tblPlugins.Columns.Add(new AntdUI.Column("Id", "id") { MinWidth = "110", MaxWidth = "180" });
            _tblPlugins.Columns.Add(new AntdUI.Column("Version", Localization.T("ColVersion")) { MinWidth = "70" });
            _tblPlugins.Columns.Add(new AntdUI.Column("Kind", Localization.T("ColContribution")) { MinWidth = "170", MaxWidth = "260" });
            _tblPlugins.Columns.Add(new AntdUI.Column("From", Localization.T("ColFrom")) { MinWidth = "80" });

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };

            _btnPluginAdd = new AntdUI.Dropdown
            {
                Text = Localization.T("Add"),
                Radius = 8,
                Size = new Size(112, 30),
                Margin = new Padding(0, 2, 8, 0),
                ListAutoWidth = true
            };
            _btnPluginAdd.Items.Add(new AntdUI.SelectItem(Localization.T("PluginAddProvider")) { Tag = PluginStore.TypeProvider });
            _btnPluginAdd.Items.Add(new AntdUI.SelectItem(Localization.T("PluginAddTool")) { Tag = PluginStore.TypeTool });
            _btnPluginAdd.Items.Add(new AntdUI.SelectItem(Localization.T("PluginAddService")) { Tag = PluginStore.TypeService });
            _btnPluginAdd.SelectedValueChanged += OnPluginAdd;

            _btnPluginEdit = new AntdUI.Button
            {
                Text = Localization.T("Edit"),
                Type = AntdUI.TTypeMini.Primary,
                Radius = 8,
                Size = new Size(88, 30),
                Margin = new Padding(0, 2, 8, 0),
                Enabled = false
            };
            _btnPluginEdit.Click += OnPluginEdit;

            _btnPluginOpen = new AntdUI.Button
            {
                Text = Localization.T("OpenPluginFolder"),
                Radius = 8,
                Size = new Size(96, 30),
                Margin = new Padding(0, 2, 8, 0),
                Enabled = false
            };
            _btnPluginOpen.Click += OnPluginOpen;

            _btnPluginRemove = new AntdUI.Button
            {
                Text = Localization.T("Uninstall"),
                Radius = 8,
                Size = new Size(88, 30),
                Margin = new Padding(0, 2, 8, 0),
                Enabled = false
            };
            _btnPluginRemove.Click += OnPluginRemove;

            _lblPluginsHint = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = UiStyle.Muted,
                AutoSize = false,
                AutoEllipsis = false,
                TextMultiLine = true,
                Margin = new Padding(0, 4, 0, 0),
                Text = Localization.T("PluginsNote")
            };
            // 说明文字有几行随窗口宽度变：按实际宽度量一次高度，行高跟着走（钉死高度会裁掉末几行）
            _plugins.SizeChanged += (_, _) => FitPluginsHint();
            _lblPluginsHint.TextChanged += (_, _) => FitPluginsHint();

            buttons.Controls.Add(_btnPluginAdd);
            buttons.Controls.Add(_btnPluginEdit);
            buttons.Controls.Add(_btnPluginOpen);
            buttons.Controls.Add(_btnPluginRemove);

            header.Controls.Add(_lblPluginsPath, 0, 0);
            header.Controls.Add(_btnPluginRefresh, 1, 0);
            _plugins.Controls.Add(header, 0, 0);
            _plugins.Controls.Add(_tblPlugins, 0, 1);
            _plugins.Controls.Add(buttons, 0, 2);
            _plugins.Controls.Add(_lblPluginsHint, 0, 3);
            page.Controls.Add(_plugins);
            FitPluginsHint();
        }

        /// <summary>说明文字按当前宽度重排并量出高度：行高随文字行数走，窄窗口下也不会被裁。</summary>
        private void FitPluginsHint()
        {
            if (_lblPluginsHint == null || _plugins == null || _plugins.IsDisposed) return;
            int width = _plugins.ClientSize.Width - _plugins.Padding.Horizontal;
            if (width <= 0) return;
            int height = TextRenderer.MeasureText(
                _lblPluginsHint.Text ?? "",
                _lblPluginsHint.Font,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak).Height;
            height = Math.Max(18, height + 2);
            // 标签是 Dock=Fill，高度由行高决定；写回行高即可，标签本身跟着走
            var row = _plugins.RowStyles.Count > 3 ? _plugins.RowStyles[3] : null;
            int rowHeight = height + _lblPluginsHint.Margin.Vertical;
            if (row != null && Math.Abs(row.Height - rowHeight) > 0.5f) row.Height = rowHeight;
        }

        private void OnPluginRefresh(object sender, EventArgs e) => _ = LoadPluginsAsync();

        private void OnPluginSelectionChanged(object sender, EventArgs e) => UpdatePluginButtons();

        /// <summary>选中的那行（Table 的 SelectedIndexs 从 1 起）。</summary>
        private PluginStore.Row CurrentPlugin
        {
            get
            {
                int index = (_tblPlugins.SelectedIndexs ?? []).FirstOrDefault();
                return index >= 1 && index <= _pluginRows.Count ? _pluginRows[index - 1] : null;
            }
        }

        private void UpdatePluginButtons()
        {
            var row = CurrentPlugin;
            bool real = row != null && !string.IsNullOrWhiteSpace(row.Directory);
            _btnPluginOpen.Enabled = real;
            _btnPluginEdit.Enabled = real;
            _btnPluginRemove.Enabled = real;
        }

        /// <summary>文件扫描不在 UI 线程上等；连点只认最后一次。</summary>
        private async Task LoadPluginsAsync()
        {
            int load = ++_pluginLoad;
            _pluginRows = [];
            RebindPlugins();

            _lblPluginsPath.Text = string.IsNullOrWhiteSpace(_workspace)
                ? PluginStore.GlobalRoot + Localization.T("OnlyGlobalNoWorkspace")
                : PluginStore.RootFor(_workspace) + "　·　" + PluginStore.GlobalRoot;

            List<PluginStore.Row> rows;
            try
            {
                rows = await Task.Run(() => PluginStore.List(_workspace));
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取插件失败：" + ex.Message);
                return;
            }

            if (load != _pluginLoad) return;
            rows.AddRange(BuiltinRows());
            _pluginRows = rows;
            RebindPlugins();
            UpdatePluginButtons();
        }

        /// <summary>内置模型通道在插件页里的只读行（目录为空 = 不参与编辑/卸载）。</summary>
        private List<PluginStore.Row> BuiltinRows()
        {
            var rows = new List<PluginStore.Row>();
            try
            {
                foreach (var info in BuiltinProviders.Rows(_source))
                    rows.Add(new PluginStore.Row
                    {
                        Name = info.Name,
                        Id = info.Kind,
                        Kind = info.Models.Count > 0
                            ? info.Status + " · " + string.Format(Localization.T("BuiltinModelCount"), info.Models.Count)
                            : info.Status,
                        From = Localization.T("Builtin"),
                        Directory = ""
                    });
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取内置提供商失败：" + ex.Message);
            }
            return rows;
        }

        private void RebindPlugins()
        {
            _tblPlugins.DataSource = null;
            _tblPlugins.DataSource = _pluginRows;
        }

        /// <summary>选类型后弹对应配置框，选完清掉下拉值（标题保持「添加」）。</summary>
        private void OnPluginAdd(object sender, AntdUI.ObjectNEventArgs e)
        {
            string type = _btnPluginAdd.SelectedValue as string;
            _btnPluginAdd.SelectedValue = null;
            if (string.IsNullOrEmpty(type)) return;

            try
            {
                using var dialog = PluginEditForm.Create(_workspace, type);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            catch (Exception ex)
            {
                AppNotify.error(this, Localization.T("AddFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            _ = LoadPluginsAsync();
            RefreshPluginPull();
        }

        private void OnPluginEdit(object sender, EventArgs e)
        {
            var row = CurrentPlugin;
            if (row == null) return;

            try
            {
                using var dialog = PluginEditForm.Edit(_workspace, row.Directory);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            catch (Exception ex)
            {
                AppNotify.error(this, Localization.T("CannotOpen"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            _ = LoadPluginsAsync();
            RefreshPluginPull();
        }

        private void OnPluginOpen(object sender, EventArgs e)
        {
            string dir = CurrentPlugin?.Directory;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLog.Warn("打开插件目录失败：" + ex.Message);
            }
        }

        private void OnPluginRemove(object sender, EventArgs e)
        {
            var row = CurrentPlugin;
            if (row == null || string.IsNullOrWhiteSpace(row.Directory)) return;

            string where = string.Equals(row.From, Localization.T("ScopeGlobal"), StringComparison.Ordinal)
                ? Localization.T("ScopeGlobal")
                : Localization.T("CurrentWorkspace");
            if (AntdUI.Modal.open(new AntdUI.Modal.Config(this,
                    Localization.T("UninstallPlugin"),
                    string.Format(Localization.T("UninstallPluginBody"), where, row.Id), AntdUI.TType.Warn))
                != DialogResult.OK)
                return;

            try
            {
                PluginStore.Remove(_workspace, row.Directory);
            }
            catch (Exception ex)
            {
                AppLog.Warn("卸载插件失败：" + ex.Message);
                AppNotify.error(this, Localization.T("UninstallFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            _ = LoadPluginsAsync();
            RefreshPluginPull();
        }

        /// <summary>清单变了，会话/模型下拉得重填；服务型插件还可能要起进程，交给 PluginRefill 补拍。</summary>
        private void RefreshPluginPull() => PluginRefill.WhenReady(this, () => { });

        /// <summary>
        /// 「模型」页把插件的 provider 贡献也列为一行（名字后面标「（插件）」）：
        /// 模型列表与停用状态在这里统一管理，改造写回 plugin.json / settings.json 各自的文件。
        /// </summary>
        private async Task LoadPluginProvidersAsync()
        {
            int load = ++_providerLoad;
            List<PluginCatalog.PluginProviderEntry> entries;
            try
            {
                entries = await Task.Run(() =>
                {
                    using var catalog = PluginCatalog.Load(_workspace);
                    return catalog.ProviderEntries().ToList();
                });
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取插件提供商失败：" + ex.Message);
                return;
            }
            if (load != _providerLoad) return;

            var select = _cboProvider.SelectedValue as ProviderConfig;
            _pluginProviders.Clear();
            foreach (var entry in entries)
                _pluginProviders.Add(new ProviderConfig
                {
                    Name = entry.Name,
                    Kind = "custom",
                    BaseUrl = entry.ResolvedBaseUrl ?? "",
                    Models = [.. entry.Models],
                    PluginDirectory = entry.Directory,
                    PluginProviderIndex = entry.Index,
                    PluginId = entry.PluginId,
                    PluginName = entry.PluginName,
                    PluginRawBaseUrl = entry.BaseUrl,
                    PluginRawModelsUrl = entry.ModelsUrl,
                    PluginRawModelPrefix = entry.ModelPrefix,
                    PluginDeclaredModels = [.. entry.Declared],
                    PluginKnownModels = [.. entry.Models],
                    PluginReady = entry.Ready,
                    RuntimeKey = entry.Key
                });

            var next = select?.IsPlugin == true
                ? _pluginProviders.FirstOrDefault(p => p.PluginDirectory == select.PluginDirectory
                    && p.PluginProviderIndex == select.PluginProviderIndex)
                : select;
            next ??= _pluginProviders.FirstOrDefault() ?? _providers.FirstOrDefault();
            RefreshProviderCombo(next);
            _loaded = Current;
            LoadProvider(_loaded);
        }

        /// <summary>把模型页里对插件 provider 的增删写回它自己的 plugin.json（发现的模型只增不删）。</summary>
        private void SavePluginProviders()
        {
            foreach (var provider in _pluginProviders)
            {
                var known = new HashSet<string>(provider.PluginKnownModels ?? [], StringComparer.OrdinalIgnoreCase);
                var declaredAtLoad = new HashSet<string>(provider.PluginDeclaredModels ?? [], StringComparer.OrdinalIgnoreCase);
                var declared = provider.Models
                    .Where(id => !known.Contains(id) || declaredAtLoad.Contains(id))
                    .ToList();
                // 没动模型列表就不碰清单，免得把用户手写的 plugin.json 重排一遍
                if (declared.Count == declaredAtLoad.Count && declared.All(declaredAtLoad.Contains)) continue;
                try
                {
                    PluginStore.Save(_workspace, new PluginStore.Item
                    {
                        Directory = provider.PluginDirectory,
                        Id = provider.PluginId,
                        ProviderIndex = provider.PluginProviderIndex,
                        Name = provider.Name,
                        BaseUrl = provider.PluginRawBaseUrl,
                        ModelsUrl = provider.PluginRawModelsUrl,
                        ModelPrefix = provider.PluginRawModelPrefix,
                        ModelList = declared
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"写回插件清单失败：{provider.PluginDirectory} {ex.Message}");
                    AppNotify.error(this, Localization.T("PluginManifest"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                }
            }
        }
    }
}
