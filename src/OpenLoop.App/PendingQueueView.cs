using OpenLoop.Service.Pending;
using System.Text;

namespace OpenLoop.App
{
    /// <summary>
    /// 输入框上方的待发送队列：每行「模式 + 文本 + 编辑/删除/立即」。
    /// 只管显示与交互，什么时候发送由宿主决定（Worker 会话等轮次，Loop 会话等 step）。
    /// </summary>
    public partial class PendingQueueView : UserControl
    {
        private PendingQueue _queue;
        private IReadOnlyList<(string Text, int Index)> _agentNotes = [];

        /// <summary>上次建行时的内容指纹：宿主高频 Sync 而内容没变就跳过重建。</summary>
        private string _syncSignature;

        public PendingQueueView()
        {
            InitializeComponent();
            // 队列行按内容整体重建：双缓冲，避免重建过程中闪白
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            UpdateStyles();
            _list.SizeChanged += (_, _) => FitRows();
        }

        /// <summary>
        /// agent 自动插入的消息（协作监测汇报 / 宿主提示）：由 A 的队列提供，本机只显示不拥有，
        /// 所以只有「立即发送」（让 A 立刻发并打断本轮）与「删除」，没有编辑/模式切换；
        /// Index 是它在 A 队列里的位置。
        /// </summary>
        public void SetAgentNotes(IReadOnlyList<(string Text, int Index)> notes)
        {
            _agentNotes = notes ?? [];
            Sync();
        }

        /// <summary>点了自动行上的「删除」：宿主去 A 的队列里移除第 Index 条。</summary>
        public event Action<int> AgentNoteRemoved;

        /// <summary>点了自动行上的「立即发送」：宿主让 A 立刻发出第 Index 条并打断当前轮。</summary>
        public event Action<int> AgentNoteSendNow;

        /// <summary>点了「编辑」：宿主把文本放回输入框，并把发送按钮改成「保存」。</summary>
        public event Action<PendingItem> EditRequested;

        /// <summary>点了「立即」：模式已经切换；变成「立即」时宿主去打断当前轮。</summary>
        public event Action<PendingItem> ImmediateRequested;

        /// <summary>点了「立即发送」（纸飞机）：这条消息立刻发出并打断当前轮。</summary>
        public event Action<PendingItem> SendNowRequested;

        /// <summary>点了「删除」：宿主如果正在编辑这一条，要退出编辑态。</summary>
        public event Action<PendingItem> Removed;

        public int Count => _queue?.Count ?? 0;

        public void Bind(PendingQueue queue)
        {
            _queue = queue;
            _syncSignature = null;   // 换了队列：下一次 Sync 必须重建
            Sync();
        }

        /// <summary>队列内容变了就重建行；可见性与高度跟着条数走。</summary>
        public void Sync()
        {
            if (IsDisposed) return;

            // 宿主每 250ms 把 A 的快照并进来一次：内容没变就别重建行，否则队列栏一直闪
            string signature = Signature();
            if (signature == _syncSignature) return;
            _syncSignature = signature;

            SuspendLayout();
            _list.SuspendLayout();
            try
            {
                while (_list.Controls.Count > 0)
                {
                    var old = _list.Controls[0];
                    _list.Controls.RemoveAt(0);
                    // 行按钮的 Click 正在执行时销毁会崩，延后一拍
                    if (IsHandleCreated) BeginInvoke(new Action(old.Dispose));
                    else old.Dispose();
                }

                int count = _queue?.Count ?? 0;
                _lblCount.Text = string.Format(Localization.T("PendingCount"), count);
                // agent 自动插入的排在前面：用户一眼看出哪些不是自己敲的
                foreach (var note in _agentNotes)
                    _list.Controls.Add(CreateNoteRow(note.Text, note.Index));
                if (_queue != null)
                    foreach (var item in _queue.Items)
                        _list.Controls.Add(CreateRow(item));

                // 最多露出 4 行，其余滚动
                int rows = count + _agentNotes.Count;
                Height = rows == 0 ? 0 : Dip(30) + Math.Min(rows, 4) * Dip(28) + Dip(6);
                Visible = rows > 0;
                FitRows();
            }
            finally
            {
                _list.ResumeLayout(true);
                ResumeLayout(true);
            }
        }

