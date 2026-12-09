using System.ComponentModel;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// 右侧栏的 Harness 页：管理本工作区的可演进参数（账本激活集、规则、考核题），
    /// 并触发演进 / 回滚。Worker 与 Loop 会话各挂一份，文案与行为保持同一套。
    /// </summary>
    public partial class HarnessView : UserControl
    {
        private Func<string> _workspace;
        private Func<AppSettings> _settings;
        private Func<string> _model;
        private Func<string> _effort;
        private Action<string, string, bool> _notify;

        public HarnessView()
        {
            InitializeComponent();
        }

        /// <summary>Bot 形态（§5.6）：没有 I，演进/回滚/评测/账本入口一律不出现，只留直配编辑。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool BotMode { get; set; }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool EvolveEnabled => _btnEvolve.Enabled;

        /// <summary>「Prompt」「AGENTS.md」按钮：宿主打开目标会话让模型改（用户不直接编辑文本）。</summary>
        internal event Action<string> EditTargetRequested;

        /// <summary>切了直配 / A/B 模式：宿主据此重开左栏目标（编辑面从正式文件换成候选包，反之亦然）。</summary>
        internal event Action ModeChanged;

        /// <summary>用户在「Harness 配置」窗体里点了「让Agent辅助我配置」：宿主按页名起一个 Loop 会话。</summary>
        internal event Action<string> AssistRequested;

        internal void Initialize(Func<string> workspace, Func<AppSettings> settings,
            Func<string> model, Func<string> effort, Action<string, string, bool> notify)
        {
            _workspace = workspace;
            _settings = settings;
            _model = model;
            _effort = effort;
            _notify = notify;
            _flow.SizeChanged += (_, _) => FitLabels();
            _lblStatus.TextChanged += (_, _) => FitLabels();
            _tips.SetToolTip(_lblDef, Localization.T("HarnessTipDef"));
            _tips.SetToolTip(_lblTasks, Localization.T("HarnessTipTasks"));
            FitLabels();
            Reload();
        }

        internal void SetBusy(bool busy)
        {
            UpdateEvolveEnabled();
            // 会话跑完一轮顺手刷新候选包状态：评测会话结束后这里能看到「可采纳」
            if (!busy) Reload();
        }

        /// <summary>重新读账本，刷新「def / 考核题」两行与演进按钮可用性。</summary>
        internal void Reload()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(Reload)); }
                catch (InvalidOperationException) { }
                return;
            }
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                _lblDef.Text = "def: —";
                _lblTasks.Text = Localization.T("Tasks") + ": —";
                FitLabels();
                UpdateEvolveEnabled();
                return;
            }

            try
            {
                var ledger = Ledger.Open(workspace);
                var current = ledger.Activations().LastOrDefault();
                if (current == null)
                {
                    _lblDef.Text = "def: " + Localization.T("HarnessDefUninitialized");
                }
                else
                {
                    var known = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                    _lblDef.Text = $"def: v{current.Version} · {ObjectSummary(current, known)}  ›";
                }

                _lblTasks.Text = Localization.T("Tasks")
                    + $": {TaskSet.Load(ledger.EvalDir).Tasks.Count} {Localization.T("TasksUnit")}  ›";
            }
            catch (Exception ex)
            {
                _lblDef.Text = "def: " + ex.Message;
                _lblTasks.Text = Localization.T("Tasks") + ": —";
            }
            RefreshMode();
            FitLabels();
            UpdateEvolveEnabled();
        }

        /// <summary>Harness 模式与候选包状态（直配 = 下一个会话直接生效；评测 = 先暂存候选包）。</summary>
        private void RefreshMode()
        {
            string workspace = Workspace;
            bool eval = HarnessMode.IsEval(workspace);
            _btnMode.Text = Localization.T(eval ? "HarnessModeEval" : "HarnessModeDirect");
            var pending = PromptCatalog.PendingKinds(workspace);
            string pendingText = pending.Count == 0
                ? Localization.T("HarnessCandidateNone")
                : Localization.T("HarnessCandidatePending").Replace("{0}",
                    string.Join(" / ", pending.Select(DescribeKind)));
            // 候选包状态优先：评测跑完、可采纳时这里就是入口提示
            string candidate = CandidateStore.Summary(workspace);
            _lblCandidate.Text = string.IsNullOrEmpty(candidate) ? pendingText : candidate;
            ApplyModeVisibility(eval);
        }

        /// <summary>
        /// 直配模式下这些都不是本轮的形态，留着重只会误导：候选包、题目草稿、评估报告、回滚全收起。
        /// 切回 A/B 评测时原样放出来。
        /// 「Harness问题」也只属于评测：harness 类 finding 只能走演进比选后再更新，直配下没有这条路。
        /// 对象编辑入口（编辑系统提示词 / 编辑 AGENTS.md / Harness 配置）两种模式都保留：
        /// 直配下改正式文件立刻生效，评测下编辑面自动换成候选包。
        /// 问题账本本身两种模式下都要能开：findings 分诊与源码处理与评测模式无关。
        /// </summary>
        private void ApplyModeVisibility(bool eval)
        {
            // Bot 形态（§5.6）：没有 I，演进/回滚/评测/考核题/账本全都不该出现；
            // 只留直配编辑（AGENTS.md、系统提示词、技能启停、Harness 配置）。
            if (BotMode)
            {
                _lblTasks.Visible = false;
                _btnDrafts.Visible = false;
                _btnReport.Visible = false;
                _btnEvolve.Visible = false;
                _btnRollback.Visible = false;
                _btnRule.Visible = false;
                _lblCandidate.Visible = false;
                _btnTriage.Visible = false;
                _btnSourceFindings.Visible = false;
                _btnPrompt.Visible = _btnAgents.Visible = _btnWorkspaceConfig.Visible = true;
                _sepLedger.Visible = false;
                return;
            }

            _lblTasks.Visible = eval;
            _btnDrafts.Visible = eval;
            _btnReport.Visible = eval;
            _btnEvolve.Visible = eval;
            _btnRollback.Visible = eval;
            _btnRule.Visible = eval;   // 新增规则与演进同组：直配下规则走「Harness 配置」窗体
            _lblCandidate.Visible = eval;
            // 对象编辑入口两种模式都保留：直配改正式文件，评测改候选包（TargetPane 已按 EditingPath 绑定）
            _btnPrompt.Visible = _btnAgents.Visible = _btnWorkspaceConfig.Visible = true;
            // 隔线上下都有内容（上：对象编辑 / 演进，下：账本入口），两种模式都保留
            _sepLedger.Visible = true;
        }

        private static string DescribeKind(string kind)
            => kind == PromptCatalog.AgentsKind ? "AGENTS.md" : Localization.T("HarnessSystemPrompt");

        private void OnToggleMode(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }
            bool eval = HarnessMode.IsEval(workspace);
            HarnessMode.Set(workspace, eval ? HarnessMode.Direct : HarnessMode.Eval);
            RefreshMode();
            FitLabels();
            Notify(Localization.T("HarnessModeTitle"),
                Localization.T(eval ? "HarnessSwitchedDirect" : "HarnessSwitchedEval"));
            ModeChanged?.Invoke();
        }

        private string Workspace => _workspace?.Invoke()?.Trim() ?? "";
        private string Model => _model?.Invoke()?.Trim() ?? "";
        private string Effort => _effort?.Invoke() ?? "";

        private void Notify(string title, string text, bool error = false)
            => _notify?.Invoke(title, text, error);

        private void UpdateEvolveEnabled()
        {
            if (!Directory.Exists(Workspace)) { _btnEvolve.Enabled = false; return; }
            if (Model.Length == 0) { _btnEvolve.Enabled = false; return; }
            var (baseUrl, _) = _settings().EndpointFor(Model);
            _btnEvolve.Enabled = !string.IsNullOrWhiteSpace(baseUrl);
        }

        private void OnFlowLayout(object sender, LayoutEventArgs e)
            => FlowButtons.Center(sender as FlowLayoutPanel);

        private void FitLabels()
        {
            // 顶部的 def / 考核题 / 状态与候选包说明都会随账本变长：
            // 只给固定宽度会被截断，按侧栏实际宽度重排并重新量高度（与 Worker 的 FitLoopLabels 同口径）。
            int width = Math.Max(120, _flow.ClientSize.Width - 28);
            foreach (var label in new[] { _lblDef, _lblTasks, _lblStatus, _lblCandidate, _lblHint })
                FitWrapped(label, width);
        }

        private static void FitWrapped(AntdUI.Label label, int width)
        {
            label.MaximumSize = new Size(width, 0);
            label.Width = width;
            int height = TextRenderer.MeasureText(
                label.Text,
                label.Font,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak).Height;
            label.Height = Math.Max(18, height + 2);
        }

        private void OnOpenDrafts(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            TaskDraftsForm.Open(FindForm(), workspace, SmokeBaselineAsync, Reload, Reload);
        }

        private void OnOpenReports(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            using var form = new EvalReportForm(workspace);
            form.ShowDialog(FindForm());
            Reload();
        }

        /// <summary>在某题上跑一次现役版本，判断题目是否有区分度（通过=可能过于简单）。</summary>
        private async Task<string> SmokeBaselineAsync(EvalTask task, CancellationToken ct)
        {
            string workspace = Workspace;
            var settings = _settings();
            string model = Model;
            var (baseUrl, _) = settings.EndpointFor(model);
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
                return Localization.T("HarnessNoEndpointBaseline");

            var ledger = Ledger.Open(workspace);
            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            var activation = ledger.Current;
            if (activation == null) return Localization.T("HarnessNoActivationBaseline");

            var runner = new AgentTaskRunner(
                _ => Reasoners.Create(settings, model, Effort, workspace),
                features, workspace, ledger.EvalDir, AppSettings.GlobalAgentsPath,
                globalSkillsPath: AppSettings.GlobalSkillsPath,
                contextLimit: ModelChoices.ContextLimit(model, settings));
            var outcome = await runner.RunAsync(task, activation, ct);
            return outcome.Passed
                ? Localization.T("BaselinePassed")
                : Localization.T("BaselineFailed");
        }

        /// <summary>「Harness问题」：打开问题账本，直接显示 Harness 方案页。</summary>
        private void OnEvolve(object sender, EventArgs e) => OpenLedger(LedgerForm.TabHarness);

        /// <summary>「问题分诊」「源码问题」：同一个账本窗口，直接落到对应页签。</summary>
        private void OnOpenLedgerTab(object sender, EventArgs e)
        {
            if (sender == _btnTriage) OpenLedger(LedgerForm.TabUnknown);
            else if (sender == _btnSourceFindings) OpenLedger(LedgerForm.TabSource);
            else if (sender == _btnVerify) OpenLedger(LedgerForm.TabVerifyManual);
            else OpenLedger(LedgerForm.TabHarness);
        }

        private void OpenLedger(int initialTab)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            LedgerForm.Open(FindForm(), workspace, _settings, () => Model, () => Effort, Notify,
                initialTab, onClosed: () => Reload());
        }

        private async void OnRollback(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            int currentVersion;
            try
            {
                var current = Ledger.Open(workspace).Current;
                if (current == null || current.Version <= 1)
                {
                    Notify(Localization.T("NoEarlierVersion"), Localization.T("AlreadyFirstVersion"));
                    return;
                }
                currentVersion = current.Version;
            }
            catch (Exception ex)
            {
                Notify(Localization.T("LedgerReadFailed"), ex.Message, error: true);
                return;
            }

            int target = currentVersion - 1;
            if (MessageBox.Show(FindForm(),
                    string.Format(Localization.T("HarnessRollbackAsk"), target, currentVersion + 1),
                    Localization.T("HarnessRollbackTitle"), MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;

            try
            {
                using var loop = new LoopApiClient();
                var version = await loop.RollbackAsync(workspace, target);
                Reload();
                _lblStatus.Text = Localization.T("Status") + string.Format(Localization.T("StatusRolledBackTo"), target, version);
                Notify(Localization.T("RolledBack"), string.Format(Localization.T("CurrentVersion"), version));
            }
            catch (Exception ex)
            {
                AppLog.Error(Localization.T("RollbackFailed"), ex);
                Notify(Localization.T("RollbackFailed"), ex.Message, error: true);
            }
        }

        private async void OnAddRule(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            var settings = _settings();
            string model = Model;
            var (baseUrl, _) = settings.EndpointFor(model);
            baseUrl = baseUrl?.Trim() ?? "";
            if (baseUrl.Length == 0 || model.Length == 0)
            {
                Notify(Localization.T("MissingConfig"), Localization.T("HarnessNeedEndpointAndModel"), error: true);
                return;
            }
            using var form = new RuleForm((name, text, ct) =>
                RuleAssistant.ImproveAsync(
                    Reasoners.Create(settings, model, Effort, workspace), name, text, ct));
            if (form.ShowDialog(FindForm()) != DialogResult.OK) return;

            try
            {
                using var loop = new LoopApiClient();
                var id = await loop.AddRuleAsync(workspace, form.RuleName, form.RuleText);
                Reload();
                Notify(Localization.T("RuleRegistered"), string.Format(Localization.T("RuleRegisteredBody"), id));
            }
            catch (Exception ex)
            {
                AppLog.Error(Localization.T("RuleRegisterFailed"), ex);
                Notify(Localization.T("RuleRegisterFailed"), ex.Message, error: true);
            }
        }

        /// <summary>「Harness 配置」：打开本工作区的配置窗体（技能 / 规则 / 限制 / 护栏）。</summary>
        private void OnWorkspaceConfig(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            WorkspaceHarnessForm.Open(FindForm(), workspace, HarnessObjects.Skill,
                page => AssistRequested?.Invoke(page), onClosed: () => Reload());
        }

        private void OnShowDefinitions(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            try
            {
                var ledger = Ledger.Open(workspace);
                var current = ledger.Current;
                if (current == null)
                {
                    Notify(Localization.T("HarnessNoActivation"), Localization.T("HarnessNoActivationBody"), error: true);
                    return;
                }

                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var active = current.Features.Select(r => r?.Id).Where(id => id != null).ToHashSet(StringComparer.Ordinal);
                var sb = new StringBuilder();
                sb.AppendLine(string.Format(Localization.T("HarnessCurrentHeader"), current.Version, current.At, current.By));
                if (!string.IsNullOrWhiteSpace(current.Note)) sb.AppendLine(current.Note);
                sb.AppendLine();
                sb.AppendLine(string.Format(Localization.T("HarnessEnabled"), current.Features.Count));
                foreach (string kind in ObjectKinds.Append("other"))
                {
                    var group = current.Features
                        .Where(r => r?.Id != null
                            && (features.TryGetValue(r.Id, out var f) ? f.Kind : "other")
                            == (kind == "other" ? "other" : kind))
                        .ToList();
                    if (group.Count == 0) continue;
                    sb.AppendLine();
                    sb.AppendLine($"## {ObjectName(kind)}（{group.Count}）");
                    foreach (var reference in group)
                    {
                        features.TryGetValue(reference.Id, out var feature);
                        sb.AppendLine();
                        sb.AppendLine($"[{feature?.Kind ?? "?"}] {reference.Id}");
                        if (!string.IsNullOrWhiteSpace(feature?.Problem))
                            sb.AppendLine("  " + Localization.T("HarnessProblemLabel") + feature.Problem);
                        string payload = PayloadText(feature);
                        if (!string.IsNullOrWhiteSpace(payload))
                            sb.AppendLine("  " + Localization.T("HarnessContentLabel") + payload);
                        if (reference.Params is { Count: > 0 })
                            sb.AppendLine("  " + Localization.T("HarnessParamsLabel") + string.Join(", ",
                                reference.Params.Select(p => $"{p.Key}={p.Value}")));
                    }
                }

                var dormant = features.Values
                    .Where(f => !active.Contains(f.Id))
                    .OrderBy(f => f.Id, StringComparer.Ordinal)
                    .ToList();
                if (dormant.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format(Localization.T("HarnessDormant"), dormant.Count));
                    foreach (var feature in dormant)
                        sb.AppendLine($"[{feature.Kind}] {feature.Id}");
                }

                ShowText(Localization.T("HarnessDefsTitle"), sb.ToString());
            }
            catch (Exception ex)
            {
                AppLog.Error(Localization.T("HarnessReadFeaturesFailed"), ex);
                Notify(Localization.T("HarnessReadFailed"), ex.Message, error: true);
            }
        }

        private void OnShowTasks(object sender, EventArgs e)
        {
            string workspace = Workspace;
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("PickWorkspace"), Localization.T("WorkspaceMissing") + workspace, error: true);
                return;
            }

            try
            {
                var ledger = Ledger.Open(workspace);
                var tasks = TaskSet.Load(ledger.EvalDir);
                var sb = new StringBuilder();
                sb.AppendLine(Localization.T("HarnessDirLabel") + Path.Combine(ledger.EvalDir, "tasks"));
                sb.AppendLine(string.Format(Localization.T("HarnessTaskCount"), tasks.Tasks.Count));
                foreach (var task in tasks.Tasks)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format(Localization.T("HarnessTaskLine"), task.Id, task.Source, task.Checks.Count));
                    if (!string.IsNullOrWhiteSpace(task.Problem)) sb.AppendLine(task.Problem);
                    if (!string.IsNullOrWhiteSpace(task.Prompt)) sb.AppendLine(Localization.T("HarnessPromptLabel") + task.Prompt);
                }

                ShowText(Localization.T("HarnessTasksTitle"), sb.ToString());
            }
            catch (Exception ex)
            {
                AppLog.Error(Localization.T("HarnessReadTasksFailed"), ex);
                Notify(Localization.T("HarnessReadFailed"), ex.Message, error: true);
            }
        }

        private static readonly string[] ObjectKinds = ["prompt", "skill", "rule", "limit", "guard", "hook", "mcp"];

        private static string ObjectName(string kind) => kind switch
        {
            "prompt" => "Prompt",
            "skill" => "Skill",
            "rule" => "Rule",
            "limit" => "Limit",
            "guard" => "Guard",
            "hook" => "Hook",
            "mcp" => "MCP",
            _ => "Other"
        };

        /// <summary>激活集按七类对象计数：Prompt / Skill / Rule / Limit / Guard / Hook / MCP。</summary>
        private static string ObjectSummary(
            ActivationRecord activation, IReadOnlyDictionary<string, FeatureRecord> features)
        {
            var counts = ObjectKinds.ToDictionary(k => k, _ => 0);
            foreach (var reference in activation.Features)
            {
                if (reference?.Id == null) continue;
                string kind = features.TryGetValue(reference.Id, out var feature) ? feature.Kind : null;
                if (kind != null && counts.ContainsKey(kind)) counts[kind]++;
            }
            return string.Join(" · ", ObjectKinds.Select(k => $"{ObjectName(k)} {counts[k]}"));
        }

        private static string PayloadText(FeatureRecord feature)
        {
            if (feature == null) return "";
            try
            {
                var payload = feature.Payload;
                if (payload.ValueKind == JsonValueKind.String) return payload.GetString() ?? "";
                if (payload.ValueKind == JsonValueKind.Undefined || payload.ValueKind == JsonValueKind.Null) return "";
                if (payload.ValueKind == JsonValueKind.Object)
                    return string.Join(", ", payload.EnumerateObject().Select(p => $"{p.Name}={p.Value}"));
                return payload.ToString();
            }
            catch
            {
                return "";
            }
        }

        private void ShowText(string title, string text)
        {
            var box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 9.5F),
                Text = text
            };
            // AntdUI Modal 会对其内容控件再乘一次 DPI（实测 250% 下 ×2.5），
            // 所以这里按 96-DPI 单位给尺寸，封顶值也换算到同一单位，最终物理尺寸才不会超出屏幕。
            var screen = Screen.PrimaryScreen?.WorkingArea ?? Rectangle.Empty;
            float scale = DeviceDpi / 96f;
            int maxW96 = screen.Width > 0 ? (int)(screen.Width * 4 / 5 / scale) : 700;
            int maxH96 = screen.Height > 0 ? (int)(screen.Height * 4 / 5 / scale) : 500;
            box.Width = Math.Min(620, maxW96);
            box.Height = Math.Min(420, maxH96);
            var owner = FindForm();
            if (owner != null) AntdUI.Modal.open(owner, title, (object)box);
        }
    }
}
