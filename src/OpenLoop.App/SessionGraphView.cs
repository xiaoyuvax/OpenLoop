using System.Drawing;
using System.Text;
using Microsoft.Msagl.GraphViewerGdi;
using Msagl = Microsoft.Msagl.Drawing;
using MsaglPoint = Microsoft.Msagl.Core.Geometry.Point;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 「会话关系图」页：用 MSAGL（微软 automatic-graph-layout）把会话间的衍生关系画成有向图。
    /// 只画传进来的那些会话（标签栏开着的 ∪ 正在跑的，与列表视图同一口径），边来自 lineage 记录。
    /// 取数与截断规则在 <see cref="SessionLineageGraph"/>（纯函数、有单测），这里只负责画与跳转。
    /// 节点位置不落盘：每次打开按图重算布局并适配窗口。
    /// </summary>
    internal sealed class SessionGraphView : UserControl
    {
        private readonly TableLayoutPanel _bar;
        private readonly AntdUI.Label _lblCount;
        private readonly AntdUI.Label _lblLegend;
        private readonly AntdUI.Button _btnFit;
        private readonly AntdUI.Button _btnRefresh;
        private readonly GViewer _viewer;

        /// <summary>上一次画出来的图签名：节点集合/角色/标题/边/截断数没变就不重建（重建会重置用户的缩放与位置）。</summary>
        private string _signature;
        private bool _fitPending;
        /// <summary>最近一次点击的时间戳：GViewer 与它的 DrawingPanel 各挂了一份点击，同一次点击别开两次页。</summary>
        private int _lastClickTick;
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
                Text = LegendText(),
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
            _btnFit.Click += (_, _) => FitGraph();
            _btnRefresh = new AntdUI.Button
            {
                Dock = DockStyle.Fill,
                Ghost = true,
                Radius = 8,
                IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Muted),
                Text = Localization.T("Refresh"),
                Margin = new Padding(0, Dip(3), Dip(8), Dip(3))
            };
            _btnRefresh.Click += (_, _) => { _signature = null; RefreshGraph(force: true); };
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

            _viewer = new GViewer
            {
                Dock = DockStyle.Fill,
                ToolBarIsVisible = false,
                NavigationVisible = false,
                LayoutEditingEnabled = false,
                SaveButtonVisible = false,
                SaveAsImageEnabled = false,
                SaveAsMsaglEnabled = false,
                SaveGraphButtonVisible = false,
                SaveInVectorFormatEnabled = false,
                LayoutAlgorithmSettingsButtonVisible = false,
                UndoRedoButtonsVisible = false,
                EdgeInsertButtonVisible = false,
                // 同步算布局：200 个节点实测 100ms 量级，异步的话赋值后拿不到坐标，适配窗口会算错
                AsyncLayout = false,
                OutsideAreaBrush = new SolidBrush(UiStyle.Page)
            };
            // 点节点 = 打开那条会话：优先用 GViewer 自己维护的命中对象，取不到再按变换反算坐标
            _viewer.MouseClick += (_, e) => OnNodeClicked(e.Location);
            if (_viewer.DrawingPanel is Control panel) panel.MouseClick += (_, e) => OnNodeClicked(e.Location);
            _viewer.SizeChanged += (_, _) =>
            {
                if (!_fitPending) return;
                _fitPending = false;
                FitGraph();
            };

            Controls.Add(_viewer);
            Controls.Add(_bar);
            ResumeLayout(false);
        }

        /// <summary>数据源：宿主按「标签栏开着 ∪ 正在跑」给出节点，边由 lineage 记录取。</summary>
        internal Func<LineageGraph> Source { get; set; }

        /// <summary>点了某个节点：宿主负责把对应会话页摆到前台。</summary>
        internal event Action<string, string> OpenRequested;

        /// <summary>页不在前台就不重算布局（与表格视图同一套节拍约定）。</summary>
        internal void SetActive(bool active)
        {
            if (active) RefreshGraph(force: true);
        }

        /// <summary>
        /// 按当前数据重画。签名（节点集合/角色/标题/边/截断数）没变就不动——
        /// 重建会重置用户的缩放与节点位置。宿主每次状态刷新都会调它，所以按 1 秒节流：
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
            Draw(graph);
        }

        private static string Signature(LineageGraph graph)
        {
            var text = new StringBuilder();
            foreach (var node in graph.Nodes)
                text.Append(node.Id).Append('\u0001').Append(node.Role).Append('\u0001')
                    .Append(node.Title).Append('\u0002');
            foreach (var edge in graph.Edges)
                text.Append(edge.From).Append('>').Append(edge.To).Append('=').Append(edge.Purpose).Append('\u0002');
            text.Append(graph.Dropped);
            return text.ToString();
        }

        private void Draw(LineageGraph model)
        {
            var graph = new Msagl.Graph("lineage")
            {
                Attr =
                {
                    // 从左到右：源会话在左、衍生会话在右，和「衍生」这个方向一致
                    LayerDirection = Msagl.LayerDirection.LR,
                    NodeSeparation = 24,
                    LayerSeparation = 56,
                    MinNodeWidth = 90,
                    MinNodeHeight = 34,
                    BackgroundColor = ToMsagl(UiStyle.Page)
                }
            };

            string font = SystemFonts.MessageBoxFont?.Name ?? "Microsoft YaHei UI";
            foreach (var node in model.Nodes)
            {
                var item = graph.AddNode(node.Id);
                item.UserData = node;
                item.LabelText = LabelOf(node);
                item.Label.FontName = font;
                item.Label.FontSize = 9;
                item.Attr.Shape = Msagl.Shape.Box;
                bool loop = string.Equals(node.Role, "loop", StringComparison.OrdinalIgnoreCase);
                item.Attr.FillColor = loop ? ToMsagl(Color.FromArgb(243, 235, 255)) : ToMsagl(Color.FromArgb(232, 241, 255));
                item.Attr.Color = loop ? ToMsagl(UiStyle.Loop) : ToMsagl(UiStyle.Accent);
                item.Attr.LineWidth = 1;
                item.Attr.Padding = 4;
            }

            foreach (var edge in model.Edges)
            {
                var item = graph.AddEdge(edge.From, edge.To);
                item.UserData = edge;
                item.Attr.Color = ToMsagl(UiStyle.Muted);
                item.Attr.LineWidth = 1;
                item.Attr.ArrowheadAtTarget = Msagl.ArrowStyle.Normal;
                string text = PurposeText(edge.Purpose);
                if (text.Length == 0) continue;
                item.LabelText = text;
                item.Label.FontName = font;
                item.Label.FontSize = 8;
                item.Label.FontColor = ToMsagl(UiStyle.Muted);
            }

            _viewer.Graph = graph;
            // 布局在赋值时同步算完（AsyncLayout=false）：这里可以直接按算好的包围盒适配窗口。
            // 控件还没有尺寸时 FitGraph 会记下待办，等 SizeChanged 再补。
            _fitPending = true;
            FitGraph();
            _lblCount.Text = model.Truncated
                ? string.Format(Localization.T("关系图节点截断"), model.Nodes.Count, model.Dropped)
                : string.Format(Localization.T("关系图节点数"), model.Nodes.Count);
        }

        private void FitGraph()
        {
            if (_viewer.IsDisposed) return;
            if (_viewer.ClientSize.Width <= 0 || _viewer.ClientSize.Height <= 0)
            {
                _fitPending = true;
                return;
            }
            _fitPending = false;
            try { _viewer.FitGraphBoundingBox(); }
            catch (Exception ex) { AppLog.Warn("关系图适配窗口失败：" + ex.Message); }
        }

        private void OnNodeClicked(System.Drawing.Point location)
        {
            // GViewer 的 MouseClick 与 DrawingPanel 的 MouseClick 会各来一次：同一次点击只处理一遍
            int tick = Environment.TickCount;
            if (tick - _lastClickTick < 200) return;
            var hit = _viewer.ObjectUnderMouseCursor
                      ?? _viewer.SelectedObject as Msagl.IViewerObject;
            var data = hit?.DrawingObject is Msagl.Node node ? node.UserData as LineageNode : null;
            data ??= HitNode(location);
            if (data == null) return;
            _lastClickTick = tick;
            OpenRequested?.Invoke(data.Id, data.Role);
        }

        /// <summary>
        /// 兜底命中：GViewer 的命中对象要靠它自己的鼠标事件维护，没走过 MouseMove 时为空。
        /// 拿视图变换的逆把点换算回图坐标，再看落在哪个节点的包围盒里。
        /// </summary>
        private LineageNode HitNode(System.Drawing.Point location)
        {
            var graph = _viewer.Graph;
            if (graph == null) return null;
            try
            {
                var point = _viewer.Transform.Inverse * new MsaglPoint(location.X, location.Y);
                foreach (var node in graph.Nodes)
                    if (node.BoundingBox.Contains(point)) return node.UserData as LineageNode;
            }
            catch (Exception ex)
            {
                AppLog.Warn("关系图命中失败：" + ex.Message);
            }
            return null;
        }

        /// <summary>节点两行：标题 + 会话 id（id 是回溯与跳转的唯一依据，标题可能重名）。</summary>
        private static string LabelOf(LineageNode node)
        {
            string title = node.Title ?? "";
            if (title.Length > 28) title = title[..28] + "…";
            if (title.Length == 0) title = node.Id;
            return title + "\n" + node.Id;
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

        private static string LegendText()
            => Localization.T("Worker 会话") + " · " + Localization.T("Loop 会话") + " · "
               + Localization.T("箭头指向衍生会话");

        private static Msagl.Color ToMsagl(System.Drawing.Color color) => new(color.R, color.G, color.B);

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_viewer.OutsideAreaBrush is IDisposable brush) brush.Dispose();
                _viewer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
