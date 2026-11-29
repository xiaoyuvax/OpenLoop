using System.Drawing;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// 3D 凹陷横隔线：上 1px 暗线 = 凹槽的阴影面，下 1px 亮线 = 凹槽的受光面，
    /// 两行合起来给人「表面凹下去一道槽」的感觉。颜色从主题 Surface 派生，
    /// 对比度按明暗主题自适应；两端各留 Fade 像素做 smoothstep 渐变渐隐——
    /// 线头不是硬切的方头，而是融进背景的圆钝过渡，观感更精细。
    /// </summary>
    internal sealed class SunkenSeparator : Control
    {
        /// <summary>端头渐隐宽度（物理像素）：0 = 不渐隐（硬方头）。</summary>
        public int Fade { get; set; } = 12;

        public SunkenSeparator()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint
                     | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = Math.Max(1, Width), h = Math.Max(2, Height);
            var surface = UiStyle.Surface;

            // 凹槽两壁的对比度：浅色主题表面很亮，阴影压 22% 就够；深色主题表面本身暗，
            // 要压得更深才看得见；受光面同理反向提亮。
            bool dark = surface.GetBrightness() < 0.5f;
            Color shadow = Mix(surface, Color.Black, dark ? 0.50f : 0.22f);
            Color highlight = Mix(surface, Color.White, dark ? 0.14f : 0.85f);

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
                using var l = new SolidBrush(Mix(surface, highlight, t));
                // 上=阴影面，下=受光面：光从上方来，凹槽上缘背光、下缘受光
                g.FillRectangle(p, x, 0, 1, 1);
                g.FillRectangle(l, x, Math.Min(1, h - 1), 1, 1);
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
