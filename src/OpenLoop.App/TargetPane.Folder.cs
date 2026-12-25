using OpenLoop.Core.Agent;
using Puppet.Core.AppAgent;
using IOPath = System.IO.Path;

namespace OpenLoop.App
{
    /// <summary>
    /// 文件夹目标（TCF 文件夹管理器）：左栏一棵树 + 右键菜单，增删改由用户点或 agent 经 Folder* 动作发起。
    /// 所有操作直接落盘（文件夹没有「内存缓冲」这回事），树随磁盘变化实时刷新。
    /// 呈现用 WinForms TreeView 而不是 AntdUI：树只做呈现与选择，颜色/字体全部取 UiStyle。
    /// </summary>
    internal sealed partial class TargetPane
    {
        /// <summary>用户单击树里的文件：宿主把它当普通文件目标打开（换 Kind，不另开面板）。</summary>
        internal event Action<string> FileOpenRequested;

        private const int ChildLimit = 500;

        private TreeView _tree;
        private Font _treeFolderFont;
        private ImageList _treeIcons;
        private FolderGitStatus _git;

        private void EnsureTree()
        {
            if (_tree != null) return;
            _treeFolderFont = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            _treeIcons = GitImage.Create(Dip(16));
            _git = FolderGitStatus.Empty;
            _tree = new TreeView
            {
                Name = "targetTree",
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                HideSelection = false,
                ShowLines = false,
                ShowRootLines = false,
                FullRowSelect = true,
                ShowNodeToolTips = true,
                ItemHeight = Dip(24),
                ImageList = _treeIcons,
                BackColor = UiStyle.Surface,
                ForeColor = UiStyle.Text,
                Font = new Font("Microsoft YaHei UI", 9F),
                Visible = false
            };
            _tree.BeforeExpand += OnTreeBeforeExpand;
            _tree.NodeMouseClick += OnTreeClick;
            _tree.MouseDown += OnTreeMouseDown;
            Controls.Add(_tree);
            // 与预览/渲染页同一套 z-order：Fill 放最前，工具栏与提示条随后压在上面
            Controls.SetChildIndex(_tree, 0);
        }

        private sealed class TreeViewState
        {
            public string Selected;
            public string Top;
        }

        /// <summary>全量重建前记下选中节点与顶部可见节点，重建后按路径还原。</summary>
        private TreeViewState CaptureView()
        {
            return new TreeViewState
            {
                Selected = _tree.SelectedNode?.Tag as string,
                Top = TopNodePath()
            };
        }

        private string TopNodePath()
        {
            try
            {
                TreeNode top = _tree.TopNode;
                return top?.Tag as string;
            }
            catch (InvalidOperationException) { return null; }
        }

        private void RestoreView(TreeViewState state)
        {
            if (state == null) return;
            if (state.Top != null && FindNodeByPath(state.Top) is { } top)
            {
                try { _tree.TopNode = top; } catch (InvalidOperationException) { }
            }
            if (state.Selected != null && FindNodeByPath(state.Selected) is { } sel)
                _tree.SelectedNode = sel;
        }

        private TreeNode FindNodeByPath(string path)
        {
            foreach (TreeNode root in _tree.Nodes)
            {
                var found = FindIn(root, path);
                if (found != null) return found;
            }
            return null;

            static TreeNode FindIn(TreeNode node, string p)
            {
                if (node.Tag is string tag && string.Equals(tag, p, StringComparison.OrdinalIgnoreCase)) return node;
                foreach (TreeNode child in node.Nodes)
                {
                    var found = FindIn(child, p);
                    if (found != null) return found;
                }
                return null;
            }
        }

