using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Assets;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Web;
using Puppet.Core;

namespace OpenLoop.App
{
    /// <summary>
    /// 记忆账本：findings 按源码 / Harness 方案 / 未分诊三栏列出，
    /// 用户勾选后启动处理会话，或由「处理并生成候选集」生成候选版本（评测与采纳在评估报告页）。
    /// 只是流程设施：所有动作都能由用户手工完成，这里只把它们串起来。
    /// </summary>
    internal sealed partial class LedgerForm : Form, IPuppet
    {
        [PuppetIgnore] string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        [PuppetIgnore] Common.Logging.ILog IPuppet.AgentLog => AppLog.Log;

        /// <summary>
        /// 实例名带工作区可读名（<see cref="WorkspaceNames.NameOf"/>，重名会自动上溯父目录）：
        /// 多工作区各开一份账本时不互相遮蔽，agent 用 Puppet(target=shell) registry 一眼能对上。
        /// </summary>
        string IPuppet.AgentInstanceName => InstanceNameOf(_workspace);

        private bool _puppetRegistered;

        /// <summary>
        /// Puppet 测试面（先例：<see cref="MainForm.Test"/>）：账本窗口自己注册成独立实例，
        /// 窗口内的 AntdUI 自绘控件经这里定位与操作；路由到本窗专用的 TestSurface（只在本窗体子树里找）。
        /// </summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public object Test(string verb, string arg1 = "", string arg2 = "")
            => (_test ??= new TestSurface(this, selfOnly: true)).Run(verb, arg1, arg2);

        private TestSurface _test;

        private static string InstanceNameOf(string workspace)
            => "LedgerForm-" + (string.IsNullOrWhiteSpace(workspace) ? "unknown" : WorkspaceNames.NameOf(workspace, null));

        /// <summary>
        /// 显示时注册成独立 Puppet 实例（先例：IterationForm.OnShown）：窗口本身是实例，
        /// CaptureAction 走 WinFormsCapture（Control.DrawToBitmap）画的就是它的客户区（子窗体不在父窗体画布里）。
        /// 只在已显示时注册，避免布局未完成的半成品被 agent 摸到。
        /// </summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_puppetRegistered) return;
            PuppetRegistry.Register(this);
            _puppetRegistered = true;
        }

        private string _workspace = "";
        private Func<AppSettings> _settings;
        private ModelPicker _picker;
        private string _model = "";
        private string _effort = "";
        private string _decisionModel = "";
        private Action<string, string, bool> _notify;
        private bool _populated;
        private bool _busy;
        private CancellationTokenSource _triageCts;
        private CancellationTokenSource _classifyCts;
        private string _signature;
        private readonly List<FindingEntry> _sourceEntries = new();
        private readonly List<FindingEntry> _harnessEntries = new();
        private readonly List<FindingEntry> _securityEntries = new();
        private readonly List<FindingEntry> _unknownEntries = new();
        private readonly List<FindingEntry> _verifyManualEntries = new();
        private readonly List<FindingEntry> _verifyPuppetEntries = new();
        private readonly List<FindingEntry> _memoryEntries = new();

        /// <summary>全部回归核验项（不受「隐藏已核验」收窄）：筛「已核验 / 未通过」时要用它做候选。</summary>
        private readonly List<FindingEntry> _verifyAllEntries = new();
        private readonly Dictionary<AntdUI.Table, int> _anchor = new();
        // 核验两页的空结果提示（列表区盖一层居中说明）；键是各自的结果表
        private readonly Dictionary<AntdUI.Table, Label> _emptyHint = new();
        // 每张结果表当前绑定的行（表头排序、勾选、详情都从这里取）
        private readonly Dictionary<AntdUI.Table, List<LedgerRow>> _rows = new();
        // 每张结果表各记一份表头排序状态（SortMode=NONE 时回到默认的落账时间倒序）
        private readonly Dictionary<AntdUI.Table, (AntdUI.Column Column, bool Desc)> _sort = new();
        // AntdUI.Table 没有行右键事件：靠 CellHover 记下当前悬浮行（0 = 表头）
        private readonly Dictionary<AntdUI.Table, int> _hoverRow = new();

        /// <summary>右键点中的行（详情命令没有勾选时看这一行）；null = 没点到行。</summary>
        private FindingEntry _menuEntry;

        // 「隐藏已处理」只影响显示，不改状态；对源码/Harness 两个终态栏生效
        private bool _hideDoneSource;
        private bool _hideDoneHarness;

        /// <summary>核验两页共用的「隐藏已核验」：已通过/未通过的核验项默认不再列出。</summary>
        private bool _hideVerified = true;
        private int _initialTab = -1;
        private string _runningVersion = "";

        /// <summary>核验两页「分类」下拉里按换版目标版本号筛的选项标题（当前是否可核验）；没设版本号的条目为空。</summary>
        private string _kindGateLabel = "";
        private string _versionSignature = "";
        private string _itemsVersion = "";

        // 筛选前的基数文案（页签标题 / 右侧说明）：Show 过滤后在其后追加「筛出 N」，筛选清空时原样还原
        private string _tabVerifyManualBase = "";
        private string _tabVerifyPuppetBase = "";
        private string _hintVerifyManualBase = "";
        private string _hintVerifyPuppetBase = "";

        /// <summary>页签索引（_tabs 里的加入顺序）：Harness 页的快捷入口按它定位初始页。</summary>
        internal const int TabUnknown = 0;
        internal const int TabSource = 1;
        internal const int TabHarness = 2;
        internal const int TabSecurity = 3;
        internal const int TabVerifyManual = 4;
        internal const int TabVerifyPuppet = 5;
        // 记忆类与其它类型差异大，排在最后
        internal const int TabMemory = 6;

        /// <summary>每个工作区只开一个记忆账本（key = 归一化工作区路径），开过就激活已有实例，不重复开。</summary>
        private static readonly Dictionary<string, LedgerForm> Instances = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>最近一次打开时的关闭回调（覆盖式：重复打开只认最后一次），FormClosed 触发一次后清空。</summary>
        private Action _onClosed;

        /// <summary>打开（或激活）某工作区的记忆账本：非模态、每工作区单例。</summary>
        internal static void Open(Form owner, string workspace, Func<AppSettings> settings,
            Func<string> model, Func<string> effort, Action<string, string, bool> notify,
            int initialTab = -1, Action onClosed = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return;

            if (Instances.TryGetValue(Paths.Normalize(workspace), out var existing) && !existing.IsDisposed)
            {
                existing._onClosed = onClosed;
                if (initialTab > 0) existing.SelectTab(initialTab);
                WindowFocus.ShowOrActivate(existing, owner);
                return;
            }

            var form = new LedgerForm();
            Instances[Paths.Normalize(workspace)] = form;
            form._onClosed = onClosed;
            form.FormClosed += (_, _) =>
            {
                Instances.Remove(Paths.Normalize(workspace));
                var callback = form._onClosed;
                form._onClosed = null;
                try { callback?.Invoke(); } catch { /* 调用方自己的刷新逻辑异常不影响关窗 */ }
                form.Dispose();
            };
            try
            {
                form.Initialize(workspace, settings, model, effort, notify, initialTab);
                form.Show(owner);
            }
            catch
            {
                // 初始化/显示失败就摘掉登记并销毁半成品：留一个打不开的死实例会让这台工作区之后再打开都静默失效（F-0197ba63）
                Instances.Remove(Paths.Normalize(workspace));
                throw;
            }
        }

        /// <summary>切到指定页签（rects 已就绪的实例才可安全调用；新建实例走 Shown 延迟切换）。</summary>
        private void SelectTab(int tab)
        {
            if (tab > 0 && tab < _tabs.Pages.Count) _tabs.SelectedIndex = tab;
        }

        public LedgerForm()
        {
            InitializeComponent();
            UiStyle.CloakOnShow(this);
            // 容器（TableLayoutPanel/FlowLayoutPanel/TabPage）与 AntdUI 控件默认是系统 Control 浅底，不继承父色：
            // 深色主题下打开窗体首帧先露浅色轮廓、随后才被重绘覆盖成深色（打开闪白）。显示前按父色铺一遍。
            UiStyle.InheritDefaultBackColor(this);
            BindEmptyHint(_lstVerifyManual, _pageVerifyManual);
            BindEmptyHint(_lstVerifyPuppet, _pageVerifyPuppet);
        }

        /// <summary>在列表所在的页面上覆一层空结果提示（不改变列表控件本身；列表有行时隐藏）。</summary>
        private void BindEmptyHint(AntdUI.Table list, TableLayoutPanel page)
        {
            var hint = new Label
            {
                Name = list.Name + "EmptyHint",
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = UiStyle.Muted,
                BackColor = Color.Transparent,
                Visible = false
            };
            page.Controls.Add(hint, 0, 1);
            hint.BringToFront();
            _emptyHint[list] = hint;
        }

        internal void Initialize(string workspace, Func<AppSettings> settings,
            Func<string> model, Func<string> effort, Action<string, string, bool> notify,
            int initialTab = -1)
        {
            _workspace = workspace ?? "";
            _settings = settings;
            _picker = new ModelPicker(_selProvider, _selModel, _freeSwitch, _selEffort, settings);
            // 强度下拉只为放下一个字而变窄：提示用「思维强度：高」+ 一句解释，而不是只显示值
            SelectTips.Bind(_tips, Localization.T("思维强度"), Localization.T("EffortHint"), _selEffort);
            _model = model?.Invoke()?.Trim() ?? "";
            _effort = effort?.Invoke() ?? "";
            _notify = notify;
            // 当前运行版本（冻结判据用）：取一次即可，换版会重启整个壳
            _runningVersion = RunningVersion();
            // 调用方指定了初始页签（Harness 页的「问题分诊 / 源码问题 / 回归核验」入口）。
            // 不能在 Show 之前设 SelectedIndex：AntdUI.Tabs 的 rects 数组在布局时才填充，
            // 提前设非 0 页签会触发 style.SelectedIndexChanged 访问 rects[old] 越界、窗口打不开。
            // 推迟到 Shown（rects 已就绪）再切。
            _initialTab = initialTab;
            if (_initialTab > 0) Shown += OnLedgerShown;
            Icon = UiIcons.App;
            _lblTitle.Text = Localization.T("记忆账本") + " · " + _workspace;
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
            // 先把三件控件登记给 ModelPicker，再设 Checked：Checked 变化会立刻走 OnDecisionFreeToggleFill
            // → FillDecisionModels，早先那次回填打在一个还没赋值的下拉上，偶发 NRE 让整个窗口打不开（F-0197ba63）
            _picker.BindDecision(_selDecisionProvider, _selDecisionModel, _decisionFreeSwitch);
            _decisionFreeSwitch.Checked = _settings?.Invoke()?.OnlyFreeModels ?? true;
            _decisionModel = _picker.FillDecision(_selDecisionProvider, _selDecisionModel, _decisionFreeSwitch,
                _settings?.Invoke()?.DecisionModel);
            Reload();
            _timer.Start();
        }

