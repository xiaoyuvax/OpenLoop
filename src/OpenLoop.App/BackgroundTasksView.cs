using OpenLoop.Core.Tools.Builtin;

namespace OpenLoop.App
{
    /// <summary>
    /// 侧栏「后台」页：宿主后台命令（Shell background=true）的明细——
    /// 转圈图标 + 已跑时长（本地时钟每拍现算）、命令内容、日志路径（点开进右侧「文件」页）。
    /// 明细由快照推送（<see cref="SetTasks"/>）；时长与转圈不等下一次快照。
    /// </summary>
    internal sealed class BackgroundTasksView : UserControl
    {
        private readonly FlowLayoutPanel _flow;
        private readonly Label _empty;
        private readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
        private readonly List<Row> _rows = [];
        private string _sig = "";

        /// <summary>点日志路径：宿主把它送进「文件」页（与聊天区链接同一套分流）。</summary>
        public Action<string> OpenLog { get; set; }

        /// <summary>右键「强制结束」：宿主杀进程树并作为宿主消息告知会话。</summary>
        public Action<BackgroundTaskView> KillTask { get; set; }

        /// <summary>还有命令在跑：侧栏闲置回收据此延后，别把正在跑的明细页收掉。</summary>
        public bool HasTasks => _rows.Count > 0;

        private sealed class Row
        {
            public Panel Panel;
            public Label Status;
            public Spinner Spinner;
            public BackgroundTaskView Task;
        }

