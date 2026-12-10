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
        private readonly AntdUI.Button _btnFit;
        private readonly AntdUI.Button _btnRefresh;
        private readonly GraphCanvas _canvas;

        /// <summary>上一次画出来的图签名：节点集合/角色/标题/边/截断数没变就不重建（重建会重置用户的缩放与位置）。</summary>
        private string _signature;
        /// <summary>最近一次取数的时间戳：刷新节流用（取数要读 lineage.json）。</summary>
        private int _lastRefreshTick;

        public SessionGraphView()
        {
            SuspendLayout();
            BackColor = UiStyle.Page;
            Padding = new Padding(Dip(12), Dip(10), Dip(12), Dip(10));

            _bar = new TableLayoutPanel { Dock = DockStyle.Top, Height = Dip(34), ColumnCount = 4, RowCount = 1 };
            _bar.ColumnStyles.Clear();
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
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
                    + Localization.T("关系图类型图例"),
                Margin = new Padding(0)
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
            _bar.Controls.Add(_btnFit, 1, 0);
            _bar.Controls.Add(_btnRefresh, 2, 0);
            _bar.Controls.Add(_lblCount, 3, 0);

            _canvas = new GraphCanvas { Dock = DockStyle.Fill };
            _canvas.OpenRequested += (id, role) => OpenRequested?.Invoke(id, role);
            _btnFit.Click += (_, _) => _canvas.Fit();
            _btnRefresh.Click += (_, _) => { _signature = null; RefreshGraph(force: true); };

            Controls.Add(_canvas);
            Controls.Add(_bar);
            ResumeLayout(false);
        }

        /// <summary>数据源：宿主按「标签栏开着 ∪ 正在跑」给出节点，边由 lineage 记录取。</summary>
        internal Func<LineageGraph> Source { get; set; }

        /// <summary>点了某个节点：宿主负责把对应会话页摆到前台。</summary>
        internal event Action<string, string> OpenRequested;

        /// <summary>页不在前台就不重算（与表格视图同一套节拍约定）。</summary>
        internal void SetActive(bool active)
        {
            if (active) RefreshGraph(force: true);
        }

        /// <summary>
        /// 按当前数据重画。签名（节点集合/角色/标题/边/截断数）没变就不动——
        /// 重建会重置用户的缩放与拖动。宿主每次状态刷新都会调它，所以按 1 秒节流：
        /// 取数要读 lineage.json，不值得跟着 3 秒同步和每次状态变化反复读盘。
        /// </summary>
        /// <param name="force">true = 忽略节流（点刷新按钮、切回前台时用）。</param>
        internal void RefreshGraph(bool force = false)
        {
            int tick = Environment.TickCount;
            if (!force && _signature != null && tick - _lastRefreshTick < 1000) return;
            _lastRefreshTick = tick;
            var graph = Source?.Invoke();
            if (graph == null) return;
            string signature = Signature(graph);
            if (string.Equals(signature, _signature, StringComparison.Ordinal)) return;
            _signature = signature;
            _canvas.Load(graph);
            _lblCount.Text = graph.Truncated
                ? string.Format(Localization.T("关系图节点截断"), graph.Nodes.Count, graph.Dropped)
                : string.Format(Localization.T("关系图节点数"), graph.Nodes.Count);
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

            private readonly List<Visual> _visuals = [];
            private readonly Dictionary<string, Visual> _byId = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, LineageNode> _meta = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, PointF> _offsets = new(StringComparer.OrdinalIgnoreCase);

            private LineageGraph _model = new();
            private LineageLayout _layout = new();
            private float _scale = 1F;
            private PointF _pan;
            private bool _fitPending;

            private Visual _dragVisual;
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

            internal event Action<string, string> OpenRequested;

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

                _layout = SessionLineageLayout.Build(_model, Measure);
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
                        Color = Ink(Palette[Math.Abs(place.Branch) % Palette.Length]),
                        IsLoop = isLoop
                    };
                    _visuals.Add(visual);
                    _byId[place.Id] = visual;
                }

                _fitPending = true;
                Fit();
                Invalidate();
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
                _pan = new PointF(
                    (ClientSize.Width - content.Width * _scale) / 2 - content.X * _scale,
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
                foreach (var visual in _visuals) DrawNode(graphics, visual);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                Focus();
                _dragStart = e.Location;
                _dragPan = _pan;
                _dragVisual = HitTest(e.Location);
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
                    Cursor = HitTest(e.Location) != null ? Cursors.Hand : Cursors.Default;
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
                // 双击时第二次抬起 e.Clicks=2：只认第一次，别连开两次会话页
                if (!_dragged && e.Clicks <= 1 && _dragVisual != null)
                {
                    string role = _meta.TryGetValue(_dragVisual.Id, out var node) ? node?.Role ?? "" : "";
                    OpenRequested?.Invoke(_dragVisual.Id, role);
                }
                _dragVisual = null;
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

                // 会话类型徽标：worker = 实心圆点，loop = 同心圆环（与标签栏图标一致）。
                // 颜色用关系色（Loop 本就是紫，Worker 即所在 lineage 色），深色主题下关系色已提亮。
                float badgeR = Dip(5F);
                float badgeX = rect.X + Dip(12F);
                float badgeY = rect.Y + rect.Height / 2;
                using (var badgeBrush = new SolidBrush(visual.Color))
                {
                    if (visual.IsLoop)
                    {
                        // 同心圆环：外环 + 内环，中间留空（复刻 UiIcons.Loop 的形状）。
                        using (var pen = new Pen(visual.Color, Math.Max(1F, Dip(1.6F)) / _scale))
                        {
                            graphics.DrawEllipse(pen, badgeX - badgeR, badgeY - badgeR,
                                badgeR * 2, badgeR * 2);
                            graphics.DrawEllipse(pen, badgeX - badgeR * 0.55F, badgeY - badgeR * 0.55F,
                                badgeR * 1.1F, badgeR * 1.1F);
                        }
                    }
                    else
                    {
                        graphics.FillEllipse(badgeBrush, badgeX - badgeR, badgeY - badgeR,
                            badgeR * 2, badgeR * 2);
                    }
                }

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

                using (var path = new GraphicsPath())
                {
                    path.AddBezier(start, first, second, end);
                    using (var pen = new Pen(Color.FromArgb(135, to.Color), Math.Max(1F, Dip(1.3F)) / _scale)
                           { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        graphics.DrawPath(pen, path);
                }
                DrawArrow(graphics, to.Color, second, end);

                string text = PurposeText(purpose);
                if (text.Length == 0) return;
                float length = Distance(start, end);
                if (length * _scale < Dip(96F)) return;
                var middle = BezierPoint(start, first, second, end, 0.5F);
                var textSize = MeasureText(text, _purposeFont);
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
            private static (string Text, Color Ink) StateOf(LineageNode node)
                => (node?.State ?? "").Trim().ToLowerInvariant() switch
                {
                    "running" => (Localization.T("运行中"), UiStyle.Accent),
                    "waiting" => (Localization.T("等待回调"), UiStyle.Wait),
                    "done" => (Localization.T("已结束"), UiStyle.Success),
                    "interrupted" => (Localization.T("已中断"), UiStyle.Error),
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

            private static string PurposeText(string purpose) => purpose switch
            {
                SessionLineage.Fork => Localization.T("分叉"),
                SessionLineage.Complain => Localization.T("发起自"),
                SessionLineage.Transfer => Localization.T("转交"),
                SessionLineage.Collab => Localization.T("协作"),
                SessionLineage.New => Localization.T("新建"),
                SessionLineage.TargetEdit => Localization.T("目标编辑"),
                SessionLineage.Btw => Localization.T("旁路"),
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
