using System.Diagnostics;
using System.Drawing;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Source;

namespace OpenLoop.App
{
    /// <summary>
    /// Tab0：项目 + 会话。左侧项目即工作区路径，选中项目后右侧只列该项目的会话。
    /// 新建会话入口只在这里出现：必须先有项目（路径）才能开会话。
    /// </summary>
    public partial class SessionOverview : UserControl
    {
        private static readonly Color[] AvatarColors =
        {
            Color.FromArgb(0x16, 0x77, 0xFF), Color.FromArgb(0x52, 0xC4, 0x1A),
            Color.FromArgb(0xFA, 0x8C, 0x16), Color.FromArgb(0x13, 0xC2, 0xC2),
            Color.FromArgb(0x72, 0x2E, 0xD1), Color.FromArgb(0xEB, 0x2F, 0x96),
            Color.FromArgb(0x2F, 0x54, 0xEB), Color.FromArgb(0xFA, 0xAD, 0x14)
        };

        private readonly List<Session> _all = new();
        private readonly List<string> _projects = new();
        private readonly List<Session> _rows = new();
        private string _project = "";
        private bool _ready;
        private bool _building;
        /// <summary>表头排序：AntdUI 只切箭头不排数据，RefreshRows 按这两项对 _rows 排序。</summary>
        private AntdUI.Column _sortColumn;
        private bool _sortDesc;
        /// <summary>本次启动后活跃过的留言板：停下后显示「正常停止」，启动前的历史仍是灰色。</summary>
        private readonly HashSet<string> _puppetLive = new(StringComparer.Ordinal);

        /// <summary>上一轮的行对象（按 Id）：[Loop]/[Puppet] 页重建行时复用，保住复选列写回对象上的勾选状态。</summary>
        private readonly Dictionary<string, Session> _prevRows = new(StringComparer.Ordinal);

        /// <summary>上一次真正重建的项目菜单与表格行；相同就不动控件（切标签会连续触发两次刷新）。</summary>
        private List<string> _builtProjects = [];
        private readonly List<(string Id, SessionState State, string Title, int Steps, int Waiting, int CollabWaiting, int Hits)> _shownRows = [];

        /// <summary>搜索框防抖：每敲一个字就整表重置重绘代价太大。</summary>
        private readonly System.Windows.Forms.Timer _searchDelay = new() { Interval = 250 };

        /// <summary>全文搜索：命中判据与 ReadSession 的 query 同一份（SessionQuery），命中挂在会话行的子行。</summary>
        private readonly SessionSearchIndex _search = new();

        /// <summary>命中子行的展开状态（用户按住的折叠保持折叠）。</summary>
        private SearchTree _tree;

        /// <summary>输入框里当前生效的标题筛选词（逐字重排只看它，与全文检索词分开）。</summary>
        private string _titleQuery = "";

        /// <summary>全文检索已执行过（点过搜索按钮且有关键字）：列表按命中结果挂子行；清除后归 false。</summary>
        private bool _fullText;

        /// <summary>[Puppet] 页每 3 秒刷新一次：留言板上的会话由各 agent 随时加入/退出。</summary>
        private readonly System.Windows.Forms.Timer _puppetRefresh = new() { Interval = 3000 };

        /// <summary>项目列表底部的固定项 [Loop]：列出全部项目的 Loop 会话。</summary>
        internal const string LoopTag = "\u0001loop";

        /// <summary>固定项 [Puppet]：列出 @A / @I 留言板上的会话（没有主 agent 驱动）。</summary>
        internal const string PuppetTag = "\u0001puppet";

        public SessionOverview()
        {
            InitializeComponent();
            _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RefreshRows(); };
            _puppetRefresh.Tick += (_, _) =>
            {
                if (_project == PuppetTag) RefreshRows();
                else _puppetRefresh.Stop();
            };
            Disposed += (_, _) => { _searchDelay.Dispose(); _puppetRefresh.Dispose(); };
        }

        internal event Action<Session> OpenRequested;

        /// <summary>(工作区, Loop 会话 id)；id 为空 = 新建一个新会话。</summary>
        internal event Action<string, string> LoopRequested;

        /// <summary>[Loop] 行的运行状态来自本进程里还活着的 Loop 会话（关掉标签页也在跑）。</summary>
        internal Func<string, string, SessionState> LoopState;

