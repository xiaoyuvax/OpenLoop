using OpenLoop.Core.Tools.Builtin;

namespace OpenLoop.App
{
    /// <summary>
    /// 侧栏「后台」页：宿主后台命令（Shell background=true）的明细——
    /// 标签、状态（运行中 / 已超时仍在跑）、已跑时长、日志路径（点开进右侧「文件」页）。
    /// 明细由快照推送（<see cref="SetTasks"/>），时长按本地时钟现算，不必等下一次快照。
    /// </summary>
    internal sealed class BackgroundTasksView : UserControl
    {
        private readonly FlowLayoutPanel _flow;
        private readonly Label _empty;
        private readonly List<(Panel Panel, Label Status)> _rows = [];
        private string _sig = "";

        /// <summary>点日志路径：宿主把它送进「文件」页（与聊天区链接同一套分流）。</summary>
        public Action<string> OpenLog { get; set; }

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
        }

        /// <summary>快照推送入口：任务集合不变时只刷新时长，避免每 3 秒重建控件。</summary>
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
            for (int i = 0; i < _rows.Count && i < tasks.Count; i++)
                _rows[i].Status.Text = StatusText(tasks[i]);
        }

        private (Panel, Label) AddRow(BackgroundTaskView task)
        {
            int pad = Dip(8);
            var panel = new Panel
            {
                BackColor = UiStyle.Page,
                Width = RowWidth(),
                Height = Dip(74),
                Margin = new Padding(0, 0, 0, Dip(6))
            };
            var title = Line(task?.Label ?? "", pad, Dip(4), Dip(22), UiStyle.Text);
            var status = Line("", pad, Dip(26), Dip(20), task?.TimedOut == true ? UiStyle.Error : UiStyle.Muted);
            var log = Line(task?.LogPath ?? "", pad, Dip(46), Dip(20), UiStyle.Accent);
            log.Cursor = Cursors.Hand;
            log.Click += (_, _) =>
            {
                string path = task?.LogPath;
                if (!string.IsNullOrWhiteSpace(path)) OpenLog?.Invoke(path);
            };
            panel.Controls.Add(title);
            panel.Controls.Add(status);
            panel.Controls.Add(log);
            _flow.Controls.Add(panel);
            return (panel, status);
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
            foreach (var (panel, _) in _rows) panel.Width = width;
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

        private static string Duration(long ms)
        {
            long total = ms / 1000;
            long hours = total / 3600;
            long minutes = total % 3600 / 60;
            long seconds = total % 60;
            if (hours > 0) return string.Format(Localization.T("{0} 小时 {1} 分"), hours, minutes);
            if (minutes > 0) return string.Format(Localization.T("{0} 分 {1} 秒"), minutes, seconds);
            return string.Format(Localization.T("{0} 秒"), seconds);
        }
    }
}