        private void OnLedgerShown(object sender, EventArgs e)
        {
            Shown -= OnLedgerShown;
            if (IsDisposed) return;
            int tab = _initialTab;
            _initialTab = -1;
            if (tab > 0 && tab < _tabs.Pages.Count) _tabs.SelectedIndex = tab;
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
            if (_selModel.SelectedValue is string id && !string.IsNullOrWhiteSpace(id))
            {
                // 手选模型后反查并选中它所属的提供商、按新提供商重填模型列表（F-ae6f2e93）
                _picker.OnUserModelSelected(id);
                _model = id;
            }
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
                    var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch()
                        .SetScalar("DecisionModel", id));
                    if (!result.Ok) AppLog.Warn("保存决策模型失败：" + result.Error);
                }
            }
        }

        private void OnDecisionFreeToggle(object sender, AntdUI.BoolEventArgs e)
        {
            if (_picker.Filling) return;
            _decisionModel = _picker.OnDecisionFreeToggleFill();
        }

        private MainForm Host => Owner as MainForm;

        /// <summary>「改进此页」：进入控件拾取模式（再点一次本按钮 = 改进整个账本窗体）。</summary>
        private void OnImprovePage(object sender, EventArgs e)
        {
            if (Host == null) return;
            var page = _tabs.SelectedTab as AntdUI.TabPage;
            string pageName = page?.Text ?? "";
            Host.BeginImprovePick(sender as Control ?? _btnImprove, new ImproveTarget("记忆账本页签", pageName, "记忆账本窗体",
                $"{nameof(LedgerForm)} → AntdUI.Tabs[{_tabs.Pages.IndexOf(page)}] 页签（{_workspace}）"));
        }

        private void Reload()
        {
            if (IsDisposed) return;
            string workspace = _workspace;
            if (!Directory.Exists(workspace))
            {
                _lblTitle.Text = Localization.T("记忆账本") + " · " + Localization.T("WorkspaceMissing") + workspace;
                _btnTriageStart.Enabled = false;
                return;
            }

            // 删除 = 记为 dropped 并从这里隐去（findings.jsonl 只追加，不物理删行）
            var entries = FindingTriage.Entries(workspace)
                .Where(e => e.Status != FindingTriage.Dropped)
                .OrderByDescending(e => e.Finding.At ?? "", StringComparer.Ordinal)
                .ToList();

            // 定时刷新只重建有变化的部分：每 5 秒重排一次会让勾选/滚动位置在用户手里乱跳
            string signature = string.Join("|", entries.Select(e =>
                e.Finding.Id + ":" + e.Status + ":" + e.Target + ":" + e.Triaged + ":" + e.Verify
                + ":" + e.VerifyKind + ":" + e.VerifyGate + ":" + e.VerifyVersion
                + ":" + (e.Finding.Security ?? "")));
            string versionSignature = string.Join("|", entries
                .Where(e => e.Finding.Regression && !string.IsNullOrWhiteSpace(e.VerifyVersion))
                .OrderBy(e => e.Finding.Id, StringComparer.Ordinal)
                .Select(e => e.Finding.Id + "=" + e.VerifyVersion));
            // 视图签名与运行版本有关（换版后「冻结/可核验」要翻转）：运行版本变了就重算条目文案与下拉选项
            if (_populated && signature == _signature && versionSignature == _versionSignature
                && _runningVersion == _itemsVersion)
            {
                _lblCandidate.Text = CandidateText(workspace);
                SyncTriageButton();
                return;
            }
            _signature = signature;
            _versionSignature = versionSignature;
            _itemsVersion = _runningVersion;
            // 换版目标版本号会变（设置/清除）：下拉选项里的「当前是否可核验」要跟着重算
            var gated = entries
                .Where(e => e.Finding.Regression && !string.IsNullOrWhiteSpace(e.VerifyVersion))
                .OrderBy(e => e.Finding.Id, StringComparer.Ordinal)
                .ToList();
            string gateLabel = "";
            if (gated.Count > 0)
            {
                // 多个版本号时取最紧的那个（最高版本），标题以它为准
                string highest = gated.Select(e => e.VerifyVersion)
                    .OrderByDescending(v => FindingTriage.CleanVersion(v), StringComparer.Ordinal)
                    .First();
                gateLabel = GateVersionStatus(highest, _runningVersion);
            }
            if (gateLabel != _kindGateLabel)
            {
                _kindGateLabel = gateLabel;
                SyncKindGateItems();
            }

            // 三栏按「是否正式分诊过」分：落账时自报的 target 只是初判，要过一次分诊才算分类。
            // 已分诊的条目是终态：done 也留在源码/Harness 栏（除非用户删除），不再回未分诊栏。
            // 回归核验项不是待分诊的问题，只进「人工核验 / Puppet 核验」两栏。
            // 安全审查项单列一栏：不进 harness / source 分诊，处置流程与源码类相同（起处理会话 + MarkFinding 回写）。
            // 三栏只认普通 finding（F-）：V-/S- 一律不参与，与「启动分诊」同一判据（FindingTriage.IsFinding）。
            var findings = entries.Where(FindingTriage.IsFinding).ToList();
            var source = findings.Where(e => e.Triaged && IsTarget(e, FindingTriage.Source)).ToList();
            var harness = findings.Where(e => e.Triaged && IsTarget(e, FindingTriage.Harness)).ToList();
            var unknown = findings.Where(e => !e.Triaged).ToList();
            var security = entries.Where(e => !e.Finding.Regression && FindingTriage.IsSecurityEntry(e)).ToList();
            // 记忆类（M-）：独立一栏，不进未分诊 / 源类 / Harness 栏
            var memory = entries.Where(e => FindingTriage.IsMemory(e.Finding)).ToList();

            // 核验两栏按归属分页；页签/说明的基数用整页条目（不受「隐藏已核验」影响），
            // 与 Show 里「筛出 N / 共 M 条」的分母同一口径（F-69d7e9fa）。
            var verifyAll = entries.Where(e => e.Finding.Regression).ToList();
            var verifyManualAll = verifyAll.Where(e => !IsPuppetVerify(e)).ToList();
            var verifyPuppetAll = verifyAll.Where(IsPuppetVerify).ToList();
            // 「隐藏已核验」只影响默认视图下列表里能看到哪些（_verifyManualEntries/_verifyPuppetEntries 仍按显示收窄）
            var verifyOpen = _hideVerified ? verifyAll.Where(e => !IsVerifyClosed(e)).ToList() : verifyAll;
            var verifyManual = verifyOpen.Where(e => !IsPuppetVerify(e)).ToList();
            var verifyPuppet = verifyOpen.Where(IsPuppetVerify).ToList();

            // 「隐藏已处理」：只影响显示（FindVisible 在 Show 里过滤），不改状态、不删记录
            if (_hideDoneSource) source = source.Where(e => !IsDone(e)).ToList();
            if (_hideDoneHarness) harness = harness.Where(e => !IsDone(e)).ToList();

            _sourceEntries.Clear();
            _sourceEntries.AddRange(source);
            _harnessEntries.Clear();
            _harnessEntries.AddRange(harness);
            _securityEntries.Clear();
            _securityEntries.AddRange(security);
            _unknownEntries.Clear();
            _unknownEntries.AddRange(unknown);
            _verifyManualEntries.Clear();
            _verifyManualEntries.AddRange(verifyManual);
            _verifyPuppetEntries.Clear();
            _verifyPuppetEntries.AddRange(verifyPuppet);
            _verifyAllEntries.Clear();
            _verifyAllEntries.AddRange(verifyAll);
            _memoryEntries.Clear();
            _memoryEntries.AddRange(memory);

            Show(_lstSource, _sourceEntries, e => e.Status == FindingTriage.Open && e.Finding.Severity == "high");
            Show(_lstHarness, _harnessEntries, e => e.Status == FindingTriage.Open);
            Show(_lstSecurity, _securityEntries,
                e => e.Status == FindingTriage.Open
                     && string.Equals(e.Finding.Security?.Trim(), FindingTriage.SecurityHigh,
                         StringComparison.OrdinalIgnoreCase));
            Show(_lstUnknown, _unknownEntries, _ => false);
            Show(_lstMemory, _memoryEntries, _ => false);
            // 核验两页的页签标题 / 说明先定基数，Show 在其后追加「筛出 N/M」；筛清空则保持基数。
            // 基数用整页条目（不受「隐藏已核验」收窄）：与 Show 里「筛出 N / 共 M 条」的 M 同一口径，
            // 否则默认视图「共 92 条」、选了状态下拉变「共 355 条」，分母随筛选跳变（F-69d7e9fa）
            _tabVerifyManualBase = TabText(Localization.T("人工核验"), verifyManualAll);
            _tabVerifyPuppetBase = TabText(Localization.T("Puppet 核验"), verifyPuppetAll);
            _hintVerifyManualBase = string.Format(Localization.T("LedgerVerifyManualHint"), verifyManualAll.Count);
            _hintVerifyPuppetBase = string.Format(Localization.T("LedgerVerifyPuppetHint"), verifyPuppetAll.Count);
            Show(_lstVerifyManual, _verifyAllEntries, _ => false);
            Show(_lstVerifyPuppet, _verifyAllEntries, _ => false);
            _populated = true;

            _tabSource.Text = TabText(Localization.T("源码"), source);
            _tabHarness.Text = TabText(Localization.T("Harness 方案"), harness);
            _tabSecurity.Text = TabText(Localization.T("LedgerSecurityTab"), security);
            _tabUnknown.Text = TabText(Localization.T("未分诊"), unknown);
            _tabMemory.Text = TabText(Localization.T("记忆"), memory);
            _lblCandidate.Text = CandidateText(workspace);
            SyncTriageButton();
        }

        /// <summary>
        /// 没有未分诊条目、或正在分诊时禁用「启动分诊」，避免空点与重复点击。
        /// 分诊进行中（决策模型可能长时间无响应）按钮换成「中止分诊」，点它取消本次分诊。
        /// </summary>
        private void SyncTriageButton()
        {
            if (IsDisposed) return;
            bool running = _triageCts != null;
            _btnTriageStart.Enabled = running || (!_busy && _unknownEntries.Count > 0);
            _btnTriageStart.Text = Localization.T(running ? "中止分诊" : "启动分诊");
            _btnTriageStart.Type = running ? AntdUI.TTypeMini.Error : AntdUI.TTypeMini.Primary;
        }

        /// <summary>当前候选集版本（与「处理并生成候选集」同一判据：活跃基线同 major 线上最新候选，跳过 stale/dropped）。</summary>
        private static string CandidateText(string workspace)
        {
            try
            {
                var baseline = Ledger.Open(workspace).Current;
                var candidates = CandidateStore.List(workspace)
                    .Where(c => c.Status is not (CandidateStore.StatusStale or CandidateStore.StatusDropped))
                    .Where(c => !c.Orphan);
                if (baseline != null) candidates = candidates.Where(c => c.Version.Major == baseline.Version.Major);
                var latest = candidates.OrderByDescending(c => c.Version).FirstOrDefault();
                return latest == null
                    ? Localization.T("LedgerCandidateNoneHint")
                    : string.Format(Localization.T("LedgerCandidateVersion"), latest.Version.Display);
            }
            catch
            {
                return Localization.T("LedgerCandidateNoneHint");
            }
        }

        /// <summary>有效方向：最后一次分诊改判优先，否则用 finding 落账时自报的 target。</summary>
        private static bool IsTarget(FindingEntry entry, string target)
            => string.Equals(entry.Target ?? "", target, StringComparison.OrdinalIgnoreCase);

        /// <summary>已处理 = 处理会话已回写 done（dropped 在 Reload 里就被滤掉，不算「已处理」）。</summary>
        private static bool IsDone(FindingEntry entry)
            => string.Equals(entry.Status, FindingTriage.Done, StringComparison.OrdinalIgnoreCase);

        /// <summary>核验通过（verified）或未通过已收尾（done）：回归核验项不再排队。</summary>
        private static bool IsVerifyClosed(FindingEntry entry)
            => entry.Status is FindingTriage.Verified or FindingTriage.Done;

        private static bool IsPuppetVerify(FindingEntry entry)
            => string.Equals(entry.Verify, FindingTriage.VerifyPuppet, StringComparison.OrdinalIgnoreCase);

        /// <summary>回归核验项的状态筛选值：待处置（open）/ 核验中（processing）/ 已核验（verified）/ 未通过（done+failed）。人工核验是默认归属，不再有「待分类」。</summary>
        private static string VerifyState(FindingEntry entry)
        {
            if (string.Equals(entry.Status, FindingTriage.Processing, StringComparison.OrdinalIgnoreCase))
                return FindingTriage.Processing;
            if (string.Equals(entry.Status, FindingTriage.Verified, StringComparison.OrdinalIgnoreCase))
                return VerifyStatePassed;
            if (string.Equals(entry.Status, FindingTriage.Done, StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.Verify, FindingTriage.VerifyFailed, StringComparison.OrdinalIgnoreCase))
                return VerifyStateFailed;
            // 刚记下、还没开始核验的条目（绝大多数）状态是 open：不给它一个筛选值，
            // 选「核验中」永远是空表，看起来就像状态筛选没生效
            if (entry.Status is null or FindingTriage.Open)
                return FindingTriage.Open;
            return "";
        }

        /// <summary>状态下拉的「已核验 / 未通过」Tag（与通用状态词区分开）。</summary>
        private const string VerifyStatePassed = "verify-passed";
        private const string VerifyStateFailed = "verify-failed";

        /// <summary>换版目标版本号的状态化：写明「大于等于哪个版本才能核验」、当前运行版本下是否可核验。
        /// 设了目标版本号才显示；空 = 没设门槛。</summary>
        internal static string GateVersionStatus(string verifyVersion, string runningVersion)
        {
            if (string.IsNullOrWhiteSpace(verifyVersion)) return "";
            string gate = verifyVersion.Trim();
            string current = string.IsNullOrWhiteSpace(runningVersion)
                ? Localization.T("当前版本未知")
                : string.Format(Localization.T("当前运行版本"), runningVersion);
            if (FindingTriage.FrozenByVersion(gate, runningVersion))
                return string.Format(Localization.T("LedgerGateVersionFrozen"), gate, current);
            return string.Format(Localization.T("LedgerGateVersionOpen"), gate, current);
        }

        /// <summary>当前运行版本（优先 versions/current.json 里 A 的版本，其次 backends 的 A；取一次缓存）。</summary>
        private static string RunningVersion()
            => OpenLoop.Service.Source.SourceSync.RunningVersion();

        /// <summary>
        /// 页签标题带统计（「源码 3/26」= 待处置 / 总数）：页签头一行排七个页签，长文案会把「记忆」挤出可见区。
        /// AntdUI.Tabs 的选中态由控件自己按主题绘制，不再自绘页签（系统 TabControl 的页签条底色不认主题，深色主题下右侧留一条系统浅灰，F-c20573d9）。
        /// </summary>
        private static string TabText(string label, List<FindingEntry> entries)
        {
            int pending = entries.Count(e => e.Status is null or FindingTriage.Open or FindingTriage.Processing);
            return TabText(label, pending, entries.Count);
        }

        internal static string TabText(string label, int pending, int total)
            => $"{label} {pending}/{total}";

        /// <summary>
        /// 七栏共用同一张表：列集固定（勾选 | 编号 | 时间 | 来源 | 方向 | 类型 | 类别 | 级别 | 状态 | 核验 | 核验类型 | 核验门槛 | 换版目标 | 主题 | 摘要 | 证据 | 建议 | 批次 | 备注），
        /// 有意义的列开表头排序；长文本列（摘要/证据/建议/备注）关省略号截断、不给排序。
        /// </summary>
        private void InitLedgerTable(AntdUI.Table table)
        {
            table.Dock = DockStyle.Fill;
            table.Bordered = false;
            table.VisibleHeader = true;
            table.MultipleRows = true;
            table.RowHeight = 30;
            table.Font = new Font("Segoe UI", 9F);
            table.Margin = new Padding(0);
            table.EmptyText = Localization.T("LedgerColEmpty");
            table.AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;
            table.SortModeChanged += (_, e) => OnSortModeChanged(table, e);
            table.CheckedChanged += (_, e) => OnTableCheckedChanged(table, e);
            table.CellHover += (_, e) => OnCellHover(table, e);
            table.MouseUp += OnListMouseUp;

            var check = new AntdUI.ColumnCheck("Selected") { Width = "42" };
            check.SetFixed();
            check.SetRender(r => r is true, v => v);
            table.Columns.Add(check);

            AddColumn(table, "Id", "LedgerColId", "96", true, "120");
            AddColumn(table, "At", "LedgerColAt", "150", true, "170");
            AddColumn(table, "Source", "LedgerColSource", "70", true, "90");
            AddColumn(table, "Target", "LedgerColTarget", "110", true, "160");
            AddColumn(table, "Object", "LedgerColObject", "80", true, "100");
            AddColumn(table, "Kind", "LedgerColKind", "80", true, "110");
            AddColumn(table, "Severity", "LedgerColSeverity", "66", true, "90");
            AddColumn(table, "Status", "LedgerColStatus", "86", true, "110");
            AddColumn(table, "Verify", "LedgerColVerify", "90", true, "110");
            AddColumn(table, "VerifyKind", "LedgerColVerifyKind", "90", true, "110");
            AddColumn(table, "VerifyGate", "LedgerColVerifyGate", "96", true, "120");
            AddColumn(table, "VerifyVersion", "LedgerColVerifyVersion", "130", true, "200");
            AddColumn(table, "Topic", "LedgerColTopic", "90", true, "140");
            AddColumn(table, "Summary", "LedgerColSummary", "260", true, "480");
            AddColumn(table, "Evidence", "LedgerColEvidence", "160", false, "320");
            AddColumn(table, "Suggestion", "LedgerColSuggestion", "160", false, "320");
            AddColumn(table, "Batch", "LedgerColBatch", "90", true, "140");
            AddColumn(table, "Note", "LedgerColNote", "140", false, "300");

            _rows[table] = new List<LedgerRow>();
            _hoverRow[table] = -1;
        }

        private static void AddColumn(AntdUI.Table table, string key, string titleKey, string minWidth,
            bool sortable, string maxWidth)
        {
            var column = new AntdUI.Column(key, Localization.T(titleKey))
            {
                MinWidth = minWidth,
                MaxWidth = maxWidth,
                Ellipsis = true
            };
            if (sortable) column.SetSortOrder(true);
            table.Columns.Add(column);
        }

        private void Show(AntdUI.Table list, List<FindingEntry> entries, Func<FindingEntry, bool> defaultCheck)
        {
            var keep = Checked(list);
            var (query, type, status, level, kind) = FilterOf(list);
            bool verify = ReferenceEquals(list, _lstVerifyManual) || ReferenceEquals(list, _lstVerifyPuppet);
            if (verify)
            {
                bool puppet = ReferenceEquals(list, _lstVerifyPuppet);
                entries = entries.Where(e => IsPuppetVerify(e) == puppet).ToList();
            }
            int pool = entries.Count;
            if (verify && _hideVerified && status.Length == 0)
                entries = entries.Where(e => !IsVerifyClosed(e)).ToList();
            _anchor.Remove(list);
            var rows = new List<LedgerRow>();
            foreach (var entry in entries)
            {
                if (!Matches(entry, query, type, status, level, kind)) continue;
                rows.Add(new LedgerRow(entry, _runningVersion)
                {
                    Selected = _populated ? keep.Contains(entry.Finding.Id) : defaultCheck(entry)
                });
            }
            SortRows(list, rows);
            _rows[list] = rows;
            _hoverRow[list] = -1;
            Rebind(list);
            if (verify) SyncVerifyFilterState(list, pool, kind, status, query);
        }

        /// <summary>重绑表格数据：Table.DataSource 赋同一列表不会重读，先清空再赋。</summary>
        private void Rebind(AntdUI.Table list)
        {
            var rows = _rows.TryGetValue(list, out var r) ? r : new List<LedgerRow>();
            list.DataSource = null;
            list.DataSource = rows;
        }

        private void SortRows(AntdUI.Table list, List<LedgerRow> rows)
        {
            if (!_sort.TryGetValue(list, out var sort) || rows.Count < 2) return;
            var cmp = ComparerFor(sort.Column.Key);
            if (cmp == null) return;
            var sorted = rows.OrderBy(r => r, Comparer<LedgerRow>.Create((a, b) =>
            {
                int c = cmp(a, b);
                return sort.Desc ? -c : c;
            })).ToList();
            rows.Clear();
            rows.AddRange(sorted);
        }

        /// <summary>列排序比较器：时间按原始 ISO 串（UTC 序即时间序）、级别/状态按档位，其余文本忽略大小写；长文本列不给排序。</summary>
        private static Comparison<LedgerRow> ComparerFor(string key) => key switch
        {
            "Id" => (a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase),
            "At" => (a, b) => string.Compare(a.Entry.Finding.At ?? "", b.Entry.Finding.At ?? "", StringComparison.Ordinal),
            "Source" => (a, b) => string.Compare(a.Source, b.Source, StringComparison.OrdinalIgnoreCase),
            "Target" => (a, b) => string.Compare(a.Target, b.Target, StringComparison.OrdinalIgnoreCase),
            "Object" => (a, b) => string.Compare(a.Object, b.Object, StringComparison.OrdinalIgnoreCase),
            "Kind" => (a, b) => string.Compare(a.Kind, b.Kind, StringComparison.OrdinalIgnoreCase),
            "Severity" => (a, b) => a.SeverityRank.CompareTo(b.SeverityRank),
            "Status" => (a, b) => a.StatusRank.CompareTo(b.StatusRank),
            "Verify" => (a, b) => string.Compare(a.Verify, b.Verify, StringComparison.OrdinalIgnoreCase),
            "VerifyKind" => (a, b) => string.Compare(a.VerifyKind, b.VerifyKind, StringComparison.OrdinalIgnoreCase),
            "VerifyGate" => (a, b) => string.Compare(a.VerifyGate, b.VerifyGate, StringComparison.OrdinalIgnoreCase),
            "VerifyVersion" => (a, b) => string.Compare(a.VerifyVersionRaw, b.VerifyVersionRaw, StringComparison.OrdinalIgnoreCase),
            "Topic" => (a, b) => string.Compare(a.Topic, b.Topic, StringComparison.OrdinalIgnoreCase),
            "Batch" => (a, b) => string.Compare(a.Batch, b.Batch, StringComparison.OrdinalIgnoreCase),
            "Summary" => (a, b) => string.Compare(a.Summary, b.Summary, StringComparison.OrdinalIgnoreCase),
            _ => null
        };

        private bool OnSortModeChanged(AntdUI.Table list, AntdUI.TableSortModeEventArgs e)
        {
            if (e.SortMode == AntdUI.SortMode.NONE) _sort.Remove(list);
            else _sort[list] = (e.Column, e.SortMode == AntdUI.SortMode.DESC);
            Show(list, EntriesOf(list), _ => false);
            return true;
        }

        /// <summary>勾选列变了：Shift + 点击时把锚点到当前行区间一起设置（与旧 CheckedListBox 的连选同一口径）。</summary>
        private void OnTableCheckedChanged(AntdUI.Table list, AntdUI.TableCheckEventArgs e)
        {
            int index = e.RowIndex - 1;
            if (index < 0 || !_rows.TryGetValue(list, out var rows) || index >= rows.Count) return;
            bool value = e.Value;
            if ((ModifierKeys & Keys.Shift) == 0 || !_anchor.TryGetValue(list, out int anchor)
                || anchor < 0 || anchor >= rows.Count || anchor == index)
            {
                _anchor[list] = index;
                return;
            }
            int from = Math.Min(anchor, index);
            int to = Math.Max(anchor, index);
            for (int i = from; i <= to; i++) rows[i].Selected = value;
            _anchor[list] = index;
            Rebind(list);
        }

        /// <summary>
        /// 核验页筛选结果的可见反馈：页签计数 + 右侧说明显示「筛出 N/M」，
        /// 筛空时列表区给一句原因（分类命中 0 条 / 其它筛选命中 0 条），不再是一块看不出原因的白板。
        /// </summary>
        private void SyncVerifyFilterState(AntdUI.Table list, int pool, string kind, string status, string query)
        {
            bool puppet = ReferenceEquals(list, _lstVerifyPuppet);
            int shown = _rows.TryGetValue(list, out var r) ? r.Count : 0;
            bool filtered = kind.Length > 0 || status.Length > 0 || query.Length > 0;
            string tabBase = puppet ? _tabVerifyPuppetBase : _tabVerifyManualBase;
            string hintBase = puppet ? _hintVerifyPuppetBase : _hintVerifyManualBase;
            string suffix = VerifyFilteredSuffix(filtered, shown, pool);
            if (tabBase.Length > 0)
            {
                string tabText = suffix.Length > 0 ? tabBase + " · " + suffix : tabBase;
                if (puppet) _tabVerifyPuppet.Text = tabText;
                else _tabVerifyManual.Text = tabText;
            }
            if (hintBase.Length > 0)
            {
                string hint = suffix.Length > 0
                    ? hintBase + " " + string.Format(Localization.T("LedgerVerifyFilteredHint"), shown, pool)
                    : hintBase;
                if (puppet) _lblVerifyPuppetHint.Text = hint;
                else _lblVerifyManualHint.Text = hint;
            }
            if (!_emptyHint.TryGetValue(list, out var empty) || empty == null) return;
            string message = VerifyEmptyMessage(shown, pool, kind.Length > 0, filtered);
            empty.Text = message;
            empty.Visible = message.Length > 0;
            if (empty.Visible) empty.BringToFront();
        }

        /// <summary>核验页筛空的提示文案：分类下拉命中 0 条 / 其它筛选命中 0 条；有结果或没在筛时返回空串。</summary>
        internal static string VerifyEmptyMessage(int shown, int pool, bool kindFiltered, bool anyFilter)
        {
            if (shown > 0 || pool <= 0 || !anyFilter) return "";
            return string.Format(
                Localization.T(kindFiltered ? "LedgerVerifyEmptyKind" : "LedgerVerifyEmptyFilter"), pool);
        }

        /// <summary>核验页筛选后的计数后缀（「筛出 N/M」）；没在筛时返回空串。</summary>
        internal static string VerifyFilteredSuffix(bool filtered, int shown, int pool)
            => filtered ? string.Format(Localization.T("LedgerVerifyFilteredTab"), shown, pool) : "";

        private static bool Matches(FindingEntry entry, string query, string type, string status, string level,
            string kind = "")
        {
            var finding = entry.Finding;
            if (type.Length > 0 && !string.Equals(finding.Object ?? "other", type, StringComparison.OrdinalIgnoreCase))
                return false;
            if (status.Length > 0)
            {
                string actual = entry.Finding.Regression
                    ? VerifyState(entry)
                    : entry.Status ?? FindingTriage.Open;
                if (!string.Equals(actual, status, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            // 核验页「分类」下拉：单个标签单选（空 = 不按分类过滤）；kind: 看 VerifyKind，gate: 看 VerifyGate
            if (kind.Length > 0 && !MatchesKind(entry, kind))
                return false;
            // 安全审查项的「等级」是 finding.Security（高/中/低），不是通用级别（high/warn/info）
            string grade = FindingTriage.IsSecurity(finding)
                ? finding.Security?.Trim().ToLowerInvariant() ?? ""
                : finding.Severity ?? "info";
            if (level.Length > 0 && !string.Equals(grade, level, StringComparison.OrdinalIgnoreCase))
                return false;
            if (query.Length == 0) return true;
            string text = string.Join(" ", finding.Id, finding.Summary, finding.Evidence, finding.Suggestion, entry.Note);
            return text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>把两个核验页的「分类」下拉重排：设了换版目标版本号的条目 → 头部选项（标题写明目标版本与当前是否可核验），
        /// 其余选项（全部/视觉/非视觉/换版后核验/可即刻）照旧，并保留当前选中项。</summary>
        private void SyncKindGateItems()
        {
            foreach (var combo in new[] { _cboKindVerifyManual, _cboKindVerifyPuppet })
                SyncKindItems(combo);
        }

        private void SyncKindItems(AntdUI.Select combo)
        {
            if (combo == null) return;
            object selected = combo.SelectedValue;
            var old = combo.Items.OfType<AntdUI.SelectItem>()
                .Where(i => !(i.Tag is string t && t == "state:gated"))
                .Select(i => new AntdUI.SelectItem(i.Text) { Tag = i.Tag })
                .ToList();
            combo.Items.Clear();
            if (_kindGateLabel.Length > 0)
                combo.Items.Add(new AntdUI.SelectItem(_kindGateLabel) { Tag = "state:gated" });
            foreach (var item in old) combo.Items.Add(item);
            combo.SelectedValue = selected;
        }

        private (string Query, string Type, string Status, string Level, string Kind) FilterOf(AntdUI.Table list)
        {
            // 核验两页用自己那一行筛选条（搜索 / 分类 / 状态），不借用未分诊页的搜索框
            var (search, type, status, level) = list == _lstSource
                ? (_txtSearchSource, _cboTypeSource, _cboStatusSource, _cboLevelSource)
                : list == _lstHarness
                    ? (_txtSearchHarness, _cboTypeHarness, _cboStatusHarness, _cboLevelHarness)
                    : list == _lstSecurity
                        // 安全栏按等级筛（Finding.Security），不按 object 类型：借用未分诊页的类型框会连带过滤那一栏
                        ? (_txtSearchSecurity, null, _cboStatusSecurity, _cboLevelSecurity)
                        : list == _lstVerifyManual
                            ? (_txtSearchVerifyManual, null, _cboStatusVerifyManual, null)
                            : list == _lstVerifyPuppet
                                ? (_txtSearchVerifyPuppet, null, _cboStatusVerifyPuppet, null)
                                : list == _lstMemory
                                    ? (_txtSearchMemory, null, _cboStatusMemory, null)
                                    : (_txtSearchUnknown, _cboTypeUnknown, _cboStatusUnknown, _cboLevelUnknown);
            var kind = ReferenceEquals(list, _lstVerifyManual) ? _cboKindVerifyManual
                : ReferenceEquals(list, _lstVerifyPuppet) ? _cboKindVerifyPuppet
                : null;
            return (search.Text?.Trim() ?? "", Selected(type), Selected(status), Selected(level), Selected(kind));

            static string Selected(AntdUI.Select select) => select?.SelectedValue as string ?? "";
        }

        /// <summary>「分类」下拉的值命中条目：kind: 比 VerifyKind，gate: 比 VerifyGate；空值按「没打标签」计。</summary>
        private static bool MatchesKind(FindingEntry entry, string kind)
        {
            // state:gated = 设了换版目标版本号的条目（标题整句写明需 ≥ 哪个版本、当前运行版本下是否可核验）
            if (kind == "state:gated") return !string.IsNullOrWhiteSpace(entry.VerifyVersion);
            int sep = kind.IndexOf(':');
            string head = sep < 0 ? kind : kind[..sep];
            string key = sep < 0 ? "" : kind[(sep + 1)..].Trim();
            string actual = head == "gate" ? entry.VerifyGate : entry.VerifyKind;
            return string.Equals(string.IsNullOrWhiteSpace(actual) ? "" : actual, key,
                StringComparison.OrdinalIgnoreCase);
        }

        private List<FindingEntry> EntriesOf(AntdUI.Table list)
            => list == _lstSource ? _sourceEntries
                : list == _lstHarness ? _harnessEntries
                : list == _lstSecurity ? _securityEntries
                : list == _lstMemory ? _memoryEntries
                // 核验两栏的候选是全部回归核验项：归属与「隐藏已核验」在 Show 里按当前状态收窄，
                // 否则选「已核验 / 未通过」时隐藏已经把它们滤掉，永远筛出空表
                : list == _lstVerifyManual || list == _lstVerifyPuppet ? _verifyAllEntries
                : _unknownEntries;

        private void OnFilterChanged(object sender, EventArgs e)
        {
            // 筛选只是重画列表，不写账本，不受 _busy 拦：生成候选/分诊卡住时 _busy 长期为 true，会让整个筛选行失效
            if (!_populated) return;
            if ((sender as Control)?.Tag is not AntdUI.Table list) return;
            Show(list, EntriesOf(list), _ => false);
        }

        /// <summary>全选：全部勾上；再点一次全部取消（只作用于当前筛选出来的行）。</summary>
        private void OnSelectAll(object sender, EventArgs e)
            => SelectAll((sender as Control)?.Tag as AntdUI.Table);

        private void SelectAll(AntdUI.Table list)
        {
            if (list == null || !_rows.TryGetValue(list, out var rows) || rows.Count == 0) return;
            bool clear = rows.All(r => r.Selected);
            foreach (var row in rows) row.Selected = !clear;
            _anchor.Remove(list);
            Rebind(list);
        }

        /// <summary>
        /// Ctrl+A 等价于当前页签的「全选」按钮（未分诊 / 源码 / Harness / 安全审查 / 人工核验 / Puppet 核验）。
        /// 焦点在搜索框或日志框时保留 Ctrl+A 原生的「全选文本」语义，不劫持。
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.A) && ActiveControl is not (TextBox or AntdUI.Input))
            {
                var list = ActiveList();
                if (list != null)
                {
                    SelectAll(list);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private AntdUI.Table ActiveList() => _tabs.SelectedIndex switch
        {
            TabSource => _lstSource,
            TabHarness => _lstHarness,
            TabSecurity => _lstSecurity,
            TabMemory => _lstMemory,
            TabVerifyManual => _lstVerifyManual,
            TabVerifyPuppet => _lstVerifyPuppet,
            _ => _lstUnknown
        };

        /// <summary>删除：记为 dropped 并从列表隐去；账本原文保留（findings.jsonl 只追加）。</summary>
        private void OnDelete(object sender, EventArgs e)
            => Delete((sender as Control)?.Tag as AntdUI.Table);

        private void Delete(AntdUI.Table list)
        {
            if (list == null) return;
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

        /// <summary>列表右键菜单：把底部操作搬进菜单（入口冗余），另加「重置为未分诊」与改判分类。</summary>
        /// <summary>
        /// 表格右键：AntdUI.Table 没有行右键事件，用 CellHover 记下的悬浮行（0 = 表头）定位被点的条目。
        /// 记下的是条目本身（不是行号）：定时刷新会重建行集合，行号可能已经换了内容。
        /// </summary>
        private void OnListMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || sender is not AntdUI.Table list) return;
            _menuEntry = null;
            if (_hoverRow.TryGetValue(list, out int hover) && hover >= 1
                && _rows.TryGetValue(list, out var rows) && hover <= rows.Count)
                _menuEntry = rows[hover - 1].Entry;
            ShowListMenu(list);
        }

        private void OnCellHover(object sender, AntdUI.TableHoverEventArgs e)
        {
            if (sender is AntdUI.Table list) _hoverRow[list] = e?.RowIndex ?? -1;
        }

        /// <summary>一份菜单：列表右键与页签头右键共用（页签头传当前页对应的列表）。</summary>
        private void ShowListMenu(AntdUI.Table list)
        {
            if (list == null) return;
            bool harness = ReferenceEquals(list, _lstHarness);
            bool source = ReferenceEquals(list, _lstSource);
            bool security = ReferenceEquals(list, _lstSecurity);
            bool memory = ReferenceEquals(list, _lstMemory);
            bool verify = ReferenceEquals(list, _lstVerifyManual) || ReferenceEquals(list, _lstVerifyPuppet);

            var items = new List<AntdUI.IContextMenuStripItem>
            {
                // 详情：列表一行装不下摘要/证据/建议，另开只读窗（非模态）看全文
                new AntdUI.ContextMenuStripItem(Localization.T("详情")) { ID = "detail" },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("全选")) { ID = "selectall" },
                new AntdUI.ContextMenuStripItem(Localization.T("删除")) { ID = "delete" }
            };
            if (source || harness)
            {
                // 「隐藏已处理」是显示状态，只在底部工具栏的勾选框上设，不进右键菜单（菜单只放命令）
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("清理已处理")) { ID = "cleanup" });
                items.Add(new AntdUI.ContextMenuStripItemDivider());
                // 已分诊的终态条目允许重新分诊 / 改判分类：triage 记录追加保留，账本原文不动
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("重置为未分诊")) { ID = "reset" });
                items.Add(new AntdUI.ContextMenuStripItem(
                    Localization.T(source ? "转为Harness方案类" : "转为源码类")) { ID = "retarget" });
            }
            else if (verify)
            {
                items.Add(new AntdUI.ContextMenuStripItemDivider());
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("核验通过")) { ID = "verifypass" });
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("核验未通过")) { ID = "verifyfail" });
                // 当前页已有的分类不再出现：人工核验页不列「分类为人工核验」，Puppet 核验页同理
                if (!ReferenceEquals(list, _lstVerifyManual))
                    items.Add(new AntdUI.ContextMenuStripItem(Localization.T("分类为人工核验")) { ID = "verifymanual" });
                if (!ReferenceEquals(list, _lstVerifyPuppet))
                    items.Add(new AntdUI.ContextMenuStripItem(Localization.T("分类为 Puppet 核验")) { ID = "verifypuppet" });
                // 换版目标版本号：设了之后当前运行版本未达标时该条目被冻结，核验通过/未通过/改分类都会被跳过
                // （删除 = 放弃核验不受限）；换版达标后自动解冻
                items.Add(new AntdUI.ContextMenuStripItemDivider());
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("设置换版目标版本号")) { ID = "verifyversion" });
            }
            else if (security)
            {
                // 安全审查项不进分诊：不提供「转为源码类 / 转为 Harness 方案类」，也不清理（处置走处理会话）
            }
            else if (memory)
            {
                // 记忆类：可标过期 / 恢复（只改摘要纳入，不删记录）
                items.Add(new AntdUI.ContextMenuStripItemDivider());
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("标记过期")) { ID = "memoryexpire" });
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("恢复有效")) { ID = "memoryrestore" });
            }
            else
            {
                // 未分诊：可以起 AI 分诊，也可以直接手动判方向（F-c22b0572）
                items.Add(new AntdUI.ContextMenuStripItemDivider());
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("转为源码类")) { ID = "manualsource" });
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("转为Harness方案类")) { ID = "manualharness" });
                items.Add(new AntdUI.ContextMenuStripItemDivider());
                items.Add(new AntdUI.ContextMenuStripItem(
                    Localization.T(_triageCts != null ? "中止分诊" : "启动分诊")) { ID = "triagestart" });
            }
            items.Add(new AntdUI.ContextMenuStripItem(Localization.T("刷新状态")) { ID = "refresh" });
            items.Add(new AntdUI.ContextMenuStripItemDivider());
            items.Add(new AntdUI.ContextMenuStripItem(Localization.T("MenuImprovePage"))
            {
                ID = "improve",
                IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text)
            });

            AntdUI.ContextMenuStrip.open(list, item => OnListMenu(list, item?.ID), items.ToArray());
        }

        /// <summary>
        /// 页签头右键：与列表右键同一份菜单（复用 OnListMouseUp 的构造），作用于被点页签的列表。
        /// 在 AntdUI 自己处理完这次 MouseUp（含选中页签）之后再弹，免得菜单被它的 reorder/选中流程打断。
        /// </summary>
        private void OnTabHeaderMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var page = _tabs.ContainsTabPage(e.X, e.Y);
            if (page == null) return;   // 页签条空白处不弹
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                int index = _tabs.Pages.IndexOf(page);
                if (index < 0) return;
                if (_tabs.SelectedIndex != index) _tabs.SelectedIndex = index;
                _menuEntry = null;   // 页签头没点到行
                ShowListMenu(ActiveList());
            }));
        }

        private void OnListMenu(AntdUI.Table list, string id)
        {
            switch (id)
            {
                case "detail":
                    ShowDetail(list);
                    break;
                case "selectall":
                    SelectAll(list);
                    break;
                case "delete":
                    Delete(list);
                    break;
                case "cleanup":
                    CleanupDone(list);
                    break;
                case "reset":
                    ResetToUnknown(list);
                    break;
                case "retarget":
                    Retarget(list);
                    break;
                case "manualsource":
                    ManualTriage(list, FindingTriage.Source);
                    break;
                case "manualharness":
                    ManualTriage(list, FindingTriage.Harness);
                    break;
                case "verifypass":
                    VerifyPass(list);
                    break;
                case "verifyfail":
                    VerifyFail(list);
                    break;
                case "verifymanual":
                    SetVerify(list, FindingTriage.VerifyManual);
                    break;
                case "verifypuppet":
                    SetVerify(list, FindingTriage.VerifyPuppet);
                    break;
                case "verifyversion":
                    SetVerifyVersion(list);
                    break;
                case "memoryexpire":
                    SetMemoryStatus(list, FindingTriage.Expired);
                    break;
                case "memoryrestore":
                    SetMemoryStatus(list, FindingTriage.Open);
                    break;
                case "triagestart":
                    OnTriageStart(list, EventArgs.Empty);
                    break;
                case "refresh":
                    OnRefresh(list, EventArgs.Empty);
                    break;
                case "improve":
                    OnImprovePage(list, EventArgs.Empty);
                    break;
            }
        }

        /// <summary>
        /// 详情：把勾选条目（没勾选时用右键点中的那一行）的完整字段放进只读窗。
        /// 列表一行只看得到摘要前 90 字，证据/建议看不全。
        /// </summary>
        private void ShowDetail(AntdUI.Table list)
        {
            if (list == null) return;
            var entries = DetailEntries(list);
            if (entries.Count == 0)
            {
                Log("没有可看详情的条目：先勾选，或右键点在某一行上");
                return;
            }
            FindingDetailForm.Show(this, entries);
        }

        private List<FindingEntry> DetailEntries(AntdUI.Table list)
        {
            var entries = new List<FindingEntry>();
            if (_rows.TryGetValue(list, out var rows))
                foreach (var row in rows)
                    if (row.Selected) entries.Add(row.Entry);
            if (entries.Count > 0) return entries;
            if (_menuEntry != null) entries.Add(_menuEntry);
            return entries;
        }

        /// <summary>重置为未分诊：勾选条目写 target=unknown 回到未分诊栏重新分诊（triage 记录追加保留）。</summary>
        private void ResetToUnknown(AntdUI.Table list)
        {
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要重置的 findings");
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerResetTriageConfirm"), ids.Count),
                    Localization.T("LedgerResetTriageDone"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, status: null, target: FindingTriage.Unknown,
                    note: "用户重置为未分诊", by: "user");
            Log($"已重置 {ids.Count} 条为未分诊：{string.Join("、", ids)}");
            Reload();
        }

        /// <summary>手动改判分类：源码栏勾选条目转 Harness、Harness 栏转源码（triage 记录追加保留）。</summary>
        private void Retarget(AntdUI.Table list)
        {
            bool toHarness = ReferenceEquals(list, _lstSource);
            string target = toHarness ? FindingTriage.Harness : FindingTriage.Source;
            string label = Localization.T(toHarness ? "转为Harness方案类" : "转为源码类");
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要调整分类的 findings");
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerRetargetConfirm"), ids.Count, label),
                    Localization.T("LedgerRetargetTitle"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, status: null, target: target,
                    note: "用户手动调整分类", by: "user");
            Log($"已转 {ids.Count} 条为{label}：{string.Join("、", ids)}");
            Reload();
        }

        /// <summary>未分诊栏：右键直接判方向（源码 / Harness），与 AI 分诊写同一条 triage 记录。</summary>
        private void ManualTriage(AntdUI.Table list, string target)
        {
            string label = Localization.T(target == FindingTriage.Source ? "转为源码类" : "转为Harness方案类");
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要分诊的 findings");
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("LedgerRetargetConfirm"), ids.Count, label),
                    Localization.T("LedgerRetargetTitle"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, status: null, target: target,
                    note: "用户手动分诊", by: "user");
            Log($"已手动分诊 {ids.Count} 条为{label}：{string.Join("、", ids)}");
            Reload();
        }

        // ── 回归核验：人工 / Puppet 两栏 ───────────────────────────────────────────

        /// <summary>核验通过：收尾该核验项（status=verified, verify=passed），从两栏隐去。</summary>
        private void OnVerifyPass(object sender, EventArgs e)
            => VerifyPass((sender as Control)?.Tag as AntdUI.Table);

        private void VerifyPass(AntdUI.Table list)
        {
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要核验的条目");
                return;
            }
            var (ok, frozen) = FilterFrozen(ids);
            ids = ok;
            if (frozen.Count > 0)
                Log($"跳过被冻结的 {frozen.Count} 条（换版目标未达标）：{string.Join("、", frozen)}");
            if (ids.Count == 0) return;
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, FindingTriage.Verified,
                    verify: FindingTriage.VerifyPassed, note: "用户核验通过", by: "user");
            Log($"核验通过 {ids.Count} 条：{string.Join("、", ids)}");
            Reload();
        }

        /// <summary>
        /// 核验未通过：收尾该核验项（done + verify=failed），并为每条新建一条源码问题
        /// （核验项不是问题，未通过说明改动还有缺陷，回到源码栏处理）。
        /// </summary>
        private void OnVerifyFail(object sender, EventArgs e)
            => VerifyFail((sender as Control)?.Tag as AntdUI.Table);

        private void VerifyFail(AntdUI.Table list)
        {
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要标记未通过的条目");
                return;
            }

            var input = new AntdUI.Input
            {
                Text = "",
                Width = 320,
                Height = 34,
                Radius = 8,
                BorderWidth = 1,
                PlaceholderText = Localization.T("核验未通过原因")
            };
            if (AntdUI.Modal.open(this, Localization.T("核验未通过"), input) != DialogResult.OK) return;
            string reason = input.Text?.Trim() ?? "";
            if (reason.Length == 0) reason = "未说明";

            var entries = FindingTriage.Entries(_workspace)
                .Where(entry => ids.Contains(entry.Finding.Id))
                .ToList();
            var (ok, frozen) = FilterFrozen(ids);
            var affected = entries.Where(entry => ok.Contains(entry.Finding.Id)).ToList();
            if (frozen.Count > 0)
                Log($"跳过被冻结的 {frozen.Count} 条（换版目标未达标）：{string.Join("、", frozen)}");
            if (affected.Count == 0) return;
            foreach (var entry in affected)
            {
                FindingTriage.Append(_workspace, entry.Finding.Id, FindingTriage.Done,
                    verify: FindingTriage.VerifyFailed, note: "核验未通过：" + reason, by: "user");
                string id = FindingsLog.Append(_workspace,
                    "回归核验未通过：" + (entry.Finding.Summary ?? entry.Finding.Id),
                    source: "user", target: FindingTriage.Source, objectKind: "code",
                    kind: "quality", severity: "warn",
                    evidence: $"回归核验 {entry.Finding.Id} 未通过：{reason}",
                    suggestion: entry.Finding.Suggestion);
                // 未通过已经确定是源码缺陷：直接判 source，落进「源码」栏等处理，不再走一轮分诊
                FindingTriage.Append(_workspace, id, FindingTriage.Open, target: FindingTriage.Source,
                    note: "回归核验未通过，自动转源码", by: "user");
            }
            Log($"核验未通过 {affected.Count} 条，已为每条新建源码问题：{string.Join("、", affected.Select(x => x.Finding.Id))}");
            Reload();
        }

        /// <summary>手动分类：人工 / Puppet（只改 verify，状态留在 open）。</summary>
        private void SetVerify(AntdUI.Table list, string verify)
        {
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要分类的条目");
                return;
            }
            var (ok, frozen) = FilterFrozen(ids);
            ids = ok;
            if (frozen.Count > 0)
                Log($"跳过被冻结的 {frozen.Count} 条（换版目标未达标）：{string.Join("、", frozen)}");
            if (ids.Count == 0) return;
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, status: null, verify: verify,
                    note: "用户手动分类", by: "user");
            Log($"已分类 {ids.Count} 条为{(verify == FindingTriage.VerifyPuppet ? "Puppet 核验" : "人工核验")}：{string.Join("、", ids)}");
            Reload();
        }

        /// <summary>
        /// 记忆栏：起一个整理记忆的会话（宿主提示自带去重、四问筛选与 AGENTS 分层规则）。
        /// 用户可给一个课题；没给就按默认流程整理近期会话。
        /// </summary>
        private void OnMemoryOrganize(object sender, EventArgs e)
        {
            string model = _model;
            if (model.Length == 0)
            {
                Log("没有配置模型，无法启动整理会话");
                return;
            }
            var host = Host;
            if (host == null)
            {
                Log("无法启动会话：宿主窗体不可用");
                return;
            }
            var input = new AntdUI.Input
            {
                Text = "",
                Width = 420,
                Height = 34,
                Radius = 8,
                BorderWidth = 1,
                PlaceholderText = Localization.T("整理课题占位")
            };
            if (AntdUI.Modal.open(this, Localization.T("整理记忆"), input) != DialogResult.OK) return;
            string topic = (input.Text ?? "").Trim();
            string title = Localization.T("整理记忆") + " " + DateTime.Now.ToString("HH:mm");
            string prompt = BuildMemoryPrompt(_workspace, topic);
            StartSession(host, title, model, prompt);
            Log($"已启动整理记忆会话：{(topic.Length > 0 ? "课题「" + topic + "」" : "默认流程")}；{(IsHostWorkspace ? "Loop" : "Worker")} 会话");
        }

        private static string BuildMemoryPrompt(string workspace, string topic)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本 → 记忆」栏点了「整理记忆」。这是一个整理会话：按下面的流程，把会话历史里值得长期记住的内容整理成记忆条目（M-），并整理 AGENTS.md / AGENTS.2.md。");
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(topic))
            {
                sb.AppendLine("## 用户课题");
                sb.AppendLine(topic.Trim());
                sb.AppendLine();
                sb.AppendLine("先按课题定向提取，再走下面的默认流程。");
                sb.AppendLine();
            }
            sb.AppendLine("## 默认流程（没有用户指导也照此执行）");
            sb.AppendLine("1. 候选来源：本工作区近期会话（ReadSession 不给 session 列清单；可按关键词 query 定位）。");
            sb.AppendLine("2. 逐条筛（四问，任一不过不记）：");
            sb.AppendLine("   ① 当前现场能恢复吗（读代码/配置/文档就得）→ 不记；");
            sb.AppendLine("   ② 有该被改变的对象吗（待修/待派单/待核验）→ 走 RecordFinding / RecordRegression / 安全审查，不是 M-；");
            sb.AppendLine("   ③ 一句话自含吗（不依赖翻会话就能用）→ 写成「见会话 X」的不算；");
            sb.AppendLine("   ④ 将来谁会因为不知道它而做错/多走弯路？说不出场景 → 不记。");
            sb.AppendLine("   硬规则（不知道就必然做错）不进 M-，直接进 AGENTS.md / AGENTS.2.md。");
            sb.AppendLine("3. 查重：先 ReadEvidence path=loop/findings.jsonl 或 ReadEvidence 读现有 M- 摘要；已有相同/近似的，不新写——用 MarkFinding(note=新证据) 更新或跳过，同一事实只留一条 M-。");
            sb.AppendLine("4. 写入：RecordFinding(memory=true, topic=…, summary=…, evidence=…, suggestion=…)；evidence 指回 session:<id>#turnN 或 文件:行号。");
            sb.AppendLine("5. 淘汰：被推翻/合并的旧条目 MarkFinding(id, status=\"expired\", note=…)；不确定的保留，不改状态。");
            sb.AppendLine("6. 整理 AGENTS（见本节规则）：直接对 AGENTS.md / AGENTS.2.md 做分层——");
            sb.AppendLine("   判据：「这个会话不知道它就一定做错吗？」是 → AGENTS.md（原则层，守 8000 字符目标）；否 → AGENTS.2.md（细则层，一章一主题、一条一行）。");
            sb.AppendLine("   AGENTS.md 只留 §N 指针；§N 插入/删除后重排，同一次改动把 AGENTS.md 里全部 §N 引用改对（grep -o '§[0-9]*' AGENTS.md 回查）。UTF-8 无 BOM、CRLF。");
            sb.AppendLine("   既把 M- 里反复出现/被确认/硬规则的条目并入 AGENTS，也把 AGENTS.md 里膨胀的细则下沉到 AGENTS.2.md（原则层压回 8000 字符以内）。");
            sb.AppendLine("   过时（代码现状矛盾）→ 改写或删。");
            sb.AppendLine("7. 收尾：回复里列出新增/过期/合并的 M- id、AGENTS 的新增/下沉/改写/删除条目与理由；别只报「已完成」。");
            return sb.ToString();
        }

        /// <summary>
        /// 记忆类：标过期（不再纳入摘要，记录保留）/ 恢复有效。
        /// </summary>
        private void SetMemoryStatus(AntdUI.Table list, string status)
        {
            var ids = Checked(list);
            if (ids.Count == 0 && _menuEntry != null) ids.Add(_menuEntry.Finding.Id);
            if (ids.Count == 0)
            {
                Log("没有勾选要标记的记忆条目");
                return;
            }
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, status,
                    note: status == FindingTriage.Expired ? "用户标记过期" : "用户恢复有效", by: "user");
            Log($"已{(status == FindingTriage.Expired ? "标记过期" : "恢复有效")} {ids.Count} 条：{string.Join("、", ids)}");
            Reload();
        }

        /// <summary>
        /// 设置换版目标版本号：当前运行版本低于它时该核验项被冻结（不能核验、不能改状态，删除 = 放弃核验不受限），
        /// 换版达标后自动解冻。留空 = 清除门槛（立即恢复可核验）。
        /// </summary>
        private void SetVerifyVersion(AntdUI.Table list)
        {
            var ids = Checked(list);
            if (ids.Count == 0)
            {
                Log("没有勾选要设置换版目标版本的条目");
                return;
            }
            var input = new AntdUI.Input
            {
                Text = "",
                Width = 320,
                Height = 34,
                Radius = 8,
                BorderWidth = 1,
                PlaceholderText = Localization.T("换版目标版本号占位")
            };
            if (AntdUI.Modal.open(this, Localization.T("设置换版目标版本号"), input) != DialogResult.OK) return;
            string version = (input.Text ?? "").Trim();
            if (version.Length > 0 && !Version.TryParse(FindingTriage.CleanVersion(version), out _))
            {
                Log($"版本号格式不对：{version}（应为 1.2.3 这类数字点分段）");
                return;
            }
            foreach (string id in ids)
                FindingTriage.Append(_workspace, id, status: null, verifyVersion: version.Length == 0 ? null : version,
                    note: version.Length == 0 ? "清除换版目标版本号" : $"设置换版目标版本号 {version}", by: "user");
            Log(version.Length == 0
                ? $"已清除 {ids.Count} 条换版目标版本号：{string.Join("、", ids)}"
                : $"已设置 {ids.Count} 条换版目标版本号 {version}：{string.Join("、", ids)}");
            Reload();
        }

        /// <summary>
        /// 把 ids 里被「换版目标版本号」冻结的条目滤掉：返回（可操作 ids、被冻结 ids）。
        /// 冻结 = 当前运行版本低于条目设定的换版目标：不能核验、不能改状态（删除即放弃核验除外）。
        /// </summary>
        private (List<string> Ok, List<string> Frozen) FilterFrozen(List<string> ids)
        {
            var ok = new List<string>();
            var frozen = new List<string>();
            if (ids.Count == 0) return (ok, frozen);
            var byId = FindingTriage.Entries(_workspace)
                .Where(e => ids.Contains(e.Finding.Id))
                .ToDictionary(e => e.Finding.Id, StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (byId.TryGetValue(id, out var entry) && IsFrozen(entry)) frozen.Add(id);
                else ok.Add(id);
            }
            return (ok, frozen);
        }

        /// <summary>核验项被「换版目标版本号」冻结：当前运行版本低于条目设定的换版目标。</summary>
        private bool IsFrozen(FindingEntry entry)
            => entry.Finding.Regression
               && FindingTriage.FrozenByVersion(entry.VerifyVersion, _runningVersion);

        /// <summary>「筛选可Puppet核验项」的判据：决策引擎（/systemone）与回落会话共用这一份措辞，改一处两处同时生效。</summary>
        /// 默认偏向 puppet——只要能列出可执行的自动观察路径就判 puppet，manual 只留给必须真人主观判断的。
        /// </summary>
        private static readonly IReadOnlyDictionary<string, string> VerifyCriteria = new Dictionary<string, string>
        {
            [FindingTriage.VerifyPuppet] =
                "可自动核验（优先选它）：结果能被自动化观察到。可用手段：构建 / 测试 / 命令的退出码与输出；"
                + "Puppet target=shell 的 Test（tree 读控件树、click / clicknowait 点按、settext 填值、select 选值、"
                + "menu、tabs 切页签、cell、key、wheel、prop 读公开属性、call 调公开方法）；"
                + "get / state 读属性、invoke 调公开 Action；EvalBrowserScript 读 DOM 与点按填值；"
                + "LoopApp 起临时页面看结构与提交结果；ReadEvidence / ReadSession 读账本、trace 与轮次；"
                + "必要时临时装一个工具挂钩（hook）记录某次工具调用的入参与结果。"
                + "凡是「点一下 / 填一次 / 读一次返回值 / 读控件树 / 读属性 / 读 DOM / 查一次日志」能判定的，都属这一类；"
                + "判据必须是机器能读出来的值（结构、可见性、尺寸、公开属性、DOM、日志行、退出码），"
                + "不是人对画面的观感。",
            [FindingTriage.VerifyManual] =
                "必须人工：结论只能由真人主观判断——视觉美观与排版观感、交互手感与流畅度、文案语气、偏好取舍；"
                + "或必须由用户本人完成的操作（输密码、扫码登录、插拔设备、在别的机器上操作）。"
                + "「要打开界面看」本身不算人工：控件树、公开属性、DOM 都能自动读；"
                + "但只要结论要靠「看这张图对不对」（像素、颜色、圆角、图标有没有变形、对齐与美观、动画流畅度）就是人工——"
                + "核验会话拿不到图像：CaptureAction / BrowserScreenshot 只回 PNG 文件，模型没有读图通道，"
                + "截图只能给人看，不能当自动判据。「想留张截图给人看」不改变归属：该条目仍是人工。"
        };

        /// <summary>第 1 轮「核验类型」判据（决策引擎与回落会话共用）。选项名不能为空：System One 的 option 名就是返回 choice 的取值。</summary>
        internal static readonly IReadOnlyDictionary<string, string> VerifyCriteriaKind = new Dictionary<string, string>
        {
            [FindingTriage.VerifyKindVisual] =
                "视觉核验：结论只能来自人眼看图像——像素/颜色/圆角/图标形状/排版美观/动画流畅度的主观判断；"
                + "自动化读不到或读到了也代替不了肉眼观感。",
            ["nonvisual"] =
                "非视觉核验（默认，不落标签）：靠控件树/公开属性/DOM/命令输出/日志就能判定，或虽要打开界面但读结构就够。"
        };

        /// <summary>第 2 轮「换版门槛」判据（决策引擎与回落会话共用）。选项名不能为空：System One 的 option 名就是返回 choice 的取值。</summary>
        internal static readonly IReadOnlyDictionary<string, string> VerifyCriteriaGate = new Dictionary<string, string>
        {
            [FindingTriage.VerifyGateVersion] =
                "换版后核验：要重新构建/发布/替换二进制之后才能观察到结果，当前运行中的程序看不到效果。",
            ["now"] =
                "可即刻核验（默认，不落标签）：在当前环境跑命令/读文件/读状态就能看到结果。"
        };

        /// <summary>
        /// 人工核验栏「筛选可Puppet核验项」三轮分类：第 1 轮打核验类型标签（visual=视觉核验，空=非视觉，默认不落），
        /// 第 2 轮打换版门槛标签（versiongate=换版后核验，空=可即刻核验；已设版本号的直接判换版后），
        /// 第 3 轮判 manual/puppet（唯一决定条目归属）。已分类的也重判——判据变了就要能整体翻新。
        /// </summary>
        private async void OnVerifyClassify(object sender, EventArgs e)
        {
            if (_classifyCts != null)
            {
                CancelClassify();
                return;
            }
            if (_busy) return;
            var ids = Checked(_lstVerifyManual);
            if (ids.Count == 0)
            {
                Log("请先勾选要重新筛选的条目（未勾选时不处理）");
                return;
            }
            var entries = _verifyAllEntries
                .Where(entry => ids.Contains(entry.Finding.Id) && !IsPuppetVerify(entry)).ToList();
            if (entries.Count == 0)
            {
                Log("勾选的条目里没有可筛选的核验项");
                return;
            }

            string decisionModel = DecisionModel;
            var host = Host;
            if (decisionModel.Length == 0)
            {
                // 没有决策模型就回落文本模型会话分类（与分诊的回落路径同一套）
                if (host == null || _model.Length == 0)
                {
                    Log("没有配置模型，无法分类");
                    return;
                }
                StartSession(host, "筛选可Puppet核验项 " + DateTime.Now.ToString("HH:mm"),
                    _model, BuildVerifyClassifyPrompt(entries, loop: IsHostWorkspace));
                Log($"分类会话已打开：{entries.Count} 条（勾选条目）；模型 {_model}（回落文本模型）");
                return;
            }

            var settings = _settings?.Invoke();
            _busy = true;
            var cts = new CancellationTokenSource();
            _classifyCts = cts;
            SyncClassifyButton();
            Log($"开始筛选：勾选的 {entries.Count} 条按三轮重判（类型 → 换版门槛 → 人工/Puppet，已分类的也重判）"
                + "（点「停止筛选」可随时取消）");
            try
            {
                var results = new List<(FindingEntry Entry, string Choice, double? Confidence, string Error, string Kind, string Gate)>();
                foreach (var entry in entries)
                {
                    if (cts.IsCancellationRequested) break;
                    string state = string.Join("\n", new[]
                    {
                        $"id: {entry.Finding.Id}",
                        "summary: " + entry.Finding.Summary,
                        string.IsNullOrWhiteSpace(entry.Finding.Evidence) ? null : "evidence: " + entry.Finding.Evidence,
                        string.IsNullOrWhiteSpace(entry.Finding.Suggestion) ? null : "suggestion: " + entry.Finding.Suggestion
                    }.Where(line => line != null));
                    try
                    {
                        // 第 1 轮：核验类型（visual / 非视觉默认）
                        string kind = string.Equals(entry.VerifyKind ?? "", FindingTriage.VerifyKindVisual, StringComparison.OrdinalIgnoreCase)
                            ? null : await AskKind(settings, decisionModel, state, cts.Token);
                        if (cts.IsCancellationRequested) break;
                        // 第 2 轮：换版门槛（已设版本号直接判换版后，不再问模型；可即刻是默认不落标签）
                        string gate = !string.IsNullOrWhiteSpace(entry.VerifyVersion)
                            ? FindingTriage.VerifyGateVersion
                            : string.Equals(entry.VerifyGate ?? "", FindingTriage.VerifyGateVersion, StringComparison.OrdinalIgnoreCase)
                                ? null
                                : await AskGate(settings, decisionModel, state, entry, cts.Token);
                        if (cts.IsCancellationRequested) break;
                        // 第 3 轮：人工 / Puppet（唯一决定条目归属）
                        var answer = await DecisionEngine.AskAsync(settings, decisionModel, state,
                            "这条待回归核验项该由谁核验？能自动化观察到结果的都判 puppet，只有必须真人主观判断的才判 manual。",
                            cts.Token, VerifyCriteria);
                        results.Add((entry, answer.Choice, answer.Confidence, null, kind, gate));
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        results.Add((entry, null, null, ex.Message, null, null));
                    }
                }

                bool aborted = cts.IsCancellationRequested;
                var ok = results.Where(r => r.Error == null).ToList();
                if (ok.Count == 0)
                {
                    Log(aborted
                        ? "筛选已停止：还没有判定出任何一条"
                        : "决策引擎调用全部失败（" + string.Join("；", results.Select(r => r.Error).Distinct().Take(2))
                          + "），未分类；可在右键菜单手动分类");
                    return;
                }
                int moved = 0, kept = 0;
                foreach (var r in ok)
                {
                    string verify = string.Equals(r.Choice, FindingTriage.VerifyPuppet, StringComparison.OrdinalIgnoreCase)
                        ? FindingTriage.VerifyPuppet
                        : FindingTriage.VerifyManual;
                    // 视觉核验一律归人工（F-46f15d77）：模型没有读图通道，截图只能给人看，
                    // 这条不交给模型自觉——判成 visual 的条目直接压回 manual，避免「判了 puppet 却永远验不了」。
                    if (string.Equals(r.Kind ?? "", FindingTriage.VerifyKindVisual, StringComparison.OrdinalIgnoreCase))
                        verify = FindingTriage.VerifyManual;
                    // 已经在对的那一栏、且三轮标签都没变就不再追加 triage：每点一次写一行会把账本弄脏
                    bool kindSame = string.Equals(r.Entry.VerifyKind ?? "", r.Kind ?? "", StringComparison.OrdinalIgnoreCase);
                    bool gateSame = string.Equals(r.Entry.VerifyGate ?? "", r.Gate ?? "", StringComparison.OrdinalIgnoreCase);
                    if (string.Equals(r.Entry.Verify ?? "", verify, StringComparison.OrdinalIgnoreCase) && kindSame && gateSame)
                    {
                        kept++;
                        continue;
                    }
                    FindingTriage.Append(_workspace, r.Entry.Finding.Id, status: null, verify: verify,
                        verifyKind: r.Kind, verifyGate: r.Gate,
                        note: $"决策引擎 {decisionModel} 分类（confidence={r.Confidence?.ToString("0.00") ?? "—"}）",
                        by: "decision-engine");
                    moved++;
                    Log($"  {r.Entry.Finding.Id} → {(verify == FindingTriage.VerifyPuppet ? "Puppet 核验" : "人工核验")}{(r.Kind == FindingTriage.VerifyKindVisual ? " · 视觉" : "")}{(r.Gate == FindingTriage.VerifyGateVersion ? " · 换版后" : "")}：{r.Entry.Finding.Summary}");
                }
                Reload();
                Log($"筛选{(aborted ? "已停止" : "完成")}（{decisionModel}）：{ok.Count} 条中 {moved} 条改判"
                    + (kept > 0 ? $"，{kept} 条判据未变" : "")
                    + (results.Count > ok.Count ? $"，{results.Count - ok.Count} 条调用失败（保持原状）" : "")
                    + (aborted ? $"，{entries.Count - results.Count} 条未处理" : ""));
            }
            finally
            {
                if (ReferenceEquals(_classifyCts, cts)) _classifyCts = null;
                cts.Dispose();
                _busy = false;
                SyncClassifyButton();
            }
        }
        /// <summary>第 1 轮决策：这条核验项是不是「视觉核验」（只能靠截图/观感判断）。判非视觉返回 null（默认不落标签）。</summary>
        private static async Task<string> AskKind(AppSettings settings, string model, string state, CancellationToken ct)
        {
            var answer = await DecisionEngine.AskAsync(settings, model, state,
                "这条待回归核验项是否属于「视觉核验」（只能靠人眼看截图/渲染效果判断）？读控件树/属性/DOM/命令输出能判定的都是非视觉。",
                ct, VerifyCriteriaKind);
            return string.Equals(answer.Choice, FindingTriage.VerifyKindVisual, StringComparison.OrdinalIgnoreCase)
                ? FindingTriage.VerifyKindVisual : null;
        }

        /// <summary>
        /// 第 2 轮决策：这条核验项是否要等换版后才能核验。已设换版目标版本号的不问模型直接判「换版后」；
        /// 未设版本号的让模型按条目内容判断（结果要构建/换版/真实操作后才可见 → 换版后核验）。判可即刻返回 null（默认）。
        /// 只打标签，不设置换版目标版本号（那是用户的显式操作）。
        /// </summary>
        private static async Task<string> AskGate(AppSettings settings, string model, string state,
            FindingEntry entry, CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(entry.VerifyVersion)) return FindingTriage.VerifyGateVersion;
            var answer = await DecisionEngine.AskAsync(settings, model, state,
                "这条待回归核验项是否要等换版（重新构建/发布/替换二进制）之后才能核验？当前环境就能观察到的判可即刻。",
                ct, VerifyCriteriaGate);
            return string.Equals(answer.Choice, FindingTriage.VerifyGateVersion, StringComparison.OrdinalIgnoreCase)
                ? FindingTriage.VerifyGateVersion : null;
        }

        /// <summary>「筛选可Puppet核验项」进行中换成「停止筛选」，再点一次取消本次筛选（已判定的照旧回写）。</summary>
        private void SyncClassifyButton()
        {
            if (IsDisposed) return;
            _btnClassifyVerify.Text = Localization.T(_classifyCts != null ? "停止筛选" : "筛选可Puppet核验项");
        }

        private void CancelClassify()
        {
            var cts = _classifyCts;
            if (cts == null) return;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            Log("已请求停止筛选…");
            SyncClassifyButton();
        }

        /// <summary>Puppet 核验栏「启动核验会话」：起会话逐条自动核验，回写 verified / done+failed。</summary>
        private void OnVerifyStart(object sender, EventArgs e)
        {
            var ids = Checked(_lstVerifyPuppet);
            var entries = ids.Count == 0
                ? _verifyPuppetEntries.ToList()
                : _verifyAllEntries.Where(entry => ids.Contains(entry.Finding.Id) && IsPuppetVerify(entry)).ToList();
            if (entries.Count == 0)
            {
                Log("Puppet 核验栏没有条目");
                return;
            }
            // 冻结条目不启动核验：勾选后启动会自动跳过（日志一行汇报），不影响其他合规条目被核验
            var frozen = entries.Where(IsFrozen).ToList();
            entries = entries.Where(entry => !IsFrozen(entry)).ToList();
            if (frozen.Count > 0)
                Log($"跳过被冻结的 {frozen.Count} 条（换版目标未达标）：{string.Join("、", frozen.Select(x => x.Finding.Id))}");
            if (entries.Count == 0)
            {
                Log("勾选的条目都被冻结（换版目标未达标），没有可核验的条目");
                return;
            }
            var host = Host;
            if (host == null)
            {
                Log("无法启动会话：宿主窗体不可用");
                return;
            }
            if (_model.Length == 0)
            {
                Log("没有配置模型，无法启动核验会话");
                return;
            }
            foreach (var entry in entries)
                FindingTriage.Append(_workspace, entry.Finding.Id, FindingTriage.Processing,
                    note: "已启动核验会话", by: "user");
            StartSession(host, "核验回归项 " + DateTime.Now.ToString("HH:mm"),
                _model, BuildVerifyPrompt(entries, loop: IsHostWorkspace));
            Log($"已启动核验会话：{entries.Count} 条（{string.Join("、", entries.Select(x => x.Finding.Id))}）；"
                + $"{(IsHostWorkspace ? "Loop" : "Worker")} 会话");
            Reload();
        }

        private static string BuildVerifyPrompt(IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本」的「Puppet 核验」栏选了这些回归核验项，逐条自动核验。");
            sb.AppendLine("它们都是「改动已落盘、结果还没验证」的观察点：要构建、换版、真实操作或多轮会话之后才能看到结果。");
            sb.AppendLine();
            foreach (var entry in entries)
            {
                sb.Append("- ").Append(entry.Finding.Id).Append(" · ").AppendLine(entry.Finding.Summary);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                    sb.Append("  哪次改动引起：").AppendLine(entry.Finding.Evidence);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                    sb.Append("  怎么验：").AppendLine(entry.Finding.Suggestion);
            }
            sb.AppendLine();
            sb.AppendLine("做法：");
            sb.AppendLine("1. 先按「怎么验」跑真实路径：构建 / 测试 / 命令 / Puppet 动作 / 截图 / 状态读取；没有 Puppet 工具就用 Shell 与构建。");
            sb.AppendLine("   Puppet 能做的比想象多：target=shell 的 Test(tree/click/clicknowait/settext/select/menu/tabs/cell/key/wheel/prop/call)");
            sb.AppendLine("   可以读控件树、点按钮、切页签、读控件属性；CaptureAction 出应用内截图；get/state 读属性、invoke 调公开 Action；");
            sb.AppendLine("   EvalBrowserScript 读 DOM 与点按填值、BrowserScreenshot 截网页；LoopApp 可起临时页面复现渲染；");
            sb.AppendLine("   ReadEvidence / ReadSession 读账本、trace 与轮次。界面类核验先走这些，再考虑放弃。");
            sb.AppendLine("2. 一条只判一条；一次操作能同时观察到的合并判断。");
            sb.AppendLine("3. 通过：MarkFinding(id=\"V-xxx\", status=\"verified\", note=\"怎么验的 + 实际结果\")。");
            sb.AppendLine("4. 未通过：MarkFinding(id=\"V-xxx\", status=\"done\", verify=\"failed\", note=\"现象 + 原因\")，");
            sb.AppendLine("   并另用 RecordFinding 记一条源码问题（target=\"source\", object=\"code\", evidence=原核验项 id + 现象）。");
            sb.AppendLine("5. 没法核验（缺环境 / 缺权限 / 需用户操作）：保留原状态，在回复里说明卡点，不要标 verified。");
            sb.AppendLine("6. 不要提交、不要发布、不要替换二进制。");
            if (loop)
                sb.AppendLine("   你是本工作区的 Loop：二进制替换与换版一律走迭代流程。");
            return sb.ToString();
        }

        // ---- 人工核验页「让AI辅助我核验」：起会话 + 右侧栏 OpenUI 勾选表格 ----

        /// <summary>
        /// 人工核验页主操作：只按勾选起一个「核验：…」会话，宿主在右侧栏挂一张带 checkbox 的表格，
        /// 用户勾选核销或点某条「AI辅助」，页面把数据提交进这个会话，由 agent 回写 / 补充细节。
        /// </summary>
        private void OnManualAssist(object sender, EventArgs e)
        {
            var ids = Checked(_lstVerifyManual);
            if (ids.Count == 0)
            {
                Log("请先勾选要AI辅助核验的条目（未勾选时不处理）");
                return;
            }
            var entries = _verifyAllEntries
                .Where(entry => ids.Contains(entry.Finding.Id) && !IsPuppetVerify(entry)).ToList();
            if (entries.Count == 0)
            {
                Log("勾选的条目里没有可辅助核验的核验项");
                return;
            }
            var host = Host;
            if (host == null)
            {
                Log("无法启动会话：宿主窗体不可用");
                return;
            }
            if (_model.Length == 0)
            {
                Log("没有配置模型，无法启动核验会话");
                return;
            }

            string first = entries[0].Finding.Summary ?? entries[0].Finding.Id;
            string title = "核验：" + (entries.Count == 1 ? first : $"{first} 等 {entries.Count} 条");
            // 先给即时反馈：建会话 + 同步打开 WebView2 表格要几秒，静默等待会被误判成没生成（F-a453a31c）
            Log($"正在生成核验表格…（{entries.Count} 条，打开右侧栏可能需要几秒）");
            string sessionId = StartSession(host, title, _model, BuildManualAssistPrompt(entries, IsHostWorkspace));
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                Log("会话已启动，但没能拿到会话 id，右侧栏核验表格无法挂载");
                return;
            }

            string error = ShowManualAssistTable(sessionId, entries);
            Log(error == null
                ? $"已启动「{title}」：{entries.Count} 条（{string.Join("、", entries.Select(x => x.Finding.Id))}）；右侧栏核验表格已打开"
                : $"已启动「{title}」，但右侧栏核验表格打开失败：{error}");
            Reload();
        }

        /// <summary>把核验条目落成一个 OpenUI 应用，并挂到该会话的右侧栏（浏览器）。返回 null=成功，否则错误说明。</summary>
        private string ShowManualAssistTable(string sessionId, IReadOnlyList<FindingEntry> entries)
        {
            string skill = LoopAppPaths.FindSkill(_workspace, AppSettings.GlobalSkillsPath);
            if (string.IsNullOrWhiteSpace(skill))
                return "找不到 openui 技能（核验表格无法显示）";

            const string name = "人工核验辅助";
            string dir = LoopAppPaths.For(_workspace, sessionId, name);
            try
            {
                Directory.CreateDirectory(dir);
                if (!LoopAppPaths.SyncRuntime(dir, skill, out string syncError))
                    return syncError;
                WriteIfMissing(Path.Combine(dir, "index.html"), VerifyTableHtml);
                File.WriteAllText(Path.Combine(dir, "app.js"),
                    BuildVerifyTableJs(entries), new UTF8Encoding(false));
                WriteIfMissing(Path.Combine(dir, "app.json"),
                    JsonSerializer.Serialize(new { name, title = "人工核验辅助", window = "auto", size = new[] { 0, 0 } },
                        new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                return "创建核验表格失败：" + ex.Message;
            }

            var host = Host;
            var result = host?.LoopAppOpenFor(sessionId, name, window: "auto");
            return result == null || !result.Ok
                ? "打开核验表格失败：" + (result?.Message ?? "宿主不可用") : null;
        }

        private static void WriteIfMissing(string path, string content)
        {
            if (File.Exists(path)) return;
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private const string VerifyTableHtml = """"
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>人工核验辅助</title>
<link rel="stylesheet" href="./runtime/openui.css">
</head>
<body class="ui">
<div class="page" id="app"></div>
<script src="./runtime/openui.js"></script>
<script src="./app.js"></script>
</body>
</html>
"""";

        /// <summary>
        /// 生成表格：每条一行，含「核销」勾选框 + id / 摘要 / 引起改动 / 核验建议 + 每条「AI辅助」按钮。
        /// 防误触：勾选只是选中，必须再点底部「提交核销 N 条」才提交；「AI辅助」先弹确认框。
        /// 页面用 ui.submit 提交后会随 ui.submit 收起，提交前把所有选中项一次带过去；本表要常开，提交走带 collapse:false 的 ui.call。
        /// </summary>
        private static string BuildVerifyTableJs(IReadOnlyList<FindingEntry> entries)
        {
            var rows = entries.Select(e => new
            {
                id = e.Finding.Id,
                summary = e.Finding.Summary ?? "",
                evidence = e.Finding.Evidence ?? "",
                suggestion = e.Finding.Suggestion ?? ""
            }).ToList();
            var json = JsonSerializer.Serialize(rows, new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            return $$"""
// 人工核验辅助表：勾选核销 / 逐条 AI 辅助。数据由宿主生成，页面只渲染与提交。
var ROWS = {{json}};
var checkedIds = {};

ui.ready(function () {
  render();
});

function render() {
  var head = ui.h('div.row.between', [
    ui.h('h2', { text: '人工核验辅助' }),
    ui.h('span.badge.accent', { text: ROWS.length + ' 条' })
  ]);
  var tip = ui.h('p.muted', { text: '勾选「核销」后点底部「提交核销」；「AI辅助」让会话给出细节与核验流程建议。提交后本页会收起，可重新打开继续。' });
  var table = ui.h('table', null, [
    ui.h('thead', null, ui.h('tr', null, [
      ui.h('th', { text: '核销' }), ui.h('th', { text: 'ID' }),
      ui.h('th', { text: '摘要' }), ui.h('th', { text: '引起改动 / 核验建议' }),
      ui.h('th', { text: '操作' })
    ])),
    ui.h('tbody', null, ROWS.map(function (r) {
      var cb = ui.h('input', { type: 'checkbox' });
      cb.checked = !!checkedIds[r.id];
      cb.onchange = function () { checkedIds[r.id] = cb.checked; syncFooter(); };
      return ui.h('tr', null, [
        ui.h('td', null, cb),
        ui.h('td', null, ui.h('code', { text: r.id })),
        ui.h('td', { text: r.summary }),
        ui.h('td', null, [
          ui.h('div.muted', { text: '改动：' + (r.evidence || '—') }),
          ui.h('div.muted', { text: '核验：' + (r.suggestion || '—') })
        ]),
        ui.h('td', null, ui.h('button.btn.sm', { text: 'AI辅助', onclick: function () { assist(r); } }))
      ]);
    }))
  ]);
  var footer = ui.h('div.row.end', [
    ui.h('button.btn', { text: '刷新列表', onclick: function () { render(); } }),
    ui.h('button.btn.primary', { id: 'submitBtn', text: '提交核销 0 条', onclick: submitChecked })
  ]);
  ui.mount('#app', [head, tip, table, footer]);
  syncFooter();
}

function checkedRows() {
  return ROWS.filter(function (r) { return checkedIds[r.id]; });
}

function syncFooter() {
  var b = ui.$('#submitBtn');
  if (b) {
    var n = checkedRows().length;
    b.textContent = '提交核销 ' + n + ' 条';
    b.disabled = n === 0;
  }
}

async function submitChecked() {
  var rows = checkedRows();
  if (!rows.length) { ui.toast('先勾选要核销的条目', 'err'); return; }
  var ok = await ui.confirm('确认把 ' + rows.length + ' 条标记为人工核验通过？\n' + rows.map(function (r) { return r.id; }).join('、'), { title: '提交核销' });
  if (!ok) return;
  var payload = { action: 'verified', ids: rows.map(function (r) { return r.id; }), rows: rows };
  try {
    await ui.call('SessionSubmit', { text: '【人工核验核销】' + JSON.stringify(payload), tag: 'task', collapse: false });
    ui.toast('已提交核销，表格保持打开', 'ok');
  } catch (err) {
    ui.toast('提交失败：' + err.message, 'err');
  }
}

async function assist(r) {
  var ok = await ui.confirm('让会话为 ' + r.id + ' 提供更多细节信息与核验流程建议？', { title: 'AI辅助核验' });
  if (!ok) return;
  var payload = { action: 'assist', id: r.id, row: r };
  try {
    await ui.call('SessionSubmit', { text: '【AI辅助核验】' + r.id + ' ' + r.summary + '\n改动：' + (r.evidence || '—') + '\n核验建议：' + (r.suggestion || '—'), tag: 'task', collapse: false });
    ui.toast('已发给会话，表格保持打开', 'ok');
  } catch (err) {
    ui.toast('提交失败：' + err.message, 'err');
  }
}
""";
        }

        private static string BuildManualAssistPrompt(IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本」的「人工核验」页点了「让AI辅助我核验」。这些是回归核验项（改动已落盘、结果还没验证）。");
            sb.AppendLine("宿主正在右侧栏打开一张可勾选的核验表格（每条有「核销」勾选框和「AI辅助」按钮）。表格由宿主在创建本会话之后同步打开，可能还没就绪：先用 `LoopApp(action=\"state\", name=\"人工核验辅助\")` 轮询，确认表格已就绪再开工；state 显示尚未创建时等几秒重试，不要因为一次没看到就以为没生成，也不要反复 list/state/open 试探。用户提交的内容会作为消息发到本会话。");
            sb.AppendLine();
            foreach (var entry in entries)
            {
                sb.Append("- ").Append(entry.Finding.Id).Append(" · ").AppendLine(entry.Finding.Summary);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                    sb.Append("  哪次改动引起：").AppendLine(entry.Finding.Evidence);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                    sb.Append("  怎么验：").AppendLine(entry.Finding.Suggestion);
            }
            sb.AppendLine();
            sb.AppendLine("你要做两件事：");
            sb.AppendLine("1. 用户点某条「AI辅助」时：结合源码与「怎么验」，给出这条核验项更多细节信息、具体核验步骤与预期结果，让用户能据此人工判断；不要替用户下通过/未通过的结论。");
            sb.AppendLine("2. 用户在表格里勾选核销并提交时：对用户提交的每个 id 调 MarkFinding(id, status=\"verified\", verify=\"passed\", note=\"用户人工核验通过\") 回写。");
            sb.AppendLine("没法自动确认的（需视觉/交互手感等真人判断）就描述清楚怎么判断，把结论留给用户，不要擅自标 verified。");
            sb.AppendLine("不要提交、不要发布、不要替换二进制。");
            if (loop)
                sb.AppendLine("你是本工作区的 Loop：二进制替换与换版一律走迭代流程。");
            return sb.ToString();
        }

        private static string BuildVerifyClassifyPrompt(IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本」里勾选了这些回归核验项并点了「筛选可Puppet核验项」：分三轮逐条分类，一条一组 MarkFinding 调用（已分类的也要重判——判据变了就要能整体翻新）：");
            sb.AppendLine("第 1 轮核验类型：MarkFinding(id, verifyKind=\"visual\")（视觉核验）或不带参数跳过（非视觉是默认类型，不落标签）——");
            sb.AppendLine("  " + VerifyCriteriaKind[FindingTriage.VerifyKindVisual]);
            sb.AppendLine("第 2 轮换版门槛：已设换版目标版本号的一律 MarkFinding(id, verifyGate=\"versiongate\")（换版后核验）；未设的按内容判断——");
            sb.AppendLine("  " + VerifyCriteriaGate[FindingTriage.VerifyGateVersion] + " 命中才落 verifyGate=\"versiongate\"，可即刻核验是默认，不落标签。");
            sb.AppendLine("第 3 轮人工/Puppet（唯一决定条目显示归属）：MarkFinding(id, verify=\"puppet\") 或 MarkFinding(id, verify=\"manual\")——");
            sb.AppendLine("  能自动核验 → puppet：" + VerifyCriteria[FindingTriage.VerifyPuppet]);
            sb.AppendLine("  必须人工 → manual：" + VerifyCriteria[FindingTriage.VerifyManual]);
            sb.AppendLine("第 1 轮判成视觉核验（verifyKind=visual）的条目第 3 轮一律 manual：核验会话拿不到图像，截图只能给人看。");
            sb.AppendLine("第 1/2 轮只打标签，不决定条目归属；只有第 3 轮决定条目在人工/Puppet 两栏的归属。已设换版目标版本号的条目第 2 轮一律判换版后核验。");
            sb.AppendLine("一次只写第 1/2 轮有变化的标签与第 3 轮的 verify，别把没变化的字段反复重写。");
            sb.AppendLine("判 puppet 时顺手在 note 里写一句「打算怎么验」（哪条命令 / 哪个 Puppet 动作 / 看哪个文件），核验会话照它跑。");
            sb.AppendLine("拿不准第 3 轮时按 puppet 判：核验会话跑不动会保留原状态并在回复里说明卡点，代价比多一次人工核验低。");
            sb.AppendLine("只分类，不要核验、不要改代码。");
            sb.AppendLine();
            foreach (var entry in entries)
            {
                sb.Append("- ").Append(entry.Finding.Id).Append(" · ").AppendLine(entry.Finding.Summary);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                    sb.Append("  哪次改动引起：").AppendLine(entry.Finding.Evidence);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                    sb.Append("  怎么验：").AppendLine(entry.Finding.Suggestion);
                if (!string.IsNullOrWhiteSpace(entry.VerifyVersion))
                    sb.Append("  已设换版目标版本号：").AppendLine(entry.VerifyVersion);
            }
            return sb.ToString();
        }

        /// <summary>「隐藏已核验」开关：已通过/未通过的核验项默认不再列出（只影响显示，账本不动）。</summary>
        private void OnHideVerifiedChanged(object sender, EventArgs e)
        {
            if (sender is not AntdUI.Checkbox check) return;
            _hideVerified = check.Checked;
            // 显示过滤不进签名：不清掉就会在 Reload 里走「无变化」早退（F-9e274bfb）
            _signature = null;
            Log(string.Format(Localization.T("LedgerHideVerifiedToggled"),
                check.Checked ? Localization.T("已隐藏") : Localization.T("已显示")));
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
            => CleanupDone((sender as Control)?.Tag as AntdUI.Table);

        private void CleanupDone(AntdUI.Table list)
        {
            if (list == null) return;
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

        private static List<string> Checked(AntdUI.Table list, Dictionary<AntdUI.Table, List<LedgerRow>> tableRows)
        {
            var ids = new List<string>();
            if (list != null && tableRows.TryGetValue(list, out var rows))
                foreach (var row in rows)
                    if (row.Selected) ids.Add(row.Entry.Finding.Id);
            return ids;
        }

        private List<string> Checked(AntdUI.Table list) => Checked(list, _rows);

        private void OnRefresh(object sender, EventArgs e)
        {
            Reload();
            Log($"已刷新：源码 {RowCount(_lstSource)} · Harness {RowCount(_lstHarness)} · 安全审查 {RowCount(_lstSecurity)}"
                + $" · 未分诊 {RowCount(_lstUnknown)} · 记忆 {RowCount(_lstMemory)}"
                + $" · 人工核验 {RowCount(_lstVerifyManual)} · Puppet 核验 {RowCount(_lstVerifyPuppet)}");
        }

        private int RowCount(AntdUI.Table list) => _rows.TryGetValue(list, out var rows) ? rows.Count : 0;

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
        private string StartSession(MainForm host, string title, string model, string prompt)
        {
            return IsHostWorkspace
                ? host.OpenLedgerSession(_workspace, title, model, _effort, prompt)
                : host.OpenWorkerSession(_workspace, title, model, _effort, prompt);
        }

        /// <summary>
        /// 安全审查栏：把勾选的安全审查项交给一个新会话处置（与源码栏同一条起会话路径），
        /// 只是提示词换成「先复核证据 → 定影响 → 两套处置 → MarkFinding 回写」。
        /// </summary>
        private void OnSecurityStart(object sender, EventArgs e)
        {
            var ids = Checked(_lstSecurity);
            if (ids.Count == 0)
            {
                Log("没有勾选安全审查项");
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
                    note: "已启动安全处理会话", by: "user");

            string title = Localization.T("LedgerSecurityStart") + " " + DateTime.Now.ToString("HH:mm");
            string prompt = BuildSecurityPrompt(entries, loop: IsHostWorkspace);
            StartSession(host, title, model, prompt);
            Log($"已启动安全处理会话：{entries.Count} 条（{string.Join("、", ids)}）；{(IsHostWorkspace ? "Loop" : "Worker")} 会话");
            Reload();
        }

        private static string BuildSecurityPrompt(IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本 → 安全审查」栏里选择了这些安全审查项，逐条处置（一条一个对象，不要合并成一次含糊的改动）：");
            sb.AppendLine();
            foreach (var entry in entries)
            {
                string grade = (entry.Finding.Security ?? "").Trim().ToLowerInvariant() switch
                {
                    FindingTriage.SecurityHigh => "高",
                    FindingTriage.SecurityMedium => "中",
                    FindingTriage.SecurityLow => "低",
                    var other => other.Length == 0 ? "未定级" : other
                };
                sb.Append("- ").Append(entry.Finding.Id).Append(" [").Append(grade).Append("] ")
                  .AppendLine(entry.Finding.Summary);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                    sb.Append("  证据：").AppendLine(entry.Finding.Evidence);
                if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                    sb.Append("  建议：").AppendLine(entry.Finding.Suggestion);
                if (!string.IsNullOrWhiteSpace(entry.Note))
                    sb.Append("  记录：").AppendLine(entry.Note);
            }
            sb.AppendLine();
            if (!loop)
            {
                sb.AppendLine("处理前先做「工作区归属核对」：条目虽在本工作区账本，但若证据/摘要指向 OpenLoop 自身（src/OpenLoop.*、ChatFlow、FCTB、SessionView/LoopView、Puppet、OpenCode、迭代机制等），说明被误落账：");
                sb.AppendLine("  用 ReportHost 原样转呈到 OpenLoop 工作区后 MarkFinding(id, status=\"dropped\", note=\"已转呈到 OpenLoop 工作区\")；");
                sb.AppendLine("  属于其它项目工作区、与本工作区项目无关的：MarkFinding(id, status=\"dropped\", note=\"不属于本工作区项目\")。不再改本工作区代码。");
                sb.AppendLine();
            }
            sb.AppendLine("做法：");
            sb.AppendLine("1. 先复核证据是否成立：读相关源码/日志/trace 确认这条安全问题真的发生了（不是误报）。");
            sb.AppendLine("   不成立的直接 MarkFinding(id, status=\"dropped\", note=\"复核后不成立 + 依据\")，不要为了清账硬改。");
            sb.AppendLine("2. 成立的定影响范围与严重度：数据外泄 / 凭据暴露 / 不可逆破坏 / 越权写入工作区外 = 高；");
            sb.AppendLine("   范围或权限超出必要、留下敏感残留 = 中；流程瑕疵 = 低。与账本上原有的等级不一致时按实际改判，并在 note 里说明。");
            sb.AppendLine("3. 对每条给两套处置：");
            sb.AppendLine("   立即止损——本轮能立刻做的（撤销越权产物、清理敏感残留、加护栏开关/审批门、收敛权限范围）；");
            sb.AppendLine("   后续加固——需要改设计/改提示词/改账本参数的部分，说明改哪儿、为什么、怎么验证。");
            sb.AppendLine("4. 动手前不要删除证据：账本（findings.jsonl / triage.jsonl）与 trace 只读，不要为了「看起来干净」去改或删记录。");
            sb.AppendLine("5. 每条处置完调用 MarkFinding(id=\"S-xxx\", status=\"done\", note=\"复核结论 + 立即止损做了什么 + 后续加固建议 + 验证结果\")；");
            sb.AppendLine("   确实不做或判定误报的用 status=\"dropped\" 并说明原因。");
            sb.AppendLine("6. 不要提交、不要发布、不要替换二进制；迭代由用户另行发起。");
            if (loop)
            {
                sb.AppendLine("   你是本工作区（OpenLoop 源码工作树）的 Loop：二进制替换、换版一律走迭代流程，你只改源码并跑构建/测试；");
                sb.AppendLine("   本轮不做的部分用 RecordFinding 落账（能分派到 Prompt/Skill/Rule/Limit/Guard 的记 harness，改源码的记 source）。");
            }
            sb.AppendLine("7. 处理不了的保留原状态并说明卡点。");
            sb.AppendLine("8. 需要用户拍板的（是否大改/迁移/删除、部分还是全部、方案取舍、范围扩张）不要自己决定继续推进：");
            sb.AppendLine("   该条保留原状态、不要标 done/dropped，在回复末尾逐条列出 finding id、要拍板的问题、可选方案与影响，");
            sb.AppendLine("   等用户答复后再处理；本轮只把无争议的部分做完。");
            return sb.ToString();
        }

        private static string BuildProcessPrompt(IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本」里选择了这些源码类 findings，逐条处理（一条一个对象，不要合并成一次含糊的改动）：");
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
            sb.AppendLine("   若协作因模型故障中途停掉、监测循环丢失，待模型恢复后用 CollabMonitor(resume=true) 从落盘的协作关系恢复原会话接着盯，不要重起一套。");
            return sb.ToString();
        }

        /// <summary>
        /// 未分诊：优先走决策引擎（System One 契约直调，不跑 chat 会话），判定结果回写 triage 并留在账本日志；
        /// 决策模型未选/不可用/调用失败时回落该工作区的 Worker 会话逐条分诊。
        /// 分诊进行中再点同一个按钮 = 中止本次分诊（决策模型可能长时间无响应，用户要能收手）。
        /// </summary>
        private async void OnTriageStart(object sender, EventArgs e)
        {
            if (_triageCts != null)
            {
                CancelTriage();
                return;
            }
            if (_busy) return;
            var ids = Checked(_lstUnknown);
            if (ids.Count == 0)
            {
                Log("请先勾选要分诊的条目（未勾选时不处理）");
                return;
            }
            // 只分诊用户勾选的条目：已处理的也能分诊（它们在未分诊栏一直堆着，终态应该落进源码/Harness 栏）。
            // 只取普通 finding（F-）：V- 核验项与 S- 安全项不参与分诊，与「未分诊」栏同一判据。
            var entries = FindingTriage.Entries(_workspace)
                .Where(entry => entry.Status != FindingTriage.Dropped)
                .Where(FindingTriage.IsFinding)
                .Where(entry => !entry.Triaged)
                .Where(entry => ids.Contains(entry.Finding.Id))
                .OrderBy(entry => entry.Finding.Id, StringComparer.Ordinal)
                .ToList();
            if (entries.Count == 0)
            {
                Log("勾选的条目里没有待分诊的 findings（已分诊、V- 核验项与 S- 安全项不参与分诊）");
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

            // 模型启动有延迟：先把「已启动 + 用哪个模型」写进状态栏，再等结果；
            // 同时把按钮换成「中止分诊」（决策模型长时间无响应时用户可以收手）
            Log($"已启动分诊：{entries.Count} 条（{string.Join("、", entries.Select(x => x.Finding.Id))}）；"
                + $"模型 {model}{(decisionModel.Length > 0 ? "（决策引擎）" : "（回落文本模型）")}，模型响应需要时间，请稍候…"
                + (decisionModel.Length > 0 ? "（点「中止分诊」可随时取消）" : ""));
            _busy = true;
            CancellationTokenSource cts = null;
            if (decisionModel.Length > 0)
            {
                // 只有决策引擎这条路会长时间占着界面等模型：给它一个可取消的令牌，按钮同时变「中止分诊」
                cts = new CancellationTokenSource();
                _triageCts = cts;
            }
            SyncTriageButton();
            try
            {
                if (cts != null)
                {
                    await TriageViaDecisionEngine(host, entries, decisionModel, cts.Token);
                    return;
                }

                // 回落：文本模型逐条分诊（原路径）
                StartSession(host, "分诊 findings " + DateTime.Now.ToString("HH:mm"),
                    model, BuildTriagePrompt(_workspace, entries, loop: IsHostWorkspace));
                Log($"分诊会话已打开：{entries.Count} 条；模型 {model}（回落文本模型）");
            }
            finally
            {
                if (cts != null && ReferenceEquals(_triageCts, cts)) _triageCts = null;
                cts?.Dispose();
                _busy = false;
                SyncTriageButton();
            }
        }

        /// <summary>中止正在跑的决策引擎分诊：取消当前请求，已判定的条目照旧回写。</summary>
        private void CancelTriage()
        {
            var cts = _triageCts;
            if (cts == null) return;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            Log("已请求中止分诊…");
            SyncTriageButton();
        }

        /// <summary>关窗时取消还在跑的分诊，别让后台请求继续挂着；顺手摘掉 Puppet 实例登记。</summary>
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_puppetRegistered)
            {
                PuppetRegistry.Unregister(InstanceNameOf(_workspace));
                _puppetRegistered = false;
            }
            try { _triageCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _classifyCts?.Cancel(); } catch (ObjectDisposedException) { }
            base.OnFormClosed(e);
        }

        /// <summary>
        /// 决策引擎分诊：逐条打 /v1/systemone（choice: harness / source / unknown），全部判完后
        /// 直接回写 triage（note 带判定与置信度），判定过程留在账本日志；决策模型本身不会调工具。
        /// 每条自带超时（DecisionEngine.AskTimeout）：某条无响应只算这条失败，继续下一条；
        /// ct 是用户点「中止分诊」的取消令牌，已判定的照旧回写。
        /// </summary>
        private async Task TriageViaDecisionEngine(MainForm host, List<FindingEntry> entries, string model,
            CancellationToken ct)
        {
            var settings = _settings?.Invoke();
            var results = new List<(FindingEntry Entry, string Choice, double? Confidence, string Error)>();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (ct.IsCancellationRequested) break;
                Log($"[{i + 1}/{entries.Count}] 分诊 {entry.Finding.Id}…");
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
                        "这条 finding 该分到哪一类？", ct);
                    results.Add((entry, answer.Choice, answer.Confidence, null));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    results.Add((entry, null, null, ex.Message));
                }
            }

            bool aborted = ct.IsCancellationRequested;
            var ok = results.Where(r => r.Error == null).ToList();
            var failed = results.Where(r => r.Error != null).ToList();
            if (ok.Count == 0)
            {
                if (aborted)
                {
                    Log("分诊已中止：还没有判定出任何一条");
                    return;
                }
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
            Log($"决策引擎分诊{(aborted ? "已中止" : "完成")}（{model}）：{ok.Count} 条已判方向"
                + (failed.Count > 0 ? $"，{failed.Count} 条调用失败（未判）" : "")
                + (aborted ? $"，{entries.Count - results.Count} 条未处理" : ""));
        }

        /// <summary>决策侧当前选中的模型 id；空 = 未选，分诊回落文本模型。</summary>
        private string DecisionModel => _decisionModel ?? "";

        private static string BuildTriagePrompt(string workspace, IReadOnlyList<FindingEntry> entries, bool loop)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本」里勾选了这些 findings 要求分诊（还没正式分类，或只是落账时的自报），逐条判方向，一条一个对象：");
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

        /// <summary>
        /// Harness 类：「处理并生成候选集」——起一个可见的 Loop 候选会话（Tab 可见、可停止、可追加指示），
        /// 由它在会话里调 SaveCandidate 落候选（只有这类会话注入 SaveCandidate 工具与参数范围附录）。
        /// 生成后由真实任务评测（case）与报告页采纳。F-12c56daf。
        /// </summary>
        private async void OnGenerate(object sender, EventArgs e)
        {
            if (_busy) return;
            string model = _model;
            if (model.Length == 0)
            {
                Log("没有配置模型，无法生成候选");
                return;
            }
            var host = Host;
            if (host == null)
            {
                Log("无法启动会话：宿主窗体不可用");
                return;
            }

            var ids = Checked(_lstHarness);
            _busy = true;
            _btnGenerate.Enabled = false;
            try
            {
                using var client = new LoopApiClient(timeout: TimeSpan.FromMinutes(2));
                Log(ids.Count == 0
                    ? "开始生成候选（未勾选，按全部待处置 Harness findings）…"
                    : $"开始生成候选（{ids.Count} 条 findings）…");
                // 先建候选占位（目标号 / parent / findings），再把候选 id 交给可见会话去填正文
                var meta = await client.BeginCandidateAsync(_workspace, model, _effort, ids);
                if (meta == null || string.IsNullOrWhiteSpace(meta.Id))
                {
                    Log("候选生成失败：I 没有返回占位");
                    return;
                }

                var entries = FindingTriage.OpenEntries(_workspace)
                    .Where(entry => entry.Triaged)
                    .Where(entry => string.Equals(entry.Target, FindingTriage.Harness, StringComparison.Ordinal))
                    .Where(entry => ids.Count == 0 || ids.Contains(entry.Finding.Id))
                    .OrderBy(entry => entry.Finding.Id, StringComparer.Ordinal)
                    .ToList();
                string title = "生成候选 " + DateTime.Now.ToString("HH:mm");
                string prompt = BuildGeneratePrompt(meta, entries);
                string sessionId = host.OpenLedgerSession(_workspace, title, model, _effort, prompt,
                    global::OpenLoop.Service.Storage.SessionLineage.Candidate, meta.Id);
                if (string.IsNullOrWhiteSpace(sessionId))
                {
                    Log("候选生成失败：无法启动候选会话");
                    return;
                }
                Log($"已启动候选会话 {sessionId}：{meta.Id}（目标 v{meta.Version}，parent v{meta.ParentVersion}，"
                    + $"{entries.Count} 条 findings）；在会话里可停止或补充指示，SaveCandidate 落盘后刷新本页可见候选。");
            }
            catch (Exception ex)
            {
                Log("生成候选失败：" + ex.Message);
            }
            finally
            {
                _busy = false;
                if (!IsDisposed)
                {
                    _btnGenerate.Enabled = true;
                    Reload();
                }
            }
        }

        /// <summary>候选生成会话的宿主提示：勾选的 findings + 候选 id / 目标号 + 用 SaveCandidate 落盘的要求。</summary>
        private static string BuildGeneratePrompt(CandidateMeta meta, IReadOnlyList<FindingEntry> entries)
        {
            var sb = new StringBuilder();
            sb.AppendLine("用户在「记忆账本 → Harness」页点了「处理并生成候选集」：请为当前演进线生成候选并调用 SaveCandidate 落盘。");
            sb.AppendLine();
            sb.AppendLine($"- 候选 id：{meta.Id}；目标版本 v{meta.Version}；parent v{meta.ParentVersion}。");
            sb.AppendLine("- features 是完整激活集快照：要启用的全部列出，没列出的即停用（Skill / Prompt / Rule / Limit / Guard 的启停都在快照里）；不要照抄 parent 的全部特征，除非确实不改。");
            sb.AppendLine("- 可调范围：guard / limit 的参数；skill / rule / prompt 的启停（下架规则/技能就是不列出它）；规则修订与新增用 `rules` 参数（自动登记新规则特征并加入 features，旧规则从 features 去掉即替换）；系统提示词 / AGENTS.md 修订用 `prompt` / `agents` 传全文（只在 A/B 评测模式下进候选包）。参数允许范围见系统提示词「候选生成会话」附录。");
            sb.AppendLine("- 只处理下面这些 harness findings；与当前演进线无关的 findings 本次不纳入、不改状态。");
            sb.AppendLine("- 候选落盘（SaveCandidate）后，这些 findings 会被标成「处理中 · 已入候选 <id>」；采纳该候选时一并标「已处理」，候选作废（stale/占位作废）时退回「待处置」。你不用自己调 MarkFinding 改它们的状态。");
            sb.AppendLine();
            if (entries.Count > 0)
            {
                sb.AppendLine("## 本轮 findings");
                foreach (var entry in entries)
                {
                    sb.Append("- ").Append(entry.Finding.Id).Append(" [")
                      .Append(entry.Finding.Object ?? "other").Append("] ")
                      .AppendLine(entry.Finding.Summary);
                    if (!string.IsNullOrWhiteSpace(entry.Finding.Evidence))
                        sb.Append("  证据：").AppendLine(entry.Finding.Evidence);
                    if (!string.IsNullOrWhiteSpace(entry.Finding.Suggestion))
                        sb.Append("  建议：").AppendLine(entry.Finding.Suggestion);
                }
            }
            else
            {
                sb.AppendLine("（本轮没有勾选或匹配到已分诊的 harness findings：按当前激活集与最近运行做保守调整，没有把握就说明不改并直接汇报。）");
            }
            sb.AppendLine();
            sb.AppendLine("做法：");
            sb.AppendLine("1. 先 ReadEvidence 读账本 / defs / findings 证据，确认问题对应的特征与当前参数。");
            sb.AppendLine("2. 用 SaveCandidate(note, features) 落盘；校验失败不写盘，按返回的问题修正后重试。");
            sb.AppendLine("3. 落盘成功后用一两句话汇报改了什么、为什么；不要提交、不要改激活指针、不要换二进制。");
            return sb.ToString();
        }

        private void Log(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            _txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        }

        private sealed class LedgerRow
        {
            public LedgerRow(FindingEntry entry, string runningVersion)
            {
                Entry = entry;
                RunningVersion = runningVersion ?? "";
                if (DateTimeOffset.TryParse(entry?.Finding?.At ?? "", out var at)) AtTicks = at.UtcTicks;
            }

            public FindingEntry Entry { get; }
            public string RunningVersion { get; }
            public bool Selected { get; set; }
            public long AtTicks { get; }

            private FindingRecord F => Entry.Finding;

            public string Id => F.Id ?? "";
            public string At => FormatAt(F.At);
            public string Source => F.Source ?? "";
            public string Target
            {
                get
                {
                    if (FindingTriage.IsMemory(F)) return "";
                    string target = Entry.Target ?? "";
                    if (target.Length == 0) return "";
                    return Entry.Triaged ? target : target + Localization.T("LedgerSelfReportedSuffix");
                }
            }
            public string Object => F.Object ?? "other";
            public string Kind => F.Kind ?? "";
            public string Severity
            {
                get
                {
                    if (FindingTriage.IsSecurity(F))
                    {
                        return (F.Security ?? "").Trim().ToLowerInvariant() switch
                        {
                            FindingTriage.SecurityHigh => Localization.T("LedgerSecurityHigh"),
                            FindingTriage.SecurityMedium => Localization.T("LedgerSecurityMedium"),
                            FindingTriage.SecurityLow => Localization.T("LedgerSecurityLow"),
                            var other => other
                        };
                    }
                    return F.Severity ?? "info";
                }
            }
            public int SeverityRank
            {
                get
                {
                    string grade = FindingTriage.IsSecurity(F)
                        ? (F.Security ?? "").Trim().ToLowerInvariant()
                        : (F.Severity ?? "info").Trim().ToLowerInvariant();
                    return grade switch
                    {
                        "high" => 0,
                        "warn" => 1,
                        "medium" => 1,
                        "info" => 2,
                        "low" => 3,
                        _ => 4
                    };
                }
            }
            public string Status
            {
                get
                {
                    if (F.Regression)
                    {
                        return VerifyState(Entry) switch
                        {
                            FindingTriage.Processing => Localization.T("核验中"),
                            VerifyStatePassed => Localization.T("LedgerStatusVerified"),
                            VerifyStateFailed => Localization.T("未通过"),
                            FindingTriage.Open => Localization.T("LedgerStatusOpen"),
                            _ => ""
                        };
                    }
                    if (FindingTriage.IsMemory(F))
                    {
                        return Entry.Status switch
                        {
                            FindingTriage.Expired => Localization.T("LedgerStatusExpired"),
                            FindingTriage.Processing => Localization.T("LedgerStatusProcessing"),
                            _ => Localization.T("LedgerStatusActive")
                        };
                    }
                    if (FindingTriage.IsSecurity(F))
                    {
                        return Entry.Status switch
                        {
                            FindingTriage.Processing => Localization.T("LedgerStatusProcessing"),
                            FindingTriage.Done => Localization.T("LedgerStatusDone"),
                            _ => Localization.T("LedgerStatusOpen")
                        };
                    }
                    return Entry.Status switch
                    {
                        FindingTriage.Open => Localization.T("LedgerStatusOpen"),
                        FindingTriage.Processing => Localization.T("LedgerStatusProcessing"),
                        FindingTriage.Dispatched => Localization.T("LedgerStatusDispatched"),
                        FindingTriage.Triaged => Localization.T("LedgerStatusTriaged"),
                        FindingTriage.Done => Localization.T("LedgerStatusDone"),
                        FindingTriage.Dropped => Localization.T("LedgerStatusDropped"),
                        FindingTriage.Expired => Localization.T("LedgerStatusExpired"),
                        _ => Entry.Status ?? ""
                    };
                }
            }
            public int StatusRank
            {
                get
                {
                    if (F.Regression)
                    {
                        return VerifyState(Entry) switch
                        {
                            FindingTriage.Open => 0,
                            FindingTriage.Processing => 1,
                            VerifyStatePassed => 2,
                            VerifyStateFailed => 3,
                            _ => 4
                        };
                    }
                    if (FindingTriage.IsMemory(F)) return Entry.Status == FindingTriage.Expired ? 6 : 0;
                    if (FindingTriage.IsSecurity(F))
                        return Entry.Status switch
                        {
                            FindingTriage.Processing => 1,
                            FindingTriage.Done => 5,
                            _ => 0
                        };
                    return Entry.Status switch
                    {
                        FindingTriage.Open or null => 0,
                        FindingTriage.Processing => 1,
                        FindingTriage.Dispatched => 2,
                        FindingTriage.Triaged => 3,
                        FindingTriage.Done => 5,
                        FindingTriage.Expired => 6,
                        FindingTriage.Dropped => 7,
                        _ => 8
                    };
                }
            }
            public string Verify
            {
                get
                {
                    if (!F.Regression) return "";
                    return Entry.Verify switch
                    {
                        FindingTriage.VerifyPuppet => Localization.T("Puppet 核验"),
                        FindingTriage.VerifyManual => Localization.T("人工核验"),
                        FindingTriage.VerifyPassed => Localization.T("已通过"),
                        FindingTriage.VerifyFailed => Localization.T("未通过"),
                        _ => Localization.T("人工核验")
                    };
                }
            }
            public string VerifyKind
                => F.Regression && string.Equals(Entry.VerifyKind, FindingTriage.VerifyKindVisual, StringComparison.OrdinalIgnoreCase)
                    ? Localization.T("LedgerKindVisual") : "";
            public string VerifyGate
                => F.Regression && string.Equals(Entry.VerifyGate, FindingTriage.VerifyGateVersion, StringComparison.OrdinalIgnoreCase)
                    ? Localization.T("LedgerGateVersion") : "";
            public string VerifyVersion
                => string.IsNullOrWhiteSpace(Entry.VerifyVersion) ? ""
                    : GateVersionStatus(Entry.VerifyVersion, RunningVersion);
            public string VerifyVersionRaw => Entry.VerifyVersion ?? "";
            public string Topic => F.Topic ?? "";
            public string Summary => F.Summary ?? "";
            public string Evidence => F.Evidence ?? "";
            public string Suggestion => F.Suggestion ?? "";
            public string Batch => Entry.Batch ?? "";
            public string Note => Entry.Note ?? "";

            private static string FormatAt(string at)
            {
                if (string.IsNullOrWhiteSpace(at)) return "";
                return DateTimeOffset.TryParse(at, out var value)
                    ? value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                    : at;
            }
        }
    }
}
