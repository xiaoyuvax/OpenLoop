using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 「侧栏视图」左栏的项目与会话浏览器（取代 TCF 所在的左栏位置）：
    /// 上半 = 工作区列表（每个工作区一行，点开折叠展开其下的会话；旁路会话只出现在这里）；
    /// 下半 = 最近的会话列表（Worker + Loop 按最后活动时间倒序合并，每条带状态图标，与 Tab 页同源）。
    /// 配色与「会话」页项目栏同一份色板（<see cref="WorkspacePalette"/>）。
    /// </summary>
    internal sealed partial class SidebarExplorer : UserControl
    {
        private readonly Dictionary<(string Svg, int Size), Bitmap> _rendered = new();
        private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
        private bool _refreshing;
        private int _phase;
        private string _recentSig = "";
        private int _recentCapacity;
        private string _projectsSig = "";
        private List<Session> _lastSessions = new();
        private List<LoopRef> _lastLoops = new();
        private List<string> _lastProjects = new();

        internal Func<IEnumerable<Session>> Sessions { get; set; }
        internal Func<IEnumerable<LoopRef>> Loops { get; set; }
        internal Func<IEnumerable<string>> Projects { get; set; }
        internal Func<LoopRef, LoopView> LiveLoop { get; set; }

        /// <summary>单击一条会话（工作区列表会话行 / 最近会话）：参数是 Session 或 LoopRef。</summary>
        internal event Action<object> OpenRequested;

        /// <summary>工作区条目右键菜单（与「会话」页项目栏同一套动作）。</summary>
        internal event Action<string> OpenActiveRequested;
        internal event Action<string> NewSessionRequested;
        internal event Action<string> LedgerRequested;
        internal event Action<string> RemoveProjectRequested;

        /// <summary>右上角 X：退出侧栏视图，回到默认的标签页视图。</summary>
        internal event Action CloseRequested;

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

        /// <summary>
        /// 呼吸节拍只改图标那一格，不能走 Invalidate：native ListBox 的局部失效会在裁剪区里
        /// 重跑整行 DrawItem（含文字重排与焦点框），选中行整条文字跟着抖。
        /// 这里直接拿控件的 Graphics 往图标矩形里贴位图（先铺回该行底色，否则半透明边缘会叠帧），文字、焦点框一律不碰。
        /// </summary>
        private static void PaintIconOnly(ListBox list, Rectangle iconRect, Bitmap bmp, Color back)
        {
            if (list == null || list.IsDisposed || !list.IsHandleCreated || bmp == null) return;
            if (iconRect.Width <= 0 || iconRect.Height <= 0) return;
            if (iconRect.Bottom <= 0 || iconRect.Top >= list.ClientSize.Height) return;   // 行已滚出可视区
            try
            {
                using var g = list.CreateGraphics();
                using (var brush = new SolidBrush(back)) g.FillRectangle(brush, iconRect);
                g.SetClip(iconRect);
                g.DrawImage(bmp, iconRect);
            }
            catch
            {
                // 控件正在销毁/未显示：本拍跳过，下一拍再来
            }
        }

        private static Color RowBack(bool selected) => selected
            ? (UiStyle.Theme == AppTheme.Dark ? UiStyle.SecondaryBack : SessionVisuals.Blend(UiStyle.Accent, 0.12))
            : UiStyle.Surface;

        public SidebarExplorer()
        {
            InitializeComponent();
            // 行高与「会话」页项目栏同一量级（9pt 字体 + 28px 头像），按 DPI 取整
            _projects.ItemHeight = Math.Max(_projects.Font.Height + 10, Dip(36));
            _recent.Resize += (_, _) => OnRecentViewportResized();
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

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
                _lastProjects = projects;

                BuildProjects(projects, sessions, loops);
                BuildRecent(sessions, loops);
            }
            finally
            {
                _refreshing = false;
            }
        }

        /// <summary>只重建「最近会话」列表（状态变化时走这里，不动工作区列表、不丢展开状态）。</summary>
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

        /// <summary>工作区行（展开时其后跟它的会话行）。列表扁平存放，靠 Row 的 Kind 区分。</summary>
        private sealed class ProjectRow
        {
            internal string Kind;       // "ws" | "session"
            internal string Path;       // 所属工作区
            internal string Text;
            internal object Owner;      // Session / LoopRef
            internal string IconSvg;
            internal bool Expanded;
            internal bool HasChildren;
            internal bool Running;

            public override string ToString() => Text;
        }

        private void BuildProjects(List<string> projects, List<Session> sessions, List<LoopRef> loops)
        {
            int height = Math.Max(_projects.Font.Height + 10, Dip(36));
            if (_projects.ItemHeight != height) _projects.ItemHeight = height;

            var rows = new List<ProjectRow>();
            foreach (string path in projects)
            {
                var children = new List<ProjectRow>();
                foreach (var s in sessions.Where(s => Paths.Same(s.Workspace, path))
                             .OrderByDescending(s => s.LastActiveAt))
                {
                    children.Add(new ProjectRow
                    {
                        Kind = "session",
                        Path = path,
                        Text = SessionRowText(s),
                        Owner = s,
                        IconSvg = IconSvgOf(s, 0),
                        Running = IsRunningOwner(s, null)
                    });
                }
                foreach (var l in loops.Where(l => Paths.Same(l.Workspace, path))
                             .OrderByDescending(l => l.UpdatedAt))
                {
                    var live = LiveLoop?.Invoke(l);
                    children.Add(new ProjectRow
                    {
                        Kind = "session",
                        Path = path,
                        Text = LoopRowText(l),
                        Owner = l,
                        IconSvg = IconSvgOf(l, 0),
                        Running = IsRunningOwner(l, live)
                    });
                }
                bool expanded = _expanded.Contains(path) && children.Count > 0;
                var head = new ProjectRow
                {
                    Kind = "ws",
                    Path = path,
                    Text = ProjectName(path),
                    Expanded = expanded,
                    HasChildren = children.Count > 0
                };
                rows.Add(head);
                if (expanded) rows.AddRange(children);
            }

            string sig = string.Join("\n", rows.Select(r =>
                r.Kind + "\u0001" + r.Path + "\u0001" + r.Text + "\u0001" + r.IconSvg + "\u0001"
                + (r.Expanded ? "1" : "0")));
            if (string.Equals(sig, _projectsSig, StringComparison.Ordinal) && _projects.Items.Count == rows.Count)
            {
                for (int i = 0; i < rows.Count; i++)
                    if (_projects.Items[i] is ProjectRow item) item.Running = rows[i].Running;
                return;
            }
            _projectsSig = sig;

            _projects.BeginUpdate();
            try
            {
                string selectedKey = ProjectKeyOf(_projects.SelectedItem as ProjectRow);
                int top = _projects.TopIndex;
                _projects.Items.Clear();
                foreach (var r in rows) _projects.Items.Add(r);
                if (selectedKey != null)
                {
                    for (int i = 0; i < _projects.Items.Count; i++)
                    {
                        if (ProjectKeyOf(_projects.Items[i] as ProjectRow) != selectedKey) continue;
                        _projects.SelectedIndex = i;
                        break;
                    }
                }
                if (top > 0 && top < _projects.Items.Count) _projects.TopIndex = top;
            }
            finally
            {
                _projects.EndUpdate();
            }
            _projects.Invalidate();
        }

        /// <summary>单击：工作区行展开/折叠它的会话；会话行单击即打开。</summary>
        private void OnProjectMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            int index = _projects.IndexFromPoint(e.Location);
            if (index < 0 || index >= _projects.Items.Count) return;
            if (_projects.Items[index] is not ProjectRow row) return;
            if (row.Kind == "ws")
            {
                if (!row.HasChildren) return;
                if (!_expanded.Remove(row.Path)) _expanded.Add(row.Path);
                BuildProjects(_lastProjects, _lastSessions, _lastLoops);
            }
            else if (row.Owner != null)
            {
                OpenRequested?.Invoke(row.Owner);
            }
        }

        /// <summary>工作区行右键：与会话页项目栏同一套菜单（打开活动会话 / 打开路径 / 复制路径 / 新建会话 / 记忆账本 / 删除项目）。</summary>
        private void OnProjectMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            int index = _projects.IndexFromPoint(e.Location);
            if (index < 0 || index >= _projects.Items.Count) return;
            if (_projects.Items[index] is not ProjectRow row || row.Kind != "ws") return;
            string path = row.Path;
            _projects.SelectedIndex = index;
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
            AntdUI.ContextMenuStrip.open(_projects, selected =>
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

        /// <summary>工作区行自绘：头像 + 名称 + 展开箭头；会话行缩进 + 状态图标 + 标题。</summary>
        private void OnProjectDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _projects.Items.Count) return;
            if (_projects.Items[e.Index] is not ProjectRow row) return;
            bool selected = (e.State & DrawItemState.Selected) != 0 && row.Kind == "ws";
            using (var brush = new SolidBrush(RowBack(selected)))
                e.Graphics.FillRectangle(brush, e.Bounds);

            if (row.Kind == "ws")
            {
                int size = Dip(28);
                var avatar = UiIcons.Avatar(row.Text, WorkspacePalette.ColorFor(row.Path), size);
                int x = e.Bounds.X + Dip(4);
                e.Graphics.DrawImage(avatar, new Rectangle(x, e.Bounds.Y + (e.Bounds.Height - size) / 2, size, size));
                int textLeft = x + size + Dip(8);
                int arrow = row.HasChildren ? Dip(12) : 0;
                var textRect = new Rectangle(textLeft, e.Bounds.Y,
                    Math.Max(0, e.Bounds.Right - textLeft - arrow - Dip(4)), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, row.Text, _projects.Font, textRect, UiStyle.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (row.HasChildren)
                {
                    string chevronSvg = row.Expanded ? UiIcons.PanelOpen : UiIcons.PanelClose;
                    var bmp = RenderIcon(UiIcons.Of(chevronSvg, UiStyle.Muted), Dip(12));
                    if (bmp != null)
                    {
                        int ax = e.Bounds.Right - Dip(16);
                        e.Graphics.DrawImage(bmp, new Rectangle(ax, e.Bounds.Y + (e.Bounds.Height - Dip(12)) / 2, Dip(12), Dip(12)));
                    }
                }
            }
            else
            {
                int size = Dip(16);
                int x = e.Bounds.X + Dip(28);
                string svg = row.Running ? IconSvgOf(row.Owner) : row.IconSvg;
                var bmp = RenderIcon(svg, size);
                if (bmp != null)
                    e.Graphics.DrawImage(bmp, new Rectangle(x, e.Bounds.Y + (e.Bounds.Height - size) / 2, size, size));
                int textLeft = x + size + Dip(6);
                var textRect = new Rectangle(textLeft, e.Bounds.Y,
                    Math.Max(0, e.Bounds.Right - textLeft - Dip(4)), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, row.Text, _projects.Font, textRect, UiStyle.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            if (selected) e.DrawFocusRectangle();
        }

        private void BuildRecent(List<Session> sessions, List<LoopRef> loops)
        {
            int height = RecentItemHeight();
            if (_recent.ItemHeight != height) _recent.ItemHeight = height;

            // 最近会话：Worker 按 LastActiveAt、Loop 按 UpdatedAt 合并倒序；
            // 展示条数 = 视口能完整放下的行数（不出现滚动条），窗口/屏幕越高条数越多
            int capacity = RecentCapacity(_recent.ClientSize.Height, height);
            _recentCapacity = capacity;
            var recent = sessions
                .Select(s => (At: new DateTimeOffset(s.LastActiveAt), Owner: (object)s, Text: SessionRowText(s)))
                .Concat(loops.Select(l => (At: l.UpdatedAt, Owner: (object)l, Text: LoopRowText(l))))
                .OrderByDescending(x => x.At)
                .Take(capacity)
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
                string selectedKey = _recent.SelectedItem is RecentItem selected ? IdOfOwner(selected.Owner) : null;
                int top = _recent.TopIndex;
                _recent.Items.Clear();
                foreach (var x in rows)
                    _recent.Items.Add(new RecentItem(x.Text, x.Owner, x.Icon, x.Running));
                if (selectedKey != null)
                {
                    for (int i = 0; i < _recent.Items.Count; i++)
                    {
                        if (IdOfOwner(((RecentItem)_recent.Items[i]).Owner) != selectedKey) continue;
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

        private int RecentItemHeight() => Math.Max(_recent.Font.Height + 4, Dip(30));

        /// <summary>视口里能完整放下的行数（竖向不出现滚动条的最大条数）：视口高度 ÷ 行高，向下取整。</summary>
        internal static int RecentCapacity(int viewportHeight, int itemHeight)
        {
            if (viewportHeight <= 0 || itemHeight <= 0) return 0;
            return viewportHeight / itemHeight;
        }

        /// <summary>视口高度变了（窗口/屏幕尺寸变化、侧栏显隐）：条数跟着变，容量变了才重建。</summary>
        private void OnRecentViewportResized()
        {
            if (IsDisposed || _refreshing) return;
            if (RecentCapacity(_recent.ClientSize.Height, RecentItemHeight()) == _recentCapacity) return;
            RefreshRecent();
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
                // 只改运行中条目的左侧图标那一格：直接往列表 Graphics 上贴位图，不触发整行 DrawItem
                for (int i = 0; i < _recent.Items.Count; i++)
                {
                    if (_recent.Items[i] is not RecentItem r || !r.Running) continue;
                    var rect = _recent.GetItemRectangle(i);
                    if (rect.Height <= 0) continue;
                    int size = Dip(16);
                    var bmp = RenderIcon(IconSvgOf(r.Owner), size);
                    if (bmp == null) continue;
                    var iconRect = new Rectangle(rect.X + Dip(4), rect.Y + (rect.Height - size) / 2, size, size);
                    bool selectedRow = _recent.SelectedIndex == i;
                    PaintIconOnly(_recent, iconRect, bmp, RowBack(selectedRow));
                }
                for (int i = 0; i < _projects.Items.Count; i++)
                {
                    if (_projects.Items[i] is not ProjectRow p || !p.Running) continue;
                    var rect = _projects.GetItemRectangle(i);
                    if (rect.Height <= 0) continue;
                    int size = Dip(16);
                    var bmp = RenderIcon(IconSvgOf(p.Owner), size);
                    if (bmp == null) continue;
                    var iconRect = new Rectangle(rect.X + Dip(28), rect.Y + (rect.Height - size) / 2, size, size);
                    bool selectedRow = _projects.SelectedIndex == i && p.Kind == "ws";
                    PaintIconOnly(_projects, iconRect, bmp, RowBack(selectedRow));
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

        /// <summary>列表重建后按它把选中行找回：工作区行按路径，会话行按 owner 身份（LoopRef 每次 List 都是新对象，不能用引用比）。</summary>
        private static string ProjectKeyOf(ProjectRow row) => row == null ? null
            : row.Kind == "ws" ? "ws\u0001" + row.Path
            : "s\u0001" + IdOfOwner(row.Owner);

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

        /// <summary>「工作区」标题行右侧的 X：退出侧栏视图（回到默认标签页视图）。</summary>
        private void OnCloseSidebarClick(object sender, EventArgs e) => CloseRequested?.Invoke();

        /// <summary>「工作区」标题行右侧的新建会话按钮：按当前选中的工作区节点开新会话；选中会话节点时用其所属工作区；没选就是「新建项目」（空路径）。</summary>
        private void OnNewSessionClick(object sender, EventArgs e)
        {
            string path = _projects.SelectedItem is ProjectRow row ? row.Path ?? "" : "";
            NewSessionRequested?.Invoke(path);
        }

        /// <summary>单击最近会话即切换/打开（键盘上下键不动：只有鼠标点选才触发）。</summary>
        private void OnRecentMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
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
            using (var brush = new SolidBrush(RowBack(selected)))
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
