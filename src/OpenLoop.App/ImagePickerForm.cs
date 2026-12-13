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
        private readonly Action<string, string> _onApply;
        private readonly List<ModelInfo> _allModels;
        private bool _filling;
        private bool _fitting;
        private Control _anchor;

        internal ImagePickerForm(Func<AppSettings> settings, bool onlyFree, string currentModel,
            string currentProfile, Action<string, string> onApply)
        {
            _settings = settings;
            _onlyFree = onlyFree;
            _onApply = onApply;
            var cfg = settings() ?? new AppSettings();
            _allModels = MediaModels.ImageModels(cfg);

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
            foreach (var p in cfg.Providers ?? [])
                _provider.Items.Add(new AntdUI.SelectItem(p.Name) { Tag = p.Name });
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
            // 38 而不是工具栏的 30：这是浮层里的主控件，一行只有一个，
            // 太扁既显得点不准、也和上方标签分不开（AutoScaleMode.Font 会再按字号档/DPI 放大）。
            select.Height = 38;
            select.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            select.Margin = new Padding(0, 0, 0, 8);
            _root.Controls.Add(select, 0, row);
        }

        private void AddApply(int row)
        {
            _apply.Height = 42;
            _apply.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _apply.Margin = new Padding(0, 14, 0, 0);
            _root.Controls.Add(_apply, 0, row);
        }

        /// <summary>
        /// 让窗体高度贴住内容：标签行随字体长高（大字号档），下拉与按钮行是固定高，
        /// 合计由布局自己算，不写死 240，否则小字号下多出一截空白、大字号下会压行。
        /// </summary>
        private void FitHeight()
        {
            if (_fitting) return;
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
            _model.Items.Clear();
            foreach (var m in _allModels)
            {
                if (_onlyFree && !m.IsFree) continue;
                if (!string.IsNullOrEmpty(provider)
                    && !string.Equals(_settings()?.ProviderFor(m.Id)?.Name, provider, StringComparison.OrdinalIgnoreCase)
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
