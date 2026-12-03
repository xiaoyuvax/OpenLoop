using System.Runtime.InteropServices;

namespace OpenLoop.App
{
    /// <summary>
    /// 浏览器锁定时吞掉发往 WebView2 原生窗口的鼠标/键盘消息。
    /// WinForms 的 Enabled=false 管不到 Chromium 的原生子窗口（实测锁定后用户仍能点、能敲）；
    /// 透明覆盖层也不行——WinForms 透明控件只透过父控件、不透过兄弟控件，会把 WebView2 的显示盖掉，
    /// 而用户需要看着 Agent 操作网页。消息过滤不改视觉：页面照常显示；Agent 的 ExecuteScriptAsync
    /// 走 CoreWebView2 API、不经过消息队列，照常注入。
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
                    // 鼠标可能发给 Chromium 的独立窗口，用当前指针位置兜底；键盘只按窗口树判断
                    if (m.HWnd == web || IsChild(web, m.HWnd)
                        || (mouse && view.WebScreenRect.Contains(Cursor.Position)))
                        return true;   // 吞掉：锁定时用户点不到、敲不进网页
                }
            }
            return false;
        }
    }
}
