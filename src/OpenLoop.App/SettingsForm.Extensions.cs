using System.Diagnostics;
using OpenLoop.Core.Store;
using OpenLoop.Service.Plugins;

namespace OpenLoop.App
{
    /// <summary>
    /// 设置页的「钩子」与「MCP」两页：全局安装目录（%APPDATA%\OpenLoop\hooks、\mcp）的增删改查。
    /// 与插件页不同，这两类**只全局安装**——一个钩子程序、一个 MCP 端点没有「这个工作区的版本」，
    /// 工作区只决定启不启用（Harness 配置窗口里的两页）。清单的读写都在 <see cref="ExtensionStore"/>。
    /// </summary>
    internal sealed partial class SettingsForm
    {
        private sealed class ExtensionPage
        {
            public string Kind;
            public List<ExtensionStore.Row> Rows = [];
            public int Load;
            public TableLayoutPanel Layout;
            public AntdUI.Label Path;
            public AntdUI.Table Table;
            public AntdUI.Label Hint;
            public AntdUI.Button Add;
            public AntdUI.Button Edit;
            public AntdUI.Button Open;
            public AntdUI.Button Remove;

            public ExtensionStore.Row Current
            {
                get
                {
                    int index = (Table.SelectedIndexs ?? []).FirstOrDefault();
                    return index >= 1 && index <= Rows.Count ? Rows[index - 1] : null;
                }
            }
        }

        private readonly Dictionary<string, ExtensionPage> _extensionPages = new(StringComparer.Ordinal);

