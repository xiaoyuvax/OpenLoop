using System.Drawing;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// 3D 下沉隔线：只有上下两条边，没有槽底——
    /// 上沿是背光面（压暗），下沿是凹槽里被照亮的那一面（比上沿浅）。
    /// 上暗下浅是「凹下去」的读法；反过来（上浅下暗）会被看成凸起。
    /// 浅色主题的表面是纯白，不可能有比它更亮的边，所以下沿取「比上沿浅、比表面暗」的灰，
    /// 两条边都落在表面之下，读起来才是陷进去的一道缝。
    /// 厚度按 DIP 给（<see cref="Thickness"/>，上下沿各占一半，按 DeviceDpi 换算成物理像素），宽度按 DIP（<see cref="DipWidth"/>）。
    /// 端头 smoothstep 渐隐：线头不是硬切的方头，而是融进背景的圆钝过渡。
    /// <see cref="Vertical"/> = true 时旋转 90°：长度走高度、左沿压暗（背光）、右沿比左沿浅（受光）。
    /// </summary>
    internal sealed class SunkenSeparator : Control
    {
        private int _thickness = 6;
        private int _dipWidth = 118;
        private bool _vertical;

        /// <summary>整条线的厚度（DIP）：上沿与下沿各占一半，按 DeviceDpi 换算成物理像素。</summary>
        public int Thickness
        {
            get => _thickness;
            set
            {
                int next = Math.Max(2, value);
                if (_thickness == next) return;
                _thickness = next;
                ApplySize();
            }
        }

        /// <summary>整条线的宽度（DIP，按 DeviceDpi 换算成物理像素）。</summary>
        public int DipWidth
        {
            get => _dipWidth;
            set
            {
                int next = Math.Max(1, value);
                if (_dipWidth == next) return;
                _dipWidth = next;
                ApplySize();
            }
        }

        /// <summary>竖线模式：把线旋转 90°——长度走高度、厚度走宽度；左沿压暗（背光）、右沿比左沿浅（受光）。</summary>
        public bool Vertical
        {
            get => _vertical;
            set
            {
                if (_vertical == value) return;
                _vertical = value;
                ApplySize();
                Invalidate();
            }
        }

        /// <summary>端头渐隐宽度（DIP，按 DeviceDpi 换算成物理像素）：0 = 不渐隐（硬方头）。</summary>
        public int Fade { get; set; } = 36;

        /// <summary>对比强度（0–1）：越大两条边压得越深。默认 0.4 对应浅色 22.4% / 深色 44%。</summary>
        public float Contrast { get; set; } = 0.4f;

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

        /// <summary>
        /// 把 DIP 宽度与 DIP 厚度落到控件尺寸上；值没变就不写（写尺寸会再触发一次布局）。
        /// 厚度按 DIP 给、这里换算成物理像素：250% 屏上 2 DIP 的线是 5px 高（两壁各约 1 DIP），
        /// 写死 2 物理像素只剩 0.8 DIP，看着是一条模糊灰线（F-7235cb19）。
        /// </summary>
        private void ApplySize()
        {
            int major = Math.Max(1, (int)Math.Round(DipWidth * DeviceDpi / 96.0));
            int minor = Math.Max(2, (int)Math.Round(Thickness * DpiScale));
            int width = _vertical ? minor : major;
            int height = _vertical ? major : minor;
            if (Width != width) Width = width;
            if (Height != height) Height = height;
        }

        /// <summary>物理像素 → DIP 比例（250% 屏上 1 DIP = 2.5px）。</summary>
        private float DpiScale => DeviceDpi / 96f;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int major = Math.Max(1, _vertical ? Height : Width);
            // 次要维度按物理像素取（Thickness 是 DIP，这里已由 ApplySize 换算进来；不能再拿 DIP 当上限，否则一条壁被截掉）
            int minor = Math.Max(2, Math.Min(_vertical ? Width : Height, (int)Math.Round(Thickness * DpiScale)));
            var surface = UiStyle.Surface;
            bool dark = surface.GetBrightness() < 0.5f;

            // 对比强度：0.4 = 默认（浅色上沿 22.4% 黑、下沿 6.4% 黑；深色上沿 44% 黑、下沿 9.6% 白）
            float k = Math.Clamp(Contrast * 2f, 0.2f, 1.6f);
            Color top = Mix(surface, Color.Black, (dark ? 0.55f : 0.28f) * k);
            // 浅色主题：下沿只能靠「比上沿浅」来表示受光（纯白底上没有更亮的颜色）
            Color bottom = dark
                ? Mix(surface, Color.White, 0.12f * k)
                : Mix(surface, Color.Black, 0.08f * k);

            // 两壁各占 1 DIP：按 DeviceDpi/96 换算成物理像素，否则 250% 屏上只有 1px = 0.4 DIP，看着是一条模糊灰线
            int wall = Math.Max(1, (int)Math.Round(DpiScale));
            int topRows = Math.Min(wall, minor);
            int bottomRows = minor - topRows;
            // 端头渐隐同样按 DIP 给（Fade 是 DIP）：高 DPI 下不缩放会让渐隐段显得只有一半长
            int fade = Math.Min((int)Math.Round(Fade * DpiScale), major / 2);

            for (int i = 0; i < major; i++)
            {
                // 端头 smoothstep 渐变：0（完全融入背景）→ 1（实色），代替硬方头
                float t = 1f;
                if (fade > 0)
                {
                    float edge = Math.Min(i, major - 1 - i) / (float)fade;
                    if (edge < 1f) t = edge * edge * (3f - 2f * edge);
                }
                using var a = new SolidBrush(Mix(surface, top, t));
                using var b = new SolidBrush(Mix(surface, bottom, t));
                // 横：上=背光面、下=受光面；竖：左=背光面、右=受光面。只有这两条边
                if (_vertical)
                {
                    g.FillRectangle(a, 0, i, topRows, 1);
                    if (bottomRows > 0) g.FillRectangle(b, topRows, i, bottomRows, 1);
                }
                else
                {
                    g.FillRectangle(a, i, 0, 1, topRows);
                    if (bottomRows > 0) g.FillRectangle(b, i, topRows, 1, bottomRows);
                }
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
