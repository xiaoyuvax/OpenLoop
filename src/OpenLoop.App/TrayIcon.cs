using System.Drawing;

namespace OpenLoop.App
{
    /// <summary>
    /// 托盘图标（docs/DESIGN-BOT-MODE.md §2.7）：正式壳与 Bot 壳共用。
    ///
    /// 行为约定：
    /// - 关窗（X / Alt+F4 / 任务栏）= 隐藏，不是退出；退出走主菜单或托盘右键「退出」；
    /// - 双击显示并激活主窗口；
    /// - 图标加状态点：空闲 / 运行中 / 失败；
    /// - 首次隐藏弹一次气泡提示（每进程一次，别反复打扰）。
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly Control _owner;
        private Form _menuForm;
        private readonly Icon _base;
        private readonly Icon _running;
        private readonly Icon _failed;
        private bool _hiddenHintShown;
        private bool _disposed;

        /// <param name="botMode">Bot 壳：菜单里没有「新建会话」。</param>
        /// <param name="title">托盘提示（正式壳 = OpenLoop，Bot = OpenLoop Bot &lt;名字&gt;）。</param>
        public TrayIcon(Control owner, bool botMode, string title, Action show, Action exit,
            Action newSession = null, Action rescanSkills = null, Action openWorkspace = null,
            Action openLogs = null)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _show = show;
            _exit = exit;
            _newSession = newSession;
            _rescanSkills = rescanSkills;
            _openWorkspace = openWorkspace;
            _openLogs = openLogs;
            _botMode = botMode;
            _base = LoadBaseIcon(botMode);
            _running = LoadBaseIcon(botMode);
            _failed = LoadBaseIcon(botMode);

            string tip = string.IsNullOrWhiteSpace(title) ? "OpenLoop" : title;
            _icon = new NotifyIcon
            {
                Icon = _base,
                Text = Clip(tip),
                Visible = true,
            };
            _icon.DoubleClick += (_, _) => show?.Invoke();
            _icon.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Right) ShowMenuAtCursor();
            };
        }

        /// <summary>托盘右键菜单用 AntdUI 菜单（圆角/主题一致），但不用它强制 TopMost=true 的托盘重载：
        /// 那个重载把 CloseMode 设成 Leave，全局鼠标钩子在菜单刚显示、指针还在任务栏（菜单外）时就把它关掉。
        /// 这里按普通右键菜单构造（CloseMode.Click：点菜单外才关），显示后再自己置顶。</summary>
        private void ShowMenuAtCursor()
        {
            if (_disposed || _owner.IsDisposed) return;
            if (_menuForm != null && !_menuForm.IsDisposed && _menuForm.Visible) _menuForm.Close();

            var config = new AntdUI.ContextMenuStrip.Config(_owner, item =>
            {
                switch (item?.ID)
                {
                    case "show": _show?.Invoke(); break;
                    case "new-session": _newSession?.Invoke(); break;
                    case "rescan": _rescanSkills?.Invoke(); break;
                    case "workspace": _openWorkspace?.Invoke(); break;
                    case "logs": _openLogs?.Invoke(); break;
                    case "exit": _exit?.Invoke(); break;
                }
            }, BuildMenu(_botMode))
            {
                Align = AntdUI.TAlign.TL,
                TopMost = true,
            };
            Form form = AntdUI.ContextMenuStrip.open(config);
            if (form == null) return;
            // 托盘重载（TopMost=true）把 CloseMode 设成 Leave：鼠标刚离开菜单矩形（指针还在任务栏上）就被鼠标钩子关掉。
            // 这里改成普通右键菜单的 Click|NoControl：只在下一次在菜单外按下鼠标时才关。
            if (form is AntdUI.ILayeredForm layered)
                layered.CloseMode = AntdUI.CloseMode.Click | AntdUI.CloseMode.NoControl;
            _menuForm = form;
            form.FormClosed += (_, _) => { if (ReferenceEquals(_menuForm, form)) _menuForm = null; };
        }

        private readonly Action _show;
        private readonly Action _exit;
        private readonly Action _newSession;
        private readonly Action _rescanSkills;
        private readonly Action _openWorkspace;
        private readonly Action _openLogs;
        private readonly bool _botMode;

        private AntdUI.IContextMenuStripItem[] BuildMenu(bool botMode)
        {
            var menu = new System.Collections.Generic.List<AntdUI.IContextMenuStripItem>
            {
                new AntdUI.ContextMenuStripItem(Localization.T("显示主窗口")) { ID = "show" }
            };
            if (!botMode && _newSession != null)
                menu.Add(new AntdUI.ContextMenuStripItem(Localization.T("MenuNewSession")) { ID = "new-session" });
            if (botMode && _rescanSkills != null)
                menu.Add(new AntdUI.ContextMenuStripItem(Localization.T("重扫技能")) { ID = "rescan" });
            if (_openWorkspace != null)
                menu.Add(new AntdUI.ContextMenuStripItem(Localization.T("打开工作区目录")) { ID = "workspace" });
            if (_openLogs != null)
                menu.Add(new AntdUI.ContextMenuStripItem(Localization.T("日志目录")) { ID = "logs" });
            menu.Add(new AntdUI.ContextMenuStripItemDivider());
            menu.Add(new AntdUI.ContextMenuStripItem(Localization.T("MenuExit")) { ID = "exit" });
            return menu.ToArray();
        }

        /// <summary>按会话状态更新托盘提示与图标（空闲 / 运行中 / 失败）。</summary>
        public void UpdateState(string state, bool failed, string title)
        {
            if (_disposed) return;
            string suffix = failed ? Localization.T("失败")
                : string.Equals(state, "running", StringComparison.OrdinalIgnoreCase) ? Localization.T("运行中")
                : "";
            string tip = string.IsNullOrWhiteSpace(title) ? "OpenLoop" : title;
            if (suffix.Length > 0) tip += " · " + suffix;
            _icon.Text = Clip(tip);
            _icon.Icon = failed ? _failed : string.Equals(state, "running", StringComparison.OrdinalIgnoreCase) ? _running : _base;
        }

        /// <summary>首次隐藏提示一次：让用户知道窗口只是收起来了、怎么退。</summary>
        public void HintHidden()
        {
            if (_disposed || _hiddenHintShown) return;
            _hiddenHintShown = true;
            try
            {
                _icon.ShowBalloonTip(3000, _icon.Text,
                    Localization.T("已缩到托盘：双击图标显示窗口，右键菜单可退出。"),
                    ToolTipIcon.Info);
            }
            catch
            {
                // 托盘气泡在某些会话（无通知中心）下不支持：忽略
            }
        }

        private static Icon LoadBaseIcon(bool botMode)
        {
            string[] names = botMode
                ? ["OpenLoop.App.bot.ico", "OpenLoop.App.app.ico"]
                : ["OpenLoop.App.app.ico"];
            foreach (var name in names)
            {
                try
                {
                    using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream(name);
                    if (stream != null) return new Icon(stream);
                }
                catch
                {
                }
            }
            return SystemIcons.Application;
        }

        /// <summary>NotifyIcon.Text 上限 63 字符，超了会抛。</summary>
        private static string Clip(string text)
            => string.IsNullOrEmpty(text) ? "OpenLoop" : text.Length <= 63 ? text : text[..60] + "…";

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                // 先隐藏再 Dispose：否则托盘里会留下一个点不动的幽灵图标
                _icon.Visible = false;
                if (_menuForm != null && !_menuForm.IsDisposed) _menuForm.Close();
                _menuForm = null;
                _icon.Dispose();
            }
            catch
            {
            }
        }
    }
}
