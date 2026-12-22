using System.Drawing;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// 多行说明标签按换行宽度重新量高度：AutoSize 只量单行，长句会被裁掉（侧栏越窄越明显）。
    /// 会话 Harness 侧栏（SessionView）与 Loop Harness 页（HarnessView）共用这一份，DPI 口径一致。
    /// </summary>
    internal static class LabelFit
    {
        internal static int Dip(int dpi, int value) => (int)Math.Round(value * dpi / 96.0);

        internal static void Wrap(AntdUI.Label label, int width, int dpi)
        {
            label.MaximumSize = new Size(width, 0);
            label.Width = width;
            int height = TextRenderer.MeasureText(
                label.Text,
                label.Font,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak).Height;
            label.Height = Math.Max(Dip(dpi, 18), height + Dip(dpi, 2));
        }
    }
}
