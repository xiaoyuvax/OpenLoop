using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 「侧栏视图」左栏的项目与会话浏览器（取代 TCF 所在的左栏位置）：
    /// 上半 = 工作区树（会话折叠在每个工作区下，默认折叠不展开，旁路会话只出现在这里）；
    /// 下半 = 最近的会话列表（Worker + Loop 按最后活动时间倒序合并，每条带状态图标，与 Tab 页同源）。
    /// 配色与「会话」页项目栏同一份色板（<see cref="WorkspacePalette"/>）。
    /// </summary>
    internal sealed partial class SidebarExplorer : UserControl
    {
        private ImageList _icons;
        private readonly Dictionary<string, string> _iconKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string Svg, int Size), Bitmap> _rendered = new();
        private bool _refreshing;
        private int _phase;
        private string _recentSig = "";
        private List<Session> _lastSessions = new();
        private List<LoopRef> _lastLoops = new();

        internal Func<IEnumerable<Session>> Sessions { get; set; }
        internal Func<IEnumerable<LoopRef>> Loops { get; set; }
        internal Func<IEnumerable<string>> Projects { get; set; }
        internal Func<LoopRef, LoopView> LiveLoop { get; set; }

        /// <summary>双击一条会话（或最近会话）：参数是 Session 或 LoopRef。</summary>
        internal event Action<object> OpenRequested;

        /// <summary>工作区条目右键菜单（与「会话」页项目栏同一套动作）。</summary>
        internal event Action<string> OpenActiveRequested;
        internal event Action<string> NewSessionRequested;
        internal event Action<string> LedgerRequested;
        internal event Action<string> RemoveProjectRequested;

        /// <summary>自绘列表要双缓冲 + 不擦背景，否则呼吸节拍每 100ms 重绘会闪。</summary>
        private sealed class BufferedListBox : ListBox
        {
            public BufferedListBox()
            {
                DoubleBuffered = true;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x0014) { m.Result = (IntPtr)1; return; }   // WM_ERASEBKGND：整行由 DrawItem 覆盖
                base.WndProc(ref m);
            }
        }

        public SidebarExplorer()
        {
            InitializeComponent();
            // 行高与「会话」页项目栏同一量级（9pt 字体 + 28px 头像），按 DPI 取整
            _tree.ItemHeight = Math.Max(_tree.Font.Height + 10, Dip(36));
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private void EnsureIcons()
        {
            if (_icons != null) return;
            _icons = new ImageList { ImageSize = new Size(28, 28), ColorDepth = ColorDepth.Depth32Bit };
            _tree.ImageList = _icons;
        }

        private string IconKeyFor(string workspace, string name)
        {
            EnsureIcons();
            string color = WorkspacePalette.ColorFor(workspace).ToArgb().ToString("X8", CultureInfo.InvariantCulture);
            string key = (name ?? "").ToUpperInvariant() + "|" + color;
            if (!_iconKeys.ContainsKey(key))
            {
                _icons.Images.Add(key, UiIcons.Avatar(name, WorkspacePalette.ColorFor(workspace), 28));
                _iconKeys[key] = key;
            }
            return key;
        }

        private string IconKeyForSvg(string svg)
        {
            if (string.IsNullOrEmpty(svg)) return null;
            EnsureIcons();
            string key = "svg|" + svg;
            if (_iconKeys.ContainsKey(key)) return key;
            var bmp = RenderIcon(svg, 28);
            if (bmp == null) return null;
            _icons.Images.Add(key, bmp);
            _iconKeys[key] = key;
            return key;
        }

        /// <summary>SVG → 位图（AntdUI 自带渲染，SVG 内已带填充色，不再传 color）；按（SVG, 尺寸）缓存。</summary>
        private Bitmap RenderIcon(string svg, int size)
        {
            if (string.IsNullOrEmpty(svg) || size <= 0) return null;
            var key = (svg, size);
            if (_rendered.TryGetValue(key, out var cached)) return cached;
            if (_rendered.Count > 512) _rendered.Clear();
            Bitmap bmp;
            try
            {
                bmp = AntdUI.SvgExtend.SvgToBmp(svg, size, size, null);
            }
            catch
            {
                return null;
            }
            if (bmp == null) return null;
            _rendered[key] = bmp;
            return bmp;
        }

        /// <summary>会话状态图标 SVG：与 Tab 页 / 表格视图同源（<see cref="SessionVisuals.Icon"/>）。</summary>
        private string IconSvgOf(object owner) => IconSvgOf(owner, _phase);

        private string IconSvgOf(object owner, int phase)
        {
            switch (owner)
            {
                case Session s:
                    return SessionVisuals.Icon(s, false, phase);
                case LoopRef l:
                    var live = LiveLoop?.Invoke(l);
                    if (live != null) return SessionVisuals.Icon(live, false, phase);
                    string purpose = string.IsNullOrWhiteSpace(l?.Id)
                        ? ""
                        : SessionLineage.Get(l.Id)?.Purpose ?? "";
                    return SessionVisuals.Icon(SessionVisualKind.Idle, SessionState.Idle, isLoop: true,
                        sideWork: false, phase, isBot: false, purpose: purpose);
                default:
                    return null;
            }
        }

        private static bool IsRunningOwner(object owner, LoopView live) => owner switch
        {
            Session s => SessionVisuals.IsRunning(s),
            LoopRef => SessionVisuals.IsRunning(live),
            _ => false
        };

        internal void RefreshList()
        {
            if (IsDisposed || _refreshing) return;
            _refreshing = true;
            try
            {
                var sessions = (Sessions?.Invoke() ?? [])
                    .Where(s => !string.IsNullOrWhiteSpace(s.Workspace)
                        && !OpenLoop.Service.Storage.ChatHistory.IsTempWorkspace(s.Workspace))
                    .ToList();
                var loops = (Loops?.Invoke() ?? [])
                    .Where(l => !string.IsNullOrWhiteSpace(l.Workspace)
                        && !OpenLoop.Service.Storage.ChatHistory.IsTempWorkspace(l.Workspace))
                    .ToList();
                _lastSessions = sessions;
                _lastLoops = loops;
                var projects = Paths.Dedup((Projects?.Invoke() ?? [])
                    .Concat(sessions.Select(s => s.Workspace))
                    .Concat(loops.Select(l => l.Workspace))
                    .Where(w => !string.IsNullOrWhiteSpace(w)
                        && !OpenLoop.Service.Storage.ChatHistory.IsTempWorkspace(w)))
                    .OrderBy(w => w, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (TreeNode root in _tree.Nodes)
                    if (root.IsExpanded && root.Tag is string path) expanded.Add(path);

                _tree.BeginUpdate();
                try
                {
                    _tree.Nodes.Clear();
                    foreach (string path in projects)
                    {
                        string name = ProjectName(path);
                        var root = new TreeNode(name)
                        {
                            Tag = path,
                            ImageKey = IconKeyFor(path, name),
                            SelectedImageKey = IconKeyFor(path, name),
                            ToolTipText = path
                        };
                        foreach (var s in sessions.Where(s => Paths.Same(s.Workspace, path))
                                     .OrderByDescending(s => s.LastActiveAt))
                        {
                            string icon = IconKeyForSvg(IconSvgOf(s, 0));
                            root.Nodes.Add(new TreeNode(SessionRowText(s))
                            {
                                Tag = s,
                                ImageKey = icon,
                                SelectedImageKey = icon,
                                ToolTipText = s.Id
                            });
                        }
                        foreach (var l in loops.Where(l => Paths.Same(l.Workspace, path))
                                     .OrderByDescending(l => l.UpdatedAt))
                        {
                            string icon = IconKeyForSvg(IconSvgOf(l, 0));
                            root.Nodes.Add(new TreeNode(LoopRowText(l))
                            {
                                Tag = l,
                                ImageKey = icon,
                                SelectedImageKey = icon,
                                ToolTipText = l.SessionId
                            });
                        }
                        _tree.Nodes.Add(root);
                        if (expanded.Contains(path)) root.Expand();
                    }
                }
                finally
                {
                    _tree.EndUpdate();
                }

                BuildRecent(sessions, loops);
            }
            finally
            {
                _refreshing = false;
            }
        }

        /// <summary>只重建「最近会话」列表（状态变化时走这里，不动树、不丢展开状态）。</summary>
        internal void RefreshRecent()
        {
            if (IsDisposed || _refreshing) return;
            _refreshing = true;
            try
            {
                BuildRecent(_lastSessions, _lastLoops);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void BuildRecent(List<Session> sessions, List<LoopRef> loops)
        {
            int height = Math.Max(_recent.Font.Height + 4, Dip(30));
            if (_recent.ItemHeight != height) _recent.ItemHeight = height;

            // 最近会话：Worker 按 LastActiveAt、Loop 按 UpdatedAt 合并倒序取前 20
            var recent = sessions
                .Select(s => (At: new DateTimeOffset(s.LastActiveAt), Owner: (object)s, Text: SessionRowText(s)))
                .Concat(loops.Select(l => (At: l.UpdatedAt, Owner: (object)l, Text: LoopRowText(l))))
                .OrderByDescending(x => x.At)
                .Take(20)
                .ToList();
            // 内容与图标都没变就不重建（3 秒一次的同步也会走 RefreshOverview，免得列表反复清空重加闪一下）
            // 签名用相位 0 的静态图标：运行中的呼吸帧变化不算「变了」，由绘制时按当前相位现取
            var rows = recent.Select(x =>
            {
                var live = x.Owner is LoopRef l ? LiveLoop?.Invoke(l) : null;
                return (x.Owner, x.Text, Icon: IconSvgOf(x.Owner, 0), Running: IsRunningOwner(x.Owner, live));
            }).ToList();
            string sig = string.Join("\n", rows.Select(r =>
                IdOfOwner(r.Owner) + "\u0001" + r.Text + "\u0001" + r.Icon));
            if (string.Equals(sig, _recentSig, StringComparison.Ordinal) && _recent.Items.Count == rows.Count)
            {
                for (int i = 0; i < rows.Count; i++)
                    if (_recent.Items[i] is RecentItem item) item.Running = rows[i].Running;
                return;
            }
            _recentSig = sig;
            _recent.BeginUpdate();
            try
            {
                object selected = _recent.SelectedItem is RecentItem r ? r.Owner : null;
                int top = _recent.TopIndex;
                _recent.Items.Clear();
                foreach (var x in rows)
                    _recent.Items.Add(new RecentItem(x.Text, x.Owner, x.Icon, x.Running));
                if (selected != null)
                {
                    for (int i = 0; i < _recent.Items.Count; i++)
                    {
                        if (!ReferenceEquals(((RecentItem)_recent.Items[i]).Owner, selected)) continue;
                        _recent.SelectedIndex = i;
                        break;
                    }
                }
                // 重建后保住滚动位置（否则列表跳回顶部，看着像在抖）
                if (top > 0 && top < _recent.Items.Count) _recent.TopIndex = top;
            }
            finally
            {
                _recent.EndUpdate();
            }
            _recent.Invalidate();
        }

        /// <summary>呼吸节拍：运行中的会话图标跟着 Tab 页同相位重绘；返回是否还有运行中的条目。</summary>
        internal bool TickPulse(int phase)
        {
            bool changed = phase != _phase;
            _phase = phase;
            bool running = false;
            foreach (var item in _recent.Items)
            {
                if (item is not RecentItem r) continue;
                if (r.Owner is Session or LoopRef)
                {
                    var live = r.Owner is LoopRef l ? LiveLoop?.Invoke(l) : null;
                    r.Running = IsRunningOwner(r.Owner, live);
                }
                if (r.Running) running = true;
            }
            if (running && changed)
            {
                // 只重绘运行中条目的左侧图标区：整行/整表 100ms 重绘会抖
                int iconWidth = Dip(4) + Dip(16) + Dip(6);
                for (int i = 0; i < _recent.Items.Count; i++)
                {
                    if (_recent.Items[i] is not RecentItem r || !r.Running) continue;
                    var rect = _recent.GetItemRectangle(i);
                    _recent.Invalidate(new Rectangle(rect.X, rect.Y, Math.Min(iconWidth, rect.Width), rect.Height));
                }
            }
            return running;
        }

        private static string IdOfOwner(object owner) => owner switch
        {
            Session s => s.Id,
            LoopRef l => l.Workspace + "|" + l.SessionId,
            _ => ""
        };

        private sealed class RecentItem
        {
            internal readonly object Owner;
            internal readonly string IconSvg;
            internal bool Running;
            private readonly string _text;

            internal RecentItem(string text, object owner, string iconSvg, bool running)
            {
                _text = text;
                Owner = owner;
                IconSvg = iconSvg;
                Running = running;
            }

            public override string ToString() => _text;
        }

        private static string SessionRowText(Session s)
        {
            string prefix = s.IsSideWork || string.Equals(s.Purpose, SessionLineage.Btw, StringComparison.OrdinalIgnoreCase)
                ? Localization.T("旁路") + " · "
                : "";
            return prefix + s.Title;
        }

        private static string LoopRowText(LoopRef l)
        {
            return Session.ComposeTitle(l.Workspace, l.Title ?? "");
        }

        private static string ProjectName(string path)
        {
            try
            {
                string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return string.IsNullOrEmpty(name) ? path : name;
            }
            catch
            {
                return path;
            }
        }

        private void OnTreeNodeDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Node?.Tag is Session or LoopRef) OpenRequested?.Invoke(e.Node.Tag);
        }

        /// <summary>工作区节点：单击即展开/折叠（不靠小箭头）；子会话节点单击不动，双击打开。</summary>
        private void OnTreeNodeClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.Node == null || e.Clicks > 1) return;
            if (e.Node.Tag is not string) return;
            if (e.Node.Nodes.Count == 0) return;
            // 点在展开箭头上：交给 TreeView 自己处理，别折两次
            if (e.Location.X < e.Node.Bounds.Left) return;
            if (e.Node.IsExpanded) e.Node.Collapse(); else e.Node.Expand();
        }

        /// <summary>工作区节点右键：与会话页项目栏同一套菜单（打开活动会话 / 打开路径 / 复制路径 / 新建会话 / 记忆账本 / 删除项目）。</summary>
        private void OnTreeMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var node = _tree.GetNodeAt(e.Location);
            if (node?.Tag is not string path) return;
            _tree.SelectedNode = node;
            var items = new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localization.T("打开活动会话")) { ID = "openactive" },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("打开工作区路径")) { ID = "open" },
                new AntdUI.ContextMenuStripItem(Localization.T("复制路径")) { ID = "copy" },
                new AntdUI.ContextMenuStripItem(Localization.T("新建会话")) { ID = "new" },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("记忆账本")) { ID = "ledger" },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("删除项目")) { ID = "delete" }
            };
            AntdUI.ContextMenuStrip.open(_tree, selected =>
            {
                switch (selected?.ID)
                {
                    case "openactive": OpenActiveRequested?.Invoke(path); break;
                    case "open":
                        if (!Directory.Exists(path)) { AppLog.Warn("打开项目目录失败：" + path); return; }
                        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
                        catch (Exception ex) { AppLog.Warn("打开项目目录失败：" + ex.Message); }
                        break;
                    case "copy":
                        try { Clipboard.SetText(path); } catch (Exception ex) { AppLog.Warn("复制路径失败：" + ex.Message); }
                        break;
                    case "new": NewSessionRequested?.Invoke(path); break;
                    case "ledger": LedgerRequested?.Invoke(path); break;
                    case "delete": RemoveProjectRequested?.Invoke(path); break;
                }
            }, items);
        }

        /// <summary>双击最近会话：打开或替换标签页（与单击同一入口）。</summary>
        private void OnRecentDoubleClick(object sender, EventArgs e)
        {
            if (_recent.SelectedItem is RecentItem r) OpenRequested?.Invoke(r.Owner);
        }

        /// <summary>单击最近会话即切换/打开（键盘上下键不动：只有鼠标点选才触发）；双击由 DoubleClick 处理，这里不重复触发。</summary>
        private void OnRecentMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.Clicks > 1) return;
            int index = _recent.IndexFromPoint(e.Location);
            if (index < 0 || index >= _recent.Items.Count) return;
            if (_recent.Items[index] is RecentItem r) OpenRequested?.Invoke(r.Owner);
        }

        /// <summary>最近会话自绘：左侧状态图标（与 Tab 页同源）+ 标题，选中行按主题淡染。</summary>
        private void OnRecentDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _recent.Items.Count) return;
            if (_recent.Items[e.Index] is not RecentItem item) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color back = selected
                ? (UiStyle.Theme == AppTheme.Dark ? UiStyle.SecondaryBack : SessionVisuals.Blend(UiStyle.Accent, 0.12))
                : UiStyle.Surface;
            using (var brush = new SolidBrush(back))
                e.Graphics.FillRectangle(brush, e.Bounds);

            int size = Dip(16);
            int x = e.Bounds.X + Dip(4);
            // 运行中的条目按当前呼吸相位现取 SVG（与 Tab 页同节拍）；其余用建项时的静态图标
            string svg = item.Running ? IconSvgOf(item.Owner) : item.IconSvg;
            var bmp = RenderIcon(svg, size);
            if (bmp != null)
                e.Graphics.DrawImage(bmp, new Rectangle(x, e.Bounds.Y + (e.Bounds.Height - size) / 2, size, size));

            int textLeft = x + size + Dip(6);
            var textRect = new Rectangle(textLeft, e.Bounds.Y,
                Math.Max(0, e.Bounds.Right - textLeft - Dip(2)), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, item.ToString(), _recent.Font, textRect, UiStyle.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (selected) e.DrawFocusRectangle();
        }
    }
}
