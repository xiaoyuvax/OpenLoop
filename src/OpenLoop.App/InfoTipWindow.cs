using System.Drawing;
using System.Drawing.Drawing2D;

namespace OpenLoop.App
{
    /// <summary>
    /// 平铺方块标题的「会话信息」浮窗：多行文本、左上对齐，贴指针右下方弹出，出屏翻到另一侧。
    /// 不用 WinForms ToolTip：它没有字体属性（只能吃系统 9pt），且成块多行文本会被系统挪到
    /// 离指针很远的空白处；这里位置与字号都由自己算。
    /// 不抢焦点、不进 Alt-Tab：悬停时弹、离开就收。
    /// </summary>
    internal sealed class InfoTipWindow : Form
    {
        private const float FontDip = 11f;      // 系统 tooltip 是 9pt（96 DPI 下 12px），这里 11 DIP ≈ 15px，大一号
        private const int PadDip = 10;
        private const int OffsetDip = 14;       // 指针到浮窗左上角的距离：贴着鼠标，别离太远
        private const int RadiusDip = 8;
        private const int MaxWidthDip = 520;

        private const TextFormatFlags TextFlags =
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak
            | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private string _text = "";
        private Point _anchor;
        private bool _placed;
        private Font _font;
        private int _fontDpi;

        public InfoTipWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UiStyle.Surface;
        }

        /// <summary>悬停浮窗：弹出时把焦点留在原处。</summary>
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW：不进 Alt-Tab
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE：被点到也不抢焦点
                return cp;
            }
        }

        private int Dip(int value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96.0));

        /// <summary>与当前 DPI / 字号档匹配的字体（DPI 或档位变了重建一次）。</summary>
        private Font CurrentFont()
        {
            int dpi = DeviceDpi;
            if (_font == null || _fontDpi != dpi)
            {
                _font?.Dispose();
                // 与界面其余部分同一字体族（AppFont.Chat 也用这个）；缺字族的机器退回系统消息字体
                string family = "Microsoft YaHei UI";
                _font = new Font(FontFamily.Families.Any(f => string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase))
                        ? family
                        : SystemFonts.MessageBoxFont.FontFamily.Name,
                    FontDip * AppFont.Scale * dpi / 96.0f, FontStyle.Regular, GraphicsUnit.Pixel);
                _fontDpi = dpi;
            }
            return _font;
        }

        /// <summary>按指针屏幕坐标摆放并显示；已显示则只换内容与位置（复用同一个实例）。</summary>
        public void ShowAt(Point anchor, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                HideTip();
                return;
            }

            // 先建句柄：DeviceDpi 要拿真实值，否则多屏不同 DPI 下字号与边距按 96 算
            if (!IsHandleCreated) CreateHandle();

            _text = text;
            _anchor = anchor;
            _placed = true;
            Apply();
        }

        /// <summary>换到不同 DPI 的屏上：按新 DPI 重算字号、尺寸与位置（WinForms 自己会缩放一次窗框）。</summary>
        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (_placed) Apply();
        }

        /// <summary>按当前 DPI 排一次：量文字 → 定尺寸 → 贴指针右下 → 出屏翻侧 → 裁圆角。</summary>
        private void Apply()
        {
            Font font = CurrentFont();
            int pad = Dip(PadDip);
            Rectangle area = Screen.FromPoint(_anchor).WorkingArea;
            int limit = Math.Max(Dip(160), Math.Min(Dip(MaxWidthDip), area.Width - pad * 4));
            Size measured = TextRenderer.MeasureText(_text, font, new Size(limit, int.MaxValue), TextFlags);
            int width = Math.Max(Dip(80), Math.Min(limit, measured.Width) + pad * 2);
            int height = measured.Height + pad * 2;

            int off = Dip(OffsetDip);
            int x = _anchor.X + off;
            int y = _anchor.Y + off;
            // 贴屏幕右/下边缘时翻到指针另一侧，别把浮窗推出屏外
            if (x + width > area.Right) x = Math.Max(area.Left, _anchor.X - off - width);
            if (y + height > area.Bottom) y = Math.Max(area.Top, _anchor.Y - off - height);

            Size = new Size(width, height);
            Location = new Point(x, y);
            int r = Math.Min(Dip(RadiusDip), Math.Min(width, height) / 2);
            using var path = RoundedPath(new Rectangle(0, 0, width - 1, height - 1), r);
            Region?.Dispose();
            Region = new Region(path);

            if (!Visible) Show();
            else Invalidate();
        }

        /// <summary>挂到所属窗体：主窗最小化/关闭时浮窗跟着走，不会孤零零留在屏幕上。</summary>
        public void SetOwner(Form owner)
        {
            if (owner == null || ReferenceEquals(Owner, owner)) return;
            HideTip();
            Owner = owner;
        }

        public void HideTip()
        {
            if (IsHandleCreated && Visible) base.Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int pad = Dip(PadDip);
            int r = Math.Min(Dip(RadiusDip), Math.Min(ClientSize.Width, ClientSize.Height) / 2);

            TextRenderer.DrawText(g, _text, CurrentFont(),
                new Rectangle(pad, pad, ClientSize.Width - pad * 2, ClientSize.Height - pad * 2),
                UiStyle.Text, TextFlags);

            using var pen = new Pen(Color.FromArgb(190, UiStyle.Border));
            using var path = RoundedPath(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), r);
            g.DrawPath(pen, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _font?.Dispose();
                _font = null;
                Region?.Dispose();
                Region = null;
            }
            base.Dispose(disposing);
        }

        private static GraphicsPath RoundedPath(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(1, radius) * 2;
            if (rect.Width <= d || rect.Height <= d)
            {
                path.AddRectangle(rect);
                path.CloseFigure();
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