        /// <summary>[Loop] 行对应的活视图（全文搜索要读它的内存轮次；关掉标签页的没有，回读对话文件）。</summary>
        internal Func<string, string, LoopView> LiveLoop;

        /// <summary>(宿主 @A/@I, 会话 id)：在 [Puppet] 页点开会话。</summary>
        internal event Action<string, string> PuppetRequested;
        internal event Action<string> NewSessionRequested;
        internal event Action<IReadOnlyList<Session>> DeleteRequested;
        internal event Action<string> RemoveProjectRequested;
        /// <summary>项目行右键「记忆账本」：打开该工作区的记忆账本窗口。</summary>
        internal event Action<string> LedgerRequested;
        /// <summary>[Loop] 入口右键「迭代」：对 OpenLoop 自身工作区出迭代计划并换版（与 Loop 页「迭代」按钮同一入口）。</summary>
        internal event Action LoopIterateRequested;
        /// <summary>[Loop] 入口右键「记忆账本」：打开 OpenLoop 自身工作区的记忆账本窗口。</summary>
        internal event Action LoopLedgerRequested;
        /// <summary>项目行 / [Loop] 入口右键「打开活动会话」：把该工作区全部正在跑的会话摆回标签栏。</summary>
        internal event Action<string> OpenActiveSessionsRequested;

        internal void Initialize()
        {
            if (_ready) return;
            _ready = true;
            _colState.Render = (value, row, index) => row is SearchRow hit ? SearchRows.Field(hit) : Badge(row as Session);
            // 留言板会话的标题用青色 + 列表图标标出来，和 Worker/Loop 行区分
            _colTitle.Render = (value, row, index) => row switch
            {
                SearchRow hit => SearchRows.Title(hit),
                Session { IsPuppet: true } => PuppetTitle(value as string),
                Session { IsSideWork: true } => SideWorkTitle(value as string),
                _ => value
            };
            // 会话行按 SearchRows（全文搜索命中）展开子行；命中折叠/展开由控件自己记
            _colTitle.SetTree(nameof(Session.SearchRows));
            // [Puppet] / [旁路] 的标题列渲染成 CellButton：AntdUI 点中 CellLink 后只发
            // CellButtonClick 并 return，不会冒到 CellClick，不接这一路点了标题没反应
            _table.CellButtonClick += OnCellButtonClick;
            _table.RowHeight = 44;
            _table.SortModeChanged += OnSortModeChanged;
            _table.DataSource = _rows;
            _tree = new SearchTree(_table, IdOfSearchRow, row => row is Session session && session.SearchRows is { Count: > 0 });
            ApplyFullTextButton();
            RebuildProjects();
        }

        internal void RefreshSessions(IEnumerable<Session> sessions, IEnumerable<string> projects)
        {
            if (!_ready) Initialize();

            _all.Clear();
            _all.AddRange(sessions.OrderByDescending(s => s.LastActiveAt));

            _projects.Clear();
            _projects.AddRange(Paths.Dedup(projects));
            RebuildProjects();
        }

        internal void FocusProject(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            if (!_all.Any(s => Paths.Same(s.Workspace, workspace))) return;
            if (Paths.Same(_project, workspace)) return;
            // 只设焦点：调用方（RestoreOpenTabs / OnSelectedTabChanged）随后必调 RefreshOverview，
            // 那里会 RefreshSessions → RebuildProjects → RefreshRows。这里再刷一遍是重复的重绘，
            // 切会话页时最明显（两次整表重建）。
            _project = workspace;
        }

        private void RebuildProjects()
        {
            var projects = Paths.Dedup(_projects.Concat(_all.Select(s => s.Workspace)))
                .OrderBy(w => w, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!projects.Any(p => Paths.Same(p, _project)) && _project != LoopTag && _project != PuppetTag)
                _project = projects.FirstOrDefault() ?? "";

            if (!projects.SequenceEqual(_builtProjects, StringComparer.OrdinalIgnoreCase))
            {
                _builtProjects = projects;
                _building = true;
                try
                {
                    _menu.Items.Clear();
                    foreach (var path in projects)
                    {
                        string name = ProjectName(path);
                        var item = new AntdUI.MenuItem(name, UiIcons.Avatar(name, AvatarColor(path), 28))
                        {
                            Tag = path
                        };
                        _menu.Items.Add(item);
                    }
                }
                finally
                {
                    _building = false;
                }
            }

            _building = true;
            try
            {
                // 固定项 [Loop] 不在列表里：它是控件底部的按钮，与 [Puppet] 同列
                var selected = _menu.Items.FirstOrDefault(i =>
                    i.Tag is string tag && Paths.Same(tag, _project));
                if (selected != null) _menu.Select(selected, true);
            }
            finally
            {
                _building = false;
            }

            RefreshRows();
        }

