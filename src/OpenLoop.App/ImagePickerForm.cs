using System.Drawing;
using System.Linq;
using OpenLoop.Service.Config;
using OpenLoop.Service.Media;

namespace OpenLoop.App
{
    /// <summary>
    /// 工具栏「生图模型」的上拉菜单：服务商 / 模型 / 参数档位一次选齐。
    /// 档位来自 <see cref="ImageProfiles"/>（按模型族固化，迭代补表即加选项）；
    /// 「全部提供商」保持原有「不按服务商过滤」口径，避免切一家把生图模型清空。
    /// 行位一律交给 TableLayoutPanel 的 AutoSize 行决定：以前是手工 Left/Top 排的，
    /// 高 DPI 与大字号档下标签、下拉各自长高而行距是常数，相邻行会压在一起。
    /// </summary>
    internal sealed class ImagePickerForm : Form
    {
        private readonly AntdUI.Select _provider = new();
        private readonly AntdUI.Select _model = new();
        private readonly AntdUI.Select _profile = new();
        private readonly AntdUI.Button _apply = new();
        private readonly TableLayoutPanel _root = new();
        private readonly Func<AppSettings> _settings;
        private readonly bool _onlyFree;
        private readonly string _workspace;
        private readonly Action<string, string> _onApply;
        private readonly List<ModelInfo> _allModels;
        private bool _filling;
        private bool _fitting;
        private Control _anchor;

        internal ImagePickerForm(Func<AppSettings> settings, bool onlyFree, string currentModel,
            string currentProfile, Action<string, string> onApply, string workspace = null)
        {
            _settings = settings;
            _onlyFree = onlyFree;
            _onApply = onApply;
            _workspace = workspace;
            var cfg = settings() ?? new AppSettings();
            // 工作区决定读哪一份插件清单（工作区内 .openloop/plugins 优先，其次全局）：
            // 会话工作区里有插件贡献的图像模型时，「全部提供商」才列得出来（F-bcff86c2）。
            string space = string.IsNullOrWhiteSpace(workspace) ? cfg.Workspace : workspace;
            _allModels = MediaModels.ImageModels(cfg, space);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            // 与全应用其他窗体同一口径（AutoScaleMode.Font + 7x17 基准）：设置里的「大号」字号档
            // 会按字体比例放大这里的标签与控件高度。以前是 AutoScaleMode.Dpi，只随 DPI 不随字号，
            // 大号档下文字变大而控件还是 30 高，看着又扁又挤。
            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(320, 240);

            // Dock=Top + AutoSize：高度由各行自己的实际高度合计决定（行高不写死），
            // 字号档或高 DPI 把标签撑高时行距跟着长，不会互相压住。
            _root.Dock = DockStyle.Top;
            _root.AutoSize = true;
            _root.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _root.BackColor = UiStyle.Surface;
            _root.ColumnCount = 1;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _root.RowCount = 7;
            // 行高全交给内容自己（标签随字体、下拉与按钮是固定高），不再按行距常数摆 Left/Top
            for (int i = 0; i < _root.RowCount; i++)
                _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.Padding = new Padding(12, 10, 12, 10);

            AddLabel("服务商", 0);
            AddSelect(_provider, 1);
            AddLabel("模型", 2);
            AddSelect(_model, 3);
            AddLabel("生图参数", 4);
            AddSelect(_profile, 5);
            AddApply(6);

            _provider.PlaceholderText = Localization.T("全部提供商");
            _provider.Items.Add(new AntdUI.SelectItem(Localization.T("全部提供商")) { Tag = "" });
            // 与聊天工具栏的提供商下拉同一份来源（ProviderList.All）：设置里登记的 + OpenCode + 插件贡献的。
            // 只遍历 cfg.Providers 时，插件贡献的提供商（agent2api / ofm …）在这里永远选不到，
            // 它们的生图模型只能靠「全部提供商」找（F-bcff86c2）。
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, _) in ProviderList.All(cfg))
                if (!string.IsNullOrWhiteSpace(name) && names.Add(name))
                    _provider.Items.Add(new AntdUI.SelectItem(name) { Tag = name });
            _provider.SelectedValue = "";
            _provider.SelectedValueChanged += (_, _) => { if (!_filling) FillModels(); };

