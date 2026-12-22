using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using Puppet.Core;
using Puppet.Core.AppAgent;

namespace OpenLoop.App
{
    /// <summary>设置页里技能列表的一行（Table 按属性名取值，On 由 Render 画成徽标）。</summary>
    internal sealed record SkillRow(string Name, string Description, bool On, string From, SkillInfo Skill = null);

    /// <summary>技能页头的工作区下拉项：显示可读名（WorkspaceNames），Path 是完整工作区路径。</summary>
    internal sealed record SkillWorkspaceChoice(string Path, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>设置页工具页「token 节省统计」的会话下拉项：Tag 用工作区（统计文件按工作区分），显示用标题。</summary>
    internal sealed record StatsSessionOption(string Title, string Workspace);

    internal sealed partial class SettingsForm : Form, IPuppet
    {
        [PuppetIgnore] string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        [PuppetIgnore] Common.Logging.ILog IPuppet.AgentLog => AppLog.Log;

        /// <summary>实例名带工作区可读名（同 LedgerForm）；设置窗口通常不带工作区，退化成 SettingsForm。</summary>
        string IPuppet.AgentInstanceName => string.IsNullOrWhiteSpace(_workspace)
            ? "SettingsForm"
            : "SettingsForm-" + WorkspaceNames.NameOf(_workspace, null);

        private bool _puppetRegistered;

        /// <summary>显示时注册成独立 Puppet 实例（先例：IterationForm.OnShown）；CaptureAction 画的是本窗客户区。</summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_puppetRegistered) return;
            PuppetRegistry.Register(this);
            _puppetRegistered = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_puppetRegistered)
            {
                PuppetRegistry.Unregister(string.IsNullOrWhiteSpace(_workspace)
                    ? "SettingsForm"
                    : "SettingsForm-" + WorkspaceNames.NameOf(_workspace, null));
                _puppetRegistered = false;
            }
            base.OnFormClosed(e);
        }

        private readonly AppSettings _source;
        private readonly List<ProviderConfig> _providers = [];
        private readonly List<ProviderConfig> _pluginProviders = [];
        private readonly List<ProviderConfig> _builtinProviders = [];
        private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<SkillRow> _skillRows = [];
        private string _skillWorkspace;
        private int _skillLoad;
        private int _providerLoad;
        private bool _listing;
        private readonly Dictionary<string, ModelProps> _modelProps = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _workspace;
        private readonly bool _workspaceOnly;
        private readonly IReadOnlyList<StatsSessionOption> _statsSessions;
        private string _statsWorkspace;
        private ProviderConfig _loaded;
        private bool _filling;

        /// <summary>账本归 I：技能列表与启用/停用都走它的 API。</summary>
        private OpenLoop.Service.Web.LoopApiClient _loopClient;
        private OpenLoop.Service.Web.LoopApiClient Loop => _loopClient ??= new OpenLoop.Service.Web.LoopApiClient();

        /// <summary>读设置窗体当前 ExStyle（含 WS_EX_COMPOSITED 位），供运行时确认已不带窗口级合成。</summary>
        [PuppetAction(Desc = "读设置窗体当前扩展样式 ExStyle（含 WS_EX_COMPOSITED 位 0x2000000 即合成开）")]
        public long CompositedExStyle() => UiStyle.ExStyleOf(this);

        [PuppetAction(Desc = "读设置窗体 DWM cloak 状态（true=仍被遮住；正常显示后应为 false）")]
        public bool Cloaked() => UiStyle.IsCloaked(this);

        public SettingsForm(AppSettings source, string workspace = "",
            IReadOnlyList<StatsSessionOption> statsSessions = null, bool workspaceOnly = false)
        {
            _source = source ?? new AppSettings();
            _workspace = workspace ?? "";
            _workspaceOnly = workspaceOnly;
            _statsSessions = statsSessions ?? [];
            InitializeComponent();
            _selSkillScope.HandleCreated += (_, _) => FitSkillScope();
            // 同 MainForm（docs/DESIGN-CHATFLOW-FLICKER.md）：不设窗口级 WS_EX_COMPOSITED——会让 AntdUI.Table 等
            // 自绘列表滚动/重绘闪（同 ChatFlow），且运行时去位撤不掉合成态；显示瞬间的露白改由 DWM cloak 遮挡。
            UiStyle.CloakOnShow(this);
            BuildChannelRows();
            // 容器（TableLayoutPanel/FlowLayoutPanel/TabPage）默认是系统 Control 浅灰，不继承父色：
            // 深色主题下它先刷出来、随后才被子控件盖住，看起来就是 resize 闪白。建完动态控件立刻按父色铺一遍。
            UiStyle.InheritDefaultBackColor(this);
            Disposed += (_, _) => _loopClient?.Dispose();
            Disposed += (_, _) => OpenCodeHub.Changed -= OnBuiltinChanged;
            SelectTips.Bind(_tips, _cboLanguage, _cboTheme, _cboProvider);
            Icon = UiIcons.App;
            _colSkillOn.Render = (value, row, index) => SkillBadge(row as SkillRow);
            _tblSkills.DataSource = _skillRows;
            _skillWorkspace = _workspace;
            FillSkillWorkspaces();
            //没有工作区时先让「全局」可用，否则这个页什么都管不了
            _filling = true;
            try { _selSkillScope.SelectedValue = string.IsNullOrWhiteSpace(_workspace) ? SkillScopeGlobal : SkillScopeProject; }
            finally { _filling = false; }
            _ = LoadSkillsAsync();
            _ = LoadPluginsAsync();
            _ = LoadExtensionsAsync(OpenLoop.Core.Store.HarnessObjects.Hook);
            _ = LoadExtensionsAsync(OpenLoop.Core.Store.HarnessObjects.Mcp);

            foreach (var provider in _source.Providers ?? [])
                _providers.Add(Clone(provider));
            // 内置提供商（OpenCode / dsh）也列进来，只读展示；值直接取现成的 Hub，不落 settings.json
            RefreshBuiltinProviders();
            OpenCodeHub.Changed += OnBuiltinChanged;
            foreach (string id in _source.DisabledModels ?? [])
                if (!string.IsNullOrWhiteSpace(id)) _disabled.Add(id.Trim());
            foreach (var pair in _source.ModelProps ?? [])
                _modelProps[pair.Key] = new ModelProps
                {
                    Name = pair.Value?.Name ?? "",
                    ContextLimit = pair.Value?.ContextLimit ?? 0,
                    CallsPerMinute = pair.Value?.CallsPerMinute ?? 0,
                    Type = pair.Value?.Type ?? ""
                };

            _filling = true;
            _cboLanguage.SelectedValue = _source.Language ?? "";
            _cboTheme.SelectedValue = string.IsNullOrWhiteSpace(_source.Theme) ? "light" : _source.Theme;
            _cboFontScale.SelectedValue = string.Equals(_source.UiFontScale, "large", StringComparison.OrdinalIgnoreCase) ? "large" : "default";
            int idleMinutes = _source.IdleRecycleMinutes ?? 30;
            _cboIdleRecycle.SelectedValue = idleMinutes <= 0 ? 0 : idleMinutes <= 10 ? 5 : idleMinutes <= 20 ? 15 : 30;
            _switchFullAccess.Checked = _source.FullAccess;
            _switchAutoApprove.Checked = _source.AutoApprove;
            _cboWebFetch.SelectedValue = string.IsNullOrWhiteSpace(_source.WebFetchMode) ? "allow" : _source.WebFetchMode;
            _switchAgents.Checked = _source.UseAgentsMd;
            _switchReadFileBoost.Checked = _source.ReadFileBoost;
            _switchToolOutputCompress.Checked = _source.ToolOutputCompress;
            _switchThinking.Checked = _source.ThinkingExpandedByDefault;
            _cboStreamStyle.SelectedValue = string.IsNullOrWhiteSpace(_source.StreamStyle) ? "round" : _source.StreamStyle;
            _switchNarrow.Checked = _source.WideMode;
            _switchMarkdown.Checked = _source.MarkdownEnabled;
            _switchEnableFindings.Checked = _source.EnableFindings;
            _switchAutoEvolve.Checked = _source.AutoEvolve;
            _switchAutoIterate.Checked = _source.AutoIterate;
            _switchAutoVerify.Checked = _source.AutoVerify;
            _switchEnableCollab.Checked = _source.EnableCollab;
            _cboCollabPoll.SelectedValue = PollChoice(_source.CollabPollSeconds);
            _switchCollabReuse.Checked = _source.CollabReuseContext;
            _switchEnableOpenCodeTask.Checked = _source.EnableOpenCodeTask;
            _switchEnableDshTask.Checked = _source.EnableDshTask;
            _switchOutsideWrite.Checked = _source.AllowOutsideWorkspace;
            _switchSecurityReview.Checked = _source.SecurityReview;
            _switchDisableNativeShell.Checked = _source.DisableNativeShell;
            _txtOpenCodeUrl.Text = _source.OpenCodeUrl ?? "";
            _txtOpenCodePassword.Text = AppSettings.Unprotect(_source.OpenCodePasswordProtected);
            _txtOpenCodeFile.Text = _source.OpenCodeDiscoveryFile ?? "";
            _txtAcpAgents.Text = _source.AcpAgents is { Count: > 0 }
                ? AppSettings.FormatAcpAgents(_source.ResolveAcpAgents())
                : "";
            _filling = false;

            // Bot 形态只写工作区覆盖层：全局专属项在保存时会被白名单过滤掉（F-62b2c114），
            // 这里直接置灰并说明去哪改，而不是让用户改完保存却静默丢失。
            if (_workspaceOnly) ApplyWorkspaceOnlyGating();

            FillStatsSessions();

            // 安全开关联动：完全许可 ⊇ 自动审批 ⊇ 工作区外访问。打开上级时自动勾选并禁用下级，
            // 取消时恢复各自勾选前的状态（侧栏详情页的工作区开关不受影响，运行时是 OR）。
            _savedFull = _source.FullAccess;
            _savedAuto = _source.AutoApprove;
            _savedOutside = _source.AllowOutsideWorkspace;
            _switchFullAccess.CheckedChanged += OnApprovalToggled;
            _switchAutoApprove.CheckedChanged += OnApprovalToggled;
            _switchOutsideWrite.CheckedChanged += OnApprovalToggled;
            ApplyApprovalLinks();

            RefreshProviderCombo(_providers.FirstOrDefault());
            _loaded = _providers.FirstOrDefault();
            LoadProvider(_loaded);
            _ = LoadPluginProvidersAsync();
            // 打开设置页也顺手辨认一次决策模型（30 秒节流，已明确类型的模型会跳过）
            _ = DecisionEngine.DetectAsync(_source);
            // 统计常设在记，打开就能看到；若停在「工具」页，切页事件不会再触发，这里先加载一次
            OnSelectedTabChanged(this, EventArgs.Empty);
        }

