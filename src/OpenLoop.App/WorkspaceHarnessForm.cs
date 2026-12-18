using OpenLoop.Core.Store;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// 工作区 Harness 配置窗体：管本工作区激活集里的技能 / 规则 / 限制 / 护栏四类对象。
    /// 与「设置」页同一个套路（表格列、按类一页、底部按钮），但只管一个工作区；
    /// 所有读写都走 I 的 /api/loop/objects——账本只由 I 写，界面不碰文件。
    /// </summary>
    internal sealed partial class WorkspaceHarnessForm : Form
    {
        /// <summary>WS_EX_COMPOSITED：整窗离屏合成后再显示，消除 showing 白块（无 ChatFlow/WebView2，无兼容副作用；非反射 AOT 安全）。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED
                return cp;
            }
        }

        /// <summary>表格一行（Table 按属性名取值；On 由 Render 画成徽标）。</summary>
        internal sealed record ObjectRow(HarnessItem Item)
        {
            public bool On => Item.Active;
            public string Name => Item.Name;
            public string Params => Item.ParamsText;
            public string Note => string.IsNullOrWhiteSpace(Item.Text) ? Item.Problem : Item.Text;
        }

        private readonly string _workspace;
        private readonly Dictionary<string, List<ObjectRow>> _rows = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<ObjectRow>> _view = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Input> _search = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Select> _statusFilter = new(StringComparer.Ordinal);
        // 每页各记一份排序状态：只给「状态」「对象」两列，SortMode=NONE 时回到清单原顺序
        private readonly Dictionary<string, (AntdUI.Column Column, bool Desc)> _sort = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Table> _tables = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _resetButtons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _toggleButtons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _paramButtons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _defaultButtons = new(StringComparer.Ordinal);
        // 每页各记一份悬浮行：共用一个字段时，切换页签后不动鼠标右键会拿到上一页的旧下标
        private readonly Dictionary<string, int> _hoverRow = new(StringComparer.Ordinal);
        private CancellationTokenSource _cts;
        private bool _busy;
        private bool _filling;
        private LoopApiClient _client;

        public WorkspaceHarnessForm(string workspace)
        {
            _workspace = workspace ?? "";
            InitializeComponent();
            Icon = UiIcons.App;
            Disposed += (_, _) => _client?.Dispose();
            BuildPages();
            _tabs.SelectedIndexChanged += OnTabChanged;
            _tabs.MouseUp += OnTabHeaderMouseUp;
            SelectKind(HarnessObjects.Skill);
            _ = ReloadAllAsync();
        }

        /// <summary>当前停在哪个页（技能 / 规则 / 限制 / 护栏 / 挂钩 / MCP），「让Agent辅助我配置」按它给上下文。</summary>
        public string CurrentPage => PageName(PageKind(_tabs.SelectedIndex));

        private static string PageName(string kind) => kind switch
        {
            HarnessObjects.Skill => Localization.T("TabSkills"),
            HarnessObjects.Rule => Localization.T("HarnessTabRules"),
            HarnessObjects.Limit => Localization.T("HarnessTabLimits"),
            HarnessObjects.Guard => Localization.T("HarnessTabGuards"),
            HarnessObjects.Hook => Localization.T("HarnessTabHooks"),
            HarnessObjects.Mcp => Localization.T("HarnessTabMcp"),
            _ => kind
        };

        /// <summary>用户点了「让Agent辅助我配置」：关窗体，把当前页交给 Loop 会话。</summary>
        public string AiConfigPage { get; private set; }

        /// <summary>宿主入口传入的「让Agent辅助我配置」回调（非模态下由 FormClosed 统一触发）。</summary>
        private Action<string> AiConfigCallback;

        /// <summary>有一个对象被改过：外层据此刷新账本摘要。</summary>
        public bool Changed { get; private set; }

        /// <summary>每个工作区只开一个配置窗体（key = 归一化工作区路径），开过就激活已有实例，不重复开。</summary>
        private static readonly Dictionary<string, WorkspaceHarnessForm> Instances = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>宿主入口：打开配置窗体并停在指定类别（别人的调用点用 kind 常量）。非模态、每工作区单例。</summary>
        internal static void Open(Form owner, string workspace, string kind, Action<string> aiConfig, Action onClosed = null)
        {
            if (!Directory.Exists(workspace))
            {
                AppNotify.error(owner, Localization.T("PickWorkspace"),
                    Localization.T("WorkspaceMissing") + workspace, AntdUI.TAlignFrom.TR, null, 4);
                return;
            }

            if (Instances.TryGetValue(Paths.Normalize(workspace), out var existing) && !existing.IsDisposed)
            {
                existing.SelectKind(kind);
                WindowFocus.ShowOrActivate(existing, owner);
                return;
            }

            var form = new WorkspaceHarnessForm(workspace);
            Instances[Paths.Normalize(workspace)] = form;
            form.AiConfigCallback = aiConfig;
            form.FormClosed += (_, _) =>
            {
                Instances.Remove(Paths.Normalize(workspace));
                if (!string.IsNullOrWhiteSpace(form.AiConfigPage)) aiConfig?.Invoke(form.AiConfigPage);
                try { onClosed?.Invoke(); } catch { /* 调用方自己的刷新逻辑异常不影响关窗 */ }
                form.Dispose();
            };
            form.SelectKind(kind);
            form.Show(owner);
        }

        private LoopApiClient Loop => _client ??= new LoopApiClient();

        private static string KindOfPage(int index) => index switch
        {
            1 => HarnessObjects.Rule,
            2 => HarnessObjects.Limit,
            3 => HarnessObjects.Guard,
            4 => HarnessObjects.Hook,
            5 => HarnessObjects.Mcp,
            _ => HarnessObjects.Skill
        };

        private static string PageKind(int index) => KindOfPage(index);

        private void SelectKind(string kind)
        {
            int index = Array.IndexOf(HarnessObjects.Kinds, kind ?? "");
            _filling = true;
            try { _tabs.SelectedIndex = index < 0 ? 0 : index; }
            finally { _filling = false; }
            ApplyPage(PageKind(_tabs.SelectedIndex));
        }

        private void OnTabChanged(object sender, AntdUI.IntEventArgs e)
        {
            string kind = PageKind(e?.Value ?? 0);
            ApplyPage(kind);
            // 刚被选中的页签这时才有真实尺寸：重排一次列宽，别让它在 1x1 时算出的宽度留着
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                FitColumns(kind);
                Rebind(kind);
            }));
        }

        private void ApplyPage(string kind)
        {
            if (_filling) return;
            _lblPath.Text = HarnessObjects.KindPath(_workspace, kind);
            _lblStatus.Text = string.Format(Localization.T("HarnessKindCount"),
                _rows.TryGetValue(kind, out var rows) ? rows.Count(row => row.On) : 0,
                _rows.TryGetValue(kind, out var all) ? all.Count : 0);
        }

        // ---- 页面搭建：六个页一个模子（path + 表格 + 一排按钮），省得写六份 Designer ----

        private void BuildPages()
        {
            foreach (var pair in new (AntdUI.TabPage Page, string Kind)[]
                     {
                         (_pageSkills, HarnessObjects.Skill),
                         (_pageRules, HarnessObjects.Rule),
                         (_pageLimits, HarnessObjects.Limit),
                         (_pageGuards, HarnessObjects.Guard),
                         (_pageHooks, HarnessObjects.Hook),
                         (_pageMcp, HarnessObjects.Mcp)
                     })
            {
                BuildPage(pair.Page, pair.Kind);
            }
        }

        private void BuildPage(AntdUI.TabPage page, string kind)
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(0, 10, 0, 0),
                Margin = new Padding(0)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Dip(38)));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Dip(40)));

            // 搜索 + 状态筛选：只影响这一页显示的条目，_rows 仍留全量供计数与操作定位
            var filters = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };

            var search = new AntdUI.Input
            {
                Width = Dip(260),
                Height = Dip(30),
                Radius = Dip(8),
                BorderWidth = 1,
                PrefixSvg = UiIcons.Of(UiIcons.Search, UiStyle.Muted),
                PlaceholderText = Localization.T("搜索名称 / 参数 / 说明"),
                Font = new Font("Microsoft YaHei UI", 8F),
                Margin = new Padding(0, Dip(2), Dip(8), Dip(2))
            };
            search.TextChanged += (_, _) => Rebind(kind);

            var status = new AntdUI.Select
            {
                Width = Dip(116),
                Height = Dip(30),
                Radius = Dip(8),
                ListAutoWidth = true,
                Font = new Font("Microsoft YaHei UI", 8F),
                Margin = new Padding(0, Dip(2), 0, Dip(2))
            };
            status.Items.Add(new AntdUI.SelectItem(Localization.T("全部状态")) { Tag = "" });
            status.Items.Add(new AntdUI.SelectItem(Localization.T("Enabled")) { Tag = "on" });
            status.Items.Add(new AntdUI.SelectItem(Localization.T("Disabled")) { Tag = "off" });
            status.SelectedIndex = 0;
            status.SelectedValueChanged += (_, _) => Rebind(kind);

            filters.Controls.Add(search);
            filters.Controls.Add(status);
            _search[kind] = search;
            _statusFilter[kind] = status;

            var table = new AntdUI.Table
            {
                Dock = DockStyle.Fill,
                Bordered = false,
                VisibleHeader = true,
                // RowHeight 是物理像素：8pt 文字量出来 14 DIP 高，18 DIP 只剩上下各 2 DIP 的呼吸
                // （原来 40 DIP 上下各留 13 DIP，就是用户看到的「行高太高、大量留白」）
                RowHeight = Dip(18),
                MultipleRows = true,
                EmptyText = Localization.T("HarnessObjectsEmpty"),
                Margin = new Padding(0, 0, 0, 4),
                // 与思考区同一字号（ChatFont 9pt - 1），表格里不需要更大的字
                Font = new Font("Microsoft YaHei UI", 8F),
                // 列宽跟内容、表宽跟窗体：Fill 按各列内容宽度等比撑满表格，内容总宽超过表宽时才出横向滚动条
                AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill
            };
            table.Columns.Add(new AntdUI.Column("On", Localization.T("Status")) { MinWidth = "56", MaxWidth = "90" });
            table.Columns.Add(new AntdUI.Column("Name", Localization.T("HarnessColName")) { MinWidth = "110", MaxWidth = "220" });
            // Ellipsis：内容超宽就省略号截断。行高按单行固定，折行的另一半靠它兜住；
            // MaxWidth 同时封顶 Fill 量出来的内容宽（只给 Ellipsis 不封顶，长参数能把单列撑到上千像素）
            table.Columns.Add(new AntdUI.Column("Params", Localization.T("HarnessColParams")) { Ellipsis = true, MinWidth = "160", MaxWidth = "560" });
            table.Columns.Add(new AntdUI.Column("Note", Localization.T("ColDescription")) { Ellipsis = true, MaxWidth = "380" });
            table.Columns[0].Render = (_, data, _) => Badge(data as ObjectRow);
            // 表头点击排序：AntdUI 只切 SortMode/画箭头，行顺序由 Filtered 按 _sort 排
            table.Columns[0].SetSortOrder(true);
            table.Columns[1].SetSortOrder(true);
            // 挂钩 / MCP 的参数在它们的安装清单里，这一页没有可调参数，参数列空着只会占地方
            if (HarnessObjects.IsInstalled(kind)) table.Columns[2].Visible = false;
            table.DataSource = _rows[kind] = [];
            table.SortModeChanged += (_, e) => OnSortModeChanged(kind, e);
            table.SelectIndexChanged += (_, _) => UpdateButtons(kind);
            table.CellHover += (_, e) => _hoverRow[kind] = (e?.RowIndex ?? 0) - 1;
            table.MouseUp += (_, e) => ShowRowMenu(kind, e);
            _tables[kind] = table;

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };

            var toggle = MakeButton(Localization.T("SkillToggle"), UiIcons.Edit, 112);
            toggle.Click += (_, _) => _ = ToggleAsync(kind);
            var parameters = MakeButton(Localization.T("HarnessEditParams"), UiIcons.Settings, 96);
            parameters.Click += (_, _) => _ = EditParamsAsync(kind, Selected(kind));
            var defaults = MakeButton(Localization.T("HarnessResetDefault"), UiIcons.Undo, 112);
            defaults.Click += (_, _) => _ = ResetOneAsync(kind, Selected(kind));
            var reset = MakeButton(Localization.T("HarnessResetKind"), UiIcons.Refresh, 128);
            reset.Click += (_, _) => _ = ResetKindAsync(kind);

            actions.Controls.Add(toggle);
            actions.Controls.Add(parameters);
            actions.Controls.Add(defaults);
            actions.Controls.Add(reset);

            _toggleButtons[kind] = toggle;
            _paramButtons[kind] = parameters;
            _defaultButtons[kind] = defaults;
            _resetButtons[kind] = reset;

            layout.Controls.Add(filters, 0, 0);
            layout.Controls.Add(table, 0, 1);
            layout.Controls.Add(actions, 0, 2);
            page.Controls.Add(layout);
        }

        /// <summary>96-DPI 设计值 → 本屏物理像素（运行期 new 的控件不参与设计器自动缩放）。</summary>
        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private AntdUI.Button MakeButton(string text, string icon, int width)
        {
            // AntdUI.Button 放进 FlowLayoutPanel 也要显式给尺寸，否则会算成 0；尺寸必须是物理像素，
            // 否则 250% 下按钮只有一半大、字号却按设计器缩放过，文字就被裁掉、行高也压住下一行
            var button = new AntdUI.Button
            {
                Text = text,
                Radius = Dip(8),
                Size = new Size(Dip(width), Dip(28)),
                Font = new Font("Microsoft YaHei UI", 8F),
                IconSvg = UiIcons.Of(icon, UiStyle.Text),
                Margin = new Padding(0, Dip(4), Dip(8), Dip(4))
            };
            return button;
        }

        private static AntdUI.CellBadge Badge(ObjectRow row)
            => row?.On == true
                ? new AntdUI.CellBadge(AntdUI.TState.Success, Localization.T("Enabled"))
                : new AntdUI.CellBadge(AntdUI.TState.Default, Localization.T("Disabled"));

        // ---- 数据 ----

        private async Task ReloadAllAsync()
        {
            foreach (string kind in HarnessObjects.Kinds) await ReloadKindAsync(kind);
            ApplyPage(PageKind(_tabs.SelectedIndex));
        }

        private async Task ReloadKindAsync(string kind)
        {
            try
            {
                var items = await Loop.ListObjectsAsync(_workspace, kind);
                if (IsDisposed) return;
                var rows = _rows[kind];
                rows.Clear();
                foreach (var item in items) rows.Add(new ObjectRow(item));
                Rebind(kind);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                _lblStatus.Text = Localization.T("HarnessReadFailed") + ex.Message;
                AppLog.Warn($"读 Harness 对象失败（{kind}）：" + ex.Message);
            }
        }

        private void Rebind(string kind)
        {
            if (!_tables.TryGetValue(kind, out var table)) return;
            var view = Filtered(kind);
            _view[kind] = view;
            _hoverRow[kind] = -1;   // 行集合变了，旧悬浮下标可能指到别的条目
            table.EmptyText = view.Count == 0 && _rows[kind].Count > 0
                ? Localization.T("HarnessObjectsFilteredEmpty")
                : Localization.T("HarnessObjectsEmpty");
            FitColumns(kind);
            table.DataSource = null;
            table.DataSource = view;
            UpdateButtons(kind);
        }

        /// <summary>按本页搜索框与状态下拉框过滤条目，再按表头排序；索引与表格行一一对应。</summary>
        private List<ObjectRow> Filtered(string kind)
        {
            IEnumerable<ObjectRow> rows = _rows.TryGetValue(kind, out var all) ? all : [];
            if (_statusFilter.TryGetValue(kind, out var status))
            {
                string value = status.SelectedValue as string ?? "";
                if (value == "on") rows = rows.Where(row => row.On);
                else if (value == "off") rows = rows.Where(row => !row.On);
            }
            if (_search.TryGetValue(kind, out var search))
            {
                string query = search.Text?.Trim() ?? "";
                if (query.Length > 0) rows = rows.Where(row => Matches(row, query));
            }

            var list = rows.ToList();
            if (list.Count > 1 && _sort.TryGetValue(kind, out var sort))
            {
                Comparison<ObjectRow> cmp = sort.Column.Key switch
                {
                    // 停用在前、启用在后（升序）；同状态内按对象名，顺序才稳定
                    "On" => (a, b) => a.On != b.On
                        ? a.On.CompareTo(b.On)
                        : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                    "Name" => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                    _ => null
                };
                if (cmp != null) list.Sort((a, b) => sort.Desc ? cmp(b, a) : cmp(a, b));
            }
            return list;
        }

        private bool OnSortModeChanged(string kind, AntdUI.TableSortModeEventArgs e)
        {
            if (e.SortMode == AntdUI.SortMode.NONE) _sort.Remove(kind);
            else _sort[kind] = (e.Column, e.SortMode == AntdUI.SortMode.DESC);
            Rebind(kind);
            return true;
        }

        private static bool Matches(ObjectRow row, string query)
            => (row.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
               || (row.Params ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
               || (row.Note ?? "").Contains(query, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 列宽按内容给：前三列取「表头 + 各单元格」的最大文字宽度加内边距（不折行所以要装得下整行），
        /// 说明列吃掉剩余宽度，总宽严格等于可见宽度——不然会有留白或横向滚动条。
        ///
        /// 两个必须记住的坑：
        /// 1) Column.Width 是 DIP（框架内部再乘 Dpi），MeasureText 给的是物理像素，要先除回去；
        ///    而且它是普通属性，改它不会触发重排，必须在绑 DataSource 之前设好。
        /// 2) 没被选中的页签里，表格尺寸还是 1x1，拿 table.ClientSize 会算成 0（上一版就因此
        ///    让规则/限制/护栏三页全部落到最小值、只占 58% 宽度）。可见宽度一律取所在页签的宽度。
        /// </summary>
        private void FitColumns(string kind)
        {
            if (!_tables.TryGetValue(kind, out var table) || table.Columns.Count < 4) return;
            var font = table.Font;
            float scale = DeviceDpi / 96f;

            int Need(params string[] texts)
            {
                int width = 0;
                foreach (string text in texts)
                    if (!string.IsNullOrEmpty(text))
                        width = Math.Max(width, TextRenderer.MeasureText(text, font).Width);
                return (int)Math.Ceiling(width / scale) + 24;
            }

            // 可见宽度：优先用表格自己的（已排过版时最准），否则退回所在页签的内宽
            int available = (int)((table.ClientSize.Width > Dip(80)
                    ? table.ClientSize.Width
                    : PageWidth(table)) / scale);
            if (available < 240) return;   // 还没布局：等下一次 Rebind

            var rows = _rows[kind];
            bool hasParams = table.Columns[2].Visible;
            // 前三列按内容，但给个下限免得表头挤成两行；说明列最后吃掉剩余
            int on = Math.Clamp(Need(Localization.T("Status")), 64, 140);
            int name = Math.Clamp(rows.Select(r => Need(r.Name, Localization.T("HarnessColName")))
                .DefaultIfEmpty(80).Max(), 80, 320);
            int parameters = !hasParams
                ? 0
                : Math.Clamp(rows.Select(r => Need(r.Params, Localization.T("HarnessColParams")))
                    .DefaultIfEmpty(80).Max(), 80, 400);

            const int minNote = 120;
            int slack = available - on - name - parameters - minNote;
            if (slack < 0)
            {
                // 窗口太窄：先压参数列，再压对象名列，说明列保住下限
                parameters = Math.Max(80, parameters + slack);
                slack = available - on - name - parameters - minNote;
                if (slack < 0) name = Math.Max(80, name + slack);
            }
            int note = Math.Max(minNote, available - on - name - parameters);

            table.Columns[0].Width = on.ToString();
            table.Columns[1].Width = name.ToString();
            table.Columns[2].Width = parameters.ToString();
            table.Columns[3].Width = note.ToString();
        }

        /// <summary>表格所在页签的内宽（页签没选中时表格自己还是 1x1，只能问容器）。</summary>
        private int PageWidth(AntdUI.Table table)
        {
            for (Control parent = table.Parent; parent != null; parent = parent.Parent)
                if (parent is AntdUI.TabPage page && page.Width > Dip(80))
                    return page.Width;
            return _tabs.Width;
        }

        private List<ObjectRow> Selected(string kind)
        {
            var shown = _view.TryGetValue(kind, out var view) ? view : _rows[kind];
            return (_tables[kind].SelectedIndexs ?? [])
                .Where(index => index >= 1 && index <= shown.Count)
                .Select(index => shown[index - 1])
                .Distinct()
                .ToList();
        }

        private void UpdateButtons(string kind)
        {
            var rows = Selected(kind);
            bool any = rows.Count > 0;
            // 挂钩 / MCP 的清单在全局安装目录，界面只能决定本工作区启不启用
            bool installed = HarnessObjects.IsInstalled(kind);
            _toggleButtons[kind].Text = !any ? Localization.T("SkillToggle")
                : rows.Any(row => row.On) ? Localization.T("SkillDisable")
                : Localization.T("SkillEnable");
            _paramButtons[kind].Enabled = any && !_busy && !installed;
            _defaultButtons[kind].Enabled = any && !_busy && !installed;
            _toggleButtons[kind].Enabled = any && !_busy;
            _resetButtons[kind].Enabled = !_busy && kind != HarnessObjects.Skill && !installed;
            _tables[kind].Enabled = true;
        }

        /// <summary>行右键菜单：启用/停用、改参数、恢复默认值、复制对象名/参数值。AntdUI 的 Table 没有右键事件，用悬浮行定位。</summary>
        private void ShowRowMenu(string kind, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var shown = _view.TryGetValue(kind, out var view) ? view : _rows[kind];
            int hover = _hoverRow.TryGetValue(kind, out int index) ? index : -1;
            if (hover < 0 || hover >= shown.Count) return;
            var row = shown[hover];

            var items = new List<AntdUI.IContextMenuStripItem>
            {
                new AntdUI.ContextMenuStripItem(Localization.T(row.On ? "SkillDisable" : "SkillEnable"))
                    { ID = "toggle", Enabled = !_busy }
            };
            // 挂钩 / MCP 的参数在安装清单里，这两条对它们没有意义
            if (!HarnessObjects.IsInstalled(kind))
            {
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("HarnessEditParams")) { ID = "params" });
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("HarnessResetDefault")) { ID = "default" });
            }
            items.Add(new AntdUI.ContextMenuStripItemDivider());
            items.Add(new AntdUI.ContextMenuStripItem(Localization.T("复制对象名")) { ID = "copyname" });
            if (!string.IsNullOrEmpty(row.Params))
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("复制参数值")) { ID = "copyparams" });

            AntdUI.ContextMenuStrip.open(_tables[kind], item => OnRowMenu(kind, row, item?.ID), items.ToArray());
        }

        private void OnRowMenu(string kind, ObjectRow row, string id)
        {
            switch (id)
            {
                case "toggle":
                    if (!_busy) _ = ApplyAsync(kind, [row], row.On ? "disable" : "enable", null);
                    break;
                case "params":
                    _ = EditParamsAsync(kind, [row]);
                    break;
                case "default":
                    _ = ResetOneAsync(kind, [row]);
                    break;
                case "copyname":
                    CopyToClipboard(row.Name);
                    break;
                case "copyparams":
                    CopyToClipboard(row.Params);
                    break;
            }
        }

        private static void CopyToClipboard(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            try { Clipboard.SetText(text); } catch { }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            foreach (string kind in HarnessObjects.Kinds) UpdateButtons(kind);
            _btnAiConfig.Enabled = !busy;
        }

        // ---- 操作 ----

        /// <summary>一个按钮管两边：选中的里只要有一个启用就全停用，否则全启用（与设置页的技能页同一语义）。</summary>
        private async Task ToggleAsync(string kind)
        {
            var rows = Selected(kind);
            if (rows.Count == 0 || _busy) return;
            bool enable = !rows.Any(row => row.On);
            await ApplyAsync(kind, rows, enable ? "enable" : "disable", null);
        }

        private async Task EditParamsAsync(string kind, IReadOnlyList<ObjectRow> rows)
        {
            if (rows.Count == 0 || _busy) return;
            if (rows.Count > 1)
            {
                _lblStatus.Text = Localization.T("HarnessPickOne");
                return;
            }

            var row = rows[0];
            if (!row.On)
            {
                _lblStatus.Text = Localization.T("HarnessEnableFirst");
                return;
            }
            if (row.Item.Values.Count == 0)
            {
                _lblStatus.Text = Localization.T("HarnessNoParams");
                return;
            }

            var input = new AntdUI.Input
            {
                Text = row.Item.ParamsText,
                Width = 360,
                Height = 34,
                Radius = 8,
                BorderWidth = 1,
                PlaceholderText = Localization.T("HarnessParamsPlaceholder")
            };
            if (AntdUI.Modal.open(this, $"{Localization.T("HarnessEditParams")}：{row.Name}", input) != DialogResult.OK)
                return;

            await ApplyAsync(kind, [row], "params", input.Text?.Trim() ?? "");
        }

        private async Task ResetOneAsync(string kind, IReadOnlyList<ObjectRow> rows)
        {
            if (rows.Count == 0 || _busy) return;
            await ApplyAsync(kind, rows, "default", null);
        }

        private async Task ResetKindAsync(string kind)
        {
            if (_busy || kind == HarnessObjects.Skill || HarnessObjects.IsInstalled(kind)) return;
            if (MessageBox.Show(this,
                    string.Format(Localization.T("HarnessResetKindAsk"), CurrentPage),
                    Localization.T("HarnessResetKind"), MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            _cts?.Dispose();
            var cts = new CancellationTokenSource();
            _cts = cts;
            SetBusy(true);
            try
            {
                string version = await Loop.SetObjectAsync(_workspace, kind, "", "reset", null, cts.Token);
                await ReloadKindAsync(kind);
                if (IsDisposed) return;
                _lblStatus.Text = string.Format(Localization.T("HarnessApplied"), version);
                Changed = true;
            }
            catch (Exception ex)
            {
                if (!IsDisposed) _lblStatus.Text = Localization.T("HarnessApplyFailed") + ex.Message;
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_cts, cts)) _cts = null;
                if (!IsDisposed)
                {
                    SetBusy(false);
                    ApplyPage(kind);
                }
            }
        }

        private async Task ApplyAsync(string kind, IReadOnlyList<ObjectRow> rows, string action, string parameters)
        {
            if (_busy || rows.Count == 0) return;
            _cts?.Dispose();
            var cts = new CancellationTokenSource();
            _cts = cts;
            SetBusy(true);
            string version = "—";
            string error = null;
            try
            {
                foreach (var row in rows)
                    version = await Loop.SetObjectAsync(_workspace, kind, row.Item.Id, action, parameters, cts.Token);
                await ReloadKindAsync(kind);
                Changed = true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_cts, cts)) _cts = null;
                if (!IsDisposed)
                {
                    SetBusy(false);
                    _lblStatus.Text = error != null
                        ? Localization.T("HarnessApplyFailed") + error
                        : string.Format(Localization.T("HarnessApplied"), version);
                    ApplyPage(kind);
                }
            }
        }

        private void OnAiConfig(object sender, EventArgs e)
        {
            // 关窗体把上下文交出去：先记下当前页，FormClosed 里回调外层再起 Loop 会话
            AiConfigPage = CurrentPage;
            Close();
        }

        /// <summary>「改进此页」：进入控件拾取模式（再点一次本按钮 = 改进整个 Harness 配置窗当前页）。</summary>
        private void OnImprovePage(object sender, EventArgs e) => Improve(CurrentPage);

        /// <summary>对某一页起改进会话（Owner 是 MainForm 时才可用）。</summary>
        private void Improve(string pageName)
        {
            if (Owner is not MainForm main) return;
            main.BeginImprovePick(_btnImprove, new ImproveTarget("Harness 配置页", pageName,
                "工作区 Harness 配置窗体",
                $"{nameof(WorkspaceHarnessForm)} → AntdUI.Tabs[{_tabs.SelectedIndex}] 页签（{_workspace}）"));
        }

        /// <summary>页签头右键：改进被点的那一页（与底部「改进此页」同一入口）。</summary>
        private void OnTabHeaderMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var page = _tabs.ContainsTabPage(e.X, e.Y);
            if (page == null) return;   // 页签条空白处不弹
            int index = _tabs.Pages.IndexOf(page);
            if (index < 0) return;

            // 等 AntdUI 自己处理完这次 MouseUp（含选中页签）再弹，免得菜单被它的流程打断
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                _tabs.SelectedIndex = index;
                string pageName = PageName(PageKind(index));
                AntdUI.ContextMenuStrip.open(_tabs, item =>
                {
                    if (item?.ID == "improve") Improve(pageName);
                }, new AntdUI.IContextMenuStripItem[]
                {
                    new AntdUI.ContextMenuStripItem(string.Format(Localization.T("改进此页（{0}）"), pageName))
                        { ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text) }
                });
            }));
        }

        private void OnClose(object sender, EventArgs e) => Close();
    }
}
