using System.Runtime.InteropServices;

namespace OpenLoop.App
{
    /// <summary>
    /// 带控制盒的窗口统一在系统菜单（标题栏右键 / Alt+Space）末尾挂一条「改进此页」。
    /// 接线只有这一份：消息循环空闲时扫 Application.OpenForms 补挂，窗体不必各自复制菜单代码。
    /// 主窗体是无标题栏的自绘壳（自带顶栏按钮，没有系统菜单），直接跳过。
    /// 只追加菜单项、用消息过滤器认命令，**不接管窗口过程**：NativeWindow.AssignHandle 会把
    /// 窗体自己的 WndProc 顶掉（WM_SETCURSOR 没人处理，鼠标指针在等待与手形之间乱跳、像在反复加载）。
    /// </summary>
    internal sealed class SystemMenuImprove : IMessageFilter
    {
        private const int WmSysCommand = 0x0112;
        private const int MfString = 0x0000;
        private const int MfSeparator = 0x0800;
        private const int CommandId = 0x1000;   // 应用自定义命令：系统命令都在 0xF000 以上

        [DllImport("user32.dll")]
        private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool revert);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenu(IntPtr hMenu, int flags, IntPtr id, string text);

        /// <summary>已挂过的窗体 → 挂接时的句柄；句柄变了（重建后系统菜单会复原）就重挂。</summary>
        private static readonly Dictionary<Form, IntPtr> Appended = new();

        private static readonly SystemMenuImprove Filter = new();
        private static bool _installed;

        /// <summary>装上空闲扫描（幂等）：正式壳与 Bot 壳入口各调一次，之后新开的窗体自动补挂。</summary>
        internal static void Install()
        {
            if (_installed) return;
            _installed = true;
            Application.AddMessageFilter(Filter);
            Application.Idle += (_, _) => Sync();
            Sync();
        }

        private static void Sync()
        {
            var seen = new HashSet<Form>();
            foreach (Form form in Application.OpenForms)
            {
                if (form is MainForm || !form.ControlBox || form.FormBorderStyle == FormBorderStyle.None) continue;
                if (!form.IsHandleCreated) continue;
                IntPtr hwnd = form.Handle;
                if (Appended.TryGetValue(form, out var bound) && bound == hwnd) continue;
                IntPtr menu = GetSystemMenu(hwnd, false);
                if (menu == IntPtr.Zero) continue;
                AppendMenu(menu, MfSeparator, IntPtr.Zero, null);
                AppendMenu(menu, MfString, (IntPtr)CommandId, Localization.T("MenuImprovePage"));
                Appended[form] = hwnd;
                seen.Add(form);
            }
            // 关掉的窗体不留引用（空闲扫描会反复进来，顺手清掉）
            foreach (var form in Appended.Keys.ToList())
                if (!seen.Contains(form) && (!form.IsHandleCreated || Appended[form] != form.Handle))
                    Appended.Remove(form);
        }

        bool IMessageFilter.PreFilterMessage(ref Message m)
        {
            if (m.Msg != WmSysCommand || ((int)m.WParam & 0xFFF0) != CommandId) return false;
            Form owner = null;
            foreach (var pair in Appended)
            {
                if (pair.Key.IsHandleCreated && pair.Key.Handle == m.HWnd)
                {
                    owner = pair.Key;
                    break;
                }
            }
            if (owner == null) return false;
            // 不在消息过滤器里弹模态框：排到消息循环下一轮
            owner.BeginInvoke(new Action(() => Improve(owner)));
            return true;
        }

        /// <summary>系统菜单入口的描述按窗体类型与标题定位源码；具体页签的细化描述仍走各页已有的按钮入口。</summary>
        private static void Improve(Form form)
        {
            if (form.IsDisposed) return;
            var main = form.Owner as MainForm ?? Application.OpenForms.OfType<MainForm>().FirstOrDefault();
            if (main == null || main.IsDisposed) return;
            string type = form.GetType().Name;
            string name = string.IsNullOrWhiteSpace(form.Text) ? type : form.Text;
            main.OpenImproveSession("窗体", name, type, $"{type}（{name}）", "");
        }
    }
}
