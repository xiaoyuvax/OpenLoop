using System.Drawing;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// AntdUI.Button 的宽度按 TextRenderer 实测：AutoSize(PSize) 用 Canvas.MeasureText 估宽，
    /// 长文案（中文或英文）会少算一截导致截字（「关于」与「迭代确认」窗口共用这一份）。
    /// 宽度 = 文字实测宽 + 图标（有 IconSvg 时）+ 左右留白，且不小于最小宽度。
    /// </summary>
    internal static class ButtonFit
    {
        internal static int Width(string text, Font font, bool hasIcon, int paddingHorizontal, int dpi,
            float fontScale = 1f, int minWidth = 0)
        {
            font ??= SystemFonts.DefaultFont;
            using var measuredFont = fontScale > 1.01f
                ? new Font(font.FontFamily, font.Size * fontScale, font.Style)
                : null;
            Size measured = TextRenderer.MeasureText(text ?? "", measuredFont ?? font, Size.Empty, TextFormatFlags.NoPrefix);
            int icon = hasIcon ? (int)Math.Round(measured.Height * 0.7 + measured.Height * 0.25) : 0;
            int horizontal = (int)Math.Round((paddingHorizontal + 48) * dpi / 96.0);
            return Math.Max(minWidth, measured.Width + icon + horizontal);
        }

        internal static void Fit(AntdUI.Button button, int dpi, int minWidth, float fontScale = 1f)
        {
            if (button == null || button.IsDisposed) return;
            // 大号字体档由 AppFont 在 Idle 时把控件字体放大一次；字体已经放大过就不再按档二次放大
            float scale = fontScale > 1.01f && button.Font != null && button.Font.Size >= 11.5f ? 1f : fontScale;
            button.Width = Width(button.Text ?? "", button.Font, !string.IsNullOrEmpty(button.IconSvg),
                button.Padding.Horizontal, dpi, scale, minWidth);
        }
    }
}