        private void RefreshRows()
        {
            string q = _txtSearch.Text?.Trim() ?? "";
            // 输入框只做标题筛选（逐字重排很便宜）；全文检索只在点搜索按钮时跑一次，见 RunFullText
            if (!string.Equals(q, _titleQuery, StringComparison.Ordinal))
            {
                _titleQuery = q;
                _tree?.Reset();
            }
            var candidates = BuildRows();

            // 已跑的全文检索结果按会话挂子行；没跑过（或关了全文搜索）就只筛标题
            var pending = new List<SessionSearchIndex.Item>();
            _rows.Clear();
            foreach (var row in candidates)
            {
                row.SearchRows = [];
                if (!_search.Active || row.IsPuppet)
                {
                    if (QuickMatch(row, q)) _rows.Add(row);
                    continue;
                }

                string sig = SignatureOf(row);
                var hits = _search.TryGet(row.Id, sig);
                if (hits == null)
                {
                    // 新出现的会话还没扫过（检索之后才活跃）：这一帧先不算，排到后台补扫
                    if (QuickMatch(row, q)) _rows.Add(row);
                    if (_fullText)
                    {
                        var loader = LoaderOf(row);
                        if (loader != null)
                            pending.Add(new SessionSearchIndex.Item { Key = row.Id, Sig = sig, Load = loader });
                    }
                    continue;
                }

                // 命中的会话挂在子行；一处都不命中的会话不进列表（搜索结果就是包含关键字的条目）
                row.SearchRows = SearchRows.Build(hits, OwnerOf(row));
                if (hits.Count > 0 || QuickMatch(row, q)) _rows.Add(row);
            }

            ApplySort();
            Apply();
            if (pending.Count > 0) _search.Ensure(pending, PostRefresh);
        }

        /// <summary>
        /// 执行一次全文搜索（点搜索按钮）：关键字取输入框当前内容，命中挂到会话行的子行。
        /// 关键字为空时等同于清除全文搜索（只回到标题筛选）。
        /// </summary>
        internal void RunFullText(bool rerun = true)
        {
            string q = _txtSearch.Text?.Trim() ?? "";
            _searchDelay.Stop();
            _fullText = q.Length > 0;
            _search.SetQuery(q, rerun);
            _tree?.Reset();
            ApplyFullTextButton();
            RefreshRows();
        }

        /// <summary>清除搜索：清空输入框、退出全文搜索、恢复完整列表。</summary>
        internal void ClearSearch()
        {
            _searchDelay.Stop();
            _txtSearch.Text = "";
            _titleQuery = "";
            _fullText = false;
            _search.SetQuery("");
            _tree?.Reset();
            ApplyFullTextButton();
            RefreshRows();
        }

        /// <summary>
        /// 按当前项目页生成会话行（不改 _rows）：行对象从 _prevRows 复用（复选列勾选写在对象上）。
        /// 标题筛选在 RefreshRows 里做，这里只负责按页取行。
        /// </summary>
        private List<Session> BuildRows()
        {
            var rows = new List<Session>();
            if (_project == PuppetTag)
            {
                foreach (var s in OpenLoop.Service.Web.PuppetBoard.Sessions())
                {
                    if (s.Live) _puppetLive.Add(s.Id);
                    string summary = s.Ended ? "已结束"
                        : OneLine(string.Join(" · ", new[] { s.Conclusion, s.Current }.Where(x => !string.IsNullOrWhiteSpace(x))));
                    string title = OneLine(s.Title);
                    if (title.Length == 0) title = string.IsNullOrWhiteSpace(summary) ? OneLine(s.LastText) : summary;
                    else if (summary.Length > 0) title = title + " · " + summary;
                    // 复选列勾选写回 Session.Selected：复用行对象保住勾选，只更新可变字段
                    string pid = "puppet:" + s.Host + "|" + s.Id;
                    if (!_prevRows.TryGetValue(pid, out var row) || !row.IsPuppet)
                        _prevRows[pid] = row = new Session { Id = pid, Workspace = string.IsNullOrEmpty(s.Workspace) ? s.Host : s.Workspace, IsPuppet = true };
                    row.CustomTitle = title;
                    row.LastActiveAt = s.LastAt;
                    row.State = s.Ended ? SessionState.Done : s.Live ? SessionState.Running
                        : _puppetLive.Contains(s.Id) ? SessionState.Done : SessionState.Idle;
                    row.Steps = s.Steps?.Length ?? 0;
                    rows.Add(row);
                }
                return rows;
            }

            if (_project == LoopTag)
            {
                foreach (var loop in LoopIndex.List().OrderByDescending(l => l.UpdatedAt))
                {
                    // 复选列勾选写回 Session.Selected：复用行对象保住勾选，只更新可变字段
                    string lid = "loop:" + loop.SessionId;
                    if (!_prevRows.TryGetValue(lid, out var row) || !row.IsLoop)
                        _prevRows[lid] = row = new Session { Id = lid, Workspace = loop.Workspace, IsLoop = true };
                    row.CustomTitle = loop.Title;
                    row.LastActiveAt = loop.UpdatedAt.LocalDateTime;
                    row.State = LoopState?.Invoke(loop.Workspace, loop.SessionId) ?? SessionState.Idle;
                    row.Steps = loop.Steps;
                    rows.Add(row);
                }
                return rows;
            }

            rows.AddRange(_all.Where(s => Paths.Same(s.Workspace, _project)));
            return rows;
        }

