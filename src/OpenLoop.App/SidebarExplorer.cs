using System.Drawing;
using System.Globalization;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 「侧栏视图」左栏的项目与会话浏览器（取代 TCF 所在的左栏位置）：
    /// 上半 = 工作区树（会话折叠在每个工作区下，默认折叠不展开，旁路会话只出现在这里）；
    /// 下半 = 最近的会话列表（Worker + Loop 按最后活动时间倒序合并）。
    /// 配色与「会话」页项目栏同一份色板（<see cref="WorkspacePalette"/>）。
    /// </summary>
    internal sealed partial class SidebarExplorer : UserControl
    {
        private ImageList _icons;
        private readonly Dictionary<string, string> _iconKeys = new(StringComparer.OrdinalIgnoreCase);
        private bool _refreshing;

        internal Func<IEnumerable<Session>> Sessions { get; set; }
        internal Func<IEnumerable<LoopRef>> Loops { get; set; }
        internal Func<IEnumerable<string>> Projects { get; set; }

        /// <summary>双击一条会话：参数是 Session 或 LoopRef。</summary>
        internal event Action<object> OpenRequested;

        public SidebarExplorer()
        {
            InitializeComponent();
        }

        private void EnsureIcons()
        {
            if (_icons != null) return;
            _icons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            _tree.ImageList = _icons;
        }

        private string IconKeyFor(string workspace, string name)
        {
            EnsureIcons();
            string color = WorkspacePalette.ColorFor(workspace).ToArgb().ToString("X8", CultureInfo.InvariantCulture);
            string key = (name ?? "").ToUpperInvariant() + "|" + color;
            if (!_iconKeys.ContainsKey(key))
            {
                _icons.Images.Add(key, UiIcons.Avatar(name, WorkspacePalette.ColorFor(workspace), 16));
                _iconKeys[key] = key;
            }
            return key;
        }

        internal void RefreshList()
        {
            if (IsDisposed || _refreshing) return;
            _refreshing = true;
            try
            {
                var sessions = (Sessions?.Invoke() ?? []).ToList();
                var loops = (Loops?.Invoke() ?? []).ToList();
                var projects = Paths.Dedup((Projects?.Invoke() ?? [])
                    .Concat(sessions.Select(s => s.Workspace))
                    .Concat(loops.Select(l => l.Workspace))
                    .Where(w => !string.IsNullOrWhiteSpace(w)))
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
                            root.Nodes.Add(new TreeNode(SessionRowText(s))
                            {
                                Tag = s,
                                ImageKey = "session",
                                SelectedImageKey = "session",
                                ToolTipText = s.Id
                            });
                        }
                        foreach (var l in loops.Where(l => Paths.Same(l.Workspace, path))
                                     .OrderByDescending(l => l.UpdatedAt))
                        {
                            root.Nodes.Add(new TreeNode(LoopRowText(l))
                            {
                                Tag = l,
                                ImageKey = "loop",
                                SelectedImageKey = "loop",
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

                // 最近会话：Worker 按 LastActiveAt、Loop 按 UpdatedAt 合并倒序取前 20
                var recent = sessions
                    .Select(s => (At: new DateTimeOffset(s.LastActiveAt), Owner: (object)s, Text: SessionRowText(s)))
                    .Concat(loops.Select(l => (At: l.UpdatedAt, Owner: (object)l, Text: LoopRowText(l))))
                    .OrderByDescending(x => x.At)
                    .Take(20)
                    .ToList();
                _recent.BeginUpdate();
                try
                {
                    object selected = _recent.SelectedItem is RecentItem r ? r.Owner : null;
                    _recent.Items.Clear();
                    foreach (var x in recent)
                        _recent.Items.Add(new RecentItem(x.Text, x.Owner));
                    if (selected != null)
                    {
                        for (int i = 0; i < _recent.Items.Count; i++)
                        {
                            if (!ReferenceEquals(((RecentItem)_recent.Items[i]).Owner, selected)) continue;
                            _recent.SelectedIndex = i;
                            break;
                        }
                    }
                }
                finally
                {
                    _recent.EndUpdate();
                }
            }
            finally
            {
                _refreshing = false;
            }
        }

        private sealed class RecentItem
        {
            internal readonly object Owner;
            private readonly string _text;

            internal RecentItem(string text, object owner)
            {
                _text = text;
                Owner = owner;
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
            string title = Session.ComposeTitle(l.Workspace, l.Title ?? "");
            return "[" + Localization.T("Loop") + "] " + title;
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

        private void OnRecentDoubleClick(object sender, EventArgs e)
        {
            if (_recent.SelectedItem is RecentItem r) OpenRequested?.Invoke(r.Owner);
        }
    }
}
