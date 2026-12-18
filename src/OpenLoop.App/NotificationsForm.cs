namespace OpenLoop.App
{
    /// <summary>通知记录：按时间列成表格（时间 / 级别 / 来源会话 / 标题 / 消息）；双击或右键菜单回到来源会话。</summary>
    internal sealed partial class NotificationsForm : Form
    {
        /// <summary>WS_EX_COMPOSITED：整窗离屏合成后再显示，消除 showing 白块（无 ChatFlow/WebView2，无兼容副作用；非反射 AOT 安全）。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED
                return cp;
            }
        }

        private static NotificationsForm _open;

        private readonly List<NotificationRow> _rows = [];
        private int _hoverRow = -1;

        public static void ShowLog(IWin32Window owner)
        {
            if (_open != null && !_open.IsDisposed)
            {
                WindowFocus.ShowOrActivate(_open, owner);
                return;
            }
            var form = new NotificationsForm();
            _open = form;
            form.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_open, form)) _open = null;
            };
            if (owner is Form parent && !parent.IsDisposed) form.Show(parent);
            else form.Show();
        }

        public NotificationsForm()
        {
            InitializeComponent();
            Icon = UiIcons.App;
            _table.CellHover += (_, e) => _hoverRow = (e?.RowIndex ?? 0) - 1;
            _table.CellDoubleClick += OnCellDoubleClick;
            _table.MouseUp += OnTableMouseUp;
            NotificationLog.Changed += RefreshLog;
            RefreshLog();
        }

        private void RefreshLog()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(RefreshLog)); }
                catch (ObjectDisposedException) { }
                return;
            }

            var entries = NotificationLog.Snapshot();
            _rows.Clear();
            // 新的在上：通知随时会追加，倒序看不用滚到底
            for (int i = entries.Length - 1; i >= 0; i--)
            {
                var entry = entries[i];
                _rows.Add(new NotificationRow
                {
                    Time = entry.At.ToString("yyyy-MM-dd HH:mm:ss"),
                    Level = Localization.T(entry.Error ? "NotificationLevelError" : "NotificationLevelInfo"),
                    Source = string.IsNullOrWhiteSpace(entry.Source) ? "—" : entry.Source,
                    Title = entry.Title,
                    Text = entry.Text,
                    Open = entry.Open
                });
            }
            _table.DataSource = null;
            _table.DataSource = _rows;
        }

        private NotificationRow RowAt(int index)
            => index >= 0 && index < _rows.Count ? _rows[index] : null;

        private void OnCellDoubleClick(object sender, AntdUI.TableClickEventArgs e)
            => OpenSource(RowAt((e?.RowIndex ?? 0) - 1));

        /// <summary>双击或右键「打开来源会话」：会话页关掉了由宿主重新挂上（来源已删则什么都不做）。</summary>
        private static void OpenSource(NotificationRow row)
        {
            if (row?.Open == null) return;
            try { row.Open(); }
            catch (Exception ex) { OpenLoop.Service.Logging.AppLog.Warn("打开通知来源会话失败：" + ex.Message); }
        }

        /// <summary>AntdUI 的 Table 没有右键事件，用悬浮行定位（与 LoopAppView 同一做法）。</summary>
        private void OnTableMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var row = RowAt(_hoverRow);
            if (row == null) return;

            var items = new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localization.T("NotificationOpenSource")) { ID = "open", Enabled = row.Open != null },
                new AntdUI.ContextMenuStripItem(Localization.T("复制")) { ID = "copy" }
            };
            AntdUI.ContextMenuStrip.open(_table, item => OnRowMenu(row, item?.ID), items);
        }

        private void OnRowMenu(NotificationRow row, string id)
        {
            switch (id)
            {
                case "open": OpenSource(row); break;
                case "copy": Copy(row); break;
            }
        }

        private static void Copy(NotificationRow row)
        {
            try
            {
                Clipboard.SetText(string.Join("\t", row.Time, row.Level, row.Source, row.Title, row.Text));
            }
            catch (Exception ex) { OpenLoop.Service.Logging.AppLog.Warn("复制通知失败：" + ex.Message); }
        }

        private void OnClear(object sender, EventArgs e) => NotificationLog.Clear();

        private void OnClose(object sender, EventArgs e) => Close();

        private sealed class NotificationRow
        {
            public string Time { get; init; }
            public string Level { get; init; }
            public string Source { get; init; }
            public string Title { get; init; }
            public string Text { get; init; }
            public Func<bool> Open { get; init; }
        }
    }
}
