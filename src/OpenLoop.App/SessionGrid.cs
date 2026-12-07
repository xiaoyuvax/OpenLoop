using System.Diagnostics;
using System.Drawing;
using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 全局会话总览：Worker 与 Loop 的全部会话（含未打开标签页的冷会话）一张表。
    /// 与「会话」页（按工作区分组）无关，独立成页；「模型服务商」「模型」可排序，行末三个操作按钮。
    /// </summary>
    internal sealed class SessionGrid : UserControl
    {
        private static readonly Color BackRunning = Blend(UiStyle.Accent, 0.07);
        private static readonly Color BackSleeping = Blend(UiStyle.Sleep, 0.10);
        private static readonly Color BackWaiting = Blend(UiStyle.Wait, 0.12);
        private static readonly Color BackFailed = Blend(UiStyle.Error, 0.10);
        private static readonly Color BackDone = Blend(UiStyle.Success, 0.07);

        private readonly List<Row> _rows = [];
        /// <summary>勾选状态按行 id 记住：每次刷新都会重建 Row 对象，不记住就会把勾选丢掉。</summary>
        private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Model, string Provider)> _modelCache = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>读过对话文件也没有模型的会话 id：别每 2 秒重读一遍盘。</summary>
        private readonly HashSet<string> _modelMiss = new(StringComparer.OrdinalIgnoreCase);

        private readonly TableLayoutPanel _bar;
        private readonly AntdUI.Input _txtSearch;
        private readonly AntdUI.Select _selState;
        private readonly AntdUI.Select _selSeries;
        private readonly AntdUI.Select _selProvider;
        private readonly AntdUI.Select _selModel;
        private readonly AntdUI.Label _lblCount;
        private readonly AntdUI.Table _table;
        private readonly AntdUI.ColumnCheck _colCheck;
        private readonly AntdUI.Column _colState;
        private readonly AntdUI.Column _colTitle;
        private readonly AntdUI.Column _colProvider;
        private readonly AntdUI.Column _colModel;
        private readonly AntdUI.Column _colActive;
        private readonly AntdUI.Column _colSteps;
        private readonly AntdUI.Column _colActions;

        private readonly System.Windows.Forms.Timer _searchDelay = new() { Interval = 250 };
        private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };
        private AntdUI.Column _sortColumn;
        private bool _sortDesc;
        private bool _filling;
        private bool _ready;
        /// <summary>RefreshRows 重入保护：SyncChoice 改下拉会触发 SelectedValueChanged，回调进来会无限重排。</summary>
        private bool _refreshing;
        private readonly List<(string Id, long Sig)> _shown = [];

        public SessionGrid()
        {
            _bar = new TableLayoutPanel();
            _txtSearch = new AntdUI.Input();
            _selState = new AntdUI.Select();
            _selSeries = new AntdUI.Select();
            _selProvider = new AntdUI.Select();
            _selModel = new AntdUI.Select();
            _lblCount = new AntdUI.Label();
            _table = new AntdUI.Table();
            _colCheck = new AntdUI.ColumnCheck("Selected");
            _colState = new AntdUI.Column("State", Localization.T("ColState"));
            _colTitle = new AntdUI.Column("Title", Localization.T("ColSession"));
            _colProvider = new AntdUI.Column("Provider", Localization.T("模型服务商"));
            _colModel = new AntdUI.Column("Model", Localization.T("模型"));
            _colActive = new AntdUI.Column("ActiveText", Localization.T("ColStarted"));
            _colSteps = new AntdUI.Column("StepsText", Localization.T("ColSteps"));
            _colActions = new AntdUI.Column("Actions", Localization.T("操作"));

            SuspendLayout();
            BackColor = UiStyle.Page;
            Padding = new Padding(Dip(16), Dip(12), Dip(16), Dip(12));

            BuildBar();
            BuildTable();

            _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RefreshRows(); };
            _refresh.Tick += (_, _) => RefreshRows();
            Disposed += (_, _) => { _searchDelay.Dispose(); _refresh.Dispose(); };
            ResumeLayout(false);
        }

        /// <summary>本机 250% DPI：TableLayoutPanel 的尺寸/Margin 都是物理像素，一律按 DIP 换算。</summary>
        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private void BuildBar()
        {
            _bar.Dock = DockStyle.Top;
            _bar.Height = Dip(40);
            _bar.ColumnCount = 6;
            _bar.RowCount = 1;
            _bar.ColumnStyles.Clear();
            _bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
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
            _txtSearch.TextChanged += (_, _) => { _searchDelay.Stop(); _searchDelay.Start(); };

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
            _bar.Controls.Add(_selState, 1, 0);
            _bar.Controls.Add(_selSeries, 2, 0);
            _bar.Controls.Add(_selProvider, 3, 0);
            _bar.Controls.Add(_selModel, 4, 0);
            _bar.Controls.Add(_lblCount, 5, 0);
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
            _table.SortModeChanged += OnSortModeChanged;
            _table.SetRowStyle += OnRowStyle;

            _colTitle.Ellipsis = true;
            _colModel.Ellipsis = true;
            _colCheck.Width = "48";
            _colCheck.SetFixed();
            _colCheck.SetRender(value => value is true, value => value);
            _colState.MinWidth = "92";
            _colTitle.MinWidth = "240";
            _colTitle.MaxWidth = "1200";
            _colProvider.MinWidth = "110";
            _colModel.MinWidth = "180";
            _colActive.MinWidth = "130";
            _colSteps.MinWidth = "70";
            _colActions.MinWidth = "112";
            // 只有「模型服务商」「模型」可排序（记忆里其它列不给排序箭头）
            _colProvider.SetSortOrder(true);
            _colModel.SetSortOrder(true);

            _table.Columns.Add(_colCheck);
            _table.Columns.Add(_colState);
            _table.Columns.Add(_colTitle);
            _table.Columns.Add(_colProvider);
            _table.Columns.Add(_colModel);
            _table.Columns.Add(_colActive);
            _table.Columns.Add(_colSteps);
            _table.Columns.Add(_colActions);

            Controls.Add(_table);
            Controls.Add(_bar);
        }

        internal Func<IReadOnlyList<Session>> Sessions;
        internal Func<IReadOnlyList<LoopRef>> Loops;
        internal Func<AppSettings> Settings;
        internal Func<string, string, LoopView> LiveLoop;

        internal event Action<Session> OpenRequested;
        internal event Action<string, string> LoopRequested;

        internal void Initialize()
        {
            if (_ready) return;
            _ready = true;
            _colState.Render = (_, row, _) => Badge(row as Row);
            _colTitle.Render = (_, row, _) => TitleCell(row as Row);
            _colActive.Render = (_, row, _) => (row as Row)?.ActiveText ?? "";
            _colSteps.Render = (_, row, _) => (row as Row)?.StepsText ?? "";
            _colActions.Render = (_, row, _) => ActionCells(row as Row);
            FillBuys();
            RefreshRows();
        }

        /// <summary>页切到前台才走定时刷新：后台页不耗 UI 线程（状态变化另有 MainForm 推送刷新）。</summary>
        internal void SetActive(bool active) => _refresh.Enabled = active;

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

            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null) continue;
                rows.Add(new Row
                {
                    Owner = session,
                    Id = session.Id,
                    Workspace = session.Workspace ?? "",
                    Title = session.Title ?? "",
                    Series = "worker",
                    State = session.DisplayState,
                    Sleeping = session.Sleeping,
                    Waiting = session.Waiting,
                    Failed = session.Failed,
                    Steps = session.Steps,
                    LastActiveAt = session.LastActiveAt,
                    Live = session,
                    Selected = _checked.Contains(session.Id)
                });
            }

            foreach (var loop in Loops?.Invoke() ?? [])
            {
                if (loop == null || string.IsNullOrWhiteSpace(loop.Workspace)) continue;
                var view = LiveLoop?.Invoke(loop.Workspace, loop.SessionId);
                rows.Add(new Row
                {
                    Owner = loop,
                    Id = "loop:" + loop.SessionId,
                    Workspace = loop.Workspace,
                    Title = loop.Title ?? view?.Title ?? "",
                    Series = "loop",
                    State = view?.DisplayState ?? SessionState.Idle,
                    Sleeping = view?.Sleeping ?? false,
                    Waiting = view?.Waiting ?? 0,
                    Failed = view?.DisplayState == SessionState.Interrupted,
                    Steps = loop.Steps,
                    LastActiveAt = loop.UpdatedAt.LocalDateTime,
                    LiveLoopView = view,
                    Selected = _checked.Contains("loop:" + loop.SessionId)
                });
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
            string state = FilterTag(_selState);
            string series = FilterTag(_selSeries);
            string provider = FilterTag(_selProvider);
            string model = FilterTag(_selModel);

            var shown = rows.Where(r =>
                    (q.Length == 0 || r.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase))
                    && (series.Length == 0 || r.Series == series)
                    && (state.Length == 0 || StateKey(r) == state)
                    && (provider.Length == 0 || string.Equals(r.Provider, provider, StringComparison.OrdinalIgnoreCase))
                    && (model.Length == 0 || string.Equals(r.Model, model, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            Sort(shown);
            _rows.Clear();
            _rows.AddRange(shown);
            _lblCount.Text = string.Format(Localization.T("{0} / {1} 个会话"), _rows.Count, rows.Count);

            long sig = 17;
            foreach (var row in _rows) sig = sig * 31 + row.Signature;
            bool same = _shown.Count == _rows.Count;
            if (same)
            {
                for (int i = 0; i < _rows.Count; i++)
                    if (_shown[i].Id != _rows[i].Id || _shown[i].Sig != _rows[i].Signature) { same = false; break; }
            }
            if (same) return;
            _shown.Clear();
            foreach (var row in _rows) _shown.Add((row.Id, row.Signature));
            _table.DataSource = null;
            _table.DataSource = _rows;
        }

        private void FillModelsAsync()
        {
            _filling = true;
            var targets = new List<(string Id, string Workspace, string Kind)>();
            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null || _modelCache.ContainsKey(session.Id) || _modelMiss.Contains(session.Id)) continue;
                if (session.View != null && !string.IsNullOrWhiteSpace(session.View.Model)) continue;
                targets.Add((session.Id, session.Workspace ?? "", session.Id));
            }
            foreach (var loop in Loops?.Invoke() ?? [])
            {
                string id = "loop:" + loop.SessionId;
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
                if (OpenLoop.Service.Models.OpenCodeHub.IsModel(model)) return "opencode";
                return settings?.ProviderFor(model)?.Name ?? "";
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
            Color? back = StateKey(row) switch
            {
                "run" => BackRunning,
                "sleep" => BackSleeping,
                "wait" => BackWaiting,
                "fail" => BackFailed,
                "done" => BackDone,
                _ => null
            };
            return back == null ? null : new AntdUI.Table.CellStyleInfo { BackColor = back };
        }

        private static AntdUI.CellBadge Badge(Row row)
        {
            if (row == null) return new AntdUI.CellBadge(AntdUI.TState.Default);
            if (row.Sleeping) return new AntdUI.CellBadge(AntdUI.TState.Warn, Localization.T("睡眠"));
            if (row.Waiting > 0)
                return new AntdUI.CellBadge(AntdUI.TState.Warn,
                    row.State == SessionState.Running
                        ? string.Format(Localization.T("运行中 · 后台 {0}"), row.Waiting)
                        : string.Format(Localization.T("等待 {0}"), row.Waiting));
            return row.State switch
            {
                SessionState.Running => new AntdUI.CellBadge(AntdUI.TState.Processing),
                SessionState.Interrupted => new AntdUI.CellBadge(AntdUI.TState.Error),
                SessionState.Done => new AntdUI.CellBadge(AntdUI.TState.Success),
                SessionState.Waiting => new AntdUI.CellBadge(AntdUI.TState.Warn, Localization.T("等待回调")),
                _ => new AntdUI.CellBadge(AntdUI.TState.Default)
            };
        }

        private static AntdUI.CellButton TitleCell(Row row)
        {
            bool loop = row?.Series == "loop";
            return new AntdUI.CellButton("title", row?.Title ?? "")
            {
                IconSvg = UiIcons.Of(loop ? UiIcons.Loop : UiIcons.List, loop ? UiStyle.Loop : UiStyle.Muted),
                IconGap = 6,
                Fore = loop ? UiStyle.Loop : UiStyle.Text,
                Type = AntdUI.TTypeMini.Default,
                Ghost = true,
                BorderWidth = 0,
                Radius = 8
            };
        }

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
                case "open": OpenWorkspace(row.Workspace); break;
                case "stop": StopRow(row); break;
                case "go": OpenRow(row); break;
            }
        }

        private void OnCellClick(object sender, AntdUI.TableClickEventArgs e)
        {
            if (e?.Record is not Row row || e.Button != MouseButtons.Left) return;
            if (e.Column is AntdUI.ColumnCheck) return;
            if (e.Column is { Key: "Actions" }) return;
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return;
            OpenRow(row);
        }

        private void OpenRow(Row row)
        {
            switch (row.Owner)
            {
                case Session session: OpenRequested?.Invoke(session); break;
                case LoopRef loop: LoopRequested?.Invoke(loop.Workspace, loop.SessionId); break;
            }
        }

        private void StopRow(Row row)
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
            public string Series { get; set; } = "worker";
            public SessionState State { get; set; } = SessionState.Idle;
            public bool Sleeping;
            public int Waiting;
            public bool Failed;
            public int Steps { get; set; }
            public DateTime LastActiveAt;
            public bool Selected { get; set; }
            public Session Live;
            public LoopView LiveLoopView;

            public string ActiveText => LastActiveAt.ToString("MM-dd HH:mm");
            public string StepsText => Steps <= 0 ? "—" : Steps.ToString();
            // Provider / Model 必须是属性：AntdUI 取列值走 TypeDescriptor，字段读不到（会渲染成空白）
            public string Model { get; set; } = "";
            public string Provider { get; set; } = "";
            /// <summary>搜索只匹配表里看得见的文字（标题、服务商、模型、状态、步数、活动时间）。</summary>
            public string SearchText => string.Join(" ", Title, Provider, Model, StateText, StepsText, ActiveText);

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
                    hash = hash * 31 + Steps;
                    hash = hash * 31 + LastActiveAt.Ticks;
                    hash = hash * 31 + Title.GetHashCode();
                    hash = hash * 31 + Model.GetHashCode();
                    hash = hash * 31 + Provider.GetHashCode();
                    return hash;
                }
            }
        }
    }
}
