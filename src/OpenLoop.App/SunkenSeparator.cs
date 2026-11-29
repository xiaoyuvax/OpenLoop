using System.Drawing;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// 3D 下沉凹槽横隔线：三条带——
    /// 上缘 1px 暗面（背光）、中间槽底（比表面暗一点）、下缘 1px 亮面（受光）。
    /// 上暗下亮是「凹下去」的读法；反过来（上亮下暗）会被看成凸起。
    /// 颜色从主题 Surface 派生，深色主题把暗面压得更深、亮面只提一点点（纯白在暗底上刺眼）。
    /// 端头 smoothstep 渐隐：线头不是硬切的方头，而是融进背景的圆钝过渡。
    /// 尺寸按物理像素给（<see cref="Thickness"/> 默认 6px），宽度按 DIP（<see cref="DipWidth"/> 默认 118）。
    /// </summary>
    internal sealed class SunkenSeparator : Control
    {
        /// <summary>槽的总厚度（物理像素）：上暗面 1px + 槽底 + 下亮面 1px。</summary>
        public int Thickness { get; set; } = 6;

        /// <summary>整条线的宽度（DIP，按 DeviceDpi 换算成物理像素）。</summary>
        public int DipWidth { get; set; } = 118;

        /// <summary>端头渐隐宽度（物理像素）：0 = 不渐隐（硬方头）。</summary>
        public int Fade { get; set; } = 30;

        public SunkenSeparator()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint
                     | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            ApplySize();
        }

        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            ApplySize();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            ApplySize();
        }

        /// <summary>把 DIP 宽度与物理像素厚度落到控件尺寸上；值没变就不写（写尺寸会再触发一次布局）。</summary>
        private void ApplySize()
        {
            int width = Math.Max(1, (int)Math.Round(DipWidth * DeviceDpi / 96.0));
            int height = Math.Max(3, Thickness);
            if (Width != width) Width = width;
            if (Height != height) Height = height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = Math.Max(1, Width);
            int h = Math.Max(3, Math.Min(Height, Thickness));
            var surface = UiStyle.Surface;

            // 凹槽两壁的对比度：浅色主题表面很亮，阴影压 28% 就够；深色主题表面本身暗，
            // 要压得更深才看得见；受光面同理反向提亮（深色主题只提一点，否则刺眼）。
            bool dark = surface.GetBrightness() < 0.5f;
            Color shadow = Mix(surface, Color.Black, dark ? 0.55f : 0.28f);
            Color inner = Mix(surface, Color.Black, dark ? 0.20f : 0.14f);
            Color highlight = Mix(surface, Color.White, dark ? 0.10f : 0.90f);

            int fade = Math.Min(Fade, w / 2);
            for (int x = 0; x < w; x++)
            {
                // 端头 smoothstep 渐变：0（完全融入背景）→ 1（实色），代替硬方头
                float t = 1f;
                if (fade > 0)
                {
                    float edge = Math.Min(x, w - 1 - x) / (float)fade;
                    if (edge < 1f) t = edge * edge * (3f - 2f * edge);
                }
                using var p = new SolidBrush(Mix(surface, shadow, t));
                using var i = new SolidBrush(Mix(surface, inner, t));
                using var l = new SolidBrush(Mix(surface, highlight, t));
                // 上=暗面（背光），中=槽底，下=亮面（受光）：光从上方来，凹槽上缘背光、下缘受光
                g.FillRectangle(p, x, 0, 1, 1);
                if (h > 2) g.FillRectangle(i, x, 1, 1, h - 2);
                g.FillRectangle(l, x, h - 1, 1, 1);
            }
        }

        /// <summary>按 t 在 a、b 之间线性插值（t=0 得 a，t=1 得 b）。</summary>
        private static Color Mix(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }
    }
}
