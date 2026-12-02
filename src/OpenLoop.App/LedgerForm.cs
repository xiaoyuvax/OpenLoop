using System.Text;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// 问题账本：findings 按源码 / Harness 方案 / 未分诊三栏列出，
    /// 用户勾选后启动处理会话或评测，候选包可采纳后在这里「演进一轮」。
    /// 只是流程设施：所有动作都能由用户手工完成，这里只把它们串起来。
    /// </summary>
    internal sealed partial class LedgerForm : Form
    {
        private string _workspace = "";
        private Func<AppSettings> _settings;
        private ModelPicker _picker;
        private string _model = "";
        private string _effort = "";
        private string _decisionModel = "";
        private Action<string, string, bool> _notify;
        private bool _populated;
        private bool _busy;
        private string _signature;
        private readonly List<FindingEntry> _sourceEntries = new();
        private readonly List<FindingEntry> _harnessEntries = new();
        private readonly List<FindingEntry> _unknownEntries = new();
        private readonly Dictionary<CheckedListBox, int> _anchor = new();
        private bool _bulkCheck;
        // 「隐藏已处理」只影响显示，不改状态；对源码/Harness 两个终态栏生效
        private bool _hideDoneSource;
        private bool _hideDoneHarness;

        /// <summary>页签索引（_tabs 里的加入顺序）：Harness 页的快捷入口按它定位初始页。</summary>
        internal const int TabUnknown = 0;
        internal const int TabSource = 1;
        internal const int TabHarness = 2;

        public LedgerForm()
        {
            InitializeComponent();
        }

        internal void Initialize(string workspace, Func<AppSettings> settings,
            Func<string> model, Func<string> effort, Action<string, string, bool> notify,
            int initialTab = -1)
        {
            _workspace = workspace ?? "";
            _settings = settings;
            _picker = new ModelPicker(_selProvider, _selModel, _freeSwitch, _selEffort, settings);
            _model = model?.Invoke()?.Trim() ?? "";
            _effort = effort?.Invoke() ?? "";
            _notify = notify;
            // 调用方指定了初始页签（Harness 页的「问题分诊 / 源码问题」入口）就先切过去
            if (initialTab >= 0 && initialTab < _tabs.Pages.Count) _tabs.SelectedIndex = initialTab;
            Icon = UiIcons.App;
            _lblTitle.Text = Localization.T("问题账本") + " · " + _workspace;
            _picker.OnlyFree = _settings?.Invoke()?.OnlyFreeModels ?? true;
            _picker.SelectEffort(_effort);
            // 处理会话用的模型（来自当前会话/设置）可能属于某个提供商：先填好提供商列表，再按模型反查选中，
            // 与 SessionView / LoopView / 新建会话同一口径（FillModels 只按当前提供商重填列表，不会反查）
            _picker.FillProviders();
            _picker.SelectProviderFor(_model);
            FillModels();
            // 决策引擎：先读各提供商 /models 声明的输出模态，再按名称疑似与小型提供商逐个探测
            // /systemone（免费/极少请求），发现的合并进 DecisionModels；
            // 下拉候选 = 登记清单 ∩ 可用模型，默认选中用户上次手动选过的（Settings.DecisionModel）
            _ = DecisionEngine.DetectAsync(_settings?.Invoke()).ContinueWith(
                _ => BeginInvoke(new Action(() => { if (!IsDisposed) _decisionModel = _picker.FillDecision(
                    _selDecisionProvider, _selDecisionModel, _decisionFreeSwitch,
                    _settings?.Invoke()?.DecisionModel); })),
                TaskScheduler.FromCurrentSynchronizationContext());
            _decisionFreeSwitch.Checked = _settings?.Invoke()?.OnlyFreeModels ?? true;
            _decisionModel = _picker.FillDecision(_selDecisionProvider, _selDecisionModel, _decisionFreeSwitch,
                _settings?.Invoke()?.DecisionModel);
            Reload();
            _timer.Start();
        }

        /// <summary>处理 findings 用的模型：只作用于本窗口启动的会话，不写回设置。</summary>
        private void FillModels()
        {
            if (IsDisposed) return;
            _picker.FillProviders();
            _model = _picker.FillModels(_model);
            PluginRefill.WhenReady(this, FillModels);
        }

        private void OnProviderChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling) return;
            FillModels();
        }

        private void OnModelChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling) return;
            if (_selModel.SelectedValue is string id && !string.IsNullOrWhiteSpace(id)) _model = id;
        }

        private void OnFreeToggle(object sender, AntdUI.BoolEventArgs e)
        {
            if (_picker.Filling) return;
            FillModels();
        }

        private void OnEffortChanged(object sender, EventArgs e)
        {
            if (_picker.Filling) return;
            _effort = _picker.Effort;
        }

        private void OnDecisionProviderChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling) return;
            _decisionModel = _picker.OnDecisionProviderChangedFill();
        }

        private void OnDecisionModelChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling) return;
            if (_selDecisionModel.SelectedValue is string id && !string.IsNullOrWhiteSpace(id))
            {
                _decisionModel = id;
                // 手动选过的历史作下一次默认
                var settings = _settings?.Invoke();
                if (settings != null && !string.Equals(settings.DecisionModel, id, StringComparison.OrdinalIgnoreCase))
                {
                    settings.DecisionModel = id;
                    settings.Save();
                }
            }
        }

        private void OnDecisionFreeToggle(object sender, AntdUI.BoolEventArgs e)
        {
            if (_picker.Filling) return;
            _decisionModel = _picker.OnDecisionFreeToggleFill();
        }

        private MainForm Host => Owner as MainForm;

        /// <summary>「改进此页」：对当前账本页签起改进 Loop 会话（Owner 是 MainForm 时才可用）。</summary>
        private void OnImprovePage(object sender, EventArgs e)
        {
            if (Host == null) return;
            var page = _tabs.SelectedTab as AntdUI.TabPage;
            string pageName = page?.Text ?? "";
            Host.OpenImproveSession("问题账本页签", pageName, "问题账本窗体",
                $"{nameof(LedgerForm)} → AntdUI.Tabs[{_tabs.Pages.IndexOf(page)}] 页签（{_workspace}）", "");
        }

        private void Reload()
        {
            if (IsDisposed) return;
            string workspace = _workspace;
            if (!Directory.Exists(workspace))
            {
                _lblTitle.Text = Localization.T("问题账本") + " · " + Localization.T("WorkspaceMissing") + workspace;
                _btnTriageStart.Enabled = false;
                return;
            }

            // 删除 = 记为 dropped 并从这里隐去（findings.jsonl 只追加，不物理删行）
            var entries = FindingTriage.Entries(workspace)
                .Where(e => e.Status != FindingTriage.Dropped)
                .OrderByDescending(e => e.Finding.At ?? "", StringComparer.Ordinal)
                .ToList();

            // 定时刷新只重建有变化的部分：每 5 秒重排一次会让勾选/滚动位置在用户手里乱跳
            string signature = string.Join("|", entries.Select(e => e.Finding.Id + ":" + e.Status + ":" + e.Target + ":" + e.Triaged));
            if (_populated && signature == _signature)
            {
                _lblCandidate.Text = CandidateText(workspace);
                SyncTriageButton();
                return;
            }
            _signature = signature;

            // 三栏按「是否正式分诊过」分：落账时自报的 target 只是初判，要过一次分诊才算分类。
            // 已分诊的条目是终态：done 也留在源码/Harness 栏（除非用户删除），不再回未分诊栏。
            var source = entries.Where(e => e.Triaged && IsTarget(e, FindingTriage.Source)).ToList();
            var harness = entries.Where(e => e.Triaged && IsTarget(e, FindingTriage.Harness)).ToList();
            var unknown = entries.Where(e => !e.Triaged).ToList();

            // 「隐藏已处理」：只影响显示（FindVisible 在 Show 里过滤），不改状态、不删记录
            if (_hideDoneSource) source = source.Where(e => !IsDone(e)).ToList();
            if (_hideDoneHarness) harness = harness.Where(e => !IsDone(e)).ToList();

            _sourceEntries.Clear();
            _sourceEntries.AddRange(source);
            _harnessEntries.Clear();
            _harnessEntries.AddRange(harness);
            _unknownEntries.Clear();
            _unknownEntries.AddRange(unknown);

            Show(_lstSource, _sourceEntries, e => e.Status == FindingTriage.Open && e.Finding.Severity == "high");
            Show(_lstHarness, _harnessEntries, e => e.Status == FindingTriage.Open);
            Show(_lstUnknown, _unknownEntries, _ => false);
            _populated = true;

            _tabSource.Text = TabText(Localization.T("源码"), source);
            _tabHarness.Text = TabText(Localization.T("Harness 方案"), harness);
            _tabUnknown.Text = TabText(Localization.T("未分诊"), unknown);
            _lblCandidate.Text = CandidateText(workspace);
            SyncTriageButton();
        }

        /// <summary>没有未分诊条目、或正在分诊时禁用「启动分诊」，避免空点与重复点击。</summary>
        private void SyncTriageButton()
        {
            if (IsDisposed) return;
            _btnTriageStart.Enabled = !_busy && _unknownEntries.Count > 0;
        }

        private static string CandidateText(string workspace)
        {
            string summary = CandidateStore.Summary(workspace);
            return string.IsNullOrEmpty(summary) ? Localization.T("LedgerCandidateNoneHint") : summary;
        }

        /// <summary>有效方向：最后一次分诊改判优先，否则用 finding 落账时自报的 target。</summary>
        private static bool IsTarget(FindingEntry entry, string target)
            => string.Equals(entry.Target ?? "", target, StringComparison.OrdinalIgnoreCase);

        /// <summary>已处理 = 处理会话已回写 done（dropped 在 Reload 里就被滤掉，不算「已处理」）。</summary>
        private static bool IsDone(FindingEntry entry)
            => string.Equals(entry.Status, FindingTriage.Done, StringComparison.OrdinalIgnoreCase);

        private static string Count(string label, List<FindingEntry> entries)
        {
            int open = entries.Count(e => e.Status is null or FindingTriage.Open or FindingTriage.Processing);
            return $"{entries.Count} · {Localization.T("LedgerPendingCount")} {open}";
        }

        /// <summary>
        /// 页签标题带统计（「源码 N · 待处置 M」）：AntdUI.Tabs 的选中态由控件自己按主题绘制，
        /// 不再自绘页签（系统 TabControl 的页签条底色不认主题，深色主题下右侧留一条系统浅灰，F-c20573d9）。
        /// </summary>
        private static string TabText(string label, List<FindingEntry> entries)
            => $"{label} {Count(label, entries)}";

        private void Show(CheckedListBox list, List<FindingEntry> entries, Func<FindingEntry, bool> defaultCheck)
        {
            var keep = Checked(list);
            var (query, type, status, level) = FilterOf(list);
            _anchor.Remove(list);
            _bulkCheck = true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in entries)
                {
                    if (!Matches(entry, query, type, status, level)) continue;
                    int index = list.Items.Add(new FindingItem(entry));
                    list.SetItemChecked(index, _populated ? keep.Contains(entry.Finding.Id) : defaultCheck(entry));
                }
            }
            finally
            {
                list.EndUpdate();
                _bulkCheck = false;
            }
        }

        private static bool Matches(FindingEntry entry, string query, string type, string status, string level)
        {
            var finding = entry.Finding;
            if (type.Length > 0 && !string.Equals(finding.Object ?? "other", type, StringComparison.OrdinalIgnoreCase))
                return false;
            if (status.Length > 0 && !string.Equals(entry.Status ?? FindingTriage.Open, status, StringComparison.OrdinalIgnoreCase))
                return false;
            if (level.Length > 0 && !string.Equals(finding.Severity ?? "info", level, StringComparison.OrdinalIgnoreCase))
                return false;
            if (query.Length == 0) return true;
            string text = string.Join(" ", finding.Id, finding.Summary, finding.Evidence, finding.Suggestion, entry.Note);
            return text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private (string Query, string Type, string Status, string Level) FilterOf(CheckedListBox list)
        {
            var (search, type, status, level) = list == _lstSource
                ? (_txtSearchSource, _cboTypeSource, _cboStatusSource, _cboLevelSource)
                : list == _lstHarness
                    ? (_txtSearchHarness, _cboTypeHarness, _cboStatusHarness, _cboLevelHarness)
                    : (_txtSearchUnknown, _cboTypeUnknown, _cboStatusUnknown, _cboLevelUnknown);
            return (search.Text?.Trim() ?? "", Selected(type), Selected(status), Selected(level));

            static string Selected(AntdUI.Select select) => select.SelectedValue as string ?? "";
        }

        private List<FindingEntry> EntriesOf(CheckedListBox list)
            => list == _lstSource ? _sourceEntries : list == _lstHarness ? _harnessEntries : _unknownEntries;

        private void OnFilterChanged(object sender, EventArgs e)
        {
            if (!_populated || _busy) return;
            if ((sender as Control)?.Tag is not CheckedListBox list) return;
            Show(list, EntriesOf(list), _ => false);
        }

        /// <summary>全选：全部勾上；再点一次全部取消（只作用于当前筛选出来的行）。</summary>
        private void OnSelectAll(object sender, EventArgs e)
        {
            if ((sender as Control)?.Tag is not CheckedListBox list || list.Items.Count == 0) return;
            bool clear = list.CheckedIndices.Count >= list.Items.Count;
            _bulkCheck = true;
            try
            {
                for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, !clear);
            }
            finally
            {
                _bulkCheck = false;
            }
        }

        /// <summary>删除：记为 dropped 并从列表隐去；账本原文保留（findings.jsonl 只追加）。</summary>
        private void OnDelete(object sender, EventArgs e)
        {
            if ((sender as Control)?.Tag is not CheckedListBox list) return;
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要删除的 findings");
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerDeleteConfirm"), ids.Count),
                    Localization.T("LedgerDeleteTitle"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, FindingTriage.Dropped, note: "用户删除", by: "user");
            Log($"已删除 {ids.Count} 条：{string.Join("、", ids)}");
            Reload();
        }

        /// <summary>「隐藏已处理」开关：只影响当前栏的显示，状态与账本不动。</summary>
        private void OnHideDoneChanged(object sender, EventArgs e)
        {
            if (sender is not AntdUI.Checkbox check) return;
            bool harness = ReferenceEquals(check.Tag, _lstHarness);
            if (harness) _hideDoneHarness = check.Checked;
            else if (ReferenceEquals(check.Tag, _lstSource)) _hideDoneSource = check.Checked;
            else return;
            // 显示过滤不进签名：不清掉就会在 Reload 里走「无变化」早退，勾了像没生效（F-9e274bfb）
            _signature = null;
            Log(string.Format(Localization.T("LedgerHideToggled"),
                check.Checked ? Localization.T("已隐藏") : Localization.T("已显示"),
                harness ? "Harness" : Localization.T("源码")));
            Reload();
        }

        /// <summary>
        /// 清理已处理：把本栏所有 done 条目批量删除（记 dropped 并隐去，账本原文保留）。
        /// 会丢掉这些条目在账本里的可见性，必须经用户确认；随「隐藏已处理」打开时一键收纳。
        /// </summary>
        private void OnCleanupDone(object sender, EventArgs e)
        {
            if ((sender as Control)?.Tag is not CheckedListBox list) return;
            bool harness = ReferenceEquals(list, _lstHarness);
            string tab = harness ? "Harness" : Localization.T("源码");
            var entries = (harness ? _harnessEntries : _sourceEntries).Where(IsDone).ToList();
            if (entries.Count == 0)
            {
                Log(string.Format(Localization.T("LedgerNoDone"), tab));
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerCleanupConfirm"), tab, entries.Count),
                    Localization.T("LedgerCleanupDone"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            foreach (var entry in entries)
                FindingTriage.Append(_workspace, entry.Finding.Id, FindingTriage.Dropped,
                    note: "用户清理已处理条目", by: "user");
            Log($"已清理 {entries.Count} 条已处理：{string.Join("、", entries.Select(x => x.Finding.Id))}");
            Reload();
        }

        /// <summary>Shift + 点击：把上一次点过的行到当前行的勾选状态一起改掉（连选）。</summary>
        private void OnItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (_bulkCheck || sender is not CheckedListBox list) return;
            if ((ModifierKeys & Keys.Shift) == 0 || !_anchor.TryGetValue(list, out int anchor))
            {
                _anchor[list] = e.Index;
                return;
            }
            if (anchor < 0 || anchor >= list.Items.Count || anchor == e.Index)
            {
                _anchor[list] = e.Index;
                return;
            }

            bool value = e.NewValue == CheckState.Checked;
            int from = Math.Min(anchor, e.Index);
            int to = Math.Min(Math.Max(anchor, e.Index), list.Items.Count - 1);
            _bulkCheck = true;
            try
            {
                for (int i = from; i <= to; i++)
                    if (i != e.Index) list.SetItemChecked(i, value);
            }
            finally
            {
                _bulkCheck = false;
            }
            _anchor[list] = e.Index;
        }

        private static List<string> Checked(CheckedListBox list)
        {
            var ids = new List<string>();
            foreach (var item in list.CheckedItems)
                if (item is FindingItem finding) ids.Add(finding.Entry.Finding.Id);
            return ids;
        }

        private void OnRefresh(object sender, EventArgs e)
        {
            Reload();
            Log($"已刷新：源码 {_lstSource.Items.Count} · Harness {_lstHarness.Items.Count} · 未分诊 {_lstUnknown.Items.Count}");
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (!_busy) Reload();
        }

        /// <summary>
        /// 本账本的工作区是不是 OpenLoop 自身的源码工作区：是则处理/分诊会话由 Loop 承担
        /// （Loop 才是 OpenLoop 自己的 Worker：源码完全管理权、证据通道、换版走迭代），
        /// 其它工作区仍由该项目的 Worker 会话处理。
        /// </summary>
        private bool IsHostWorkspace => Paths.Same(_workspace, global::OpenLoop.Service.Source.LoopScope.SourceRoot);

        /// <summary>
        /// 源码类：把勾选的 findings 交给一个新会话处理（处理完由 MarkFinding 回写状态）。
        /// OpenLoop 自身工作区起 Loop 会话，其它工作区起该项目的 Worker 会话。
        /// </summary>
        private void OnSourceStart(object sender, EventArgs e)
        {
            var ids = Checked(_lstSource);
            if (ids.Count == 0)
            {
                Log("没有勾选源码类 findings");
                return;
            }
            string model = _model;
            if (model.Length == 0)
            {
                Log("没有配置模型，无法启动处理会话");
                return;
            }
            var host = Host;
            if (host == null)
            {
                Log("无法启动会话：宿主窗体不可用");
                return;
            }

            var entries = FindingTriage.Entries(_workspace)
                .Where(entry => ids.Contains(entry.Finding.Id))
                .OrderBy(entry => entry.Finding.Id, StringComparer.Ordinal)
                .ToList();
            foreach (var entry in entries)
                FindingTriage.Append(_workspace, entry.Finding.Id, FindingTriage.Processing,
                    note: "已启动处理会话", by: "user");

            string title = "处理源码 findings " + DateTime.Now.ToString("HH:mm");
            string prompt = BuildProcessPrompt(entries, loop: IsHostWorkspace);
            // 账本是该工作区项目的内部设施：项目工作区的源码类 findings 由该项目的 Worker 会话处理；
            // OpenLoop 自身的 findings（工作区 = 源码工作树）归 Loop——它才是 OpenLoop 自己的 Worker。
            StartSession(host, title, model, prompt);
            Log($"已启动处理会话：{entries.Count} 条（{string.Join("、", ids)}）；{(IsHostWorkspace ? "Loop" : "Worker")} 会话");
            Reload();
        }

        /// <summary>
        /// 起一个干活会话：本账本工作区是 OpenLoop 自身（源码工作树）时起 Loop 会话，
        /// 否则起该项目的 Worker 会话。模型与强度用本窗口工具栏选定的那份。
        /// </summary>
        private void StartSession(MainForm host, string title, string model, string prompt)
        {
            if (IsHostWorkspace)
                host.OpenLedgerSession(_workspace, title, model, _effort, prompt);
            else
                host.OpenWorkerSession(_workspace, title, model, _effort, prompt);
        }

        private static string BuildProcessPrompt(IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「问题账本」里选择了这些源码类 findings，逐条处理（一条一个对象，不要合并成一次含糊的改动）：");
            sb.AppendLine();
            foreach (var entry in entries)
            {
                sb.Append("- ").Append(entry.Finding.Id).Append(" [")
                  .Append(entry.Finding.Object ?? "code").Append("] ")
                  .AppendLine(entry.Finding.Summary);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                    sb.Append("  证据：").AppendLine(entry.Finding.Evidence);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                    sb.Append("  建议：").AppendLine(entry.Finding.Suggestion);
            }
            sb.AppendLine();
            if (!loop)
            {
                sb.AppendLine("处理前先做「工作区归属核对」：条目虽在源码栏，但若证据/摘要指向 OpenLoop 自身（src/OpenLoop.*、ChatFlow、FCTB、SessionView/LoopView、Puppet、OpenCode、迭代机制等），说明被误落账：");
                sb.AppendLine("  用 ReportHost 原样转呈到 OpenLoop 工作区后 MarkFinding(id, status=\"dropped\", note=\"已转呈到 OpenLoop 工作区\")；");
                sb.AppendLine("  属于其它项目工作区、与本工作区项目无关的：MarkFinding(id, status=\"dropped\", note=\"不属于本工作区项目\")。不再改本工作区代码。");
                sb.AppendLine();
            }
            sb.AppendLine("做法：");
            sb.AppendLine("1. 先读相关源码定位根因，不要只改表象；改动范围只覆盖这些 findings。");
            sb.AppendLine("2. 改完跑与改动相关的最小检查（构建 / 测试），把结果写进回复。");
            sb.AppendLine("3. 每条处理完调用 MarkFinding(id=\"F-xxx\", status=\"done\", note=\"改了什么 + 验证结果\")；");
            sb.AppendLine("   确实不做或不该做的用 status=\"dropped\" 并说明原因。");
            sb.AppendLine("4. 不要提交、不要发布、不要替换二进制；迭代由用户另行发起。");
            if (loop)
            {
                sb.AppendLine("   你是本工作区（OpenLoop 源码工作树）的 Loop：二进制替换、换版一律走迭代流程，你只改源码并跑构建/测试；");
                sb.AppendLine("   本轮不做的部分用 RecordFinding 落账（能分派到 Prompt/Skill/Rule/Limit/Guard 的记 harness，改源码的记 source）。");
            }
            sb.AppendLine("5. 处理不了的保留原状态并说明卡点。");
            sb.AppendLine("6. 需要用户拍板的（是否大改/迁移/删除、部分还是全部、方案取舍、范围扩张）不要自己决定继续推进：");
            sb.AppendLine("   该条保留原状态、不要标 done/dropped，在回复末尾逐条列出 finding id、要拍板的问题、可选方案与影响，");
            sb.AppendLine("   等用户答复后再处理；本轮只把无争议的部分做完。");
            sb.AppendLine("7. 条目多（≥6 条）且能拆成互不依赖的几段时，若本会话工具表里有 CollabStart，就按文件/模块分组并行：");
            sb.AppendLine("   同一文件（或同一函数、同一配置项）的条目必须放同一组；每组一个协作会话，prompt 写清负责的 finding id、");
            sb.AppendLine("   允许改的文件/目录、处理完调 MarkFinding 回写；起完调 CollabMonitor，你自己不再动手，只做协调与最终核对。");
            sb.AppendLine("   没有 CollabStart 工具就按单会话顺序处理，不要假装分组。");
            return sb.ToString();
        }

        /// <summary>
        /// 未分诊：优先走决策引擎（System One 契约直调，不跑 chat 会话），判定结果回写 triage 并留在账本日志；
        /// 决策模型未选/不可用/调用失败时回落该工作区的 Worker 会话逐条分诊。
        /// </summary>
        private async void OnTriageStart(object sender, EventArgs e)
        {
            if (_busy) return;
            var ids = Checked(_lstUnknown);
            // 已处理的条目也能分诊：它们在未分诊栏一直堆着，终态应该落进源码/Harness 栏
            var entries = FindingTriage.Entries(_workspace)
                .Where(entry => entry.Status != FindingTriage.Dropped)
                .Where(entry => !entry.Triaged)
                .Where(entry => ids.Count == 0 || ids.Contains(entry.Finding.Id))
                .OrderBy(entry => entry.Finding.Id, StringComparer.Ordinal)
                .ToList();
            if (entries.Count == 0)
            {
                Log("没有待分诊的 findings（未分诊栏是空的）");
                SyncTriageButton();
                return;
            }
            var host = Host;
            if (host == null)
            {
                Log("无法启动会话：宿主窗体不可用");
                return;
            }

            string decisionModel = DecisionModel;
            string model = decisionModel.Length > 0 ? decisionModel : _model;
            if (model.Length == 0)
            {
                Log("没有配置模型，无法启动分诊会话");
                return;
            }

            // 模型启动有延迟：先把「已启动 + 用哪个模型」写进状态栏，再等结果；同时禁用按钮防重复点击
            Log($"已启动分诊：{entries.Count} 条（{string.Join("、", entries.Select(x => x.Finding.Id))}）；"
                + $"模型 {model}{(decisionModel.Length > 0 ? "（决策引擎）" : "（回落文本模型）")}，模型响应需要时间，请稍候…");
            _busy = true;
            SyncTriageButton();
            try
            {
                if (decisionModel.Length > 0)
                {
                    await TriageViaDecisionEngine(host, entries, decisionModel);
                    return;
                }

                // 回落：文本模型逐条分诊（原路径）
                StartSession(host, "分诊 findings " + DateTime.Now.ToString("HH:mm"),
                    model, BuildTriagePrompt(_workspace, entries, loop: IsHostWorkspace));
                Log($"分诊会话已打开：{entries.Count} 条；模型 {model}（回落文本模型）");
            }
            finally
            {
                _busy = false;
                SyncTriageButton();
            }
        }

        /// <summary>
        /// 决策引擎分诊：逐条打 /v1/systemone（choice: harness / source / unknown），全部判完后
        /// 直接回写 triage（note 带判定与置信度），判定过程留在账本日志；决策模型本身不会调工具。
        /// </summary>
        private async Task TriageViaDecisionEngine(MainForm host, List<FindingEntry> entries, string model)
        {
            var settings = _settings?.Invoke();
            var results = new List<(FindingEntry Entry, string Choice, double? Confidence, string Error)>();
            foreach (var entry in entries)
            {
                string state = string.Join("\n", new[]
                {
                    $"id: {entry.Finding.Id}",
                    $"object: {entry.Finding.Object ?? "other"}",
                    $"severity: {entry.Finding.Severity ?? "info"}",
                    "summary: " + entry.Finding.Summary,
                    string.IsNullOrWhiteSpace(entry.Finding.Evidence) ? null : "evidence: " + entry.Finding.Evidence,
                    string.IsNullOrWhiteSpace(entry.Finding.Suggestion) ? null : "suggestion: " + entry.Finding.Suggestion
                }.Where(line => line != null));

                try
                {
                    var answer = await DecisionEngine.AskAsync(settings, model, state,
                        "这条 finding 该分到哪一类？", CancellationToken.None);
                    results.Add((entry, answer.Choice, answer.Confidence, null));
                }
                catch (Exception ex)
                {
                    results.Add((entry, null, null, ex.Message));
                }
            }

            var ok = results.Where(r => r.Error == null).ToList();
            var failed = results.Where(r => r.Error != null).ToList();
            if (ok.Count == 0)
            {
                // 决策引擎整体不可用：回落文本模型，并说明失败原因
                Log("决策引擎调用全部失败（" + string.Join("；", failed.Select(f => f.Error).Distinct().Take(2)) + "），回落文本模型分诊");
                if (_model.Length > 0)
                    StartSession(host, "分诊 findings " + DateTime.Now.ToString("HH:mm"),
                        _model, BuildTriagePrompt(_workspace, entries, loop: IsHostWorkspace));
                return;
            }

            // 回写方向（决策模型判定即分诊结果：status 留空保持待处置，target 即分诊方向）
            foreach (var r in ok)
            {
                string target = r.Choice.ToLowerInvariant() is "harness" or "source" or "unknown" ? r.Choice.ToLowerInvariant() : "unknown";
                FindingTriage.Append(_workspace, r.Entry.Finding.Id, status: null, target: target,
                    note: $"决策引擎 {model} 判定（confidence={r.Confidence?.ToString("0.00") ?? "—"}）", by: "decision-engine");
            }

            // 判定过程留在账本日志与各条的 note 里（triage.jsonl 永久可查），不再另起会话
            foreach (var r in ok)
                Log($"  {r.Entry.Finding.Id} → {r.Choice}"
                    + (r.Confidence.HasValue ? $"（confidence={r.Confidence:0.00}）" : "")
                    + $"：{r.Entry.Finding.Summary}");
            foreach (var r in failed)
                Log($"  {r.Entry.Finding.Id} → 调用失败：{r.Error}");
            Reload();
            Log($"决策引擎分诊完成（{model}）：{ok.Count} 条已判方向"
                + (failed.Count > 0 ? $"，{failed.Count} 条调用失败（未判）" : ""));
        }

        /// <summary>决策侧当前选中的模型 id；空 = 未选，分诊回落文本模型。</summary>
        private string DecisionModel => _decisionModel ?? "";

        private static string BuildTriagePrompt(string workspace, IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「问题账本」里要求分诊这些 findings（还没正式分类，或只是落账时的自报），逐条判方向，一条一个对象：");
            sb.AppendLine();
            foreach (var entry in entries)
            {
                sb.Append("- ").Append(entry.Finding.Id)
                  .Append(entry.Status == FindingTriage.Done ? "（已处理）" : "")
                  .Append(" [").Append(entry.Finding.Object ?? "other").Append("] ")
                  .AppendLine(entry.Finding.Summary);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                    sb.Append("  证据：").AppendLine(entry.Finding.Evidence);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                    sb.Append("  建议：").AppendLine(entry.Finding.Suggestion);
            }
            sb.AppendLine();
            if (!loop)
            {
                sb.AppendLine("先做「工作区归属核对」：这些条目落在本工作区账本，但问题对象可能属于 OpenLoop 自身或别的项目，逐条先判归属再判方向：");
                sb.AppendLine("- 属于 OpenLoop 自身（evidence/summary 指向 src/OpenLoop.*、ChatFlow/、FastColoredTextBox/、SessionView/LoopView/壳、Puppet、OpenCode、迭代/换版等 OpenLoop 组件与机制）：");
                sb.AppendLine("  用 ReportHost 原样转呈到 OpenLoop 工作区（summary/evidence/suggestion 照抄，target/object/kind/severity 沿用），再 MarkFinding(id, status=\"dropped\", note=\"已转呈到 OpenLoop 工作区\")，不再判方向；");
                sb.AppendLine("  若已确认 OpenLoop 工作区账本存在同一条（读过它的 findings 后），只 MarkFinding(dropped, note=\"OpenLoop 账本已有同条\")，不重复转呈。");
                sb.AppendLine("- 属于其它项目工作区、与本工作区项目无关：MarkFinding(id, status=\"dropped\", note=\"不属于本工作区项目\")，不再判方向。");
                sb.AppendLine("- 属于本工作区项目的：继续下面的方向判定。");
                sb.AppendLine();
            }
            sb.AppendLine("方向的判据：");
            sb.AppendLine("- harness：问题出在本工作区项目的 Prompt / AGENTS.md / 技能 / 规则 / 阈值参数 / 护栏 —— 只改工作区激活集或这些文本就能消除。");
            sb.AppendLine("- source：问题出在" + (loop ? "OpenLoop 自身的源码" : "本工作区项目的源码") + "（缺陷或设计），要改代码。");
            sb.AppendLine("- unknown：现有信息不足以判断；不要硬猜。");
            sb.AppendLine();
            sb.AppendLine("做法：");
            if (loop)
                sb.AppendLine("1. 判定前先读证据：用 ReadEvidence 读 loop/findings.jsonl 与 loop/traces，必要时读源码/配置。");
            else
                sb.AppendLine("1. 判定前先读证据：直接读 " + Path.Combine(workspace, ".openloop", "loop", "findings.jsonl")
                    + "，必要时看本工作区 .openloop/loop/traces 与项目源码/配置。");
            sb.AppendLine("2. 归属核对后属于本工作区的，逐条调用 MarkFinding(id=\"F-xxx\", target=\"harness|source|unknown\", note=\"一句话理由\")；");
            sb.AppendLine("   不要同时给 status（分诊只判方向：待处置的留着，已处理的保持 done）。");
            if (!loop)
                sb.AppendLine("   归属核对后判为「非本工作区」的：不调 target，直接 MarkFinding(id, status=\"dropped\", note=\"转呈 OpenLoop 工作区\"或\"不属于本工作区项目\")；涉及 OpenLoop 自身的先用 ReportHost 转呈。");
            sb.AppendLine("3. 这一轮只判方向：不改代码、不改激活集、不提交、不发布、不替换二进制。");
            sb.AppendLine("4. 最后用一两句话汇报每条判到哪一类及理由。");
            return sb.ToString();
        }

        /// <summary>Harness 类：先生成候选包（Loop 提议），再开两个可见会话各跑一侧评测。</summary>
        private async void OnEvalStart(object sender, EventArgs e)
        {
            if (_busy) return;
            string model = _model;
            if (model.Length == 0)
            {
                Log("没有配置模型，无法启动评测");
                return;
            }
            var host = Host;
            if (host == null)
            {
                Log("无法启动评测：宿主窗体不可用");
                return;
            }

            var ids = Checked(_lstHarness);
            _busy = true;
            _btnEvalStart.Enabled = false;
            try
            {
                using var client = new LoopApiClient(timeout: TimeSpan.FromMinutes(2));
                Log(ids.Count == 0
                    ? "开始生成候选包（未勾选，按全部待处置 Harness findings）…"
                    : $"开始生成候选包（{ids.Count} 条 findings）…");
                var meta = await client.PrepareCandidateAsync(
                    _workspace, model, _effort, ids);
                while (meta != null && meta.Status == "preparing")
                {
                    await Task.Delay(3000);
                    var view = await client.CandidateAsync(_workspace);
                    meta = view?.Meta;
                }

                if (meta == null)
                {
                    Log("候选包生成失败：I 没有返回状态");
                    return;
                }
                if (meta.Status == "failed")
                {
                    Log("候选包生成失败：" + (meta.Error ?? "未知原因"));
                    return;
                }

                Log("候选包已生成" + (string.IsNullOrWhiteSpace(meta.Note) ? "" : "：" + meta.Note)
                    + "；启动两个评测会话（基线 / 候选）…");
                host.OpenLedgerEvalSessions(_workspace, model, _effort);
                Log("已启动评测会话；两侧都返回后这里会显示是否可采纳。");
            }
            catch (Exception ex)
            {
                Log("启动评测失败：" + ex.Message);
            }
            finally
            {
                _busy = false;
                if (!IsDisposed)
                {
                    _btnEvalStart.Enabled = true;
                    Reload();
                }
            }
        }

        /// <summary>候选包两侧都跑完且严格更好时，采纳成新的激活版本。</summary>
        private async void OnAdopt(object sender, EventArgs e)
        {
            var meta = CandidateStore.ReadMeta(_workspace);
            if (meta == null || meta.Status != "ready")
            {
                string summary = CandidateStore.Summary(_workspace);
                Log("没有可采纳的候选包：" + (string.IsNullOrEmpty(summary) ? "先点「启动评测」" : summary));
                return;
            }
            if (MessageBox.Show(this, Localization.T("LedgerAdoptConfirm"), Localization.T("LedgerAdoptTitle"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            try
            {
                using var client = new LoopApiClient(timeout: TimeSpan.FromMinutes(1));
                var version = await client.AdoptCandidateAsync(_workspace);
                Log($"已采纳候选包 → 激活集 v{version}");
                _notify?.Invoke("演进", $"已采纳候选包 v{version}", false);
                Reload();
            }
            catch (Exception ex)
            {
                Log("采纳失败：" + ex.Message);
            }
        }

        private void Log(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            _txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        }

        private sealed class FindingItem
        {
            public FindingItem(FindingEntry entry) => Entry = entry;

            public FindingEntry Entry { get; }

            public override string ToString()
            {
                var finding = Entry.Finding;
                string summary = finding.Summary ?? "";
                if (summary.Length > 90) summary = summary[..90] + "…";
                string status = Entry.Status switch
                {
                    FindingTriage.Open => Localization.T("LedgerStatusOpen"),
                    FindingTriage.Processing => Localization.T("LedgerStatusProcessing"),
                    FindingTriage.Dispatched => Localization.T("LedgerStatusDispatched"),
                    FindingTriage.Triaged => Localization.T("LedgerStatusTriaged"),
                    FindingTriage.Done => Localization.T("LedgerStatusDone"),
                    FindingTriage.Dropped => Localization.T("LedgerStatusDropped"),
                    _ => Entry.Status ?? ""
                };
                string direction = Entry.Triaged ? ""
                    : string.Format(Localization.T("LedgerSelfReported"), Entry.Target ?? FindingTriage.Unknown);
                return $"{finding.Id} · {finding.Severity ?? "info"} · {finding.Object ?? "other"}"
                       + $" · {status}{direction} · {summary}";
            }
        }
    }
}
