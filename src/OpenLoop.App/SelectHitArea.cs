namespace OpenLoop.App
{
    /// <summary>
    /// 下拉框右侧箭头的点击带：AntdUI 的 Input 按下后只要指针挪动 1px，松开就走文本选区分支、
    /// 不再触发 OnClickContent，于是「点箭头」稍一抖动就不展开（250% DPI 下尤其明显）。
    /// 在箭头带按下时吞掉消息并在松开时自己切换 ExpandDrop：视觉不变，只把识别区放宽到
    /// 与控件等高（约 30 DIP）并容忍抖动。
    /// shortcut: 箭头带内的所有左键都归这里，现有 Select 没用到 CloseIcon/SuffixClick；
    /// 以后右侧要放独立可点图标时得先把它从这条带里排除。
    /// </summary>
    internal sealed class SelectHitArea : IMessageFilter
    {
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;

        private AntdUI.Select _pending;
        private bool _wasOpen;

        public static void Install() => Application.AddMessageFilter(new SelectHitArea());

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg == WM_LBUTTONDOWN)
            {
                _pending = null;
                if (Control.FromHandle(m.HWnd) is not AntdUI.Select select) return false;
                if (!InArrow(select, PointIn(m))) return false;
                _pending = select;
                _wasOpen = select.ExpandDrop;
                // 吞掉了按下，等价动作自己做（激活窗体 + 拿焦点，键盘仍能操作下拉）
                select.Focus();
                return true;
            }
            if (m.Msg != WM_LBUTTONUP || _pending == null) return false;
            AntdUI.Select target = _pending;
            _pending = null;
            if (m.HWnd != target.Handle) return false;
            if (!InArrow(target, PointIn(m))) return false;
            bool open = !_wasOpen;
            // 弹出层在消息过滤器里同步 Show 不安全，推到消息循环下一轮
            if (target.IsHandleCreated)
                target.BeginInvoke(() =>
                {
                    if (!target.IsDisposed) target.ExpandDrop = open;
                });
            return true;
        }

        /// <summary>按下/松开点的控件内坐标（WM_LBUTTON* 的 lParam 是 16 位有符号坐标）。</summary>
        private static Point PointIn(Message m)
        {
            int x = (short)((long)m.LParam & 0xFFFF);
            int y = (short)(((long)m.LParam >> 16) & 0xFFFF);
            return new Point(x, y);
        }

        /// <summary>右侧箭头带：宽度取控件高与 24 DIP 的较大值，最多到控件宽度。</summary>
        private static bool InArrow(AntdUI.Select select, Point p)
        {
            Size size = select.ClientSize;
            if (p.X < 0 || p.Y < 0 || p.X >= size.Width || p.Y >= size.Height) return false;
            int band = Math.Min(size.Width, Math.Max(size.Height, (int)(24 * select.DeviceDpi / 96f)));
            return p.X >= size.Width - band;
        }
    }
}
