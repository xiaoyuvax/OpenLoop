using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using ChatFlow;
using OpenLoop.App.Remote;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Trace;
using OpenLoop.Service.Config;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Media;
using OpenLoop.Service.Pending;
using OpenLoop.Service.Plugins;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// 单个会话的界面与执行逻辑（对话、输入框、模型选择、Loop 侧栏）。
    /// 一个实例对应一个 <see cref="Session"/>；页面被关闭时视图仍然存活。
    /// </summary>
    public partial class SessionView : ChatViewBase
    {
        private Func<AppSettings> _settings;
        private CancellationTokenSource _cts;
        private bool _fillingImages;
        private ModelPicker _picker;
        private string _mode = "task";
        private string _model = "";
        private string _effort = "";
        /// <summary>正在跑的那一轮实际用的模型/强度/上下文窗口；空模型 = 没在跑（详情页回落到下拉值）。</summary>
        private string _activeModel = "";
        private string _activeEffort = "";
        private int _activeContextLimit;
        private int? _ctxTokens;
        private bool _initializing;
        private bool _layoutReady;
        private readonly Dictionary<ChatTurn, string> _turnCheckpoints = [];
        private string _tracePath = "";

        /// <summary>上一次并进界面的 A 快照版本；相同就整段跳过（轮询 4 次/秒，历史越长越贵）。</summary>
        private int _snapshotRevision = -1;

        /// <summary>
        /// 非激活会话的运行中快照先攒最新一帧，切回前台再映射。turns 清洗（StripSafetyLines / AttachTranscript /
        /// RefreshChat → RebuildItems）是 UI 线程热点，后台每 250ms 跑一次会随会话数线性抢占界面（切页与输入卡顿的根因）。
        /// 终态帧不延迟：收尾逻辑要读会话正文，且终态只来一次。
        /// </summary>
        private WorkerSessionSnapshot _deferredSnapshot;
        private bool _snapshotDirty;

        /// <summary>已通报过的限流序号；第一帧只对齐序号（重开早先被限流过的会话不弹通知）。</summary>
        private int _throttleSeq;
        private bool _throttlePrimed;

        /// <summary>已通报过的安全审查告知序号；第一帧只对齐序号（重开旧会话不弹通知）。</summary>
        private int _securitySeq;
        private bool _securityPrimed;

        /// <summary>每轮上次清洗过的原始正文；原样没变就不再跑正则、不再重挂 transcript。</summary>
        private readonly Dictionary<ChatTurn, string> _rawAnswers = [];

        /// <summary>已经挂过收尾 transcript 的轮次。</summary>
        private readonly HashSet<ChatTurn> _attachedTranscripts = [];

        /// <summary>「后台」页：宿主后台命令明细（标签、状态、已跑时长、日志路径）。</summary>
        private BackgroundTasksView _tasksView;

        /// <summary>访问 A 的 /api/sessions；界面不再自己跑 Agent。</summary>
        private WorkerApiClient _client;
        private readonly HashSet<string> _answeredPrompts = [];

        /// <summary>工具栏选中的生图模型（仅选区画工具用，不改变聊天模型）。</summary>
        private string _imageModel;

        /// <summary>生图档位（分辨率/长宽比），存 settings 跨进程生效；空 = 自动。</summary>
        private string _imageProfile = "";

        /// <summary>正在显示的生图上拉菜单。</summary>
        private Form _imagePicker;

        /// <summary>访问 I 的 /api/loop/*；演进与回滚的写入口在 I。</summary>
        private LoopApiClient _loopClient;

        private WorkerApiClient Client => _client ??= new WorkerApiClient();
        private LoopApiClient Loop => _loopClient ??= new LoopApiClient();

        /// <summary>
        /// A 的 Pending 是本会话排队项的唯一真相源；这一份 _queue 只做界面镜像，
        /// 供 PendingQueueView / TiledView 渲染，不再负责发送或打断。
        /// </summary>
        private readonly PendingQueue _queue = new();
        private bool _mirrorFromSnapshot;


        /// <summary>下一轮 SendTask 是否算「宿主消息」（整批都是宿主拼的）：界面折成一行、淡黄底。</summary>
        private bool _noticeBatch;
        private string _noticeKind;

        public SessionView()
        {
            InitializeComponent();
            _txtInput.VerifyKeyboard += OnComposerKeyboard;
            // 后台命令明细页（Shell background=true）：任务由快照推进来，点日志进「文件」页
            _tasksView = new BackgroundTasksView { Dock = DockStyle.Fill, Visible = false };
            _tasksView.OpenLog = ShowFilePage;
            _tasksView.KillTask = t => KillBackgroundTask(t);
            _sideHost.Controls.Add(_tasksView);
            // 「后台」页按需出现：有后台命令在跑时才插这一页（见 ApplyTasks）
        }

        internal void Initialize(Session session, Func<AppSettings> settings)
        {
            Session = session;
            _settings = settings;
            _picker = new ModelPicker(_selProvider, _selModel, _freeSwitch, _selEffort, settings);
            //初始化时按会话恢复的模型/力度不能被当成「用户改了设置」写回全局
            _initializing = true;

            var current = settings();
            //重开会话按它上次用的模型/力度恢复；新会话用最近用过的第一条
            //模型恢复与历史加载共用同一份 entries：几十 MB 的 JSON 解析两遍，点开大会话就是秒级卡顿
            var savedEntries = ChatHistory.Read(session.Workspace, session.Id);
            var (savedModel, savedEffort) = ChatHistory.LastModelFrom(savedEntries);
            _model = !string.IsNullOrWhiteSpace(savedModel) ? savedModel : ModelCatalog.DefaultModel(current);
            if (string.IsNullOrWhiteSpace(_model)) _model = "openrouter/free";
            _effort = savedEffort ?? current.ReasoningEffort ?? "";
            _imageProfile = current.ImageProfile ?? "";
            _picker.OnlyFree = current.OnlyFreeModels;

            _lblTitle.Text = session.Title;
            _tips.SetToolTip(_btnSummary, Localization.T("用当前模型重新总结会话标题"));
            _tips.SetToolTip(_btnAttach, Localization.T("添加附件（也可拖放或粘贴文件/图片）"));
            _lblPath.Text = UiStyle.ShortPath(session.Workspace);
            _tips.SetToolTip(_lblPath, session.Workspace + Localization.T("（点击在资源管理器中打开）"));
            _chat.PlaceholderText = Localization.T("NoMessages");
            //每轮都落过盘，但要在这里读回来，否则重启后会话是空的；
            //不再重复读文件：Initialize 开头读的那份 entries 直接投影（transcript 走延迟回读）
            var saved = ChatStore.Turns(savedEntries, ChatHistory.PathFor(session.Workspace, session.Id));
            if (saved.Count > 0)
            {
                session.Book.ReplaceAll(saved, null);
                // 默认折叠状态按全局设置落定：ChatFlow 对未设值的轮次按「有时间线就展开」兜底，不认设置；
                // 冷历史仍一律收起（保渲染量），由下面的 ColdLoad 决定
                if (!session.ColdHistory)
                {
                    bool expanded = _settings().ThinkingExpandedByDefault;
                    foreach (var t in session.Book.Turns) t.ThinkingExpanded = expanded;
                }
                // 冷历史（本次启动前活跃）：轮次标记折叠默认值，打开时折叠区/代码块一律收起（ChatFlow.ColdLoadMode 消费）
                if (session.ColdHistory)
                    foreach (var t in session.Book.Turns) t.ColdLoad = true;
                _chat.ColdLoadMode = session.ColdHistory;
                // 列表的「步数」取最后一轮（与运行中的同步口径一致）；宿主消息不算
                session.Steps = saved.LastOrDefault(t => t.User != null)?.ToolStepCount ?? 0;
                // 旧索引没有步数：打开一次就补上，列表里不用再读整份对话文件
                if (session.Steps > 0) ChatStore.Touch(session.Workspace, session.Id, null, session.Steps);
            }
            // 老会话从来没有标题（自动总结失败一次就放弃过），或只有「转交 09:05」这类占位：
            // 打开时补一次（与 LoopView 同口径）。A 侧的生成只在收尾时发生，旧会话碰不到。
            // 每个会话本进程只补一次：反复开同一个会话不该反复打模型。
            if (!session.ManualTitle && saved.Count > 0
                && OpenLoop.Service.Worker.SessionTitles.NeedsTitle(session.CustomTitle)
                && TitleBackfill.Mark(session.Workspace, session.Id))
                _ = SummarizeTitleAsync(force: false);
            _chat.UndoRequested += OnChatUndo;
            _chat.CopyRequested += OnChatCopy;
            _chat.LinkClicked += OnChatLinkClicked;
            _chat.SessionTitle = id => (FindForm() as MainForm)?.SessionTitleById(id);
            _chat.SessionMention = title => (FindForm() as MainForm)?.SessionMentionTarget(title);
            _chat.FindingTip = id => (FindForm() as MainForm)?.FindingTipById(id, Session?.Workspace);
            _chat.TableAppClicked += OnChatTableAppClicked;
            _chat.ImagePreviewRequested += (_, e) => ImageRowPreview.Show(_chat, e);
            _chat.EvalTagClicked += OnChatEvalTagClicked;
            _chat.ThinkingClicked += OnChatThrottleClicked;
            _chat.ThinkingActionClicked += (_, _) => SendThinking(ThinkingFinishText);
            _chat.ThinkingMenuRequested += OnChatThinkingMenu;
            _chat.SetThinkingActionText(Localization.T("让他收尾"));
            // 与 Loop 页一致：ChatFlow 右键「操作」与右上角工具栏共用这三个动作
            _chat.SelectionActions =
            [
                new ChatSelectionAction("copy", Localization.T("复制")),
                new ChatSelectionAction("loop", Localization.T("转给 Loop")),
                new ChatSelectionAction("delete", Localization.T("删除"))
            ];
            _chat.SelectionActionRequested += (_, e) => RunSelectionAction(e.Key);
            _chat.SelectionModeChanged += (_, _) =>
            {
                if (_chkSelect.Checked != _chat.ShowSelection) _chkSelect.Checked = _chat.ShowSelection;
            };
            _chat.SelectionChanged += (_, _) => UpdateSelectionMenu();
            _chat.FlashInterval = FlashIntervalMs(session.Workspace);   // 工具闪现区节拍（账本可演化）
            _chat.Bind(session.Book);
            UpdateSelectionMenu();
            SelectEffort(_effort);
            // 会话恢复的模型可能属于某个提供商：提供商下拉也跟着选中它（此前一律停在「全部提供商」）。
            // 先填好提供商列表再按模型反查，否则 Items 还是空的；用 Select 原样保留模型，不退回该提供商的第一条。
            _picker.FillProviders();
            _model = _picker.Select(_model);
            FillImages();
            // 服务型插件/dsh 还在后台起进程：就绪后再补一次全量重填（Initialize 里不再走 FillModels）
            PluginRefill.WhenReady(this, FillModels);
            SelectTips.Bind(_tips, _selProvider, _selModel);
            // 强度下拉是「图标 + 一个字」的窄控件：提示写「思维强度：高」+ 一句解释，
            // 只显示值没有意义（用户看得见选中内容，缺的是这一项指什么）
            SelectTips.Bind(_tips, Localization.T("思维强度"), Localization.T("EffortHint"), _selEffort);
            AttachmentsUi.EnableDrop(_inputArea, AddDroppedFiles);
            _pending.Bind(_queue);
            _pending.EditRequested += BeginEdit;
            _pending.ImmediateRequested += OnImmediateRequested;
            _pending.SendNowRequested += OnQueueSendNow;
            _pending.AgentNoteRemoved += index => _ = PendingOpAsync(index, "remove");
            _pending.AgentNoteSendNow += index => _ = PendingOpAsync(index, "send");
            _pending.Removed += item =>
            {
                DropEdit(item);
                int index = IndexOfQueued(item);
                if (index >= 0) _ = PendingOpAsync(index, "remove");
            };
            // 启动时先看 A 的快照：A 内存里的 Pending 是真相源，PendingStore 只是旧版本的镜像缓存。
            // 这里不发起网络请求，首次 ApplySnapshot 会用 A 的 Pending 覆盖这份缓存。
            var savedQueue = PendingStore.Load(session.Workspace, session.Id);
            _queue.Restore(savedQueue.Items, savedQueue.Paused);
            _queue.Changed += () =>
            {
                if (!_mirrorFromSnapshot) PendingStore.Save(Session.Workspace, Session.Id, _queue);
            };
            _pending.Sync();
            SetMode("task");
            RefreshLedgerInfo();
            UpdateContext(null);

            _lblStatus.TextChanged += OnStatusTextChanged;
            _loopFlow.SizeChanged += (_, _) => FitLoopLabels();
            _chat.SurveySubmitted += OnSurveySubmitted;
            OpenLoop.Core.Store.SurveyStore.Changed += OnSurveyChanged;
            _chat.SurveySkipped += (_, _) => { };
            LoadSurveys();
            ModelCatalog.Changed += OnCatalogChanged;
            // OpenCode 目录异步刷新（Build 里 EnsureFresh 触发）：就绪/重刷后重填下拉
            OpenLoop.Service.Models.OpenCodeHub.Changed += OnCatalogChanged;
            Disposed += (_, _) =>
            {
                ModelCatalog.Changed -= OnCatalogChanged;
                OpenLoop.Service.Models.OpenCodeHub.Changed -= OnCatalogChanged;
                _targetPane.Shutdown();
                ReleaseHeldEditThenDispose();
            };
            _tips.SetToolTip(_lblDef, Localization.T("点击打开Harness配置"));
            _tips.SetToolTip(_btnOpenWorkspace, Localization.T("OpenWorkspace"));
            _tips.SetToolTip(_selDCtx, Localization.T("ContextLimitHint"));
            _tips.SetToolTip(_lblTasks, Localization.T("点击查看候选列表"));
            _tips.SetToolTip(_switchDOutside, Localization.T("OutsideWriteWorkspaceHint"));
            _tips.SetToolTip(_switchDSensitive, Localization.T("SensitiveWorkspaceHint"));
            _tips.SetToolTip(_switchDSecurityReview, Localization.T("SecurityReviewWorkspaceHint"));
            _sideBtw.OwnerId = session.Id;
            _sideBtw.Initialize(session.Workspace, settings);
            _sideBtw.ActivatePage = () => ActivatePage?.Invoke() ?? false;
            _sideBtw.HostTitle = Session.Title;
            // 旁路一轮跑完：结果留在右侧栏「旁路」页（不摘标签、不开会话页），
            // 同时落一份会话历史——用户要翻的时候去会话列表找得到，可继续对话
            _sideBtw.Completed += (turns, model, effort) =>
            {
                string sessionId = SideWorkEvicted?.Invoke(Session.Workspace, turns, model, effort, Session.Id);
                _sideBtw.LandToSession(sessionId);
            };
            // Puppet Action 清单页：双击一行把「/puppet <action> 」填回输入框
            _puppetView.CommandRequested += command =>
            {
                _txtInput.Text = command;
                _txtInput.SelectionStart = _txtInput.Text.Length;
                _txtInput.Focus();
            };
            _puppetView.Initialize();
            // LoopApp 页：双击一行在「网页」页打开（应用的虚拟域只有壳里的 WebView 认）
            _loopAppView.Initialize(() => Session?.Workspace ?? "");
            _loopAppView.OpenRequested += slug =>
            {
                ShowBrowser();
                Browser?.LoopAppOpen(slug);
            };
            _targetPane.CloseRequested += CloseTarget;
            // 目标面板 gutter 表格图标：与聊天区表格标签同一条宿主直渲路径（不占主会话、不走模型）
            _targetPane.TableAppRequested += table => OpenTableInLoopApp(table);
            // 标题栏右键「改进此页」：与面板本体右键同一对象（宿主按同一个区域描述起改进会话）
            _targetPane.ImproveRequested += () =>
                ImprovePageRequested?.Invoke(Session, "目标面板（左栏）");
            // 文件夹管理器里双击/右键打开文件：换成本会话的文件目标（面板不另开）
            _targetPane.FileOpenRequested += path => OpenTarget(TargetSpec.FileKind, path: path);
            // SplitContainer 面板的「改进此面板」：宿主取 Panel 内 Dock=Fill 的内容控件，右键在聊天流/侧栏/目标面板上呼出
            AttachSplitMenus(region => region switch
            {
                "Panel1" => "目标面板（左栏）",
                "Panel2" => "右侧栏",
                _ => region
            });
            AttachPanelMenu(_chat, "聊天流（左栏）");
            AttachPanelMenu(_side, "右侧栏");
            AttachPanelMenu(_targetPane, "目标面板（左栏）");
            FitLoopLabels();
            UpdateEvolveButtonEnabled();
            UpdateSendButton();
            // 视图晚建（先登记、点开才建）时后台命令可能已经在跑：先把已知明细铺上，别等下一次快照
            ApplyTasks(session.Background);
            _initializing = false;
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal Session Session { get; private set; }

        internal event Action<Session> StateChanged;
        internal event Action<Session, string> ComplaintRequested;
        internal event Action<Session, string, ChatTurn> ForkRequested;
        internal event Action<Session, string> NewSessionRequested;
        /// <summary>/new host：直接开一个新的 Loop 会话（工作区 = OpenLoop 自身），参数是首条消息（可空）。</summary>
        internal event Action<Session, string> LoopSessionRequested;
        internal event Action<Session> TitleChanged;
        internal event Func<string, IReadOnlyList<ChatTurn>, string, string, string, string> SideWorkEvicted;
        /// <summary>「改进此页」：请求宿主针对本聊天页/面板起一个改进 Loop 会话（第二参数 = 界面区域描述）。</summary>
        internal event Action<Session, string> ImprovePageRequested;

        /// <summary>把 SplitContainer 面板的「改进此面板」右键菜单挂到两个拆分器上（命中 Panel1/Panel2 的露出区域）。</summary>
        internal void AttachSplitMenus(Func<string, string> menu)
        {
            _upperSplit.MouseUp += (_, e) => SplitMenu(_upperSplit, e, menu);
            _targetSplit.MouseUp += (_, e) => SplitMenu(_targetSplit, e, menu);
        }

        private void SplitMenu(SplitContainer split, MouseEventArgs e, Func<string, string> menu)
        {
            if (e.Button != MouseButtons.Right) return;
            string region = null;
            if (split.Panel1.RectangleToScreen(split.Panel1.ClientRectangle).Contains(split.PointToScreen(e.Location)))
                region = "Panel1";
            else if (split.Panel2.RectangleToScreen(split.Panel2.ClientRectangle).Contains(split.PointToScreen(e.Location)))
                region = "Panel2";
            if (region == null) return; // 落在 Separator 上，不弹
            // 聊天流自己有右键（行内操作菜单）：右击命中 _chat 时把菜单让给 ChatFlow，别双弹
            if (region == "Panel1" && _chat != null &&
                _chat.RectangleToScreen(_chat.ClientRectangle).Contains(split.PointToScreen(e.Location)))
                return;
            var item = new AntdUI.ContextMenuStripItem(Localization.T("改进此面板"))
            { ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text) };
            AntdUI.ContextMenuStrip.open(split, selected =>
            {
                if (selected?.ID == "improve") ImprovePageRequested?.Invoke(Session, menu(region));
            }, new AntdUI.IContextMenuStripItem[] { item });
        }

        /// <summary>给 SplitContainer 面板内 Dock=Fill 的内容控件挂「改进此面板」右键（fill 容器是右键的宿主）。</summary>
        private void AttachPanelMenu(Control host, string region)
        {
            if (host == null) return;
            host.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var item = new AntdUI.ContextMenuStripItem(Localization.T("改进此面板"))
                { ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text) };
                AntdUI.ContextMenuStrip.open(host, selected =>
                {
                    if (selected?.ID == "improve") ImprovePageRequested?.Invoke(Session, region);
                }, new AntdUI.IContextMenuStripItem[] { item });
            };
        }

        /// <summary>要展开左栏（目标编辑）或右侧栏：平铺方块放不下侧栏，宿主据此挂回普通标签页。</summary>
        internal event Action NeedsFullView;

        /// <summary>壳内存里打开的会话（由宿主注入）：@ 引用同工作区其他会话的数据源。</summary>
        internal Func<IReadOnlyList<Session>> Sessions { get; set; }

        /// <summary>同工作区的 Loop 会话（由宿主注入）：@ 列表与 Worker 会话一起给。</summary>
        internal Func<IReadOnlyList<LoopView>> MentionPeers { get; set; }

        /// <summary>宿主注入：点会话通知回到本会话的页面（页签已关掉就重新挂上）。</summary>
        internal Func<bool> ActivatePage { get; set; }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Workspace => Session?.Workspace ?? "";

        // ── ChatViewBase 抽象接点（命令联想/发送按钮共用逻辑的差异面）──

        internal override string ComposerWorkspace => Workspace;
        protected override void RequestFork(string request, ChatTurn upTo)
            => ForkRequested?.Invoke(Session, request, upTo);
        internal override (string Command, string Description)[] CommandItems => AvailableCommands;
        internal override LoopApiClient LoopClient => Loop;
        internal override AntdUI.Input ComposerInput => _txtInput;
        internal override CommandPopup CommandPopupControl => _cmdPopup;
        internal override TableLayoutPanel InputArea => _inputArea;
        internal override AntdUI.Button SendButton => _btnSend;
        internal override bool QuotaOnLastTurn
        {
            get
            {
                var last = Session?.Book?.Turns.LastOrDefault(t => t.User != null);
                return last != null && ServerNotice.IsQuotaFailure(last.AssistantText);
            }
        }
        internal override List<MentionTarget> MentionTargets()
        {
            var targets = new List<MentionTarget>();
            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null || ReferenceEquals(session, Session)
                    || !Paths.Same(session.Workspace, Session.Workspace)) continue;
                targets.Add(new MentionTarget
                {
                    Title = session.Title,
                    Id = session.Id,
                    Workspace = session.Workspace,
                    Turns = session.Book.Turns.Count,
                    State = session.State
                });
            }
            foreach (var peer in MentionPeers?.Invoke() ?? [])
            {
                if (peer == null || !Paths.Same(peer.Workspace, Session.Workspace)) continue;
                targets.Add(new MentionTarget
                {
                    Title = peer.Title,
                    Id = peer.SessionId,
                    Workspace = peer.Workspace,
                    Turns = peer.Turns.Count,
                    State = peer.State
                });
            }
            return targets;
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Mode => _mode;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Busy => _running;   // 与 AnyBusy 分开：宿主在多处按「主轮在跑」判，不能混入旁路

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Status => _lblStatus.Text;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Model => _model;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Effort => _effort;

        /// <summary>平铺视图「会话信息」tooltip：最近一次上报的上下文占用与当前上限。</summary>
        internal int ContextTokens => _ctxTokens ?? 0;
        internal int ContextLimitUsed => DetailContextLimit();

        /// <summary>A 面自检：运行中标志 / 最后一轮正文长度 / 步数。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string RunStatus => $"{(_running ? "running" : "idle")}|{Session.Book.Turns.LastOrDefault()?.AssistantText?.Length ?? 0}|{Session.Steps}";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int ModelOptionCount => _selModel.Items.Count;

        /// <summary>提供商下拉里的条目（插件贡献的提供商会排在内置之后），给 Puppet/诊断读。</summary>
        public string ProviderOptionNames => string.Join("\n",
            _selProvider.Items.OfType<AntdUI.SelectItem>().Select(i => i.Text));

        /// <summary>模型下拉里的条目（SetModel 的可选值），给 Puppet/诊断读。</summary>
        public string ModelOptionNames => string.Join("\n",
            _selModel.Items.OfType<AntdUI.SelectItem>().Select(i => i.Text));

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ReasoningText =>
            Session.Book.Turns.Count == 0 ? "" : Session.Book.Turns[^1].ReasoningText;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ChatDiagnostics => _chat.GetLayoutDiagnostics();

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int PendingCount => _queue.Count;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string PendingSummary => string.Join("\n",
            _queue.Items.Select(i => (i.Immediate ? Localization.T("[立即] ") : Localization.T("[等本轮] "))
                + (i.Text.Length > 0 ? i.Text : Localization.T("AttachmentFallback"))));

        /// <summary>A 面驱动：移除 A 队列里的第 index 条，回包再镜像到界面。</summary>
        public void RemovePending(int index)
        {
            if (index < 0 || index >= _queue.Count) return;
            DropEdit(_queue.Items[index]);
            _ = PendingOpAsync(index, "remove");
        }

        /// <summary>
        /// 队列项操作：toggle/send/remove/edit 统一走 A 的 /pending，回包镜像（与 LoopView.Remote 同一套形态）。
        /// </summary>
        private async Task PendingOpAsync(int index, string action, string text = null, string expected = null)
        {
            try
            {
                var snapshot = await Client.PendingAsync(Session.Id, index, action, text, expected);
                if (snapshot != null) ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("排队项操作失败（" + action + "）：" + ex.Message);
                Notify(Localization.T("排队操作失败"), ex.Message, error: true);
            }
        }

        /// <summary>A 面驱动：把第 index 个排队请求放回输入框编辑。</summary>
        public void RetractPending(int index)
        {
            if (index < 0 || index >= _queue.Count) return;
            BeginEdit(_queue.Items[index]);
        }

        /// <summary>A 面驱动：把第 index 个排队请求设为「立即」（调 A 的 toggle，带回包刷新）。</summary>
        public void SendPendingNow(int index)
        {
            if (index < 0 || index >= _queue.Count) return;
            if (!_queue.Items[index].Immediate) _ = PendingOpAsync(index, "toggle");
        }

        /// <summary>A 面驱动：恢复 A 侧被 Stop 暂停的队列；A 负责轮后续发，壳只带回包镜像。</summary>
        public void SendAllPending()
        {
            _ = SendAllPendingAsync();
        }

        /// <summary>被 Stop 暂停的队列（与 Loop 同一份语义：批量「继续」按它决定出不出现）。</summary>
        internal override bool QueuePaused => _queue.Paused;

        internal override void ResumeQueue() => SendAllPending();

        private async Task SendAllPendingAsync()
        {
            try
            {
                var snapshot = await Client.ResumeAsync(Session.Id);
                if (snapshot != null) ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("恢复排队失败：" + ex.Message);
                Notify(Localization.T("恢复排队失败"), ex.Message, error: true);
            }
        }

        /// <summary>Puppet 用：只让 A 入队（验证队列控件与两种模式）；immediate=进来就是「立即」。</summary>
        public void EnqueueText(string text, bool immediate = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            _ = EnqueueViaAAsync(text, _mode, immediate, null, null);
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SendText => _btnSend.Text;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool EvolveEnabled => _btnEvolve.Enabled;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool OnlyFreeModels
        {
            get => _picker.OnlyFree;
            set
            {
                _picker.OnlyFree = value;
                Persist(s => s.OnlyFreeModels = value);
                FillModels();
            }
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ComposerText
        {
            get => _txtInput.Text;
            set => _txtInput.Text = value;
        }

        /// <summary>
        /// 宿主把新建会话页收集的附件带进会话（与附件按钮/拖放同一套上限与去重）；
        /// 返回是否有文件因超过上限被丢弃。
        /// </summary>
        internal bool AddAttachments(IEnumerable<string> paths)
        {
            if (paths == null) return false;
            int limit = MediaModels.AttachmentLimit(_model);
            bool overflow = AttachmentsUi.Add(_attachments, paths, limit);
            UpdateAttachments();
            if (overflow)
                Notify(Localization.T("附件太多"), string.Format(Localization.T("TooManyAttachmentsBody"), limit), error: true);
            return overflow;
        }

        /// <summary>只有选中的会话页持续渲染：切走暂停（A 的快照照常并进数据），切回滚到底再按最新数据重建。</summary>
        internal void SetActive(bool active)
        {
            _chat.SuspendRendering = !active;
            if (active) ApplyDeferredSnapshot();
        }

        /// <summary>全文搜索结果点进来：跳到第 turn 轮 step 步并高亮关键字（0 起轮号；step 0 = 用户消息/回复）。</summary>
        internal bool JumpToHit(int turn, int step, string query)
        {
            if (_chat == null || _chat.IsDisposed) return false;
            // 会话页在后台会暂停渲染：先恢复，否则滚到的行还没实例化，高亮无处可刷
            _chat.SuspendRendering = false;
            return _chat.JumpToHit(turn, step, query);
        }


        /// <summary>平铺方块里点了聊天区的链接：方块放不下侧栏，宿主先把会话挂回普通标签页再走同一套分流。</summary>
        internal void OpenLinkFromTile(ChatLinkClickedEventArgs e) => OnChatLinkClicked(_chat, e);

        /// <summary>平铺方块里点了 markdown 表格标签：同上，挂回普通标签页后照常走 /loopapp 流程。</summary>
        internal void OpenTableFromTile(ChatTableAppClickedEventArgs e) => OnChatTableAppClicked(_chat, e);

        protected override void UpdateSideVisibility(int index)
            => UiTiming.Measure("侧栏切页", () => UpdateSideVisibilityCore(index));

        private void UpdateSideVisibilityCore(int index)
        {
            _detailFlow.Visible = index == 0;
            _sideBtw.Visible = index == _sideWorkPage;
            _sideBtw.SetActive(index == _sideWorkPage);   // 没摆在前台的旁路页不渲染
            _loopFlow.Visible = index == HarnessPage;
            if (index == HarnessPage) RefreshHarnessMode();
            _fileView.Visible = index >= 0 && index == _filePage;
            _puppetView.Visible = _puppetTab && index == PuppetPage;
            if (_puppetView.Visible) { _puppetView.Reload(); _puppetSeenUtc = DateTime.UtcNow; }
            _loopAppView.Visible = _loopAppTab && index == LoopAppPage;
            if (_loopAppView.Visible) { _loopAppView.Reload(); _loopAppSeenUtc = DateTime.UtcNow; }
            _tasksView.Visible = _tasksTab && index == TasksPage;
            if (_tasksView.Visible) _tasksSeenUtc = DateTime.UtcNow;
            if (_browser != null)
            {
                _browser.Visible = index == BrowserPage;
                if (index == BrowserPage)
                {
                    _browser.EnsureLoaded();
                    _browser.MarkShown();
                }
            }
            if (index == 0) ApplyDetail();
        }

        /// <summary>点击 markdown 表格标签：宿主直接截取表格 markdown 渲染进右侧栏浏览器（不占主会话、不走模型）。</summary>
        private void OnChatTableAppClicked(object sender, ChatTableAppClickedEventArgs e)
        {
            // e.Text 已经是被点的那张表（一条正文里有多张表时不再总是第一张）；
            // 兼容旧形状：拿到的不是表格时再按正文提取一次。
            string table = e?.Text;
            if (ChatMarkdown.FindTables(table).Count == 0) table = ChatMarkdown.ExtractFirstTable(table);
            if (string.IsNullOrWhiteSpace(table))
            {
                Notify(Localization.T("未找到表格"), Localization.T("这一条里没有可展示的 markdown 表格。"), error: true);
                return;
            }
            // 宿主直渲：拿表格原文直接注入右侧栏浏览器（LoopAppTable 内部按 openui 模板渲染成 html 表格），
            // 不经旁路/模型，主会话不被打断。窗口默认独立（表格内容多时好读）。
            ShowBrowser();
            Browser.LoopAppTable(table, "float");
        }

        /// <summary>本轮已自动弹过一次浮窗的轮次（按轮次下标记，不持 turn 引用，避免长期会话留着一串旧轮；用户点忽略也记在这里）。</summary>
        private readonly HashSet<int> _evalOffered = [];

        /// <summary>首次侦测到合格轮：自动弹浮窗征询（§6.3）；忽略后不再弹，图标仍在、点图标可再开。</summary>
        private void OfferEvalPopupIfNeeded()
        {
            var turns = Session?.Book?.Turns;
            if (turns == null || turns.Count == 0) return;
            // 末尾倒扣到最近一条用户轮：绝大多数情况就是最后一条，免得整表 LINQ 扫描
            ChatTurn turn = null;
            int index = -1;
            for (int i = turns.Count - 1; i >= 0; i--)
            {
                if (turns[i]?.User != null) { turn = turns[i]; index = i; break; }
            }
            if (turn == null || !turn.EvalEligible) return;
            int key = turn.EvalTurnIndex >= 0 ? turn.EvalTurnIndex : index;
            if (key < 0 || !_evalOffered.Add(key)) return;
            BeginInvoke(new Action(() => OnChatEvalTagClicked(this, new ChatEvalTagClickedEventArgs(
                new ChatFlowItem(turn, ChatFlowItemKind.User)))));
        }

        /// <summary>点击轮次 gutter 马形图标（§6.3）：贴图标弹出候选选择浮层（无标题栏/无任务栏、跟随图标坐标、失焦即关）。</summary>
        private void OnChatEvalTagClicked(object sender, ChatEvalTagClickedEventArgs e)
        {
            var turn = e?.Item?.Turn;
            if (turn == null) return;
            string workspace = Session?.Workspace ?? "";
            if (!Directory.Exists(workspace)) return;
            var candidates = CandidateStore.List(workspace)
                .Where(c => c.Status is not (CandidateStore.StatusStale or CandidateStore.StatusDropped or CandidateStore.StatusAdopted))
                .ToList();
            if (candidates.Count == 0)
            {
                Notify(Localization.T("真实任务评测"), Localization.T("还没有候选：先在记忆账本 Harness 页生成"), error: true);
                return;
            }
            ShowEvalCandidatePopup(workspace, candidates, EvalIconAnchor(turn), picked => _ = StartEvalForTurnAsync(turn, picked));
        }

        /// <summary>浮层确认后：调 /api/eval/start 从该轮快照建 case 并起 B 面会话。</summary>
        private async Task StartEvalForTurnAsync(ChatTurn turn, string candidateId)
        {
            int index = turn.EvalTurnIndex >= 0 ? turn.EvalTurnIndex : IndexOfTurn(turn);
            try
            {
                var (ok, caseId, bSessionId, error) = await Client.StartEvalAsync(
                    Session.Id, index, candidateId, _model, _effort);
                if (!ok)
                {
                    Notify(Localization.T("真实任务评测"), error ?? Localization.T("发起失败"), error: true);
                    return;
                }
                Notify(Localization.T("真实任务评测"), string.Format(Localization.T("已发起评测：case {0}，B 会话 {1}"), caseId, bSessionId));
            }
            catch (Exception ex)
            {
                Notify(Localization.T("真实任务评测"), ex.Message, error: true);
            }
        }

        /// <summary>Book 里某轮的引用下标（IReadOnlyList 没有 IndexOf；找不到返回 -1）。</summary>
        private int IndexOfTurn(ChatTurn turn)
        {
            var turns = Session?.Book?.Turns;
            if (turns == null) return -1;
            for (int i = 0; i < turns.Count; i++)
                if (ReferenceEquals(turns[i], turn)) return i;
            return -1;
        }

        /// <summary>
        /// 浮层：默认该线最新候选，可改选该线任一候选；每个候选显示「有效评测 n · 胜 a / 负 b / 平 c」，
        /// 样本少标「样本不足」；按钮「开始评测」「忽略」。贴 anchor（屏幕坐标，马形图标位置）弹出：
        /// 无标题栏、不进任务栏、失焦即关；关闭即隐藏本次（图标仍在，点图标可再开）。
        /// </summary>
        private void ShowEvalCandidatePopup(string workspace, List<CandidateMeta> candidates, Point anchor, Action<string> onPick)
        {
            CloseEvalPopup();
            var popup = new Form
            {
                Text = Localization.T("选择候选"),
                StartPosition = FormStartPosition.Manual,
                FormBorderStyle = FormBorderStyle.None,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                TopMost = true,
                ClientSize = new Size(480, 320),
                BackColor = UiStyle.Surface
            };
            var list = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                Font = new Font("Segoe UI", 9F)
            };
            // 报告只读一次目录：候选多时别每个候选都把全部报告反序列化一遍（UI 线程）
            var allReports = EvalReportStore.List(workspace);
            foreach (var meta in candidates)
            {
                var reports = EvalReportStore.ForCandidate(allReports, meta.Id);
                var (wins, losses, ties) = OpenLoop.Service.Loop.AutoAdopt.Tally(reports);
                int valid = reports.Count;
                string sample = valid < 5 ? " · " + Localization.T("样本不足") : "";
                list.Items.Add($"{meta.Id} · v{meta.Version} · {meta.Status} · 有效评测 {valid} · 胜 {wins} / 负 {losses} / 平 {ties}{sample}");
            }
            list.SelectedIndex = candidates.Count - 1;
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8, 6, 8, 6)
            };
            string picked = null;
            var ignore = new AntdUI.Button { Text = Localization.T("忽略"), Radius = 8, Size = new Size(80, 32) };
            var ok = new AntdUI.Button { Text = Localization.T("开始评测"), Radius = 8, Size = new Size(96, 32), Margin = new Padding(8, 0, 0, 0) };
            ignore.Click += (_, _) => popup.Close();
            ok.Click += (_, _) =>
            {
                if (list.SelectedIndex >= 0) picked = candidates[list.SelectedIndex].Id;
                popup.Close();
            };
            list.DoubleClick += (_, _) =>
            {
                if (list.SelectedIndex >= 0) picked = candidates[list.SelectedIndex].Id;
                popup.Close();
            };
            popup.KeyPreview = true;
            popup.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) popup.Close(); };
            buttons.Controls.Add(ignore);
            buttons.Controls.Add(ok);
            popup.Controls.Add(list);
            popup.Controls.Add(buttons);
            popup.FormBorderStyle = FormBorderStyle.None;
            // 浮层不该在任务栏占一个按钮（WinForms 的 ShowInTaskbar 只对顶层无主窗体有效）。
            popup.ShowInTaskbar = false;
            popup.Deactivate += (_, _) => popup.Close();
            popup.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_evalPopup, popup)) _evalPopup = null;
                if (picked != null) onPick?.Invoke(picked);
            };
            // 贴马形图标坐标：优先放图标右侧，出屏翻到左侧并钳回屏幕工作区
            var work = Screen.FromPoint(anchor).WorkingArea;
            var size = popup.Size;
            int x = anchor.X + 12;
            if (x + size.Width > work.Right) x = Math.Max(work.Left, anchor.X - 12 - size.Width);
            int y = Math.Clamp(anchor.Y, work.Top, Math.Max(work.Top, work.Bottom - size.Height));
            popup.Location = new Point(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - size.Width)), y);
            _evalPopup = popup;
            popup.Show(FindForm());
        }

        /// <summary>当前打开的评测候选浮层（同一时刻只开一个；失焦/忽略/确认都会关掉）。</summary>
        private Form _evalPopup;

        private void CloseEvalPopup()
        {
            if (_evalPopup == null || _evalPopup.IsDisposed) { _evalPopup = null; return; }
            var popup = _evalPopup;
            _evalPopup = null;
            popup.Close();
            popup.Dispose();
        }

        /// <summary>
        /// 马形图标的屏幕锚点（§6.3「跟随图标坐标」）：ChatFlow 的点击事件只带条目不带坐标，
        /// 在聊天控件左侧 gutter 列上按 y 扫描 HitTest，找到该轮条目所在行的顶部；找不到退回聊天控件左下角。
        /// </summary>
        private Point EvalIconAnchor(ChatTurn turn)
        {
            try
            {
                if (_chat.IsHandleCreated && _chat.Visible && turn != null)
                {
                    int step = Math.Max(4, (int)Math.Round(_chat.DeviceDpi / 96.0 * 4));
                    for (int y = 0; y < _chat.ClientSize.Height; y += step)
                    {
                        var screen = _chat.PointToScreen(new Point(8, y));
                        var hit = _chat.HitTest(screen);
                        if (hit?.Turn != null && ReferenceEquals(hit.Turn, turn)) return screen;
                    }
                }
            }
            catch
            {
            }
            return _chat.IsHandleCreated
                ? _chat.PointToScreen(new Point(8, Math.Max(0, _chat.ClientSize.Height - 24)))
                : Cursor.Position;
        }

        /// <summary>目标面板 gutter 表格图标 → 宿主直渲：与聊天区表格标签同一路径（LoopAppTable 内部按 openui 模板渲染成 html 表格）。</summary>
        private void OpenTableInLoopApp(string table)
        {
            if (string.IsNullOrWhiteSpace(table)) return;
            ShowBrowser();
            Browser.LoopAppTable(table, "float");
        }

        /// <summary>他收尾」的固定请求：不跟随输入框、强制立即发送——运行中空文本会走 Stop，那是硬停。</summary>
        internal const string ThinkingFinishText =
            "请保留已完成的工作，直接给出结论（已完成 / 还缺什么），不要继续侦察。";

        /// <summary>「催促」：只要一句进度，不打断本轮。</summary>
        internal const string ThinkingHurryText = "请先报一句进度：现在做到哪一步、还剩什么，然后继续。";

        /// <summary>本会话当前是否卡在本地限流等待里（右键菜单据此追加跳过限流）。</summary>
        private bool _throttleActive;
        /// <summary>「工作中…」指示行的进度后缀（N 步 · M 分钟）：平铺方块里的 ChatFlow 也读这一份。</summary>
        private string _thinkingProgress = "";

        private void SendThinking(string text) => _ = EnqueueViaAAsync(text, "task", true, null, null);

        /// <summary>点「限流中…」标签：弹出跳过本地限流的菜单（5 / 10 / 30 分钟）。</summary>
        private void OnChatThrottleClicked(object sender, EventArgs e)
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false };
            FillSkipThrottle(menu);
            ShowMenu(menu, null);
        }

        /// <summary>「工作中…」胶囊右键：「催促 / 让他收尾」常设，限流时再追加跳过限流。</summary>
        private void OnChatThinkingMenu(object sender, EventArgs e)
        {
            var anchor = sender as Control ?? _chat;
            var images = new List<Image>();
            var menu = new ContextMenuStrip();
            Add(menu, images, Localization.T("催促一下"), false, ThinkingHurryText);
            Add(menu, images, Localization.T("让他收尾"), true, ThinkingFinishText);
            if (_throttleActive)
            {
                menu.Items.Add(new ToolStripSeparator());
                FillSkipThrottle(menu);
            }
            ShowMenu(menu, images, anchor);

            void Add(ContextMenuStrip target, List<Image> keep, string label, bool done, string text)
            {
                var image = ChatFlow.ChatThinkingIcons.Render(done, 16);
                keep.Add(image);
                var item = new ToolStripMenuItem(label, image);
                item.Click += (_, _) => SendThinking(text);
                target.Items.Add(item);
            }
        }

        /// <summary>平铺方块里右键胶囊：挂回标签页后由真实视图弹同一份菜单。</summary>
        internal void ShowThinkingMenu() => OnChatThinkingMenu(this, EventArgs.Empty);

        /// <summary>平铺方块里右键胶囊：不挂回标签页，直接把同一份菜单弹在方块聊天区上。</summary>
        internal void ShowThinkingMenu(Control anchor) => OnChatThinkingMenu(anchor ?? _chat, EventArgs.Empty);

        /// <summary>「工作中…」指示行进度（平铺方块里的 ChatFlow 也要显示同一份）。</summary>
        internal string ThinkingProgress => _thinkingProgress;

        private void FillSkipThrottle(ContextMenuStrip menu)
        {
            foreach (int minutes in new[] { 5, 10, 30 })
            {
                var item = new ToolStripMenuItem(string.Format(Localization.T("跳过限流 {0} 分钟"), minutes));
                item.Click += async (_, _) => await SkipThrottleAsync(minutes);
                menu.Items.Add(item);
            }
        }

        private async Task SkipThrottleAsync(int minutes)
        {
            try
            {
                await Client.SkipThrottleAsync(Session.Id, minutes);
            }
            catch (Exception ex)
            {
                AppLog.Warn("跳过限流失败：" + ex.Message);
                Notify(Localization.T("跳过限流失败"), ex.Message, error: true);
            }
        }

        /// <summary>菜单收起后延后销毁（Closed 里同步 Dispose 会碰 ModalMenuFilter 的句柄）。</summary>
        private void ShowMenu(ContextMenuStrip menu, List<Image> images, Control anchor = null)
        {
            anchor ??= _chat;
            menu.Closed += (_, _) =>
            {
                if (IsDisposed || !IsHandleCreated)
                {
                    menu.Dispose();
                    if (images != null) foreach (var image in images) image.Dispose();
                    return;
                }
                BeginInvoke(new Action(() =>
                {
                    menu.Dispose();
                    if (images != null) foreach (var image in images) image.Dispose();
                }));
            };
            menu.Show(anchor, anchor.PointToClient(Cursor.Position));
        }

        /// <summary>聊天区里点链接：网址进右侧「网页」页，本地路径进「文件」页（文件夹直接用资源管理器打开）。</summary>
        private void OnChatLinkClicked(object sender, ChatLinkClickedEventArgs e)
        {
            if (e == null) return;
            if (e.Kind == ChatTextStyler.ChatLinkKind.Url)
            {
                ShowBrowser();
                if (!Browser.Navigate(e.Target, out string urlError)) Notify(Localization.T("无法打开网址"), urlError, error: true);
                return;
            }
            if (e.Kind == ChatTextStyler.ChatLinkKind.Session)
            {
                OpenSessionLink(e.Target);
                return;
            }
            if (e.Kind == ChatTextStyler.ChatLinkKind.Finding)
            {
                FindingLinkActions.ShowMenu(_chat, e.Target, OpenFindingLink);
                return;
            }

            if (ChatPathActions.HandleClick(this, e.Target, Session?.Workspace ?? "")) return;
            ShowFilePage(e.Target);
        }

        /// <summary>findings 编号链接：打开它所在工作区的记忆账本。</summary>
        private void OpenFindingLink(string findingId)
        {
            if (FindForm() is MainForm main)
            {
                if (!main.OpenFindingById(findingId, Session?.Workspace))
                    Notify(Localization.T("找不到账本条目"), findingId, error: true);
                return;
            }
        }

        /// <summary>会话 id 链接：交给宿主按 id 切到对应会话（Worker 或 Loop）。</summary>
        private void OpenSessionLink(string sessionId)
        {
            if (FindForm() is MainForm main)
            {
                if (!main.OpenSessionById(sessionId))
                    Notify(Localization.T("找不到会话"), sessionId, error: true);
                return;
            }
        }

        /// <summary>把本地文件显示在右侧「文件」页（聊天区链接、后台日志路径都走这里）；读不了再问是否用系统程序打开。</summary>
        private void ShowFilePage(string target)
        {
            if (!_fileView.TryShowFile(target, Session?.Workspace ?? "", out string error))
            {
                // 二进制/太大/解码失败：改问要不要用系统默认程序打开
                ChatPathActions.AskSystemOpen(this, target, Session?.Workspace ?? "", error);
                return;
            }
            if (_filePage < 0)
            {
                _sideTabs.Items.Add(new AntdUI.SegmentedItem { Text = Localization.T("文件") });
                _filePage = _sideTabs.Items.Count - 1;
            }
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSidePage(_filePage);
        }

        /// <summary>宿主推来的后台命令明细（与 Session.Background 同源）：侧栏「后台」页显示。</summary>
        internal void SetBackgroundTasks(IReadOnlyList<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> tasks)
            => ApplyTasks(tasks);

        public void SetModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            _model = _picker.Select(model);
            Persist(s => s.Model = _model);
        }

        public void SetEffort(string effort)
        {
            _effort = effort ?? "";
            _picker.SelectEffort(_effort);
            Persist(s => s.ReasoningEffort = _effort);
        }

        public void SelectMode(string mode)
        {
            if (mode is "task" or "criterion" or "correction") SetMode(mode);
        }

        /// <summary>发送（mode 决定语义）；immediate=运行中软打断本轮、收尾后先发（Enter），false=等本轮返回（Ctrl+Enter）。返回是否成功 + 一句给用户看的结果说明。</summary>
        public (bool Ok, string Message) SendMode(string mode = "task", bool immediate = true)
        {
            SelectMode(mode);
            var result = Submit(immediate);
            SetMode("task");
            return result;
        }

        /// <summary>停止当前轮（硬停：A 侧丢弃这一轮）。返回是否本来在跑。</summary>
        public bool Stop()
        {
            if (!_running) return false;
            _stopping = true;
            _queue.Paused = true;
            StopRun();
            UpdateSendButton();
            return true;
        }

        /// <summary>软打断：当前轮在下一个 step 前收尾，忙着的工具不打断。</summary>
        public bool Interrupt()
        {
            if (!_running) return false;
            RequestInterrupt();
            return true;
        }

        /// <summary>A 面驱动：点「演进」（走 I 的 /api/loop/evolve）。</summary>
        public void StartEvolve() => OnEvolve(this, EventArgs.Empty);

        public void Shutdown()
        {
            _cts?.Cancel();
            _sideBtw.Shutdown();
            CloseBrowserPage();
            ChatStore.Save(Session.Workspace, Session.Book.Turns, Session.Id, _model, _effort);
        }

        /// <summary>停止：取消轮询并让 A 停掉当前轮（否则它会把这一轮跑完）。</summary>
        private async void StopRun()
        {
            _cts?.Cancel();
            try { await Client.StopAsync(Session.Id); }
            catch (Exception ex) { AppLog.Warn("停止任务失败：" + ex.Message); }
        }

        /// <summary>「后台」页右键「强制结束」：让 A 杀进程树并以宿主消息告知会话。</summary>
        private async void KillBackgroundTask(OpenLoop.Core.Tools.Builtin.BackgroundTaskView task)
        {
            if (task == null || Session == null) return;
            try { await Client.KillBackgroundAsync(Session.Id, task.StartedAtMs); }
            catch (Exception ex)
            {
                AppLog.Warn("强制结束后台命令失败：" + ex.Message);
                Notify(Localization.T("强制结束失败"), ex.Message, error: true);
            }
        }

        private void OnViewLoad(object sender, EventArgs e)
        {
            if (Session == null) return;
            BeginInvoke(new Action(ApplyLayout));
            BeginInvoke(new Action(RefreshNarrow));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_layoutReady) ApplyLayout();
            ApplyTargetLayout();
            RefreshNarrow();
            if (_cmdPopup.IsOpen) _cmdPopup.PlaceAbove(_inputArea);
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        /// <summary>目标面板（TCF 的 Puppet 动作按会话 id 转发到这里）。</summary>
        internal TargetPane TargetPane => _targetPane;

        /// <summary>目标编辑面板：释放判据用（有未保存编辑时不能放下视图）。</summary>
        private protected override TargetPane TargetSlot => _targetPane;

        /// <summary>右侧旁路视图：忙闲与释放判据共用。</summary>
        protected override SideWorkView SideWorkSlot => _sideBtw;

        /// <summary>
        /// TargetCentricSession：左栏挂一个可修订目标（系统提示词模板 / AGENTS.md）。
        /// 面板只读，用户通过聊天让 agent 改；文件一变面板立刻刷新，模板同时登记进账本。
        /// 以后加 svg / 网页等目标只是多一个 TargetSpec 与呈现控件。
        /// </summary>
        internal bool OpenTarget(string kind, string targetWorkspace = null, string path = null)
        {
            string workspace = targetWorkspace ?? Session?.Workspace ?? "";
            if (kind != TargetSpec.GlobalAgentsKind
                && (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return false;
            }

            TargetSpec spec;
            try
            {
                // file / folder 都按路径解析：写法不要求精确（plan.md、docs/plan.md、/docs/plan.md 都行），
                // 空路径 = 工作区文件夹；命中文件夹自动开文件夹管理器，命中文件按扩展名选编辑器
                spec = kind is TargetSpec.FileKind or TargetSpec.FolderKind
                    ? TargetSpec.FromPath(workspace, path, ApproveOutside)
                    : kind == TargetSpec.GlobalAgentsKind ? TargetSpec.GlobalAgents()
                    : kind == TargetSpec.AgentsNotesKind ? TargetSpec.AgentsNotes(workspace)
                    : kind == TargetSpec.BotSessionsKind ? TargetSpec.BotSessionsSpec(workspace)
                    : kind == TargetSpec.AgentsKind ? TargetSpec.Agents(workspace) : TargetSpec.Prompt(workspace);
            }
            catch (Exception ex)
            {
                Notify(Localization.T("SessionTargetOpenFailed"), ex.Message, error: true);
                return false;
            }

            // 用解析后的实际类型登记：/tcf 传的是 folder，命中文件时不能按 folder 去同步提示词
            if (!_targetPane.Bind(spec, Session?.Id ?? "", _ => SyncTarget(spec.Kind, workspace))) return false;
            NeedsFullView?.Invoke();
            _targetSplit.Panel1Collapsed = false;
            // 折叠态刚解除时 SplitContainer 还没重算 Width，同步量 SplitterDistance 会被夹回 0、
            // 面板等于看不见（实测：TargetOpen 返回 visible=true 但界面上没有面板）。
            // 延后到消息循环下一拍再量，与 OnViewLoad 里 BeginInvoke(ApplyLayout) 同一做法。
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || _targetSplit.IsDisposed) return;
                _targetSplit.PerformLayout();
                ApplyTargetLayout();
            }));
            return true;
        }

        /// <summary>打开工作区外路径前问一次（与工具调用的越界审批同一口径）。</summary>
        private bool ApproveOutside(string path)
            => ApprovalGate.Ask(this, _settings,
                   new ApprovalRequest(ApprovalKind.OutsideWorkspace, "tcf", path,
                       "打开工作区外的路径", Session?.Title), Session?.Workspace) != ApprovalDecision.Deny;

        /// <summary>关闭只是折叠：内容与脏标志留在面板里（TCF 的「关闭=隐藏」）。</summary>
        private void CloseTarget()
        {
            _targetPane.Collapse();
            _targetSplit.Panel1Collapsed = true;
        }

        /// <summary>模板改了要登记成账本特征并激活，否则 ActiveTemplate 回退内置默认。</summary>
        private void SyncTarget(string kind, string workspace)
        {
            // 全局 AGENTS.md 跨工作区、普通文件与文件夹不是 Harness 对象：都不登记账本
            if (kind == TargetSpec.GlobalAgentsKind || kind == TargetSpec.FileKind
                || kind == TargetSpec.FolderKind || kind == TargetSpec.AgentsNotesKind) return;
            try
            {
                // A/B 评测模式下改的是候选包：未过考核不登记、不激活
                if (HarnessMode.IsEval(workspace)) return;
                var ledger = Ledger.Open(workspace);
                if (kind == TargetSpec.AgentsKind) PromptCatalog.SyncAgents(ledger, workspace);
                else PromptCatalog.Sync(ledger, workspace);
            }
            catch (Exception ex)
            {
                AppLog.Warn("登记 Prompt 类对象失败：" + ex.Message);
            }
        }

        private void ApplyTargetLayout()
        {
            if (_targetSplit.Panel1Collapsed || _targetSplit.Width <= 0) return;
            int total = _targetSplit.Width;
            int splitter = _targetSplit.SplitterWidth;
            // 两侧都要留够最小宽度，否则 SplitterDistance 赋值会抛异常
            int max = total - splitter - Math.Max(_targetSplit.Panel2MinSize, Dip(360));
            int distance = Math.Min(Dip(420), max);
            if (distance >= _targetSplit.Panel1MinSize)
                _targetSplit.SplitterDistance = distance;
        }

        /// <summary>/sysprompt、/agentsmd：识别命令并切出要求。
        /// /agentsmd 后面第一个词是 global 时改全局 AGENTS.md（原 /globalagents 命令并入这里）。</summary>
        internal static bool TargetCommand(string text, out string kind, out string request)
        {
            kind = "";
            request = "";
            string command = IsCommand(text, "/sysprompt") ? "/sysprompt"
                : IsCommand(text, "/agentsmd") ? "/agentsmd" : null;
            if (command == null) return false;
            kind = command == "/sysprompt" ? TargetSpec.PromptKind : TargetSpec.AgentsKind;
            request = text[command.Length..].Trim();
            // /agentsmd 2 [<要求>] → 打开 AGENTS.2.md（约定细则）；其余照旧改本工作区 AGENTS.md
            if (kind == TargetSpec.AgentsKind && NotesScope(request, out string notesRest))
            {
                kind = TargetSpec.AgentsNotesKind;
                request = notesRest;
                return true;
            }
            // /agentsmd global [<要求>] → 全局 AGENTS.md；其余照旧改本工作区 AGENTS.md
            if (kind == TargetSpec.AgentsKind && GlobalScope(request, out string rest))
            {
                kind = TargetSpec.GlobalAgentsKind;
                request = rest;
            }
            return true;
        }

        /// <summary>第一个词是 2 就是 AGENTS.2.md；返回去掉该词后的剩余内容（可继续带要求）。</summary>
        private static bool NotesScope(string request, out string rest)
        {
            rest = request ?? "";
            string body = rest.Trim();
            int space = body.IndexOfAny([' ', '\t', '\n']);
            string token = space < 0 ? body : body[..space];
            if (token != "2") return false;
            rest = space < 0 ? "" : body[(space + 1)..].Trim();
            return true;
        }

        /// <summary>第一个词是 global（大小写不敏感）就是全局作用域；返回去掉该词后的剩余内容。</summary>
        private static bool GlobalScope(string request, out string rest)
        {
            rest = request ?? "";
            string body = rest.Trim();
            int space = body.IndexOfAny([' ', '\t', '\n']);
            string token = space < 0 ? body : body[..space];
            if (!string.Equals(token, "global", StringComparison.OrdinalIgnoreCase)) return false;
            rest = space < 0 ? "" : body[(space + 1)..].Trim();
            return true;
        }

        /// <summary>
        /// /tcf &lt;路径&gt;：打开工作区内文件的目标面板，扩展名决定编辑器（svg / html / gltf 带预览）。
        /// 路径相对本会话工作区解析。
        /// </summary>
        internal static bool TargetFileCommand(string text, out string path, out string request)
        {
            path = "";
            request = "";
            if (!IsCommand(text, "/tcf")) return false;
            string rest = text["/tcf".Length..].Trim();
            if (rest.Length == 0) return true;
            if (rest[0] is '"' or '\'')
            {
                int close = rest.IndexOf(rest[0], 1);
                if (close > 0)
                {
                    path = rest[1..close];
                    request = rest[(close + 1)..].Trim();
                    return true;
                }
            }
            int split = rest.IndexOfAny([' ', '\t', '\n']);
            path = (split < 0 ? rest : rest[..split]).Trim().Trim('"', '\'');
            request = split < 0 ? "" : rest[(split + 1)..].Trim();
            return true;
        }

        /// <summary>面板开着且目标/状态变了才给一次启用提示（面板路径、动作、保存语义）；没变返回空串。</summary>
        private string TargetDirective() => _targetPane.DirectiveForMessage("shell");

        /// <summary>
        /// 面板开着、且这条用户消息需要时拼上启用提示（设计 §2.1）。同一条消息只拼一次；
        /// 目标没变的后续消息不重复拼。<paramref name="directiveSent"/> 只在这次真拼了时为 true，消息发出后据此登记。
        /// </summary>
        private string WithTargetDirective(string text, out bool directiveSent)
        {
            directiveSent = false;
            if (string.IsNullOrEmpty(text)) return text;
            if (text.StartsWith(OpenLoop.Core.Agent.HostPrompt.TargetLead, StringComparison.Ordinal))
                return text;
            string directive = TargetDirective();
            if (directive.Length == 0) return text;
            directiveSent = true;
            return directive + "\n\n" + text;
        }

        private void ApplyLayout()
        {
            if (IsDisposed || Width < Dip(800) || Height < Dip(300)) return;
            if (_upperSplit.Panel2Collapsed) return;

            ApplySplit(_upperSplit, vertical: true,
                panel1Min: Dip(400), panel2Min: Dip(360), targetPanel2: Dip(400));
            _layoutReady = true;
        }

        internal static void ApplySplit(
            SplitContainer split, bool vertical, int panel1Min, int panel2Min, int targetPanel2)
            => UiTiming.Measure("侧栏布局",
                () => ApplySplitCore(split, vertical, panel1Min, panel2Min, targetPanel2));

        private static void ApplySplitCore(
            SplitContainer split, bool vertical, int panel1Min, int panel2Min, int targetPanel2)
        {
            int total = vertical ? split.Width : split.Height;
            int splitter = split.SplitterWidth;
            if (total <= splitter + 2) return;

            int p1 = Math.Min(panel1Min, total - splitter - 1);
            int p2 = Math.Min(panel2Min, total - splitter - p1 - 1);
            int maxDistance = total - p2 - splitter;
            if (maxDistance <= p1) return;

            int desired = total - targetPanel2 - splitter;
            int distance = Math.Max(p1, Math.Min(maxDistance, desired));
            if (split.Panel1MinSize == p1 && split.Panel2MinSize == p2 && split.SplitterDistance == distance)
                return;

            // 每个 MinSize/SplitterDistance 赋值都各自触发一次布局+重画：在可见状态下调用
            // （展开侧栏前的预摆）中间帧就是「半个屏幕的灰白方块闪一下」。挂起重绘（WM_SETREDRAW）
            // 一次摆完再恢复，全程只画最终那一帧。
            split.SuspendLayout();
            bool redrawOff = false;
            try
            {
                if (split.IsHandleCreated)
                {
                    SendMessage(split.Handle, WM_SETREDRAW, 0, 0);
                    redrawOff = true;
                }
                split.Panel1MinSize = 0;
                split.Panel2MinSize = 0;
                split.Panel1MinSize = p1;
                split.Panel2MinSize = p2;
                split.SplitterDistance = distance;
            }
            finally
            {
                if (redrawOff)
                {
                    SendMessage(split.Handle, WM_SETREDRAW, 1, 0);
                    split.Invalidate(true);
                }
                split.ResumeLayout(false);
                split.PerformLayout();
            }
        }

        private const int WM_SETREDRAW = 0x000B;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private void SetState(SessionState state)
        {
            Session.State = state;
            // 又开始跑了：上一轮的失败标记到此为止，平铺视图的警示外框跟着恢复正常
            if (state == SessionState.Running) Session.Failed = false;
            // 冷历史会话一活跃（开始跑一轮/外部轮次接入）就退出冷加载：新内容恢复默认展开策略
            if (state == SessionState.Running && Session.ColdHistory)
            {
                Session.ColdHistory = false;
                _chat.ColdLoadMode = false;
                foreach (var t in Session.Book.Turns) t.ColdLoad = false;
            }
            StateChanged?.Invoke(Session);
        }

        protected override void OnToggleSide(object sender, EventArgs e)
            => UiTiming.Measure(_upperSplit.Panel2Collapsed ? "打开右侧栏" : "收起右侧栏", ToggleSide);

        private void ToggleSide()
        {
            bool opening = _upperSplit.Panel2Collapsed;
            if (opening)
            {
                NeedsFullView?.Invoke();
                // 侧栏本体先长到目标宽度：展开瞬间 Panel2 就接近最终尺寸，SplitterDistance 只需微调，
                // resize 的重画面积最小（折叠态下 Panel2 是一个没有内容的 Dock=Fill 容器，改宽不闪）。
                if (_side.Width < Dip(360)) _side.Width = Dip(360);
                // 再预摆分隔条（挂起重绘一次到位，见 ApplySplit）：展开即最终布局，无中间帧。
                ApplySplit(_upperSplit, vertical: true,
                    panel1Min: Dip(400), panel2Min: Dip(360), targetPanel2: Dip(400));
                // 翻开前先把详情页字段刷好（LoopView 同口径）：别让用户先看到空字段再逐项填充。
                ApplyDetail();
                // 各页都是 Dock=Fill、默认 Visible=true：展开时按当前页签重算一次可见性，
                // 否则最后一个添加的页（Harness）会盖在「详情」页上面，页签却停在详情（F-ea1d1904）。
                UpdateSideVisibility(_sideTabs.SelectIndex);
            }
            _upperSplit.Panel2Collapsed = !opening;
            _btnPanel.IconSvg = UiIcons.Of(
                _upperSplit.Panel2Collapsed ? UiIcons.PanelOpen : UiIcons.PanelClose, UiStyle.Text);
            if (opening) ApplyLayout();
            // 侧栏整体收起：旁路页即便仍停在那一项也看不到，跟着停渲染
            _sideBtw.SetActive(!_upperSplit.Panel2Collapsed && _sideTabs.SelectIndex == _sideWorkPage);
        }

        private void OnContextClick(object sender, EventArgs e)
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSidePage(0);
        }

        private void OnSidePageChanged(object sender, AntdUI.IntEventArgs e)
        {
            UpdateSideVisibility(e?.Value ?? 0);
        }

        /// <summary>Harness 模式与候选包状态（直配 / A/B 评测）。</summary>
        private void RefreshHarnessMode()
        {
            string workspace = Session?.Workspace ?? "";
            if (string.IsNullOrWhiteSpace(workspace))
            {
                _btnMode.Text = Localization.T("HarnessModeDirect");
                _lblCandidate.Text = Localization.T("HarnessEvalIntro");
                ApplyModeVisibility(false);
                FitLoopLabels();
                return;
            }
            bool eval = HarnessMode.IsEval(workspace);
            _btnMode.Text = Localization.T(eval ? "HarnessModeEval" : "HarnessModeDirect");
            _lblCandidate.Text = Localization.T("HarnessEvalIntro");
            ApplyModeVisibility(eval);
            FitLoopLabels();
        }

        /// <summary>
        /// 直配模式下候选包、考核题、评估报告、回滚都不是本轮的形态，留着重只会误导，整组收起；
        /// 切回 A/B 评测时原样放出（与 Loop 侧的 Harness 页同一套判据）。
        /// 「Harness问题」也只属于评测：harness 类 finding 只能走演进比选后再更新，直配下没有这条路。
        /// 反过来，对象编辑入口（编辑系统提示词 / 编辑 AGENTS.md / Harness 配置）是直配的主路径：
        /// 直配下改正式文件立刻生效，评测下这些改动要走候选包，入口收起（改由演进比选）。
        /// 记忆账本本身两种模式下都要能开：findings 分诊与源码处理与评测模式无关。
        /// </summary>
        private void ApplyModeVisibility(bool eval)
        {
            _lblTasks.Visible = eval;
            _btnDrafts.Visible = eval;
            _btnReport.Visible = eval;
            _btnEvolve.Visible = eval;
            _btnRollback.Visible = eval;
            _btnRule.Visible = eval;   // 新增规则与演进同组：直配下规则走「Harness 配置」窗体
            _lblCandidate.Visible = eval;
            // AGENTS.md / 系统提示词入口只在直配模式显示（A/B 模式隐藏，§9）；Harness 配置窗体两种模式都保留
            _btnPrompt.Visible = _btnAgents.Visible = !eval;
            _btnWorkspaceConfig.Visible = true;
            // 隔线上下都有内容（上：对象编辑 / 演进，下：账本入口），两种模式都保留
            _sepLedger.Visible = true;
        }

        private void OnToggleMode(object sender, EventArgs e)
        {
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }
            bool eval = HarnessMode.IsEval(workspace);
            HarnessMode.Set(workspace, eval ? HarnessMode.Direct : HarnessMode.Eval);
            RefreshHarnessMode();
            if (!_targetSplit.Panel1Collapsed) OpenTarget(_targetPane.Kind);
        }


        private void ApplyDetail()
            => UiTiming.Measure("ApplyDetail", ApplyDetailCore);

        /// <summary>详情页显示的模型：跑着的那一轮实际用的为准，不在跑才看下拉。</summary>
        private string DetailModel => string.IsNullOrWhiteSpace(_activeModel) ? _model : _activeModel;

        /// <summary>详情页的上下文窗口：跑着按那一轮开轮时的窗口，不在跑按所选模型算。
        /// 用户刚改了上下文下拉（_ctxOverride 非 0）时优先显示新值：改完立刻有反馈，
        /// 不被下一拍轮询用旧 active 窗口刷回；开轮/收尾（快照）时清掉交还给快照。</summary>
        private int DetailContextLimit()
            => _ctxOverride > 0
                ? _ctxOverride
                : !string.IsNullOrWhiteSpace(_activeModel) && _activeContextLimit > 0
                    ? _activeContextLimit
                    : ModelChoices.ContextLimit(DetailModel, _settings());

        /// <summary>底部模型下拉只在轮次切换（开轮/收尾）时跟着实际在用的那一轮刷一次：
        /// 轮内不跟用户抢——中途选的模型留给下一轮，收尾后下拉显示的就是用户所选或这一轮实际用的模型。</summary>
        private void SyncPickerModel()
        {
            string model = DetailModel;
            if (string.IsNullOrWhiteSpace(model)) return;
            if (!string.Equals(model, _picker.SelectedModel, StringComparison.Ordinal))
                _picker.Select(model);   // 内含按模型反查提供商并选中
            // 开轮时以实际在用的为准：外部（自愈 / 网页 / 别的 agent）换过模型，下一轮也跟着它
            if (!string.Equals(model, _model, StringComparison.Ordinal)) _model = model;
            string effort = string.IsNullOrWhiteSpace(_activeModel) ? _effort : _activeEffort;
            if (!string.Equals(effort, _picker.Effort, StringComparison.Ordinal)) _picker.SelectEffort(effort);
            if (!string.Equals(effort, _effort, StringComparison.Ordinal)) _effort = effort;
        }

        private void ApplyDetailCore()
        {
            string effortValue = string.IsNullOrWhiteSpace(_activeModel) ? _effort : _activeEffort;
            string effort = effortValue switch
            {
                "low" => Localization.T("EffortLow"),
                "medium" => Localization.T("EffortMedium"),
                "high" => Localization.T("EffortHigh"),
                _ => Localization.T("EffortAuto")
            };
            string workspace = Session?.Workspace?.Trim() ?? "";
            _lblDWorkspace.Text = Localization.T("Workspace") + ": " + DetailRows.WorkspaceName(workspace);
            if (_detailWorkspace != workspace)
            {
                // ApplyDetail 跟着状态文本高频调用，tooltip 只在路径变了才重设
                _detailWorkspace = workspace;
                _tips.SetToolTip(_lblDWorkspace, workspace);
            }
            _lblDSessionId.Text = Localization.T("SessionId") + ": " + (Session?.Id ?? "—");
            _lblDModel.Text = Localization.T("Model") + ": " + (string.IsNullOrWhiteSpace(DetailModel) ? "—" : DetailModel);
            _lblDEffort.Text = Localization.T("Effort") + ": " + effort;
            _lblDCost.Text = Localization.T("Cost") + ": " + _lblCost.Text.Replace(Localization.T("Cost") + ": ", "");
            _lblDStatus.Text = Localization.T("Status") + ": " + _lblStatus.Text.Replace(Localization.T("Status") + ": ", "");
            RefreshDetailPerm();
            DetailRows.Fit(_detailGrid, _detailFlow);
        }

        /// <summary>详情页的审批开关：只作用于本会话工作区（全局开关在设置里）。</summary>
        private void RefreshDetailPerm()
        {
            string workspace = Session?.Workspace?.Trim() ?? "";
            var (outside, sensitive) = WorkspacePermissions.Get(workspace);
            _suspendPermEvents = true;
            _switchDOutside.Checked = outside;
            _switchDSensitive.Checked = sensitive;
            _switchDSecurityReview.Checked = SecurityReviewEffective(workspace);
            _suspendPermEvents = false;
        }

        /// <summary>本会话工作区生效的安全回顾开关：工作区覆盖优先，没有覆盖就跟随全局。</summary>
        private bool SecurityReviewEffective(string workspace)
            => WorkspaceSettings.Load(workspace)?.SecurityReview ?? _settings?.Invoke()?.SecurityReview ?? true;

        private void OnDetailSecurityReviewChanged(object sender, EventArgs e)
        {
            if (_suspendPermEvents) return;
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(workspace)) return;
            try
            {
                var result = SettingsMan.Update(SettingsScope.ForWorkspace(workspace), new SettingsPatch()
                    .SetScalar("SecurityReview", _switchDSecurityReview.Checked));
                if (!result.Ok) AppLog.Warn("保存工作区安全回顾设置失败：" + result.Error);
            }
            catch (Exception ex) { AppLog.Warn("保存工作区安全回顾设置失败：" + ex.Message); }
        }

        private bool _suspendPermEvents;

        private void OnDetailPermChanged(object sender, EventArgs e)
        {
            if (_suspendPermEvents) return;
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(workspace)) return;
            try { WorkspacePermissions.Set(workspace, _switchDOutside.Checked, _switchDSensitive.Checked); }
            catch (Exception ex) { AppLog.Warn("保存工作区审批设置失败：" + ex.Message); }
        }

        private void OnComposerKeyboard(object sender, AntdUI.InputVerifyKeyboardEventArgs e)
        {
            if (e.KeyData == (Keys.Control | Keys.V))
            {
                int pasteLimit = MediaModels.AttachmentLimit(_model);
                if (AttachmentsUi.TryPaste(_attachments, pasteLimit, out bool overflow))
                {
                    e.Result = false;
                    if (overflow) Notify(Localization.T("附件太多"), string.Format(Localization.T("TooManyAttachmentsBody"), pasteLimit), error: true);
                    UpdateAttachments(announce: true);
                    return;
                }
            }
            // Tab 与回车一样确认联想（/ 命令、命令参数、@ 会话）；没有联想时照旧切到下一个控件
            if ((e.KeyData & Keys.KeyCode) == Keys.Tab)
            {
                e.Result = false;
                if (_cmdPopup.IsOpen) _cmdPopup.Accept();
                else FindForm()?.SelectNextControl(_txtInput, !e.KeyData.HasFlag(Keys.Shift), true, true, true);
                return;
            }
            if (e.KeyData == Keys.Up && !_cmdPopup.IsOpen && ComposerKeys.MoveToFirstLineStart(_txtInput))
            {
                e.Result = false;
                return;
            }
            bool shift = e.KeyData == (Keys.Shift | Keys.Enter);
            bool ctrl = e.KeyData == (Keys.Control | Keys.Enter);
            if (!shift && e.KeyData != Keys.Enter && !ctrl) return;

            e.Result = false;
            if (shift) { ComposerKeys.InsertSoftNewline(_txtInput); UpdateSendButton(); return; }
            // 只挂附件、不写字也是合法消息：这里必须和 Submit 的判据一致，否则回车被静默吞掉
            if (_editing == null && _txtInput.Text.Trim().Length == 0 && _attachments.Count == 0) return;
            // 已经敲全的命令（/compact、/new 这类无参命令）/ 参数（/tcf docs\plan.md）：不再只补全，回车直接执行
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text) && !ArgExact()) { _cmdPopup.Accept(); return; }
            Submit(immediate: !ctrl);
        }

        /// <summary>浮层列的是命令参数、而这一整段已经写成一项：回车应当直接执行。</summary>
        private bool ArgExact()
            => CommandArgs.Detect(_txtInput.Text ?? "", out var fragment)
                && CommandArgs.IsExact(fragment, Workspace);

        private void OnInputTextChanged(object sender, EventArgs e)
        {
            UpdateSendButton();
            UpdateCommandPopup();
        }

        /// <summary>「/」命令表：本视图与平铺方块共用同一份（方块输入框也要提示命令）。</summary>
        internal static readonly (string Command, string Description)[] Commands =
        {
            ("/btw", Localization.T("在右侧栏用当前上下文跑一个只读旁路任务")),
            ("/complain", Localization.T("把对 Worker 表现的不满发给 Loop（不附上下文，Loop 按需读源会话）")),
            ("/report", Localization.T("把一条观察记入 findings：/report [工作区名|host] 观察内容（默认本工作区，不立即处理）")),
            ("/sysprompt", Localization.T("/sysprompt <要求>：由本会话的旁路会话改系统提示词模板（不带要求=打开编辑器）")),
            ("/tcf", Localization.T("TargetCommandFileDesc")),
            ("/agentsmd", Localization.T("/agentsmd <要求>：改 AGENTS.md（不带要求=打开编辑器）；/agentsmd 2 [<要求>] 改 AGENTS.2.md 细则；/agentsmd global <要求> 改全局 AGENTS.md")),
            ("/compact", Localization.T("把较早的对话压缩成摘要，省下上下文")),
            ("/fork", Localization.T("复制上下文开一个新会话；从浮层选起点（含该轮），或直接写首条消息（从当前轮开始）")),
            ("/puppet", Localization.T("打开右侧 Puppet Action 清单；/puppet <action> <参数> 直接执行")),
            ("/loopapp", Localization.T("打开右侧 LoopApp 页（本工作区生成过的应用）；/loopapp <描述> 由本会话生成一个单页界面")),
            ("/new", Localization.T("开一个新会话，沿用当前的模型与强度；/new host 直接开一个新的 Loop 会话")),
            ("/init", Localization.T("/init：初始化当前 Worker 工作区（AGENTS.md + AGENTS.2.md + .openloop 骨架 + 激活集）；/init bot 初始化 Bot（等价 --init bot）")),
            ("/bot-init", Localization.T("体检当前 Worker 工作区并生成 Bot 启动脚本（写 bot.json / install-root.txt / start-bot.*）"))
        };

        /// <summary>执行时会展开左/右侧栏的命令（其余命令留在方块里执行；/fork 的起点浮层挂在输入框上，方块里也能用）。</summary>
        private static readonly HashSet<string> FullViewCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "/btw", "/sysprompt", "/agentsmd", "/tcf"
        };

        /// <summary>
        /// 这条输入是会打开左右侧栏（或新标签页）的命令：平铺方块放不下侧栏，
        /// 宿主据此先把会话挂回普通标签页再执行。Worker 与 Loop 共用同一套判据。
        /// /puppet、/loopapp 只有不带参数时才是「打开侧栏」，带参数只是交给会话执行。
        /// </summary>
        internal static bool CommandNeedsFullView(string text)
        {
            if (string.IsNullOrEmpty(text) || text[0] != '/') return false;
            int end = text.IndexOfAny([' ', '\t', '\n'], 1);
            string name = (end < 0 ? text[1..] : text[1..end]).Trim();
            if (name.Length == 0) return false;
            string key = "/" + name;
            if (key is "/puppet" or "/loopapp") return end < 0 || text[(end + 1)..].Trim().Length == 0;
            return FullViewCommands.Contains(key);
        }

        protected override void RunSideWork(string request)
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSideWorkPage();
            _sideBtw.SetModel(_model);
            _sideBtw.SetEffort(_effort);
            // 只保留最新一条旁路：上一条已经落过会话历史的就不重复落，直接清掉让位
            var previous = _sideBtw.Snapshot();
            if (previous.Count > 0)
            {
                if (!_sideBtw.Landed)
                    SideWorkEvicted?.Invoke(Session.Workspace, previous, _sideBtw.Model, _sideBtw.Effort, Session.Id);
                _sideBtw.Reset();
            }
            // 跑完只落一份会话历史（会话列表/历史里找得到，可继续对话），结果留在右侧栏这一页
            _sideBtw.Run(request, BuildHistory(), false);
        }

        private void OnSummarize(object sender, EventArgs e) => _ = SummarizeTitleAsync(force: true);

        /// <summary>侧栏页签右键「改进此页」：对象是被右击的那一页（拿不到时退回当前页）。</summary>
        protected override void RequestImproveSidePage(string region)
            => ImprovePageRequested?.Invoke(Session, string.IsNullOrEmpty(region) ? "" : "侧栏「" + region + "」页");

        /// <summary>平铺视图方块标题右键「总结标题」：强制重算一次。</summary>
        internal void Retitle() => _ = SummarizeTitleAsync(force: true);

        /// <summary>关窗时把还没落过会话历史的旁路落一份，别直接丢掉（已经落过的就只留在会话历史里）。</summary>
        internal void FlushSideWork()
        {
            var turns = _sideBtw.Snapshot();
            if (turns.Count == 0) return;
            if (!_sideBtw.Landed)
                SideWorkEvicted?.Invoke(Session.Workspace, turns, _sideBtw.Model, _sideBtw.Effort, Session.Id);
            _sideBtw.Reset();
        }

        /// <summary>
        /// 重命名框「让AI总结」用：只取标题文本填回输入框，不落盘、不回显，留给用户改完再确定。
        /// </summary>
        internal static Task<string> SuggestTitleAsync(Func<AppSettings> settings, string workspace, string model,
            IReadOnlyList<ChatTurn> turns)
        {
            var pairs = Turns(turns);
            if (settings == null || pairs.Count == 0) return Task.FromResult("");
            return OpenLoop.Service.Worker.SessionTitles.AskAsync(settings(), workspace, model, pairs,
                CancellationToken.None);
        }

        /// <summary>重命名框「让AI总结」：用本会话当前模型/轮次取标题，只返回文本。</summary>
        internal Task<string> SuggestTitleForRename()
            => SuggestTitleAsync(_settings, Session.Workspace, _model, Session.Book.Turns);

        /// <summary>
        /// 起一次标题并提示：Worker（Session）与 Loop（loops.json）只有「上一次标题」和「写回后怎么回显」
        /// 两处不同，提示词、清洗、日志与失败提示都在这一份。apply 收到的标题已清洗，返回展示用标题。
        /// </summary>
        internal static async Task GenerateTitleAsync(AppSettings settings, string workspace, string model,
            IReadOnlyList<ChatTurn> turns, string previous, Func<string, string> apply, string logTag,
            bool notify, Action<string, string, bool> report)
        {
            if (turns == null || turns.Count == 0) return;
            try
            {
                string title = await OpenLoop.Service.Worker.SessionTitles.AskAsync(settings, workspace, model,
                    Turns(turns), CancellationToken.None);
                if (title.Length == 0)
                {
                    // 空返回也留痕：静默放弃只会让用户以为「自动总结没工作」又无从查起
                    AppLog.Warn(logTag + "：模型没有返回可用正文（轮数 " + turns.Count + "，模型 " + model + "）");
                    return;
                }
                string shown = apply(title);
                // 标题变化很小（同长度、同位置），不提示的话用户会以为没生效
                if (notify) report(string.Equals(previous, title, StringComparison.Ordinal)
                    ? Localization.T("标题未变化") : Localization.T("标题已更新"), shown, false);
            }
            catch (Exception ex)
            {
                AppLog.Warn(logTag + "失败：" + ex.Message);
                if (notify) report(Localization.T("总结失败"), ex.Message, true);
            }
        }

        /// <summary>
        /// 用当前模型给会话起标题：自动生成在 A 的首轮收尾做（Web/Puppet 建的会话也有），
        /// 这里是标题左侧重算图标的手动覆盖；不随每轮结束自动更新，免得覆盖用户手动起的标题。
        /// </summary>
        private Task SummarizeTitleAsync(bool force)
        {
            if (!force && Session.ManualTitle) return Task.CompletedTask;
            var session = Session;
            return GenerateTitleAsync(_settings(), session.Workspace, _model, session.Book.Turns, session.CustomTitle,
                title =>
                {
                    session.ManualTitle = false;
                    session.CustomTitle = title;
                    _lblTitle.Text = session.Title;
                    TitleChanged?.Invoke(session);
                    return session.Title;
                }, "生成标题", force, Notify);
        }

        /// <summary>
        /// 标题输入用的问答对：宿主消息（User 为空）不是对话内容；消息前面挂的宿主说明块
        /// （「用户正看着左栏…」）只取用户自己写的正文（UserBody），否则标题落成说明块的首行。
        /// 与 Service 的 <c>SessionTitles.Dialog</c> 同一口径：有普通轮时只取普通轮。
        /// </summary>
        private static List<(string User, string Assistant)> Turns(IReadOnlyList<ChatTurn> turns)
        {
            var all = turns.Where(t => t.User != null)
                .Select(t => (User: OpenLoop.Service.Worker.SessionTitles.Topic(t.UserText),
                    Assistant: t.Notice ? "" : t.AssistantText, t.Notice))
                .Where(t => t.User.Length > 0)
                .ToList();
            var real = all.Where(t => !t.Notice).ToList();
            return (real.Count > 0 ? real : all).Select(t => (t.User, t.Assistant)).ToList();
        }

        /// <summary>提交输入框。immediate=true 时运行中会打断本轮，收尾后立刻发这一条（Enter 的语义）。</summary>
        private (bool Ok, string Message) Submit(bool immediate = false)
        {
            string text = _txtInput.Text.Trim();

            // 正在编辑排队项：这一下只把新正文交给 A（空文本按撤回），不发送。
            // 编辑态点「编辑」时已同时在 A 端冻结（hold）；保存/撤回后由快照重建镜像。
            if (_editing != null)
            {
                var editing = _editing;
                _editing = null;
                string savedText = text;
                int index = IndexOfQueued(editing);
                _txtInput.Clear();
                UpdateSendButton();
                if (index >= 0)
                {
                    _ = SubmitEditAsync(index, savedText, editing.Text);
                    return (true, Localization.T(savedText.Length == 0 ? "SessionQueueRemoved" : "SessionQueueUpdated"));
                }
                // 已被 A 收走（轮后续发/别的入口删掉）：没有可编辑项，保留输入让用户重发
                _txtInput.Text = savedText;
                return (false, Localization.T("SessionQueueUpdated"));
            }

            // /tcf bot（仅 Bot 形态）：左栏看本工作区的 Bot 历史（§14.3）。
            // 它是 TCF 目标（Kind=botsessions），由宿主设施读 .openloop/chats，不经 agent；纯只读。
            if (IsBotSession && IsCommand(text, "/tcf")
                && string.Equals(text["/tcf".Length..].Trim(), "bot", StringComparison.OrdinalIgnoreCase))
            {
                OpenTarget(TargetSpec.BotSessionsKind);
                _txtInput.Clear();
                return (true, Localization.T("SessionTargetOpened"));
            }

            // /tcf [路径]：不带路径 = 工作区文件夹；写法不要求精确（plan.md、docs/plan.md、/docs/plan.md 都行），
            // 命中文件夹开文件夹管理器，命中文件按扩展名选编辑器（svg / html / gltf 带预览）
            if (TargetFileCommand(text, out string targetPath, out string targetRequest))
            {
                if (!OpenTarget(TargetSpec.FolderKind, path: targetPath))
                {
                    _txtInput.Clear();
                    return (true, Localization.T("SessionTargetOpenFailed"));
                }
                if (targetRequest.Length == 0)
                {
                    _txtInput.Clear();
                    return (true, Localization.T("SessionTargetOpened"));
                }
                // 不在这里拼启用提示：发送入口（SendTask）对用户消息统一拼，避免重复
                text = targetRequest;
            }

            // /sysprompt、/agentsmd（/agentsmd global 改全局 AGENTS.md）：打开左栏目标面板；
            // 带要求时把要求当普通消息发给本会话，由本会话的模型经 Target* 动作逐条改（不再另起旁路会话）。
            // A/B 模式下编辑面只走直配（§9 界面收紧）：命令只读，不打开编辑面、不落盘。
            if (TargetCommand(text, out string kind, out string request))
            {
                if (HarnessMode.IsEval(Session?.Workspace ?? ""))
                    return (false, Localization.T("HarnessPromptEditReadOnlyInEval"));
                OpenTarget(kind);
                if (request.Length == 0)
                {
                    _txtInput.Clear();
                    return (true, Localization.T("SessionTargetOpened"));
                }
                // 不在这里拼启用提示：发送入口统一拼，避免重复
                text = request;
            }

            //「/命令」先在这里分流：命令不走普通对话
            if (TryRunCommand(text))
            {
                _txtInput.Clear();
                return (true, Localization.T("SessionCommandExecuted"));
            }
            //命令写了但没写请求：只提示，不要把「/btw」本身当任务发出去
            if (IsCommand(text, "/btw") || IsCommand(text, "/complain") || IsCommand(text, "/report"))
                return (false, Localization.T("SessionCommandEmpty"));

            //「/技能名 请求…」展开成让 Worker 先读技能再执行的任务，后面按普通输入发送/排队
            text = SlashCommands.SkillTask(text, _skillCommands) ?? text;

            if (_running)
            {
                if (text.Length == 0 && _attachments.Count == 0)
                {
                    Stop();
                    return (true, Localization.T("SessionRunStopped"));
                }
                // 运行中提交：直接交给 A，A 把消息放进它自己的 Pending（唯一真相源），
                // 轮后 TakeBatch 自动续发；壳只读回包镜像，不再本机入队/打断。
                var pendingFiles = _attachments.ToList();
                _ = EnqueueViaAAsync(text, _mode, immediate, pendingFiles, null, fromUser: true);
                _txtInput.Clear();
                if (pendingFiles.Count > 0)
                {
                    _attachments.Clear();
                    UpdateAttachments();
                }
                SetMode("task");
                _chat.ScrollToEnd();
                return (true, Localization.T(immediate ? "SessionQueuedNextStep" : "SessionQueuedAfterTurn"));
            }

            if (text.Length == 0 && _attachments.Count == 0) return (false, Localization.T("SessionInputEmpty"));
            var files = _attachments.ToList();
            SendTask(_mode, text, files, fromComposer: true);
            SetMode("task");
            return (true, Localization.T("SessionSent"));
        }

        private void OnSendClick(object sender, EventArgs e)
        {
            // 联想浮层开着时点发送等同回车：先选中，不把「@…」「/…」当正文发出去（已敲全的命令/参数直接发）
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text) && !ArgExact()) { _cmdPopup.Accept(); return; }
            // 免费额度撞墙后按钮是「继续」：输入框为空时点它就把继续发出去
            if (_txtInput.Text.Trim().Length == 0 && _attachments.Count == 0 && !_running && QuotaOnLastTurn)
            {
                if (BlockContinueOnLongQuotaWindow(Session.Book.Turns)) return;
                SendTask("task", Localization.T("ContinuePrompt"));
                SetMode("task");
                return;
            }
            // 运行中点发送与 Enter 一致：打断本轮、收尾后立刻发；要等本轮返回用 Ctrl+Enter
            Submit(immediate: true);
        }

        /// <summary>识别 /btw、/fork；返回 true 表示这条输入已被命令消费。</summary>
        private bool TryRunCommand(string text)
        {
            // Bot 形态（§3.2）：会派生别的会话或拉起 Loop 的命令一律不执行。
            // 命令表里也把它们去掉（见 AvailableCommands），这里再兜一道，防止手敲绕过去。
            if (IsBotSession && IsBotForbiddenCommand(text))
            {
                Notify(Localization.T("Bot 模式不支持这个命令"),
                    Localization.T("Bot 只有一个固定会话，不能派生别的会话或拉起 Loop。"), error: true);
                return true;
            }

            if (IsCommand(text, "/btw")) return TryBtwCommand(text);

            if (IsCommand(text, "/complain"))
                return TryComplainCommand(text, ComplaintText,
                    feedback => ComplaintRequested?.Invoke(Session, feedback));

            if (IsCommand(text, "/report"))
                return FindingCommand.TryRun(Session.Workspace, text, Notify);

            if (IsCommand(text, "/puppet")) return TryPuppetCommand(text);

            if (IsCommand(text, "/compact")) return TryCompactCommand();

            if (IsCommand(text, "/fork"))
                return TryForkCommand(text, RequestFork);

            if (IsCommand(text, "/init"))
            {
                RunInit(text);
                return true;
            }

            if (IsCommand(text, "/bot-init"))
            {
                RunBotInit();
                return true;
            }

            if (IsCommand(text, "/new"))
                return TryNewCommand(text,
                    request => NewSessionRequested?.Invoke(Session, request),
                    request => LoopSessionRequested?.Invoke(Session, request));

            if (IsCommand(text, "/loopapp")) return TryLoopAppCommand(text);

            return false;
        }

        /// <summary>
        /// /init：初始化当前 Worker 工作区；/init bot 转 BotInit 体检。
        /// 不建会话、不动 harness；默认只补缺失文件，--force 才覆盖（留 .bak）。
        /// </summary>
        private void RunInit(string text)
        {
            if (_running)
            {
                Notify(Localization.T("正在运行"),
                    Localization.T("请先停止当前任务，再执行 /init。"), error: true);
                return;
            }
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(workspace))
            {
                Notify(Localization.T("缺少工作区"),
                    Localization.T("/init 需要当前会话有工作区。"), error: true);
                return;
            }

            // 宾语：bot → Bot 体检；其余（含不带）→ 工作区初始化
            var parts = (text ?? "").Trim().Split([' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
            string verb = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "";
            bool force = parts.Skip(1).Any(p => string.Equals(p, "--force", StringComparison.OrdinalIgnoreCase));

            try
            {
                var output = new StringWriter();
                if (verb == "bot")
                {
                    int code = OpenLoop.Service.Shell.BotInit.Run(workspace, false, output);
                    string report = output.ToString().TrimEnd();
                    if (code == 0) Notify(Localization.T("Bot 体检完成"), report);
                    else Notify(Localization.T("Bot 体检未通过"), report, error: true);
                    return;
                }
                if (verb.Length > 0)
                {
                    Notify(Localization.T("/init 参数不识别"),
                        Localization.T("可用：/init（初始化工作区）、/init bot（初始化 Bot）。"), error: true);
                    return;
                }

                int code2 = OpenLoop.Service.Shell.WorkspaceInit.Run(workspace, force, output);
                string report2 = output.ToString().TrimEnd();
                if (code2 == 0) Notify(Localization.T("工作区已初始化"), report2);
                else Notify(Localization.T("初始化未完全成功"), report2, error: true);
            }
            catch (Exception ex)
            {
                Notify(Localization.T("执行 /init 失败"), ex.Message, error: true);
                AppLog.Error("执行 /init 失败", ex);
            }
        }

        /// <summary>/bot-init：对当前 Worker 工作区跑一次 Bot 体检；不建会话、不动 harness。</summary>
        private void RunBotInit()
        {
            if (_running)
            {
                Notify(Localization.T("正在运行"),
                    Localization.T("请先停止当前任务，再执行 /bot-init。"), error: true);
                return;
            }
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(workspace))
            {
                Notify(Localization.T("缺少工作区"),
                    Localization.T("/bot-init 需要当前会话有工作区。"), error: true);
                return;
            }
            try
            {
                var output = new StringWriter();
                int code = OpenLoop.Service.Shell.BotInit.Run(workspace, false, output);
                string report = output.ToString().TrimEnd();
                if (code == 0)
                    Notify(Localization.T("Bot 体检完成"), report);
                else
                    Notify(Localization.T("Bot 体检失败") + "（" + code + "）", report, error: true);
            }
            catch (Exception ex)
            {
                AppLog.Error("执行 /bot-init 失败", ex);
                Notify(Localization.T("Bot 体检失败"), ex.Message, error: true);
            }
        }

        /// <summary>/loopapp 的生成指示：告诉会话里的 agent 用 LoopApp 五步把需求做成单页界面。</summary>
        internal static string LoopAppInstruction(string request)
        {
            var sb = new StringBuilder();
            sb.AppendLine("[LoopApp 生成] 请用 LoopApp 工具生成一个界面：");
            sb.AppendLine("需求：" + request);
            sb.AppendLine("按以下步骤执行：");
            sb.AppendLine("1. LoopApp(create, \"<应用名>\") 建目录并复制运行时；");
            sb.AppendLine("2. WriteFile 写 index.html 与 app.js：index.html 引用 ./runtime/openui.css 与 ./runtime/openui.js，app.js 用 ui.mount 渲染，无构建、无网络依赖；");
            sb.AppendLine("3. LoopApp(open, \"<应用名>\") 打开给用户看；");
            sb.AppendLine("4. 需要调整时改文件后用 LoopApp(reload, \"<应用名>\") 重新加载，不要用 location.reload()；");
            sb.AppendLine("5. 页面用 ui.submit 提交，提交后壳会立即收起（无需再调 LoopApp(close)）；不想再让用户看时再 close。");
            sb.AppendLine("要求：中文文案；视觉遵循 openui 运行时既有样式（page/card/btn/table 等），不要自造一套皮肤。");
            return sb.ToString().TrimEnd();
        }

        internal static bool IsCommand(string text, string command)
            => text.Equals(command, StringComparison.OrdinalIgnoreCase)
                || (text.StartsWith(command, StringComparison.OrdinalIgnoreCase)
                    && text.Length > command.Length
                    && char.IsWhiteSpace(text[command.Length]));

        /// <summary>
        /// /new 后面第一个词是 host（OpenLoop 自身工作区，与 /report host 同一语义）：
        /// 这一条不是「新开 Worker 会话」而是「新开 Loop 会话」，返回去掉 host 之后的剩余内容。
        /// </summary>
        internal static bool HostTarget(string request, out string rest)
        {
            rest = request ?? "";
            string body = rest.Trim();
            int space = body.IndexOfAny([' ', '\t', '\n']);
            string token = space < 0 ? body : body[..space];
            if (!string.Equals(token, WorkspaceNames.Host, StringComparison.OrdinalIgnoreCase)) return false;
            rest = space < 0 ? "" : body[(space + 1)..].Trim();
            return true;
        }

        /// <summary>宿主消息（不是模型回复）：写进对话流让用户看见壳在做什么；不进模型上下文。</summary>
        private ChatTurn ShowHostLine(string text)
        {
            var turn = new ChatTurn { Assistant = new ChatMessage("assistant", text) };
            Session.Book.AddTurn(turn);
            RefreshChat();
            _chat.ScrollToEnd();
            return turn;
        }

        /// <summary>/compact：A 把较早的消息换成摘要；返回的压缩历史同步到本地副本，旁路/分叉也用新上下文。</summary>
        protected override async Task CompactContextAsync()
        {
            if (_compacting) return;
            _compacting = true;
            // 压缩要调一次模型（最长 2 分钟）：先在对话里留一条宿主消息，别让用户以为命令没生效
            var host = ShowHostLine(Localization.T("正在压缩上下文…（最长约 2 分钟）"));
            string status = _lblStatus.Text;
            _lblStatus.Text = Localization.T("Status") + ": 压缩上下文…";
            try
            {
                var result = await Client.CompactAsync(Session.Id);
                if (result == null)
                {
                    host.AssistantText = Localization.T("压缩失败") + "：" + Localization.T("Worker 不认识这个会话。");
                    RefreshChat();
                    Notify(Localization.T("压缩失败"), Localization.T("Worker 不认识这个会话。"), error: true);
                    return;
                }
                if (!result.Ok)
                {
                    host.AssistantText = Localization.T("未压缩") + "：" + (result.Error ?? Localization.T("没有可压缩的上下文。"));
                    RefreshChat();
                    Notify(Localization.T("未压缩"), result.Error ?? Localization.T("没有可压缩的上下文。"), error: true);
                    return;
                }
                // 挂到最后一条真实轮次：宿主行不进模型上下文，也不参与 transcript 回读对号（挂它重启后摘要会丢）
                var anchor = Session.Book.Turns.LastOrDefault(t => t.User != null);
                if (anchor != null && result.Messages is { Count: > 0 })
                {
                    ChatStore.AttachTranscript(anchor, result.Messages);
                    // 与 A 同一份写法：压缩结果作为一条宿主消息挂在最近一轮末尾（摘要在折叠区里）
                    anchor.Notes.Add(new ChatNote
                    {
                        Kind = "compact",
                        Text = ChatHistory.CompactionNote(result.Before, result.After,
                            AgentContext.SummaryOf(result.Messages))
                    });
                }
                // 进度行功成身退：压缩结果已挂成宿主消息
                Session.Book.RemoveTurns(new HashSet<ChatTurn> { host });
                RefreshChat();
                UpdateContext(result.After);
                Notify(Localization.T("已压缩上下文"), $"{result.Before:N0} → {result.After:N0} tokens");
            }
            catch (Exception ex)
            {
                AppLog.Error("压缩上下文失败", ex);
                host.AssistantText = Localization.T("压缩失败") + "：" + ex.Message;
                RefreshChat();
                Notify(Localization.T("压缩失败"), ex.Message, error: true);
            }
            finally
            {
                _compacting = false;
                _lblStatus.Text = status;
            }
        }

        /// <summary>
        /// /puppet &lt;action&gt; &lt;参数…&gt;：把这条请求作为「协作提示」塞进本会话队列（淡黄底、不走用户消息），
        /// 由会话里的 agent 用 Puppet 工具执行并回报结果。壳在 shell 进程，Worker 在 A 进程，所以 target=shell。
        /// </summary>
        protected override async Task RunPuppetActionAsync(string request)
        {
            try
            {
                var sheet = await PuppetActions.LoadAsync();
                string notice = PuppetActions.NoticeText(sheet, request, "shell");
                var result = await Client.NoticeAsync(Session.Id, notice, "puppet");
                if (result == null) Notify(Localization.T("未执行"), Localization.T("Worker 不认识这个会话。"), error: true);
                else Notify(Localization.T("已交给会话执行"), request);
            }
            catch (Exception ex)
            {
                AppLog.Error("执行 Puppet action 失败", ex);
                Notify(Localization.T("未执行"), ex.Message, error: true);
            }
        }

        /// <summary>转给 Loop 的用户反馈：只带一句，上下文由 Loop 用 ReadSession 按需读源会话。</summary>
        private string ComplaintText(string complaint)
            => ComposeComplaint("Worker", Session.Title, complaint,
                ChatHistory.PathFor(Session.Workspace, Session.Id), Session.Workspace, Session.Id);

        /// <summary>@ 引用另一个会话时附带的轮数：账本 limit.mention_turns，同样可配置与演化。</summary>
        internal static int MentionTurns(string workspace)
            => LedgerValue(workspace, FeatureCatalog.MentionTurns, FeatureCatalog.DefaultMentionTurns);

        /// <summary>工具闪现区节拍（毫秒）：读本工作区账本的 limit.flash_interval，可在激活集里配置与演化。</summary>
        internal static int FlashIntervalMs(string workspace)
            => LedgerValue(workspace, FeatureCatalog.FlashInterval,
                FeatureCatalog.DefaultFlashInterval, ChatFlow.ChatFlowControl.FlashMinInterval,
                ChatFlow.ChatFlowControl.FlashMaxInterval);

        /// <summary>
        /// 步数提示阈值：账本 limit.steps_hint（0 = 关闭）。既是模型每次收到的「已用 N 步」间隔，
        /// 也是「让他收尾」按钮的出现阈值——两处同源，改一处不会漏另一处。
        /// </summary>
        internal static int StepsHintThreshold(string workspace)
            => FeatureCatalog.StepsHintOf(workspace);

        /// <summary>「工作中…」指示行的进度后缀（N 步 · M 分钟）：ChatFlow 那边的文案本来就是中文，这里不另走资源。</summary>
        internal static string ThinkingProgressText(int steps, int seconds)
        {
            var parts = new List<string>();
            if (steps > 0) parts.Add(steps + " 步");
            if (seconds >= 60) parts.Add(seconds / 60 + " 分钟");
            else if (seconds > 0) parts.Add(seconds + " 秒");
            return string.Join(" · ", parts);
        }

        private static int LedgerValue(string workspace, string id, int fallback,
            int min = 0, int max = 50)
        {
            try
            {
                var ledger = Ledger.Open(workspace);
                int value = FeatureCatalog.ValueOf(ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal), id, fallback);
                return Math.Clamp(value, min, max);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取账本数值失败（" + id + "）：" + ex.Message);
                return fallback;
            }
        }

        /// <summary>Worker 与 Loop 的 /complain 共用同一段反馈格式，只有申诉对象不同。</summary>
        internal static string ComposeComplaint(string role, string title,
            string complaint, string historyPath = null, string workspace = null, string sessionId = null)
        {
            var sb = new StringBuilder();
            sb.Append("[用户反馈] 对 ").Append(role).Append(" 表现不满（会话「")
                .Append(title).Append("」）：").AppendLine(complaint);
            sb.Append("需要轮次与工具细节时用 ReadSession 工具读源会话（session=\"").Append(title)
                .AppendLine("\"，offset/count/step/steps/query 可选；query 以 re: 开头按正则检索，按需读取避免浪费 token）。");
            // 会话 id 与落盘文件名是两个命名空间：不写清楚，agent 会把 <哈希>.json 当成 id 去开会话
            if (!string.IsNullOrWhiteSpace(sessionId))
                sb.Append("源会话 id：").Append(sessionId)
                    .AppendLine("（ReadSession 认这个 id；下面的 .json 文件名只是落盘文件名，不是会话 id）");
            if (!string.IsNullOrWhiteSpace(historyPath))
                sb.Append("会话已关闭时再读文件：").AppendLine(historyPath);
            if (!string.IsNullOrWhiteSpace(workspace))
                sb.Append("来源会话工作区：").Append(workspace);
            return sb.ToString().TrimEnd();
        }

        /// <summary>镜像里某个条目的下标（A 的 pending 端点按这个 index 操作）。</summary>
        private int IndexOfQueued(PendingItem item) => PendingOps.IndexOf(_queue, item);

        /// <summary>
        /// 队列行「立即/等本轮」切换：PendingQueueView 已经本机切了模式，这里把切换交给 A。
        /// A 的 Pending.Immediate 会驱动软打断，壳不再 RequestInterrupt / DrainQueue。
        /// </summary>
        private void OnImmediateRequested(PendingItem item)
        {
            int index = IndexOfQueued(item);
            if (index >= 0) _ = PendingOpAsync(index, "toggle");
        }

        /// <summary>
        /// 运行中提交/入队：直接交给 A 的 /messages 端点入 Pending（唯一真相源），
        /// 把回包快照镜像到队列栏。失败时通知用户并把正文留在输入框（附件不丢）。
        /// </summary>
        private async Task EnqueueViaAAsync(string text, string tag, bool immediate,
            IReadOnlyList<string> attachments, string context, bool fromUser = false)
        {
            // TCF：排队中的用户消息与直接发送同一口径——目标变了才带一次启用提示；
            // 发不出去时恢复的是用户正文，不是拼了说明的那一份。
            string body = text;
            bool sent = false;
            if (fromUser) body = WithTargetDirective(text, out sent);
            try
            {
                var snapshot = await Client.SendAsync(Session.Id, tag ?? "task", body, CancellationToken.None,
                    immediate: immediate, imageModel: _imageModel, paths: attachments, context: context);
                if (snapshot != null)
                {
                    if (sent) _targetPane.CommitDirective();
                    ApplySnapshot(snapshot);
                    ChatStore.Save(Session.Workspace, Session.Book.Turns, Session.Id, _model, _effort);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("排队到 A 失败：" + ex.Message);
                Notify(Localization.T("排队失败"), ex.Message, error: true);
                // 串行提交失败：把正文放回输入框，附件也恢复，用户可重发
                if (_txtInput.Text.Trim().Length == 0) _txtInput.Text = text;
                if (attachments is { Count: > 0 })
                {
                    _attachments.AddRange(attachments);
                    UpdateAttachments();
                }
            }
        }

        /// <summary>编辑保存/撤回：交给 A 的 pending/edit 端点，空文本按撤回；失败走 PendingOps 的统一善后。</summary>
        /// <param name="expected">点「编辑」时那一行的正文：队列在编辑期间被增删后下标会移，对不上时 A 不改错条目。</param>
        private async Task SubmitEditAsync(int index, string text, string expected = null)
        {
            try
            {
                var snapshot = await Client.PendingAsync(Session.Id, index, "edit", text, expected);
                if (snapshot != null) ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存排队项失败：" + ex.Message);
                await PendingOps.EditSaveFailed(index, text, expected, ex.Message,
                    saved => _txtInput.Text = saved, Notify,
                    (i, action, exp) => Client.PendingAsync(Session.Id, i, action, null, exp));
            }
        }

        /// <summary>队列行的「立即发送」（✈）：让 A 立刻发出这一条，界面跟着 A 的回包刷新。</summary>
        private void OnQueueSendNow(PendingItem item)
        {
            int index = IndexOfQueued(item);
            if (index >= 0) _ = PendingOpAsync(index, "send");
        }

        /// <summary>
        /// 打断/收回按点击顺序串起来：连点「立即→等本轮」时两条请求不能反序到达，否则打断收不回来。
        /// </summary>
        private Task _interruptChain = Task.CompletedTask;

        private void RequestInterrupt(bool on = true)
        {
            var client = Client;
            string id = Session.Id;
            _interruptChain = ChainInterruptAsync(_interruptChain, client, id, on);
        }

        private static async Task ChainInterruptAsync(Task previous, WorkerApiClient client, string id, bool on)
        {
            await previous;
            try
            {
                await client.InterruptAsync(id, on);
            }
            catch (Exception ex)
            {
                AppLog.Warn("打断当前轮失败：" + ex.Message);
            }
        }

        /// <summary>队列里的条目被删掉时退出编辑态，别让「保存」留在按钮上。</summary>
        private void DropEdit(PendingItem item)
        {
            if (!ReferenceEquals(_editing, item)) return;
            _editing = null;
            UpdateSendButton();
        }

        private bool _freezingEdit;

        /// <summary>把排队文本放回输入框编辑，发送按钮变成「保存」。</summary>
        private async void BeginEdit(PendingItem item)
        {
            // 自动插入的宿主消息（协作提示/自愈「继续」）不给编辑：带回输入框会覆盖用户正在敲的内容
            if (item == null || item.Auto || !_queue.Items.Contains(item) || _freezingEdit) return;
            int index = IndexOfQueued(item);
            if (index < 0) return;
            // 换一条编辑：先把上一条解冻，否则它会一直停在 A 的队列里不再续发
            if (_editing != null && !ReferenceEquals(_editing, item)) ReleaseEdit();
            _freezingEdit = true;
            // 本地先冻结这一行（✈ 立刻收掉），服务端回包到之前也不给发编辑前的旧正文
            _queue.Hold(item);
            _pending.Sync();
            try
            {
                // 先让 A 冻结这一条（轮后/步后都不再取走），确认成功后才打开编辑器；
                // 否则点「编辑」的瞬间它可能正好被发出（2026-12-10 用户反馈）
                var snapshot = await Client.PendingAsync(Session.Id, index, "hold", null, item.Text);
                if (IsDisposed || Session == null) return;
                if (snapshot == null)
                {
                    _queue.Release(item);
                    _pending.Sync();
                    Notify(Localization.T("SessionEditTooLate"), Localization.T("SessionEditTooLateBody"), error: true);
                    return;
                }
                ApplySnapshot(snapshot);
                var target = _queue.Items.FirstOrDefault(i => i.Text == item.Text && !i.Auto);
                if (target == null) return;
                _editing = target;
                _queue.Hold(target);
                _pending.Sync();   // 冻结立刻生效：这一行的「立即发送」要马上收掉，别让用户按下去发编辑前的旧正文
                _txtInput.Text = target.Text;
                _txtInput.SelectionStart = _txtInput.Text.Length;
                _txtInput.Focus();
                UpdateSendButton();
            }
            catch (Exception ex)
            {
                AppLog.Warn("冻结排队项失败：" + ex.Message);
                _queue.Release(item);
                _pending.Sync();
                Notify(Localization.T("排队操作失败"), ex.Message, error: true);
            }
            finally { _freezingEdit = false; }
        }

        /// <summary>退出编辑但没保存（换一条编辑）：解除 A 端的冻结。</summary>
        private void ReleaseEdit()
        {
            var editing = _editing;
            _editing = null;
            UpdateSendButton();
            if (editing == null) return;
            int index = IndexOfQueued(editing);
            if (index >= 0) _ = ReleaseEditAsync(index, editing.Text);
        }

        /// <summary>解冻一条排队项：不发 release 的话它会一直停在 A 的队列里不被取走。</summary>
        private async Task ReleaseEditAsync(int index, string expected)
        {
            try { await Client.PendingAsync(Session.Id, index, "release", null, expected); }
            catch (Exception ex) { AppLog.Warn("解冻排队项失败：" + ex.Message); }
        }

        /// <summary>关视图前解冻正在编辑的排队项，等释放请求发完再销毁客户端。</summary>
        private async void ReleaseHeldEditThenDispose()
        {
            var editing = _editing;
            _editing = null;
            if (editing != null)
            {
                int index = IndexOfQueued(editing);
                if (index >= 0) await ReleaseEditAsync(index, editing.Text);
            }
            _client?.Dispose();
            _loopClient?.Dispose();
        }

        /// <summary>
        /// 轮后不再由壳发下一条（A 的 TakeBatch 负责续发）；这里只拉一次快照把 A 的
        /// 新状态并回界面，避免队列栏停在上一轮的镜像上。
        /// </summary>
        private async void DrainQueue()
        {
            if (IsDisposed || Session == null) return;
            try
            {
                var snapshot = await Client.GetAsync(Session.Id);
                if (snapshot != null) ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("刷新队列快照失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 宿主自己写的一条提示（记忆账本起的处理/分诊会话、Harness 辅助配置）：
        /// 交给 A 的 /notice 端点入 Pending（空闲直接开跑、运行中排队），界面按宿主提示折行。
        /// </summary>
        internal void PostNotice(string text, string kind = "host")
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => PostNotice(text, kind))); }
                catch (InvalidOperationException) { }
                return;
            }
            _ = PostNoticeAsync(text, string.IsNullOrWhiteSpace(kind) ? "host" : kind);
        }

        private async Task PostNoticeAsync(string text, string tag)
        {
            try
            {
                var snapshot = await Client.NoticeAsync(Session.Id, text, tag);
                if (snapshot != null) ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("提交宿主提示失败：" + ex.Message);
                Notify(Localization.T("提交宿主提示失败"), ex.Message, error: true);
            }
        }

        private void SetMode(string tag) => _mode = string.IsNullOrWhiteSpace(tag) ? "task" : tag;

        private void OnModelChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling || _initializing) return;
            if (_selModel.SelectedValue is not string id || string.IsNullOrWhiteSpace(id)) return;
            // 手选模型后反查并选中它所属的提供商、按新提供商重填模型列表（F-ae6f2e93）
            _picker.OnUserModelSelected(id);
            // 运行中改了也照收：下一轮用它（轮内不拉回，见 ApplySnapshot）
            _model = id;
            UpdateContext(_ctxTokens);   // 换了模型上下文上限也变了，标签要跟着刷新
            UpdateAttachments();         // 附件上限按模型类别算，换模型要跟着变
            // 详情页的「模型 / Context」跟着立刻刷新：不刷的话停止后改模型，详情页还停在旧值
            // （用户据此以为换模型没生效；Loop 侧 OnModelChanged 一直是刷的，两侧对齐）
            ApplyDetail();
            Persist(s =>
            {
                s.Model = id;
                ModelChoices.RecordUse(s, id);
            });
            UpdateEvolveButtonEnabled();
        }

        private void OnImageModelChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_fillingImages || _initializing) return;
            if (_selImage.SelectedValue is string id) _imageModel = id;
        }

        private void OnToggleImagePicker(object sender, EventArgs e)
        {
            if (_imagePicker != null && !_imagePicker.IsDisposed)
            {
                _imagePicker.Close();
                _imagePicker = null;
                return;
            }
            var picker = new ImagePickerForm(_settings, _picker.OnlyFree, _imageModel, _imageProfile,
                (model, profile) =>
                {
                    _imageModel = model;
                    _imageProfile = profile;
                    Persist(s => s.ImageProfile = profile);
                }, Workspace);
            _imagePicker = picker;
            picker.FormClosed += (_, _) => { if (ReferenceEquals(_imagePicker, picker)) _imagePicker = null; };
            picker.PlaceAbove(_btnImage as Control);
            picker.Show(FindForm());
        }

        private void OnAttachClick(object sender, EventArgs e)
        {
            int limit = MediaModels.AttachmentLimit(_model);
            var picked = AttachmentsUi.Pick(FindForm(), _attachments, limit, out bool overflow);
            if (picked == null) return;
            _attachments.Clear();
            _attachments.AddRange(picked);
            if (overflow) Notify(Localization.T("附件太多"), string.Format(Localization.T("TooManyAttachmentsBody"), limit), error: true);
            UpdateAttachments(announce: true);
        }

        /// <summary>拖放到输入区的文件追加成附件（和附件按钮同一套上限与去重）。</summary>
        private void AddDroppedFiles(string[] paths)
        {
            int limit = MediaModels.AttachmentLimit(_model);
            if (AttachmentsUi.Add(_attachments, paths, limit))
                Notify(Localization.T("附件太多"), string.Format(Localization.T("TooManyAttachmentsBody"), limit), error: true);
            UpdateAttachments(announce: true);
        }

        private void OnAttachMenu(object sender, AntdUI.ObjectNEventArgs e)
        {
            string key = _btnAttach.SelectedValue as string;
            _btnAttach.SelectedValue = null;
            _btnAttach.Invalidate(); // AntdUI 复位 SelectedValue 不重绘，无文本的图标按钮会停在空白态
            if (string.IsNullOrEmpty(key)) return;
            if (key == AttachmentsUi.AddAttachmentTag) { OnAttachClick(sender, EventArgs.Empty); return; }
            AttachmentsUi.AskRemove(FindForm(), _attachments, key);
            UpdateAttachments();
        }

        private void UpdateAttachments(bool announce = false)
        {
            int limit = MediaModels.AttachmentLimit(_model);
            AttachmentsUi.FillMenu(_btnAttach, _attachments);
            _lblAttach.Text = AttachmentsUi.Label(_attachments, limit);
            _lblAttach.Visible = _attachments.Count > 0;
            if (_attachments.Count > 0) _tips.SetToolTip(_lblAttach, string.Join("\n", _attachments));
            UpdateSendButton();
            if (announce && _attachments.Count > 0)
                Notify(Localization.T("已添加附件"), AttachmentsUi.Label(_attachments, limit));
        }

        private void OnEffortChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling || _initializing) return;
            // 运行中改了也照收：下一轮用它（轮内不拉回，与模型下拉同一口径）
            _effort = _picker.Effort;
            ApplyDetail();
            Persist(s => s.ReasoningEffort = _effort);        }

        private void Persist(Action<AppSettings> apply, Action<AppSettings, Action<string>> clear = null)
        {
            try
            {
                // Bot 会话：运行参数只写工作区覆盖层的白名单字段（§4.5），不落全局——
                // 否则 Bot 里换个模型就把正式 OpenLoop 的默认模型改掉了。
                bool bot = Session != null && OpenLoop.Service.Sessions.SessionModes.IsBot(Session.Mode);
                var scope = bot ? SettingsScope.ForWorkspace(Session.Workspace) : SettingsScope.Global;
                var result = SettingsWrites.Apply(scope, _settings, apply,
                    allow: bot ? SettingsMan.CanWriteWorkspace : null, revision: null, clearChange: clear);
                if (!result.Ok) AppLog.Warn("保存设置失败：" + result.Error);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存设置失败：" + ex.Message);
            }
        }

        private void SelectEffort(string effort)
        {
            _effort = effort ?? "";
            _picker.SelectEffort(_effort);
        }

        private void OnFreeToggle(object sender, AntdUI.BoolEventArgs e)
        {
            if (_settings == null || _picker.Filling) return;
            Persist(s => s.OnlyFreeModels = _picker.OnlyFree);
            FillModels();
        }

        /// <summary>侧栏按钮组水平居中：FlowLayoutPanel 只按 Margin 摆放，宽度变化后重算左右留白。</summary>
        private void OnFlowLayout(object sender, LayoutEventArgs e)
        {
            FlowButtons.Center(sender as FlowLayoutPanel);
            // 详情页信息网格跟着侧栏宽度伸缩（FlowLayoutPanel 不替子控件拉伸）
            if (ReferenceEquals(sender, _detailFlow)) DetailRows.Fit(_detailGrid, _detailFlow);
        }

        private void FitLoopLabels()
        {
            int width = Math.Max(Dip(120), _loopFlow.ClientSize.Width - Dip(28));

            // 多行说明统一走 FitWrapped：AutoSize=true 时 AntdUI.Label 只按单行量高度，
            // 长句（def/考核题/状态行）在窄侧栏下会被裁成一行（F-20ed0f28）。
            FitWrapped(_lblDef, width);
            FitWrapped(_lblTasks, width);
            FitWrapped(_lblStatus, width);
            FitWrapped(_lblTrace, width);
            FitWrapped(_lblCandidate, width);
            FitWrapped(_lblEvolveHint, width);
            // 单行短标签保持 AutoSize：内容短、没有裁行风险，交回自动量宽更省心
            _lblCost.MaximumSize = new Size(width, 0);
        }

        /// <summary>多行说明标签按换行宽度重新量高度：AutoSize 只量单行，长句会被裁掉（侧栏越窄越明显）。</summary>
        private void FitWrapped(AntdUI.Label label, int width)
        {
            label.MaximumSize = new Size(width, 0);
            label.Width = width;
            int height = TextRenderer.MeasureText(
                label.Text,
                label.Font,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak).Height;
            label.Height = Math.Max(Dip(18), height + Dip(2));
        }

        private bool _statusBusy;

        private void OnStatusTextChanged(object sender, EventArgs e)
        {
            if (_statusBusy) return;
            string translated = Localization.Translate(_lblStatus.Text);
            if (translated == _lblStatus.Text) return;
            _statusBusy = true;
            try { _lblStatus.Text = translated; } finally { _statusBusy = false; }
        }

        private void OnCatalogChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(OnCatalogChanged));
                return;
            }
            // 目录/插件分组就绪后重填：FillModels 里的 FillProviders 只按当前选中保留，选中项已丢失时
            // （插件自己的分组还没就绪、initialize 时反查不到）会回落「全部提供商」；这里按模型反查归属再选。
            string keep = string.IsNullOrWhiteSpace(_activeModel) ? _model : _activeModel;
            if (!string.IsNullOrWhiteSpace(keep))
            {
                string filled = _picker.Select(keep);
                if (string.IsNullOrWhiteSpace(_activeModel)) _model = filled;
            }
            FillModels();
        }

        private void FillProviders() => _picker.FillProviders();

        private void OnProviderChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling) return;
            FillModels();
            UpdateEvolveButtonEnabled();
        }

        private void FillModels()
        {
            if (IsDisposed) return;
            _picker.FillProviders();
            string filled = _picker.FillModels(_model);
            // 运行轮期间的重填（切提供商 / 插件就绪）不改用户所选：此时显示与采用都以运行轮为准
            if (string.IsNullOrWhiteSpace(_activeModel)) _model = filled;
            FillImages();

            // 后台还在起服务/拉目录时补几拍重填，用户不用自己再点一次；就绪后按模型反查提供商（同 OnCatalogChanged），
            // 不能只 FillModels——FillProviders 保不住还没进下拉的选中项
            PluginRefill.WhenReady(this, OnCatalogChanged);
        }

        /// <summary>生图模型下拉按「只看免费」重填；程序性恢复参数时模型侧走 Select，生图侧单独调这里。</summary>
        private void FillImages()
        {
            if (IsDisposed) return;
            _fillingImages = true;
            try
            {
                var images = ModelChoices.Images(_settings(), _picker.OnlyFree, Workspace);
                _btnImage.Visible = images.Count > 0;
            }
            finally
            {
                _fillingImages = false;
            }
        }

        private void UpdateContext(int? tokens)
        {
            _ctxTokens = tokens;
            int limit = DetailContextLimit();
            float ratio = tokens.HasValue
                ? Math.Clamp(tokens.Value / (float)limit, 0F, 1F)
                : 0F;
            _ctx.Value = ratio;
            _ctx.Text = tokens.HasValue ? $"{ratio * 100F:0}%" : "—";
            _lblDCtx.Text = Localization.T("Context") + ": "
                + (tokens.HasValue ? tokens.Value.ToString("N0") : "—")
                + "/" + (limit > 0 ? limit.ToString("N0") : "—");
            _fillingContext = true;
            try
            {
                // 下拉显示「用户选的档位」，不是生效窗口（学法见 ShowContext）；
                // _ctxOverride 是刚点下的值，设置还没落盘时也先如实显示。
                DetailRows.ShowContext(_selDCtx, _ctxOverride > 0
                    ? _ctxOverride
                    : ModelChoices.OverriddenLimit(DetailModel, _settings()));
            }
            finally { _fillingContext = false; }
            ApplyDetail();
        }

        private bool _fillingContext;

        /// <summary>用户刚改的上下文上限（>0 时优先显示）；开轮/收尾快照刷新时清掉交还真实值。</summary>
        private int _ctxOverride;

        /// <summary>详情页工作区行的 tooltip 缓存：只在路径变了才重设，免得高频 ApplyDetail 把 tooltip 顶掉。</summary>
        private string _detailWorkspace = "";

        /// <summary>详情页的上下文下拉：写进设置里的逐模型覆盖，0 = 自动（目录 / 内置表）。
        /// 保存后推给 A 重算会话上限：只写设置的话 A 侧 session.ContextLimit 不变，
        /// 快照回来又把下拉刷回旧档（与 Loop 侧同一修复）。</summary>
        private void OnContextLimitChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_fillingContext || string.IsNullOrWhiteSpace(_model)) return;
            int value = DetailRows.SelectedContext(_selDCtx);
            Persist(s =>
            {
                string key = s.PropsKey(_model, s.ProviderFor(_model)?.Name);
                var props = s.PropsFor(key);
                if (value <= 0)
                {
                    if (props != null) props.ContextLimit = 0;
                    return;
                }
                if (props == null) s.ModelProps[key] = props = new ModelProps();
                props.ContextLimit = value;
            });
            // 让 A 侧立即按新覆盖重算会话上限（/model 会走 ModelCatalog.ContextLimit）
            _ctxOverride = value;
            if (!string.IsNullOrWhiteSpace(Session.Id))
                _ = PushContextLimitAsync(value);
            UpdateContext(_ctxTokens);
        }

        /// <summary>把上下文覆盖推给 A：/model 端点重算会话 ContextLimit 并触发 Changed。
        /// 只 ApplySnapshot 让快照统一更新显示：运行中 ActiveContextLimit（当前轮窗口）不变、如实显示旧值；
        /// 空闲时 ActiveContextLimit=0，DetailContextLimit 回退到按新设置算出的值。</summary>
        private async Task PushContextLimitAsync(int value)
        {
            try
            {
                var snapshot = await Client.SetModelAsync(Session.Id, _model, _effort, CancellationToken.None);
                if (snapshot != null)
                    ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("推送上下文上限失败：" + ex.Message);
            }
        }

        /// <summary>执行失败的轮次用这个前缀记在正文里；这类正文不是模型回复，不能再当上下文回灌。</summary>
        private const string FailurePrefix = "执行失败：";

        private async void SendTask(string tag, string text, List<string> attachments = null, bool fromComposer = false)
        {
            // 这一批是不是宿主消息（PostNotice / 队列里整批 Auto）：先取走并复位——
            // 下面若因运行中早退，标记也不能漏给下一条用户消息
            bool notice = _noticeBatch;
            string noticeKind = _noticeKind;
            _noticeBatch = false;
            _noticeKind = null;
            if (_running) return;

            // 宿主消息与用户消息完全分开：宿主消息不带附件（与 A 侧同一口径）
            bool directiveSent = false;
            if (notice)
            {
                attachments = null;
                fromComposer = false;
                if (string.IsNullOrWhiteSpace(text)) return;
            }
            else
            {
                // TCF：面板开着且目标变了时，用户消息带上启用提示（设计 §2.1）。
                // 只拼用户消息——宿主提示（notice）不拼，否则派单/继续这类系统消息也会被改写。
                text = WithTargetDirective(text, out directiveSent);
                // 用户主动发送（含队列续发/继续）：恢复自动跟随，收尾的 ScrollToAnswerStart 曾把它置 false，
                // 否则上一轮长回答停在开头、新消息来了页面不动（用户反馈）。
                // 宿主自动消息（notice）不抢：系统消息不该把用户手动翻阅的位置拽回底部。
                _chat.ScrollToEnd();
            }
            var settings = _settings();
            if (string.IsNullOrWhiteSpace(text) && (attachments == null || attachments.Count == 0)) return;

            string workspace = Session.Workspace.Trim();
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            string model = _model?.Trim() ?? "";
            var (baseUrl, _) = settings.EndpointFor(model);
            baseUrl = baseUrl?.Trim() ?? "";
            // dsh 走 ACP（A 进程拉起），没有 HTTP 接口地址
            if ((baseUrl.Length == 0 && !DshAcpHub.IsAcp(settings, model)) || model.Length == 0)
            {
                Notify(Localization.T("缺少配置"), Localization.T("先在设置里填写接口地址与模型。"), error: true);
                return;
            }

            // 附件在本机直接复制进工作区（只把路径发给 Worker）：不走 base64 与 HTTP 请求体上限，
            // 也不用把整个文件读进内存。失败时输入框与附件都保留，改完再发。
            var saved = Attachments.SaveFiles(workspace, Session.Id, attachments,
                MediaModels.AttachmentLimit(model), out string attachmentError);
            if (saved == null)
            {
                Notify(Localization.T("附件不可用"), attachmentError, error: true);
                return;
            }
            if (fromComposer) _txtInput.Clear();
            // 先落本地再发：回车即出现在聊天区，不必等 GET + Send 两个回包（回包里同一轮由对齐器认领）
            if (!notice) EchoUserTurn(text, _settings().ThinkingExpandedByDefault);

            _cts?.Dispose();
            var cts = new CancellationTokenSource();
            _cts = cts;
            var ct = cts.Token;

            _queue.Paused = false;   // 用户又发了一条：停止留下的暂停到此为止，本轮收尾后队列照常续发
            SetRunning(true);
            SetState(SessionState.Running);
            _lblStatus.Text = Localization.T("Status") + ": " + Localization.T("运行中…");
            SetTrace(workspace, "");

            var client = Client;
            WorkerSessionSnapshot snapshot = null;
            string failure = null;
            try
            {
                var remote = await client.GetAsync(Session.Id, ct)
                             ?? await client.CreateAsync(Session.Id, workspace, model, _effort, ct);
                if (remote == null) throw new InvalidOperationException("Worker 未就绪（" + client.Endpoint + "）");
                if (!string.Equals(remote.Model, model, StringComparison.Ordinal)
                    || !string.Equals(remote.Effort, _effort, StringComparison.Ordinal))
                    await client.SetModelAsync(Session.Id, model, _effort, ct);

                snapshot = await client.SendAsync(Session.Id, tag, text, ct, imageModel: _imageModel, paths: saved,
                    context: MentionPicker.Context(text, MentionTargets(), MentionTurns(workspace)),
                    noticeKind: notice ? noticeKind ?? "host" : null);
                if (snapshot == null) throw new InvalidOperationException("Worker 上找不到这个会话");
                if (directiveSent) _targetPane.CommitDirective();
                if (attachments is { Count: > 0 })
                {
                    _attachments.Clear();
                    UpdateAttachments();
                }
                ApplySnapshot(snapshot);
                //发出即落盘：进程被杀时最多丢流式中的半条回复，而不是整轮对话
                ChatStore.Save(workspace, Session.Book.Turns, Session.Id, _model, _effort);

                snapshot = await AwaitRunAsync(snapshot, client, ct);
            }
            catch (OperationCanceledException)
            {
                failure = "stopped";
            }
            catch (Exception ex)
            {
                AppLog.Error("任务执行失败", ex);
                failure = ex.Message;
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_cts, cts)) _cts = null;
            }

            await FinishRunAsync(client, workspace, snapshot, failure);
        }

        /// <summary>等这一轮跑完：流式期间把快照并进界面，返回最后一帧。</summary>
        private async Task<WorkerSessionSnapshot> AwaitRunAsync(WorkerSessionSnapshot snapshot, WorkerApiClient client,
            CancellationToken ct)
        {
            while (snapshot.State == WorkerSessionHost.Running)
            {
                await Task.Delay(250, ct);
                // 带版本号轮询：A 回 304 就沿用上一帧（整份轮次正文不序列化、不传输）
                if (snapshot.Revision > 0)
                {
                    var (changed, next) = await client.GetIfChangedAsync(Session.Id, snapshot.Revision, ct);
                    if (!changed) continue;
                    snapshot = next ?? throw new InvalidOperationException("Worker 上找不到这个会话");
                }
                else
                {
                    snapshot = await client.GetAsync(Session.Id, ct);
                    if (snapshot == null) throw new InvalidOperationException("Worker 上找不到这个会话");
                }
                snapshot = AnswerPromptsAsync(client, snapshot, ct);
                ApplySnapshot(snapshot);
            }

            return snapshot;
        }

        /// <summary>
        /// 这一轮已经跑完（不管是谁发起的）：收尾、落盘，然后把队列里的下一条发出去。
        /// </summary>
        private async Task FinishRunAsync(WorkerApiClient client, string workspace, WorkerSessionSnapshot snapshot,
            string failure)
        {
            //停止/失败也取一次最终快照：状态与正文以 Worker 为准
            try
            {
                // 与 Stop 赛跑时这一帧可能还是 running（A 刚收到停止、还没收尾）：把它并进来会把
                // 「运行轮实际用的模型」写回界面、SyncPickerModel 顺手把用户新选的模型拉回旧值，
                // 而此后没有新帧来清（用户反馈：停止后改模型不生效）。所以等它停稳再取，
                // 最多等约 1.2 秒；仍未停稳就不采用这一帧（终态由 A 落盘，下次同步会补上）。
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    var final = await client.GetAsync(Session.Id);
                    if (final == null) break;
                    if (!string.Equals(final.State, WorkerSessionHost.Running, StringComparison.OrdinalIgnoreCase))
                    {
                        snapshot = final;
                        ApplySnapshot(final);
                        break;
                    }
                    await Task.Delay(150);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取会话状态失败：" + ex.Message);
            }

            string outcome = failure == "stopped" ? "stopped"
                : failure != null ? "error"
                : snapshot?.Outcome ?? "error";
            var turn = Session.Book.Turns.Count > 0 ? Session.Book.Turns[^1] : null;
            var remoteTurn = snapshot?.Turns.Count == Session.Book.Turns.Count ? snapshot.Turns[^1] : null;
            // 失败发生在 A 侧时壳侧 failure 为空：实际原因在远端轮次正文里（FailurePrefix 开头），取来当通知文案
            string raw = remoteTurn?.Assistant ?? turn?.AssistantText;
            if (turn != null)
            {
                turn.Streaming = false;
                turn.ToolStatusText = null;
                turn.AssistantText = outcome == "error" && raw.Trim().Length == 0
                    ? FailurePrefix + (failure ?? "执行失败")
                    // 协作提示轮允许没有正文（用户只看思考区）：不补「没有产出正文」占位
                    : turn.Notice && raw.Trim().Length == 0
                        ? turn.AssistantText
                        : ChatText.CleanAnswer(raw, remoteTurn?.FinishReason);
            }

            _lblStatus.Text = Localization.T("Status") + outcome switch
            {
                "error" => ": error",
                "stopped" => ": stopped",
                _ => $": {outcome}"
            };

            if (outcome is "ok" or "budget")
            {
                decimal? cost = snapshot?.Cost;
                int steps = remoteTurn?.Steps ?? Session.Steps;
                _lblCost.Text = Localization.T("Cost") + $": {(cost.HasValue ? cost.Value.ToString("0.0000") : "—")} · {steps} {Localization.T("Steps")}";
                UpdateContext(snapshot?.ContextTokens);
            }

            // 还有后台命令或协作监测在等回调就不弹「任务完成」：那只是本轮收尾，会话还在等回调
            // （2026-12-01 后台命令 / 2026-12-11 协作监测用户反馈：30 秒一次的回调轮不再每轮弹）
            if (outcome == "ok" && (snapshot?.Waiting ?? Session.Waiting) == 0
                && (snapshot?.CollabWaiting ?? Session.CollabWaiting) == 0)
                Notify(Localization.T("任务完成"), string.Format(Localization.T("StepsCostLine"), remoteTurn?.Steps ?? 0, snapshot?.Cost?.ToString("0.0000") ?? "—"));
            else if (outcome == "budget")
                Notify(Localization.T("预算用尽"), Localization.T("本次执行到达步数上限。"), error: true);
            else if (outcome == "error")
            {
                // 优先用轮次正文里的具体原因（A 侧失败时 failure 为空，正文里有「执行失败：…」）
                string detail = failure;
                if (string.IsNullOrWhiteSpace(detail) && turn?.AssistantText is string at && at.StartsWith(ServerNotice.FailedPrefix, StringComparison.Ordinal))
                    detail = at.Substring(ServerNotice.FailedPrefix.Length);
                Notify(Localization.T("执行失败"), detail ?? Localization.T("执行失败"), error: true);
            }

            SetRunning(false);
            Session.Steps = remoteTurn?.Steps ?? Session.Steps;
            Session.Failed = outcome == "error";
            SetState(outcome is "ok" or "budget" ? SessionState.Done : SessionState.Interrupted);
            RefreshChat();
            // 正常收尾：长正文从头读（与 Loop 同一套交互），流式期间已经跟随到底
            if (outcome == "ok" && turn != null) _chat.ScrollToAnswerStart(turn);
            RefreshLedgerInfo();
            ChatStore.Save(workspace, Session.Book.Turns, Session.Id, _model, _effort);
            // A 已负责轮后按 Pending 续发（成功/预算轮）；壳只在收尾后拉一次快照把队列栏对齐到 A，
            // 失败轮不主动触发（A 也不会续发失败轮）。
            if (outcome != "error" && !IsDisposed && IsHandleCreated) BeginInvoke(new Action(DrainQueue));
        }

        /// <summary>
        /// 这一轮不是壳发起的（免费额度自愈发的「继续」、网页、Puppet…）：跟着它跑到底。
        /// 否则 _running 一直是假的，用户这时输入会被直接塞进 Worker 的队列，队列栏看不到。
        /// </summary>
        private async Task TrackExternalAsync(WorkerSessionSnapshot snapshot)
        {
            var client = Client;
            string workspace = Session.Workspace.Trim();
            _cts?.Dispose();
            var cts = new CancellationTokenSource();
            _cts = cts;
            string failure = null;
            try
            {
                snapshot = await AwaitRunAsync(snapshot, client, cts.Token);
            }
            catch (OperationCanceledException)
            {
                failure = "stopped";
            }
            catch (Exception ex)
            {
                // 轮询断了不算这一轮失败：下一拍 SyncFromWorker 发现还在跑会重新接上。
                // 这里必须收手：继续走 FinishRunAsync 会拿上一帧 running 快照误判成「任务完成」或
                // 「执行失败：Worker 上找不到这个会话」弹通知，而它结尾的 SetRunning(false) 又让
                // 下一拍重新跟随，于是每 3 秒弹一次，直到会话真正结束（2026-12-09 用户反馈）。
                AppLog.Warn("跟随外部轮次失败：" + ex.Message);
                SetRunning(false);
                return;
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_cts, cts)) _cts = null;
            }

            await FinishRunAsync(client, workspace, snapshot, failure);
        }

        /// <summary>把 A 的快照映射到本地对话：新轮次建 turn，已有的更新正文/工具行/思考区。</summary>
        /// <summary>Bot 自愈观察钩子（§5.2）：MainForm 在 Bot 模式下转发给看门狗。</summary>
        internal Action<string, int, bool, bool> SessionObserved { get; set; }

        /// <summary>本会话是不是 Bot 会话（<c>mode=bot</c>）：命令集与提示词按它裁（§3.2）。</summary>
        internal bool IsBotSession => Session != null
            && OpenLoop.Service.Sessions.SessionModes.IsBot(Session.Mode);

        /// <summary>Bot 形态禁用的命令：都会派生别的会话或拉起 Loop，或会改动本 Bot 的宿主工作区（§3.2）。</summary>
        private static readonly HashSet<string> BotForbiddenCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "/btw", "/complain", "/fork", "/new", "/report",
            "/init", "/bot-init"
        };

        private static bool IsBotForbiddenCommand(string text)
        {
            string head = (text ?? "").Trim().Split(' ', '\t', '\n')[0];
            return BotForbiddenCommands.Contains(head);
        }

        /// <summary>本会话可见的命令表：Bot 形态去掉派生类命令（候选浮层也用它），并入 /tcf bot 历史入口。</summary>
        internal (string Command, string Description)[] AvailableCommands
        {
            get
            {
                if (!IsBotSession) return Commands;
                return Commands
                    .Where(c => !BotForbiddenCommands.Contains(c.Command))
                    .Append(("/tcf bot", Localization.T("看本工作区的 Bot 历史（只读）")))
                    .ToArray();
            }
        }

        private void ApplySnapshot(WorkerSessionSnapshot snapshot)
        {
            if (snapshot == null) return;
            // Bot 自愈（§5.2）：Bot 壳挂上后由这里观察状态，判停滞/发呆/连续失败。
            // 放在 revision 去重之前：即使版本没变，看门狗的停滞计时也要按真实时间推进。
            SessionObserved?.Invoke(snapshot.State,
                snapshot.Turns?.LastOrDefault()?.Steps ?? 0,
                !string.IsNullOrWhiteSpace(snapshot.Turns?.LastOrDefault()?.Assistant),
                string.Equals(snapshot.Outcome, "error", StringComparison.OrdinalIgnoreCase));

            // 版本没动 = 与上次完全一样：整条映射都可以省掉（流式期间每 250ms 来一次）。
            // 必须用 <= 而非 ==：pending 操作（删除/切立即）的回包与 250ms 轮询快照会乱序到达，
            // 若一个更旧的快照（revision 更小）后到，用 == 挡不住，它会用操作前的 Pending
            // 覆盖本机已更新的状态 → 删掉的又恢复、还因 Restore 按位置复用叠加成两条、
            // 切蓝的立即项回弹成灰色（2026-12-09 用户反馈）。与 LoopView 的 <= 同一口径。
            if (snapshot.Revision > 0)
            {
                if (snapshot.Revision <= _snapshotRevision) return;
                _snapshotRevision = snapshot.Revision;
            }

            // 后台运行帧：只留最新一帧，不映射 turns。切回前台时 SetActive(true) → ApplyDeferredSnapshot 补一次。
            // 终态帧（非 running）照常映射——收尾逻辑要读本地正文，且终态只来一次，延迟它没有收益。
            if (string.Equals(snapshot.State, WorkerSessionHost.Running, StringComparison.OrdinalIgnoreCase)
                && _chat.SuspendRendering)
            {
                _deferredSnapshot = snapshot;
                _snapshotDirty = true;
                return;
            }
            _deferredSnapshot = null;
            _snapshotDirty = false;
            ApplySnapshotCore(snapshot);
        }

        /// <summary>切回前台：把后台攒下的最新一帧补映射，随后照常跟随流式更新。</summary>
        private void ApplyDeferredSnapshot()
        {
            if (!_snapshotDirty || _deferredSnapshot == null) return;
            var snapshot = _deferredSnapshot;
            _deferredSnapshot = null;
            _snapshotDirty = false;
            ApplySnapshotCore(snapshot);
        }

        private void ApplySnapshotCore(WorkerSessionSnapshot snapshot)
        {
            // A 收尾后自动起标题并写回索引（Web/Puppet 建的会话没有壳）：本地还没有标题、
            // 或只有建会话时的占位标题（「转交 09:05」「分叉 11:20」）时跟上；
            // 已有的真标题（用户改的或手动总结的）不动，免得 A 内存里的旧值把人改的标题顶回去
            string indexTitle = snapshot.Title ?? "";
            if (!Session.ManualTitle && indexTitle.Length > 0
                && OpenLoop.Service.Worker.SessionTitles.NeedsTitle(Session.CustomTitle)
                && !string.Equals(indexTitle, Session.CustomTitle, StringComparison.Ordinal))
            {
                Session.CustomTitle = indexTitle;
                _lblTitle.Text = Session.Title;
                TitleChanged?.Invoke(Session);
            }

            // 本地限流拦下了请求：每发生一次弹一次通知（用户据此决定要不要关掉限流）。
            // 第一帧只对齐序号：重开一个早先被限流过的会话不该立刻弹通知。
            if (!_throttlePrimed)
            {
                _throttlePrimed = true;
                _throttleSeq = snapshot.ThrottleSeq;
            }
            else if (snapshot.ThrottleSeq > _throttleSeq)
            {
                _throttleSeq = snapshot.ThrottleSeq;
                NotifyThrottled(snapshot.ThrottleModel, snapshot.ThrottlePerMinute, snapshot.ThrottleWaitedMs);
            }

            // 安全审查结论（中低等级只告知）：机制同限流——首帧只对齐序号，之后序号变大就弹一次
            if (!_securityPrimed)
            {
                _securityPrimed = true;
                _securitySeq = snapshot.SecurityNoticeSeq;
            }
            else if (snapshot.SecurityNoticeSeq > _securitySeq)
            {
                _securitySeq = snapshot.SecurityNoticeSeq;
                NotifySecurity(snapshot.SecurityNotice);
            }

            // 只在真的卡在限流等待里才换标签：等待一结束（请求已经发出）就回「工作中…」，
            // 下次再被打满才又变「限流中…」。跳过限流只是提前放行，不该让标签一直挂着。
            bool throttleActive = snapshot.ThrottleWaiting;
            _throttleActive = throttleActive;
            _chat.SetThinkingThrottle(throttleActive,
                throttleActive
                    ? ThrottleStatus.Hint(snapshot.ThrottleWaiting, snapshot.ThrottlePerMinute,
                        snapshot.ThrottleRemaining, snapshot.ThrottleSkipSeconds)
                    : null);

            // 步数超阈值才给「让他收尾」入口：宿主按步数判定，用户不必自己盯着步数。
            // 用「当前这一轮」的步数，不用会话级 Steps（那是最近完成轮的最大值，新一轮一开始就会误报超阈值）。
            int hintSteps = StepsHintThreshold(Session.Workspace);
            // 与折叠头的「第 N 步」同口径：模型请求数（turn.Steps 是工具调用数，并行批次会差好几倍）
            var progressTurn = snapshot.Turns.LastOrDefault();
            int turnSteps = progressTurn == null ? 0
                : progressTurn.ModelSteps > 0 ? progressTurn.ModelSteps : progressTurn.Steps;
            _chat.SetThinkingAction(hintSteps > 0 && turnSteps >= hintSteps);
            // 「工作中…」指示行带进度：步数与本轮耗时（用户据此判断是不是在空转）
            _thinkingProgress = snapshot.State == "running"
                ? ThinkingProgressText(turnSteps, snapshot.RoundSeconds) : "";
            _chat.SetThinkingProgress(_thinkingProgress);

            bool structure = false;
            // 宿主把轮次释放到磁盘了（limit.session_idle）：快照的 Turns 是空表，不代表历史没了。
            // 保持本地镜像原样不为空表做修剪/重映射；只刷新详情页的模型与上下文（F-37d32f82）。
            if (snapshot.HistoryReleased)
            {
                bool releasedRunning = string.Equals(snapshot.State, WorkerSessionHost.Running,
                    StringComparison.OrdinalIgnoreCase);
                string releasedModel = releasedRunning ? snapshot.ActiveModel ?? "" : "";
                string releasedEffort = releasedRunning ? snapshot.ActiveEffort ?? "" : "";
                int releasedLimit = releasedModel.Length > 0 ? snapshot.ActiveContextLimit : 0;
                if (!string.Equals(releasedModel, _activeModel, StringComparison.Ordinal)
                    || !string.Equals(releasedEffort, _activeEffort, StringComparison.Ordinal)
                    || releasedLimit != _activeContextLimit
                    || snapshot.ContextTokens != _ctxTokens)
                {
                    _activeModel = releasedModel;
                    _activeEffort = releasedEffort;
                    _activeContextLimit = releasedLimit;
                    _ctxOverride = 0;
                    UpdateContext(snapshot.ContextTokens);
                }
                return;
            }
            // 宿主消息（压缩进度等）没有用户消息：A 从对话文件重开会话时会把它们读成空 user 的轮次，
            // 两侧都按「不是一轮对话」跳过，别让远端轮次与本地轮次错位（撤回后补回/重复）
            var turns = snapshot.Turns
                .Where(t => !string.IsNullOrEmpty(t.User)).ToList();
            // 本地与快照同一口径：SuppressUi 轮（安全回顾/回调）映射成 User=null 但 Notice=true，
            // 快照里它 User 非空会被 turns 计入；local 若不把 Notice 轮算进去，每帧快照都会
            // 把紧跟其后的那条用户轮当「未追加」重复补一条（安全回顾轮后输入显示两次）。
            var local = Session.Book.Turns.Where(t => t.User != null || t.Notice).ToList();
            // 按「用户正文锚点」对齐（RemoteTurnAligner，与 Loop 视图同一份实现）：此前按条数位置对齐，
            // 本地镜像与 A 差一轮就整体错位——新轮内容写进上一轮气泡（用户消息消失）、旧轮被覆盖，
            // 随后整表落盘把 A 的历史截短（F-2cccc087 同类的 Worker 侧遗漏）。
            var (matched, stale) = RemoteTurnAligner.Plan(local, turns.Select(t => t.User).ToList());
            if (stale.Count > 0)
            {
                foreach (var turn in stale)
                {
                    _rawAnswers.Remove(turn);
                    _attachedTranscripts.Remove(turn);
                    _turnCheckpoints.Remove(turn);
                }
                Session.Book.RemoveTurns(stale);
                structure = true;
            }
            for (int ri = 0; ri < turns.Count; ri++)
            {
                if (matched[ri] != null) { matched[ri].RemoteIndex = ri; continue; }
                var remote = turns[ri];
                var added = new ChatTurn
                {
                    // 回调轮（SuppressUi）：用户行不显示（回调全文已回挂发起轮 Notes），
                    // 模型对回调的回应（正文/工具步骤）照常显示
                    User = string.IsNullOrEmpty(remote.User) || remote.SuppressUi
                        ? null : new ChatMessage("user", remote.User),
                    Assistant = new ChatMessage("assistant", remote.Assistant ?? ""),
                    Streaming = remote.Streaming,
                    // 协作提示：界面折成一行、淡黄底（与用户敲的区分）
                    Notice = remote.Notice,
                    NoticeKind = remote.NoticeKind ?? "",
                    EvalEligible = remote.EvalEligible,
                    EvalTurnIndex = remote.EvalTurnIndex,
                    Notes = (remote.Notes ?? []).Select(n => new ChatNote { Text = n.Text, Kind = n.Kind, Step = n.Step }).ToList(),
                    ThinkingExpanded = _settings().ThinkingExpandedByDefault,
                    RemoteIndex = ri
                };
                // 宿主拼在用户消息前面的说明块（技能展开 / TCF 启用提示）：界面上单独按宿主消息显示
                if (added.User != null)
                    added.HostPrefix = OpenLoop.Core.Agent.HostPrompt.Split(added.UserText).Host;
                // 位置 = 远端前 ri 轮里最后一个仍在 Book 的已匹配轮之后（跳过高位修剪掉的 stale 轮）
                int pos = 0;
                for (int k = 0; k < ri; k++)
                {
                    int idx = Session.Book.IndexOf(matched[k]);
                    if (idx >= 0) pos = idx + 1;
                }
                Session.Book.InsertTurn(pos, added);
                matched[ri] = added;
                if (!string.IsNullOrEmpty(remote.Checkpoint)) _turnCheckpoints[added] = remote.Checkpoint;
                structure = true;
            }

            for (int i = 0; i < turns.Count; i++)
            {
                var remote = turns[i];
                var turn = matched[i];
                turn.ReasoningText = remote.Reasoning ?? "";
                turn.ToolCallLines = remote.ToolLines ?? "";
                turn.ToolDetails.Clear();
                if (remote.ToolDetails is { Count: > 0 } remoteDetails) turn.ToolDetails.AddRange(remoteDetails);
                turn.ToolTraceText = remote.ToolLines ?? "";
                turn.TimelineText = remote.Timeline ?? "";
                turn.Phases.Clear();
                foreach (var phase in remote.Phases ?? [])
                    turn.Phases.Add((phase?.Step ?? 0, phase?.StepSpan ?? 0,
                        phase?.Thinking ?? "", LlmTextSanitizer.StripSafetyLines(phase?.Answer ?? "")));
                turn.ToolStepCount = remote.Steps;
                turn.ModelSteps = remote.ModelSteps;
                turn.ToolTotalMs = remote.Ms;
                turn.Streaming = remote.Streaming;
                turn.EvalEligible = remote.EvalEligible;
                turn.EvalTurnIndex = remote.EvalTurnIndex;
                // 轮内宿主消息（后台回调）：多了一条就要重建聊天区，否则回调只留在工具行里
                if (turn.Notes.Count != (remote.Notes?.Count ?? 0))
                {
                    turn.Notes = (remote.Notes ?? []).Select(n => new ChatNote { Text = n.Text, Kind = n.Kind, Step = n.Step }).ToList();
                    structure = true;
                }
                // 正文区图片行（picture_row）：条数/布局变了才重建，流式帧不白重排
                var imageRows = ChatStore.ImageRowsOf(remote.ImageRows);
                if (!ChatStore.SameImageRows(turn.ImageRows, imageRows))
                {
                    turn.ImageRows = imageRows;
                    structure = true;
                }
                // 等审批之类的即时状态：Worker 没有就清空，别让旧提示粘住
                turn.ToolStatusText = string.IsNullOrEmpty(remote.Status) ? null : remote.Status;
                if (!string.IsNullOrEmpty(remote.Checkpoint))
                    _turnCheckpoints[turn] = remote.Checkpoint;
                // 正文没变就别再清洗：StripSafetyLines 是整段复制 + 逐行正则，历史越长越贵
                string raw = remote.Assistant ?? "";
                bool changed = !_rawAnswers.TryGetValue(turn, out string lastRaw)
                               || !string.Equals(lastRaw, raw, StringComparison.Ordinal);
                if (changed)
                {
                    _rawAnswers[turn] = raw;
                    turn.AssistantText = LlmTextSanitizer.StripSafetyLines(raw);
                }
                // transcript 收尾时再挂一次（流式中途只跟着正文变化走），避免每拍把所有历史重挂一遍
                if (remote.Transcript is { Count: > 0 }
                    && (changed || (!remote.Streaming && _attachedTranscripts.Add(turn))))
                    ChatStore.AttachTranscript(turn, remote.Transcript);
            }

            if (structure) RefreshChat();
            OfferEvalPopupIfNeeded();
            var last = Session.Book.Turns.LastOrDefault();
            if (last != null) _chat.UpdateStreamingMessage(last, last.AssistantText, force: structure);
            // 详情页的模型/强度/上下文以「正在跑的那一轮实际用的」为准：中途改下拉只影响下一轮。
            // 非运行帧一律当「没有在跑的那一轮」：停止/失败收尾那一帧常与 Stop 赛跑、仍带着 running
            // 的 ActiveModel，留着它会压住用户新选的模型（详情页显示旧模型，SyncPickerModel 还会把
            // _model 拉回旧值），而此后没人再来清（用户反馈：停止后改模型不生效）。
            bool stillRunning = string.Equals(snapshot.State, WorkerSessionHost.Running,
                StringComparison.OrdinalIgnoreCase);
            string activeModel = stillRunning ? snapshot.ActiveModel ?? "" : "";
            string activeEffort = stillRunning ? snapshot.ActiveEffort ?? "" : "";
            int activeLimit = activeModel.Length > 0 ? snapshot.ActiveContextLimit : 0;
            // 轮次切换（开轮/收尾）才刷下拉；上下文数字每拍都在动，不能拿它当刷新条件
            bool switched = !string.Equals(activeModel, _activeModel, StringComparison.Ordinal)
                || !string.Equals(activeEffort, _activeEffort, StringComparison.Ordinal);
            if (switched
                || activeLimit != _activeContextLimit
                || snapshot.ContextTokens != _ctxTokens)
            {
                _activeModel = activeModel;
                _activeEffort = activeEffort;
                _activeContextLimit = activeLimit;
                // 快照刷新（开轮/收尾）：用户手改的覆盖已交给 A，显示交还「当前轮实际窗口 / 设置算出的值」
                _ctxOverride = 0;
                UpdateContext(snapshot.ContextTokens);
            }
            // 轮内不刷：用户中途选的模型留给下一轮，别被每拍的「拉回运行轮」吃掉。
            // 只有「真有一轮在跑」时才把下拉对齐到运行轮的模型：停止/中断之后还会来几帧仍报
            // running 的旧快照（与 /stop 赛跑），那时再对齐等于把用户刚选的模型改回旧值——
            // 停止后切不了模型即此（2026-12-02 用户反馈）。
            if (switched && activeModel.Length > 0) SyncPickerModel();
            if (!string.IsNullOrEmpty(snapshot.TraceDirectory)) SetTrace(snapshot.Workspace, snapshot.TraceDirectory);
            if (snapshot.ActivationVersion > 0)
                _lblDef.Text = $"def: v{snapshot.ActivationVersion} · {snapshot.FeatureCount} {Localization.T("Features")} · {snapshot.RuleCount} {Localization.T("Rules")}";

            // 方案 B：A 的 Pending 是排队项的唯一真相源；把整份 Pending 静默镜像到本机 _queue
            // （与 LoopView.Remote 共用 PendingOps.Restore），供队列栏 / 平铺视图渲染。
            // 抑制 Changed，避免 250ms 一拍把 PendingStore 写爆。
            string editingText = _editing?.Text;
            _mirrorFromSnapshot = true;
            try
            {
                var editing = PendingOps.Restore(_queue, _pending,
                    snapshot.Pending, snapshot.PendingImmediate, snapshot.PendingTag,
                    snapshot.PendingAuto, snapshot.PendingNotice, editingText);
                if (editingText != null)
                {
                    if (editing != null) _editing = editing;
                    else { _editing = null; UpdateSendButton(); }
                }
            }
            finally
            {
                _mirrorFromSnapshot = false;
            }
        }

        /// <summary>
        /// 这一轮不是壳发起的（会话是直接走 A 的 API / 网页 / 自愈的「继续」/ 别的 agent 跑的）：
        /// 把 A 的快照并进界面；还在跑就跟着跑，界面才算真的「运行中」，用户此时输入才会进队列栏。
        /// </summary>
        internal void SyncFromWorker(WorkerSessionSnapshot snapshot)
        {
            if (snapshot == null || _running || Session == null || IsDisposed || !IsHandleCreated) return;

            if (snapshot.State == WorkerSessionHost.Running)
            {
                ApplySnapshot(snapshot);
                _lblStatus.Text = Localization.T("Status") + ": " + Localization.T("运行中…");
                SetState(SessionState.Running);
                SetRunning(true);
                _ = TrackExternalAsync(snapshot);
                return;
            }

            ApplySnapshot(snapshot);
            Session.Steps = snapshot.Turns?.LastOrDefault()?.Steps ?? Session.Steps;
            Session.Failed = snapshot.State == WorkerSessionHost.Interrupted && snapshot.Outcome == "error";
            UpdateContext(snapshot.ContextTokens);
            _lblStatus.Text = Localization.T("Status")
                              + (string.IsNullOrEmpty(snapshot.Outcome) ? "" : ": " + snapshot.Outcome);
            if (snapshot.Cost.HasValue)
                _lblCost.Text = Localization.T("Cost") + $": {snapshot.Cost.Value:0.0000} · {Session.Steps} {Localization.T("Steps")}";
        }

        /// <summary>回答 A 挂起的审批/确认；同一个 prompt 只答一次。</summary>
        /// <summary>把快照里的待答审批挂出去：绝不 await（模态/等待会卡住整条轮询链），
        /// 拿不到答案时 Worker 侧 60 秒超时按拒绝收尾。</summary>
        private WorkerSessionSnapshot AnswerPromptsAsync(WorkerApiClient client,
            WorkerSessionSnapshot snapshot, CancellationToken ct)
        {
            foreach (var prompt in snapshot.Prompts ?? [])
            {
                if (prompt?.Id == null || !_answeredPrompts.Add(prompt.Id)) continue;
                _ = AnswerPromptAsync(client, prompt, ct);
            }
            return snapshot;
        }

        private async Task AnswerPromptAsync(WorkerApiClient client, WorkerPromptView prompt, CancellationToken ct)
        {
            try
            {
                if (prompt.Kind == "continue")
                {
                    int answer = AskOnUi(prompt.Text) ? 1 : 0;
                    await client.ApproveAsync(Session.Id, prompt.Id, answer, ct);
                    return;
                }

                // 安全审查高风险确认：问的是「是否立即处理」，答 1 = 处理、0 = 暂不处理；
                // 不是工具审批，别走 Approve 那套（会带「总是允许」与风险分类文案）
                if (string.Equals(prompt.Category, OpenLoop.Core.Safety.SecurityReview.PromptCategory,
                        StringComparison.OrdinalIgnoreCase))
                {
                    int answer = ApprovalGate.ConfirmSecurity(this, Session.Title, prompt.Text, ActivatePage) ? 1 : 0;
                    await client.ApproveAsync(Session.Id, prompt.Id, answer, ct);
                    return;
                }

                var kind = prompt.Category == "outside" ? ApprovalKind.OutsideWorkspace : ApprovalKind.SensitiveAction;
                var decision = new TaskCompletionSource<ApprovalDecision>();
                // 多个会话并发跑时弹框必须能看出是谁在问（2026-11-26 用户反馈）
                ApprovalGate.AskNonBlocking(this, _settings,
                    new ApprovalRequest(kind, prompt.Tool, prompt.Detail, prompt.Reason, Session.Title),
                    d => decision.TrySetResult(d), Session.Workspace);
                await client.ApproveAsync(Session.Id, prompt.Id, (int)await decision.Task, ct);
            }
            catch (Exception ex)
            {
                AppLog.Warn("审批回填失败：" + ex.Message);
            }
        }

        protected override void Notify(string title, string text, bool error = false)
        {
            var form = FindForm();
            if (form == null) return;
            // 会话相关通知留久一点（默认 6 秒），点「打开会话」跳到本会话并随手关掉通知
            AppNotify.Show(form, title, text, error, ActivatePage,
                error ? AntdUI.TType.Error : AntdUI.TType.Success, Session.Title);
        }

        /// <summary>本地限流拦下了请求：弹通知告诉用户限流正在生效（可决定要不要关掉）。</summary>
        private void NotifyThrottled(string model, int perMinute, int waitedMs)
        {
            var form = FindForm();
            if (form == null) return;
            AppNotify.Throttled(form, Session.Title, model, perMinute, waitedMs);
        }

        /// <summary>安全审查结论（中低等级只告知）：弹通知并留档，处置在记忆账本「安全审查」栏。</summary>
        private void NotifySecurity(string text)
        {
            var form = FindForm();
            if (form == null) return;
            AppNotify.Security(form, Session.Title, text);
        }

        private int _ledgerVersion;

        private void RefreshLedgerInfo()
        {
            string workspace = Session.Workspace.Trim();
            int version = ++_ledgerVersion;
            string features = Localization.T("Features");
            string rules = Localization.T("Rules");
            string tasksLabel = Localization.T("Tasks");
            string tasksUnit = Localization.T("TasksUnit");
            if (!Directory.Exists(workspace))
            {
                ApplyLedger("def: —", tasksLabel + ": —", null, 0, 0, version);
                return;
            }

            // 这几个是磁盘读（账本、候选、报告各一次）：别放在界面线程上，一轮结束会连刷几次
            _ = Task.Run(() =>
            {
                string def, tasks, tip = null;
                int drafts = 0, reports = 0;
                try
                {
                    var ledger = Ledger.Open(workspace);
                    var current = ledger.Current;
                    if (current == null)
                    {
                        def = Localization.T("LedgerDefEmpty");
                    }
                    else
                    {
                        var known = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                        int ruleCount = current.Features.Count(r => r?.Id != null
                            && (known.TryGetValue(r.Id, out var f)
                                ? f.Kind == "rule"
                                : r.Id.StartsWith("rule.", StringComparison.Ordinal)));
                        def = $"def: v{current.Version} · {current.Features.Count} {features} · {ruleCount} {rules}  ›";
                    }
                    var candidates = CandidateStore.List(workspace);
                    tasks = tasksLabel + $": {candidates.Count} {tasksUnit}  ›";
                    tip = Localization.T("LedgerTasksTip") + "\n" + CandidateStore.Root(workspace);
                    drafts = candidates.Count(c => c.Status is CandidateStore.StatusDraft or CandidateStore.StatusEvaluated);
                    reports = EvalReportStore.List(workspace).Count;
                }
                catch (Exception ex)
                {
                    def = Localization.T("LedgerDefReadFailed") + ex.Message;
                    tasks = tasksLabel + ": —";
                }
                ApplyLedger(def, tasks, tip, drafts, reports, version);
            });
        }

        /// <summary>后台刷新回填用的 UI 上下文（窗口句柄可能还没建，BeginInvoke 会抛）。</summary>
        private readonly SynchronizationContext _ui = SynchronizationContext.Current;

        private void ApplyLedger(string def, string tasks, string tip, int drafts, int reports, int version)
        {
            if (IsDisposed) return;
            if (_ui != null && SynchronizationContext.Current != _ui)
            {
                _ui.Post(_ => ApplyLedger(def, tasks, tip, drafts, reports, version), null);
                return;
            }
            if (version != _ledgerVersion) return;   // 期间又刷新过：丢掉这份过期结果
            _lblDef.Text = def;
            _lblTasks.Text = tasks;
            RefreshHarnessMode();   // 模式与候选包状态跟账本一起刷新（演进采纳后候选包就空了）
            if (tip != null) _tips.SetToolTip(_lblTasks, tip);
            _btnDrafts.Text = Localization.T("TaskDrafts") + (drafts > 0 ? " " + drafts : "");
            _btnReport.Text = Localization.T("EvalReports") + (reports > 0 ? " " + reports : "");
        }

        internal void SetTraceDebug(string path) => SetTrace(Session.Workspace, path);

        private void SetTrace(string workspace, string path)
        {
            _tracePath = path ?? "";
            _lblTrace.Text = "trace: " + RelativeToWorkspace(workspace, _tracePath);
            _tips.SetToolTip(_lblTrace, _tracePath);
            FitLoopLabels();
        }

        /// <summary>点左下角路径标签：用资源管理器打开当前会话的工作区。</summary>
        private void OnOpenWorkspace(object sender, EventArgs e)
        {
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + workspace + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppLog.Warn("打开工作区失败：" + ex.Message);
            }
        }

        /// <summary>详情页「清理临时产物」：盘点本会话工作区 .openloop\tmp，打开非模态清理窗。</summary>
        private void OnCleanTempArtifacts(object sender, EventArgs e)
        {
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }
            TempCleanupForm.ShowFor(FindForm(), workspace);
        }

        private void OnOpenTrace(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_tracePath) || !Directory.Exists(_tracePath)) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = _tracePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppLog.Warn("打开 trace 目录失败：" + ex.Message);
            }
        }

        private void OnShowTasks(object sender, EventArgs e)
        {
            string workspace = Session.Workspace.Trim();
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            try
            {
                var ledger = Ledger.Open(workspace);
                var cases = EvalCaseStore.List(workspace);
                var sb = new StringBuilder();
                sb.AppendLine(Localization.T("EvalTasksDir") + Path.Combine(ledger.EvalDir, "cases"));
                sb.AppendLine(string.Format(Localization.T("EvalTaskCount"), cases.Count));
                foreach (var item in cases)
                {
                    sb.AppendLine();
                    sb.AppendLine($"{item.Id} · v{item.ActivationAtSource} · runs {item.Runs.Count}");
                    if (!string.IsNullOrWhiteSpace(item.Prompt)) sb.AppendLine(Localization.T("EvalTaskPrompt") + item.Prompt);
                }

                ShowText(Localization.T("EvalTasksTitle"), sb.ToString());
            }
            catch (Exception ex)
            {
                AppLog.Error("读取考核题失败", ex);
                Notify(Localization.T("读取失败"), ex.Message, error: true);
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
                Text = text,
            };
            //AntdUI Modal 会对其内容控件再乘一次 DPI（实测 250% 下 ×2.5），
            //所以这里按 96-DPI 单位给尺寸，封顶值也换算到同一单位，最终物理尺寸才不会超出屏幕。
            var screen = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? Rectangle.Empty;
            float scale = DeviceDpi / 96f;
            int maxW96 = screen.Width > 0 ? (int)(screen.Width * 4 / 5 / scale) : 700;
            int maxH96 = screen.Height > 0 ? (int)(screen.Height * 4 / 5 / scale) : 500;
            box.Width = Math.Min(620, maxW96);
            box.Height = Math.Min(420, maxH96);
            var owner = FindForm();
            if (owner != null) AntdUI.Modal.open(owner, title, (object)box);
        }

        private void OnEditPrompt(object sender, EventArgs e) => OpenTarget(TargetSpec.PromptKind);

        private void OnEditAgents(object sender, EventArgs e) => OpenTarget(TargetSpec.AgentsKind);

        /// <summary>「Harness 配置」：打开本工作区的配置窗体（技能 / 规则 / 限制 / 护栏）。</summary>
        private void OnWorkspaceConfig(object sender, EventArgs e)
        {
            string workspace = Session?.Workspace?.Trim() ?? "";
            WorkspaceHarnessForm.Open(FindForm(), workspace, HarnessObjects.Skill, AskHarnessAssist,
                onClosed: () => RefreshLedgerInfo());
        }

        /// <summary>配置窗体里点了「让Agent辅助我配置」：交给宿主起一个 Loop 会话，按那一页逐项改。</summary>
        internal Action<string> HarnessAssistRequested;

        private void AskHarnessAssist(string page) => HarnessAssistRequested?.Invoke(page);

        private void OnOpenReports(object sender, EventArgs e)
        {
            string workspace = Session.Workspace.Trim();
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            using var form = new EvalReportForm(workspace);
            // issue 双击跳账本：账本挂在报告页名下（报告页是模态的，挂主窗会跟着被禁用）
            form.OpenFinding = _ => LedgerForm.Open(form, workspace, _settings,
                () => _model?.Trim() ?? "", () => _effort ?? "", Notify,
                LedgerForm.TabHarness, onClosed: RefreshLedgerInfo);
            form.ShowDialog(FindForm());
            RefreshLedgerInfo();
        }

        /// <summary>「Harness问题」「问题分诊」「源码问题」：打开账本窗口并直接落到对应页签（findings 分诊与源码处理与评测模式无关）。</summary>
        private void OnEvolve(object sender, EventArgs e) => OpenLedger(LedgerForm.TabHarness);

        private void OnOpenLedgerTab(object sender, EventArgs e)
        {
            if (sender == _btnTriage) OpenLedger(LedgerForm.TabUnknown);
            else if (sender == _btnSourceFindings) OpenLedger(LedgerForm.TabSource);
            else if (sender == _btnVerify) OpenLedger(LedgerForm.TabVerifyManual);
            else OpenLedger(LedgerForm.TabHarness);
        }

        private void OpenLedger(int initialTab)
        {
            string workspace = Session?.Workspace?.Trim() ?? "";
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            LedgerForm.Open(FindForm(), workspace, _settings, () => _model?.Trim() ?? "", () => _effort ?? "", Notify,
                initialTab, onClosed: RefreshLedgerInfo);
        }

        private async void OnRollback(object sender, EventArgs e)
        {
            string workspace = Session.Workspace.Trim();
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            VersionNumber currentVersion;
            VersionNumber target;
            try
            {
                var ledger = Ledger.Open(workspace);
                var current = ledger.Current;
                if (current == null)
                {
                    Notify(Localization.T("没有更早的版本"), Localization.T("当前已是最早版本。"));
                    return;
                }
                var earlier = ledger.Activations()
                    .Where(a => a.Version < current.Version)
                    .Select(a => a.Version)
                    .ToList();
                if (earlier.Count == 0)
                {
                    Notify(Localization.T("没有更早的版本"), Localization.T("当前已是最早版本。"));
                    return;
                }
                currentVersion = current.Version;
                target = earlier[^1];
            }
            catch (Exception ex)
            {
                Notify(Localization.T("读取账本失败"), ex.Message, error: true);
                return;
            }

            if (MessageBox.Show(FindForm(),
                    string.Format(Localization.T("RollbackAsk"), $"v{target}", $"v{currentVersion}"),
                    Localization.T("回滚"), MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;

            try
            {
                var version = await Loop.RollbackAsync(workspace, target.ToString());
                RefreshLedgerInfo();
                _lblStatus.Text = Localization.T("Status") + string.Format(Localization.T("RolledBackTo"), $"v{target}", version);
                Notify(Localization.T("已回滚"), string.Format(Localization.T("CurrentVersion"), version));
            }
            catch (Exception ex)
            {
                AppLog.Error("回滚失败", ex);
                Notify(Localization.T("回滚失败"), ex.Message, error: true);
            }
        }

        private async void OnAddRule(object sender, EventArgs e)
        {
            string workspace = Session.Workspace.Trim();
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            var settings = _settings();
            string model = _model?.Trim() ?? "";
            var (baseUrl, _) = settings.EndpointFor(model);
            baseUrl = baseUrl?.Trim() ?? "";
            if (baseUrl.Length == 0 || model.Length == 0)
            {
                Notify(Localization.T("缺少配置"), Localization.T("先在设置里填写接口地址与模型。"), error: true);
                return;
            }
            using var form = new RuleForm((name, text, ct) =>
                RuleAssistant.ImproveAsync(
                    Reasoners.Create(settings, model, _effort, workspace), name, text, ct));
            if (form.ShowDialog(FindForm()) != DialogResult.OK) return;

            try
            {
                var id = await Loop.AddRuleAsync(workspace, form.RuleName, form.RuleText);
                RefreshLedgerInfo();
                Notify(Localization.T("规则已登记"), string.Format(Localization.T("RuleRegisteredBody"), id));
            }
            catch (Exception ex)
            {
                AppLog.Error("登记规则失败", ex);
                Notify(Localization.T("登记规则失败"), ex.Message, error: true);
            }
        }

        private static string Short(string text)
            => string.IsNullOrEmpty(text) || text.Length <= 8 ? text ?? "" : text[..8];

        private static string RelativeToWorkspace(string workspace, string path)
        {
            if (string.IsNullOrEmpty(workspace) || string.IsNullOrEmpty(path)) return path;
            try
            {
                string root = Path.GetFullPath(workspace);
                string full = Path.GetFullPath(path);
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return full;
                return Path.GetRelativePath(root, full).Replace('\\', '/');
            }
            catch
            {
                return path;
            }
        }

        private List<LlmMessage> BuildHistory()
        {
            var turns = Session.Book.Turns;

            //最近一轮落盘过完整消息（含工具调用与结果）就以它为准：重放与模型上下文一致
            for (int i = turns.Count - 1; i >= 0; i--)
            {
                var stored = ChatStore.Transcript(turns[i]);
                if (stored == null || stored.Count == 0) continue;
                var list = new List<LlmMessage>(stored);
                for (int j = i + 1; j < turns.Count; j++)
                {
                    if (!string.IsNullOrEmpty(turns[j].UserText)) list.Add(new LlmMessage("user", turns[j].UserText));
                    if (!string.IsNullOrEmpty(turns[j].AssistantText)
                        && !turns[j].AssistantText.StartsWith(FailurePrefix, StringComparison.Ordinal))
                        list.Add(new LlmMessage("assistant", turns[j].AssistantText));
                }
                return list;
            }

            var fallback = new List<LlmMessage>();
            foreach (var turn in turns)
            {
                //失败轮的正文是接口报错，不是模型说过的话：别当上下文再喂回去，但 user 要留下
                if (!string.IsNullOrEmpty(turn.UserText))
                    fallback.Add(new LlmMessage("user", turn.UserText));
                if (!string.IsNullOrEmpty(turn.AssistantText)
                    && !turn.AssistantText.StartsWith(FailurePrefix, StringComparison.Ordinal))
                    fallback.Add(new LlmMessage("assistant", turn.AssistantText));
            }
            return fallback;
        }

        private void SetRunning(bool running)
        {
            _running = running;
            if (!running) _stopping = false;   // 收尾完成：停止按钮的状态让位给普通「发送/继续」
            if (!running)
            {
                // 轮次收尾：把「运行轮实际用的参数」交还给下拉。收尾那一帧可能仍带着 running 的
                // ActiveModel（与 Stop 赛跑先返回），留着它会压住用户之后新选的模型——详情页显示旧
                // 模型、SyncPickerModel 还会把 _model 拉回旧值，而此后没有新帧来清它。
                if (_activeModel.Length > 0 || _activeEffort.Length > 0)
                {
                    _activeModel = "";
                    _activeEffort = "";
                    _activeContextLimit = 0;
                    // 下拉与详情页一起交还给用户所选：之前残留的 active 参数可能把下拉拉回过旧模型
                    SyncPickerModel();
                    ApplyDetail();
                }
            }
            UpdateSendButton();
            UpdateEvolveButtonEnabled();
        }

        private void UpdateEvolveButtonEnabled()
        {
            var ws = Session.Workspace.Trim();
            if (!Directory.Exists(ws)) { _btnEvolve.Enabled = false; return; }
            var model = (_model ?? "").Trim();
            if (model.Length == 0) { _btnEvolve.Enabled = false; return; }
            var (baseUrl, _) = _settings().EndpointFor(model);
            _btnEvolve.Enabled = !string.IsNullOrWhiteSpace(baseUrl);
        }

        private void OnChatCopy(object sender, ChatFlowActionEventArgs e)
        {
            var turn = e.Turn;
            if (turn == null) return;
            string userLabel = Localization.T("ChatCopyUserLabel");
            string aiLabel = Localization.T("ChatCopyAiLabel");
            string text = $"{userLabel}\n{turn.UserText}\n\n{aiLabel}\n{turn.AssistantText}".Trim();
            if (text.Length == 0) return;
            try { Clipboard.SetText(text); } catch { }
        }

        /// <summary>壳注入：把选中的对话作为初始上下文开一个 Loop 会话（与 Loop 页「转给 worker」对称）。</summary>
        public Func<IReadOnlyList<ChatTurn>, bool> TransferToLoop { get; set; }

        private void OnSelectModeChanged(object sender, AntdUI.BoolEventArgs e)
        {
            _chat.ShowSelection = e.Value;
            if (!e.Value) _chat.SelectTurns(_ => false);
        }

        private void OnSelectAction(object sender, AntdUI.ObjectNEventArgs e)
        {
            string key = _selMenu.SelectedValue as string;
            _selMenu.SelectedValue = null;
            RunSelectionAction(key);
        }

        /// <summary>没有勾选对话时「操作」下拉置灰：否则点开选一项才弹「未选择对话」。</summary>
        private void UpdateSelectionMenu()
            => _selMenu.Enabled = Session.Book.Turns.Any(t => t.Selected);

        /// <summary>工具栏下拉与右键「操作」子菜单的公共入口。</summary>
        private void RunSelectionAction(string key)
        {
            if (string.IsNullOrEmpty(key)) return;

            var picked = Session.Book.Turns.Where(t => t.Selected).ToList();
            if (picked.Count == 0)
            {
                Notify(Localization.T("未选择对话"), Localization.T("先打开「选择」并勾选要处理的对话。"), error: true);
                return;
            }

            switch (key)
            {
                case "copy": CopyTurns(picked); break;
                case "loop": TransferTurnsToLoop(picked); break;
                case "delete": DeleteTurns(picked); break;
            }
        }

        private void TransferTurnsToLoop(IReadOnlyList<ChatTurn> turns)
        {
            if (TransferToLoop == null || !TransferToLoop(turns))
            {
                Notify(Localization.T("无法转交"), Localization.T("宿主没有提供 Loop 入口。"), error: true);
                return;
            }
            _chat.SelectTurns(_ => false);
        }

        /// <summary>真删历史条目（不是撤回）：删完这一轮之后的 KV cache 前缀会断开，后续要重算。</summary>
        private void DeleteTurns(IReadOnlyList<ChatTurn> turns)
        {
            if (_running)
            {
                Notify(Localization.T("正在运行"), Localization.T("请先停止当前任务，再删除对话。"), error: true);
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("DeleteTurnsAsk"), turns.Count),
                    Localization.T("删除对话"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            var remove = new HashSet<ChatTurn>(turns);
            Session.Book.RemoveTurns(remove);
            foreach (var turn in remove) _turnCheckpoints.Remove(turn);
            _chat.SelectTurns(_ => false);
            ChatStore.Save(Session.Workspace, Session.Book.Turns, Session.Id, allowShrink: true);
            RefreshChat();
            _chat.EnsureLastTurnVisible(true);
        }

        private async void OnChatUndo(object sender, ChatFlowActionEventArgs e)
        {
            var selected = e.Turn;
            if (selected == null) return;
            if (_running)
            {
                Notify(Localization.T("正在运行"), Localization.T("请先停止当前任务，再撤回对话。"), error: true);
                return;
            }

            var turns = Session.Book.Turns;
            int index = -1;
            for (int i = 0; i < turns.Count; i++)
                if (ReferenceEquals(turns[i], selected)) { index = i; break; }
            if (index < 0) return;

            int count = turns.Count - index;
            if (MessageBox.Show(this,
                    string.Format(Localization.T("UndoTurnsAsk"), count),
                    Localization.T("撤回对话"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            // 服务端也删：只删本地的话，下一次发送拿到快照会把撤回的轮次重新补回来（看起来像两对重复对话）。
            // 本地宿主消息行（User 为空）A 那边没有，按服务端口径数选中轮之前的用户轮数
            int keep = 0;
            for (int i = 0; i < index; i++) if (turns[i].User != null) keep++;
            try
            {
                await Client.TruncateAsync(Session.Id, keep);
            }
            catch (Exception ex)
            {
                AppLog.Warn("撤回对话时同步 Worker 失败：" + ex.Message);
            }

            var errors = new List<string>();
            bool hasSnapshot = _turnCheckpoints.TryGetValue(selected, out string checkpoint)
                && !string.IsNullOrEmpty(checkpoint);
            // 还原前会先把「当前」工作树存成 pre-restore ref：并发会话的未提交改动可从它取回（F-4fd76382）
            string backupRef = null;
            bool restoreFailed = hasSnapshot && !Snapshots.Restore(Session.Workspace, checkpoint, out backupRef);
            if (restoreFailed) errors.Add(Localization.T("SnapshotRestoreFailed"));
            else if (backupRef != null) AppLog.Info("还原前工作树已备份到 " + backupRef);

            var remove = new HashSet<ChatTurn>(turns.Skip(index));
            Session.Book.RemoveTurns(remove);
            foreach (var turn in remove) _turnCheckpoints.Remove(turn);
            ChatStore.Save(Session.Workspace, Session.Book.Turns, Session.Id, _model, _effort, allowShrink: true);
            _chat.EnsureLastTurnVisible(true);

            string undone = selected.UserText?.Trim() ?? "";
            if (undone.Length > 0)
            {
                string draft = _txtInput.Text.Trim();
                _txtInput.Text = draft.Length == 0 ? undone : draft + "\n\n" + undone;
                _txtInput.SelectionStart = _txtInput.Text.Length;
                _txtInput.Focus();
            }

            string message = string.Format(Localization.T("UndoDone"), remove.Count)
                + (restoreFailed ? "" : hasSnapshot ? Localization.T("UndoRestored") : Localization.T("UndoNoSnapshot"));
            if (errors.Count > 0)
                message += "\n" + Localization.T("UndoPartial") + string.Join("；", errors.Take(3));
            Notify(Localization.T("撤回完成"), message, errors.Count > 0);
        }

        private void RefreshChat() => Session.Book.RaiseTextChanged();

        public void ReloadSurveys() => LoadSurveys();

        public void AnswerLastSurvey(string summary)
        {
            var last = OpenLoop.Core.Store.SurveyStore.Load(Session.Workspace, Session.Id).LastOrDefault();
            if (last == null) return;
            OpenLoop.Core.Store.SurveyStore.Answer(Session.Workspace, Session.Id, last.Id, summary);
            LoadSurveys();
        }

        public string AddSurvey(string title, string body, string option, int anchorTurn = -2)
        {
            var fields = new List<OpenLoop.Core.Store.SurveyFieldRecord>();
            if (!string.IsNullOrWhiteSpace(option))
                fields.Add(new OpenLoop.Core.Store.SurveyFieldRecord
                {
                    Key = "verdict",
                    Label = Localization.T("SurveyVerdictLabel"),
                    Kind = "choice",
                    Options = [Localization.T("SurveyOptionGood"), Localization.T("SurveyOptionBad"),
                        Localization.T("SurveyOptionUnclear")]
                });

            var record = OpenLoop.Core.Store.SurveyStore.Add(
                Session.Workspace, Session.Id, title, body,
                anchorTurn == -2 ? Session.Book.Turns.Count - 1 : anchorTurn,
                "#722ED1", fields);
            LoadSurveys();
            return record?.Id;
        }

        public string TraceDebug => null; // removed temporary diagnostic

        private void LoadSurveys()
        {
            if (Session == null) return;
            var records = OpenLoop.Core.Store.SurveyStore.Load(Session.Workspace, Session.Id);
            int pending = records.Count(r => r.State == "pending");
            _btnPendingSurveys.Text = Localization.T("ReviewPending") + " " + pending;
            _btnPendingSurveys.Visible = pending > 0;
            _lastPendingSurveyId = records.FirstOrDefault(r => r.State == "pending")?.Id;

            var surveys = records.Select(r => new ChatSurvey
            {
                Id = r.Id,
                AnchorTurnIndex = r.AnchorTurn,
                Title = r.Title,
                Body = r.Body,
                AccentHex = r.Accent,
                State = r.State,
                AnswerSummary = r.AnswerSummary,
                Fields = r.Fields.Select(f => new SurveyField
                {
                    Key = f.Key,
                    Label = f.Label,
                    Kind = f.Kind,
                    Options = f.Options,
                    Placeholder = f.Placeholder
                }).ToList()
            }).ToList();
            _chat.SetSurveys(surveys);
        }

        private void OnSurveyChanged(string workspace, string sessionId)
        {
            if (Session == null || !string.Equals(Session.Id, sessionId, StringComparison.Ordinal)) return;
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { BeginInvoke(new Action(LoadSurveys)); return; }
            LoadSurveys();
        }

        private void OnOpenPendingSurveys(object sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(_lastPendingSurveyId))
                _chat.ScrollToSurvey(_lastPendingSurveyId);
        }

        private string _lastPendingSurveyId;

        private void OnSurveySubmitted(object sender, ChatSurveyEventArgs e)
        {
            string summary = e.Answers.Count == 0
                ? Localization.T("SurveySubmitted")
                : string.Join(" · ", e.Answers.Select(kv => kv.Value));
            OpenLoop.Core.Store.SurveyStore.Answer(Session.Workspace, Session.Id, e.Survey.Id, summary);
        }

        private bool AskOnUi(string message) => AskOnUi(message, Session.Title);

        private bool AskOnUi(string message, string title)
            => ApprovalGate.Confirm(this, title, message, ActivatePage);

        /// <summary>平铺视图方块读的排队队列：与输入框上方队列栏同一份。</summary>
        internal PendingQueue Queue => _queue;

        /// <summary>平铺视图方块队列栏的「编辑」：与主队列栏同一套放回输入框逻辑。</summary>
        internal void TileQueueEdit(PendingItem item) => BeginEdit(item);

        /// <summary>平铺视图方块队列栏的「立即/等本轮」切换。</summary>
        internal void TileQueueImmediate(PendingItem item) => OnImmediateRequested(item);

        /// <summary>平铺视图方块队列栏的「立即发送」。</summary>
        internal void TileQueueSendNow(PendingItem item) => OnQueueSendNow(item);

        /// <summary>平铺视图方块队列栏的「删除」：与主队列栏同一套（本机退出编辑 + 通知 A 删除）。</summary>
        internal void TileQueueRemoved(PendingItem item)
        {
            DropEdit(item);
            int index = IndexOfQueued(item);
            if (index >= 0) _ = PendingOpAsync(index, "remove");
        }
    }
}
