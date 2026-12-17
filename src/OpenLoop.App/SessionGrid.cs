using System.Diagnostics;
using System.Drawing;
using OpenLoop.Core.OpenCode;
using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 会话总览（Worker + Loop）一张表：**只列还挂在标签栏上的会话**——普通标签页、平铺/协作视图里的方块
    /// （方块本身就摆在平铺页里）、已拖出成独立窗口的那一份，判据由宿主经 <see cref="IsOpen"/> 注入。
    /// 标签页关掉，对应行随之消失（关闭标签 → 宿主刷新 → 行没了）。与「会话」页（按工作区分组）无关，独立成页；
    /// 状态 / 活动时间 / 步数 / 模型服务商 / 模型可排序，行末三个操作按钮。
    /// </summary>
    internal sealed class SessionGrid : UserControl
    {
        private readonly List<Row> _rows = [];
        /// <summary>勾选状态按行 id 记住：每次刷新都会重建 Row 对象，不记住就会把勾选丢掉。</summary>
        private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Model, string Provider)> _modelCache = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>读过对话文件也没有模型的会话 id：别每 2 秒重读一遍盘。</summary>
        private readonly HashSet<string> _modelMiss = new(StringComparer.OrdinalIgnoreCase);

        private readonly TableLayoutPanel _bar;
        private readonly AntdUI.Input _txtSearch;
        /// <summary>全文搜索（放大镜 + 文档）：点一下按输入框当前关键字检索一次。</summary>
        private readonly AntdUI.Button _btnFullText;
        /// <summary>清除搜索（X）：清空关键字并退出全文搜索。</summary>
        private readonly AntdUI.Button _btnClear;
        private readonly AntdUI.Select _selState;
        private readonly AntdUI.Select _selSeries;
        private readonly AntdUI.Select _selProvider;
        private readonly AntdUI.Select _selModel;
        private readonly AntdUI.Label _lblCount;
        /// <summary>批量操作（勾选行后才出现，列宽 0 ↔ 112 跟着切）：打开工作区 / 停止或继续 / 打开 / 关闭。</summary>
        private readonly AntdUI.Dropdown _btnBatch;
        private readonly ColumnStyle _batchStyle;
        private readonly AntdUI.Table _table;
        private readonly ToolTip _tipsSearch = new();
        private readonly AntdUI.ColumnCheck _colCheck;
        private readonly AntdUI.Column _colState;
        private readonly AntdUI.Column _colTitle;
        private readonly AntdUI.Column _colId;
        private readonly AntdUI.Column _colRelation;
        private readonly AntdUI.Column _colProvider;
        private readonly AntdUI.Column _colModel;
        private readonly AntdUI.Column _colActive;
        private readonly AntdUI.Column _colSteps;
        private readonly AntdUI.Column _colContext;
        private readonly AntdUI.Column _colActions;

        private readonly System.Windows.Forms.Timer _searchDelay = new() { Interval = 250 };

        /// <summary>全文搜索：命中判据与 ReadSession 的 query 同一份（SessionQuery），命中挂在会话行的子行。</summary>
        private readonly SessionSearchIndex _search = new();
        /// <summary>命中子行的展开状态（用户折叠过的保持折叠）。</summary>
        private SearchTree _tree;
        /// <summary>全文检索已按当前关键字执行过（按钮显强调色；清除后归 false）。</summary>
        private bool _fullText;
        /// <summary>输入框里当前生效的筛选词（逐字重排只按它，与全文检索词分开）。</summary>
        private string _titleQuery = "";
        private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };
        private AntdUI.Column _sortColumn;
        private bool _sortDesc;
        private bool _filling;
        private bool _ready;
        /// <summary>RefreshRows 重入保护：SyncChoice 改下拉会触发 SelectedValueChanged，回调进来会无限重排。</summary>
        private bool _refreshing;
        private readonly List<(string Id, long Sig, int Hits)> _shown = [];
        /// <summary>状态列呼吸相位：与 Tab 页图标同一节拍（MainForm.OnTabPulseTick 每 100ms 推一次）。</summary>
        private int _pulsePhase;

        public SessionGrid()
        {
            _bar = new TableLayoutPanel();
            _txtSearch = new AntdUI.Input();
            _btnFullText = new AntdUI.Button();
            _btnClear = new AntdUI.Button();
            _selState = new AntdUI.Select();
            _selSeries = new AntdUI.Select();
            _selProvider = new AntdUI.Select();
            _selModel = new AntdUI.Select();
            _lblCount = new AntdUI.Label();
            _btnBatch = new AntdUI.Dropdown();
            _batchStyle = new ColumnStyle(SizeType.Absolute, 0F);
            _table = new AntdUI.Table();
            _colCheck = new AntdUI.ColumnCheck("Selected");
            _colState = new AntdUI.Column("State", Localization.T("ColState"));
            _colTitle = new AntdUI.Column("Title", Localization.T("ColSession"));
            _colId = new AntdUI.Column("Id", Localization.T("SessionId"));
            _colRelation = new AntdUI.Column("Relation", Localization.T("关系"));
            _colProvider = new AntdUI.Column("Provider", Localization.T("模型服务商"));
            _colModel = new AntdUI.Column("Model", Localization.T("模型"));
            _colActive = new AntdUI.Column("ActiveText", Localization.T("ColStarted"));
            _colSteps = new AntdUI.Column("StepsText", Localization.T("ColSteps"));
            _colContext = new AntdUI.Column("ContextText", Localization.T("上下文"));
            _colActions = new AntdUI.Column("Actions", Localization.T("操作"));

            SuspendLayout();
            BackColor = UiStyle.Page;
            Padding = new Padding(Dip(16), Dip(12), Dip(16), Dip(12));

            BuildBar();
            BuildTable();

            _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RefreshRows(); };
            _refresh.Tick += (_, _) => RefreshRows();
            Disposed += (_, _) => { _searchDelay.Dispose(); _refresh.Dispose(); _tipsSearch.Dispose(); };
            ResumeLayout(false);
        }

        /// <summary>全文搜索按钮的二态（两处列表同一套绘制与文案）；X 只在全文搜索执行过后出现。</summary>
        private void ApplyFullTextButton()
        {
            SearchRows.StyleButton(_btnFullText, _fullText);
            _tipsSearch.SetToolTip(_btnFullText, SearchRows.ButtonHint(_fullText));
            if (_btnClear != null) _btnClear.Visible = _fullText;
        }

        /// <summary>
        /// 执行一次全文检索（点搜索按钮）：关键字取输入框当前内容，命中挂到会话行的子行。
        /// 关键字为空时等同于清除全文检索（只回到可见文字筛选）。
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

        /// <summary>清除搜索：清空输入框、退出全文检索、恢复完整列表。</summary>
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

        /// <summary>命中子行的展开状态（用户折叠过的保持折叠）：控件建好之后才能挂事件。</summary>
        private SearchTree Tree => _tree ??= new SearchTree(_table, RowIdOf, RowHasHits);

        private static string RowIdOf(object record) => record switch
        {
            Row row => row.Id,
            SearchRow hit => (hit.Owner as Row)?.Id ?? (hit.Owner as Session)?.Id ?? (hit.Owner as LoopRef)?.SessionId,
            _ => null
        };

        private static bool RowHasHits(object record)
            => record switch
            {
                Row row => row.SearchRows is { Count: > 0 },
                SearchRow => false,
                _ => false
            };

        /// <summary>本机 250% DPI：TableLayoutPanel 的尺寸/Margin 都是物理像素，一律按 DIP 换算。</summary>
        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private void BuildBar()
        {
            _bar.Dock = DockStyle.Top;
            _bar.Height = Dip(40);
            _bar.ColumnCount = 9;
            _bar.RowCount = 1;
            _bar.ColumnStyles.Clear();
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(38)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(38)));
            _bar.ColumnStyles.Add(_batchStyle);
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(132)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(116)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(148)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(176)));
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dip(130)));
            _bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            _txtSearch.Dock = DockStyle.Fill;
            _txtSearch.Radius = 8;
            _txtSearch.PlaceholderText = Localization.T("SearchSessions");
            _txtSearch.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            // 输入只做标题筛选；全文检索点右侧那颗按钮才跑一次。X 由 ApplyFullTextButton 按全文状态控制
            _txtSearch.TextChanged += (_, _) =>
            {
                _searchDelay.Stop();
                _searchDelay.Start();
            };

            // 清除搜索（X）：与「会话」页同一颗按钮
            _btnClear.Dock = DockStyle.Fill;
            _btnClear.Ghost = true;
            _btnClear.Radius = 8;
            _btnClear.IconSvg = UiIcons.Of(UiIcons.Close, UiStyle.Muted);
            _btnClear.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            _btnClear.Visible = false;
            _btnClear.Click += (_, _) => ClearSearch();

            // 全文搜索（与「会话」页同一颗按钮、同一套文案）：点一下按当前关键字检索一次，命中挂子行
            _btnFullText.Dock = DockStyle.Fill;
            _btnFullText.Ghost = true;
            _btnFullText.Radius = 8;
            _btnFullText.IconSvg = UiIcons.Of(UiIcons.FullText, UiStyle.Muted);
            _btnFullText.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            _btnFullText.Click += (_, _) => RunFullText();

            // 批量操作：只有勾选了行才把这一列展开（列宽 0 = 不占位），菜单项按选中行状态现算
            _btnBatch.Dock = DockStyle.Fill;
            _btnBatch.Text = Localization.T("批量操作");
            _btnBatch.Radius = 8;
            _btnBatch.ListAutoWidth = true;
            _btnBatch.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            _btnBatch.Visible = false;
            _btnBatch.SelectedValueChanged += OnBatchMenu;

            _selState.Dock = DockStyle.Fill;
            _selState.Radius = 8;
            _selState.ListAutoWidth = true;
            _selState.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            _selState.SelectedValueChanged += (_, _) => RefreshRows();

            _selSeries.Dock = DockStyle.Fill;
            _selSeries.Radius = 8;
            _selSeries.ListAutoWidth = true;
            _selSeries.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            _selSeries.SelectedValueChanged += (_, _) => RefreshRows();

            _selProvider.Dock = DockStyle.Fill;
            _selProvider.Radius = 8;
            _selProvider.ListAutoWidth = true;
            _selProvider.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            _selProvider.SelectedValueChanged += (_, _) => RefreshRows();

            _selModel.Dock = DockStyle.Fill;
            _selModel.Radius = 8;
            _selModel.ListAutoWidth = true;
            _selModel.Margin = new Padding(0, Dip(4), Dip(8), Dip(4));
            _selModel.SelectedValueChanged += (_, _) => RefreshRows();

            _lblCount.Dock = DockStyle.Fill;
            _lblCount.Font = new Font("Segoe UI", 8.5F);
            _lblCount.ForeColor = UiStyle.Muted;
            _lblCount.TextAlign = ContentAlignment.MiddleRight;
            _lblCount.Margin = new Padding(0);

            _bar.Controls.Add(_txtSearch, 0, 0);
            _bar.Controls.Add(_btnClear, 1, 0);
            _bar.Controls.Add(_btnFullText, 2, 0);
            _bar.Controls.Add(_btnBatch, 3, 0);
            _bar.Controls.Add(_selState, 4, 0);
            _bar.Controls.Add(_selSeries, 5, 0);
            _bar.Controls.Add(_selProvider, 6, 0);
            _bar.Controls.Add(_selModel, 7, 0);
            _bar.Controls.Add(_lblCount, 8, 0);
        }

        private void BuildTable()
        {
            _table.Dock = DockStyle.Fill;
            _table.Bordered = false;
            _table.MultipleRows = true;
            _table.VisibleHeader = true;
            _table.RowHeight = 44;   // AntdUI 自己按 DIP 缩放，与「会话」页同一行高
            _table.EmptyText = Localization.T("EmptySessions");
            _table.Margin = new Padding(0, Dip(8), 0, 0);
            _table.AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;
            _table.CellClick += OnCellClick;
            _table.CellButtonClick += OnCellButtonClick;
            _table.CheckedChanged += (_, _) => SyncBatchSoon();
            _table.CheckedOverallChanged += (_, _) => SyncBatchSoon();
            _table.SortModeChanged += OnSortModeChanged;
            _table.SetRowStyle += OnRowStyle;

            _colTitle.Ellipsis = true;
            _colModel.Ellipsis = true;
            // 树形列只为全文搜索子行服务：无子行时 AntdUI 仍无条件预留「箭头 + 间距」缩进
            // （反编译 :14897 ox = gapTree*Depth + (gapTree + TreeButtonSize)）。把 gapTree 归零，
            // 无子行时缩进只剩 TreeButtonSize（16px×DPI，箭头按钮本身，保留以支持命中行的点击折叠）。
            _table.GapTree = 0;
            _colCheck.Width = "48";
            _colCheck.SetFixed();
            _colCheck.SetRender(value => value is true, value => value);
            // 状态列纯图标：固定窄列（只放图标，宽度不再被状态文字撑开）
            _colState.MinWidth = "40";
            _colState.MaxWidth = "48";
            _colTitle.MinWidth = "200";
            _colTitle.MaxWidth = "1200";
            _colId.MinWidth = "96";
            _colRelation.MinWidth = "160";
            _colRelation.Ellipsis = true;
            _colProvider.MinWidth = "110";
            // 模型列去 @ 后缀后更短：服务商由「模型服务商」列单独承载
            _colModel.MinWidth = "130";
            _colActive.MinWidth = "96";
            _colSteps.MinWidth = "70";
            _colContext.MinWidth = "64";
            _colActions.MinWidth = "112";
            // 可排序：状态 / 活动时间 / 步数 / 模型服务商 / 模型（勾选、会话、操作三列不给排序箭头）
            _colState.SetSortOrder(true);
            _colActive.SetSortOrder(true);
            _colSteps.SetSortOrder(true);
            _colProvider.SetSortOrder(true);
            _colModel.SetSortOrder(true);

            _table.Columns.Add(_colCheck);
            _table.Columns.Add(_colState);
            _table.Columns.Add(_colTitle);
            _table.Columns.Add(_colId);
            _table.Columns.Add(_colRelation);
            _table.Columns.Add(_colProvider);
            _table.Columns.Add(_colModel);
            _table.Columns.Add(_colActive);
            _table.Columns.Add(_colSteps);
            _table.Columns.Add(_colContext);
            _table.Columns.Add(_colActions);

            Controls.Add(_table);
            Controls.Add(_bar);
        }

        internal Func<IReadOnlyList<Session>> Sessions;
        internal Func<IReadOnlyList<LoopRef>> Loops;
        internal Func<AppSettings> Settings;
        internal Func<string, string, LoopView> LiveLoop;
        /// <summary>
        /// 会话是否还挂在标签栏上（普通标签页 / 平铺与协作视图里的方块 / 已拖出成独立窗口）：
        /// 表格视图只列它认的会话，标签页关掉行就消失。参数是 Row 的 Owner（Session 或 LoopView/LoopRef）。
        /// </summary>
        internal Func<object, bool> IsOpen;
        /// <summary>会话在平铺视图里是否置顶（表格行据此与平铺高亮同色）；按会话 id 查。</summary>
        internal Func<string, bool> IsPinned;
        /// <summary>会话的 lineage 关系附注（协作主控 / 协作参与 / 旁路 / 分叉 / 引用），按原始会话 id 查。</summary>
        internal Func<string, string> Relation;

        internal event Action<Session> OpenRequested;
        internal event Action<string, string> LoopRequested;

        /// <summary>全文搜索命中子行：跳到会话里对应的轮与步并高亮关键字（宿主负责切页与滚动）。</summary>
        internal event Action<object, OpenLoop.Core.Tools.SessionHit> HitRequested;

        /// <summary>批量「关闭」：会话的标签页 / 平铺方块 / 独立窗口由宿主分别收掉（会话与任务继续）。</summary>
        internal event Action<object> CloseRequested;

        /// <summary>行右键「置顶」：把会话收进平铺视图并固定到首位（表格行随之 PinnedColor 高亮）。</summary>
        internal event Action<object> PinRequested;

        internal void Initialize()
        {
            if (_ready) return;
            _ready = true;
            _colState.Render = (_, row, _) => row is SearchRow hit ? SearchRows.Field(hit) : StateCell(row as Row, _pulsePhase);
            _colTitle.Render = (_, row, _) => row is SearchRow hit ? SearchRows.Title(hit) : TitleCell(row as Row);
            // 会话行按 SearchRows（全文搜索命中）展开子行；展开/折叠状态由控件自己记
            _colTitle.SetTree(nameof(Row.SearchRows));
            _colId.Render = (_, row, _) => (row as Row)?.IdText ?? "";
            _colRelation.Render = (_, row, _) => (row as Row)?.Relation ?? "";
            _colActive.Render = (_, row, _) => (row as Row)?.ActiveText ?? "";
            _colSteps.Render = (_, row, _) => (row as Row)?.StepsText ?? "";
            _colContext.Render = (_, row, _) => (row as Row)?.ContextText ?? "—";
            // 模型列只显示模型名（去 @provider 后缀）：服务商已由「模型服务商」列承载，避免两列重复
            _colModel.Render = (_, row, _) => (row as Row)?.ModelShort ?? "";
            _colActions.Render = (_, row, _) => ActionCells(row as Row);
            FillBuys();
            ApplyFullTextButton();
            RefreshRows();
        }

        /// <summary>
        /// 页切到前台才走定时刷新：后台页不耗 UI 线程（状态变化另有 MainForm 推送刷新）。
        /// 切到前台先立刻刷一次：标签页/方块在前台期间关掉的会话，不能等下一拍才消失。
        /// </summary>
        internal void SetActive(bool active)
        {
            _refresh.Enabled = active;
            if (active) RefreshRows();
        }

        private static Color Blend(Color color, double ratio)
            => Color.FromArgb(
                (int)Math.Round(255 - (255 - color.R) * ratio),
                (int)Math.Round(255 - (255 - color.G) * ratio),
                (int)Math.Round(255 - (255 - color.B) * ratio));

        private void FillBuys()
        {
            _selState.Items.Clear();
            _selState.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            foreach (var (tag, text) in new[]
                     {
                         ("run", Localization.T("运行中")), ("sleep", Localization.T("睡眠")),
                         ("wait", Localization.T("等待回调")), ("idle", Localization.T("空闲")),
                         ("done", Localization.T("已结束")), ("fail", Localization.T("已中断"))
                     })
                _selState.Items.Add(new AntdUI.SelectItem(text) { Tag = tag });
            _selState.SelectedIndex = 0;

            _selSeries.Items.Clear();
            _selSeries.Items.Add(new AntdUI.SelectItem(Localization.T("全部角色")) { Tag = "" });
            _selSeries.Items.Add(new AntdUI.SelectItem(Localization.T("Worker 会话")) { Tag = "worker" });
            _selSeries.Items.Add(new AntdUI.SelectItem(Localization.T("Loop 会话")) { Tag = "loop" });
            _selSeries.SelectedIndex = 0;
        }

        private static string FilterTag(AntdUI.Select select) => select.SelectedValue as string ?? "";

        /// <summary>数据源里出现过的服务商/模型：只重填变化了的清单，保住用户当前选择。</summary>
        private void SyncChoice(AntdUI.Select select, string allText, IEnumerable<string> values)
        {
            var tags = values.Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
                .ToList();
            string keep = FilterTag(select);
            var have = select.Items.OfType<AntdUI.SelectItem>().Skip(1).Select(i => i.Tag as string ?? "").ToList();
            if (have.SequenceEqual(tags, StringComparer.OrdinalIgnoreCase))
            {
                if (keep.Length > 0 && !tags.Contains(keep, StringComparer.OrdinalIgnoreCase))
                    select.SelectedIndex = 0;
                return;
            }
            select.Items.Clear();
            select.Items.Add(new AntdUI.SelectItem(allText) { Tag = "" });
            foreach (string value in tags) select.Items.Add(new AntdUI.SelectItem(value) { Tag = value });
            int index = tags.FindIndex(t => string.Equals(t, keep, StringComparison.OrdinalIgnoreCase));
            select.SelectedIndex = index < 0 ? 0 : index + 1;
        }

        internal void RefreshRows()
        {
            if (!_ready) Initialize();
            if (_refreshing) return;
            _refreshing = true;
            try
            {
                RefreshRowsCore();
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void RefreshRowsCore()
        {
            // AntdUI 把勾选写回上一轮的 Row 对象：重建前先收进 _checked，勾选才不会随刷新丢
            foreach (var old in _rows)
            {
                if (old.Selected) _checked.Add(old.Id);
                else _checked.Remove(old.Id);
            }

            var rows = new List<Row>();
            var settings = Settings?.Invoke();

            // 行 = 标签栏上还开着的会话（标签页 / 平铺方块 / 独立窗口）：关掉标签页行就随之消失
            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null || !IsOpenOwner(session)) continue;
                var row = new Row
                {
                    Owner = session,
                    Id = session.Id,
                    Workspace = session.Workspace ?? "",
                    Title = session.Title ?? "",
                    Series = "worker",
                    State = session.DisplayState,
                    Sleeping = session.Sleeping,
                    Waiting = session.Waiting,
                    CollabWaiting = session.CollabWaiting,
                    Failed = session.Failed,
                    // 步数 = 全会话累计（与详情页同一口径）；会话历史还没载入时退回索引里的最后一轮步数
                    Steps = session.Book.Turns.Count > 0 ? MainForm.TotalSteps(session.Book) : session.Steps,
                    ContextTokens = session.View?.ContextTokens ?? 0,
                    ContextLimit = session.View?.ContextLimitUsed ?? 0,
                    LastActiveAt = session.LastActiveAt,
                    Live = session,
                    IsBot = session.IsBot,
                    IsSideWork = session.IsSideWork,
                    Purpose = session.Purpose,
                    Pinned = IsPinned?.Invoke(session.Id) ?? false,
                    Relation = Relation?.Invoke(session.Id) ?? "",
                    Selected = _checked.Contains(session.Id)
                };
                rows.Add(row);
            }

            foreach (var loop in Loops?.Invoke() ?? [])
            {
                if (loop == null || string.IsNullOrWhiteSpace(loop.Workspace)) continue;
                var view = LiveLoop?.Invoke(loop.Workspace, loop.SessionId);
                if (!IsOpenOwner(view ?? (object)loop)) continue;
                var row = new Row
                {
                    Owner = loop,
                    Id = "loop:" + loop.SessionId,
                    Workspace = loop.Workspace,
                    Title = loop.Title ?? view?.Title ?? "",
                    Series = "loop",
                    State = view?.DisplayState ?? SessionState.Idle,
                    Sleeping = view?.Sleeping ?? false,
                    Waiting = view?.Waiting ?? 0,
                    CollabWaiting = view?.CollabWaiting ?? 0,
                    Failed = view?.DisplayState == SessionState.Interrupted,
                    // 全会话累计步数（与详情页同一口径）；没有活视图时退回索引里的最后一轮步数
                    Steps = view?.TotalSteps ?? loop.Steps,
                    ContextTokens = view?.ContextTokens ?? 0,
                    ContextLimit = view?.ContextLimitUsed ?? 0,
                    LastActiveAt = loop.UpdatedAt.LocalDateTime,
                    LiveLoopView = view,
                    Pinned = IsPinned?.Invoke("loop:" + loop.SessionId) ?? false,
                    Relation = Relation?.Invoke(loop.SessionId) ?? "",
                    Purpose = view?.Purpose
                        ?? global::OpenLoop.Service.Storage.SessionLineage.Get(loop.SessionId)?.Purpose ?? "",
                    Selected = _checked.Contains("loop:" + loop.SessionId)
                };
                rows.Add(row);
            }

            bool adding = false;
            foreach (var row in rows)
            {
                // 活着的会话优先：用户换过模型要立刻反映，缓存只服务没开过标签页的冷会话
                string live = row.Live?.View?.Model;
                if (string.IsNullOrWhiteSpace(live)) live = row.LiveLoopView?.Model;
                if (!string.IsNullOrWhiteSpace(live))
                {
                    row.Model = live;
                    row.Provider = ProviderOf(settings, live);
                    _modelCache[row.Id] = (row.Model, row.Provider);
                    continue;
                }
                if (_modelCache.TryGetValue(row.Id, out var hit))
                {
                    (row.Model, row.Provider) = hit;
                    continue;
                }
                adding = true;
            }
            // 没打开过标签页的冷会话：模型要读对话文件，一次给后台，回来了再刷一遍
            if (adding && !_filling) FillModelsAsync();

            SyncChoice(_selProvider, Localization.T("全部服务商"), rows.Select(r => r.Provider));
            SyncChoice(_selModel, Localization.T("全部模型"), rows.Select(r => r.Model));

            string q = _txtSearch.Text?.Trim() ?? "";
            // 输入框只做可见文字筛选（逐字重排很便宜）；全文检索只在点搜索按钮时跑一次，见 RunFullText
            if (!string.Equals(q, _titleQuery, StringComparison.Ordinal))
            {
                _titleQuery = q;
                _tree?.Reset();
            }
            string state = FilterTag(_selState);
            string series = FilterTag(_selSeries);
            string provider = FilterTag(_selProvider);
            string model = FilterTag(_selModel);

            var matched = rows.Where(r =>
                    (series.Length == 0 || r.Series == series)
                    && (state.Length == 0 || StateKey(r) == state)
                    && (provider.Length == 0 || string.Equals(r.Provider, provider, StringComparison.OrdinalIgnoreCase))
                    && (model.Length == 0 || string.Equals(r.Model, model, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            // 没有全文检索结果：只按表里看得见的文字粗筛（与改版前一致）。
            // 有：按命中挂子行（命中在后台算过，新出现的会话补扫一趟）。
            var pending = new List<SessionSearchIndex.Item>();
            var shown = new List<Row>();
            foreach (var row in matched)
            {
                row.SearchRows = [];
                if (!_search.Active)
                {
                    if (q.Length == 0 || row.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase)) shown.Add(row);
                    continue;
                }

                var loader = LoaderOf(row);
                if (loader == null)
                {
                    if (row.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase)) shown.Add(row);
                    continue;
                }

                string searchSig = SessionSearchIndex.Signature(0, row.Steps, row.LastActiveAt);
                var hits = _search.TryGet(row.Id, searchSig);
                if (hits == null)
                {
                    // 检索之后才活跃的会话还没扫过：这一帧先按可见文字筛，排到后台补扫
                    if (row.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase)) shown.Add(row);
                    pending.Add(new SessionSearchIndex.Item { Key = row.Id, Sig = searchSig, Load = loader });
                    continue;
                }

                row.SearchRows = SearchRows.Build(hits, row.Owner);
                if (hits.Count > 0 || row.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase)) shown.Add(row);
            }

            Sort(shown);
            _rows.Clear();
            _rows.AddRange(shown);
            _lblCount.Text = string.Format(Localization.T("{0} / {1} 个会话"), _rows.Count, rows.Count);

            bool same = _shown.Count == _rows.Count;
            if (same)
            {
                for (int i = 0; i < _rows.Count; i++)
                    if (_shown[i].Id != _rows[i].Id || _shown[i].Sig != _rows[i].Signature
                        // 命中子行从无到有也算变化：后台算完要把子行挂上去
                        || _shown[i].Hits != (_rows[i].SearchRows?.Count ?? 0)) { same = false; break; }
            }
            if (!same)
            {
                _shown.Clear();
                foreach (var row in _rows) _shown.Add((row.Id, row.Signature, row.SearchRows?.Count ?? 0));
                _table.DataSource = null;
                _table.DataSource = _rows;
                // 全文搜索时命中就是要看的：新出现的子行默认展开（用户手动折叠过的保持折叠）
                ExpandHits();
            }
            _tipsSearch.SetToolTip(_txtSearch, _search.Error != null
                ? string.Format(Localization.T("正则无效：{0}"), _search.Error)
                : _search.Active
                    ? Localization.T("搜索会话（当前关键字已按全文检索筛过；输 re: 前缀按正则匹配）")
                    : Localization.T("搜索会话"));
            if (pending.Count > 0) _search.Ensure(pending, PostRefresh);
            // 行重建过：勾选/运行状态可能变了，批量操作按钮与菜单项跟着重算
            SyncBatch();
        }

        /// <summary>检索输入：活会话在界面线程拍快照，冷会话后台读对话文件（见 SessionSearchIndex.Loader）。</summary>
        private Func<IReadOnlyList<OpenLoop.Core.Tools.SessionTurnText>> LoaderOf(Row row)
            => row.Live != null
                ? SessionSearchIndex.Loader(row.Live)
                : SessionSearchIndex.Loader(row.Owner as LoopRef, row.LiveLoopView);

        /// <summary>
        /// 把有命中的会话行展开成子行：用户手动折叠过的保持折叠（否则每次定时刷新都会重新展开，
        /// 折叠等于按不住）。展开动作自己也会触发 ExpandChanged，由 SearchTree 挡掉。
        /// </summary>
        private void ExpandHits()
            => Tree.Expand(_search.Active ? _rows : []);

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

        /// <summary>
        /// 行是否该留在表里：宿主注入的「还挂在标签栏上」判据（标签页 / 平铺方块 / 独立窗口）。
        /// 没注入时退回旧口径（按行状态判运行中），别让控件自己猜。
        /// </summary>
        private bool IsOpenOwner(object owner)
            => IsOpen?.Invoke(owner) ?? (owner is Session s && s.State == SessionState.Running);

        /// <summary>
        /// 「关闭所有非活动会话」之后调用：标签页/方块已由宿主关掉，行随刷新自然消失；
        /// 这里只把勾选里已不存在的行清掉（勾选按 id 记住，残留会让计数假高）。
        /// </summary>
        internal void RemoveInactive()
        {
            RefreshRows();
            var live = new HashSet<string>(_rows.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
            if (_checked.RemoveWhere(id => !live.Contains(id)) > 0) RefreshRows();
        }


        private void FillModelsAsync()
        {
            _filling = true;
            var targets = new List<(string Id, string Workspace, string Kind)>();
            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null || !IsOpenOwner(session)) continue;
                if (_modelCache.ContainsKey(session.Id) || _modelMiss.Contains(session.Id)) continue;
                if (session.View != null && !string.IsNullOrWhiteSpace(session.View.Model)) continue;
                targets.Add((session.Id, session.Workspace ?? "", session.Id));
            }
            foreach (var loop in Loops?.Invoke() ?? [])
            {
                string id = "loop:" + loop.SessionId;
                if (!IsOpenOwner(LiveLoop?.Invoke(loop.Workspace, loop.SessionId) ?? (object)loop)) continue;
                if (_modelCache.ContainsKey(id) || _modelMiss.Contains(id)) continue;
                if (LiveLoop?.Invoke(loop.Workspace, loop.SessionId)?.Model is { Length: > 0 }) continue;
                targets.Add((id, loop.Workspace ?? "", loop.SessionId));
            }
            if (targets.Count == 0)
            {
                _filling = false;
                return;
            }
            var settings = Settings?.Invoke();
            Task.Run(() =>
            {
                var filled = new List<KeyValuePair<string, (string, string)>>();
                foreach (var (id, workspace, kind) in targets)
                {
                    try
                    {
                        string model = ChatHistory.LastModel(workspace, kind).Model;
                        if (string.IsNullOrWhiteSpace(model)) continue;
                        filled.Add(new KeyValuePair<string, (string, string)>(id, (model, ProviderOf(settings, model))));
                    }
                    catch
                    {
                        // 单个文件读失败不影响其它行
                    }
                }
                if (IsDisposed) return;                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        foreach (var pair in filled) _modelCache[pair.Key] = pair.Value;
                        // 对话文件里也没有模型（老会话/从未发过消息）：记下来别再反复读盘
                        foreach (var (id, _, _) in targets)
                            if (!_modelCache.ContainsKey(id)) _modelMiss.Add(id);
                        _filling = false;
                        if (!IsDisposed) RefreshRows();
                    }));
                }
                catch (InvalidOperationException)
                {
                    _filling = false;
                }
            });
        }

        private static string ProviderOf(AppSettings settings, string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return "";
            try
            {
                if (OpenCodeHub.IsModel(model))
                    // opencode 模型 id 形如 opencode/<modelID>@<providerID>：真实服务商在 @ 后缀里
                    // （agent2api / teamorouter / openrouter …）。硬编码成 "opencode" 会把它们全吞掉，
                    // 表格视图因此永远看不到 agent2api；解析不到才回退虚拟提供商名。
                    return OpenCodeModelId.TryParse(model, out var reference) && reference.ProviderID.Length > 0
                        ? reference.ProviderID
                        : "opencode";
                string registered = settings?.ProviderFor(model)?.Name;
                if (!string.IsNullOrEmpty(registered)) return registered;
                // 没登记的网关 id（a2a/*、teamorouter/*…）：取前缀当服务商显示值，别让这一列空白
                int slash = model.IndexOf('/');
                return slash > 0 ? model[..slash] : "";
            }
            catch
            {
                return "";
            }
        }

        private void Sort(List<Row> rows)
        {
            if (_sortColumn == null || rows.Count < 2) return;
            Comparison<Row> cmp = _sortColumn.Key switch
            {
                "Provider" => (a, b) => string.Compare(a.Provider, b.Provider, StringComparison.OrdinalIgnoreCase),
                "Model" => (a, b) => string.Compare(a.Model, b.Model, StringComparison.OrdinalIgnoreCase),
                // 状态按状态序排，同状态内后活动的在前；活动时间/步数按真实值排，不按显示文本
                "State" => (a, b) => StateRank(a) != StateRank(b)
                    ? StateRank(a).CompareTo(StateRank(b))
                    : b.LastActiveAt.CompareTo(a.LastActiveAt),
                "ActiveText" => (a, b) => a.LastActiveAt.CompareTo(b.LastActiveAt),
                "StepsText" => (a, b) => a.Steps.CompareTo(b.Steps),
                _ => null
            };
            if (cmp == null) return;
            var sorted = rows.OrderBy(r => r, Comparer<Row>.Create((a, b) =>
            {
                int c = cmp(a, b);
                return _sortDesc ? -c : c;
            })).ToList();
            rows.Clear();
            rows.AddRange(sorted);
        }

        private bool OnSortModeChanged(object sender, AntdUI.TableSortModeEventArgs e)
        {
            _sortColumn = e.SortMode == AntdUI.SortMode.NONE ? null : e.Column;
            _sortDesc = e.SortMode == AntdUI.SortMode.DESC;
            RefreshRows();
            return true;
        }

        /// <summary>状态列排序用的次序（与顶部状态筛选的先后一致）：运行中 → 睡眠 → 等待 → 空闲 → 已结束 → 已中断。</summary>
        private static int StateRank(Row row) => StateKey(row) switch
        {
            "run" => 0,
            "sleep" => 1,
            "wait" => 2,
            "idle" => 3,
            "done" => 4,
            "fail" => 5,
            _ => 6
        };

        private static string StateKey(Row row)
            => row == null ? "" : row.Sleeping ? "sleep" : row.State switch
            {
                SessionState.Running => "run",
                SessionState.Waiting => "wait",
                SessionState.Interrupted => "fail",
                SessionState.Done => "done",
                _ => "idle"
            };

        private AntdUI.Table.CellStyleInfo OnRowStyle(object sender, AntdUI.TableSetRowStyleEventArgs e)
        {
            if (e.Record is not Row row) return null;
            Color back = SessionVisuals.RowBack(row.VisualKind);
            return back.A == 0 ? null : new AntdUI.Table.CellStyleInfo { BackColor = back };
        }

        /// <summary>
        /// 状态列：纯图标，与 Tab 页签完全同源（<see cref="SessionVisuals.Icon"/>，同一套状态判据）：
        /// Worker 状态点、Loop 同心圆、Bot 机器人、旁路列表；运行中/协作呼吸、等待回调时钟（橙色）、
        /// 睡眠 zzZ、停止红点、结束绿点。文字只进 tooltip（「等待回调」「运行中 · 后台 N」等）。
        /// </summary>
        private static AntdUI.ICell StateCell(Row row, int phase)
        {
            if (row == null) return new AntdUI.CellButton("state", "");
            string icon = SessionVisuals.Icon(row.VisualKind, row.State, row.Series == "loop",
                row.Live?.IsSideWork ?? row.IsSideWork, phase, isBot: row.Live?.IsBot ?? row.IsBot,
                purpose: row.Purpose);
            // 文案复用会话页徽标同一批本地化键，不另造新键
            string text = row.Waiting > 0
                ? string.Format(Localization.T(row.State == SessionState.Running
                    ? "运行中 · 后台 {0}" : "等待 {0}"), row.Waiting)
                : row.Sleeping ? Localization.T("睡眠") : row.StateText;
            return new AntdUI.CellButton("state", "")
            {
                IconSvg = icon,
                IconGap = 0,
                Tooltip = text,
                Type = AntdUI.TTypeMini.Default,
                Ghost = true,
                BorderWidth = 0,
                Radius = 6,
                Fore = UiStyle.Text
            };
        }

        private static AntdUI.CellButton TitleCell(Row row)
        {
            return new AntdUI.CellButton("title", row?.Title ?? "")
            {
                IconGap = 6,
                Fore = row?.Series == "loop" ? UiStyle.Loop : UiStyle.Text,
                Type = AntdUI.TTypeMini.Default,
                Ghost = true,
                BorderWidth = 0,
                Radius = 8
            };
        }

        /// <summary>状态列呼吸由 MainForm 的 100ms 节拍推：只重渲染表格，不重建行（保住勾选、折叠与排序）。</summary>
        internal void TickPulse(int phase)
        {
            if (_refreshing || phase == _pulsePhase) return;
            _pulsePhase = phase;
            _table.Refresh();
        }

        // 与 Tab 页同源：对活视图判 IsRunning。不能用 Owner 单点判——Loop 行的 Owner 是 LoopRef，IsRunning 认不出，跑着的 Loop 就不会呼吸。
        internal bool HasRunningRow() => _rows.Any(r =>
            SessionVisuals.IsRunning(r.Owner) || SessionVisuals.IsRunning(r.Live) || SessionVisuals.IsRunning(r.LiveLoopView));

        private static AntdUI.ICell[] ActionCells(Row row)
        {
            if (row == null) return [];
            bool canStop = row.State == SessionState.Running;
            return
            [
                IconBtn("open", UiIcons.Of(UiIcons.Folder, UiStyle.Muted), Localization.T("打开工作区")),
                IconBtn("stop", UiIcons.Of(UiIcons.Stop, canStop ? UiStyle.Error : UiStyle.Muted),
                    Localization.T("停止"), enabled: canStop),
                IconBtn("go", UiIcons.Of(UiIcons.Go, UiStyle.Accent), Localization.T("前往会话"))
            ];
        }

        /// <summary>纯图标操作按钮：id 单参构造（首参是 id 不是文本），图标走 IconSvg 属性。</summary>
        private static AntdUI.CellButton IconBtn(string id, string svg, string tooltip, bool enabled = true)
            => new(id)
            {
                IconSvg = svg,
                Tooltip = tooltip,
                Enabled = enabled,
                Ghost = true,
                BorderWidth = 0,
                Radius = 6,
                Gap = 4
            };

        private void OnCellButtonClick(object sender, AntdUI.TableButtonEventArgs e)
        {
            if (e?.Record is not Row row) return;
            switch (e.Btn?.Id)
            {
                // 标题/状态列渲染成 CellButton（CellLink）：AntdUI 在 MouseUpBtn 命中 CellLink 后
                // 只发 CellButtonClick 并 return，不会再冒 CellClick，所以这里要补上打开会话。
                case "title":
                    if ((ModifierKeys & (Keys.Control | Keys.Shift)) == 0) OpenRow(row);
                    break;
                case "open": OpenWorkspace(row.Workspace); break;
                case "stop": StopRow(row); break;
                case "go": OpenRow(row); break;
            }
        }

        private void OnCellClick(object sender, AntdUI.TableClickEventArgs e)
        {
            // 全文搜索的命中子行：点一下打开会话，并跳到对应的轮与步、高亮那里的关键字
            if (e?.Record is SearchRow hit)
            {
                if (e.Button != MouseButtons.Left || e.Column is AntdUI.ColumnCheck) return;
                if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return;
                HitRequested?.Invoke(hit.Owner, hit.Hit);
                return;
            }
            if (e?.Record is not Row row) return;
            if (e.Button == MouseButtons.Right)
            {
                if (e.Column is AntdUI.ColumnCheck) return;
                ShowRowMenu(row);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (e.Column is AntdUI.ColumnCheck) return;
            if (e.Column is { Key: "Actions" }) return;
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return;
            OpenRow(row);
        }

        /// <summary>
        /// 行右键菜单：操作列的冗余入口（置顶 / 打开工作区 / 前往会话 / 停止 / 关闭页面）。
        /// 「置顶」把会话收进平铺视图并固定到首位，行高亮随平铺置顶状态同步；用分隔线分组。
        /// </summary>
        private void ShowRowMenu(Row row)
        {
            if (row == null || IsDisposed) return;
            bool canStop = row.State == SessionState.Running;
            bool pinned = row.Pinned;
            var items = new System.Collections.Generic.List<AntdUI.IContextMenuStripItem>
            {
                // 置顶：固定到首位（平铺置顶同色高亮）。会话已置顶时给「取消固定」。
                new AntdUI.ContextMenuStripItem(Localization.T(pinned ? "取消固定" : "固定到首位")) { ID = "pin" },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("打开工作区")) { ID = "workspace" },
                new AntdUI.ContextMenuStripItem(Localization.T("前往会话")) { ID = "open" },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("停止")) { ID = "stop", Enabled = canStop },
                new AntdUI.ContextMenuStripItem(Localization.T("关闭页面")) { ID = "close" }
            };
            // 菜单锚在表格上：回调里可能把会话收进平铺视图（行会消失），别让锚变成已销毁的控件
            var config = new AntdUI.ContextMenuStrip.Config(_table, chosen => OnRowMenu(row, chosen?.ID), items.ToArray())
            {
                PaddRatio = [0.7f, 0.2f]
            };
            config.SetGap(0.12f);
            AntdUI.ContextMenuStrip.open(config);
        }

        private void OnRowMenu(Row row, string id)
        {
            switch (id)
            {
                case "pin":
                    PinRequested?.Invoke(row.Owner);
                    RefreshRows();
                    break;
                case "workspace": OpenWorkspace(row.Workspace); break;
                case "open": OpenRow(row); break;
                case "stop": StopRow(row); break;
                case "close": CloseRequested?.Invoke(row.Owner); break;
            }
        }

        private void OpenRow(Row row)
        {
            switch (row.Owner)
            {
                case Session session: OpenRequested?.Invoke(session); break;
                case LoopRef loop: LoopRequested?.Invoke(loop.Workspace, loop.SessionId); break;
            }
        }

        private void StopRow(Row row, bool refresh = true)
        {
            switch (row.Owner)
            {
                case Session session:
                    session.View?.Stop();
                    break;
                case LoopRef loop:
                    row.LiveLoopView?.Stop();
                    break;
            }
            if (refresh) RefreshRows();
        }

        /// <summary>批量操作菜单项按当前勾选现算，选完把选中项清掉（下拉标题保持「批量操作」）。</summary>
        private void OnBatchMenu(object sender, AntdUI.ObjectNEventArgs e)
        {
            string key = _btnBatch.SelectedValue as string;
            _btnBatch.SelectedValue = null;
            RunBatch(key);
        }

        /// <summary>
        /// 勾选变化后刷新「批量操作」：没有勾选就收起这一列；有跑着的给「停止」，否则队列被 Stop 暂停的
        /// 给「继续」（Worker 与 Loop 同一判据，走 ChatViewBase.QueuePaused）。
        /// </summary>
        private void SyncBatch()
        {
            var picked = _rows.Where(r => r.Selected).ToList();
            bool any = picked.Count > 0;
            if (_btnBatch.Visible != any)
            {
                _btnBatch.Visible = any;
                _batchStyle.Width = any ? Dip(112) : 0F;
            }
            if (!any) return;

            bool running = picked.Any(r => r.State == SessionState.Running);
            bool paused = !running && picked.Any(r => r.LiveView?.QueuePaused == true);
            _btnBatch.Items.Clear();
            _btnBatch.Items.Add(new AntdUI.SelectItem(Localization.T("打开工作区")) { Tag = "workspace" });
            if (running) _btnBatch.Items.Add(new AntdUI.SelectItem(Localization.T("停止")) { Tag = "stop" });
            else if (paused) _btnBatch.Items.Add(new AntdUI.SelectItem(Localization.T("继续")) { Tag = "resume" });
            _btnBatch.Items.Add(new AntdUI.SelectItem(Localization.T("打开")) { Tag = "open" });
            _btnBatch.Items.Add(new AntdUI.SelectItem(Localization.T("关闭")) { Tag = "close" });
        }

        /// <summary>AntdUI 可能先发勾选事件、后写回行对象：推到消息循环下一轮再读。</summary>
        private void SyncBatchSoon()
        {
            if (IsDisposed) return;
            try { BeginInvoke(new Action(SyncBatch)); } catch (InvalidOperationException) { }
        }

        /// <summary>批量操作只作用于勾选的行。「关闭」交宿主按标签页/方块/独立窗口分别处理（会话与任务不停）。</summary>
        private void RunBatch(string key)
        {
            var picked = _rows.Where(r => r.Selected).ToList();
            if (string.IsNullOrEmpty(key) || picked.Count == 0) return;
            switch (key)
            {
                case "workspace":
                    foreach (string dir in picked.Select(r => r.Workspace)
                                 .Where(w => !string.IsNullOrWhiteSpace(w))
                                 .Distinct(StringComparer.OrdinalIgnoreCase))
                        OpenWorkspace(dir);
                    break;
                case "stop":
                    foreach (var row in picked)
                        if (row.State == SessionState.Running) StopRow(row, refresh: false);
                    break;
                case "resume":
                    foreach (var row in picked) row.LiveView?.ResumeQueue();
                    break;
                case "open":
                    foreach (var row in picked) OpenRow(row);
                    break;
                case "close":
                    foreach (var row in picked) CloseRequested?.Invoke(row.Owner);
                    break;
            }
            RefreshRows();
        }

        private static void OpenWorkspace(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return;
            try { Process.Start(new ProcessStartInfo { FileName = workspace, UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Warn("打开工作区失败：" + ex.Message); }
        }

        internal string[] RowTitles() => _rows.Select(r => r.Title).ToArray();

        private sealed class Row
        {
            public object Owner;
            // 列值一律经 TypeDescriptor 取（只认属性，公开字段读不到）：绑到列上的成员都写成属性
            public string Id { get; set; } = "";
            public string Workspace { get; set; } = "";
            public string Title { get; set; } = "";
            /// <summary>会话 id 列：去掉 loop: 前缀（内部唯一 id 的显示口径；A-xxx/I-xxx 前缀本身已能区分会话类型）。</summary>
            public string IdText => Tip;
            /// <summary>悬停图标/标题时显示的会话 id：去掉 Loop 行的 loop: 前缀，与留言板身份一致。</summary>
            public string Tip => Id.StartsWith("loop:", StringComparison.Ordinal) ? Id[5..] : Id;
            public string Relation { get; set; } = "";
            public string Series { get; set; } = "worker";
            public SessionState State { get; set; } = SessionState.Idle;
            public bool Sleeping;
            public int Waiting;
            public int CollabWaiting;
            public bool Failed;
            public bool Pinned;
            public int Steps { get; set; }
            public DateTime LastActiveAt;
            public bool Selected { get; set; }
            public Session Live;
            public LoopView LiveLoopView;
            /// <summary>活视图（Worker 的 SessionView / Loop 的 LoopView）：停止与继续只在 ChatViewBase 上取，两侧同一套判据。</summary>
            public ChatViewBase LiveView
            {
                get
                {
                    ChatViewBase view = Live?.View;
                    return view ?? LiveLoopView;
                }
            }
            public bool IsBot;
            public bool IsSideWork;
            public string Purpose { get; set; } = "";

            /// <summary>全文搜索命中的子行（挂在标题列的树形子行上）：空/不搜索时没有子行。</summary>
            public List<object> SearchRows { get; set; }

            public SessionVisualKind VisualKind => SessionVisuals.KindOf(State, Sleeping, Waiting, CollabWaiting, Failed, Pinned);

            public string ActiveText => LastActiveAt.ToString("MM-dd HH:mm");
            public string StepsText => Steps <= 0 ? "—" : Steps.ToString();
            /// <summary>上下文占用百分比：活视图有 token 快照才算，冷会话无数据显「—」。</summary>
            public string ContextText => ContextTokens > 0 && ContextLimit > 0
                ? $"{Math.Clamp(ContextTokens * 100.0 / ContextLimit, 0, 999):0}%"
                : "—";
            public int ContextTokens { get; set; }
            public int ContextLimit { get; set; }
            // Provider / Model 必须是属性：AntdUI 取列值走 TypeDescriptor，字段读不到（会渲染成空白）
            public string Model { get; set; } = "";
            public string Provider { get; set; } = "";
            /// <summary>模型列显示名：去掉「@服务商」后缀（服务商已有单独列承载），opencode 行只剩模型 id。</summary>
            public string ModelShort
            {
                get
                {
                    int at = Model.LastIndexOf('@');
                    return at > 0 ? Model[..at] : Model;
                }
            }
            /// <summary>搜索只匹配表里看得见的文字（标题、服务商、模型、状态、步数、活动时间）。</summary>
            public string SearchText => string.Join(" ", Id, Title, Relation, Provider, Model, StateText, StepsText, ActiveText);

            public string StateText => Sleeping ? Localization.T("睡眠") : State switch
            {
                SessionState.Running => Localization.T("运行中"),
                SessionState.Waiting => Localization.T("等待回调"),
                SessionState.Done => Localization.T("已结束"),
                SessionState.Interrupted => Localization.T("已中断"),
                _ => Localization.T("空闲")
            };

            public long Signature
            {
                get
                {
                    long hash = State.GetHashCode();
                    hash = hash * 31 + (Sleeping ? 1 : 0);
                    hash = hash * 31 + Waiting;
                    hash = hash * 31 + CollabWaiting;
                    hash = hash * 31 + (Failed ? 1 : 0);
                    hash = hash * 31 + (Pinned ? 1 : 0);
                    hash = hash * 31 + Steps;
                    hash = hash * 31 + ContextTokens;
                    hash = hash * 31 + ContextLimit;
                    hash = hash * 31 + LastActiveAt.Ticks;
                    hash = hash * 31 + Title.GetHashCode();
                    hash = hash * 31 + Relation.GetHashCode();
                    hash = hash * 31 + Model.GetHashCode();
                    hash = hash * 31 + Provider.GetHashCode();
                    return hash;
                }
            }
        }
    }
}
