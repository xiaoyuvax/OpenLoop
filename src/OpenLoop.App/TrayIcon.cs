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
        private readonly ContextMenuStrip _menu;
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
            _menu = BuildMenu(botMode, show, exit, newSession, rescanSkills, openWorkspace, openLogs);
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

        /// <summary>在托盘图标所在的屏幕内定位菜单，避免 WinForms 跨屏边界推算时选错屏幕。</summary>
        private void ShowMenuAtCursor()
        {
            if (_disposed || _owner.IsDisposed) return;
            if (_menu.Visible) return;

            Point cursor = Cursor.Position;
            Rectangle workArea = Screen.FromPoint(cursor).WorkingArea;
            _menu.PerformLayout();
            Size menuSize = _menu.GetPreferredSize(Size.Empty);
            bool left = cursor.X - menuSize.Width >= workArea.Left;
            bool above = cursor.Y - menuSize.Height >= workArea.Top;
            ToolStripDropDownDirection direction = (above, left) switch
            {
                (true, true) => ToolStripDropDownDirection.AboveLeft,
                (true, false) => ToolStripDropDownDirection.AboveRight,
                (false, true) => ToolStripDropDownDirection.BelowLeft,
                _ => ToolStripDropDownDirection.BelowRight
            };

            _menu.Show(cursor, direction);
        }

        private readonly Action _show;
        private readonly Action _exit;
        private readonly Action _newSession;
        private readonly Action _rescanSkills;
        private readonly Action _openWorkspace;
        private readonly Action _openLogs;
        private readonly bool _botMode;

        private ContextMenuStrip BuildMenu(bool botMode, Action show, Action exit, Action newSession,
            Action rescanSkills, Action openWorkspace, Action openLogs)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem(Localization.T("显示主窗口"), null, (_, _) => show?.Invoke()));
            if (!botMode && newSession != null)
                menu.Items.Add(new ToolStripMenuItem(Localization.T("MenuNewSession"), null, (_, _) => newSession()));
            if (botMode && rescanSkills != null)
                menu.Items.Add(new ToolStripMenuItem(Localization.T("重扫技能"), null, (_, _) => rescanSkills()));
            if (openWorkspace != null)
                menu.Items.Add(new ToolStripMenuItem(Localization.T("打开工作区目录"), null, (_, _) => openWorkspace()));
            if (openLogs != null)
                menu.Items.Add(new ToolStripMenuItem(Localization.T("日志目录"), null, (_, _) => openLogs()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(Localization.T("MenuExit"), null, (_, _) => exit?.Invoke()));
            return menu;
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
                _menu.Dispose();
                _icon.Dispose();
            }
            catch
            {
            }
        }
    }
}
