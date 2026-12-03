namespace OpenLoop.App
{
    partial class HarnessView
    {
        private System.ComponentModel.IContainer components = null;

        private FlowLayoutPanel _flow;
        private AntdUI.Label _lblDef;
        private AntdUI.Label _lblTasks;
        private AntdUI.Label _lblStatus;
        private AntdUI.Button _btnDrafts;
        private AntdUI.Button _btnReport;
        private AntdUI.Button _btnEvolve;
        private AntdUI.Button _btnRollback;
        private AntdUI.Button _btnRule;
        private AntdUI.Button _btnPrompt;
        private AntdUI.Button _btnAgents;
        private AntdUI.Button _btnWorkspaceConfig;
        private AntdUI.Button _btnMode;
        private AntdUI.Button _btnTriage;
        private AntdUI.Button _btnSourceFindings;
        private AntdUI.Button _btnVerify;
        private AntdUI.Button _btnImprove;
        private SunkenSeparator _sepLedger;
        private AntdUI.Label _lblCandidate;
        private AntdUI.Label _lblHint;
        private ToolTip _tips;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tips?.Dispose();
                if (components != null) components.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();

            _flow = new FlowLayoutPanel();
            _lblDef = new AntdUI.Label();
            _lblTasks = new AntdUI.Label();
            _lblStatus = new AntdUI.Label();
            _btnDrafts = new AntdUI.Button();
            _btnReport = new AntdUI.Button();
            _btnEvolve = new AntdUI.Button();
            _btnRollback = new AntdUI.Button();
            _btnRule = new AntdUI.Button();
            _btnTriage = new AntdUI.Button();
            _btnSourceFindings = new AntdUI.Button();
            _btnVerify = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();
            _sepLedger = new SunkenSeparator();
            _btnPrompt = new AntdUI.Button();
            _btnAgents = new AntdUI.Button();
            _btnWorkspaceConfig = new AntdUI.Button();
            _btnMode = new AntdUI.Button();
            _lblCandidate = new AntdUI.Label();
            _lblHint = new AntdUI.Label();

            _flow.Dock = DockStyle.Fill;
            _flow.FlowDirection = FlowDirection.TopDown;
            _flow.WrapContents = false;
            _flow.AutoScroll = true;
            _flow.Layout += OnFlowLayout;

            _lblDef.AutoSize = false;
            _lblDef.TextMultiLine = true;
            _lblDef.Width = 236;
            _lblDef.Height = 18;
            _lblDef.Text = "def: —";
            _lblDef.Font = new Font("Segoe UI", 9F);
            _lblDef.ForeColor = UiStyle.Muted;
            _lblDef.Margin = new Padding(0, 0, 0, 8);
            _lblDef.Cursor = Cursors.Hand;
            _lblDef.Click += OnShowDefinitions;

            _lblTasks.AutoSize = false;
            _lblTasks.TextMultiLine = true;
            _lblTasks.Width = 236;
            _lblTasks.Height = 18;
            _lblTasks.Text = Localization.T("Tasks") + ": —";
            _lblTasks.Font = new Font("Segoe UI", 9F);
            _lblTasks.ForeColor = UiStyle.Muted;
            _lblTasks.Margin = new Padding(0, 0, 0, 8);
            _lblTasks.Cursor = Cursors.Hand;
            _lblTasks.Click += OnShowTasks;

            _lblStatus.AutoSize = false;
            _lblStatus.TextMultiLine = true;
            _lblStatus.Width = 236;
            _lblStatus.Height = 18;
            _lblStatus.Text = Localization.T("Status") + ": —";
            _lblStatus.Font = new Font("Segoe UI", 9F);
            _lblStatus.ForeColor = UiStyle.Text;
            _lblStatus.Margin = new Padding(0, 0, 0, 16);

            _btnMode.Name = "btnMode";
            _btnMode.Text = Localization.T("HarnessModeDirect");
            _btnMode.Radius = 8;
            _btnMode.Height = 34;
            _btnMode.Width = 236;
            _btnMode.IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Text);
            _btnMode.Margin = new Padding(0, 0, 0, 8);
            _btnMode.Click += OnToggleMode;

            _btnDrafts.Name = "btnDrafts";
            _btnDrafts.Text = Localization.T("TaskDrafts");
            _btnDrafts.Radius = 8;
            _btnDrafts.Height = 34;
            _btnDrafts.Width = 236;
            _btnDrafts.IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Text);
            _btnDrafts.Margin = new Padding(0, 0, 0, 8);
            _btnDrafts.Click += OnOpenDrafts;

            _btnReport.Name = "btnReport";
            _btnReport.Text = Localization.T("EvalReports");
            _btnReport.Radius = 8;
            _btnReport.Height = 34;
            _btnReport.Width = 236;
            _btnReport.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnReport.Margin = new Padding(0, 0, 0, 8);
            _btnReport.Click += OnOpenReports;

            _btnEvolve.Name = "btnEvolve";
            _btnEvolve.Text = Localization.T("LedgerHarnessFindings");
            _btnEvolve.Radius = 8;
            _btnEvolve.Height = 34;
            _btnEvolve.Width = 236;
            _btnEvolve.IconSvg = UiIcons.Of(UiIcons.Refresh, UiStyle.Text);
            _btnEvolve.Margin = new Padding(0, 0, 0, 8);
            _btnEvolve.Click += OnEvolve;

            // 「问题分诊」「源码问题」：打开问题账本并直接落到对应页签（未分诊 / 源码）。
            // 不随 Harness 模式切换隐藏，且归入隔线下方——与对象编辑入口同属两种模式都有的固定入口
            _btnTriage.Name = "btnTriage";
            _btnTriage.Text = Localization.T("LedgerTriage");
            _btnTriage.Radius = 8;
            _btnTriage.Height = 34;
            _btnTriage.Width = 236;
            _btnTriage.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnTriage.Margin = new Padding(0, 0, 0, 8);
            _btnTriage.Click += OnOpenLedgerTab;

            _btnSourceFindings.Name = "btnSourceFindings";
            _btnSourceFindings.Text = Localization.T("LedgerSourceFindings");
            _btnSourceFindings.Radius = 8;
            _btnSourceFindings.Height = 34;
            _btnSourceFindings.Width = 236;
            _btnSourceFindings.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnSourceFindings.Margin = new Padding(0, 0, 0, 8);
            _btnSourceFindings.Click += OnOpenLedgerTab;

            // 「回归核验」：改动后待核验的点（等下一轮构建/换版后处理），打开账本的人工核验页
            _btnVerify.Name = "btnVerify";
            _btnVerify.Text = Localization.T("LedgerVerify");
            _btnVerify.Radius = 8;
            _btnVerify.Height = 34;
            _btnVerify.Width = 236;
            _btnVerify.IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text);
            _btnVerify.Margin = new Padding(0, 0, 0, 8);
            _btnVerify.Click += OnOpenLedgerTab;

            //「改进此页」：对 Harness 侧栏页起改进 Loop 会话（宿主是 MainForm 时才可用）
            _btnImprove.Name = "btnImprove";
            _btnImprove.Radius = 8;
            _btnImprove.Height = 34;
            _btnImprove.Width = 34;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text);
            _btnImprove.Margin = new Padding(0, 0, 0, 8);
            _btnImprove.Click += OnImprovePage;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            _btnRollback.Name = "btnRollback";
            _btnRollback.Text = Localization.T("Rollback");
            _btnRollback.Radius = 8;
            _btnRollback.Height = 34;
            _btnRollback.Width = 236;
            _btnRollback.IconSvg = UiIcons.Of(UiIcons.Undo, UiStyle.Text);
            _btnRollback.Margin = new Padding(0, 0, 0, 4);
            _btnRollback.Click += OnRollback;

            _btnRule.Name = "btnRule";
            _btnRule.Text = Localization.T("RuleAddTitle");
            _btnRule.Radius = 8;
            _btnRule.Height = 34;
            _btnRule.Width = 236;
            _btnRule.IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Text);
            _btnRule.Margin = new Padding(0, 0, 0, 4);
            _btnRule.Click += OnAddRule;

            // 3D 下沉隔线（SunkenSeparator）：只有上下两条边——上沿背光压暗、下沿比上沿浅（受光），没有槽底。
            // 端头 smoothstep 渐隐。上半是本工作区的可演进对象入口（直配：对象编辑；评测：演进/考核题），
            // 下半是两种模式都有的账本入口（问题分诊 / 源码问题）。
            // Tag="center" 让 FlowButtons.Center 把它相对按钮组居中。
            // 尺寸由控件自己按 DPI 算（DipWidth 118 DIP、Thickness 2 DIP = 上下沿各 1 DIP），
            // 这里不要再写死 Width/Height
            _sepLedger = new SunkenSeparator();
            _sepLedger.Tag = "center";
            _sepLedger.DipWidth = 118;              // 不超过按钮宽度（236）的一半
            _sepLedger.Thickness = 2;               // 2 DIP（上下沿各 1 DIP），控件按 DeviceDpi 换算成物理像素
            _sepLedger.Fade = 36;                   // 端头渐隐（DIP，同样按 DPI 换算）
            _sepLedger.Contrast = 0.4f;
            _sepLedger.BackColor = UiStyle.Surface;
            _sepLedger.Margin = new Padding(59, 4, 59, 8);

            _btnPrompt.Name = "btnPrompt";
            _btnPrompt.Text = Localization.T("HarnessPromptObject");
            _btnPrompt.Radius = 8;
            _btnPrompt.Height = 34;
            _btnPrompt.Width = 236;
            _btnPrompt.IconSvg = UiIcons.Of(UiIcons.Edit, UiStyle.Text);
            _btnPrompt.Margin = new Padding(0, 0, 0, 8);
            _btnPrompt.Click += (_, _) => EditTargetRequested?.Invoke("prompt");

            _btnAgents.Name = "btnAgents";
            _btnAgents.Text = Localization.T("HarnessAgentsObject");
            _btnAgents.Radius = 8;
            _btnAgents.Height = 34;
            _btnAgents.Width = 236;
            _btnAgents.IconSvg = UiIcons.Of(UiIcons.Edit, UiStyle.Text);
            _btnAgents.Margin = new Padding(0, 0, 0, 4);
            _btnAgents.Click += (_, _) => EditTargetRequested?.Invoke("agents");

            //「Harness 配置」：工作区 Harness 配置窗体（技能 / 规则 / 限制 / 护栏四类），
            //放在「编辑 AGENTS.md」下方——两者都是本工作区可演进对象的入口
            _btnWorkspaceConfig.Name = "btnWorkspaceConfig";
            _btnWorkspaceConfig.Text = Localization.T("HarnessConfigObject");
            _btnWorkspaceConfig.Radius = 8;
            _btnWorkspaceConfig.Height = 34;
            _btnWorkspaceConfig.Width = 236;
            _btnWorkspaceConfig.IconSvg = UiIcons.Of(UiIcons.Settings, UiStyle.Text);
            _btnWorkspaceConfig.Margin = new Padding(0, 0, 0, 8);
            _btnWorkspaceConfig.Click += OnWorkspaceConfig;

            _lblCandidate.AutoSize = false;
            _lblCandidate.TextMultiLine = true;
            _lblCandidate.Width = 236;
            _lblCandidate.Height = 20;
            _lblCandidate.Text = Localization.T("HarnessCandidateNone");
            _lblCandidate.Font = new Font("Segoe UI", 8F);
            _lblCandidate.ForeColor = UiStyle.Muted;
            _lblCandidate.Margin = new Padding(0, 2, 0, 6);

            _lblHint.AutoSize = false;
            _lblHint.TextMultiLine = true;
            _lblHint.Width = 236;
            _lblHint.Height = 60;
            _lblHint.Text = Localization.T("HarnessHint");
            _lblHint.Font = new Font("Segoe UI", 8F);
            _lblHint.ForeColor = UiStyle.Muted;
            _lblHint.Margin = new Padding(0, 12, 0, 0);

            _flow.Controls.Add(_lblDef);
            _flow.Controls.Add(_lblTasks);
            _flow.Controls.Add(_lblStatus);
            _flow.Controls.Add(_btnMode);
            _flow.Controls.Add(_btnDrafts);
            _flow.Controls.Add(_btnReport);
            _flow.Controls.Add(_btnEvolve);
            _flow.Controls.Add(_btnRollback);
            _flow.Controls.Add(_btnRule);
            // 对象编辑入口（编辑系统提示词 / 编辑 AGENTS.md / Harness 配置）：直配模式下的主入口，放隔线上方
            _flow.Controls.Add(_btnPrompt);
            _flow.Controls.Add(_btnAgents);
            _flow.Controls.Add(_btnWorkspaceConfig);
            _flow.Controls.Add(_sepLedger);
            _flow.Controls.Add(_btnTriage);
            _flow.Controls.Add(_btnSourceFindings);
            _flow.Controls.Add(_btnVerify);
            _flow.Controls.Add(_btnImprove);
            _flow.Controls.Add(_lblCandidate);
            _flow.Controls.Add(_lblHint);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Surface;
            Controls.Add(_flow);
        }
    }
}
