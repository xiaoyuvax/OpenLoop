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
    /// </summary>
    internal sealed class ImagePickerForm : Form
    {
        private readonly AntdUI.Select _provider = new();
        private readonly AntdUI.Select _model = new();
        private readonly AntdUI.Select _profile = new();
        private readonly AntdUI.Button _apply = new();
        private readonly Func<AppSettings> _settings;
        private readonly bool _onlyFree;
        private readonly Action<string, string> _onApply;
        private readonly List<ModelInfo> _allModels;
        private bool _filling;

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
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = UiStyle.Surface;
            ClientSize = new Size(320, 240);

            AddRow(new AntdUI.Label { Text = Localization.T("服务商"), AutoSize = true }, 12);
            AddRow(_provider, 36);
            AddRow(new AntdUI.Label { Text = Localization.T("模型"), AutoSize = true }, 72);
            AddRow(_model, 96);
            AddRow(new AntdUI.Label { Text = Localization.T("生图参数"), AutoSize = true }, 132);
            AddRow(_profile, 156);
            AddRow(_apply, 196);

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

            FillModels(currentModel);
            Deactivate += (_, _) => Close();
        }

        protected override bool ShowWithoutActivation => true;

        private void AddRow(Control control, int top)
        {
            control.Left = 12;
            control.Top = top;
            control.Width = 296;
            if (control is AntdUI.Select select) select.Height = 30;
            if (control is AntdUI.Button button) button.Height = 32;
            Controls.Add(control);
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
            var screen = anchor.RectangleToScreen(anchor.ClientRectangle);
            var work = Screen.FromRectangle(screen).WorkingArea;
            int x = Math.Clamp(screen.Left, work.Left, Math.Max(work.Left, work.Right - Width));
            int y = screen.Top - Height - 4;
            if (y < work.Top) y = Math.Min(work.Bottom - Height, screen.Bottom + 4);
            Location = new Point(x, y);
        }
    }
}
