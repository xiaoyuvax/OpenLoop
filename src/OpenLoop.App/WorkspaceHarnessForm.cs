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
        private readonly Dictionary<string, AntdUI.Table> _tables = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _resetButtons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _toggleButtons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _paramButtons = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AntdUI.Button> _defaultButtons = new(StringComparer.Ordinal);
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
                RowCount = 2,
                Padding = new Padding(0, 10, 0, 0),
                Margin = new Padding(0)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Dip(40)));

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
            // 挂钩 / MCP 的参数在它们的安装清单里，这一页没有可调参数，参数列空着只会占地方
            if (HarnessObjects.IsInstalled(kind)) table.Columns[2].Visible = false;
            table.DataSource = _rows[kind] = [];
            table.SelectIndexChanged += (_, _) => UpdateButtons(kind);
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
            parameters.Click += (_, _) => _ = EditParamsAsync(kind);
            var defaults = MakeButton(Localization.T("HarnessResetDefault"), UiIcons.Undo, 112);
            defaults.Click += (_, _) => _ = ResetOneAsync(kind);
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

            layout.Controls.Add(table, 0, 0);
            layout.Controls.Add(actions, 0, 1);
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
            var table = _tables[kind];
            FitColumns(kind);
            table.DataSource = null;
            table.DataSource = _rows[kind];
            UpdateButtons(kind);
        }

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
            => (_tables[kind].SelectedIndexs ?? [])
                .Where(index => index >= 1 && index <= _rows[kind].Count)
                .Select(index => _rows[kind][index - 1])
                .Distinct()
                .ToList();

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

        private async Task EditParamsAsync(string kind)
        {
            var rows = Selected(kind);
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

        private async Task ResetOneAsync(string kind)
        {
            var rows = Selected(kind);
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
        private void OnImprovePage(object sender, EventArgs e)
        {
            if (Owner is not MainForm main) return;
            main.BeginImprovePick(sender as Control ?? _btnImprove, new ImproveTarget("Harness 配置页", CurrentPage,
                "工作区 Harness 配置窗体",
                $"{nameof(WorkspaceHarnessForm)} → AntdUI.Tabs[{_tabs.SelectedIndex}] 页签（{_workspace}）"));
        }

        private void OnClose(object sender, EventArgs e) => Close();
    }
}