        /// <summary>
        /// watcher 去抖后调：只重建发生变化的目录节点，其余分支、选中、滚动位置原样保留。
        /// 目录增删或事件丢路径时退回全量 RefreshTree（那种情况整段展开态已不可信）。
        /// </summary>
        internal void RefreshDirtyTree()
        {
            if (_tree == null || _spec?.Folder != true || IsDisposed) return;
            HashSet<string> dirty;
            bool full;
            lock (_dirtyDirs)
            {
                dirty = new HashSet<string>(_dirtyDirs, StringComparer.OrdinalIgnoreCase);
                full = _fullRefreshPending;
                _dirtyDirs.Clear();
                _fullRefreshPending = false;
            }
            if (full || dirty.Count == 0) { RefreshTree(); return; }

            string root = _spec.Path;
            _git = FolderGitStatus.Load(root);
            var affected = dirty.Where(d => IsUnder(d, root)).ToList();
            if (affected.Count == 0) return;

            var view = CaptureView();
            _tree.BeginUpdate();
            try
            {
                foreach (string dir in affected.OrderByDescending(d => d.Length))
                    if (FindNodeByPath(dir) is { } node) RebuildNodeChildren(node);
            }
            finally
            {
                _tree.EndUpdate();
            }
            RestoreView(view);
            _lblTitle.Text = Directory.Exists(root) ? _spec.Title : _spec.Title + Localization.T("TargetFileMissing");
        }