        private void InitExtensionPage(AntdUI.TabPage page, string kind)
        {
            var ui = new ExtensionPage { Kind = kind };

            ui.Layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(8, 12, 8, 8)
            };
            ui.Layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            ui.Layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            ui.Layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            ui.Layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
            ui.Layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));

            ui.Path = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9F),
                ForeColor = UiStyle.Muted,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Margin = new Padding(0),
                Text = ExtensionStore.RootFor(kind)
            };

            var refresh = new AntdUI.Button
            {
                Text = Localization.T("Refresh"),
                Radius = 8,
                Size = new Size(88, 30),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 5, 0, 5)
            };
            refresh.Click += (_, _) => _ = LoadExtensionsAsync(kind);

            ui.Table = new AntdUI.Table
            {
                Dock = DockStyle.Fill,
                Bordered = false,
                VisibleHeader = true,
                RowHeight = 40,
                MultipleRows = false,
                EmptyText = Localization.T(kind == HarnessObjects.Hook ? "NoHooks" : "NoMcp"),
                Margin = new Padding(0, 4, 0, 4),
                AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill
            };
            ui.Table.SelectIndexChanged += (_, _) => UpdateExtensionButtons(kind);
            ui.Table.Columns.Add(new AntdUI.Column("Name", Localization.T("Name")) { MinWidth = "150", MaxWidth = "240" });
            ui.Table.Columns.Add(new AntdUI.Column("Id", "id") { MinWidth = "100", MaxWidth = "160" });
            ui.Table.Columns.Add(new AntdUI.Column("Target", Localization.T("ExtensionTarget")) { Ellipsis = true, MinWidth = "200", MaxWidth = "460" });
            ui.Table.Columns.Add(new AntdUI.Column("TimeoutMs", Localization.T("ExtensionTimeout")) { MinWidth = "90", MaxWidth = "130" });

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };

            ui.Add = MakeExtensionButton(Localization.T("Add"), false);
            ui.Add.Click += (_, _) => OnExtensionAdd(kind);
            ui.Edit = MakeExtensionButton(Localization.T("Edit"), true);
            ui.Edit.Click += (_, _) => OnExtensionEdit(kind);
            ui.Open = MakeExtensionButton(Localization.T("OpenFolder"), false);
            ui.Open.Click += (_, _) => OnExtensionOpen(kind);
            ui.Remove = MakeExtensionButton(Localization.T("Uninstall"), false);
            ui.Remove.Click += (_, _) => OnExtensionRemove(kind);

            buttons.Controls.Add(ui.Add);
            buttons.Controls.Add(ui.Edit);
            buttons.Controls.Add(ui.Open);
            buttons.Controls.Add(ui.Remove);

            ui.Hint = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = UiStyle.Muted,
                AutoSize = false,
                AutoEllipsis = false,
                TextMultiLine = true,
                Margin = new Padding(0, 4, 0, 0),
                Text = string.Format(Localization.T("ExtensionPageNote"), ExtensionStore.RootFor(kind))
            };

            header.Controls.Add(ui.Path, 0, 0);
            header.Controls.Add(refresh, 1, 0);
            ui.Layout.Controls.Add(header, 0, 0);
            ui.Layout.Controls.Add(ui.Table, 0, 1);
            ui.Layout.Controls.Add(buttons, 0, 2);
            ui.Layout.Controls.Add(ui.Hint, 0, 3);
            page.Controls.Add(ui.Layout);

            _extensionPages[kind] = ui;
        }

        private static AntdUI.Button MakeExtensionButton(string text, bool primary)
            => new()
            {
                Text = text,
                Radius = 8,
                Size = new Size(88, 30),
                Type = primary ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default,
                Margin = new Padding(0, 2, 8, 0),
                Enabled = false
            };

        private void UpdateExtensionButtons(string kind)
        {
            if (!_extensionPages.TryGetValue(kind, out var ui)) return;
            var row = ui.Current;
            ui.Edit.Enabled = row != null;
            ui.Open.Enabled = row != null;
            ui.Remove.Enabled = row != null;
        }

        /// <summary>文件扫描不在 UI 线程上等；连点只认最后一次。</summary>
        private async Task LoadExtensionsAsync(string kind)
        {
            if (!_extensionPages.TryGetValue(kind, out var ui)) return;
            int load = ++ui.Load;
            ui.Rows = [];
            RebindExtensions(kind);

            List<ExtensionStore.Row> rows;
            try
            {
                rows = await Task.Run(() => ExtensionStore.List(kind));
            }
            catch (Exception ex)
            {
                AppLog.Warn($"读取扩展失败（{kind}）：" + ex.Message);
                return;
            }

            if (load != ui.Load || ui.Table.IsDisposed) return;
            ui.Rows = rows;
            RebindExtensions(kind);
            UpdateExtensionButtons(kind);
        }

        private void RebindExtensions(string kind)
        {
            if (!_extensionPages.TryGetValue(kind, out var ui)) return;
            ui.Table.DataSource = null;
            ui.Table.DataSource = ui.Rows;
        }

        private void OnExtensionAdd(string kind)
        {
            try
            {
                using var dialog = ExtensionEditForm.Create(kind);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            catch (Exception ex)
            {
                AppNotify.error(this, Localization.T("AddFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            _ = LoadExtensionsAsync(kind);
        }

        private void OnExtensionEdit(string kind)
        {
            var row = _extensionPages.TryGetValue(kind, out var ui) ? ui.Current : null;
            if (row == null) return;

            try
            {
                using var dialog = ExtensionEditForm.Edit(kind, row.Directory);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            catch (Exception ex)
            {
                AppNotify.error(this, Localization.T("SaveFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            _ = LoadExtensionsAsync(kind);
        }

        private void OnExtensionOpen(string kind)
        {
            var row = _extensionPages.TryGetValue(kind, out var ui) ? ui.Current : null;
            string dir = row?.Directory ?? ExtensionStore.RootFor(kind);
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLog.Warn("打开扩展目录失败：" + ex.Message);
                AppNotify.error(this, Localization.T("OpenFolderFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
            }
        }

        private void OnExtensionRemove(string kind)
        {
            var row = _extensionPages.TryGetValue(kind, out var ui) ? ui.Current : null;
            if (row == null) return;
            if (AntdUI.Modal.open(new AntdUI.Modal.Config(this,
                    Localization.T("Uninstall"),
                    string.Format(Localization.T("ExtensionRemoveAsk"), row.Id), AntdUI.TType.Warn))
                != DialogResult.OK)
                return;

            try
            {
                ExtensionStore.Remove(kind, row.Directory);
            }
            catch (Exception ex)
            {
                AppLog.Warn("卸载扩展失败：" + ex.Message);
                AppNotify.error(this, Localization.T("UninstallFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }

            _ = LoadExtensionsAsync(kind);
        }
    }
}
