using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text;
using System.Windows.Forms;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 「会话关系图」页：把会话间的衍生关系画成从左到右的森林。
    /// 只画传进来的那些会话（标签栏开着的 ∪ 正在跑的，与表格视图同一口径），边来自 lineage 记录。
    /// 取数与截断在 <see cref="SessionLineageGraph"/>、排版在 <see cref="SessionLineageLayout"/>（都是纯函数、有单测），
    /// 这里只负责画、拖动、缩放与跳转。
    /// 节点位置不落盘：数据变了重排并适配窗口，用户拖过的偏移随这次数据一起清掉。
    /// </summary>
    internal sealed class SessionGraphView : UserControl
    {
        private readonly TableLayoutPanel _bar;
        private readonly AntdUI.Label _lblCount;
        private readonly AntdUI.Label _lblLegend;
        private readonly AntdUI.Label _lblPrivate;
        private readonly AntdUI.Switch _swPrivate;
        private readonly AntdUI.Button _btnFit;
        private readonly AntdUI.Button _btnRefresh;
        private readonly GraphCanvas _canvas;
        private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };

        /// <summary>上一次画出来的图签名：节点集合/角色/标题/边/截断数没变就不重建（重建会重置用户的缩放与位置）。</summary>
        private string _signature;
        /// <summary>画布上当前那份图的签名：页在后台时计数标签跟着更新，画布留到切回前台再按它重建。</summary>
        private string _loadedSignature;
        /// <summary>页是否在前台（SetActive）：后台只更新计数，不重建画布。</summary>
        private bool _active;
        /// <summary>最近一次取数的时间戳：刷新节流用（取数要读 lineage.json）。</summary>
        private int _lastRefreshTick;
        /// <summary>最近一次拉私信的时间戳与在途标记：取数要打两块留言板，不能跟着状态刷新反复来。</summary>
        private int _lastMessageTick;
        private bool _messageLoading;
        /// <summary>最近一张图与最近一批私信：图重排后要用同一批私信重新落位。</summary>
        private LineageGraph _graph;
        private IReadOnlyList<LineageMessage> _messages = [];

        public SessionGraphView()
        {
            SuspendLayout();
            BackColor = UiStyle.Page;
            Padding = new Padding(Dip(12), Dip(10), Dip(12), Dip(10));

            _bar = new TableLayoutPanel { Dock = DockStyle.Top, Height = Dip(34), ColumnCount = 6, RowCount = 1 };
            _bar.ColumnStyles.Clear();
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(62)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(52)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(104)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(96)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(150)));
            _bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            _lblLegend = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = UiStyle.Muted,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = Localization.T("每个衍生关系一种颜色 · 拖动节点可调整 · 滚轮缩放") + "   ·   "
                    + Localization.T("虚线 = 私信") + "   ·   "
                    + Localization.T("关系图类型图例"),
                Margin = new Padding(0)
            };
            _lblPrivate = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = UiStyle.Muted,
                TextAlign = ContentAlignment.MiddleRight,
                Text = Localization.T("显示私信"),
                Margin = new Padding(0, 0, Dip(6), 0)
            };
            _swPrivate = new AntdUI.Switch
            {
                Anchor = AnchorStyles.Left,
                Width = Dip(44),
                Height = Dip(22),
                Checked = true,
                Margin = new Padding(0, Dip(6), Dip(8), Dip(6))
            };
            _btnFit = new AntdUI.Button
            {
                Dock = DockStyle.Fill,
                Ghost = true,
                Radius = 8,
                Text = Localization.T("适应窗口"),
                Margin = new Padding(0, Dip(3), Dip(8), Dip(3))
            };
            _btnRefresh = new AntdUI.Button
            {
                Dock = DockStyle.Fill,
                Ghost = true,
                Radius = 8,
                IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Muted),
                Text = Localization.T("Refresh"),
                Margin = new Padding(0, Dip(3), Dip(8), Dip(3))
            };
            _lblCount = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5F),
                ForeColor = UiStyle.Muted,
                TextAlign = ContentAlignment.MiddleRight,
                Margin = new Padding(0)
            };

            _bar.Controls.Add(_lblLegend, 0, 0);
            _bar.Controls.Add(_lblPrivate, 1, 0);
            _bar.Controls.Add(_swPrivate, 2, 0);
            _bar.Controls.Add(_btnFit, 3, 0);
            _bar.Controls.Add(_btnRefresh, 4, 0);
            _bar.Controls.Add(_lblCount, 5, 0);

            _canvas = new GraphCanvas { Dock = DockStyle.Fill };
            _canvas.OpenRequested += (id, role) => OpenRequested?.Invoke(id, role);
            _canvas.DmRequested += (host, agent, seq) => DmRequested?.Invoke(host, agent, seq);
            _canvas.MenuCommand += (node, cmd) => MenuCommand?.Invoke(node, cmd);
            _swPrivate.CheckedChanged += (_, _) =>
            {
                _canvas.ShowPrivate = _swPrivate.Checked;
                PrivateToggled?.Invoke(_swPrivate.Checked);
            };
            _btnFit.Click += (_, _) => _canvas.Fit();
            _btnRefresh.Click += (_, _) => { _signature = null; _loadedSignature = null; RefreshGraph(force: true); };
            _refresh.Tick += (_, _) => RefreshGraph();
            Disposed += (_, _) => _refresh.Dispose();

            Controls.Add(_canvas);
            Controls.Add(_bar);
            ResumeLayout(false);
        }

        /// <summary>数据源：宿主按「标签栏开着」给出节点（与表格视图同一口径），边由 lineage 记录取。</summary>
        internal Func<LineageGraph> Source { get; set; }

        /// <summary>私信数据源：留言板上还没过保留期的私信（后台取，不占 UI 线程）。</summary>
        internal Func<IReadOnlyList<LineageMessage>> MessageSource { get; set; }

        /// <summary>点了某个节点：宿主负责把对应会话页摆到前台。</summary>
        internal event Action<string, string> OpenRequested;

        /// <summary>点了某条私信虚线：宿主打开对应的 [Puppet] 会话并滚到那条消息。</summary>
        internal event Action<string, string, long> DmRequested;

        /// <summary>会话节点右键菜单：宿主按命令（open / workspace / close / stop）执行。</summary>
        internal event Action<LineageNode, string> MenuCommand;

        /// <summary>私信开关被用户拨动（宿主把选择存档）。</summary>
        internal event Action<bool> PrivateToggled;

        /// <summary>是否画私信虚线（存档在全局设置里）。</summary>
        internal bool ShowPrivate
        {
            get => _swPrivate.Checked;
            set => _swPrivate.Checked = value;
        }

        /// <summary>页不在前台就不重算（与表格视图同一套节拍约定）：前台跑 2 秒节拍，后台停表。</summary>
        internal void SetActive(bool active)
        {
            _active = active;
            _refresh.Enabled = active;
            if (active) RefreshGraph(force: true);
        }

        /// <summary>画布上当前画出的节点数（Puppet 自检用：计数标签与实际节点要对得上）。</summary>
        internal int NodeCount => _canvas.NodeCount;

        /// <summary>计数标签当前文字（Puppet 自检用）。</summary>
        internal string CountText => _lblCount.Text ?? "";

        /// <summary>
        /// 按当前数据重画。签名（节点集合/角色/标题/边/截断数）没变就不动——
        /// 重建会重置用户的缩放与拖动。宿主每次状态刷新都会调它，所以按 1 秒节流：
        /// 取数要读 lineage.json，不值得跟着 3 秒同步和每次状态变化反复读盘。
        /// 后台（未激活）只更新计数标签：数字跟着会话增减走，画布留到切回前台时重建
        /// （F-d978e8c2：静默挂入的 Loop 页不让计数停在 1）。
        /// </summary>
        /// <param name="force">true = 忽略节流（点刷新按钮、切回前台时用）。</param>
        internal void RefreshGraph(bool force = false)
        {
            int tick = Environment.TickCount;
            if (!force && _signature != null && tick - _lastRefreshTick < 1000) return;
            _lastRefreshTick = tick;
            var graph = Source?.Invoke();
            if (graph == null) return;
            _graph = graph;
            string signature = Signature(graph);
            if (!string.Equals(signature, _signature, StringComparison.Ordinal))
            {
                _signature = signature;
                _lblCount.Text = graph.Truncated
                    ? string.Format(Localization.T("关系图节点截断"), graph.Nodes.Count, graph.Dropped)
                    : string.Format(Localization.T("关系图节点数"), graph.Nodes.Count);
            }
            if (_active && !string.Equals(_signature, _loadedSignature, StringComparison.Ordinal))
            {
                _canvas.Load(graph);
                _loadedSignature = _signature;
            }
            if (!_active) return;
            ApplyMessages();
            RefreshMessages();
        }

        /// <summary>把最新一批私信落到当前节点上（节点集合变了要重新落位，画布不会重置缩放）。</summary>
        private void ApplyMessages()
        {
            if (_graph == null) return;
            _canvas.SetMessages(SessionLineageGraph.FilterMessages(_graph.Nodes, _messages));
        }

        /// <summary>
        /// 私信在后台取（要打两块留言板，别卡 UI），2 秒一次；取不到就当没有——
        /// 线只是观察面，不能影响关系图本身刷新。
        /// </summary>
        private void RefreshMessages()
        {
            var source = MessageSource;
            if (source == null || _messageLoading) return;
            int tick = Environment.TickCount;
            if (tick - _lastMessageTick < 2000) return;
            _lastMessageTick = tick;
            _messageLoading = true;
            _ = Task.Run(() =>
            {
                IReadOnlyList<LineageMessage> messages;
                try { messages = source() ?? Array.Empty<LineageMessage>(); }
                catch { messages = Array.Empty<LineageMessage>(); }
                try
                {
                    if (IsDisposed) return;
                    BeginInvoke(new Action(() =>
                    {
                        _messageLoading = false;
                        if (IsDisposed) return;
                        _messages = messages;
                        ApplyMessages();
                    }));
                }
                catch (InvalidOperationException)
                {
                    _messageLoading = false;
                }
            });
        }

        private static string Signature(LineageGraph graph)
        {
            var text = new StringBuilder();
            foreach (var node in graph.Nodes)
                text.Append(node.Id).Append('\u0001').Append(node.Role).Append('\u0001')
                    .Append(node.Title).Append('\u0001').Append(node.State).Append('\u0001')
                    .Append(node.Model).Append('\u0001').Append(node.Steps).Append('\u0002');
            foreach (var edge in graph.Edges)
                text.Append(edge.From).Append('>').Append(edge.To).Append('=').Append(edge.Purpose).Append('\u0002');
            text.Append(graph.Dropped);
            return text.ToString();
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        /// <summary>
        /// 画布本身：纯 GDI+ 绘制，节点是圆角带窄阴影的卡片。
        /// 布局坐标即 1:1 像素，缩放平移只动画布变换；点击、拖动都先换算回图坐标再做命中。
        /// </summary>
        private sealed class GraphCanvas : Control
        {
            /// <summary>衍生关系配色（同一条 lineage 同色）：取自 Antd 色板，深浅都够看清边框与淡底。</summary>
            private static readonly Color[] Palette =
            [
                Color.FromArgb(22, 119, 255),
                Color.FromArgb(114, 46, 209),
                Color.FromArgb(82, 196, 26),
                Color.FromArgb(250, 140, 22),
                Color.FromArgb(19, 194, 194),
                Color.FromArgb(235, 47, 150),
                Color.FromArgb(47, 84, 235),
                Color.FromArgb(212, 136, 6)
            ];

            private static readonly StringFormat Tight = new(StringFormat.GenericTypographic)
            {
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
            };
            private static readonly StringFormat LeftText = new()
            {
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
                Trimming = StringTrimming.EllipsisCharacter
            };
            /// <summary>标题折行：限两行，超出部分末行省略号（LineLimit 保证第三行不会溢到标识行上）。</summary>
            private static readonly StringFormat Wrapped = new()
            {
                FormatFlags = StringFormatFlags.LineLimit,
                Trimming = StringTrimming.EllipsisCharacter
            };
            private static readonly StringFormat CenteredText = new()
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
                Trimming = StringTrimming.EllipsisCharacter
            };

            private readonly Font _titleFont;
            private readonly Font _idFont;
            private readonly Font _metaFont;
            private readonly Font _purposeFont;
            private readonly Bitmap _measureSurface = new(1, 1);
            private readonly Graphics _measure;

            /// <summary>配色记忆：lineage 根会话 id → 调色板槽位（只存内存）；整条 lineage 离开图即释放。</summary>
            private readonly SessionLineageColors _colors = new(Palette.Length);
            private readonly List<Visual> _visuals = [];
            private readonly Dictionary<string, Visual> _byId = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, LineageNode> _meta = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, PointF> _offsets = new(StringComparer.OrdinalIgnoreCase);
            private readonly List<DmVisual> _dms = [];
            private IReadOnlyList<LineageMessage> _messages = [];
            private bool _showPrivate = true;

            private LineageGraph _model = new();
            private LineageLayout _layout = new();
            private float _scale = 1F;
            private PointF _pan;
            private bool _fitPending;

            private Visual _dragVisual;
            private DmVisual _dragDm;
            private PointF _dragStart;
            private PointF _dragPan;
            private PointF _dragOffset;
            private bool _dragged;

            public GraphCanvas()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                         | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = UiStyle.Page;
                string family = SystemFonts.MessageBoxFont?.Name ?? "Microsoft YaHei UI";
                _titleFont = new Font(family, 9.5F);
                _idFont = new Font(family, 8F);
                _metaFont = new Font(family, 8F);
                _purposeFont = new Font(family, 8F);
                _measure = Graphics.FromImage(_measureSurface);
            }

            internal int NodeCount => _visuals.Count;

            internal event Action<string, string> OpenRequested;
            internal event Action<string, string, long> DmRequested;
            internal event Action<LineageNode, string> MenuCommand;

            internal bool ShowPrivate
            {
                get => _showPrivate;
                set
                {
                    if (_showPrivate == value) return;
                    _showPrivate = value;
                    Invalidate();
                }
            }

            /// <summary>更新私信（不重排节点）：节点拖动、缩放下线跟着走，所以只在数据变化时重建一次。</summary>
            internal void SetMessages(IReadOnlyList<LineageMessage> messages)
            {
                _messages = messages ?? [];
                BuildDms();
                Invalidate();
            }

            internal void Load(LineageGraph graph)
            {
                _model = graph ?? new LineageGraph();
                _visuals.Clear();
                _byId.Clear();
                _meta.Clear();
                _offsets.Clear();
                _scale = 1F;
                _pan = PointF.Empty;

                foreach (var node in _model.Nodes)
                    if (node != null && !string.IsNullOrWhiteSpace(node.Id)) _meta[node.Id] = node;

                _layout = SessionLineageLayout.Build(_model, Measure,
                    Dip((int)SessionLineageLayout.DefaultGapX), Dip((int)SessionLineageLayout.DefaultGapY),
                    Dip((int)SessionLineageLayout.DefaultMargin));
                // 颜色按 lineage 记在祖会话上：衍生会话继承源会话的颜色；会话在图上期间不变，整条线离开即释放。
                var colors = _colors.Assign(_layout.Nodes, _model.Edges);
                foreach (var place in _layout.Nodes)
                {
                    _meta.TryGetValue(place.Id, out var node);
                    var parts = MeasureParts(node);
                    bool isLoop = string.Equals(node?.Role, "loop", StringComparison.OrdinalIgnoreCase);
                    var visual = new Visual
                    {
                        Place = place,
                        Title = parts.Title,
                        Id = place.Id,
                        TitleSize = parts.TitleSize,
                        IdSize = parts.IdSize,
                        MetaSize = parts.MetaSize,
                        MetaText = parts.MetaText,
                        StateText = parts.StateText,
                        StateColor = parts.StateColor,
                        Color = Ink(Palette[(colors.TryGetValue(place.Id, out int slot) ? slot : 0) % Palette.Length]),
                        IsLoop = isLoop,
                        Kind = node?.Kind ?? "",
                        Purpose = node?.Purpose ?? "",
                        State = ParseState(node?.State),
                        Waiting = node?.Waiting ?? 0,
                        CollabWaiting = node?.CollabWaiting ?? 0,
                        Sleeping = node?.Sleeping ?? false,
                        Failed = node?.Failed ?? false,
                        Pinned = node?.Pinned ?? false
                    };
                    _visuals.Add(visual);
                    _byId[place.Id] = visual;
                }

                _fitPending = true;
                Fit();
                BuildDms();
                Invalidate();
            }

            /// <summary>把私信落成待画的虚线：两端都在节点集里才画，同一对会话的多条消息按序错开，免得完全重叠。</summary>
            private void BuildDms()
            {
                _dms.Clear();
                var pairs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var message in _messages)
                {
                    if (message == null) continue;
                    if (!_byId.TryGetValue(message.From ?? "", out var from)) continue;
                    if (!_byId.TryGetValue(message.To ?? "", out var to)) continue;
                    string key = message.From + "\u0001" + message.To;
                    int index = pairs.TryGetValue(key, out int used) ? used : 0;
                    pairs[key] = index + 1;
                    float bend = Dip(30F + index / 2 * 18F) * (index % 2 == 0 ? 1F : -1F);
                    _dms.Add(new DmVisual
                    {
                        From = from,
                        To = to,
                        Color = from.Color,
                        Bend = bend,
                        Label = LabelText(message.Text),
                        Host = message.Host ?? "",
                        Agent = message.From ?? "",
                        Seq = message.Seq
                    });
                }
            }

            internal void Fit()
            {
                var content = ContentBounds();
                if (content.Width <= 0 || content.Height <= 0) return;
                if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
                {
                    _fitPending = true;
                    return;
                }
                _fitPending = false;
                float pad = Dip(18F);
                float width = Math.Max(1F, ClientSize.Width - pad * 2);
                float height = Math.Max(1F, ClientSize.Height - pad * 2);
                double scale = Math.Min(width / content.Width, height / content.Height);
                _scale = Math.Clamp((float)scale, 0.15F, 1.35F);
                // 横向不做居中：每级方框的左边缘对齐在左边距上，纵向仍按列居中
                _pan = new PointF(
                    pad - content.X * _scale,
                    (ClientSize.Height - content.Height * _scale) / 2 - content.Y * _scale);
                Invalidate();
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                if (_fitPending) Fit();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var graphics = e.Graphics;
                graphics.Clear(UiStyle.Page);
                if (_layout.IsEmpty)
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var brush = new SolidBrush(UiStyle.Muted))
                        graphics.DrawString(Localization.T("没有可画的会话"), _idFont, brush,
                            new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), CenteredText);
                    return;
                }
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                graphics.ScaleTransform(_scale, _scale);
                graphics.TranslateTransform(_pan.X, _pan.Y);

                foreach (var edge in _model.Edges)
                {
                    if (edge == null) continue;
                    if (!_byId.TryGetValue(edge.From ?? "", out var from)) continue;
                    if (!_byId.TryGetValue(edge.To ?? "", out var to)) continue;
                    DrawEdge(graphics, from, to, edge.Purpose);
                }
                if (_showPrivate)
                    foreach (var dm in _dms) DrawDm(graphics, dm);
                foreach (var visual in _visuals) DrawNode(graphics, visual);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();
                _dragStart = e.Location;
                _dragPan = _pan;
                _dragVisual = HitTest(e.Location);
                _dragDm = _dragVisual == null ? HitTestDm(e.Location) : null;
                _dragOffset = _dragVisual != null && _offsets.TryGetValue(_dragVisual.Id, out var offset)
                    ? offset
                    : PointF.Empty;
                _dragged = false;
                Capture = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!Capture || e.Button == MouseButtons.None)
                {
                    Cursor = HitTest(e.Location) != null || HitTestDm(e.Location) != null ? Cursors.Hand : Cursors.Default;
                    return;
                }
                float dx = e.X - _dragStart.X;
                float dy = e.Y - _dragStart.Y;
                if (!_dragged && Math.Abs(dx) + Math.Abs(dy) < Dip(4F)) return;
                _dragged = true;
                if (_dragVisual != null)
                {
                    _offsets[_dragVisual.Id] = new PointF(_dragOffset.X + dx / _scale, _dragOffset.Y + dy / _scale);
                }
                else
                {
                    _pan = new PointF(_dragPan.X + dx, _dragPan.Y + dy);
                }
                Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (Capture) Capture = false;
                if (_dragged) { _dragVisual = null; _dragDm = null; return; }
                // 右键点会话节点：弹节点菜单，不打开会话
                if (e.Button == MouseButtons.Right && _dragVisual != null)
                {
                    if (_meta.TryGetValue(_dragVisual.Id, out var node) && node != null)
                        ShowNodeMenu(e.Location, node);
                    _dragVisual = null;
                    _dragDm = null;
                    return;
                }
                // 左键才打开会话；双击时第二次抬起 e.Clicks=2：只认第一次，别连开两次会话页
                if (e.Button == MouseButtons.Left && e.Clicks <= 1)
                {
                    if (_dragVisual != null)
                    {
                        string role = _meta.TryGetValue(_dragVisual.Id, out var node) ? node?.Role ?? "" : "";
                        OpenRequested?.Invoke(_dragVisual.Id, role);
                    }
                    else if (_dragDm != null)
                    {
                        DmRequested?.Invoke(_dragDm.Host, _dragDm.Agent, _dragDm.Seq);
                    }
                }
                _dragVisual = null;
                _dragDm = null;
            }

            /// <summary>右键会话节点：弹出节点菜单（打开 / 打开工作区 / 关闭页面 / 停止），配色用平铺视图「固定到首位」。</summary>
            private void ShowNodeMenu(Point location, LineageNode node)
            {
                var pin = SessionVisuals.PinnedColor;
                var items = new List<AntdUI.IContextMenuStripItem>
                {
                    new AntdUI.ContextMenuStripItem(Localization.T("打开")) { ID = "open", Fore = pin },
                    new AntdUI.ContextMenuStripItem(Localization.T("打开工作区")) { ID = "workspace", Fore = pin },
                    new AntdUI.ContextMenuStripItemDivider(),
                    new AntdUI.ContextMenuStripItem(Localization.T("关闭页面")) { ID = "close" },
                    new AntdUI.ContextMenuStripItem(Localization.T("停止")) { ID = "stop" },
                };
                var config = new AntdUI.ContextMenuStrip.Config(this, chosen => OnNodeMenu(node, chosen?.ID), items.ToArray())
                {
                    PaddRatio = [0.7f, 0.2f]
                };
                config.SetGap(0.12f);
                AntdUI.ContextMenuStrip.open(config);
            }

            private void OnNodeMenu(LineageNode node, string id)
            {
                if (node == null || string.IsNullOrWhiteSpace(id)) return;
                MenuCommand?.Invoke(node, id);
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                if (_layout.IsEmpty) return;
                float next = Math.Clamp(_scale * (e.Delta > 0 ? 1.12F : 1F / 1.12F), 0.15F, 4F);
                if (Math.Abs(next - _scale) < 0.0001F) return;
                var anchor = ToGraph(new PointF(e.X, e.Y));
                _scale = next;
                _pan = new PointF(e.X - anchor.X * _scale, e.Y - anchor.Y * _scale);
                Invalidate();
            }

            protected override void OnMouseDoubleClick(MouseEventArgs e)
            {
                base.OnMouseDoubleClick(e);
                if (HitTest(e.Location) == null) Fit();
            }

            /// <summary>
            /// 节点徽标（与标签页/平铺/表格同一套 SessionVisuals 判据）：
            /// 形状 = 会话类型/衍生用途（Worker 状态点 · Loop 同心圆 · 分叉枝形 · 旁路绕行 · Bot 机器人），
            /// 状态改形态（睡眠 zzZ、等待时钟、协作协作图标、异常/停止方停、结束/置顶原形）与颜色。
            /// </summary>
            private void DrawBadge(Graphics graphics, Visual visual, float cx, float cy, float r)
            {
                var kind = SessionVisuals.KindOf(visual.State, visual.Sleeping, visual.Waiting,
                    visual.CollabWaiting, visual.Failed, visual.Pinned);
                Color color = BadgeColor(visual, kind);
                float thick = Math.Max(1F, Dip(1.6F)) / _scale;

                if (graphics.SmoothingMode != SmoothingMode.AntiAlias)
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;

                switch (kind)
                {
                    case SessionVisualKind.Sleeping:
                        DrawZzz(graphics, visual, cx, cy, r, UiStyle.Sleep);
                        return;
                    case SessionVisualKind.Abnormal:
                        DrawStopBar(graphics, cx, cy, r, UiStyle.Error, thick);
                        return;
                    case SessionVisualKind.Stopped:
                        DrawStopBar(graphics, cx, cy, r, UiStyle.Muted, thick);
                        return;
                    case SessionVisualKind.Waiting:
                        DrawClock(graphics, cx, cy, r, StateOf(visual).Ink, thick);
                        return;
                    case SessionVisualKind.Collab:
                        DrawCollab(graphics, cx, cy, r, visual.IsLoop ? UiStyle.Loop : UiStyle.Accent);
                        return;
                }

                // 运行中 / 结束 / 置顶 / 空闲：按类型/用途画形状，颜色按状态
                string shape = ShapeTemplate(visual);
                if (shape == UiIcons.Loop) { DrawLoopRing(graphics, cx, cy, r, color, thick); return; }
                if (shape == UiIcons.Branch) { DrawBranch(graphics, cx, cy, r, color, thick); return; }
                if (shape == UiIcons.Btw) { DrawBtw(graphics, cx, cy, r, color, thick); return; }
                if (shape == UiIcons.Bot) { DrawBot(graphics, cx, cy, r, color); return; }
                DrawDot(graphics, cx, cy, r, color);
            }

            private static string ShapeTemplate(Visual visual)
            {
                if (string.Equals(visual.Kind, "bot", StringComparison.OrdinalIgnoreCase)) return UiIcons.Bot;
                if (string.Equals(visual.Purpose, SessionLineage.Fork, StringComparison.OrdinalIgnoreCase))
                    return UiIcons.Branch;
                if (string.Equals(visual.Purpose, SessionLineage.Btw, StringComparison.OrdinalIgnoreCase))
                    return UiIcons.Btw;
                return visual.IsLoop ? UiIcons.Loop : UiIcons.DotShape;
            }

            private static Color BadgeColor(Visual visual, SessionVisualKind kind)
            {
                var (_, ink) = StateOf(visual);
                return kind switch
                {
                    SessionVisualKind.Running => visual.IsLoop ? UiStyle.Loop : ink,
                    SessionVisualKind.Done => ink,
                    SessionVisualKind.Pinned => UiStyle.Accent,
                    SessionVisualKind.Idle => ink,
                    _ => ink
                };
            }

            private static (string Text, Color Ink) StateOf(Visual visual) => visual switch
            {
                { Sleeping: true } => (Localization.T("睡眠"), UiStyle.Sleep),
                { Failed: true } => (Localization.T("已中断"), UiStyle.Error),
                { State: SessionState.Running } => (Localization.T("运行中"), UiStyle.Accent),
                { State: SessionState.Waiting } => (Localization.T("等待回调"), UiStyle.Wait),
                { State: SessionState.Done } => (Localization.T("已结束"), UiStyle.Success),
                { State: SessionState.Interrupted } => (Localization.T("已中断"), UiStyle.Error),
                _ => (Localization.T("空闲"), UiStyle.Muted)
            };

            private void DrawDot(Graphics graphics, float cx, float cy, float r, Color color)
            {
                using var brush = new SolidBrush(color);
                graphics.FillEllipse(brush, cx - r, cy - r, r * 2, r * 2);
            }

            private void DrawLoopRing(Graphics graphics, float cx, float cy, float r, Color color, float thick)
            {
                using var pen = new Pen(color, thick);
                graphics.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
                graphics.DrawEllipse(pen, cx - r * 0.55F, cy - r * 0.55F, r * 1.1F, r * 1.1F);
            }

            private void DrawBranch(Graphics graphics, float cx, float cy, float r, Color color, float thick)
            {
                // 主干竖线 + 向右分出的枝（与 UiIcons.Branch 同形）
                using var pen = new Pen(color, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                graphics.DrawLine(pen, cx - r * 0.7F, cy - r, cx - r * 0.7F, cy + r);
                using var path = new GraphicsPath();
                path.AddLine(cx - r * 0.7F, cy - r * 0.1F, cx, cy - r * 0.1F);
                path.AddLine(cx, cy - r * 0.1F, cx + r * 0.7F, cy - r * 0.8F);
                graphics.DrawPath(pen, path);
                using var brush = new SolidBrush(color);
                float d = Math.Max(1.5F, r * 0.55F);
                graphics.FillEllipse(brush, cx + r * 0.7F - d / 2, cy - r * 0.8F - d / 2, d, d);
            }

            private void DrawBtw(Graphics graphics, float cx, float cy, float r, Color color, float thick)
            {
                // 主线绕开的一支：折线（与 UiIcons.Btw 同形）
                using var pen = new Pen(color, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                var points = new[]
                {
                    new PointF(cx - r, cy - r * 0.9F), new PointF(cx - r * 0.3F, cy - r * 0.9F),
                    new PointF(cx - r * 0.3F, cy - r * 0.1F), new PointF(cx + r * 0.5F, cy - r * 0.1F)
                };
                graphics.DrawLines(pen, points);
                using var brush = new SolidBrush(color);
                float d = Math.Max(1.5F, r * 0.55F);
                graphics.FillEllipse(brush, cx + r * 0.5F - d / 2, cy - r * 0.1F - d / 2, d, d);
            }

            private void DrawBot(Graphics graphics, float cx, float cy, float r, Color color)
            {
                // 机器人：方头 + 两眼
                float thick = Math.Max(1F, Dip(1.5F)) / _scale;
                using var pen = new Pen(color, thick);
                using (var head = RoundedPath(new RectangleF(cx - r, cy - r * 0.8F, r * 2, r * 1.6F), r * 0.3F, 0, 0))
                    graphics.DrawPath(pen, head);
                using var brush = new SolidBrush(color);
                graphics.FillEllipse(brush, cx - r * 0.45F - r * 0.18F, cy - r * 0.3F, r * 0.36F, r * 0.36F);
                graphics.FillEllipse(brush, cx + r * 0.45F - r * 0.18F, cy - r * 0.3F, r * 0.36F, r * 0.36F);
                graphics.DrawLine(pen, cx, cy - r * 0.8F, cx, cy - r * 1.2F);
            }

            private void DrawClock(Graphics graphics, float cx, float cy, float r, Color ink, float thick)
            {
                using var ring = new Pen(UiStyle.Wait, thick);
                graphics.DrawEllipse(ring, cx - r, cy - r, r * 2, r * 2);
                using var hand = new Pen(ink, Math.Max(1.2F, thick)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                graphics.DrawLine(hand, cx, cy, cx, cy - r * 0.6F);
                graphics.DrawLine(hand, cx, cy, cx + r * 0.5F, cy + r * 0.3F);
            }

            private void DrawStopBar(Graphics graphics, float cx, float cy, float r, Color color, float thick)
            {
                using var pen = new Pen(color, Math.Max(1.4F, thick * 1.3F)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                graphics.DrawLine(pen, cx - r * 0.7F, cy - r * 0.7F, cx + r * 0.7F, cy + r * 0.7F);
                graphics.DrawLine(pen, cx - r * 0.7F, cy + r * 0.7F, cx + r * 0.7F, cy - r * 0.7F);
            }

            private void DrawCollab(Graphics graphics, float cx, float cy, float r, Color color)
            {
                // 协作：两个小人（与 UiIcons.Collab 同形）
                using var brush = new SolidBrush(color);
                graphics.FillEllipse(brush, cx - r * 0.9F, cy - r * 0.9F, r * 0.8F, r * 0.8F);
                graphics.FillEllipse(brush, cx + r * 0.1F, cy - r * 0.9F, r * 0.8F, r * 0.8F);
                using var path = new GraphicsPath();
                path.AddArc(cx - r * 1.05F, cy + r * 0.05F, r * 1.2F, r * 1.0F, 180, 180);
                path.CloseFigure();
                graphics.FillPath(brush, path);
                using var path2 = new GraphicsPath();
                path2.AddArc(cx + r * 0.05F, cy + r * 0.05F, r * 1.2F, r * 1.0F, 180, 180);
                path2.CloseFigure();
                graphics.FillPath(brush, path2);
            }

            private void DrawZzz(Graphics graphics, Visual visual, float cx, float cy, float r, Color color)
            {
                // zzZ：三笔折线（与 UiIcons.Sleep 同形），只画在徽标内
                float s = r * 0.9F;
                using var pen = new Pen(color, Math.Max(1.2F, Dip(1.4F)) / _scale)
                    { StartCap = LineCap.Round, EndCap = LineCap.Round };
                graphics.DrawLines(pen, new[]
                {
                    new PointF(cx - s, cy - s), new PointF(cx - s * 0.4F, cy - s),
                    new PointF(cx - s, cy - s * 0.3F), new PointF(cx - s * 0.4F, cy - s * 0.3F)
                });
                graphics.DrawLines(pen, new[]
                {
                    new PointF(cx, cy - s * 0.3F), new PointF(cx + s * 0.6F, cy - s * 0.3F),
                    new PointF(cx, cy + s * 0.4F), new PointF(cx + s * 0.6F, cy + s * 0.4F)
                });
                graphics.DrawLines(pen, new[]
                {
                    new PointF(cx + s * 0.8F, cy - s), new PointF(cx + r, cy - s),
                    new PointF(cx + s * 0.8F, cy - s * 0.5F), new PointF(cx + r, cy - s * 0.5F)
                });
            }

            private void DrawNode(Graphics graphics, Visual visual)
            {
                var rect = NodeRect(visual);
                float radius = Dip(10F);
                float drop = Dip(2.5F);

                // 窄阴影：两层几乎重合的圆角矩形，外层更淡，像卡片贴着页面而不是浮起来的重投影。
                using (var soft = RoundedPath(rect, radius, drop * 0.5F, drop + Dip(1.5F)))
                using (var brush = new SolidBrush(Color.FromArgb(12, 0, 0, 0)))
                    graphics.FillPath(brush, soft);
                using (var tight = RoundedPath(rect, radius, drop * 0.35F, drop * 0.7F))
                using (var brush = new SolidBrush(Color.FromArgb(22, 0, 0, 0)))
                    graphics.FillPath(brush, tight);

                using (var body = RoundedPath(rect, radius, 0F, 0F))
                {
                    using (var fill = new SolidBrush(Tint(visual.Color))) graphics.FillPath(fill, body);
                    using (var pen = new Pen(visual.Color, Math.Max(1F, Dip(1.4F)) / _scale)) graphics.DrawPath(pen, body);
                }

                // 会话徽标：形状 = 会话类型/衍生用途（Worker 状态点、Loop 同心圆、分叉枝形、旁路绕行、Bot 机器人），
                // 颜色与形态再按状态改（运行呼吸、等待时钟、协作协作图标、睡眠 zzZ、异常/停止方停、结束绿点）。
                // 判定与配色全走 <see cref="SessionVisuals"/>，与标签页/平铺/表格同一套。
                float badgeR = Dip(5F);
                float badgeX = rect.X + Dip(12F);
                float badgeY = rect.Y + rect.Height / 2;
                DrawBadge(graphics, visual, badgeX, badgeY, badgeR);

                float gap = Dip(2F);
                float blockGap = Dip(4F);
                float total = visual.TitleSize.Height + gap + visual.IdSize.Height + blockGap + visual.MetaSize.Height;
                float top = rect.Y + (rect.Height - total) / 2;
                float textLeft = rect.X + Dip(24F);
                float textWidth = Math.Max(1F, rect.Right - textLeft - Dip(8F));

                var titleRect = new RectangleF(textLeft, top, textWidth, visual.TitleSize.Height);
                var idRect = new RectangleF(textLeft, top + visual.TitleSize.Height + gap,
                    textWidth, visual.IdSize.Height);
                var metaRect = new RectangleF(textLeft,
                    top + visual.TitleSize.Height + gap + visual.IdSize.Height + blockGap,
                    textWidth, visual.MetaSize.Height);

                using (var titleBrush = new SolidBrush(UiStyle.Text))
                    graphics.DrawString(visual.Title, _titleFont, titleBrush, titleRect, Wrapped);
                using (var idBrush = new SolidBrush(UiStyle.Muted))
                    graphics.DrawString(visual.Id, _idFont, idBrush, idRect, LeftText);

                using (var stateBrush = new SolidBrush(visual.StateColor))
                    graphics.DrawString(visual.StateText, _metaFont, stateBrush, metaRect, LeftText);
                if (visual.MetaText.Length > 0)
                {
                    float left = metaRect.X + MeasureText(visual.StateText, _metaFont).Width + Dip(8F);
                    var metaOnly = new RectangleF(left, metaRect.Y,
                        Math.Max(1F, metaRect.Right - left), metaRect.Height);
                    using (var metaBrush = new SolidBrush(UiStyle.Muted))
                        graphics.DrawString(visual.MetaText, _metaFont, metaBrush, metaOnly, LeftText);
                }
            }

            private void DrawEdge(Graphics graphics, Visual from, Visual to, string purpose)
            {
                var a = NodeRect(from);
                var b = NodeRect(to);
                var start = new PointF(a.Right, a.Y + a.Height / 2);
                var end = new PointF(b.Left, b.Y + b.Height / 2);
                float bend = Math.Max(Dip(26F), Math.Abs(end.X - start.X) * 0.42F);
                var first = new PointF(start.X + bend, start.Y);
                var second = new PointF(end.X - bend, end.Y);

                // 继承边走直角折线（横—竖—横），线宽/颜色/端点 cap 与曲线同一支画笔；其余用途仍是贝塞尔。
                bool elbow = IsInherit(purpose);
                var corner = new PointF((start.X + end.X) / 2, start.Y);
                var turn = new PointF(corner.X, end.Y);

                using (var pen = new Pen(Color.FromArgb(135, to.Color), Math.Max(1F, Dip(1.3F)) / _scale)
                       { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    if (elbow)
                    {
                        graphics.DrawLines(pen, [start, corner, turn, end]);
                    }
                    else
                    {
                        using (var path = new GraphicsPath())
                        {
                            path.AddBezier(start, first, second, end);
                            graphics.DrawPath(pen, path);
                        }
                    }
                }
                DrawArrow(graphics, to.Color, elbow ? turn : second, end);

                string text = PurposeText(purpose);
                if (text.Length == 0) return;
                // 只看图坐标里的实际空隙够不够放文字：折线按分段长度、曲线按两端直线距离；缩放不影响判定，缩小后文字跟着缩、不会被藏掉
                var textSize = MeasureText(text, _purposeFont);
                float span = elbow
                    ? Math.Abs(corner.X - start.X) + Math.Abs(turn.Y - corner.Y) + Math.Abs(end.X - turn.X)
                    : Distance(start, end);
                if (span < textSize.Width + Dip(16F)) return;
                // 折线的中点取竖段中点：文字压在自己那一段线上，不落到拐角外侧
                var middle = elbow
                    ? new PointF(corner.X, (corner.Y + turn.Y) / 2)
                    : BezierPoint(start, first, second, end, 0.5F);
                var chip = new RectangleF(middle.X - textSize.Width / 2 - Dip(4F),
                    middle.Y - textSize.Height / 2 - Dip(1F), textSize.Width + Dip(8F), textSize.Height + Dip(2F));
                using (var background = new SolidBrush(Color.FromArgb(226, UiStyle.Page)))
                    graphics.FillRectangle(background, chip);
                using (var brush = new SolidBrush(UiStyle.Muted))
                    graphics.DrawString(text, _purposeFont, brush, chip, CenteredText);
            }

            /// <summary>箭头画在曲线末端（子节点左侧）：尺寸按屏幕像素算，缩放时不会变形。</summary>
            private void DrawArrow(Graphics graphics, Color color, PointF from, PointF tip)
            {
                float dx = tip.X - from.X;
                float dy = tip.Y - from.Y;
                float length = (float)Math.Sqrt(dx * dx + dy * dy);
                if (length < 0.001F) return;
                float unitX = dx / length;
                float unitY = dy / length;
                float arrow = Dip(9F) / _scale;
                float half = arrow * 0.45F;
                var back = new PointF(tip.X - unitX * arrow, tip.Y - unitY * arrow);
                var wing = new PointF(back.X - unitY * half, back.Y + unitX * half);
                var other = new PointF(back.X + unitY * half, back.Y - unitX * half);
                using (var brush = new SolidBrush(color))
                    graphics.FillPolygon(brush, [tip, wing, other]);
            }

            /// <summary>私信：发送方颜色、虚线；线上标消息前几个字，点线跳到 [Puppet] 会话。</summary>
            private void DrawDm(Graphics graphics, DmVisual dm)
            {
                var (start, first, second, end) = DmCurve(dm);
                using (var path = new GraphicsPath())
                {
                    path.AddBezier(start, first, second, end);
                    using (var pen = new Pen(Color.FromArgb(190, dm.Color), Math.Max(1F, Dip(1.2F)) / _scale)
                           { DashStyle = DashStyle.Dash, StartCap = LineCap.Round, EndCap = LineCap.Flat })
                        graphics.DrawPath(pen, path);
                }
                DrawArrow(graphics, dm.Color, BezierPoint(start, first, second, end, 0.92F), end);

                if (dm.Label.Length == 0) return;
                var textSize = MeasureText(dm.Label, _purposeFont);
                if (Distance(start, end) < textSize.Width + Dip(16F)) return;
                var middle = BezierPoint(start, first, second, end, 0.5F);
                var chip = new RectangleF(middle.X - textSize.Width / 2 - Dip(4F),
                    middle.Y - textSize.Height / 2 - Dip(1F), textSize.Width + Dip(8F), textSize.Height + Dip(2F));
                using (var background = new SolidBrush(Color.FromArgb(226, UiStyle.Page)))
                    graphics.FillRectangle(background, chip);
                using (var brush = new SolidBrush(dm.Color))
                    graphics.DrawString(dm.Label, _purposeFont, brush, chip, CenteredText);
            }

            /// <summary>
            /// 私信的曲线：两边卡片相向的一侧进出，法线方向拱起（bend 正负交替，同一条连线上的多条消息不重叠）。
            /// 端点每次按当前节点矩形算，拖过节点线也跟着走。
            /// </summary>
            private (PointF Start, PointF First, PointF Second, PointF End) DmCurve(DmVisual dm)
            {
                var a = NodeRect(dm.From);
                var b = NodeRect(dm.To);
                bool rightward = b.X + b.Width / 2 >= a.X + a.Width / 2;
                var start = rightward
                    ? new PointF(a.Right, a.Y + a.Height / 2)
                    : new PointF(a.X, a.Y + a.Height / 2);
                var end = rightward
                    ? new PointF(b.X, b.Y + b.Height / 2)
                    : new PointF(b.Right, b.Y + b.Height / 2);
                float dx = end.X - start.X;
                float dy = end.Y - start.Y;
                float length = Math.Max(1F, (float)Math.Sqrt(dx * dx + dy * dy));
                float nx = -dy / length;
                float ny = dx / length;
                float pull = length * 0.3F;
                var first = new PointF(start.X + dx / length * pull + nx * dm.Bend,
                    start.Y + dy / length * pull + ny * dm.Bend);
                var second = new PointF(end.X - dx / length * pull + nx * dm.Bend,
                    end.Y - dy / length * pull + ny * dm.Bend);
                return (start, first, second, end);
            }

            /// <summary>点线：按屏幕像素的容差找最近的一条私信（先判节点，节点优先）。</summary>
            private DmVisual HitTestDm(Point location)
            {
                if (!_showPrivate || _dms.Count == 0) return null;
                var point = ToGraph(location);
                float best = Dip(7F) / _scale;
                DmVisual hit = null;
                foreach (var dm in _dms)
                {
                    var (start, first, second, end) = DmCurve(dm);
                    for (int i = 0; i <= 24; i++)
                    {
                        float distance = Distance(BezierPoint(start, first, second, end, i / 24F), point);
                        if (distance >= best) continue;
                        best = distance;
                        hit = dm;
                    }
                }
                return hit;
            }

            private static string LabelText(string text)
            {
                string flat = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                return flat.Length > 20 ? flat[..20] + "…" : flat;
            }

            private Visual HitTest(Point location)
            {
                if (_layout.IsEmpty) return null;
                var point = ToGraph(location);
                for (int i = _visuals.Count - 1; i >= 0; i--)
                {
                    if (!NodeRect(_visuals[i]).Contains(new PointF(point.X, point.Y))) continue;
                    return _visuals[i];
                }
                return null;
            }

            private RectangleF NodeRect(Visual visual)
            {
                var place = visual.Place;
                _offsets.TryGetValue(visual.Id, out var offset);
                return new RectangleF((float)place.X + offset.X, (float)place.Y + offset.Y,
                    (float)place.Width, (float)place.Height);
            }

            private RectangleF ContentBounds()
            {
                RectangleF bounds = RectangleF.Empty;
                bool any = false;
                foreach (var visual in _visuals)
                {
                    var rect = NodeRect(visual);
                    bounds = any ? RectangleF.Union(bounds, rect) : rect;
                    any = true;
                }
                return any ? bounds : RectangleF.Empty;
            }

            private LineageSize Measure(LineageNode node)
            {
                var parts = MeasureParts(node);
                // 左侧会话类型徽标占位：徽标直径 + 徽标到文本的间隙，文本区从徽标右侧开始。
                float badge = Dip(12F);
                float textLeft = badge + Dip(14F);
                float width = Math.Max(
                    Math.Max(parts.TitleSize.Width, Math.Max(parts.IdSize.Width, parts.MetaSize.Width)) + textLeft + Dip(10F),
                    Dip(180F));
                float height = parts.TitleSize.Height + Dip(2F) + parts.IdSize.Height + Dip(4F)
                    + parts.MetaSize.Height + Dip(20F);
                return new LineageSize(width, height);
            }

            private Parts MeasureParts(LineageNode node)
            {
                string title = TitleOf(node?.Id, node?.Title);
                var titleSize = MeasureWrapped(title, _titleFont, Dip(200F));
                var idSize = string.IsNullOrEmpty(node?.Id) ? SizeF.Empty : MeasureText(node.Id, _idFont);
                var (stateText, stateColor) = StateOf(node);
                string metaText = MetaText(node);
                var metaSize = MeasureText(stateText + (metaText.Length > 0 ? "  ·  " + metaText : ""), _metaFont);
                metaSize = new SizeF(Math.Min(metaSize.Width, Dip(240F)), metaSize.Height);
                return new Parts(title, titleSize, idSize, metaSize, metaText, stateText, stateColor);
            }

            /// <summary>标题最多折两行（超出末行省略号）：行高按字体高度封顶，量出来多高画多高。</summary>
            private SizeF MeasureWrapped(string text, Font font, float width)
            {
                if (string.IsNullOrEmpty(text)) return SizeF.Empty;
                try
                {
                    var size = _measure.MeasureString(text, font, new SizeF(width, font.Height * 2F), Wrapped);
                    return new SizeF(Math.Min(size.Width, width), Math.Min(size.Height, font.Height * 2F));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("关系图标题折行量尺失败：" + ex.Message);
                    return new SizeF(Math.Min(text.Length * font.Size, width), font.Height);
                }
            }

            /// <summary>卡片第三行：模型名 · 会话累计步数（没有的部分不占位）。</summary>
            private static string MetaText(LineageNode node)
            {
                string model = (node?.Model ?? "").Trim();
                var parts = new List<string>(2);
                if (model.Length > 0) parts.Add(model);
                if (node != null && node.Steps > 0) parts.Add(node.Steps + " " + Localization.T("Steps"));
                return string.Join(" · ", parts);
            }

            /// <summary>状态机器词 → 界面文案 + 状态色（与表格/标签页同一套说法与配色）。</summary>
            private static (string Text, Color Ink) StateOf(LineageNode node) => node switch
            {
                { Sleeping: true } => (Localization.T("睡眠"), UiStyle.Sleep),
                { Failed: true } => (Localization.T("已中断"), UiStyle.Error),
                { State: "running" } => (Localization.T("运行中"), UiStyle.Accent),
                { State: "waiting" } => (Localization.T("等待回调"), UiStyle.Wait),
                { State: "done" } => (Localization.T("已结束"), UiStyle.Success),
                { State: "interrupted" } => (Localization.T("已中断"), UiStyle.Error),
                _ => (Localization.T("空闲"), UiStyle.Muted)
            };

            private SizeF MeasureText(string text, Font font)
            {
                if (string.IsNullOrEmpty(text)) return SizeF.Empty;
                try { return _measure.MeasureString(text, font, PointF.Empty, Tight); }
                catch (Exception ex)
                {
                    AppLog.Warn("关系图文本量尺失败：" + ex.Message);
                    return new SizeF(text.Length * font.Size, font.Height);
                }
            }

            private PointF ToGraph(PointF screen)
                => new((screen.X - _pan.X) / _scale, (screen.Y - _pan.Y) / _scale);

            private PointF ToGraph(Point screen) => ToGraph(new PointF(screen.X, screen.Y));

            private float Dip(float value) => value * DeviceDpi / 96F;

            private static string TitleOf(string id, string title)
            {
                string text = (title ?? "").Trim();
                if (text.Length == 0) text = id ?? "";
                // 折两行已经能放下完整标题；超长标题只设个上限，避免量尺被极端字符串拖垮。
                if (text.Length > 80) text = text[..80] + "…";
                return text;
            }

            /// <summary>卡片底：在主题底色上叠 12% 关系色（浅色主题下与白底同色，深色主题跟随暗底）。</summary>
            private static Color Tint(Color color) => Blend(UiStyle.Surface, color, 12);

            /// <summary>深色主题下关系色提亮一档，否则边框与连线在暗底上发闷。</summary>
            private static Color Ink(Color color)
                => UiStyle.Theme == AppTheme.Dark ? Blend(color, Color.White, 25) : color;

            private static Color Blend(Color baseColor, Color accent, int percent)
                => Color.FromArgb(255,
                    (baseColor.R * (100 - percent) + accent.R * percent) / 100,
                    (baseColor.G * (100 - percent) + accent.G * percent) / 100,
                    (baseColor.B * (100 - percent) + accent.B * percent) / 100);

            private static GraphicsPath RoundedPath(RectangleF rect, float radius, float dx, float dy)
            {
                var box = new RectangleF(rect.X + dx, rect.Y + dy, rect.Width, rect.Height);
                float diameter = Math.Min(Math.Max(2F, radius * 2), Math.Min(box.Width, box.Height));
                var path = new GraphicsPath();
                path.AddArc(box.X, box.Y, diameter, diameter, 180, 90);
                path.AddArc(box.Right - diameter, box.Y, diameter, diameter, 270, 90);
                path.AddArc(box.Right - diameter, box.Bottom - diameter, diameter, diameter, 0, 90);
                path.AddArc(box.X, box.Bottom - diameter, diameter, diameter, 90, 90);
                path.CloseFigure();
                return path;
            }

            private static float Distance(PointF a, PointF b)
            {
                float dx = b.X - a.X;
                float dy = b.Y - a.Y;
                return (float)Math.Sqrt(dx * dx + dy * dy);
            }

            private static PointF BezierPoint(PointF p0, PointF p1, PointF p2, PointF p3, float t)
            {
                float u = 1F - t;
                float a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
                return new PointF(
                    a * p0.X + b * p1.X + c * p2.X + d * p3.X,
                    a * p0.Y + b * p1.Y + c * p2.Y + d * p3.Y);
            }

            /// <summary>
            /// 继承关系的边画直角折线。lineage 的用途里没有独立的 "inherit"：可继承上下文的只有
            /// <c>fork</c>（复制源会话的上下文与参数）与 <c>complain</c>（/complain 把用户反馈连同源会话上下文带进 Loop），
            /// 其余 transfer / collab / new / target-edit / btw 都不继承对话历史，只传参数或空上下文。
            /// 这两类按「继承」处理，其它用途保持贝塞尔。
            /// </summary>
            private static bool IsInherit(string purpose) =>
                string.Equals(purpose, SessionLineage.Fork, StringComparison.OrdinalIgnoreCase)
                || string.Equals(purpose, SessionLineage.Complain, StringComparison.OrdinalIgnoreCase);

            private static string PurposeText(string purpose) => purpose switch
            {
                SessionLineage.Fork => Localization.T("分叉"),
                SessionLineage.Complain => Localization.T("发起自"),
                SessionLineage.Transfer => Localization.T("转交"),
                SessionLineage.Collab => Localization.T("协作"),
                SessionLineage.TargetEdit => Localization.T("目标编辑"),
                SessionLineage.Btw => Localization.T("旁路"),
                SessionLineage.Candidate => "生成候选",
                _ => purpose ?? ""
            };

            private sealed class Visual
            {
                public LineagePlacement Place;
                public string Title;
                public string Id;
                public SizeF TitleSize;
                public SizeF IdSize;
                public SizeF MetaSize;
                public string MetaText;
                public string StateText;
                public Color StateColor;
                public Color Color;
                /// <summary>会话类型徽标：worker = 实心圆点，loop = 同心圆环（与标签栏/平铺的图标一致）。</summary>
                public bool IsLoop;
                public string Kind;
                public string Purpose;
                public SessionState State;
                public int Waiting;
                public int CollabWaiting;
                public bool Sleeping;
                public bool Failed;
                public bool Pinned;
            }

            /// <summary>节点上的状态机器词（running/waiting/done/interrupted/idle）转回 <see cref="SessionState"/>。</summary>
            private static SessionState ParseState(string token) => (token ?? "").Trim().ToLowerInvariant() switch
            {
                "running" => SessionState.Running,
                "waiting" => SessionState.Waiting,
                "done" => SessionState.Done,
                "interrupted" => SessionState.Interrupted,
                _ => SessionState.Idle
            };

            /// <summary>一条待画的私信：两端节点、发送方颜色、拱起量、线上文字，以及点击时要打开的板/会话/消息。</summary>
            private sealed class DmVisual
            {
                public Visual From;
                public Visual To;
                public Color Color;
                public float Bend;
                public string Label;
                public string Host;
                public string Agent;
                public long Seq;
            }

            /// <summary>一个节点的量尺结果：标题（最多两行）、标识、状态与模型/步数行。</summary>
            private sealed record Parts(string Title, SizeF TitleSize, SizeF IdSize, SizeF MetaSize,
                string MetaText, string StateText, Color StateColor);

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _measure.Dispose();
                    _measureSurface.Dispose();
                    _titleFont.Dispose();
                    _idFont.Dispose();
                    _metaFont.Dispose();
                    _purposeFont.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