            foreach (var option in ImageProfiles.Options)
                _profile.Items.Add(new AntdUI.SelectItem(Localization.T(option.Label)) { Tag = option.Key });
            _profile.SelectedValue = ImageProfiles.Find(currentProfile) == null ? "auto" : currentProfile;

            _apply.Text = Localization.T("应用");
            _apply.Type = AntdUI.TTypeMini.Primary;
            _apply.Click += (_, _) =>
            {
                _onApply?.Invoke(_model.SelectedValue as string ?? "", _profile.SelectedValue as string ?? "");
                Close();
            };

            Controls.Add(_root);
            _root.Layout += (_, _) => FitHeight();
            Load += (_, _) => FitHeight();
            FitHeight();

            FillModels(currentModel);
            Deactivate += (_, _) => Close();
        }

        protected override bool ShowWithoutActivation => true;

        private void AddLabel(string key, int row)
        {
            var label = new AntdUI.Label
            {
                Text = Localization.T(key),
                AutoSize = true,
                Margin = new Padding(0, row == 0 ? 0 : 8, 0, 3)
            };
            _root.Controls.Add(label, 0, row);
        }

        private void AddSelect(AntdUI.Select select, int row)
        {
            // 高度不能写死物理像素：AntdUI 是自绘控件，Height 就是像素，AutoScaleMode.Font 缩放的是
            // 设计器里的 Bounds 与字体，不缩放这里赋值的高度；而它画文字用的 caret 高随字号档与 DPI 变大。
            // 以前固定 38，在 150% DPI 下只剩 25 DIP、大字号档（12pt）下字形又更高，上下会把文字裁掉。
            // 这里先按 DPI 给个基线，建句柄后交给 AntdUI 自己的 PSize 校正（见 FitSelect）。
            select.Height = Dip(select, 38);
            select.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            select.Margin = new Padding(0, 0, 0, 8);
            // 句柄就绪前 DeviceDpi / PSize 还拿不到真值：就绪后校正一次并重贴浮层。
            select.HandleCreated += (_, _) => { FitSelect(select); FitHeight(); };
            _root.Controls.Add(select, 0, row);
        }

        private static int Dip(Control control, int value) =>
            Math.Max(1, (int)Math.Round(value * control.DeviceDpi / 96.0));

        /// <summary>
        /// 按 AntdUI 自己的首选高度校正控件高度：PSize = 文字行高 + 上下 paddgap + 点击波浪余量，
        /// 已经含字号档与 DPI 的影响，比写死的像素值可靠；只升不降，不再裁剪文字。
        /// 单独调它不会重算窗体高度，调用方负责再跑 <see cref="FitHeight"/>。
        /// </summary>
        private static void FitSelect(AntdUI.Select select)
        {
            if (select == null || !select.IsHandleCreated) return;
            int want = Math.Max(Dip(select, 38), select.PSize.Height);
            if (select.Height != want) select.Height = want;
        }

        private void AddApply(int row)
        {
            // 与下拉同一口径：AntdUI 是自绘控件，Height 是物理像素，AutoScaleMode.Font 只按字号比例缩放、
            // 不跟 DPI；固定 42 在高 DPI 下会把按钮文字裁掉。
            _apply.Height = Dip(_apply, 42);
            _apply.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _apply.Margin = new Padding(0, 14, 0, 0);
            // 建句柄前 DeviceDpi 还拿不到真实值，句柄就绪后按真实 DPI 重算一次（只升不降）。
            _apply.HandleCreated += (_, _) => _apply.Height = Math.Max(_apply.Height, Dip(_apply, 42));
            _root.Controls.Add(_apply, 0, row);
        }

        /// <summary>
        /// 让窗体高度贴住内容：标签行随字体长高（大字号档），下拉与按钮行是固定高，
        /// 合计由布局自己算，不写死 240，否则小字号下多出一截空白、大字号下会压行。
        /// </summary>
        private void FitHeight()
        {
            if (_fitting) return;
            // 先按 AntdUI 自己的首选高度校正三个下拉（幂等，已是目标高度就返回），
            // 再算窗体高度；否则字号档换掉后下拉长高、窗体高度还按旧值算。
            FitSelect(_provider);
            FitSelect(_model);
            FitSelect(_profile);
            int width = ClientSize.Width;
            int height = _root.GetPreferredSize(new Size(width, 0)).Height;
            int want = Math.Max(120, height);
            if (want == ClientSize.Height) return;
            _fitting = true;
            try { ClientSize = new Size(width, want); }
            finally { _fitting = false; }
            if (_anchor != null) PlaceAbove(_anchor);   // 高度变了要重贴锚点，否则会盖住按钮或跑偏
        }

        private void FillModels(string current = null)
        {
            _filling = true;
            string provider = _provider.SelectedValue as string ?? "";
            string selected = current ?? _model.SelectedValue as string ?? "";
            var owners = ProviderOwners();
            _model.Items.Clear();
            foreach (var m in _allModels)
            {
                if (_onlyFree && !m.IsFree) continue;
                if (!string.IsNullOrEmpty(provider)
                    && !string.Equals(owners.GetValueOrDefault(m.Id, ""), provider, StringComparison.OrdinalIgnoreCase)
                    && !m.Id.EndsWith("@" + provider, StringComparison.OrdinalIgnoreCase)) continue;
                _model.Items.Add(new AntdUI.SelectItem(m.Name ?? m.Id) { Tag = m.Id });
            }
            string fallback = _model.Items.Count > 0
                ? (_model.Items[0] as AntdUI.SelectItem)?.Tag as string ?? "" : "";
            string chosen = fallback;
            foreach (AntdUI.SelectItem item in _model.Items)
                if (string.Equals(item.Tag as string, selected, StringComparison.OrdinalIgnoreCase)) { chosen = selected; break; }
            if (!string.IsNullOrEmpty(chosen)) _model.SelectedValue = chosen;
            _filling = false;
        }

        /// <summary>
        /// 模型 → 提供商名的归属表：设置里登记的优先，其次是插件清单的分组（声明 + modelsUrl 目录）。
        /// 插件这一路不能省——插件贡献的模型不在 settings.Providers 里，只查 ProviderFor 会让它们
        /// 在「选了某家提供商」时全被滤掉（F-bcff86c2）。
        /// 每次重填建一次，不逐模型查（清单是文件读取，逐条查等于每开一次浮层读几十遍）。
        /// </summary>
        private Dictionary<string, string> ProviderOwners()
        {
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var plugins = OpenLoop.Service.Plugins.PluginCatalog.Load(
                    string.IsNullOrWhiteSpace(_workspace) ? _settings()?.Workspace ?? "" : _workspace);
                foreach (var (name, models) in plugins.ProviderGroups())
                    foreach (string id in models)
                        owners.TryAdd(id, name);
            }
            catch
            {
                // 清单读不了就只按登记关系判断，不因为归属查询失败把整个下拉弄空
            }

            foreach (var m in _allModels)
            {
                string registered = _settings()?.ProviderFor(m.Id)?.Name;
                if (!string.IsNullOrWhiteSpace(registered)) owners[m.Id] = registered;
            }

            // OpenCode / dsh 是内置虚拟提供商（不在 settings.Providers 里），归属靠它们自己的目录判断；
            // 漏了这两路，在「提供商」里选中它们后模型列表会是空的。
            foreach (var model in OpenCodeHub.Models)
                if (model?.Id != null) owners.TryAdd(model.Id, "OpenCode");
            if (_settings() is { } cfg)
                foreach (var provider in DshAcpHub.UiProviders(cfg))
                    foreach (string id in provider.Models ?? [])
                        owners.TryAdd(id, provider.Name);

            return owners;
        }

        /// <summary>浮到按钮正上方；贴到屏幕边缘时钳回工作区，不遮住按钮。</summary>
        internal void PlaceAbove(Control anchor)
        {
            if (anchor == null) return;
            _anchor = anchor;
            var screen = anchor.RectangleToScreen(anchor.ClientRectangle);
            var work = Screen.FromRectangle(screen).WorkingArea;
            int x = Math.Clamp(screen.Left, work.Left, Math.Max(work.Left, work.Right - Width));
            int y = screen.Top - Height - 4;
            if (y < work.Top) y = Math.Min(work.Bottom - Height, screen.Bottom + 4);
            Location = new Point(x, y);
        }
    }
}
