using System.Runtime.InteropServices;

namespace OpenLoop.App
{
    /// <summary>
    /// 浏览器锁定的补充一层：吞掉发到 WebView2 宿主窗口（本进程内）的鼠标/键盘消息。
    /// 真正拦住用户的是页面里的输入吞噬器（<see cref="BrowserInputLock"/>）：Chromium 的鼠标/键盘
    /// 由 msedgewebview2.exe 自己的窗口接收，不经过本进程的消息泵，这个过滤器根本看不到（实测锁定后
    /// 用户照常能点、能敲）。WinForms 的 Enabled=false 同样管不到原生子窗口，透明覆盖层又会盖住页面显示。
    /// </summary>
    internal sealed class BrowserLockFilter : IMessageFilter
    {
        private const int WmMouseFirst = 0x0200;   // WM_MOUSEMOVE
        private const int WmMouseLast = 0x020E;    // WM_MOUSEHWHEEL（含滚轮 0x020A）
        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmChar = 0x0102;
        private const int WmSysChar = 0x0103;
        private const int WmSysKeyDown = 0x0104;
        private const int WmSysKeyUp = 0x0105;

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

        private static readonly BrowserLockFilter Filter = new();
        private static bool _installed;
        private readonly HashSet<BrowserView> _locked = new();

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            Application.AddMessageFilter(Filter);
        }

        /// <summary>锁定状态变化时更新集合：只留锁定的实例，平时集合为空、过滤几乎零开销。</summary>
        public static void SetLocked(BrowserView view, bool locked)
        {
            lock (Filter._locked)
            {
                if (locked) Filter._locked.Add(view);
                else Filter._locked.Remove(view);
            }
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.HWnd == IntPtr.Zero) return false;
            int msg = m.Msg;
            bool mouse = msg >= WmMouseFirst && msg <= WmMouseLast;
            bool key = msg is WmKeyDown or WmKeyUp or WmChar or WmSysChar or WmSysKeyDown or WmSysKeyUp;
            if (!mouse && !key) return false;

            lock (_locked)
            {
                if (_locked.Count == 0) return false;
                foreach (var view in _locked)
                {
                    IntPtr web = view.WebHandle;
                    if (web == IntPtr.Zero) continue;
                    // 消息确实发给网页窗口：锁定时吞掉（句柄判断与页面可见与否无关）
                    if (m.HWnd == web || IsChild(web, m.HWnd))
                        return true;
                    // 按屏幕坐标兜底只适用于网页真的摆在屏幕上的时候。网页页被收起/切走后
                    // WebView2 句柄和矩形都还在、锁定集合也没清，若继续按坐标吞，
                    // 会把详情页 / harness 页同位置的点击一起吃掉。
                    if (mouse && (view.Visible || view.IsUndocked)
                        && view.WebScreenRect.Contains(Cursor.Position))
                        return true;
                }
            }
            return false;
        }
    }
}