        public BackgroundTasksView()
        {
            BackColor = UiStyle.Surface;
            _flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(0)
            };
            _flow.SizeChanged += (_, _) => SizeRows();
            _empty = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = UiStyle.Muted,
                Font = new Font("Microsoft YaHei UI", 9F),
                Text = Localization.T("没有后台命令")
            };
            // 「没有」提示盖住列表；有任务时藏起来，列表才可见
            Controls.Add(_flow);
            Controls.Add(_empty);
            _tick.Tick += (_, _) => OnTick();
        }

        /// <summary>快照推送入口：任务集合不变时只换数据，时长与转圈由本地计时器推进。</summary>
        public void SetTasks(IReadOnlyList<BackgroundTaskView> tasks)
        {
            tasks ??= [];
            string sig = string.Join("|", tasks.Select(x => (x?.Label ?? "") + "#" + x?.Pid + "#" + x?.TimedOut));
            if (sig != _sig)
            {
                _sig = sig;
                _rows.Clear();
                _flow.SuspendLayout();
                _flow.Controls.Clear();
                foreach (var task in tasks) _rows.Add(AddRow(task));
                _flow.ResumeLayout();
                SizeRows();
                _empty.Visible = tasks.Count == 0;
                _flow.Visible = tasks.Count > 0;
            }
            foreach (var row in _rows) row.Status.Text = StatusText(row.Task);
            if (_rows.Count > 0)
            {
                if (!_tick.Enabled) _tick.Start();
            }
            else if (_tick.Enabled) _tick.Stop();
        }

        /// <summary>每拍推进秒数与转圈：时长每秒都在涨，任务结束前一直转。</summary>
        private void OnTick()
        {
            if (_rows.Count == 0)
            {
                _tick.Stop();
                return;
            }
            // 侧栏没停在这一页：不白转，切回来下一拍就对上
            if (!Visible) return;
            foreach (var row in _rows)
            {
                row.Spinner.Step();
                string text = StatusText(row.Task);
                if (!string.Equals(row.Status.Text, text, StringComparison.Ordinal)) row.Status.Text = text;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tick.Stop();
                _tick.Dispose();
            }
            base.Dispose(disposing);
        }

        private Row AddRow(BackgroundTaskView task)
        {
            int pad = Dip(8);
            var panel = new Panel
            {
                BackColor = UiStyle.Page,
                Width = RowWidth(),
                Height = Dip(96),
                Margin = new Padding(0, 0, 0, Dip(6))
            };
            var spinner = new Spinner
            {
                Size = new Size(Dip(16), Dip(16)),
                Location = new Point(pad, Dip(8)),
                TimedOut = task?.TimedOut == true
            };
            var status = Line("", pad + Dip(22), Dip(4), Dip(24), task?.TimedOut == true ? UiStyle.Error : UiStyle.Text);
            var command = Line(Localization.T(task?.Label ?? ""), pad, Dip(30), Dip(36), UiStyle.Text);
            command.TextAlign = ContentAlignment.TopLeft;
            panel.Controls.Add(spinner);
            panel.Controls.Add(status);
            panel.Controls.Add(command);
            // 内部工具（协作监测）没有日志路径，也不给「强制结束」：没进程可杀，点了只会报错
            if (task?.Internal != true)
            {
                var log = Line(task?.LogPath ?? "", pad, Dip(70), Dip(20), UiStyle.Accent);
                log.Cursor = Cursors.Hand;
                log.Click += (_, _) =>
                {
                    string path = task?.LogPath;
                    if (!string.IsNullOrWhiteSpace(path)) OpenLog?.Invoke(path);
                };
                panel.Controls.Add(log);
                panel.ContextMenuStrip = RowMenu(task);
            }
            _flow.Controls.Add(panel);
            return new Row { Panel = panel, Status = status, Spinner = spinner, Task = task };
        }

        /// <summary>后台条目右键菜单：目前只有「强制结束」（杀进程树 + 宿主消息告知会话）。</summary>
        private ContextMenuStrip RowMenu(BackgroundTaskView task)
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false };
            var item = new ToolStripMenuItem(Localization.T("强制结束"));
            item.Click += (_, _) => KillTask?.Invoke(task);
            menu.Items.Add(item);
            menu.Closed += (_, _) =>
            {
                if (IsDisposed || !IsHandleCreated) menu.Dispose();
                else BeginInvoke(new Action(menu.Dispose));
            };
            return menu;
        }

        private Label Line(string text, int x, int y, int height, Color fore) => new()
        {
            AutoSize = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Location = new Point(x, y),
            Size = new Size(Math.Max(Dip(80), RowWidth() - x - Dip(8)), height),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
            ForeColor = fore,
            Font = new Font("Microsoft YaHei UI", 9F),
            Text = text
        };

        private int RowWidth() => Math.Max(Dip(120), _flow.ClientSize.Width - Dip(20));

        private void SizeRows()
        {
            int width = RowWidth();
            foreach (var row in _rows) row.Panel.Width = width;
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private static string StatusText(BackgroundTaskView task)
        {
            long ms = task?.StartedAtMs > 0
                ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - task.StartedAtMs
                : task?.ElapsedMs ?? 0;
            string elapsed = Duration(Math.Max(0, ms));
            return task?.TimedOut == true
                ? string.Format(Localization.T("已超时仍在运行 · 已跑 {0}（阈值 {1} 秒）"), elapsed, task.TimeoutSeconds)
                : string.Format(Localization.T("运行中 · 已跑 {0}"), elapsed);
        }

        /// <summary>计时器样子（00:12 / 1:02:03），让用户一眼看出在涨。</summary>
        private static string Duration(long ms)
        {
            long total = ms / 1000;
            long hours = total / 3600;
            long minutes = total % 3600 / 60;
            long seconds = total % 60;
            return hours > 0
                ? string.Format("{0}:{1:00}:{2:00}", hours, minutes, seconds)
                : string.Format("{0:00}:{1:00}", minutes, seconds);
        }

        /// <summary>转圈图标：外圈淡色底环 + 一段橙色弧，每拍转一格（与标签页「等待回调」同一颗橙色）。</summary>
        private sealed class Spinner : Control
        {
            private int _angle;

            public bool TimedOut { get; init; }

            public Spinner()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            public void Step()
            {
                _angle = (_angle + 30) % 360;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int width = Math.Max(2, (int)Math.Round(3 * DeviceDpi / 96.0));
                var rect = new Rectangle(width / 2, width / 2, Width - width - 1, Height - width - 1);
                using var track = new Pen(Color.FromArgb(90, UiStyle.Muted), width);
                using var arc = new Pen(TimedOut ? UiStyle.Error : UiStyle.Wait, width) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
                g.DrawEllipse(track, rect);
                g.DrawArc(arc, rect, _angle, 100);
            }
        }
    }
}
