using System.Drawing;
using System.Drawing.Drawing2D;

namespace OpenLoop.App
{
    /// <summary>
    /// 会话页签/平铺方块拖放中的「抓起」视觉反馈：一个小的半透明圆角卡片跟随鼠标，
    /// 表示拖着的是一页，放下（MouseUp）才消失。拖动离开主窗到其它应用上时也保持置顶可见。
    /// 按用户要求：首次使用建实例，之后只隐藏复用，不销毁。
    /// </summary>
    internal sealed class TabDragGhost : Form
    {
        private const int GhostW = 120;   // DIP，4:3：像被抓起的一个小窗体的缩略
        private const int GhostH = 90;
        private const int OffsetX = 14;   // 卡片相对指针的落点偏移（DIP），别把指针下的落点遮住
        private const int OffsetY = 12;

        public TabDragGhost()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Opacity = 0.55;
            DoubleBuffered = true;
        }

        /// <summary>拖放窗口不抢焦点：拖动全程主窗保持激活，松手后焦点不乱跳。</summary>
        protected override bool ShowWithoutActivation => true;

        /// <summary>按指针位置摆放并显示；已显示则只移动位置（复用同一个实例）。</summary>
        public void ShowAt(Point screen)
        {
            int w = (int)Math.Round(GhostW * DeviceDpi / 96.0);
            int h = (int)Math.Round(GhostH * DeviceDpi / 96.0);
            int dx = (int)Math.Round(OffsetX * DeviceDpi / 96.0);
            int dy = (int)Math.Round(OffsetY * DeviceDpi / 96.0);
            var area = Screen.FromPoint(screen).WorkingArea;
            int x = screen.X + dx;
            int y = screen.Y + dy;
            // 贴屏幕右/下边缘时翻到指针另一侧，别把卡片推出屏外
            if (x + w > area.Right) x = Math.Max(area.Left, screen.X - w - dx);
            if (y + h > area.Bottom) y = Math.Max(area.Top, screen.Y - h - dy);
            bool first = !Visible;
            Location = new Point(x, y);
            if (first)
            {
                Size = new Size(w, h);
                Show();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int r = (int)Math.Round(8 * DeviceDpi / 96.0);
            var rect = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            using (var path = RoundedPath(rect, r))
            {
                using (var fill = new SolidBrush(Color.FromArgb(210, UiStyle.Surface)))
                    e.Graphics.FillPath(fill, path);
                // 顶部一条强调带：像被抓起的窗体的标题条（4:3 卡片上占约 1/5 高）
                int stripH = (int)Math.Round(GhostH * 0.2 * DeviceDpi / 96.0);
                using (var strip = new SolidBrush(Color.FromArgb(70, UiStyle.Accent)))
                {
                    using (var topPath = RoundedPath(new Rectangle(0, 0, rect.Width, stripH), r))
                        e.Graphics.FillPath(strip, topPath);
                    e.Graphics.FillRectangle(strip,
                        new Rectangle(0, r / 2, rect.Width, Math.Max(0, stripH - r)));
                }
                using (var pen = new Pen(UiStyle.Accent, Math.Max(1.5f, 1.5f * DeviceDpi / 96f)))
                    e.Graphics.DrawPath(pen, path);
            }
        }

        private static GraphicsPath RoundedPath(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
