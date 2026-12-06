using System.Runtime.InteropServices;

namespace OpenLoop.App
{
    /// <summary>
    /// RichTextBox 的四周留白：库里的 MarkdownTextBox（CDS.Markdown.Lite）没有 padding 概念，
    /// 文字直接贴边。用 EM_SETRECT 把格式化矩形缩一圈即可（滚动条不受影响，仍贴控件边缘）。
    /// 注意：Resize 后格式化矩形会重置，须在 SizeChanged 里重设。
    /// </summary>
    internal static class UiRichText
    {
        private const int EmSetRect = 0x00B3;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref RECT lParam);

        /// <summary>按 DPI 缩放的四周留白（物理像素）。</summary>
        internal static void ApplyMargins(RichTextBox box, int left, int top, int right, int bottom)
        {
            if (box.IsDisposed || box.Handle == IntPtr.Zero) return;
            var r = new RECT
            {
                Left = left,
                Top = top,
                Right = Math.Max(0, box.ClientSize.Width - right),
                Bottom = Math.Max(0, box.ClientSize.Height - bottom),
            };
            SendMessage(box.Handle, EmSetRect, IntPtr.Zero, ref r);
        }

        /// <summary>与 TCF 面板 FCTB 的 Paddings(8,6,8,6) 对齐的 markdown 渲染视图留白。</summary>
        internal static Padding MarkdownMargin(int deviceDpi)
            => new(
                (int)Math.Round(8 * deviceDpi / 96.0),
                (int)Math.Round(6 * deviceDpi / 96.0),
                (int)Math.Round(8 * deviceDpi / 96.0),
                (int)Math.Round(6 * deviceDpi / 96.0));
    }
}