        /// <summary>队列栏要显示的内容指纹：条数、自动汇报文本、每条的模式/来源/附件/正文。</summary>
        private string Signature()
        {
            var sb = new StringBuilder();
            sb.Append(_queue?.Count ?? 0).Append('|').Append(_agentNotes.Count).Append('|');
            foreach (var note in _agentNotes)
                sb.Append(note.Index).Append(':').Append(note.Text).Append('\u001F');
            if (_queue != null)
                foreach (var item in _queue.Items)
                    sb.Append(item.Auto ? 'a' : 'u')
                        .Append(item.Immediate ? 'i' : 'w')
                        .Append(item.Attachments.Count).Append(':')
                        .Append(item.Text).Append('\u001F');
            return sb.ToString();
        }

        /// <summary>agent 自动插入的一行：特殊底色 + 自动图标，只给「删除」（条目归 A 的队列所有）。</summary>
        private Control CreateNoteRow(string text, int index)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                Height = Dip(24),
                Margin = new Padding(0, 0, 0, Dip(4)),
                BackColor = UiStyle.AutoInsertBack,
                Padding = new Padding(Dip(8), 0, Dip(2), 0)
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var tag = AutoIcon();

            string line = (text ?? "").Replace("\r", " ").Replace("\n", " ");
            var label = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                TextMultiLine = false,
                ShowTooltip = false,
                Text = line,
                ForeColor = UiStyle.Text,
                Font = new Font("Segoe UI", 9F),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0)
            };
            _tips.SetToolTip(label, line);

            var sendNow = RowIconButton(UiIcons.SendPlane, Localization.T("立即发送：这条消息立刻发出并打断当前轮"));
            sendNow.Click += (_, _) => AgentNoteSendNow?.Invoke(index);
            var remove = RowIconButton(UiIcons.Trash, Localization.T("删除"));
            remove.Click += (_, _) => AgentNoteRemoved?.Invoke(index);

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                AutoSize = true,
                Margin = new Padding(0)
            };
            actions.Controls.Add(sendNow);
            actions.Controls.Add(remove);

            row.Controls.Add(tag, 0, 0);
            row.Controls.Add(label, 1, 0);
            row.Controls.Add(actions, 2, 0);
            return row;
        }

        private Control CreateRow(PendingItem item)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                Height = Dip(24),
                Margin = new Padding(0, 0, 0, Dip(4)),
                // agent 自动插入的（协作监测汇报）用特殊底色标出，用户敲的仍是普通底色
                BackColor = item.Auto ? UiStyle.AutoInsertBack : UiStyle.Surface,
                Padding = new Padding(Dip(8), 0, Dip(2), 0)
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            // 立即的条目用主题强调色，排队的用暗色 —— 三种配色下都靠 UiStyle 走
            Color tone = item.Immediate ? UiStyle.Accent : UiStyle.Muted;

            // 两个字换成图标：⚡ 插到下一步、🕐 等这一轮返回
            var mode = new AntdUI.Button
            {
                IconSvg = UiIcons.Of(item.Immediate ? UiIcons.Bolt : UiIcons.Clock, tone),
                Ghost = true,
                Type = AntdUI.TTypeMini.Default,
                TabStop = false,
                Radius = 6,
                Width = Dip(26),
                Height = Dip(22),
                Margin = new Padding(0, 0, Dip(6), 0)
            };
            _tips.SetToolTip(mode, item.Immediate
                ? Localization.T("立即：插到下一步（当前轮在下一个 step 前收尾）")
                : Localization.T("等本轮：等这一轮返回（Ctrl+Enter 发送）"));

            // 自动插入的条目没有「立即/等本轮」的选择：位置上放自动图标，说明这条不是用户敲的
            Control lead = item.Auto ? AutoIcon() : mode;

            string line = item.Text.Length > 0 ? item.Text : Localization.T("📎 附件");
            var text = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                TextMultiLine = false,
                ShowTooltip = false,
                Text = line.Replace("\r", " ").Replace("\n", " "),
                ForeColor = tone,
                Font = new Font("Segoe UI", 9F),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0)
            };
            _tips.SetToolTip(text, line);

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                AutoSize = true,
                Margin = new Padding(0)
            };

            // 行内操作全用图标（⚡ 立即 / ✎ 编辑 / 🗑 删除），减少多语种文案同步负担
            var remove = RowIconButton(UiIcons.Trash, Localization.T("删除"));

            // ✈ 立即发送：这条立刻发出并打断当前轮（与 ⚡ 模式切换含义不同）；自动插入的也能立刻发
            var sendNow = RowIconButton(UiIcons.SendPlane, Localization.T("立即发送：这条消息立刻发出并打断当前轮"));
            sendNow.Click += (_, _) => SendNowRequested?.Invoke(item);
            actions.Controls.Add(sendNow);

            // 自动插入的已经自带「立即」语义，不给「立即/等本轮」切换，也不给「编辑」：
            // 编辑会把宿主提示整段带回输入框、覆盖用户正在敲的内容（与 agent note 行、Web 一致，只留 ✈/删除）
            if (!item.Auto)
            {
                var now = RowIconButton(UiIcons.Bolt, item.Immediate
                    ? Localization.T("立即：插到下一步（当前轮在下一个 step 前收尾）")
                    : Localization.T("等本轮：等这一轮返回（Ctrl+Enter 发送）"), primary: item.Immediate);
                now.Click += (_, _) =>
                {
                    if (_queue?.Toggle(item) == null) return;
                    Sync();
                    ImmediateRequested?.Invoke(item);
                };
                actions.Controls.Add(now);
            }
            remove.Click += (_, _) =>
            {
                // 先让宿主按 item 取到 A 队列的 index（本机 Remove 之后 IndexOfQueued 就拿不到了）；
                // 宿主要靠这个 index 调 A 的 /pending 删除，否则下一帧快照会把行补回来（2026-12-09）。
                Removed?.Invoke(item);
                if (_queue?.Remove(item) != true) return;
                Sync();
            };
            actions.Controls.Add(remove);

            // ✎ 编辑：只对用户敲的条目提供（自动插入的宿主消息不可撤回编辑）
            if (!item.Auto)
            {
                var edit = RowIconButton(UiIcons.Edit, Localization.T("编辑"));
                edit.Click += (_, _) => EditRequested?.Invoke(item);
                actions.Controls.Add(edit);
            }

            row.Controls.Add(lead, 0, 0);
            row.Controls.Add(text, 1, 0);
            row.Controls.Add(actions, 2, 0);
            return row;
        }

        /// <summary>自动插入消息的图标：与「立即/等本轮」的图标同一尺寸，左侧对齐。</summary>
        private AntdUI.Button AutoIcon()
        {
            var icon = new AntdUI.Button
            {
                IconSvg = UiIcons.Of(UiIcons.Auto, UiStyle.Accent),
                Ghost = true,
                Type = AntdUI.TTypeMini.Default,
                TabStop = false,
                Radius = 6,
                Width = Dip(26),
                Height = Dip(22),
                Margin = new Padding(0, 0, Dip(6), 0)
            };
            _tips.SetToolTip(icon, Localization.T("自动：agent 插入（立即发送）"));
            return icon;
        }

        /// <summary>队列行的图标按钮：与左侧模式图标同一尺寸，说明放 tooltip（文案仍走 Strings，但不再占行宽）。</summary>
        private AntdUI.Button RowIconButton(string icon, string tip, bool primary = false)
        {
            var btn = new AntdUI.Button
            {
                IconSvg = UiIcons.Of(icon, primary ? UiStyle.Accent : UiStyle.Text),
                Ghost = true,
                Type = primary ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default,
                TabStop = false,
                Radius = 6,
                Width = Dip(26),
                Height = Dip(22),
                Margin = new Padding(Dip(4), 0, 0, 0)
            };
            _tips.SetToolTip(btn, tip);
            return btn;
        }

        private void FitRows()
        {
            int width = Math.Max(Dip(200),
                _list.ClientSize.Width - Dip(4) - SystemInformation.VerticalScrollBarWidth);
            foreach (Control row in _list.Controls)
                row.Width = width;
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);
    }
}