        /// <summary>没算出全文命中时先按标题/路径粗筛：刚敲进字时列表不该整屏清空（[Puppet] 页同样按标题/主机）。</summary>
        private static bool QuickMatch(Session row, string q)
            => q.Length == 0
               || row.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
               || row.Workspace.Contains(q, StringComparison.OrdinalIgnoreCase);

        /// <summary>树形子行的行 id：命中子行归到它所属的会话行（折叠记录按会话 id）。</summary>
        private static string IdOfSearchRow(object record) => record switch
        {
            Session session => session.Id,
            SearchRow { Owner: Session owner } => owner.Id,
            SearchRow { Owner: LoopRef loop } => "loop:" + loop.SessionId,
            _ => null
        };

        /// <summary>点命中的子行：跳到会话里对应的轮与步，并高亮那里的关键字。</summary>
        internal event Action<object, SessionHit> HitRequested;

        /// <summary>点命中的子行要打开的会话对象（Worker 是 Session 本身，[Loop] 页是 LoopRef）。</summary>
        private object OwnerOf(Session row)
        {
            if (!row.IsLoop) return row;
            string id = row.Id.StartsWith("loop:", StringComparison.Ordinal) ? row.Id["loop:".Length..] : row.Id;
            return LoopIndex.List().FirstOrDefault(l => Paths.Same(l.Workspace, row.Workspace) && l.SessionId == id)
                   ?? (object)row;
        }

        /// <summary>检索输入：活会话在界面线程拍快照，冷会话后台读对话文件（见 SessionSearchIndex.Loader）。</summary>
        private Func<IReadOnlyList<SessionTurnText>> LoaderOf(Session row)
        {
            if (!row.IsLoop) return SessionSearchIndex.Loader(row);
            var loop = OwnerOf(row) as LoopRef;
            if (loop == null) return null;
            var view = LiveLoop?.Invoke(loop.Workspace, loop.SessionId);
            return SessionSearchIndex.Loader(loop, view);
        }

        /// <summary>命中缓存签名：步数 / 最后活动时间变了就重算（运行中的会话跟着刷新）。</summary>
        private static string SignatureOf(Session row)
            => SessionSearchIndex.Signature(0, row.Steps, row.LastActiveAt);

