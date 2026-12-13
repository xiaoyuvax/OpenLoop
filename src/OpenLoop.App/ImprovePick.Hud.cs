using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace OpenLoop.App
{
    /// <summary>
    /// 拾取模式的高亮浮窗：描边 + 极淡填充 + 角标签（框外左上），另兼光标旁的说明气泡。
    /// 全部用分层窗（UpdateLayeredWindow）一笔画完，带 WS_EX_TRANSPARENT 点击穿透、WS_EX_NOACTIVATE
    /// 不抢焦点、WS_EX_TOOLWINDOW 不进 Alt-Tab：盖在 WebView2 与任何顶层窗之上都成立，
    /// 也不会污染 WindowFromPoint 的命中（它自己永远是穿透的）。
    /// </summary>
    internal sealed class Hud : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int ULW_ALPHA = 0x00000002;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;

        private const int BorderDip = 3;
        private const int FillAlpha = 28;
        private const float FontDip = 12f;
        private const int MaxTextDip = 420;

        private Font _font;
        private int _fontDpi;

        public Hud()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Enabled = false;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        private int Dip(int value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96.0));

        private static Color Accent => UiStyle.Accent;
        private static Color Surface => UiStyle.Surface;
        private static Color TextColor => UiStyle.Text;

        /// <summary>与当前 DPI 匹配的字体（DPI 变化时重建一次）。</summary>
        private Font CurrentFont()
        {
            int dpi = DeviceDpi;
            if (_font == null || _fontDpi != dpi)
            {
                _font?.Dispose();
                _font = new Font(SystemFonts.MessageBoxFont.FontFamily, FontDip * dpi / 96.0f,
                    FontStyle.Regular, GraphicsUnit.Pixel);
                _fontDpi = dpi;
            }
            return _font;
        }

        /// <summary>高亮一个控件的屏幕矩形；<paramref name="wholePage"/> 时标签换成「再点按钮 = 整页」语义。</summary>
        public void ShowBox(Rectangle screen, string label, bool wholePage)
        {
            if (screen.Width <= 0 || screen.Height <= 0 || screen.Width > 20000 || screen.Height > 20000)
            {
                HideLayer();
                return;
            }

            int border = Dip(BorderDip);
            int pad = Dip(2);
            int gap = Dip(4);

            Font font = CurrentFont();
            Size labelSize = string.IsNullOrEmpty(label) ? Size.Empty : Measure(font, label, Dip(9), Dip(4));
            int labelH = labelSize.Height;

            // 内容区 = 控件矩形外扩一点（描边不吃进控件里）；标签贴框外左上，上方放不下就收进框内
            var content = new Rectangle(screen.X - pad, screen.Y - pad, screen.Width + pad * 2, screen.Height + pad * 2);
            bool outside = labelH > 0 && content.Y - gap - labelH >= 0;
            Rectangle window;
            Point labelAt;
            if (outside)
            {
                int width = Math.Max(content.Width, labelSize.Width);
                int top = content.Y - gap - labelH;
                window = new Rectangle(content.X, top, width, content.Bottom - top);
                labelAt = new Point(content.X, top);
            }
            else
            {
                window = content;
                labelAt = new Point(content.X, content.Y);
            }

            using var bmp = new Bitmap(Math.Max(1, window.Width), Math.Max(1, window.Height), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.None;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.Transparent);

                Color tint = wholePage ? UiStyle.Wait : Accent;
                var core = new Rectangle(content.X - window.X, content.Y - window.Y, content.Width, content.Height);

                using (var fill = new SolidBrush(Color.FromArgb(FillAlpha, tint)))
                    g.FillRectangle(fill, Rectangle.Inflate(core, -pad, -pad));

                // 描边画在内侧，保证框整条可见
                using (var pen = new Pen(tint, border))
                    g.DrawRectangle(pen, core.X, core.Y, Math.Max(1, core.Width - 1), Math.Max(1, core.Height - 1));

                if (labelH > 0)
                {
                    var plate = new Rectangle(labelAt.X - window.X, labelAt.Y - window.Y, labelSize.Width, labelSize.Height);
                    using (var back = new SolidBrush(tint)) g.FillRectangle(back, plate);
                    using var brush = new SolidBrush(Color.White);
                    using var format = new StringFormat
                    {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center
                    };
                    g.DrawString(label, font, brush, plate, format);
                }
            }

            Push(window, bmp);
        }

        /// <summary>光标旁的说明气泡（拾取一开始显示的那条）。</summary>
        public void ShowText(Point cursor, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                HideLayer();
                return;
            }

            Font font = CurrentFont();
            Size size = Measure(font, text, Dip(11), Dip(7), Dip(MaxTextDip));
            int gap = Dip(18);

            var window = new Rectangle(cursor.X + gap, cursor.Y + gap, size.Width, size.Height);
            Rectangle area = Screen.FromPoint(cursor).WorkingArea;
            if (window.Right > area.Right) window.X = cursor.X - gap - window.Width;
            if (window.Bottom > area.Bottom) window.Y = cursor.Y - gap - window.Height;
            window.X = Math.Max(area.Left, window.X);
            window.Y = Math.Max(area.Top, window.Y);

            using var bmp = new Bitmap(Math.Max(1, window.Width), Math.Max(1, window.Height), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.None;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.Transparent);

                var body = new Rectangle(0, 0, bmp.Width, bmp.Height);
                using (var back = new SolidBrush(Color.FromArgb(248, Surface))) g.FillRectangle(back, body);
                using (var pen = new Pen(Color.FromArgb(160, Accent), Dip(1)))
                    g.DrawRectangle(pen, 0, 0, Math.Max(1, bmp.Width - 1), Math.Max(1, bmp.Height - 1));

                using var brush = new SolidBrush(TextColor);
                using var format = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                g.DrawString(text, font, brush, Rectangle.Inflate(body, -Dip(5), -Dip(3)), format);
            }

            Push(window, bmp);
        }

        private static Size Measure(Font font, string text, int padX, int padY, int maxWidth = 0)
        {
            if (string.IsNullOrEmpty(text)) return Size.Empty;
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            SizeF measured = maxWidth > 0
                ? g.MeasureString(text, font, Math.Max(60, maxWidth - padX * 2))
                : g.MeasureString(text, font);
            return new Size((int)Math.Ceiling(measured.Width) + padX * 2,
                (int)Math.Ceiling(measured.Height) + padY * 2);
        }

        private void Push(Rectangle window, Bitmap bmp)
        {
            if (!IsHandleCreated) CreateHandle();

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(memDc, hBitmap);
            try
            {
                var size = new SIZE { CX = bmp.Width, CY = bmp.Height };
                var src = new POINT { X = 0, Y = 0 };
                var dst = new POINT { X = window.X, Y = window.Y };
                var blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AC_SRC_ALPHA
                };
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                SelectObject(memDc, old);
                DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }

            if (!Visible) Show();
        }

        /// <summary>隐藏浮窗（不销毁：同一次拾取里会反复显示）。</summary>
        public void HideLayer()
        {
            if (IsHandleCreated && Visible) base.Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _font?.Dispose();
                _font = null;
            }
            base.Dispose(disposing);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int CX;
            public int CY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref POINT dst,
            ref SIZE size, IntPtr srcDc, ref POINT src, int colorKey, ref BLENDFUNCTION blend, int flags);
    }
}