        private static bool IsUnder(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            string r = root.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            return path.StartsWith(r + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, r, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>增量重建一个目录节点的子节点：保留展开态，不碰兄弟分支。</summary>
        private void RebuildNodeChildren(TreeNode node)
        {
            if (node.Tag is not string dir || !Directory.Exists(dir)) return;
            var expanded = ExpandedPaths();
            node.Nodes.Clear();
            BuildChildren(node, expanded);
            if (expanded.Contains(dir)) node.Expand();
        }

        /// <summary>重建树：保留已展开的目录，watcher 每 400ms 的刷新不会把树弹回去。
        /// forceGit=true 强制重跑 git 状态（用户显式刷新/改动后），否则 3 秒内复用快照避免自激。</summary>
        internal void RefreshTree(bool forceGit = false)
        {
            if (_tree == null || _spec?.Folder != true || IsDisposed) return;
            string root = _spec.Path;
            var expanded = ExpandedPaths();
            var view = CaptureView();
            _git = FolderGitStatus.Load(root, forceGit);
            _tree.BeginUpdate();
            try
            {
                _tree.Nodes.Clear();
                if (Directory.Exists(root))
                {
                    var node = MakeNode(root, _spec.Title, true);
                    _tree.Nodes.Add(node);
                    BuildChildren(node, expanded);
                    node.Expand();
                }
            }
            finally
            {
                _tree.EndUpdate();
            }
            RestoreView(view);
            _lblTitle.Text = Directory.Exists(root) ? _spec.Title : _spec.Title + Localization.T("TargetFileMissing");
        }

        private HashSet<string> ExpandedPaths()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Walk(_tree.Nodes);
            return set;

            void Walk(TreeNodeCollection nodes)
            {
                foreach (TreeNode node in nodes)
                {
                    if (node.Tag is string path && node.IsExpanded && Directory.Exists(path)) set.Add(path);
                    Walk(node.Nodes);
                }
            }
        }

        /// <summary>造节点并按当前 git 快照贴上图标；标签页随主题切换时会重建整个控件，这里只按当前主题画。</summary>
        private TreeNode MakeNode(string fullPath, string text, bool folder)
        {
            var node = new TreeNode(text) { Tag = fullPath, NodeFont = folder ? _treeFolderFont : null };
            ApplyGitIcon(node, fullPath, folder);
            return node;
        }

        private void ApplyGitIcon(TreeNode node, string fullPath, bool folder)
        {
            if (_tree?.ImageList == null) return;
            int image = GitImage.Index(_git.State(fullPath), folder);
            node.ImageIndex = image;
            node.SelectedImageIndex = image;
        }

        /// <param name="expanded">要展开的目录（刷新前记下的）；null = 只填一层。</param>
        private void BuildChildren(TreeNode parent, HashSet<string> expanded)
        {
            if (parent.Tag is not string dir || !Directory.Exists(dir)) return;
            int added = 0;
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir)
                             .OrderBy(x => IOPath.GetFileName(x), StringComparer.OrdinalIgnoreCase))
                {
                    if (added++ >= ChildLimit) { AddMore(parent); break; }
                    var node = MakeNode(sub, IOPath.GetFileName(sub), true);
                    if (expanded != null && expanded.Contains(sub))
                    {
                        BuildChildren(node, expanded);
                        node.Expand();
                    }
                    else
                    {
                        node.Nodes.Add(new TreeNode("…") { Tag = null, ForeColor = UiStyle.Muted });
                    }
                    parent.Nodes.Add(node);
                }
                foreach (string file in Directory.EnumerateFiles(dir)
                             .OrderBy(x => IOPath.GetFileName(x), StringComparer.OrdinalIgnoreCase))
                {
                    if (added++ >= ChildLimit) { AddMore(parent); break; }
                    parent.Nodes.Add(MakeNode(file, IOPath.GetFileName(file), false));
                }
            }
            catch (Exception)
            {
                // 无权限 / 边枚举边被删：这一层显示到哪算哪
            }
        }

        private void AddMore(TreeNode parent)
        {
            var more = new TreeNode(Localization.T("TargetFolderMore")) { Tag = null, ForeColor = UiStyle.Muted };
            more.ToolTipText = Localization.T("TargetFolderMoreTip");
            parent.Nodes.Add(more);
        }

        private void OnTreeBeforeExpand(object sender, TreeViewCancelEventArgs e)
        {
            // 占位节点（Tag=null）代表「还没枚举过」，展开时才读盘。
            // 状态快照在 RefreshTree 里从仓库根一次性加载（含 --untracked-files=all），这里不再重建。
            if (e.Node?.Nodes.Count == 1 && e.Node.Nodes[0].Tag == null)
            {
                e.Node.Nodes.Clear();
                BuildChildren(e.Node, null);
            }
        }

        /// <summary>单击树里的行：文件夹展开/折叠；文件直接当普通文件目标打开（换 Kind，不另开面板）。</summary>
        private void OnTreeClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.Node?.Tag is not string path) return;
            Touch();
            if (Directory.Exists(path))
            {
                // 点在展开箭头（+/-）上：交给 TreeView 自己处理，别折两次
                if (e.Location.X < e.Node.Bounds.Left) return;
                if (e.Node.IsExpanded) e.Node.Collapse(); else e.Node.Expand();
                return;
            }
            FileOpenRequested?.Invoke(path);
        }

        private void OnTreeMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var node = _tree.GetNodeAt(e.Location);
            if (node != null) _tree.SelectedNode = node;
            ShowTreeMenu(e.Location);
        }

        private void ShowTreeMenu(Point at)
        {
            var node = _tree.GetNodeAt(at);
            if (node != null) _tree.SelectedNode = node;
            string selected = node?.Tag as string;
            bool folder = selected != null && Directory.Exists(selected);
            bool isRoot = selected != null && string.Equals(selected, _spec.Path, StringComparison.OrdinalIgnoreCase);
            string dir = folder ? selected : selected == null ? _spec.Path : IOPath.GetDirectoryName(selected);

            var menu = new ContextMenuStrip { Font = _tree.Font };
            if (_git != null && !ReferenceEquals(_git, FolderGitStatus.Empty) && selected != null)
            {
                string status = GitStatusText(_git.State(selected));
                if (status.Length > 0) menu.Items.Add(new ToolStripMenuItem(status) { Enabled = false });
                if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            }
            menu.Items.Add(Menu(Localization.T("TargetFolderNewFolder"), dir != null, () => NewEntry(dir, true)));
            menu.Items.Add(Menu(Localization.T("TargetFolderNewFile"), dir != null, () => NewEntry(dir, false)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Menu(Localization.T("TargetFolderRename"), selected != null && !isRoot, () => RenameEntry(selected)));
            menu.Items.Add(Menu(Localization.T("删除"), selected != null && !isRoot, () => DeleteEntry(selected)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Menu(Localization.T("TargetFolderOpenFile"), selected != null && !folder, () => FileOpenRequested?.Invoke(selected)));
            menu.Items.Add(Menu(Localization.T("TargetFolderReveal"), true, () => Reveal(selected ?? _spec.Path)));
            menu.Items.Add(Menu(Localization.T("Refresh"), true, () => RefreshTree(forceGit: true)));
            menu.Closed += (_, _) =>
            {
                if (IsDisposed || !IsHandleCreated) menu.Dispose();
                else BeginInvoke(new Action(menu.Dispose));
            };
            menu.Show(_tree, at);
        }

        private static string GitStatusText(FolderGitState state)
        {
            if (Localization.IsEnglish) return state switch
            {
                FolderGitState.Tracked => "Tracked",
                FolderGitState.Untracked => "Untracked",
                FolderGitState.Ignored => "Ignored (.gitignore)",
                FolderGitState.Modified => "Modified",
                FolderGitState.Added => "Added (staged)",
                FolderGitState.Deleted => "Deleted",
                FolderGitState.Renamed => "Renamed",
                FolderGitState.Conflict => "Conflict",
                _ => ""
            };
            return state switch
            {
                FolderGitState.Tracked => "已跟踪",
                FolderGitState.Untracked => "未跟踪",
                FolderGitState.Ignored => "已忽略（gitignore）",
                FolderGitState.Modified => "已修改",
                FolderGitState.Added => "新增（待提交）",
                FolderGitState.Deleted => "已删除",
                FolderGitState.Renamed => "已重命名",
                FolderGitState.Conflict => "冲突",
                _ => ""
            };
        }

        private static ToolStripMenuItem Menu(string text, bool enabled, Action action)
        {
            var item = new ToolStripMenuItem(text) { Enabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }

        private static void Reveal(string path)
        {
            string dir = Directory.Exists(path) ? path : IOPath.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) ChatPathActions.OpenFolder(null, dir);
        }

        // ---------------- 用户直操（agent 走下面的 Folder* 动作，同一份实现） ----------------

        private void NewEntry(string dir, bool folder)
        {
            if (string.IsNullOrEmpty(dir)) return;
            string name = PromptName(Localization.T(folder ? "TargetFolderNewFolder" : "TargetFolderNewFile"), "");
            if (string.IsNullOrEmpty(name)) return;
            Report(FolderCreate(IOPath.Combine(dir, name), folder));
        }

        private void RenameEntry(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string name = PromptName(Localization.T("TargetFolderRename"), IOPath.GetFileName(path));
            if (string.IsNullOrEmpty(name) || string.Equals(name, IOPath.GetFileName(path), StringComparison.Ordinal)) return;
            Report(FolderRename(path, name));
        }

        private void DeleteEntry(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (MessageBox.Show(FindForm(),
                    string.Format(Localization.T("TargetFolderDeleteAsk"), path),
                    Localization.T("删除"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            Report(FolderDelete(path));
        }

        private void Report(OperationResult result)
        {
            if (result?.Ok != false) { RefreshTree(forceGit: true); return; }
            MessageBox.Show(FindForm(), result.Message, Localization.T("保存失败"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        /// <summary>名字输入框（新建/重命名）：自绘 Form 给物理像素，尺寸按 DPI 缩放。</summary>
        private string PromptName(string title, string initial)
        {
            int pad = Dip(14), height = Dip(30), width = Dip(84), gap = Dip(8);
            int client = Dip(420);
            using var form = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.None,
                BackColor = UiStyle.Surface,
                ClientSize = new Size(client, pad * 3 + height * 2)
            };
            var box = new TextBox
            {
                Text = initial,
                Bounds = new Rectangle(pad, pad, client - pad * 2, height),
                Font = new Font("Microsoft YaHei UI", 9F)
            };
            var ok = new AntdUI.Button
            {
                Text = Localization.T("OK"),
                Radius = 6,
                Bounds = new Rectangle(client - pad - width * 2 - gap, pad * 2 + height, width, height)
            };
            var cancel = new AntdUI.Button
            {
                Text = Localization.T("Cancel"),
                Ghost = true,
                Radius = 6,
                Bounds = new Rectangle(client - pad - width, pad * 2 + height, width, height)
            };
            ok.Click += (_, _) => form.DialogResult = DialogResult.OK;
            cancel.Click += (_, _) => form.DialogResult = DialogResult.Cancel;
            form.AcceptButton = null;
            form.Controls.AddRange(new Control[] { box, ok, cancel });
            box.SelectAll();
            return form.ShowDialog(FindForm()) == DialogResult.OK ? box.Text.Trim() : null;
        }

        // ---------------- Puppet 动作（由 MainForm.Target.cs 转发） ----------------

        /// <summary>列一层目录：文件夹在前、文件在后，路径相对目标文件夹。</summary>
        internal OperationResult FolderList(string path)
        {
            if (_spec?.Folder != true) return Fail("当前目标不是文件夹");
            if (!FolderPath(path, out string dir, out string error)) return Fail(error);
            if (!Directory.Exists(dir)) return Fail("不是文件夹：" + Display(dir));
            Touch();
            var entries = new List<Dictionary<string, object>>();
            bool truncated = false;
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir)
                             .OrderBy(x => IOPath.GetFileName(x), StringComparer.OrdinalIgnoreCase))
                {
                    if (entries.Count >= ChildLimit) { truncated = true; break; }
                    entries.Add(Entry(sub, true));
                }
                foreach (string file in Directory.EnumerateFiles(dir)
                             .OrderBy(x => IOPath.GetFileName(x), StringComparer.OrdinalIgnoreCase))
                {
                    if (entries.Count >= ChildLimit) { truncated = true; break; }
                    entries.Add(Entry(file, false));
                }
            }
            catch (Exception ex)
            {
                return Fail("列目录失败：" + ex.Message);
            }
            return OperationResult.Success($"列出 {entries.Count} 项" + (truncated ? "（已截断）" : ""),
                new Dictionary<string, object>
                {
                    ["path"] = Display(dir),
                    ["entries"] = entries,
                    ["truncated"] = truncated,
                    ["state"] = StateObject()
                });
        }

        internal OperationResult FolderCreate(string path, bool folder)
        {
            if (_spec?.Folder != true) return Fail("当前目标不是文件夹");
            if (!FolderNewPath(path, out string full, out string error)) return Fail(error);
            if (Directory.Exists(full) || File.Exists(full)) return Fail("已存在：" + Display(full));
            try
            {
                string parent = IOPath.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                if (folder) Directory.CreateDirectory(full);
                else File.WriteAllText(full, "", new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                return Fail("创建失败：" + ex.Message);
            }
            RefreshTree();
            Touch();
            return OperationResult.Success($"已创建{(folder ? "文件夹" : "文件")}：{Display(full)}",
                new Dictionary<string, object> { ["path"] = Display(full), ["state"] = StateObject() });
        }

        /// <summary>改名；newName 带目录分隔符时按目标文件夹根解析，等于移动。</summary>
        internal OperationResult FolderRename(string path, string newName)
        {
            if (_spec?.Folder != true) return Fail("当前目标不是文件夹");
            if (string.IsNullOrWhiteSpace(newName)) return Fail("新名字不能为空");
            if (!FolderPath(path, out string source, out string error)) return Fail(error);
            if (string.Equals(source, _spec.Path, StringComparison.OrdinalIgnoreCase)) return Fail("不能重命名目标文件夹本身");
            string target;
            try
            {
                target = newName.Replace('/', '\\').Contains('\\')
                    ? IOPath.GetFullPath(IOPath.Combine(_spec.Path, newName))
                    : IOPath.Combine(IOPath.GetDirectoryName(source) ?? _spec.Path, newName);
            }
            catch (Exception ex)
            {
                return Fail("新名字不合法：" + ex.Message);
            }
            if (!TargetPathResolver.Inside(_spec.Path, target)) return Fail("只能改到目标文件夹内：" + target);
            if (Directory.Exists(target) || File.Exists(target)) return Fail("已存在：" + Display(target));
            try
            {
                string parent = IOPath.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                if (Directory.Exists(source)) Directory.Move(source, target);
                else File.Move(source, target);
            }
            catch (Exception ex)
            {
                return Fail("重命名失败：" + ex.Message);
            }
            RefreshTree();
            Touch();
            return OperationResult.Success($"已重命名为：{Display(target)}",
                new Dictionary<string, object> { ["path"] = Display(target), ["state"] = StateObject() });
        }

        internal OperationResult FolderDelete(string path)
        {
            if (_spec?.Folder != true) return Fail("当前目标不是文件夹");
            if (!FolderPath(path, out string full, out string error)) return Fail(error);
            if (string.Equals(full, _spec.Path, StringComparison.OrdinalIgnoreCase)) return Fail("不能删除目标文件夹本身");
            try
            {
                if (Directory.Exists(full)) Directory.Delete(full, true);
                else File.Delete(full);
            }
            catch (Exception ex)
            {
                return Fail("删除失败：" + ex.Message);
            }
            RefreshTree();
            Touch();
            return OperationResult.Success("已删除：" + Display(full),
                new Dictionary<string, object> { ["path"] = Display(full), ["state"] = StateObject() });
        }

        /// <summary>必须已存在且在目标文件夹内。只做精确解析、不做模糊匹配：删除/改名不能落到相近的另一项上。</summary>
        private bool FolderPath(string input, out string full, out string error)
        {
            full = null;
            error = null;
            if (string.IsNullOrWhiteSpace(input)) { error = "路径不能为空"; return false; }
            string root = _spec.Path;
            string candidate;
            try
            {
                candidate = IOPath.GetFullPath(IOPath.IsPathRooted(input) ? input : IOPath.Combine(root, input));
            }
            catch (Exception ex)
            {
                error = "路径不合法：" + ex.Message;
                return false;
            }
            if (!TargetPathResolver.Inside(root, candidate)) { error = "只能操作目标文件夹内的路径：" + candidate; return false; }
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) { error = "路径不存在：" + input; return false; }
            full = candidate;
            return true;
        }

        /// <summary>允许尚不存在的叶子（新建）：父目录必须在目标文件夹内。</summary>
        private bool FolderNewPath(string input, out string full, out string error)
        {
            full = null;
            error = null;
            if (string.IsNullOrWhiteSpace(input)) { error = "路径不能为空"; return false; }
            try
            {
                full = IOPath.GetFullPath(IOPath.IsPathRooted(input) ? input : IOPath.Combine(_spec.Path, input));
            }
            catch (Exception ex)
            {
                error = "路径不合法：" + ex.Message;
                return false;
            }
            if (!TargetPathResolver.Inside(_spec.Path, full)) { error = "只能建在目标文件夹内：" + full; return false; }
            return true;
        }

        private Dictionary<string, object> Entry(string full, bool folder)
        {
            var info = folder ? new DirectoryInfo(full) : (FileSystemInfo)new FileInfo(full);
            return new Dictionary<string, object>
            {
                ["name"] = info.Name,
                ["type"] = folder ? "folder" : "file",
                ["path"] = Display(full),
                ["size"] = folder ? 0 : ((FileInfo)info).Length,
                ["modified"] = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
            };
        }

        /// <summary>相对目标文件夹的路径（统一正斜杠，方便 agent 直接回填）。</summary>
        private string Display(string full)
        {
            string root = _spec?.Path ?? "";
            try
            {
                string relative = IOPath.GetRelativePath(root, full).Replace('\\', '/');
                return relative == "." ? "." : relative;
            }
            catch
            {
                return full.Replace('\\', '/');
            }
        }
    }
}