        private bool _savedFull, _savedAuto, _savedOutside;

        private AntdUI.Input _txtOpenCodeUrl;
        private AntdUI.Input _txtOpenCodePassword;
        private AntdUI.Input _txtOpenCodeFile;
        private AntdUI.Input _txtAcpAgents;

        /// <summary>
        /// 模型页追加「OpenCode 兼容端点」与「外部 ACP agent 条目」两栏（设置键 OpenCodeUrl / OpenCodePasswordProtected /
        /// OpenCodeDiscoveryFile / AcpAgents）；控件在运行时挂到 _models 末尾，不改 Designer 布局。
        /// </summary>
        private void BuildChannelRows()
        {
            var box = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 4,
                Margin = new Padding(0),
                Padding = new Padding(0, 4, 0, 0)
            };
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 4; i++) box.RowStyles.Add(new RowStyle(SizeType.Percent, 25F));

            AntdUI.Label Label(string text) => new()
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Text = text,
                Font = new Font("Segoe UI", 9F),
                ForeColor = UiStyle.Text,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0)
            };
            AntdUI.Input Input(bool password = false, bool multiline = false) => new()
            {
                Dock = DockStyle.Fill,
                Radius = 8,
                UseSystemPasswordChar = password,
                Multiline = multiline,
                Margin = new Padding(0, 4, 8, 4)
            };

            _txtOpenCodeUrl = Input();
            _txtOpenCodePassword = Input(password: true);
            _txtOpenCodeFile = Input();
            _txtAcpAgents = Input(multiline: true);

            string acpHint = "每行：name | command args | modelPrefix（空 = 沿用旧 dsh 配置）";

            box.Controls.Add(Label("OpenCode 兼容端点"), 0, 0);
            box.Controls.Add(_txtOpenCodeUrl, 1, 0);
            box.Controls.Add(Label("OpenCode 密码"), 0, 1);
            box.Controls.Add(_txtOpenCodePassword, 1, 1);
            box.Controls.Add(Label("OpenCode 发现文件"), 0, 2);
            box.Controls.Add(_txtOpenCodeFile, 1, 2);
            box.Controls.Add(Label("ACP agent 条目"), 0, 3);
            box.Controls.Add(_txtAcpAgents, 1, 3);

            _tips?.SetToolTip(_txtOpenCodeUrl, "OpenCode 兼容端点的 URL（如 http://127.0.0.1:4873）；空 = 按发现链找 service.json");
            _tips?.SetToolTip(_txtOpenCodePassword, "端点 Basic 密码（DPAPI 保护保存）；可留空");
            _tips?.SetToolTip(_txtOpenCodeFile, "discovery/service.json 的路径；空 = 默认发现链（~/.local/state/opencode/service.json 等）");
            _tips?.SetToolTip(_txtAcpAgents, acpHint);

            _models.RowCount += 1;
            _models.RowStyles.Add(new RowStyle(SizeType.Absolute, 150F));
            _models.Controls.Add(box, 0, _models.RowCount - 1);
            _models.SetColumnSpan(box, 3);
        }

        /// <summary>
        /// 安全回顾解说宽度跟随开关所在行、高度跟随文案行数：FlowLayoutPanel 不替子控件拉伸，
        /// 得自己算宽并按宽量高（同 DetailRows.Fit / HarnessView.FitWrapped），否则折行文字被裁掉。
        /// </summary>
        private void OnSecurityReviewFlowLayout(object sender, LayoutEventArgs e)
            => RecomputeSecurityReviewRow();

        /// <summary>flow 尺寸变化（含首次列宽从 1 分到实际宽度）时兜底重算行高：Layout 事件在子控件尺寸固定时不触发。</summary>
        private void OnSecurityReviewFlowSizeChanged(object sender, EventArgs e)
            => RecomputeSecurityReviewRow();

        private void RecomputeSecurityReviewRow()
        {
            if (_securityReviewFlow.IsDisposed) return;
            int width = _securityReviewFlow.ClientSize.Width - _switchSecurityReview.Width
                        - _switchSecurityReview.Margin.Horizontal - _lblSecurityReviewHint.Margin.Horizontal;
            if (width <= 0) return;
            _lblSecurityReviewHint.MaximumSize = new Size(width, 0);
            if (_lblSecurityReviewHint.Width != width) _lblSecurityReviewHint.Width = width;
            int height = TextRenderer.MeasureText(_lblSecurityReviewHint.Text, _lblSecurityReviewHint.Font,
                new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height;
            height = Math.Max(18, height + 2);
            if (_lblSecurityReviewHint.Height != height) _lblSecurityReviewHint.Height = height;
            // 解说所在行原本固定高，折到多行时仍会把末尾裁掉：按当前宽度量出的高度重设（可增可减）。
            // 只增不减会让首次布局在窄宽度下量出的巨大高度永久留下，整行高到把标题挤出页外（250% 下实测 2599px）。
            if (_security.RowStyles.Count > 3)
            {
                float needed = height + _lblSecurityReviewHint.Margin.Top + 4;
                needed = Math.Max(needed, _switchSecurityReview.Height + _switchSecurityReview.Margin.Vertical + 4);
                // 首次布局宽度未分定时（列宽=1px 之类）量出的高度会远超实际折行，别让它把行高撑到把标题挤出页外
                if (needed > 600) return;
                if (Math.Abs(_security.RowStyles[3].Height - needed) >= 1)
                    _security.RowStyles[3].Height = needed;
            }
        }

        /// <summary>
        /// 技能范围下拉的高度是物理像素（AntdUI 自绘），画字高度随 DPI 与字号档变大：先按 DPI 给基线，
        /// 句柄就绪后按 PSize 校正（同 ImagePickerForm.FitSelect），并把表头行高一起撑开，否则会压到下方技能表格上。
        /// </summary>
        private void FitSkillScope()
        {
            if (_selSkillScope == null || !_selSkillScope.IsHandleCreated) return;
            int want = Math.Max((int)Math.Round(38 * _selSkillScope.DeviceDpi / 96.0), _selSkillScope.PSize.Height);
            if (_selSkillScope.Height != want) _selSkillScope.Height = want;
            float row = want + _selSkillScope.Margin.Vertical;
            if (_skills.RowStyles.Count > 0 && _skills.RowStyles[0].Height < row)
                _skills.RowStyles[0].Height = row;
        }

        /// <summary>用户手动拨动开关时记下意图（被禁用的开关是联动值，不记）；随后按意图重算显示。</summary>
        private void OnApprovalToggled(object sender, EventArgs e)
        {
            if (_filling) return;
            if (sender == _switchFullAccess) _savedFull = _switchFullAccess.Checked;
            else if (sender == _switchAutoApprove) _savedAuto = _switchAutoApprove.Checked;
            else if (sender == _switchOutsideWrite) _savedOutside = _switchOutsideWrite.Checked;
            ApplyApprovalLinks();
        }

        /// <summary>按意图重算三个开关的显示：完全许可 ⊇ 自动审批 ⊇ 工作区外访问；被包含的下级禁用。</summary>
        private void ApplyApprovalLinks()
        {
            if (_filling) return;
            if (_savedFull)
            {
                _switchAutoApprove.Enabled = false;
                _switchAutoApprove.Checked = true;
                _switchOutsideWrite.Enabled = false;
                _switchOutsideWrite.Checked = true;
            }
            else
            {
                _switchAutoApprove.Enabled = true;
                _switchAutoApprove.Checked = _savedAuto;
                _switchOutsideWrite.Enabled = !_savedAuto;
                _switchOutsideWrite.Checked = _savedAuto || _savedOutside;
            }
        }

        internal AppSettings Draft { get; private set; }

        /// <summary>控件值相对打开时快照的差量补丁（未改字段不进补丁；Bot 形态只留覆盖层白名单字段）。</summary>
        internal SettingsPatch Patch { get; private set; }

        private ProviderConfig Current => _cboProvider.SelectedValue as ProviderConfig;

        private static ProviderConfig Clone(ProviderConfig p) => new()
        {
            Name = p.Name,
            Kind = p.Kind,
            BaseUrl = p.BaseUrl,
            KeyProtected = p.KeyProtected,
            Models = [.. (p.Models ?? [])],
            PluginDirectory = p.PluginDirectory,
            PluginProviderIndex = p.PluginProviderIndex,
            PluginId = p.PluginId,
            PluginName = p.PluginName,
            PluginRawBaseUrl = p.PluginRawBaseUrl,
            PluginRawModelsUrl = p.PluginRawModelsUrl,
            PluginRawModelPrefix = p.PluginRawModelPrefix,
            PluginDeclaredModels = [.. (p.PluginDeclaredModels ?? [])],
            PluginKnownModels = [.. (p.PluginKnownModels ?? [])],
            PluginReady = p.PluginReady,
            RuntimeKey = p.RuntimeKey
        };

        /// <summary>
        /// 以源设置为底完整克隆，再由调用方覆盖设置页实际管理的字段：
        /// 避免手写字段白名单漏项把用户没编辑过的设置重置为默认值（H1）。
        /// </summary>
        internal static AppSettings BuildResult(AppSettings source, Action<AppSettings> applyManaged)
        {
            var result = CloneSettings(source);
            applyManaged?.Invoke(result);
            return result;
        }

        internal static AppSettings CloneSettings(AppSettings source)
        {
            source ??= new AppSettings();
            var modelProps = new Dictionary<string, ModelProps>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in source.ModelProps ?? [])
                modelProps[pair.Key] = CloneModelProps(pair.Value);
            return new AppSettings
            {
                BaseUrl = source.BaseUrl,
                Model = source.Model,
                KeyProtected = source.KeyProtected,
                Workspace = source.Workspace,
                OpenCodeUrl = source.OpenCodeUrl,
                OpenCodePasswordProtected = source.OpenCodePasswordProtected,
                OpenCodeDiscoveryFile = source.OpenCodeDiscoveryFile,
                DshCommand = source.DshCommand,
                DshProfile = source.DshProfile,
                AcpAgents = (source.AcpAgents ?? []).Select(entry => entry == null ? null : new AcpAgentEntry
                {
                    Name = entry.Name,
                    Command = entry.Command,
                    Args = [.. (entry.Args ?? [])],
                    ModelPrefix = entry.ModelPrefix
                }).ToList(),
                AutoEvolve = source.AutoEvolve,
                AutoEvolveRuns = source.AutoEvolveRuns,
                AutoEvolveCooldownMinutes = source.AutoEvolveCooldownMinutes,
                AutoEvolvePerDay = source.AutoEvolvePerDay,
                AutoAdoptMinEvals = source.AutoAdoptMinEvals,
                AutoAdoptWinRate = source.AutoAdoptWinRate,
                AutoAdoptCooldownMinutes = source.AutoAdoptCooldownMinutes,
                AutoAdoptPerDay = source.AutoAdoptPerDay,
                AutoIterate = source.AutoIterate,
                AutoVerify = source.AutoVerify,
                AutoVerifyRuns = source.AutoVerifyRuns,
                DefaultPublishMode = source.DefaultPublishMode,
                Providers = (source.Providers ?? []).Select(p => p == null ? null : Clone(p)).ToList(),
                ModelProps = modelProps,
                DisabledModels = [.. (source.DisabledModels ?? [])],
                ImageProfile = source.ImageProfile,
                RecentModels = [.. (source.RecentModels ?? [])],
                DecisionModels = [.. (source.DecisionModels ?? [])],
                DecisionModel = source.DecisionModel,
                EnableCollab = source.EnableCollab,
                CollabPollSeconds = source.CollabPollSeconds,
                CollabReuseContext = source.CollabReuseContext,
                EnableOpenCodeTask = source.EnableOpenCodeTask,
                EnableDshTask = source.EnableDshTask,
                Projects = [.. (source.Projects ?? [])],
                OpenTabs = [.. (source.OpenTabs ?? [])],
                ActiveTab = source.ActiveTab,
                PinnedTabs = [.. (source.PinnedTabs ?? [])],
                Theme = source.Theme,
                UiFontScale = source.UiFontScale,
                Language = source.Language,
                OnlyFreeModels = source.OnlyFreeModels,
                ThinkingExpandedByDefault = source.ThinkingExpandedByDefault,
                StreamStyle = source.StreamStyle,
                MarkdownMaxChars = source.MarkdownMaxChars,
                MarkdownEnabled = source.MarkdownEnabled,
                WideMode = source.WideMode,
                IdleRecycleMinutes = source.IdleRecycleMinutes,
                NarrowMode = source.NarrowMode,
                FullAccess = source.FullAccess,
                AutoApprove = source.AutoApprove,
                SecurityReview = source.SecurityReview,
                EnableFindings = source.EnableFindings,
                WebFetchMode = source.WebFetchMode,
                ReadFileBoost = source.ReadFileBoost,
                ToolOutputCompress = source.ToolOutputCompress,
                DisableNativeShell = source.DisableNativeShell,
                AllowOutsideWorkspace = source.AllowOutsideWorkspace,
                AllowSensitiveActions = source.AllowSensitiveActions,
                UseAgentsMd = source.UseAgentsMd,
                ReasoningEffort = source.ReasoningEffort,
                LoopCommand = [.. (source.LoopCommand ?? [])],
                WindowX = source.WindowX,
                WindowY = source.WindowY,
                WindowWidth = source.WindowWidth,
                WindowHeight = source.WindowHeight,
                WindowMaximized = source.WindowMaximized,
                GraphShowPrivate = source.GraphShowPrivate
            };
        }

        private static ModelProps CloneModelProps(ModelProps props) => props == null ? new ModelProps() : new ModelProps
        {
            Name = props.Name ?? "",
            ContextLimit = props.ContextLimit,
            CallsPerMinute = props.CallsPerMinute,
            Type = props.Type ?? ""
        };

        /// <summary>插件与内置提供商都只读：插件的模型改动写回插件清单，内置的由宿主直接管理。</summary>
        private IEnumerable<ProviderConfig> AllProviders => _providers.Concat(_pluginProviders).Concat(_builtinProviders);

        private void RefreshProviderCombo(ProviderConfig select)
        {
            _filling = true;
            try
            {
                _cboProvider.Items.Clear();
                foreach (var provider in AllProviders)
                    _cboProvider.Items.Add(new AntdUI.SelectItem(DisplayName(provider)) { Tag = provider });
                if (select != null) _cboProvider.SelectedValue = select;
            }
            finally
            {
                _filling = false;
            }
        }

        private static string DisplayName(ProviderConfig p)
        {
            if (p == null) return Localization.T("Unnamed");
            if (p.Builtin)
                return (string.IsNullOrWhiteSpace(p.Name) ? Localization.T("Unnamed") : p.Name.Trim())
                       + Localization.T("BuiltinTag");
            if (!p.IsPlugin) return string.IsNullOrWhiteSpace(p.Name) ? Localization.T("Unnamed") : p.Name.Trim();
            string plugin = string.IsNullOrWhiteSpace(p.PluginName) ? p.PluginId : p.PluginName.Trim();
            string own = p.Name?.Trim() ?? "";
            string label = string.IsNullOrWhiteSpace(plugin) ? own : plugin;
            if (own.Length > 0 && plugin.Length > 0 && !string.Equals(own, plugin, StringComparison.OrdinalIgnoreCase))
                label += " · " + own;
            return (label.Length == 0 ? Localization.T("Unnamed") : label) + Localization.T("PluginSuffix");
        }

        private void OnProviderChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_filling) return;
            CommitProvider(_loaded);
            _loaded = Current;
            LoadProvider(_loaded);
            RefreshProviderCombo(_loaded);
        }

        private void LoadProvider(ProviderConfig provider)
        {
            _filling = true;
            try
            {
                bool has = provider != null;
                bool plugin = has && provider.IsPlugin;
                bool builtin = has && provider.Builtin;
                _txtName.Text = has ? provider.Name : "";
                _txtUrl.Text = builtin ? provider.BuiltinSource ?? ""
                    : plugin ? provider.PluginRawBaseUrl ?? provider.BaseUrl : has ? provider.BaseUrl : "";
                _txtKey.Text = plugin || builtin || !has ? "" : AppSettings.Unprotect(provider.KeyProtected);
                _txtKey.UseSystemPasswordChar = true;
                _btnShowKey.Text = Localization.T("ShowKey");
                _txtModelId.Text = "";
                ReloadModelList(provider);

                _txtName.Enabled = has && !plugin && !builtin;
                _txtUrl.Enabled = has && !plugin && !builtin;
                _txtKey.Enabled = has && !plugin && !builtin;
                // 内置通道的「拉取模型」改当「重新探测」：服务可能在壳起来之后才启动
                _btnFetch.Visible = has && !plugin && (!builtin || provider.CanProbe);
                _btnFetch.Text = builtin ? Localization.T("Reprobe") : Localization.T("FetchModels");
                _btnShowKey.Enabled = has && !plugin && !builtin;
                _btnShowKey.Visible = has && !plugin && !builtin;
                _lblHint.Text = !has
                    ? Localization.T("ProviderNone")
                    : builtin
                        ? string.Format(Localization.T("ProviderBuiltinRow"), provider.BuiltinStatus, provider.BuiltinSource)
                        : plugin
                            ? (provider.PluginReady
                                ? string.Format(Localization.T("ProviderPluginHint"), provider.PluginName)
                                : string.Format(Localization.T("ProviderPluginOfflineHint"), provider.PluginName))
                            : provider.AutoModels
                                ? Localization.T("ProviderBuiltInHint")
                                : Localization.T("ProviderCustomHint");
                _lblStatus.Text = "";
                // 「禁用原生Shell」只对内置通道（OpenCode）有意义：其它提供商整组隐藏
                bool nativeShell = builtin && string.Equals(provider.Kind, "opencode", StringComparison.OrdinalIgnoreCase);
                _lblNativeShell.Visible = nativeShell;
                _switchDisableNativeShell.Visible = nativeShell;
                _btnRemoveProvider.Enabled = has && !plugin && !builtin;
                _btnAddModel.Enabled = has && !builtin;
                _btnRemoveModel.Enabled = has && !builtin;
                _btnModelProps.Enabled = has && !builtin;
                _btnClearModels.Enabled = has && !builtin;
                _btnTest.Enabled = has && !builtin && (!plugin || provider.PluginReady);
            }
            finally
            {
                _filling = false;
            }
        }

        private void CommitProvider(ProviderConfig provider)
        {
            if (provider == null || _filling || provider.IsPlugin || provider.Builtin) return;
            string name = _txtName.Text.Trim();
            if (name.Length > 0) provider.Name = name;
            provider.BaseUrl = _txtUrl.Text.Trim();
            provider.KeyProtected = AppSettings.Protect(_txtKey.Text.Trim());
        }

        private void OnAddProvider(object sender, EventArgs e)
        {
            var items = new List<AntdUI.IContextMenuStripItem>();
            foreach (var preset in ProviderPresets.All)
                items.Add(new AntdUI.ContextMenuStripItem(preset.Name) { ID = preset.Kind });
            items.Add(new AntdUI.ContextMenuStripItemDivider());
            items.Add(new AntdUI.ContextMenuStripItem(Localization.T("CustomPreset")) { ID = "custom" });

            AntdUI.ContextMenuStrip.open(_btnAddProvider, selected =>
            {
                CommitProvider(_loaded);
                var preset = ProviderPresets.All.FirstOrDefault(p => p.Kind == selected?.ID);
                var provider = new ProviderConfig
                {
                    Kind = preset?.Kind ?? "custom",
                    Name = UniqueName(preset?.Name ?? Localization.T("CustomPreset")),
                    BaseUrl = preset?.BaseUrl ?? ""
                };
                _providers.Add(provider);
                RefreshProviderCombo(provider);
                _loaded = provider;
                LoadProvider(provider);
                _txtName.Focus();
            }, items.ToArray());
        }

        private string UniqueName(string name)
        {
            string candidate = name;
            int n = 2;
            while (_providers.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                candidate = $"{name} {n++}";
            return candidate;
        }

        private void OnRemoveProvider(object sender, EventArgs e)
        {
            var provider = Current;
            if (provider == null) return;
            if (provider.IsPlugin)
            {
                AppNotify.warn(this, Localization.T("PluginProviderTitle"),
                    Localization.T("PluginProviderBody"), AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            if (provider.Builtin) return;
            if (MessageBox.Show(this, string.Format(Localization.T("DeleteProvider"), DisplayName(provider)),
                    Localization.T("SettingsTitle"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            _providers.Remove(provider);
            var next = _providers.FirstOrDefault();
            RefreshProviderCombo(next);
            _loaded = next;
            LoadProvider(next);
        }

        /// <summary>探活前把设置页里未保存的 OpenCode 兼容端点 / ACP 条目落盘（只改这几项，其它设置原样保留）。</summary>
        private void PersistChannels()
        {
            if (_workspaceOnly) return;
            try
            {
                var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch()
                    .SetScalar("OpenCodeUrl", _txtOpenCodeUrl.Text.Trim())
                    .SetScalar("OpenCodePasswordProtected", string.IsNullOrEmpty(_txtOpenCodePassword.Text)
                        ? ""
                        : AppSettings.Protect(_txtOpenCodePassword.Text))
                    .SetScalar("OpenCodeDiscoveryFile", _txtOpenCodeFile.Text.Trim())
                    .ReplaceCollection("AcpAgents", ParseAcpAgentsOrKeep()));
                if (!result.Ok) AppLog.Warn("保存内置通道设置失败：" + result.Error);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存内置通道设置失败：" + ex.Message);
            }
        }

        private async void OnFetchModels(object sender, EventArgs e)
        {
            var provider = Current;
            if (provider == null) return;
            if (provider.Builtin)
            {
                _btnFetch.Enabled = false;
                _lblStatus.Text = Localization.T("Probing");
                try
                {
                    // 先把模型页新填的兼容端点/条目写回设置，再探活（设置页还没点保存）
                    PersistChannels();
                    await OpenCodeHub.RefreshAsync();
                    DshAcpHub.Warm(AppSettings.Load());
                    ReloadBuiltinProviders();
                    _lblStatus.Text = Current?.BuiltinStatus ?? "";
                }
                catch (Exception ex)
                {
                    _lblStatus.Text = Localization.T("FetchFailed");
                    AppLog.Warn("探测内置提供商失败：" + ex.Message);
                }
                finally
                {
                    _btnFetch.Enabled = true;
                }
                return;
            }
            CommitProvider(provider);

            _btnFetch.Enabled = false;
            _lblStatus.Text = Localization.T("FetchingModels");
            try
            {
                List<string> ids;
                try
                {
                    ids = await ProviderCatalog.FetchModelsAsync(provider);
                }
                catch (Exception ex) when (!provider.AutoModels)
                {
                    // 自定义提供商不保证有 /models：报给用户知晓，不算程序错误
                    _lblStatus.Text = Localization.T("FetchUnsupported");
                    AppNotify.warn(this, Localization.T("FetchFailed"),
                        Localization.T("FetchUnsupportedBody") + " " + ex.Message,
                        AntdUI.TAlignFrom.TR, null, 6);
                    return;
                }
                foreach (string id in ids)
                    if (!provider.Models.Contains(id, StringComparer.OrdinalIgnoreCase))
                        provider.Models.Add(id);

                if (string.Equals(provider.Kind, "openrouter", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var models = await OpenRouterCatalog.FetchModelsAsync(AppSettings.ResolveKey(provider));
                        if (models.Count > 0) ModelCatalog.Set(models);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("刷新免费模型目录失败：" + ex.Message);
                    }
                }

                _filling = true;
                try { _txtModelId.Text = ""; }
                finally { _filling = false; }
                ReloadModelList(provider);
                _lblStatus.Text = string.Format(Localization.T("FetchedModels"), ids.Count);
            }
            catch (Exception ex)
            {
                _lblStatus.Text = Localization.T("FetchFailed");
                AppLog.Error("拉取模型失败", ex);
                AppNotify.error(this, Localization.T("FetchFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
            }
            finally
            {
                _btnFetch.Enabled = true;
            }
        }

        /// <summary>内置提供商（OpenCode / dsh）只读行：值直接取现成的 Hub，不进 settings.json。</summary>
        private void RefreshBuiltinProviders()
        {
            _builtinProviders.Clear();
            try
            {
                foreach (var info in BuiltinProviders.Rows(_source))
                    _builtinProviders.Add(new ProviderConfig
                    {
                        Name = info.Name,
                        Kind = info.Kind,
                        BaseUrl = info.Source ?? "",
                        Models = [.. info.Models],
                        Builtin = true,
                        BuiltinStatus = info.Status,
                        BuiltinSource = info.Source,
                        CanProbe = info.CanProbe
                    });
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取内置提供商失败：" + ex.Message);
            }
        }

        /// <summary>刷新后重建下拉并保持当前选中的内置行：OpenCode 从「未运行」变「就绪」时界面自己跟上。</summary>
        private void ReloadBuiltinProviders()
        {
            var loaded = _loaded;
            // 后台探测回来会重填下拉：先把用户正在编辑的文本收回，否则未保存的改动被 LoadProvider 覆盖
            CommitProvider(loaded);
            RefreshBuiltinProviders();
            ProviderConfig next = loaded?.Builtin == true
                ? _builtinProviders.FirstOrDefault(p => string.Equals(p.Kind, loaded.Kind, StringComparison.OrdinalIgnoreCase))
                : loaded;
            next ??= _providers.FirstOrDefault() ?? _pluginProviders.FirstOrDefault() ?? _builtinProviders.FirstOrDefault();
            RefreshProviderCombo(next);
            _loaded = Current;
            LoadProvider(_loaded);
        }

        /// <summary>OpenCode 状态变化在后台线程上触发：回 UI 线程重填内置行与插件页。</summary>
        private void OnBuiltinChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    ReloadBuiltinProviders();
                    _ = LoadPluginsAsync();
                }));
            }
            catch (InvalidOperationException)
            {
                // 窗口正在销毁，状态下次进来再取
            }
        }

        /// <summary>按住「查看密钥」临时显示明文；松开或移出立即恢复掩码。</summary>
        private void OnShowKeyMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _txtKey.UseSystemPasswordChar = false;
            _btnShowKey.Text = Localization.T("HideKey");
        }

        private void OnShowKeyEnd(object sender, EventArgs e)
        {
            _txtKey.UseSystemPasswordChar = true;
            _btnShowKey.Text = Localization.T("ShowKey");
        }

        private void ReloadModelList(ProviderConfig provider)        {
            string filter = _txtModelId.Text.Trim();
            _listing = true;
            _lstModels.BeginUpdate();
            try
            {
                _lstModels.Items.Clear();
                if (provider == null) return;
                foreach (string id in provider.Models.OrderBy(m => m, StringComparer.OrdinalIgnoreCase))
                    if (filter.Length == 0 || id.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        _lstModels.Items.Add(id, !_disabled.Contains(PropsKey(id, provider.Name)));
            }
            finally
            {
                _lstModels.EndUpdate();
                _listing = false;
            }
        }

        /// <summary>选中模型时顺手辨认类型（后台尽力而为，不阻塞设置页；已明确类型的模型会跳过）。</summary>
        private void OnModelSelected(object sender, EventArgs e)
        {
            if (_filling || _listing) return;
            _ = DecisionEngine.DetectAsync(_source);
        }

        /// <summary>勾选=进模型下拉；取消勾选只停用，不删配置（插件模型也一样）。</summary>
        private void OnModelChecked(object sender, ItemCheckEventArgs e)
        {
            if (_listing) return;
            string id = e.Index >= 0 && e.Index < _lstModels.Items.Count
                ? _lstModels.Items[e.Index] as string
                : null;
            if (string.IsNullOrWhiteSpace(id)) return;
            string key = PropsKey(id).Trim();   // id 不区分大小写
            if (e.NewValue == CheckState.Checked) _disabled.Remove(key);
            else _disabled.Add(key);
        }

        /// <summary>设置页里的模型键：同名模型在多个提供商时 = 裸名@提供商，否则裸名（与 AppSettings.PropsKey 同口径）。</summary>
        private string PropsKey(string id, string providerName = null)
            => _source?.PropsKey(id, providerName ?? Current?.Name) ?? id;

        private void OnModelSearchChanged(object sender, EventArgs e)
        {
            if (_filling) return;
            ReloadModelList(Current);
        }

        private void OnModelKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            AddModel();
        }

        private void OnAddModel(object sender, EventArgs e) => AddModel();

        private void AddModel()
        {
            var provider = Current;
            if (provider == null) return;
            CommitProvider(provider);

            string id = _txtModelId.Text.Trim();
            if (id.Length == 0) return;

            if (provider.Models.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                _lstModels.SelectedItem = provider.Models.FirstOrDefault(m =>
                    string.Equals(m, id, StringComparison.OrdinalIgnoreCase));
                return;
            }

            if (MessageBox.Show(this, string.Format(Localization.T("AddModelBody"), id, DisplayName(provider)),
                    Localization.T("AddModel"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            provider.Models.Add(id);
            _disabled.Remove(PropsKey(id));
            _filling = true;
            try { _txtModelId.Text = ""; }
            finally { _filling = false; }
            ReloadModelList(provider);
            _lstModels.SelectedItem = id;
            _txtModelId.Focus();
        }

        private void OnRemoveModel(object sender, EventArgs e)
        {
            var provider = Current;
            string id = _lstModels.SelectedItem as string;
            if (provider == null || string.IsNullOrWhiteSpace(id)) return;
            // 插件清单里没声明的（modelsUrl 发现来的）删不掉，停用即可
            if (provider.IsPlugin && !(provider.PluginDeclaredModels ?? [])
                    .Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                _disabled.Add(id);
                ReloadModelList(provider);
                return;
            }
            provider.Models.RemoveAll(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase));
            _disabled.Remove(PropsKey(id));
            ReloadModelList(provider);
        }

        /// <summary>编辑选中模型的 id / 显示名称 / 上下文上限；取消则原样保留。</summary>
        private void OnModelProps(object sender, EventArgs e)
        {
            var provider = Current;
            string id = _lstModels.SelectedItem as string;
            if (provider == null || string.IsNullOrWhiteSpace(id))
            {
                if (ReferenceEquals(sender, _btnModelProps))
                    AppNotify.warn(this, Localization.T("PickModelFirst"), Localization.T("PickModelFirstBody"),
                        AntdUI.TAlignFrom.TR, null, 4);
                return;
            }

            string key = PropsKey(id);
            _modelProps.TryGetValue(key, out var current);
            using var form = new ModelPropsForm();
            // 自动值按「不带用户覆盖」算，否则打开属性页会把自己的值当成基准。
            form.Initialize(id, current?.Name ?? "", current?.ContextLimit ?? 0, ModelCatalog.ContextLimit(id),
                current?.Type ?? "", current?.CallsPerMinute ?? 0);
            if (form.ShowDialog(this) != DialogResult.OK) return;

            string newId = form.ModelId;
            if (!string.Equals(newId, id, StringComparison.OrdinalIgnoreCase))
            {
                if (provider.Models.Contains(newId, StringComparer.OrdinalIgnoreCase))
                {
                    AppNotify.warn(this, Localization.T("ModelExists"), string.Format(Localization.T("ModelExistsBody"), newId),
                        AntdUI.TAlignFrom.TR, null, 4);
                    return;
                }
                int at = provider.Models.FindIndex(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) provider.Models[at] = newId;
                string newKey = PropsKey(newId);
                _modelProps.Remove(key);
                if (_disabled.Remove(key)) _disabled.Add(newKey);
                key = newKey;
            }

            var props = new ModelProps
            {
                Name = form.DisplayName,
                ContextLimit = form.ContextLimit,
                Type = form.ModelType,
                CallsPerMinute = form.CallsPerMinute
            };
            if (props.Name.Length == 0 && props.ContextLimit <= 0 && props.Type.Length == 0
                && props.CallsPerMinute <= 0) _modelProps.Remove(key);
            else _modelProps[key] = props;

            ReloadModelList(provider);
            _lstModels.SelectedItem = newId;
        }

        private void OnClearModels(object sender, EventArgs e)
        {
            var provider = Current;
            if (provider == null) return;
            CommitProvider(provider);
            int count = provider.Models.Count;
            foreach (string id in provider.Models) _disabled.Remove(PropsKey(id));
            provider.Models.Clear();
            _filling = true;
            try { _txtModelId.Text = ""; }
            finally { _filling = false; }
            ReloadModelList(provider);
            _lblStatus.Text = count > 0
                ? string.Format(Localization.T("ClearedModels"), count)
                : Localization.T("ModelListEmpty");
        }

        private async void OnTestProvider(object sender, EventArgs e)
        {
            var provider = Current;
            if (provider == null) return;
            CommitProvider(provider);

            string model = _lstModels.SelectedItem as string ?? provider.Models.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(provider.BaseUrl) || string.IsNullOrWhiteSpace(model))
            {
                AppNotify.warn(this, Localization.T("MissingConfig"), Localization.T("MissingConfigBody"),
                    AntdUI.TAlignFrom.TR, null, 4);
                return;
            }

            _btnTest.Enabled = false;
            _lblStatus.Text = Localization.T("TestingConnection");
            try
            {
                var reasoner = new OpenAiCompatibleReasoner(
                    provider.BaseUrl.Trim(), model, AppSettings.ResolveKey(provider));
                var reply = await reasoner.CompleteAsync([new LlmMessage("user", "只回复两个字母：ok")]);
                _lblStatus.Text = Localization.T("ConnectionOk");
                AppNotify.success(this, Localization.T("ConnectionOk"),
                    $"{model} → {reply.Content?.Trim()}", AntdUI.TAlignFrom.TR, null, 4);
            }
            catch (Exception ex)
            {
                _lblStatus.Text = Localization.T("ConnectionFailed");
                AppLog.Error("测试连接失败", ex);
                AppNotify.error(this, Localization.T("ConnectionFailed"), ex.Message, AntdUI.TAlignFrom.TR, null, 6);
            }
            finally
            {
                _btnTest.Enabled = true;
            }
        }

        private const string SkillScopeGlobal = "global";
        private const string SkillScopeProject = "project";

        private bool GlobalSkillScope
            => string.Equals(_selSkillScope.SelectedValue as string, SkillScopeGlobal, StringComparison.Ordinal);

        private string SkillRoot => GlobalSkillScope
            ? AppSettings.GlobalSkillsPath
            : Path.Combine(_skillWorkspace, ".openloop", "skills");

        /// <summary>项目技能库有两个：.openloop/skills 与 OpenCode 的 .opencode/skills（只读兼容）。</summary>
        private IEnumerable<string> ProjectSkillRoots()
        {
            if (GlobalSkillScope || string.IsNullOrWhiteSpace(_skillWorkspace)) return [];
            return [
                Path.Combine(_skillWorkspace, ".openloop", "skills"),
                Path.Combine(_skillWorkspace, ".opencode", "skills")
            ];
        }

        /// <summary>技能页头的工作区下拉：来源同账本页（当前工作区、可见会话、已知项目、OpenLoop 自身）；显示可读名，输入即匹配。</summary>
        private void FillSkillWorkspaces()
        {
            bool fill = _filling;
            _filling = true;
            try
            {
                _cboSkillWorkspace.Items.Clear();
                var workspaces = KnownWorkspaces();
                var names = WorkspaceNames.Map(workspaces);
                int selected = -1;
                foreach (string ws in workspaces)
                {
                    string name = names.TryGetValue(Paths.Normalize(ws), out string n) && !string.IsNullOrWhiteSpace(n) ? n : ws;
                    _cboSkillWorkspace.Items.Add(new SkillWorkspaceChoice(ws, name));
                    if (selected < 0 && Paths.Same(ws, _skillWorkspace)) selected = _cboSkillWorkspace.Items.Count - 1;
                }
                if (selected < 0 && _cboSkillWorkspace.Items.Count > 0) selected = 0;
                if (selected < 0) return;
                _cboSkillWorkspace.SelectedIndex = selected;
                if (string.IsNullOrWhiteSpace(_skillWorkspace))
                    _skillWorkspace = ((SkillWorkspaceChoice)_cboSkillWorkspace.Items[selected]).Path;
            }
            finally { _filling = fill; }
        }

        private void ShowSelectedSkillWorkspace()
        {
            bool fill = _filling;
            _filling = true;
            try
            {
                for (int i = 0; i < _cboSkillWorkspace.Items.Count; i++)
                    if (_cboSkillWorkspace.Items[i] is SkillWorkspaceChoice item && Paths.Same(item.Path, _skillWorkspace))
                    {
                        _cboSkillWorkspace.SelectedIndex = i;
                        _cboSkillWorkspace.Text = item.Name;
                        return;
                    }
                _cboSkillWorkspace.SelectedIndex = -1;
                _cboSkillWorkspace.Text = "";
            }
            finally { _filling = fill; }
        }

        private void OnSkillWorkspaceChanged(object sender, EventArgs e)
        {
            if (_filling) return;
            string text = (_cboSkillWorkspace.Text ?? "").Trim();
            if (text.Length == 0) return;
            SkillWorkspaceChoice choice = null;
            foreach (SkillWorkspaceChoice item in _cboSkillWorkspace.Items)
                if (string.Equals(item.Name, text, StringComparison.OrdinalIgnoreCase) || Paths.Same(item.Path, text))
                {
                    choice = item;
                    break;
                }
            if (choice == null || Paths.Same(choice.Path, _skillWorkspace)) return;
            _skillWorkspace = choice.Path;
            _ = LoadSkillsAsync();
        }

        private void OnSkillWorkspaceLeave(object sender, EventArgs e)
        {
            if (!_filling) ShowSelectedSkillWorkspace();
        }

        /// <summary>全局页不看工作区；Bot 形态只配它自己的项目 → 工作区下拉按能否选择置灰。</summary>
        private void UpdateSkillWorkspaceEnabled()
        {
            _cboSkillWorkspace.Enabled = !GlobalSkillScope && !_workspaceOnly;
        }

        /// <summary>
        /// 技能列表：文件扫描和 I 的激活集都不该在 UI 线程上等——同步等待 HTTP 会把消息循环堵死
        /// （`GetResult()` 等续体、续体又排在同一个循环里，就是死锁）。
        /// 全局页不用工作区，开关读 skills.json；项目页读工作区账本，同名技能以项目那份为准。
        /// </summary>
        private async Task LoadSkillsAsync()
        {
            int load = ++_skillLoad;
            _skillRows.Clear();
            bool global = GlobalSkillScope;
            string workspace = _skillWorkspace;
            UpdateSkillWorkspaceEnabled();

            if (!global && string.IsNullOrWhiteSpace(workspace))
            {
                _lblSkillsPath.Text = Localization.T("SkillsNoWorkspace");
                _tblSkills.EmptyText = Localization.T("SkillsNoneManageable");
                RebindSkills();
                return;
            }

            _lblSkillsPath.Text = SkillRoot;
            IReadOnlyList<SkillInfo> catalog = [];
            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                catalog = await Task.Run(() => global
                    ? SkillCatalog.Load(null, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath)
                    : SkillCatalog.Load(workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath));

                if (global)
                {
                    var disabled = await Task.Run(() => SkillStore.LoadDisabled(AppSettings.GlobalSkillsStatePath));
                    foreach (var skill in catalog)
                        if (!disabled.Contains(skill.Name)) enabled.Add(skill.Name);
                }
                else
                {
                    //账本归 I：这里只读它的激活集（I 会顺带启用首次出现的技能）
                    var payload = await Loop.GetActivationAsync(workspace);
                    foreach (string name in payload?.Skills ?? []) enabled.Add(name);
                    if (payload is { Problems.Count: > 0 })
                        AppLog.Warn("技能不可用：" + string.Join("；", payload.Problems));
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取技能失败：" + ex.Message);
            }

            if (load != _skillLoad) return;   //切页/连点时只认最后一次
            _tblSkills.EmptyText = global ? Localization.T("SkillsEmptyGlobal") : Localization.T("SkillsEmptyProject");
            foreach (var skill in catalog.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                string source = skill.Source ?? "";
                string from = source.StartsWith(".agents/", StringComparison.Ordinal) ? Localization.T("ScopeGlobalAgents")
                    : skill.Global ? Localization.T("ScopeGlobal")
                    : source.StartsWith(".opencode/", StringComparison.Ordinal) ? Localization.T("ProjectOpencode")
                    : Localization.T("ScopeProject");
                _skillRows.Add(new SkillRow(skill.Name, skill.Description,
                    enabled.Contains(skill.Name), from, skill));
            }
            RebindSkills();
        }

        private void RebindSkills()
        {
            _tblSkills.DataSource = null;
            _tblSkills.DataSource = _skillRows;
            UpdateSkillToggle();
        }

        private void OnSkillSelectionChanged(object sender, EventArgs e) => UpdateSkillToggle();

        /// <summary>一个按钮管两边：选中里只要有一个已启用就停用，否则启用；没选中时只是提示文案。</summary>
        private void UpdateSkillToggle()
        {
            var rows = SelectedSkills();
            _btnSkillToggle.Text = rows.Count == 0
                ? Localization.T("SkillToggle")
                : rows.Any(row => row.On) ? Localization.T("SkillDisable") : Localization.T("SkillEnable");
        }

        private void OnSkillScopeChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_filling) return;
            _ = LoadSkillsAsync();
        }

        private void OnSkillToggle(object sender, EventArgs e) => _ = ToggleSelectedSkillsAsync();

        private async Task ToggleSelectedSkillsAsync()
        {
            var rows = SelectedSkills();
            if (rows.Count == 0) return;
            bool enabled = !rows.Any(row => row.On);
            bool global = GlobalSkillScope;
            string workspace = _skillWorkspace;
            try
            {
                if (global)
                    await Task.Run(() => SkillStore.SetEnabled(
                        AppSettings.GlobalSkillsStatePath, rows.Select(row => row.Name), enabled));
                else
                    foreach (var row in rows) await Loop.SetSkillAsync(workspace, row.Name, enabled);
            }
            catch (Exception ex)
            {
                AppLog.Error("切换技能失败", ex);
                AppNotify.error(this, Localization.T("TabSkills"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }
            await LoadSkillsAsync();
        }

        private void OnSkillInstall(object sender, EventArgs e) => _ = InstallSkillAsync();

        private async Task InstallSkillAsync()
        {
            if (!GlobalSkillScope && string.IsNullOrWhiteSpace(_skillWorkspace)) return;
            string root = SkillRoot;
            using var dialog = new FolderBrowserDialog { Description = Localization.T("PickSkillFolder") };
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;

            try
            {
                string[] others = ProjectSkillRoots().Where(r => !Paths.Same(r, root)).ToArray();
                await Task.Run(() => SkillStore.Install(dialog.SelectedPath, root, others));
            }
            catch (Exception ex)
            {
                AppNotify.error(this, Localization.T("InstallSkill"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }
            await LoadSkillsAsync();
        }

        private void OnSkillUninstall(object sender, EventArgs e) => _ = UninstallSkillAsync();

        private async Task UninstallSkillAsync()
        {
            var rows = SelectedSkills();
            if (rows.Count == 0) return;
            if (rows.Count > 1)
            {
                AppNotify.warn(this, Localization.T("UninstallSkill"), Localization.T("UninstallOneOnly"), AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            var row = rows[0];
            if (row.Skill == null) return;
            if ((row.Skill.Source ?? "").StartsWith(".agents/", StringComparison.Ordinal))
            {
                AppNotify.warn(this, Localization.T("UninstallSkill"),
                    Localization.T("UninstallAgentsOwned"), AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            //项目页同名的全局技能只是被项目那份盖住，卸载得回全局页做
            if (!GlobalSkillScope && row.Skill.Global)
            {
                AppNotify.warn(this, Localization.T("UninstallSkill"), Localization.T("UninstallGlobalFirst"), AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            //.opencode 下的是 opencode agent 装的：不归 OpenLoop 管，也不在技能库根目录下
            if (!GlobalSkillScope && (row.Skill.Source ?? "").StartsWith(".opencode/", StringComparison.Ordinal))
            {
                AppNotify.warn(this, Localization.T("UninstallSkill"),
                    Localization.T("UninstallOpencodeOwned"), AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("UninstallSkillConfirm"), row.Name, row.Skill.Directory),
                    Localization.T("UninstallSkill"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            // 技能可能来自 .openloop 或 .opencode 两个项目技能库：用技能自己的目录做根，
            // Uninstall 仍只允许删「库里那一层目录」，不会连库一起删
            string root = GlobalSkillScope ? SkillRoot : Path.GetDirectoryName(row.Skill.Directory);
            bool global = GlobalSkillScope;
            try
            {
                await Task.Run(() => SkillStore.Uninstall(row.Skill, root));
                //全局那份卸载后把开关条目清掉，重装同名技能时默认启用
                if (global) await Task.Run(() => SkillStore.SetEnabled(
                    AppSettings.GlobalSkillsStatePath, row.Name, true));
            }
            catch (Exception ex)
            {
                AppNotify.error(this, Localization.T("UninstallSkill"), ex.Message, AntdUI.TAlignFrom.TR, null, 5);
                return;
            }
            await LoadSkillsAsync();
        }

        /// <summary>选中的行（Table 的 SelectedIndexs 是 1 起）；Ctrl 逐点、Shift 连选由表格自己处理。</summary>
        private List<SkillRow> SelectedSkills()
            => (_tblSkills.SelectedIndexs ?? [])
                .Where(index => index >= 1 && index <= _skillRows.Count)
                .Select(index => _skillRows[index - 1])
                .Distinct()
                .ToList();

        private static AntdUI.CellBadge SkillBadge(SkillRow row)
            => row?.On == true
                ? new AntdUI.CellBadge(AntdUI.TState.Success, Localization.T("Enabled"))
                : new AntdUI.CellBadge(AntdUI.TState.Default, Localization.T("Disabled"));

        private List<AcpAgentEntry> ParseAcpAgentsOrKeep()
        {
            string text = _txtAcpAgents.Text ?? "";
            // 没动（与原值格式化结果一致）就原样保留源列表，旧配置折算出的默认条目不会写死进新字段
            if (string.Equals(text.Trim(), AppSettings.FormatAcpAgents(_source.ResolveAcpAgents()).Trim(),
                    StringComparison.Ordinal))
                return [.. (_source.AcpAgents ?? [])];
            return AppSettings.ParseAcpAgents(text);
        }

        private void OnSave(object sender, EventArgs e)
        {
            if (_switchFullAccess.Checked && !_source.FullAccess
                && MessageBox.Show(this,
                    Localization.T("FullAccessConfirm"),
                    Localization.T("FullAccess"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            CommitProvider(_loaded);
            SavePluginProviders();
            // 设置页打开期间探测出的类型一并保留：逐模型覆盖里还没标类型的，用探测结果补上
            foreach (var pair in _source.ModelProps ?? [])
            {
                string type = pair.Value?.Type ?? "";
                if (string.IsNullOrWhiteSpace(type)) continue;
                if (_modelProps.TryGetValue(pair.Key, out var props))
                {
                    if (string.IsNullOrWhiteSpace(props.Type)) props.Type = type;
                }
                else _modelProps[pair.Key] = new ModelProps { Type = type };
            }
            var first = _providers.FirstOrDefault(p => p.Models.Count > 0) ?? _providers.FirstOrDefault();

            Draft = BuildResult(_source, result =>
            {
                result.BaseUrl = first?.BaseUrl ?? _source.BaseUrl;
                result.Model = first?.Models.FirstOrDefault() ?? _source.Model;
                result.KeyProtected = first?.KeyProtected ?? "";
                result.Theme = _cboTheme.SelectedValue as string ?? _source.Theme;
                result.UiFontScale = _cboFontScale.SelectedValue as string ?? "";
                result.Language = _cboLanguage.SelectedValue as string ?? _source.Language;
                result.FullAccess = _switchFullAccess.Checked;
                result.AutoApprove = _switchAutoApprove.Checked;
                result.WebFetchMode = _cboWebFetch.SelectedValue as string ?? _source.WebFetchMode;
                //审批弹框的「后续都许可」只记进程内，不再写这两项；这里由用户显式开关控制。
                //设置页已删掉全局「风险操作」开关（被自动审批覆盖），AllowSensitiveActions 保留旧值兼容旧 settings.json
                result.AllowOutsideWorkspace = _switchOutsideWrite.Checked;
                result.SecurityReview = _switchSecurityReview.Checked;
                result.DisableNativeShell = _switchDisableNativeShell.Checked;
                result.UseAgentsMd = _switchAgents.Checked;
                result.ReadFileBoost = _switchReadFileBoost.Checked;
                result.ToolOutputCompress = _switchToolOutputCompress.Checked;
                result.ThinkingExpandedByDefault = _switchThinking.Checked;
                result.StreamStyle = _cboStreamStyle.SelectedValue as string ?? _source.StreamStyle;
                result.WideMode = _switchNarrow.Checked;
                result.MarkdownEnabled = _switchMarkdown.Checked;
                result.IdleRecycleMinutes = _cboIdleRecycle.SelectedValue is int idle ? idle : _source.IdleRecycleMinutes;
                // 未设置的闲置回收保持 null：下拉显示的是「默认 30 档」，写成 30 会把账本 limit.browser_idle 一并盖掉（F-dcdc946a）。
                // null 在下拉上无选中项、SelectedValue 不是 int，回落到 _source.IdleRecycleMinutes；用户显式选过才有 int。
                result.MarkdownMaxChars = _source.MarkdownMaxChars;
                result.NarrowMode = _source.NarrowMode;
                result.EnableFindings = _switchEnableFindings.Checked;
                result.AutoEvolve = _switchAutoEvolve.Checked;
                result.AutoIterate = _switchAutoIterate.Checked;
                result.AutoVerify = _switchAutoVerify.Checked;
                result.EnableCollab = _switchEnableCollab.Checked;
                result.CollabPollSeconds = _cboCollabPoll.SelectedValue is int poll ? poll : _source.CollabPollSeconds;
                result.CollabReuseContext = _switchCollabReuse.Checked;
                result.EnableOpenCodeTask = _switchEnableOpenCodeTask.Checked;
                result.EnableDshTask = _switchEnableDshTask.Checked;
                result.DecisionModel = _source.DecisionModel ?? "";
                result.ModelProps = new Dictionary<string, ModelProps>(_modelProps, StringComparer.OrdinalIgnoreCase);
                result.DisabledModels = [.. _disabled];
                result.OpenCodeUrl = _txtOpenCodeUrl.Text.Trim();
                result.OpenCodePasswordProtected = string.IsNullOrEmpty(_txtOpenCodePassword.Text)
                    ? ""
                    : AppSettings.Protect(_txtOpenCodePassword.Text);
                result.OpenCodeDiscoveryFile = _txtOpenCodeFile.Text.Trim();
                result.AcpAgents = ParseAcpAgentsOrKeep();
                result.Providers = _providers;
            });
            Patch = SettingsWrites.Diff(_source, Draft,
                allow: _workspaceOnly ? SettingsMan.CanWriteWorkspace : null);
            // Bot 形态：改的项全被工作区白名单过滤掉时，提示「无可保存的覆盖项」而不是假装保存成功（F-62b2c114）。
            if (_workspaceOnly && Patch.IsEmpty)
            {
                AppNotify.warn(this, Localization.T("设置未改动"),
                    Localization.T("Bot 形态只保存工作区级的运行参数覆盖；全局项请到正式壳修改。"),
                    AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            DialogResult = DialogResult.OK;
            // 非模态：不再靠 ShowDialog 的返回值，改由宿主订阅「已保存」后自行收尾（先通知再关窗，宿主拿到的是活对象）
            try { Saved?.Invoke(this); }
            finally { Close(); }
        }

        /// <summary>用户点了「保存」且 Patch 已就绪：宿主在这里按作用域应用补丁（非模态窗口，ShowDialog 不参与）。</summary>
        internal event Action<SettingsForm> Saved;
        private void OnCancel(object sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }

        /// <summary>
        /// Bot 形态（仅工作区覆盖层）：全局专属项（提供商/密钥/主题/语言/AutoEvolve/DisabledModels/RecentModels 等）
        /// 保存时会被白名单过滤（SettingsMan.CanWriteWorkspace），把对应控件置灰并提示到正式壳修改，避免改完静默丢失（F-62b2c114）。
        /// 置灰只禁用控件、不改值：Draft 仍按原值构建，Diff 里不会出现这些字段。
        /// </summary>
        private void ApplyWorkspaceOnlyGating()
        {
            var globalOnly = new Control[]
            {
                // 通用页：主题 / 语言 / 字体缩放 / 空闲回收（全局）
                _lblTheme, _cboTheme, _lblLanguage, _cboLanguage, _lblFontScale, _cboFontScale,
                _lblIdleRecycle, _cboIdleRecycle,
                _lblMarkdown, _switchMarkdown, _lblMarkdownHint,
                // 迭代页：自动演进（全局调度）
                _lblAutoEvolve, _switchAutoEvolve, _lblAutoEvolveHint,
                // 自动审批 / 代理商（不在工作区白名单里）
                _lblAutoApprove, _switchAutoApprove, _lblAgents, _switchAgents,
                // 模型页：提供商 / 密钥 / 模型清单（全局，且含密钥）
                _lblProvider, _cboProvider, _providerButtons, _btnAddProvider, _btnRemoveProvider,
                _lblName, _txtName, _lblUrl, _txtUrl, _lblKey, _txtKey, _lblHint,
                _providerActions, _btnFetch, _btnTest, _btnShowKey,
                _lblModels, _modelAdd, _txtModelId, _btnAddModel, _btnClearModels, _btnRemoveModel,
                _btnModelProps, _modelActions, _lstModels
            };
            foreach (var control in globalOnly)
            {
                if (control == null) continue;
                control.Enabled = false;
            }

            if (_lblGeneralNote != null)
            {
                _lblGeneralNote.Text = "Bot 形态只保存工作区级的运行参数覆盖；全局项（提供商/密钥/主题/语言/演进开关）请到正式壳修改。";
                _lblGeneralNote.Visible = true;
            }
        }

        /// <summary>设置里的秒数落到下拉档位：没有正好相等的档就取最近的上一档。</summary>
        private static int PollChoice(int seconds) => seconds switch
        {
            <= 10 => 10,
            <= 30 => 30,
            <= 60 => 60,
            <= 120 => 120,
            _ => 300
        };

        /// <summary>点了「让 AI 帮我配置」时记下当前页；非空表示关掉设置页后由 MainForm 起一个 Loop 会话。</summary>
        public string AiConfigPage { get; private set; }

        /// <summary>工具页统计会话下拉：只列当前标签栏/平铺视图里可见的会话（Worker + Loop，不论是否在跑），Tag 为工作区；默认选中当前工作区的第一个会话。</summary>
        private void FillStatsSessions()
        {
            _cboStatsSession.Items.Clear();
            _statsWorkspace = string.IsNullOrWhiteSpace(_workspace)
                ? OpenLoop.Service.Source.LoopScope.SourceRoot
                : _workspace;
            int selected = -1;
            int i = 0;
            foreach (var opt in _statsSessions)
            {
                if (string.IsNullOrWhiteSpace(opt.Workspace)) continue;
                _cboStatsSession.Items.Add(new AntdUI.SelectItem(opt.Title) { Tag = opt.Workspace });
                // 同工作区可能有多个会话，默认落在第一个与当前工作区相同的会话上
                if (selected < 0 && string.Equals(opt.Workspace, _workspace, StringComparison.OrdinalIgnoreCase))
                    selected = i;
                i++;
            }
            // 没有可见会话或没匹配到当前工作区时不插入兜底项：下拉只放会话，空着就空着
            // （统计默认工作区仍是 _statsWorkspace，刷新/清除照常可用）
            if (selected < 0 && _cboStatsSession.Items.Count > 0) selected = 0;
            _cboStatsSession.SelectedIndex = selected;
        }

        private void OnStatsSessionChanged(object sender, EventArgs e)
        {
            if (_cboStatsSession.SelectedValue is string ws && !string.IsNullOrWhiteSpace(ws))
                _statsWorkspace = ws;
            OnRefreshStats(sender, e);
        }

        /// <summary>工具页「刷新 token 节省统计」：读所选会话工作区的常设探针聚合结果展示。</summary>
        private void OnRefreshStats(object sender, EventArgs e)
        {
            try
            {
                _txtTokenStats.Text = OpenLoop.Core.Tools.TokenSavingStats.Aggregate(_statsWorkspace);
            }
            catch (Exception ex)
            {
                _txtTokenStats.Text = "统计读取失败：" + ex.Message;
            }
        }

        /// <summary>工具页「清除 token 节省统计」：清内存与落盘 jsonl，清完立刻回显「暂无统计」。</summary>
        private void OnClearStats(object sender, EventArgs e)
        {
            if (!OpenLoop.Core.Tools.TokenSavingStats.Clear(_statsWorkspace))
            {
                _txtTokenStats.Text = "清除统计失败：统计文件被占用或无权删除";
                return;
            }
            OnRefreshStats(sender, e);
        }

        /// <summary>切到「工具」页就自动加载统计：探针常设在记，不必等用户点刷新才知道有没有数据。</summary>
        private void OnSelectedTabChanged(object sender, EventArgs e)
        {
            if (_tabs.SelectedTab == _pageTools) OnRefreshStats(sender, e);
            // 账本页懒加载：切到这一页才扫 dropped 条目与占用（大盘账本不必在打开设置时读）
            if (_tabs.SelectedTab == _pageLedger) EnsureLedgerScanned();
            // 迭代页懒加载：切到这一页才问一次未推送状态（避免每次打开设置都跑 git）
            if (_tabs.SelectedTab == _pageIterate) _ = RefreshUnpushedAsync();
            // 安全页：强制重算安全回顾行的行高（WidthChanged 一般已触发，切页再兜底一次）
            if (_tabs.SelectedTab == _pageSecurity) _security.PerformLayout();
            // 模型/插件页都列内置通道：打开就重新探一次（opencode 可能在壳起来之后才启动）
            if (_tabs.SelectedTab == _pageModels || _tabs.SelectedTab == _pagePlugins)
            {
                _ = OpenCodeHub.RefreshAsync();
                if (_tabs.SelectedTab == _pagePlugins) _ = LoadPluginsAsync();
            }
        }

        private bool _pushBusy;

        /// <summary>
        /// 补推送：迭代推送失败后本地已有提交、工作树干净，提交按钮永久灰掉，这里按提交历史重试推送。
        /// 有未推送提交才 enable；推完刷新按钮与状态框。
        /// </summary>
        private async Task RefreshUnpushedAsync()
        {
            if (_pushBusy) return;
            try
            {
                var unpushed = await Loop.GitUnpushedAsync();
                UpdatePushStatus(unpushed);
            }
            catch
            {
                // I 不可达：按钮保持禁用，状态框说明原因
                _txtPushStatus.Text = Localization.T("IterRetryPushUnreachable");
            }
        }

        private void UpdatePushStatus(OpenLoop.Service.Source.GitUnpushedResult unpushed)
        {
            var pending = (unpushed?.Repos ?? [])
                .Where(r => r.Ahead > 0 && !r.PushBlocked)
                .Select(r => r.Id)
                .ToList();
            var blocked = (unpushed?.Repos ?? []).Where(r => r.PushBlocked).ToList();
            bool hasPending = pending.Count > 0 && !_pushBusy;
            _btnRetryPush.Enabled = hasPending;
            // 按钮平时隐藏、有未推送提交才出现：禁用灰按钮不再占位迷惑（2026-12-10 用户反馈）
            bool wasVisible = _btnRetryPush.Visible;
            _btnRetryPush.Visible = hasPending;
            // 初始隐藏的控件在 TableLayoutPanel 里没尺寸，Visible 变 true 后不强制布局会保持 0×0（2026-12-10 实测）
            if (hasPending && !wasVisible) _iterate.PerformLayout();
            var lines = new List<string>();
            if (unpushed?.Repos.Any(r => r.Ahead > 0) == true)
                lines.Add(Localization.T("IterUnpushedHint"));
            foreach (var repo in unpushed?.Repos ?? [])
            {
                if (repo.Ahead > 0)
                    lines.Add($"  {repo.Id}: {string.Format(Localization.T("IterUnpushedAhead"), repo.Ahead)}");
                else if (!string.IsNullOrEmpty(repo.Error))
                    lines.Add($"  {repo.Id}: {repo.Error}");
            }
            foreach (var repo in blocked)
                lines.Add($"  {repo.Id}: {repo.PushNote}");
            _txtPushStatus.Text = lines.Count > 0 ? string.Join(Environment.NewLine, lines) : Localization.T("IterUnpushedNone");
        }

        private async void OnRetryPush(object sender, EventArgs e)
        {
            if (_pushBusy) return;
            _pushBusy = true;
            _btnRetryPush.Enabled = false;
            try
            {
                var unpushed = await Loop.GitUnpushedAsync();
                var pending = (unpushed?.Repos ?? [])
                    .Where(r => r.Ahead > 0 && !r.PushBlocked)
                    .Select(r => r.Id)
                    .ToList();
                if (pending.Count == 0)
                {
                    UpdatePushStatus(unpushed);
                    return;
                }

                _txtPushStatus.Text = string.Format(Localization.T("IterRetryPushRunning"), string.Join(", ", pending));
                // 一个仓库一个请求，推完一个刷一行结果（与迭代窗口提交日志同一节奏）
                foreach (string id in pending)
                {
                    OpenLoop.Service.Source.GitCommitResult one = null;
                    try { one = await Loop.GitPushOnlyAsync([id]); }
                    catch (Exception ex) { one = new OpenLoop.Service.Source.GitCommitResult { Repos = [new OpenLoop.Service.Source.GitRepoResult { Id = id, Ok = false, Error = ex.Message }] }; }
                    var repo = one?.Repos?.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))
                        ?? new OpenLoop.Service.Source.GitRepoResult { Id = id, Ok = false, Error = "没有返回结果" };
                    string line = repo.Ok
                        ? $"✓ {id} {Localization.T("IterRetryPushDone")}"
                        : $"✗ {id} {repo.Error}";
                    AppendPushStatus(line);
                    foreach (var item in repo.Pushes)
                        AppendPushStatus("    " + (item.Ok ? "✓ " : "✗ ")
                            + (item.Mirror ? Localization.T("IterPushMirror") : Localization.T("IterPushOrigin"))
                            + " " + (item.Ok ? "" : item.Error));
                }
            }
            catch (Exception ex)
            {
                AppendPushStatus(Localization.T("IterRetryPushUnreachable") + " " + ex.Message);
            }
            finally
            {
                _pushBusy = false;
                _ = RefreshUnpushedAsync();
            }
        }

        private void AppendPushStatus(string line)
        {
            _txtPushStatus.Text = _txtPushStatus.Text.Length == 0
                ? line
                : _txtPushStatus.Text + Environment.NewLine + line;
        }

        private void OnAiConfig(object sender, EventArgs e)
        {
            // 先关掉设置窗，用户才能去 Loop 页答话；未保存的改动按「取消」处理（关窗后由宿主起会话）
            AiConfigPage = (_tabs.SelectedTab as AntdUI.TabPage)?.Text ?? "";
            DialogResult = DialogResult.Cancel;
            Close();
        }

        /// <summary>「改进此页」：进入控件拾取模式（再点一次本按钮 = 改进整个设置窗当前页）。</summary>
        private void OnImprovePage(object sender, EventArgs e)
        {
            var page = _tabs.SelectedTab as AntdUI.TabPage;
            string pageName = page?.Text ?? "";
            if (Owner is MainForm main)
                main.BeginImprovePick(sender as Control ?? _btnImprove, new ImproveTarget("设置页 Tab", pageName, "设置窗体",
                    $"{nameof(SettingsForm)} → AntdUI.Tabs[{_tabs.Pages.IndexOf(page)}] 页签"));
        }
    }
}
