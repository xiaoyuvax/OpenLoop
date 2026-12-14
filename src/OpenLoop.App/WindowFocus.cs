namespace OpenLoop.App
{
    /// <summary>
    /// 把一个已经开着的窗体摆到用户面前：最小化的先还原，隐藏的先显示，然后置前并激活。
    /// 「点按钮打开某窗」一律走这里——单靠 Activate() 唤不回最小化/隐藏的窗口，
    /// 用户看不见任何变化就会以为按钮失灵；反过来重复 Show() 又会把窗口重新排一遍位置。
    /// </summary>
    internal static class WindowFocus
    {
        /// <summary>显示（必要时）并激活窗体；窗体已销毁时什么都不做。</summary>
        internal static void ShowOrActivate(Form form, IWin32Window owner = null)
        {
            if (form == null || form.IsDisposed) return;

            // 最小化时先还原：还原动作本身也会把窗口带到前台
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;

            if (!form.Visible)
            {
                if (owner is Form parent && !parent.IsDisposed && parent.Visible) form.Show(parent);
                else form.Show();
            }

            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.BringToFront();
            form.Activate();
        }
    }
}