        /// <summary>后台算完命中：切回界面线程再刷一次（那时才有子行）。</summary>
        private void PostRefresh()
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(new Action(() => { if (!IsDisposed) RefreshRows(); }));
                else RefreshRows();
            }
            catch (InvalidOperationException)
            {
            }
        }

        /// <summary>把 _rows 推给表格（行没变就不重置数据源，否则滚动位置被拉回顶部）并收敛按钮可用性。</summary>
        private void Apply()
        {
            bool loops = _project == LoopTag;
            bool puppets = _project == PuppetTag;
            _lblProjectPath.Text = loops
                ? Localization.T("Loop 会话（全部项目）· 关于OpenLoop自身迭代和演进的所有会话")
                : puppets
                    ? Localization.T("Puppet 是 OpenLoop 各组件内嵌自调试机制。OpenLoop 的主驱动服务：A(Worker) 和 I(Loop) 两个实例各有一个 Puppet 实例，均允许 Agent 连接交流。Puppet 留言板分两块：Worker 会话登记在 @A、Loop 会话登记在 @I，同工作区的会话互相可见；私信只有发送方与目标可见。没有主 Agent 驱动")
                    : _project;
            _tips.SetToolTip(_lblProjectPath, _lblProjectPath.Text);
            // 只有左侧文件夹按钮打开路径；[Loop]/[Puppet] 不是路径
            _btnOpenPath.Enabled = !loops && !puppets;
            // 行没变就别重置数据源：整表重绘还会把滚动位置拉回顶部
            bool same = _shownRows.Count == _rows.Count;
            if (same)
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    var row = _rows[i];
                    var shown = _shownRows[i];
                    if (shown.Id != row.Id || shown.State != row.State || shown.Steps != row.Steps
                        || shown.Waiting != row.Waiting || shown.CollabWaiting != row.CollabWaiting
                        || !string.Equals(shown.Title, row.Title, StringComparison.Ordinal)
                        // 命中子行从无到有也算变化：后台算完要挂上去
                        || shown.Hits != (row.SearchRows?.Count ?? 0))
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (!same)
            {
                _shownRows.Clear();
                foreach (var row in _rows)
                    _shownRows.Add((row.Id, row.State, row.Title, row.Steps, row.Waiting, row.CollabWaiting,
                        row.SearchRows?.Count ?? 0));
                _table.DataSource = null;
                _table.DataSource = _rows;
                // 全文搜索时命中就是要看的：新出现的子行默认展开（用户手动折叠过的保持折叠）
                if (_fullText && _search.Active) _tree?.Expand(_rows.Where(r => r.SearchRows is { Count: > 0 }));
            }
            // [Loop] 页也能开会话：没有项目可依附，工作区用安装目录；[Puppet] 页的会话由 agent 自己出现，不能新建
            _btnNewSession.Enabled = loops || (!puppets && !string.IsNullOrEmpty(_project));
            _btnRemoveProject.Enabled = !loops && !puppets && !string.IsNullOrEmpty(_project);
            // 留言板会话不是本地会话，删除要由各自的 agent 收场，这里不给删
            _btnDelete.Enabled = !puppets;
            // [Puppet] 页每 3 秒刷新一次：代理会话由各 agent 随时加入/退出
            if (puppets)
            {
                if (!_puppetRefresh.Enabled) _puppetRefresh.Start();
            }
            else _puppetRefresh.Stop();
            // 搜索框提示：按全文搜索开关换说法；正则有错时优先报错（那时不筛任何行）
            _tips.SetToolTip(_txtSearch, _search.Error != null
                ? string.Format(Localization.T("正则无效：{0}"), _search.Error)
                : _search.Active
                    ? Localization.T("搜索会话（当前关键字已按全文检索筛过；输 re: 前缀按正则匹配）")
                    : Localization.T("搜索会话"));
        }

        /// <summary>勾选（复选列 / Ctrl+Shift 多选）后删除；没勾选什么都不做。</summary>
        private void OnDelete(object sender, EventArgs e)
        {
            if (_project == PuppetTag) return;
            // 命中的子行不是会话，勾了也不算（子行随刷新重建，勾选留不住，免得误删）；
            // 树形展开后显示序号与 _rows 下标不再一致，按行对象取选中的会话
            var picked = _rows.Where(r => r.Selected)
                .Concat(_table.SelectedsTree().OfType<Session>())
                .Distinct()
                .ToList();
            if (picked.Count == 0) return;
            DeleteRequested?.Invoke(picked);
            foreach (var row in _rows) row.Selected = false;
            _table.SelectedIndexs = [];
            RefreshRows();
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

        /// <summary>留言摘要压成一行：换行/连续空白折成空格，超长截断。</summary>
        private static string OneLine(string text)
        {
            string joined = string.Join(" ", (text ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
            return joined.Length <= 80 ? joined : joined[..80] + "…";
        }
        private static Color AvatarColor(string seed)
        {
            int hash = 17;
            foreach (char c in seed ?? "") hash = hash * 31 + char.ToLowerInvariant(c);
            return AvatarColors[Math.Abs(hash) % AvatarColors.Length];
        }

        private static AntdUI.CellBadge Badge(Session session) =>
            // 运行中长时间没有真实输出：优先标「睡眠」（宿主计时自愈会断开并继续），
            // 而不是只显示「运行中」；后台命令/协作的「等待」徽标让位，睡眠解除后自然恢复
            session is { Sleeping: true }
                ? new AntdUI.CellBadge(AntdUI.TState.Warn, Localization.T("睡眠"))
                // 还有后台命令在跑：橙色「等待 N」；运行中也照样标出（等回调的是宿主后台命令，与这一轮状态无关），
                // 与标签页的「· 后台 N」后缀、侧栏「后台」页同源
                : session is { Waiting: > 0 }
                ? new AntdUI.CellBadge(AntdUI.TState.Warn,
                    session.State == SessionState.Running
                        ? string.Format(Localization.T("运行中 · 后台 {0}"), session.Waiting)
                        : string.Format(Localization.T("等待 {0}"), session.Waiting))
                : session is { CollabWaiting: > 0 }
                    ? new AntdUI.CellBadge(AntdUI.TState.Warn,
                        session.State == SessionState.Running
                            ? string.Format(Localization.T("运行中 · 协作 {0}"), session.CollabWaiting)
                            : string.Format(Localization.T("协作 {0}"), session.CollabWaiting))
                    : session?.State switch
        {
            SessionState.Running => new AntdUI.CellBadge(AntdUI.TState.Processing),
            SessionState.Interrupted => new AntdUI.CellBadge(AntdUI.TState.Error),
            SessionState.Done => new AntdUI.CellBadge(AntdUI.TState.Success),
            SessionState.Waiting => new AntdUI.CellBadge(AntdUI.TState.Warn, Localization.T("等待回调")),
            _ => new AntdUI.CellBadge(AntdUI.TState.Default)
        };

        /// <summary>[Puppet] 行标题：青色文字 + 列表图标（与 [Puppet] 页图标一致）。</summary>
        /// <remarks>AntdUI.CellButton 的单参构造是 (string id)，文本必须走双参构造，否则只剩图标。</remarks>
        private static AntdUI.CellButton PuppetTitle(string title) => new("puppet", title ?? "")
        {
            IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Puppet),
            IconGap = 6,
            Fore = UiStyle.Puppet,
            Type = AntdUI.TTypeMini.Default,
            Ghost = true,
            BorderWidth = 0,
            Radius = 8
        };

        /// <summary>[旁路] 行标题：与 [Puppet] 同款样式（标题已带「旁路 ·」前缀），用旁路图标 + 强调色区分。</summary>
        private static AntdUI.CellButton SideWorkTitle(string title) => new("sidework", title ?? "")
        {
            IconSvg = UiIcons.Of(UiIcons.Btw, UiStyle.Accent),
            IconGap = 6,
            Fore = UiStyle.Accent,
            Type = AntdUI.TTypeMini.Default,
            Ghost = true,
            BorderWidth = 0,
            Radius = 8
        };

        private void OnOverviewLoad(object sender, EventArgs e) => Initialize();

        private void OnProjectSelect(object sender, AntdUI.MenuSelectEventArgs e)
        {
            if (_building || e?.Value == null) return;
            _project = e.Value.Tag as string ?? "";
            RefreshRows();
        }

        private void OnSearchChanged(object sender, EventArgs e)
        {
            // 输入只做标题筛选（便宜）；全文检索必须点搜索按钮，见 OnFullTextClick。X 由 ApplyFullTextButton 按全文状态控制
            _searchDelay.Stop();
            _searchDelay.Start();
        }

        /// <summary>搜索按钮：拿输入框当前内容跑一次全文检索（同一词再点一次也强制重跑）。</summary>
        private void OnFullTextClick(object sender, EventArgs e) => RunFullText();

        private void OnClearSearch(object sender, EventArgs e) => ClearSearch();

        /// <summary>按钮二态：执行过全文检索是强调色，否则灰色；文案放 tooltip，与表格视图同一套。X 只在全文搜索执行过后出现。</summary>
        private void ApplyFullTextButton()
        {
            SearchRows.StyleButton(_btnFullText, _fullText);
            _tips.SetToolTip(_btnFullText, SearchRows.ButtonHint(_fullText));
            _btnClear.Visible = _fullText;
        }

        private void OnAddProject(object sender, EventArgs e) => NewSessionRequested?.Invoke("");

        private void OnLoopOverview(object sender, EventArgs e) => SelectLoop();

        /// <summary>[Loop] 入口右键：打开活动会话 / 迭代 / 记忆账本（都是 OpenLoop 自身工作区的动作）。</summary>
        private void OnLoopButtonMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var items = new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localization.T("打开活动会话")) { ID = "openactive" },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("迭代")) { ID = "iterate" },
                new AntdUI.ContextMenuStripItem(Localization.T("记忆账本")) { ID = "ledger" }
            };
            AntdUI.ContextMenuStrip.open(_btnLoop, item =>
            {
                switch (item?.ID)
                {
                    case "openactive": OpenActiveSessionsRequested?.Invoke(global::OpenLoop.Service.Source.LoopScope.SessionWorkspace); break;
                    case "iterate": LoopIterateRequested?.Invoke(); break;
                    case "ledger": LoopLedgerRequested?.Invoke(); break;
                }
            }, items);
        }

        private void OnPuppetOverview(object sender, EventArgs e) => SelectPuppet();

        /// <summary>项目行右键：打开活动会话 / 打开工作区路径 / 复制路径 / 新建会话 / 记忆账本 / 删除项目。</summary>
        private void OnProjectItemClick(object sender, AntdUI.MenuItemEventArgs e)
        {
            if (e?.Button != MouseButtons.Right || e.Item?.Tag is not string path) return;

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
            AntdUI.ContextMenuStrip.open(_menu, selected => OnProjectMenu(path, selected?.ID), items);
        }

        /// <summary>会话列表上方路径条左侧的文件夹按钮：在资源管理器中打开当前项目目录（[Loop]/[Puppet] 不是路径，不打开）。</summary>
        private void OnProjectPathClick(object sender, EventArgs e)
        {
            if (_project == LoopTag || _project == PuppetTag) return;
            OnProjectMenu(_project, "open");
        }

        private void OnProjectMenu(string path, string id)
        {
            switch (id)
            {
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
                case "openactive": OpenActiveSessionsRequested?.Invoke(path); break;
                case "delete": RemoveProjectRequested?.Invoke(path); break;
            }
        }

        private void OnRemoveProject(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(_project)) return;
            RemoveProjectRequested?.Invoke(_project);
        }

        private void OnNewSession(object sender, EventArgs e)
        {
            if (_project == PuppetTag) return;
            // [Loop] 页没有项目：新建的 Loop 会话工作区永远是 OpenLoop 自身工作区（与 /complain、/report host 同一份账本）；空 id = 开新会话
            if (_project == LoopTag) LoopRequested?.Invoke(OpenLoop.Service.Source.LoopScope.SessionWorkspace, "");
            else NewSessionRequested?.Invoke(_project);
        }

        /// <summary>「改进此页」：进入控件拾取模式（再点一次本按钮 = 改进整个会话总览页）。</summary>
        private void OnImprovePage(object sender, EventArgs e)
        {
            if (FindForm() is not MainForm main) return;
            main.BeginImprovePick(sender as Control ?? _btnImprove,
                new ImproveTarget("会话总览", _project == LoopTag ? "[Loop]" : _project == PuppetTag ? "[Puppet]" : _project,
                    "会话总览页", $"{nameof(SessionOverview)} → 项目栏 / 会话区（{_project}）"));
        }

        /// <summary>表头点击：取列与方向，重排行。SortMode=NONE 时恢复「按最后活动倒序」。</summary>
        private bool OnSortModeChanged(object sender, AntdUI.TableSortModeEventArgs e)
        {
            _sortColumn = e.SortMode == AntdUI.SortMode.NONE ? null : e.Column;
            _sortDesc = e.SortMode == AntdUI.SortMode.DESC;
            RefreshRows();
            return true;
        }

        /// <summary>
        /// AntdUI 点表头只切箭头不排数据，这里按列把 _rows 排好。
        /// Started/Steps 按真实值（时间/数值）排，其余按显示文本；稳定排序保住同值时的原顺序。
        /// </summary>
        private void ApplySort()
        {
            if (_sortColumn == null || _rows.Count < 2) return;
            string key = _sortColumn.Key;
            Comparison<Session> cmp = key switch
            {
                "Started" => (a, b) => a.LastActiveAt.CompareTo(b.LastActiveAt),
                "StepsText" => (a, b) => a.Steps.CompareTo(b.Steps),
                "State" => (a, b) => ((int)a.DisplayState).CompareTo((int)b.DisplayState),
                "Title" => (a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase),
                _ => null
            };
            if (cmp == null) return;
            var sorted = _rows.OrderBy(r => r, Comparer<Session>.Create((a, b) =>
            {
                int c = cmp(a, b);
                return _sortDesc ? -c : c;
            })).ToList();
            _rows.Clear();
            _rows.AddRange(sorted);
        }

        private void OnCellButtonClick(object sender, AntdUI.TableButtonEventArgs e)
        {
            // 标题列用 CellButton 的行（[Puppet] / [旁路]）：点标题等同点行，打开会话
            if (e?.Record is not Session session || e.Btn == null) return;
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return;
            OpenOwner(session);
        }

        private void OnCellClick(object sender, AntdUI.TableClickEventArgs e)
        {
            // 全文搜索的命中子行：点一下打开会话，并跳到对应的轮与步、高亮那里的关键字
            if (e?.Record is SearchRow hit)
            {
                if (e.Button != MouseButtons.Left || e.Column is AntdUI.ColumnCheck) return;
                HitRequested?.Invoke(hit.Owner, hit.Hit);
                return;
            }
            if (e?.Record is not Session session) return;
            // 右键留给右键菜单，只有左键点行才打开会话
            if (e.Button != MouseButtons.Left) return;
            // 复选列只勾选，Ctrl/Shift 多选也不打开会话（AntdUI 在触发 CellClick 前已经处理完选择）
            if (e.Column is AntdUI.ColumnCheck) return;
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return;
            OpenOwner(session);
        }

        /// <summary>打开一个会话行（Worker 会话 / [Loop] 页的 LoopRef / [Puppet] 页的留言板会话）。</summary>
        private void OpenOwner(object owner)
        {
            if (owner is LoopRef loop)
            {
                LoopRequested?.Invoke(loop.Workspace, loop.SessionId);
                return;
            }
            if (owner is not Session session) return;
            if (session.Id.StartsWith("puppet:", StringComparison.Ordinal))
            {
                string rest = session.Id["puppet:".Length..];
                int bar = rest.IndexOf('|');
                if (bar > 0) PuppetRequested?.Invoke(rest[..bar], rest[(bar + 1)..]);
                return;
            }
            if (session.Id.StartsWith("loop:", StringComparison.Ordinal))
                LoopRequested?.Invoke(session.Workspace, session.Id["loop:".Length..]);
            else OpenRequested?.Invoke(session);
        }


        // ---- Puppet 检查面：只读 + 选中，不改业务语义 ----

        internal string[] MenuItems() => _menu.Items.Select(i => i.Text ?? "").ToArray();

        internal string Selection => _project == LoopTag ? "[Loop]" : _project == PuppetTag ? "[Puppet]" : _project;

        internal string[] RowTitles() => _rows.Select(r => r.Title).ToArray();

        /// <summary>Puppet 检查面：设搜索词（只做标题筛选，不触发全文检索；全文检索走 RunFullText）。</summary>
        internal void SetSearch(string query) => _txtSearch.Text = query ?? "";

        /// <summary>Puppet 检查面：跑一次全文检索并等到命中算完，返回命中子行（最多等 5 秒）。</summary>
        internal string[] RunFullTextAndWait()
        {
            RunFullText();
            var until = DateTime.UtcNow.AddSeconds(5);
            while (_search.Busy && DateTime.UtcNow < until)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            RefreshRows();
            return SearchHitLines();
        }

        /// <summary>Puppet 检查面：当前命中的子行（「第 n 轮 m 步：…」），用来核验全文搜索真的挂上了子行。</summary>
        internal string[] SearchHitLines() => _rows
            .SelectMany(r => r.SearchRows?.OfType<SearchRow>() ?? [])
            .Select(h => h.Plain)
            .ToArray();

        internal string[] CheckedRows() => _rows.Where(r => r.Selected).Select(r => r.Title).ToArray();

        internal bool SelectLoop()
        {
            _project = LoopTag;
            _building = true;
            try
            {
                _menu.USelect();
            }
            finally
            {
                _building = false;
            }
            RefreshRows();
            return _project == LoopTag;
        }

        internal string LoopEntryText => _btnLoop.Text;

        internal string PuppetEntryText => _btnPuppet.Text;

        internal bool SelectPuppet()
        {
            _project = PuppetTag;
            _building = true;
            try
            {
                _menu.USelect();
            }
            finally
            {
                _building = false;
            }
            RefreshRows();
            return _project == PuppetTag;
        }
    }
}
