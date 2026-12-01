using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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
    public partial class SessionView : UserControl
    {
        private Func<AppSettings> _settings;
        private CancellationTokenSource _cts;
        private bool _running;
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

        /// <summary>已通报过的限流序号；第一帧只对齐序号（重开早先被限流过的会话不弹通知）。</summary>
        private int _throttleSeq;
        private bool _throttlePrimed;

        /// <summary>每轮上次清洗过的原始正文；原样没变就不再跑正则、不再重挂 transcript。</summary>
        private readonly Dictionary<ChatTurn, string> _rawAnswers = [];

        /// <summary>已经挂过收尾 transcript 的轮次。</summary>
        private readonly HashSet<ChatTurn> _attachedTranscripts = [];

        /// <summary>「文件」页在侧栏标签里的下标；第一次点文件路径时才加出来（-1 = 还没有）。</summary>
        private int _filePage = -1;

        /// <summary>「后台」页：宿主后台命令明细（标签、状态、已跑时长、日志路径）。</summary>
        private BackgroundTasksView _tasksView;

        /// <summary>「旁路」页在侧栏标签里的下标；-1 = 没启用旁路，标签不出现（用过 /btw 才插）。</summary>
        private int _sideWorkPage = -1;

        /// <summary>「Puppet」/「LoopApp」页：/puppet、/loopapp 打开过才有标签（默认不存在），闲置到点收回。</summary>
        private bool _puppetTab;
        private bool _loopAppTab;

        /// <summary>旁路页插在「明细」之后，插上后后面的页整体右移一位。</summary>
        private int SideShift => _sideWorkPage >= 0 ? 1 : 0;

        /// <summary>「Harness」页在侧栏标签里的下标。</summary>
        private int HarnessPage => 1 + SideShift;

        /// <summary>「Puppet」页在侧栏标签里的下标（只有打开后才有；没开时这一位是 LoopApp 的）。</summary>
        private int PuppetPage => HarnessPage + 1;

        /// <summary>「LoopApp」页在侧栏标签里的下标（本工作区生成过的应用，同样按需插入）。</summary>
        private int LoopAppPage => PuppetPage + (_puppetTab ? 1 : 0);

        /// <summary>「后台」页在侧栏标签里的下标（宿主后台命令明细）。</summary>
        private int TasksPage => LoopAppPage + (_loopAppTab ? 1 : 0);

        /// <summary>「网页」页在侧栏标签里的下标（内嵌浏览器）。</summary>
        private int BrowserPage => TasksPage + 1;

        /// <summary>访问 A 的 /api/sessions；界面不再自己跑 Agent。</summary>
        private WorkerApiClient _client;
        private readonly HashSet<string> _answeredPrompts = [];

        /// <summary>待发送的附件（本地路径，发送时读成 base64 交给 A 落盘）。</summary>
        private readonly List<string> _attachments = [];

        /// <summary>工具栏选中的生图模型（仅选区画工具用，不改变聊天模型）。</summary>
        private string _imageModel;

        /// <summary>生图模型下拉是否展开（默认收起，与 Loop 页一致）。</summary>
        private bool _imageOpen;

        /// <summary>访问 I 的 /api/loop/*；演进与回滚的写入口在 I。</summary>
        private LoopApiClient _loopClient;

        private WorkerApiClient Client => _client ??= new WorkerApiClient();
        private LoopApiClient Loop => _loopClient ??= new LoopApiClient();

        /// <summary>运行中提交的文本排队：默认等这一轮返回，可切「立即」插到下一步。</summary>
        private readonly PendingQueue _queue = new();
        private PendingItem _editing;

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
            _sideHost.Controls.Add(_tasksView);
            _sideTabs.Items.Insert(TasksPage, new AntdUI.SegmentedItem { Text = Localization.T("后台") });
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
            _picker.OnlyFree = current.OnlyFreeModels;

            _lblTitle.Text = session.Title;
            _tips.SetToolTip(_btnSummary, Localization.T("用当前模型重新总结会话标题"));
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));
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
                // 冷历史（本次启动前活跃）：轮次标记折叠默认值，打开时折叠区/代码块一律收起（ChatFlow.ColdLoadMode 消费）
                if (session.ColdHistory)
                    foreach (var t in session.Book.Turns) t.ColdLoad = true;
                _chat.ColdLoadMode = session.ColdHistory;
                // 列表的「步数」取最后一轮（与运行中的同步口径一致）；宿主消息不算
                session.Steps = saved.LastOrDefault(t => t.User != null)?.ToolStepCount ?? 0;
                // 旧索引没有步数：打开一次就补上，列表里不用再读整份对话文件
                if (session.Steps > 0) ChatStore.Touch(session.Workspace, session.Id, null, session.Steps);
            }
            _chat.UndoRequested += OnChatUndo;
            _chat.CopyRequested += OnChatCopy;
            _chat.LinkClicked += OnChatLinkClicked;
            _chat.TableAppClicked += OnChatTableAppClicked;
            _chat.ThinkingClicked += OnChatThrottleClicked;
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
            SelectTips.Bind(_tips, _selProvider, _selModel, _selEffort);
            AttachmentsUi.EnableDrop(_inputArea, AddDroppedFiles);
            _pending.Bind(_queue);
            _pending.EditRequested += BeginEdit;
            _pending.ImmediateRequested += OnImmediateRequested;
            _pending.SendNowRequested += OnQueueSendNow;
            _pending.AgentNoteRemoved += RemoveWorkerPending;
            _pending.AgentNoteSendNow += SendWorkerPendingNow;
            _pending.Removed += item =>
            {
                DropEdit(item);
                SyncInterrupt();
            };
            // 队列跟着会话落盘：进程被强杀也不丢已经排好的消息
            var savedQueue = PendingStore.Load(session.Workspace, session.Id);
            _queue.Restore(savedQueue.Items, savedQueue.Paused);
            _queue.Changed += () => PendingStore.Save(Session.Workspace, Session.Id, _queue);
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
                _client?.Dispose();
                _loopClient?.Dispose();
            };
            _tips.SetToolTip(_lblDef, Localization.T("点击查看特征与规则"));
            _tips.SetToolTip(_btnOpenWorkspace, Localization.T("OpenWorkspace"));
            _tips.SetToolTip(_selDCtx, Localization.T("ContextLimitHint"));
            _tips.SetToolTip(_lblTasks, Localization.T("点击查看考核题"));
            _tips.SetToolTip(_switchDOutside, Localization.T("OutsideWriteWorkspaceHint"));
            _tips.SetToolTip(_switchDSensitive, Localization.T("SensitiveWorkspaceHint"));
            _sideBtw.OwnerId = session.Id;
            _sideBtw.Initialize(session.Workspace, settings);
            _sideBtw.ActivatePage = () => ActivatePage?.Invoke() ?? false;
            _sideBtw.HostTitle = Session.Title;
            // 旁路一轮跑完：落成旁路会话页（进会话列表、可继续对话）；跑一半停止/失败也落，别丢结果
            _sideBtw.Completed += (turns, model, effort) =>
            {
                SideWorkEvicted?.Invoke(Session.Workspace, turns, model, effort, Session.Id);
                _sideBtw.LandToSession();
                HideSideWorkPage();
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
            _tasksView?.SetTasks(session.Background);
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
        internal event Action<string, IReadOnlyList<ChatTurn>, string, string, string> SideWorkEvicted;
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

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Mode => _mode;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Busy => _running;

        /// <summary>主轮或右侧旁路还在跑：换 A/I 会把它们一起中断（迭代换版前要据此问用户）。</summary>
        internal bool AnyBusy => _running || _sideBtw.Busy;

        /// <summary>只有右侧旁路在跑：主轮在 A 里，壳重启不动它。</summary>
        internal bool SideBusy => _sideBtw.Busy;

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

        /// <summary>A 面驱动：移除第 index 个排队请求。</summary>
        public void RemovePending(int index)
        {
            if (index < 0 || index >= _queue.Count) return;
            var item = _queue.Items[index];
            _queue.Remove(item);
            DropEdit(item);
            SyncInterrupt();
            _pending.Sync();
        }

        /// <summary>
        /// 移除 A 队列里的第 index 条（自动提示行归 A 的队列所有，本机只显示）：
        /// 删完把 A 回的快照并回界面，队列栏立刻少一行。
        /// </summary>
        private async void RemoveWorkerPending(int index)
        {
            try
            {
                var snapshot = await Client.PendingAsync(Session.Id, index);
                if (snapshot != null) ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("移除排队项失败：" + ex.Message);
            }
        }

        /// <summary>自动提示行上的「立即发送」：A 立刻发出这一条并打断当前轮，界面跟着 A 的回包刷新。</summary>
        private async void SendWorkerPendingNow(int index)
        {
            try
            {
                var snapshot = await Client.PendingAsync(Session.Id, index, "send");
                if (snapshot != null) ApplySnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("立即发送排队项失败：" + ex.Message);
            }
        }

        /// <summary>A 面驱动：把第 index 个排队请求放回输入框编辑。</summary>
        public void RetractPending(int index)
        {
            if (index < 0 || index >= _queue.Count) return;
            BeginEdit(_queue.Items[index]);
        }

        /// <summary>A 面驱动：把第 index 个排队请求设为「立即」（已经是「立即」就不变）。</summary>
        public void SendPendingNow(int index)
        {
            if (index < 0 || index >= _queue.Count) return;
            var item = _queue.Items[index];
            OnImmediateRequested(item.Immediate ? item : _queue.Toggle(item));
        }

        /// <summary>A 面驱动：恢复被 Stop 暂停的队列并按序发送。</summary>
        public void SendAllPending()
        {
            _queue.Paused = false;
            DrainQueue();
        }

        /// <summary>Puppet 用：只入队不发送（验证队列控件与两种模式）；immediate=进来就是「立即」。</summary>
        public void EnqueueText(string text, bool immediate = false)
        {
            var item = _queue.Add(text, _mode, immediate ? PendingMode.NextStep : PendingMode.AfterTurn);
            if (item == null) return;
            _queue.Paused = false;
            _pending.Sync();
            if (item.Immediate) OnImmediateRequested(item);
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SendText => _btnSend.Text;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool EvolveEnabled => _btnEvolve.Enabled;

        public void ShowDefinitions() => OnShowDefinitions(null, EventArgs.Empty);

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
        /// 切右侧栏页。<paramref name="promote"/> = 需要侧栏时先把本会话从平铺方块里挂回普通标签页
        /// （用户点侧栏才需要）；Puppet 动作面只是「切一页」，不该顺手改掉用户当前的布局。
        /// </summary>
        public void ShowSidePage(int index, bool promote = true)
        {
            if (promote) NeedsFullView?.Invoke();
            _sideTabs.SelectIndex = index;
            UpdateSideVisibility(index);
        }

        /// <summary>只有选中的会话页持续渲染：切走暂停（A 的快照照常并进数据），切回滚到底再按最新数据重建。</summary>
        internal void SetActive(bool active) => _chat.SuspendRendering = !active;

        /// <summary>平铺方块里点了聊天区的链接：方块放不下侧栏，宿主先把会话挂回普通标签页再走同一套分流。</summary>
        internal void OpenLinkFromTile(ChatLinkClickedEventArgs e) => OnChatLinkClicked(_chat, e);

        /// <summary>平铺方块里点了 markdown 表格标签：同上，挂回普通标签页后照常走 /loopapp 流程。</summary>
        internal void OpenTableFromTile(ChatTableAppClickedEventArgs e) => OnChatTableAppClicked(_chat, e);

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public BrowserView Browser => _browser;

        /// <summary>「网页」页现在是不是摆在侧栏里（收起后实例还在，但标签摘了）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool BrowserVisible => _browser != null && !_browserTabHidden;

        /// <summary>展开右侧栏并切到「网页」页（Agent 用内嵌浏览器时的入口）；页被关掉时重新建。</summary>
        public void ShowBrowser()
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            if (_browser == null)
            {
                _browser = new BrowserView { Dock = DockStyle.Fill, Visible = false };
                AttachLoopApp(_browser);
                _sideHost.Controls.Add(_browser);
                _sideTabs.Items.Insert(BrowserPage, new AntdUI.SegmentedItem { Text = Localization.T("网页") });
                if (_filePage >= BrowserPage) _filePage++;
            }
            else if (_browserTabHidden)
            {
                // 收起来过：实例还在，把标签插回原位就是（不重建 WebView2）
                _sideTabs.Items.Insert(BrowserPage, new AntdUI.SegmentedItem { Text = Localization.T("网页") });
                if (_filePage >= BrowserPage) _filePage++;
                _browserTabHidden = false;
            }
            ShowSidePage(BrowserPage);
        }

        /// <summary>关掉「网页」页：销毁 WebView2 实例释放内存，再用时由 ShowBrowser 重建。</summary>
        public void CloseBrowserPage()
        {
            if (_browser == null) return;
            int selected = _sideTabs.SelectIndex;
            // 标签已经被收起（实例还留着）时不再摘一次，否则删掉的是别人
            if (_sideTabs.Items.Count > BrowserPage) _sideTabs.Items.RemoveAt(BrowserPage);
            if (_filePage > BrowserPage) _filePage--;
            var browser = _browser;
            _browser = null;
            _sideHost.Controls.Remove(browser);
            browser.Dispose();
            _browserTabHidden = false;
            // 关掉的不是当前页就停在原页（下标可能前移一位）
            ShowSidePage(selected == BrowserPage ? 0 : Math.Max(0, selected > BrowserPage ? selected - 1 : selected));
        }

        private void OnSideTabsMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || _browser == null) return;
            var items = new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localization.T("关闭网页")) { ID = "closebrowser" }
            };
            AntdUI.ContextMenuStrip.open(_sideTabs, item =>
            {
                if (item?.ID == "closebrowser") CloseBrowserPage();
            }, items);
        }

        private void UpdateSideVisibility(int index)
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
            _tasksView.Visible = index == TasksPage;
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

        /// <summary>点「限流中…」标签：弹出跳过本地限流的菜单（5 / 10 / 30 分钟）。</summary>
        private void OnChatThrottleClicked(object sender, EventArgs e)
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false };
            foreach (int minutes in new[] { 5, 10, 30 })
            {
                var item = new ToolStripMenuItem(string.Format(Localization.T("跳过限流 {0} 分钟"), minutes));
                item.Click += async (_, _) =>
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
                };
                menu.Items.Add(item);
            }
            menu.Closed += (_, _) =>
            {
                if (IsDisposed || !IsHandleCreated) menu.Dispose();
                else BeginInvoke(new Action(menu.Dispose));
            };
            menu.Show(_chat, _chat.PointToClient(Cursor.Position));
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

            if (ChatPathActions.HandleClick(this, e.Target, Session?.Workspace ?? "")) return;
            ShowFilePage(e.Target);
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
            => _tasksView?.SetTasks(tasks);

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
            _queue.Paused = true;
            StopRun();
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

        private void OnViewLoad(object sender, EventArgs e)
        {
            if (Session == null) return;
            BeginInvoke(new Action(ApplyLayout));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_layoutReady) ApplyLayout();
            ApplyTargetLayout();
            if (_cmdPopup.IsOpen) _cmdPopup.PlaceAbove(_inputArea);
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        /// <summary>目标面板（TCF 的 Puppet 动作按会话 id 转发到这里）。</summary>
        internal TargetPane TargetPane => _targetPane;

        /// <summary>
        /// TargetCentricSession：左栏挂一个可修订目标（系统提示词模板 / AGENTS.md）。
        /// 面板只读，用户通过聊天让 agent 改；文件一变面板立刻刷新，模板同时登记进账本。
        /// 以后加 svg / 网页等目标只是多一个 TargetSpec 与呈现控件。
        /// </summary>
        internal void OpenTarget(string kind, string targetWorkspace = null, string path = null)
        {
            string workspace = targetWorkspace ?? Session?.Workspace ?? "";
            if (kind != TargetSpec.GlobalAgentsKind
                && (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            TargetSpec spec;
            try
            {
                spec = kind == TargetSpec.FileKind ? TargetSpec.File(workspace, path)
                    : kind == TargetSpec.GlobalAgentsKind ? TargetSpec.GlobalAgents()
                    : kind == TargetSpec.AgentsKind ? TargetSpec.Agents(workspace) : TargetSpec.Prompt(workspace);
            }
            catch (Exception ex)
            {
                Notify(Localization.T("SessionTargetOpenFailed"), ex.Message, error: true);
                return;
            }

            if (!_targetPane.Bind(spec, Session?.Id ?? "", _ => SyncTarget(kind, workspace))) return;
            NeedsFullView?.Invoke();
            _targetSplit.Panel1Collapsed = false;
            ApplyTargetLayout();
        }

        /// <summary>关闭只是折叠：内容与脏标志留在面板里（TCF 的「关闭=隐藏」）。</summary>
        private void CloseTarget()
        {
            _targetPane.Collapse();
            _targetSplit.Panel1Collapsed = true;
        }

        /// <summary>模板改了要登记成账本特征并激活，否则 ActiveTemplate 回退内置默认。</summary>
        private void SyncTarget(string kind, string workspace)
        {
            // 全局 AGENTS.md 跨工作区、普通文件不是 Harness 对象：都不登记账本
            if (kind == TargetSpec.GlobalAgentsKind || kind == TargetSpec.FileKind) return;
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

        /// <summary>/sysprompt、/agentsmd（/agents 同义）、/globalagents：识别命令并切出要求。</summary>
        internal static bool TargetCommand(string text, out string kind, out string request)
        {
            kind = "";
            request = "";
            string command = IsCommand(text, "/sysprompt") ? "/sysprompt"
                : IsCommand(text, "/globalagents") ? "/globalagents"
                : IsCommand(text, "/agentsmd") ? "/agentsmd"
                : IsCommand(text, "/agents") ? "/agents" : null;
            if (command == null) return false;
            kind = command == "/sysprompt" ? TargetSpec.PromptKind
                : command == "/globalagents" ? TargetSpec.GlobalAgentsKind
                : TargetSpec.AgentsKind;
            request = text[command.Length..].Trim();
            return true;
        }

        /// <summary>带要求的这条消息附一次启用提示（面板路径、动作、保存语义）；平时不注入。</summary>
        private string TargetDirective() => _targetPane.Prompt("shell");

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

        private void OnToggleSide(object sender, EventArgs e)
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
                _lblCandidate.Text = Localization.T("HarnessCandidateNone");
                ApplyModeVisibility(false);
                FitLoopLabels();
                return;
            }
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
            FitLoopLabels();
        }

        /// <summary>
        /// 直配模式下候选包、考核题、评估报告、回滚都不是本轮的形态，留着重只会误导，整组收起；
        /// 切回 A/B 评测时原样放出（与 Loop 侧的 Harness 页同一套判据）。
        /// 「Harness问题」也只属于评测：harness 类 finding 只能走演进比选后再更新，直配下没有这条路。
        /// 反过来，对象编辑入口（编辑系统提示词 / 编辑 AGENTS.md / Harness 配置）是直配的主路径：
        /// 直配下改正式文件立刻生效，评测下这些改动要走候选包，入口收起（改由演进比选）。
        /// 问题账本本身两种模式下都要能开：findings 分诊与源码处理与评测模式无关。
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
            // 对象编辑入口两种模式都保留：直配改正式文件，评测改候选包（TargetPane 已按 EditingPath 绑定）
            _btnPrompt.Visible = _btnAgents.Visible = _btnWorkspaceConfig.Visible = true;
            // 隔线上下都有内容（上：对象编辑 / 演进，下：账本入口），两种模式都保留
            _sepLedger.Visible = true;
        }

        private static string DescribeKind(string kind)
            => kind == PromptCatalog.AgentsKind ? "AGENTS.md" : Localization.T("SystemPromptName");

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
            Notify(Localization.T("HarnessModeTitle"),
                eval ? Localization.T("HarnessSwitchedDirect") : Localization.T("HarnessSwitchedEval"));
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
            var (outside, sensitive) = WorkspacePermissions.Get(Session?.Workspace?.Trim() ?? "");
            _suspendPermEvents = true;
            _switchDOutside.Checked = outside;
            _switchDSensitive.Checked = sensitive;
            _suspendPermEvents = false;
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

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (!_cmdPopup.IsOpen) return;
            if (e.KeyCode == Keys.Down) { _cmdPopup.MoveSelection(1); e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Up) { _cmdPopup.MoveSelection(-1); e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Escape) { _cmdPopup.Close(); e.SuppressKeyPress = true; return; }
        }

        /// <summary>
        /// Enter 在 AntdUI 的 WM_KEYDOWN 里先被消化成换行（早于 KeyDown 事件），
        /// 所以只能在这里拦：Enter 发送（运行中=打断本轮，收尾后立刻发），
        /// Ctrl+Enter 发送（运行中=等本轮返回），Shift+Enter 换行。
        /// </summary>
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
            // Tab 与回车一样确认联想（/ 命令、@ 会话）；没有联想时照旧切到下一个控件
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
            // 已经敲全的命令（/compact、/new 这类无参命令）不再只补全，回车直接执行
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text)) { _cmdPopup.Accept(); return; }
            Submit(immediate: !ctrl);
        }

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
            ("/agentsmd", Localization.T("/agentsmd <要求>：由本会话的旁路会话改 AGENTS.md（不带要求=打开编辑器）")),
            ("/globalagents", Localization.T("/globalagents <要求>：改 OpenLoop 全局 AGENTS.md（不带要求=打开编辑器）")),
            ("/compact", Localization.T("把较早的对话压缩成摘要，省下上下文")),
            ("/fork", Localization.T("选到哪一轮（含）后复制上下文开一个新会话（可继续对话）并跳转")),
            ("/puppet", Localization.T("打开右侧 Puppet Action 清单；/puppet <action> <参数> 直接执行")),
            ("/loopapp", Localization.T("打开右侧 LoopApp 页（本工作区生成过的应用）；/loopapp <描述> 由本会话生成一个单页界面")),
            ("/new", Localization.T("开一个新会话，沿用当前的模型与强度；/new host 直接开一个新的 Loop 会话"))
        };

        /// <summary>执行时会展开左/右侧栏、或要在正文上弹选择框的命令（其余命令留在方块里执行）。</summary>
        private static readonly HashSet<string> FullViewCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "/btw", "/sysprompt", "/agents", "/agentsmd", "/globalagents", "/fork"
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

        private readonly List<(string Command, string Description)> _cmdMatches = [];
        private IReadOnlyList<(string Command, string Description)> _skillCommands = [];
        private DateTime _skillsAt;
        /// <summary>浮层当前列的是 @ 会话（否则是 / 命令）：选中后替换 @token 而不是整段输入。</summary>
        private bool _mentionMode;

        /// <summary>启用中的技能也进「/」列表；30 秒内复用上次结果，避免每敲一个字都去问 I。</summary>
        private void EnsureSkillCommands()
        {
            if (DateTime.UtcNow - _skillsAt < TimeSpan.FromSeconds(30)) return;
            _skillsAt = DateTime.UtcNow;
            string workspace = Workspace;
            var loop = Loop;
            _ = Task.Run(async () =>
            {
                var commands = await SlashCommands.SkillsAsync(loop, workspace);
                if (IsDisposed || workspace != Workspace) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed) return;
                        _skillCommands = commands;
                        UpdateCommandPopup();
                    }));
                }
                catch (ObjectDisposedException) { }
            });
        }

        /// <summary>输入以 / 开头且还没写参数时列命令；末尾是 @token 时列同工作区其他会话。</summary>
        private void UpdateCommandPopup()
        {
            string text = _txtInput.Text ?? "";
            bool want = text.StartsWith('/') && !text.Contains(' ') && !text.Contains('\n');
            _cmdMatches.Clear();
            _mentionMode = false;
            if (want)
            {
                EnsureSkillCommands();
                foreach (var command in Commands)
                    if (command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                        _cmdMatches.Add(command);
                foreach (var command in _skillCommands)
                    if (!Commands.Any(c => string.Equals(c.Command, command.Command, StringComparison.OrdinalIgnoreCase))
                        && command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                        _cmdMatches.Add(command);
            }
            else if (MentionPicker.Detect(text) is { } mention)
            {
                _mentionMode = true;
                _cmdMatches.AddRange(MentionPicker.Items(MentionTargets(), mention.Query));
            }

            if (_cmdMatches.Count == 0)
            {
                _mentionMode = false;
                _cmdPopup.Close();
                return;
            }

            _cmdPopup.Open(_cmdMatches);
            _cmdPopup.PlaceAbove(_inputArea);
        }

        /// <summary>@ 可引用的会话：同工作区、除自己以外的会话。</summary>
        private List<MentionTarget> MentionTargets()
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
                    Turns = peer.Turns.Count,
                    State = peer.State
                });
            }
            return targets;
        }

        /// <summary>选中命令/会话：命令整段替换，@ 只替换末尾那个 token。</summary>
        private void OnCommandAccepted(string command)
        {
            string text = _mentionMode ? _txtInput.Text ?? "" : "";
            if (_mentionMode && MentionPicker.Detect(text) is { } mention) text = text[..mention.Start];
            _mentionMode = false;
            _txtInput.Text = text + command + " ";
            _txtInput.SelectionStart = _txtInput.Text.Length;
            _txtInput.Focus();
        }

        /// <summary>启用旁路：把「旁路」页签插到「明细」之后并切过去（默认没有这一页）。</summary>
        private void ShowSideWorkPage()
        {
            if (_sideWorkPage < 0)
            {
                _sideTabs.Items.Insert(1, new AntdUI.SegmentedItem { Text = Localization.T("TabSideWork") });
                _sideWorkPage = 1;
                if (_filePage >= _sideWorkPage) _filePage++;
            }
            ShowSidePage(_sideWorkPage);
        }

        /// <summary>旁路结果已落成会话页：收起侧栏这一页，没有旁路时就该看不见它。</summary>
        private void HideSideWorkPage()
        {
            if (_sideWorkPage < 0) return;
            int selected = _sideTabs.SelectIndex;
            int removed = _sideWorkPage;
            _sideTabs.Items.RemoveAt(removed);
            _sideWorkPage = -1;
            if (_filePage > removed) _filePage--;
            if (selected < removed) return;
            int next = Math.Max(0, selected - 1);
            _sideTabs.SelectIndex = next;
            UpdateSideVisibility(next);
        }

        private void RunSideWork(string request, bool hostNotice = false)
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSideWorkPage();
            _sideBtw.SetModel(_model);
            _sideBtw.SetEffort(_effort);
            // 只保留最新一条旁路：上一条转成旁路会话页存进会话历史，之后可恢复继续聊
            var previous = _sideBtw.Snapshot();
            if (previous.Count > 0)
            {
                SideWorkEvicted?.Invoke(Session.Workspace, previous, _sideBtw.Model, _sideBtw.Effort, Session.Id);
                _sideBtw.Reset();
            }
            // 跑完自动落成旁路会话页（进会话列表、可继续对话），不用等下一次被挤走/关窗
            _sideBtw.Run(request, BuildHistory(), hostNotice);
        }

        private void OnSummarize(object sender, EventArgs e) => _ = SummarizeTitleAsync(force: true);

        /// <summary>「改进此页」：请求宿主针对本聊天页/面板起一个改进 Loop 会话（第二参数 = 界面区域描述）。</summary>
        private void OnImprovePage(object sender, EventArgs e) => ImprovePageRequested?.Invoke(Session, "");

        /// <summary>平铺视图方块标题右键「总结标题」：强制重算一次。</summary>
        internal void Retitle() => _ = SummarizeTitleAsync(force: true);

        /// <summary>关窗时把当前旁路落成一个会话，别直接丢掉。</summary>
        internal void FlushSideWork()
        {
            var turns = _sideBtw.Snapshot();
            if (turns.Count == 0) return;
            SideWorkEvicted?.Invoke(Session.Workspace, turns, _sideBtw.Model, _sideBtw.Effort, Session.Id);
            _sideBtw.Reset();
        }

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

        /// <summary>标题输入用的问答对：宿主消息（User 为空）不是对话内容。</summary>
        private static List<(string User, string Assistant)> Turns(IReadOnlyList<ChatTurn> turns)
            => turns.Where(t => t.User != null).Select(t => (t.UserText, t.AssistantText)).ToList();

        /// <summary>运行中：输入框有内容 = 立即发送（打断本轮），清空 = 停止；编辑排队项时按钮是「保存」。</summary>
        private void UpdateSendButton()
        {
            bool editing = _editing != null;
            bool hasAttachments = _attachments.Count > 0;
            bool stop = !editing && _running && !hasAttachments && _txtInput.Text.Trim().Length == 0;
            bool retry = !editing && !stop && !hasAttachments && _txtInput.Text.Trim().Length == 0 && QuotaOnLastTurn;
            _btnSend.Text = editing
                ? Localization.T("SettingsSave")
                : Localization.T(retry ? "Continue" : stop ? "Stop" : "Send");
            _btnSend.IconSvg = UiIcons.Of(stop ? UiIcons.Stop : UiIcons.Send,
                stop ? UiStyle.Error : Color.White);
            _btnSend.Type = stop ? AntdUI.TTypeMini.Error : AntdUI.TTypeMini.Primary;
            _btnSend.Ghost = stop;
        }

        private bool QuotaOnLastTurn
        {
            get
            {
                var last = Session?.Book?.Turns.LastOrDefault(t => t.User != null);
                return last != null && ServerNotice.IsQuotaFailure(last.AssistantText);
            }
        }

        /// <summary>提交输入框。immediate=true 时运行中会打断本轮，收尾后立刻发这一条（Enter 的语义）。</summary>
        private (bool Ok, string Message) Submit(bool immediate = false)
        {
            string text = _txtInput.Text.Trim();

            // 正在编辑排队项：这一下只保存，不发送
            if (_editing != null)
            {
                var editing = _editing;
                _editing = null;
                bool removed = text.Length == 0;
                if (removed) _queue.Remove(editing);
                else
                {
                    editing.Text = text;
                    // 编辑期间这一条被搁置，保存后才重新可发
                    _queue.Release(editing);
                }
                _txtInput.Clear();
                _pending.Sync();
                UpdateSendButton();
                // 编辑保存/删除也会改变「立即」项有无：打断状态跟着队列走
                SyncInterrupt();
                // 本轮可能早在编辑时就收尾了（队列因搁置取不到东西）：保存后补发
                if (!removed && !_running) DrainQueue();
                return (true, Localization.T(removed ? "SessionQueueRemoved" : "SessionQueueUpdated"));
            }

            // /sysprompt、/agentsmd：打开左栏目标面板；带要求时把要求当普通消息发给本会话，
            // 由本会话的模型经 Target* 动作逐条改（不再另起旁路会话）
            if (TargetCommand(text, out string kind, out string request))
            {
                OpenTarget(kind);
                if (request.Length == 0)
                {
                    _txtInput.Clear();
                    return (true, Localization.T("SessionTargetOpened"));
                }
                text = TargetDirective() + "\n\n" + request;
            }

            //「/命令」先在这里分流：命令不走普通对话
            if (TryRunCommand(text))
            {
                _txtInput.Clear();
                return (true, Localization.T("SessionCommandExecuted"));
            }
            //命令写了但没写请求：只提示，不要把「/btw」本身当任务发出去
            if (IsCommand(text, "/btw") || IsCommand(text, "/complain") || IsCommand(text, "/report")
                || IsCommand(text, "/fork"))
                return (false, Localization.T("SessionCommandEmpty"));

            //「/技能名 请求…」展开成让 Worker 先读技能再执行的任务，后面按普通输入发送/排队
            text = SlashCommands.SkillTask(text, _skillCommands) ?? text;

            if (_running)
            {
                // shortcut: 壳自己的队列（_queue）和 Worker 的队列（snapshot.Pending）是两套，
                // 轮询还没发现「别人发起的轮」时提交的消息会落到 Worker 队列里看不到；要合并得让队列栏直接读 Pending。
                if (text.Length == 0 && _attachments.Count == 0)
                {
                    _queue.Paused = true;
                    StopRun();
                    return (true, Localization.T("SessionRunStopped"));
                }
                // 排队项现在也能带附件（路径存在队列项里，发送时再读），运行中不再拒收
                var pendingFiles = _attachments.ToList();
                var item = Enqueue(text, _mode, immediate ? PendingMode.NextStep : PendingMode.AfterTurn, pendingFiles);
                _txtInput.Clear();
                if (pendingFiles.Count > 0)
                {
                    _attachments.Clear();
                    UpdateAttachments();
                }
                SetMode("task");
                if (item != null && item.Immediate) OnImmediateRequested(item);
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
            // 联想浮层开着时点发送等同回车：先选中，不把「@…」「/…」当正文发出去（已敲全的命令直接发）
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text)) { _cmdPopup.Accept(); return; }
            // 免费额度撞墙后按钮是「继续」：输入框为空时点它就把继续发出去
            if (_txtInput.Text.Trim().Length == 0 && _attachments.Count == 0 && !_running && QuotaOnLastTurn)
            {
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
            if (IsCommand(text, "/btw"))
            {
                string request = text[4..].Trim();
                if (request.Length == 0)
                {
                    Notify(Localization.T("缺少请求"), Localization.T("/btw 后面要写具体请求，例如：/btw 顺便看看还有哪些调用点。"), error: true);
                    return false;
                }
                RunSideWork(request);
                return true;
            }

            if (IsCommand(text, "/complain"))
            {
                string complaint = text[9..].Trim();
                if (complaint.Length == 0)
                {
                    Notify(Localization.T("缺少内容"), Localization.T("/complain 后面要写具体不满，例如：/complain 它没查调用点就改了方法签名。"), error: true);
                    return false;
                }
                ComplaintRequested?.Invoke(Session, ComplaintText(complaint));
                return true;
            }

            if (IsCommand(text, "/report"))
            {
                string note = text[7..].Trim();
                if (note.Length == 0)
                {
                    Notify(Localization.T("缺少内容"), Localization.T("/report 后面要写观察，例如：/report 改模型后按钮仍显示旧值。"), error: true);
                    return false;
                }
                RecordFinding(note);
                return true;
            }

            if (IsCommand(text, "/puppet"))
            {
                // 只带命令名 = 打开右侧清单；带了 action 就按「协作提示」交给会话执行（不再顺手开页）
                string request = text[7..].Trim();
                if (request.Length == 0) ShowPuppetActions();
                else _ = RunPuppetActionAsync(request);
                return true;
            }

            if (IsCommand(text, "/compact"))
            {
                if (_running)
                {
                    Notify(Localization.T("正在运行"), Localization.T("请先停止当前任务，再压缩上下文。"), error: true);
                    return true;
                }
                if (_compacting)
                {
                    Notify(Localization.T("正在压缩"), Localization.T("上一次压缩还没结束，请稍候。"), error: true);
                    return true;
                }
                _ = CompactContextAsync();
                return true;
            }

            if (IsCommand(text, "/fork"))
            {
                string request = text[5..].Trim();
                if (request.Length == 0)
                {
                    Notify(Localization.T("缺少请求"), Localization.T("/fork 后面要写具体请求，例如：/fork 继续把第二项改完。"), error: true);
                    return false;
                }
                ShowForkPicker(request);
                return true;
            }

            if (IsCommand(text, "/new"))
            {
                string request = text[4..].Trim();
                // /new host：不在这里开 Worker 会话，改开一个 Loop 会话（工作区 = OpenLoop 自身工作区）
                if (HostTarget(request, out string rest)) LoopSessionRequested?.Invoke(Session, rest);
                else NewSessionRequested?.Invoke(Session, request);
                return true;
            }

            if (IsCommand(text, "/loopapp"))
            {
                // 只带命令名 = 打开右侧 LoopApp 页；带了描述才让会话生成界面
                string request = text[8..].Trim();
                if (request.Length == 0) ShowLoopAppPage();
                else _ = RunLoopAppAsync(request);
                return true;
            }

            return false;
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

        /// <summary>/loopapp：把生成指示作为宿主提示（协作提示样式）投进本会话队列，由 agent 用 LoopApp 工具执行。</summary>
        private async Task RunLoopAppAsync(string request)
        {
            try
            {
                string notice = LoopAppInstruction(request);
                var result = await Client.NoticeAsync(Session.Id, notice, "loopapp");
                if (result == null) Notify(Localization.T("未执行"), Localization.T("Worker 不认识这个会话。"), error: true);
                else Notify(Localization.T("已交给会话执行"), request);
            }
            catch (Exception ex)
            {
                AppLog.Error("执行 /loopapp 失败", ex);
                Notify(Localization.T("未执行"), ex.Message, error: true);
            }
        }

        /// <summary>
        /// /fork 的第一步：先弹轮次选择框（与「跳到末尾」的轮次菜单同一套清单，以用户输入为准），
        /// 选中哪一轮就复制到那一轮（含）的上下文再分叉；选择框收起前不发请求。
        /// </summary>
        private void ShowForkPicker(string request)
        {
            if (Session?.Book?.Turns.Any(t => t.User != null) != true)
            {
                Notify(Localization.T("分叉 "), Localization.T("没有可复制的对话。"), error: true);
                return;
            }
            NeedsFullView?.Invoke();   // 选择框画在正文上：平铺方块里要先挂回普通标签页
            _chat.ShowTurnPicker(turn => ForkRequested?.Invoke(Session, request, turn));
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

        private bool _compacting;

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
        private async Task CompactContextAsync()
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

        /// <summary>展开右侧栏并切到「Puppet」页（Action 清单）：页默认不存在，第一次打开时才插入。</summary>
        public void ShowPuppetActions()
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            if (!_puppetTab)
            {
                int page = PuppetPage;
                _sideTabs.Items.Insert(page, new AntdUI.SegmentedItem { Text = "Puppet" });
                _puppetTab = true;
                _puppetSeenUtc = DateTime.UtcNow;
                if (_filePage >= page) _filePage++;
                StartSideIdle();
            }
            ShowSidePage(PuppetPage);
            _puppetView.Reload();
        }

        /// <summary>展开右侧栏并切到「LoopApp」页（本工作区生成过的应用）：与 Puppet 页同一套按需插入。</summary>
        public void ShowLoopAppPage()
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            if (!_loopAppTab)
            {
                int page = LoopAppPage;
                _sideTabs.Items.Insert(page, new AntdUI.SegmentedItem { Text = "LoopApp" });
                _loopAppTab = true;
                _loopAppSeenUtc = DateTime.UtcNow;
                if (_filePage >= page) _filePage++;
                StartSideIdle();
            }
            ShowSidePage(LoopAppPage);
            _loopAppView.Reload();
        }

        /// <summary>
        /// /puppet &lt;action&gt; &lt;参数…&gt;：把这条请求作为「协作提示」塞进本会话队列（淡黄底、不走用户消息），
        /// 由会话里的 agent 用 Puppet 工具执行并回报结果。壳在 shell 进程，Worker 在 A 进程，所以 target=shell。
        /// </summary>
        private async Task RunPuppetActionAsync(string request)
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

        private void RecordFinding(string note)
        {
            bool ok = FindingCommand.TryRecord(Session.Workspace, note, out string message);
            Notify(ok ? Localization.T("已记录") : Localization.T("未记录"), message, error: !ok);
        }

        /// <summary>转给 Loop 的用户反馈：只带一句，上下文由 Loop 用 ReadSession 按需读源会话。</summary>
        private string ComplaintText(string complaint)
            => ComposeComplaint("Worker", Session.Title, complaint,
                ChatHistory.PathFor(Session.Workspace, Session.Id), Session.Workspace);

        /// <summary>@ 引用另一个会话时附带的轮数：账本 limit.mention_turns，同样可配置与演化。</summary>
        internal static int MentionTurns(string workspace)
            => LedgerValue(workspace, FeatureCatalog.MentionTurns, FeatureCatalog.DefaultMentionTurns);

        /// <summary>工具闪现区节拍（毫秒）：读本工作区账本的 limit.flash_interval，可在激活集里配置与演化。</summary>
        internal static int FlashIntervalMs(string workspace)
            => LedgerValue(workspace, FeatureCatalog.FlashInterval,
                FeatureCatalog.DefaultFlashInterval, ChatFlow.ChatFlowControl.FlashMinInterval,
                ChatFlow.ChatFlowControl.FlashMaxInterval);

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
            string complaint, string historyPath = null, string workspace = null)
        {
            var sb = new StringBuilder();
            sb.Append("[用户反馈] 对 ").Append(role).Append(" 表现不满（会话「")
                .Append(title).Append("」）：").AppendLine(complaint);
            sb.Append("需要轮次与工具细节时用 ReadSession 工具读源会话（session=\"").Append(title)
                .AppendLine("\"，offset/count 可选）。");
            if (!string.IsNullOrWhiteSpace(historyPath))
                sb.Append("会话已关闭时再读文件：").AppendLine(historyPath);
            if (!string.IsNullOrWhiteSpace(workspace))
                sb.Append("来源会话工作区：").Append(workspace);
            return sb.ToString().TrimEnd();
        }

        private PendingItem Enqueue(string text, string mode, PendingMode pending = PendingMode.AfterTurn,
            IReadOnlyList<string> attachments = null)
        {
            var item = _queue.Add(text, mode, pending, attachments);
            _queue.Paused = false;
            _pending.Sync();
            return item;
        }

        /// <summary>
        /// 「立即」：先让当前轮在下一个 step 前停下，停下后 DrainQueue 会先发这一条；
        /// 改回「等本轮」时收回打断，否则这一轮照样在 step 后收尾、排队项仍被提前发出去。
        /// </summary>
        private void OnImmediateRequested(PendingItem item)
        {
            if (item == null) return;
            _queue.Paused = false;
            _pending.Sync();
            if (!_running)
            {
                if (item.Immediate) DrainQueue();
                return;
            }
            SyncInterrupt();
        }

        /// <summary>打断状态以队列为准：还有「立即」项就打断，全部改回「等本轮」（或删掉）就收回。</summary>
        private void SyncInterrupt()
        {
            bool on = _running && _queue.AnyImmediate;
            if (on == _interruptOn) return;
            _interruptOn = on;
            RequestInterrupt(on);
        }

        /// <summary>
        /// 队列行的「立即发送」（✈）：这条消息立刻发出并打断当前轮。
        /// 运行中先标软打断（A 侧据此把被顶替的轮次标 Superseded，不补「（已停止）」）再硬停，
        /// 停稳后把这一条单独发出去；空闲直接发。
        /// </summary>
        private void OnQueueSendNow(PendingItem item)
        {
            if (item == null) return;
            if (!_running)
            {
                SendSingle(item);
                return;
            }
            _sendNowItem = item;
            RequestInterrupt(true);   // A 侧 session.Interrupt=true：被停轮次标 Superseded
            Stop();
        }

        /// <summary>把单条排队消息立即发出（发送时才读附件，与普通发送同一口径）。</summary>
        private void SendSingle(PendingItem item)
        {
            if (_running || item == null) return;
            _queue.Remove(item);
            _pending.Sync();
            _sendNowItem = null;
            var files = (item.Attachments ?? []).ToList();
            // 自动插入的条目立刻发送时仍按宿主提示展示（与 DrainQueue 同一口径）
            _noticeBatch = item.Auto;
            _noticeKind = item.Auto ? item.Tag : null;
            SendTask(item.Tag?.Length > 0 ? item.Tag : "task", item.Text,
                files.Count > 0 ? files : null, fromComposer: false);
        }

        private PendingItem _sendNowItem;

        /// <summary>壳这边以为的打断状态；A 每次开轮都会把标记清掉，轮结束也跟着复位。</summary>
        private bool _interruptOn;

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

        /// <summary>把排队文本放回输入框编辑，发送按钮变成「保存」。</summary>
        private void BeginEdit(PendingItem item)
        {
            if (item == null || !_queue.Items.Contains(item)) return;
            _editing = item;
            // 编辑期间先搁置：本轮结束也不会被自动发出去，保存后才重新入列
            _queue.Hold(item);
            _txtInput.Text = item.Text;
            _txtInput.SelectionStart = _txtInput.Text.Length;
            _txtInput.Focus();
            UpdateSendButton();
        }

        /// <summary>当前轮结束后调用：优先「立即」，其次按队列顺序。</summary>
        private void DrainQueue()
        {
            if (IsDisposed || _running) return;

            var batch = _queue.TakeBatch();
            if (batch.Count == 0) return;
            _pending.Sync();
            string merged = batch.Count == 1
                ? batch[0].Text
                : string.Join("\n\n", batch.Select((b, i) => $"{i + 1}. {b.Text}"));
            // 整批都是宿主拼的（不是用户敲的）：界面上折成一行、淡黄底（与 LoopView.DrainQueue 同构）
            _noticeBatch = batch.All(b => b.Auto);
            _noticeKind = _noticeBatch ? batch[0].Tag : null;
            var files = batch.SelectMany(b => b.Attachments ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            SendTask(batch[0].Tag, merged, files.Count > 0 ? files : null);
        }

        /// <summary>
        /// 宿主自己写的一条提示（问题账本起的处理/分诊会话、Harness 辅助配置）：空闲直接开跑，
        /// 运行中排队；界面按「宿主提示」折成一行、淡黄底，不冒充用户输入。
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
            // 已「停止」的会话不因宿主提示自己动起来（与 A 的 EnqueueAuto 同口径）：只排队
            _queue.Add(text, string.IsNullOrWhiteSpace(kind) ? "host" : kind, PendingMode.AfterTurn, null, auto: true);
            _pending.Sync();
            DrainQueue();
        }

        private void SetMode(string tag) => _mode = string.IsNullOrWhiteSpace(tag) ? "task" : tag;

        private void OnModelChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling || _initializing) return;
            if (_selModel.SelectedValue is not string id || string.IsNullOrWhiteSpace(id)) return;
            // 运行中改了也照收：下一轮用它（轮内不拉回，见 ApplySnapshot）
            _model = id;
            UpdateContext(_ctxTokens);   // 换了模型上下文上限也变了，标签要跟着刷新
            UpdateAttachments();         // 附件上限按模型类别算，换模型要跟着变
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
            _imageOpen = !_imageOpen;
            _btnImage.Toggle = _imageOpen;
            _btnImage.Invalidate(); // AntdUI 改 Toggle 不重绘，无文本的图标按钮会停在空白态
            _selImage.Visible = _imageOpen && _selImage.Items.Count > 0;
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
            Persist(s => s.ReasoningEffort = _effort);
        }

        private void Persist(Action<AppSettings> apply)
        {
            try
            {
                var settings = _settings();
                apply(settings);
                settings.Save();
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
                BeginInvoke(new Action(FillModels));
                return;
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

            // 后台还在起服务/拉目录时补几拍重填，用户不用自己再点一次
            PluginRefill.WhenReady(this, FillModels);
        }

        /// <summary>生图模型下拉按「只看免费」重填；程序性恢复参数时模型侧走 Select，生图侧单独调这里。</summary>
        private void FillImages()
        {
            if (IsDisposed) return;
            _fillingImages = true;
            try
            {
                var images = ModelChoices.Images(_settings(), _picker.OnlyFree);
                _selImage.Items.Clear();
                foreach (var image in images)
                    _selImage.Items.Add(new AntdUI.SelectItem(image.Name ?? image.Id) { Tag = image.Id });
                _btnImage.Visible = images.Count > 0;
                _selImage.Visible = images.Count > 0 && _imageOpen;
                if (string.IsNullOrWhiteSpace(_imageModel) || images.All(m => m.Id != _imageModel))
                    _imageModel = images.FirstOrDefault()?.Id ?? "";
                _selImage.SelectedValue = _imageModel;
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
            _lblDCtx.Text = Localization.T("Context") + ": " + (tokens.HasValue ? tokens.Value.ToString("N0") + "/" : "—");
            _fillingContext = true;
            try { DetailRows.ShowContext(_selDCtx, limit); }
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

        private static string CleanAnswer(string text, string finishReason = null)
        {
            string raw = text ?? "";
            string clean = LlmTextSanitizer.StripSafetyLines(raw).Trim();
            if (clean.Length > 0) return clean;

            bool blocked = finishReason != null
                && (finishReason.Contains("content_filter", StringComparison.OrdinalIgnoreCase)
                    || finishReason.Contains("refusal", StringComparison.OrdinalIgnoreCase)
                    || finishReason.Contains("blocked", StringComparison.OrdinalIgnoreCase));
            string head = blocked
                ? Localization.T("EmptyBlocked")
                : LlmTextSanitizer.IsSafetyOnly(raw)
                    ? Localization.T("EmptySafetyOnly")
                    : Localization.T("EmptyNoBody");
            if (raw.Trim().Length == 0) return head;

            string detail = raw.Trim();
            if (detail.Length > 800) detail = detail[..800] + "…";
            return head + "\n\n" + Localization.T("RawResponse") + "\n```\n" + detail + "\n```";
        }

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
            if (notice)
            {
                attachments = null;
                fromComposer = false;
                if (string.IsNullOrWhiteSpace(text)) return;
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
            if ((baseUrl.Length == 0 && !DshAcpHub.IsDsh(model)) || model.Length == 0)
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

                snapshot = await client.SendAsync(Session.Id, tag, text, ct, _imageModel, paths: saved,
                    context: MentionPicker.Context(text, MentionTargets(), MentionTurns(workspace)),
                    noticeKind: notice ? noticeKind ?? "host" : null);
                if (snapshot == null) throw new InvalidOperationException("Worker 上找不到这个会话");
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
                var final = await client.GetAsync(Session.Id);
                if (final != null)
                {
                    snapshot = final;
                    ApplySnapshot(final);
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
                        : CleanAnswer(raw, remoteTurn?.FinishReason);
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

            // 还有后台命令在跑就不弹「任务完成」：那只是本轮收尾，会话还在等回调（2026-12-01 用户反馈）
            if (outcome == "ok" && (snapshot?.Waiting ?? Session.Waiting) == 0)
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
            // 正常收尾就是轮后：上一轮「停止」留下的暂停不该再挡住队列
            if (outcome is "ok" or "budget") _queue.Paused = false;
            // 失败轮不续发队列：等新的输入（用户或自愈的「继续」）激活会话后，队列才按规则继续
            if (outcome != "error" && !IsDisposed && IsHandleCreated) BeginInvoke(new Action(DrainQueue));
            // 队列行「立即发送」顶替了这一轮：停稳后把那条消息发出去（失败轮不发，与失败轮不续发队列同一口径）
            if (_sendNowItem != null && outcome != "error" && !IsDisposed && IsHandleCreated)
                BeginInvoke(new Action(() => SendSingle(_sendNowItem)));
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
                // 轮询断了不算这一轮失败：下一拍 SyncFromWorker 发现还在跑会重新接上
                AppLog.Warn("跟随外部轮次失败：" + ex.Message);
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_cts, cts)) _cts = null;
            }

            await FinishRunAsync(client, workspace, snapshot, failure);
        }

        /// <summary>把 A 的快照映射到本地对话：新轮次建 turn，已有的更新正文/工具行/思考区。</summary>
        private void ApplySnapshot(WorkerSessionSnapshot snapshot)
        {
            if (snapshot == null) return;
            // 版本没动 = 与上次完全一样：整条映射都可以省掉（流式期间每 250ms 来一次）
            if (snapshot.Revision > 0)
            {
                if (snapshot.Revision == _snapshotRevision) return;
                _snapshotRevision = snapshot.Revision;
            }

            // A 首轮收尾后自动起标题并写回索引（Web/Puppet 建的会话没有壳）：本地还没有标题时跟上，
            // 已有的（用户改的或手动总结的）不动，免得 A 内存里的旧值把人改的标题顶回去
            string indexTitle = snapshot.Title ?? "";
            if (!Session.ManualTitle && string.IsNullOrEmpty(Session.CustomTitle) && indexTitle.Length > 0)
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

            // 只在真的卡在限流等待里才换标签：等待一结束（请求已经发出）就回「工作中…」，
            // 下次再被打满才又变「限流中…」。跳过限流只是提前放行，不该让标签一直挂着。
            bool throttleActive = snapshot.ThrottleWaiting;
            _chat.SetThinkingThrottle(throttleActive,
                throttleActive
                    ? ThrottleStatus.Hint(snapshot.ThrottleWaiting, snapshot.ThrottlePerMinute,
                        snapshot.ThrottleRemaining, snapshot.ThrottleSkipSeconds)
                    : null);

            bool structure = false;
            // 宿主消息（压缩进度等）没有用户消息：A 从对话文件重开会话时会把它们读成空 user 的轮次，
            // 两侧都按「不是一轮对话」跳过，别让远端轮次与本地轮次错位（撤回后补回/重复）
            var turns = snapshot.Turns.Where(t => !string.IsNullOrEmpty(t.User)).ToList();
            var local = Session.Book.Turns.Where(t => t.User != null).ToList();
            while (local.Count < turns.Count)
            {
                var remote = turns[local.Count];
                var added = new ChatTurn
                {
                    User = string.IsNullOrEmpty(remote.User) ? null : new ChatMessage("user", remote.User),
                    Assistant = new ChatMessage("assistant", remote.Assistant ?? ""),
                    Streaming = remote.Streaming,
                    // 协作提示：界面折成一行、淡黄底（与用户敲的区分）
                    Notice = remote.Notice,
                    NoticeKind = remote.NoticeKind ?? "",
                    Notes = (remote.Notes ?? []).Select(n => new ChatNote { Text = n.Text, Kind = n.Kind }).ToList(),
                    ThinkingExpanded = _settings().ThinkingExpandedByDefault
                };
                // 宿主拼在用户消息前面的说明块（技能展开 / TCF 启用提示）：界面上单独按宿主消息显示
                if (added.User != null)
                    added.HostPrefix = OpenLoop.Core.Agent.HostPrompt.Split(added.UserText).Host;
                Session.Book.AddTurn(added);
                local.Add(added);
                if (!string.IsNullOrEmpty(remote.Checkpoint)) _turnCheckpoints[added] = remote.Checkpoint;
                structure = true;
            }

            for (int i = 0; i < turns.Count; i++)
            {
                var remote = turns[i];
                var turn = local[i];
                turn.ReasoningText = remote.Reasoning ?? "";
                turn.ToolCallLines = remote.ToolLines ?? "";
                turn.ToolTraceText = remote.ToolLines ?? "";
                turn.TimelineText = remote.Timeline ?? "";
                turn.Phases.Clear();
                foreach (var phase in remote.Phases ?? [])
                    turn.Phases.Add((phase?.Step ?? 0, phase?.StepSpan ?? 0,
                        phase?.Thinking ?? "", LlmTextSanitizer.StripSafetyLines(phase?.Answer ?? "")));
                turn.ToolStepCount = remote.Steps;
                turn.ToolTotalMs = remote.Ms;
                turn.Streaming = remote.Streaming;
                // 轮内宿主消息（后台回调）：多了一条就要重建聊天区，否则回调只留在工具行里
                if (turn.Notes.Count != (remote.Notes?.Count ?? 0))
                {
                    turn.Notes = (remote.Notes ?? []).Select(n => new ChatNote { Text = n.Text, Kind = n.Kind }).ToList();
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
            var last = Session.Book.Turns.LastOrDefault();
            if (last != null) _chat.UpdateStreamingMessage(last, last.AssistantText, force: structure);
            // 详情页的模型/强度/上下文以「正在跑的那一轮实际用的」为准：中途改下拉只影响下一轮
            string activeModel = snapshot.ActiveModel ?? "";
            string activeEffort = snapshot.ActiveEffort ?? "";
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
            // 轮内不刷：用户中途选的模型留给下一轮，别被每拍的「拉回运行轮」吃掉
            if (switched) SyncPickerModel();
            if (!string.IsNullOrEmpty(snapshot.TraceDirectory)) SetTrace(snapshot.Workspace, snapshot.TraceDirectory);
            if (snapshot.ActivationVersion > 0)
                _lblDef.Text = $"def: v{snapshot.ActivationVersion} · {snapshot.FeatureCount} {Localization.T("Features")} · {snapshot.RuleCount} {Localization.T("Rules")}";

            // A 队列里 agent 自动插入的消息（协作监测汇报 / 宿主提示）：只在本机队列栏显示，不参与本机发送
            var autoNotes = new List<(string Text, int Index)>();
            var pendingTexts = snapshot.Pending ?? [];
            var pendingAuto = snapshot.PendingAuto ?? [];
            var pendingNotice = snapshot.PendingNotice ?? [];
            for (int i = 0; i < pendingTexts.Count; i++)
                if ((i < pendingAuto.Count && pendingAuto[i])
                    || (i < pendingNotice.Count && !string.IsNullOrWhiteSpace(pendingNotice[i])))
                    autoNotes.Add((pendingTexts[i], i));
            _pending.SetAgentNotes(autoNotes);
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

        private void Notify(string title, string text, bool error = false)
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

            // 这几个是磁盘读（账本、考核题、草稿、报告各一次）：别放在界面线程上，一轮结束会连刷几次
            _ = Task.Run(() =>
            {
                string def, tasks, tip = null;
                int drafts = 0, reports = 0;
                try
                {
                    var ledger = Ledger.Open(workspace);
                    var current = ledger.Activations().LastOrDefault();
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
                    tasks = tasksLabel + $": {TaskSet.Load(ledger.EvalDir).Tasks.Count} {tasksUnit}  ›";
                    tip = Localization.T("LedgerTasksTip") + "\n" + Path.Combine(ledger.EvalDir, "tasks");
                    drafts = TaskDrafts.PendingCount(workspace);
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

        private void OnShowDefinitions(object sender, EventArgs e)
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
                var current = ledger.Current;
                if (current == null)
                {
                    Notify(Localization.T("暂无激活集"), Localization.T("先运行一次，账本初始化后再看。"), error: true);
                    return;
                }

                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var active = current.Features.Select(r => r?.Id).Where(id => id != null).ToHashSet(StringComparer.Ordinal);
                var sb = new StringBuilder();
                sb.AppendLine($"当前版本 v{current.Version} · {current.At} · {current.By}");
                if (!string.IsNullOrWhiteSpace(current.Note)) sb.AppendLine(current.Note);
                sb.AppendLine();
                sb.AppendLine(string.Format(Localization.T("ActiveSetEnabled"), current.Features.Count));
                foreach (var reference in current.Features)
                {
                    if (reference?.Id == null) continue;
                    features.TryGetValue(reference.Id, out var feature);
                    sb.AppendLine();
                    sb.AppendLine($"[{feature?.Kind ?? "?"}] {reference.Id}");
                    if (!string.IsNullOrWhiteSpace(feature?.Problem))
                        sb.AppendLine("  " + Localization.T("FeatureProblem") + feature.Problem);
                    string payload = PayloadText(feature);
                    if (!string.IsNullOrWhiteSpace(payload))
                        sb.AppendLine("  " + Localization.T("FeaturePayload") + payload);
                    if (reference.Params is { Count: > 0 })
                        sb.AppendLine("  " + Localization.T("FeatureParams") + string.Join(", ",
                            reference.Params.Select(p => $"{p.Key}={p.Value}")));
                }

                var dormant = features.Values
                    .Where(f => !active.Contains(f.Id))
                    .OrderBy(f => f.Id, StringComparer.Ordinal)
                    .ToList();
                if (dormant.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format(Localization.T("ActiveSetDormant"), dormant.Count));
                    foreach (var feature in dormant)
                        sb.AppendLine($"[{feature.Kind}] {feature.Id}");
                }

                ShowText(Localization.T("FeaturesTitle"), sb.ToString());
            }
            catch (Exception ex)
            {
                AppLog.Error("读取特征失败", ex);
                Notify(Localization.T("读取失败"), ex.Message, error: true);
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
                var tasks = TaskSet.Load(ledger.EvalDir);
                var sb = new StringBuilder();
                sb.AppendLine(Localization.T("EvalTasksDir") + Path.Combine(ledger.EvalDir, "tasks"));
                sb.AppendLine(string.Format(Localization.T("EvalTaskCount"), tasks.Tasks.Count));
                foreach (var task in tasks.Tasks)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format(Localization.T("EvalTaskLine"), task.Id, task.Source, task.Checks.Count));
                    if (!string.IsNullOrWhiteSpace(task.Problem)) sb.AppendLine(task.Problem);
                    if (!string.IsNullOrWhiteSpace(task.Prompt)) sb.AppendLine(Localization.T("EvalTaskPrompt") + task.Prompt);
                }

                ShowText(Localization.T("EvalTasksTitle"), sb.ToString());
            }
            catch (Exception ex)
            {
                AppLog.Error("读取考核题失败", ex);
                Notify(Localization.T("读取失败"), ex.Message, error: true);
            }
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

        private void OnOpenDrafts(object sender, EventArgs e)
        {
            string workspace = Session.Workspace.Trim();
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            using var form = new TaskDraftsForm(workspace, SmokeBaselineAsync);
            form.Changed += RefreshLedgerInfo;
            form.ShowDialog(FindForm());
            RefreshLedgerInfo();
        }

        private void OnEditPrompt(object sender, EventArgs e) => OpenTarget(TargetSpec.PromptKind);

        private void OnEditAgents(object sender, EventArgs e) => OpenTarget(TargetSpec.AgentsKind);

        /// <summary>「Harness 配置」：打开本工作区的配置窗体（技能 / 规则 / 限制 / 护栏）。</summary>
        private void OnWorkspaceConfig(object sender, EventArgs e)
        {
            string workspace = Session?.Workspace?.Trim() ?? "";
            WorkspaceHarnessForm.Open(FindForm(), workspace, HarnessObjects.Skill, AskHarnessAssist);
            RefreshLedgerInfo();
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
            form.ShowDialog(FindForm());
            RefreshLedgerInfo();
        }

        /// <summary>在某题上跑一次现役版本，判断题目是否有区分度（通过=可能过于简单）。</summary>
        private async Task<string> SmokeBaselineAsync(EvalTask task, CancellationToken ct)
        {
            string workspace = Session.Workspace.Trim();
            var settings = _settings();
            string model = _model?.Trim() ?? "";
            var (baseUrl, _) = settings.EndpointFor(model);
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
                return Localization.T("BaselineNoEndpoint");

            var ledger = Ledger.Open(workspace);
            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            var activation = ledger.Current;
            if (activation == null) return Localization.T("BaselineNoActivation");

            var runner = new AgentTaskRunner(
                _ => Reasoners.Create(settings, model, _effort, workspace),
                features, workspace, ledger.EvalDir, AppSettings.GlobalAgentsPath,
                globalSkillsPath: AppSettings.GlobalSkillsPath,
                contextLimit: ModelChoices.ContextLimit(model, settings));
            var outcome = await runner.RunAsync(task, activation, ct);
            return outcome.Passed
                ? Localization.T("BaselinePassed")
                : Localization.T("BaselineFailed");
        }

        /// <summary>「Harness问题」「问题分诊」「源码问题」：打开账本窗口并直接落到对应页签（findings 分诊与源码处理与评测模式无关）。</summary>
        private void OnEvolve(object sender, EventArgs e) => OpenLedger(LedgerForm.TabHarness);

        private void OnOpenLedgerTab(object sender, EventArgs e)
        {
            if (sender == _btnTriage) OpenLedger(LedgerForm.TabUnknown);
            else if (sender == _btnSourceFindings) OpenLedger(LedgerForm.TabSource);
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

            var form = new LedgerForm();
            form.Initialize(workspace, _settings, () => _model?.Trim() ?? "", () => _effort ?? "", Notify, initialTab);
            form.FormClosed += (_, _) => RefreshLedgerInfo();
            form.Show(FindForm());
        }

        private async void OnRollback(object sender, EventArgs e)
        {
            string workspace = Session.Workspace.Trim();
            if (!Directory.Exists(workspace))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            int currentVersion;
            try
            {
                var current = Ledger.Open(workspace).Current;
                if (current == null || current.Version <= 1)
                {
                    Notify(Localization.T("没有更早的版本"), Localization.T("当前已是最早版本。"));
                    return;
                }
                currentVersion = current.Version;
            }
            catch (Exception ex)
            {
                Notify(Localization.T("读取账本失败"), ex.Message, error: true);
                return;
            }

            int target = currentVersion - 1;
            if (MessageBox.Show(FindForm(),
                    string.Format(Localization.T("RollbackAsk"), target, currentVersion + 1),
                    Localization.T("回滚"), MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;

            try
            {
                var version = await Loop.RollbackAsync(workspace, target);
                RefreshLedgerInfo();
                _lblStatus.Text = Localization.T("Status") + string.Format(Localization.T("RolledBackTo"), target, version);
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
            if (!running) _interruptOn = false;   // A 侧开下一轮会自己清标记
            else SyncInterrupt();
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

        private void CopyTurns(IReadOnlyList<ChatTurn> turns)
        {
            string text = string.Join("\n\n", turns.Select(t =>
            {
                string user = t.UserText?.Trim() ?? "";
                string ai = t.AssistantText?.Trim() ?? "";
                return (user.Length == 0 ? "" : Localization.T("用户：") + "\n" + user)
                       + (ai.Length == 0 ? "" : (user.Length == 0 ? "" : "\n\n") + "AI：\n" + ai);
            }).Where(block => block.Length > 0));
            if (text.Length == 0) return;
            try { Clipboard.SetText(text); } catch { }
            Notify(Localization.T("已复制"), string.Format(Localization.T("CopiedTurns"), turns.Count));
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
            ChatStore.Save(Session.Workspace, Session.Book.Turns, Session.Id);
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
            ChatStore.Save(Session.Workspace, Session.Book.Turns, Session.Id, _model, _effort);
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

        /// <summary>平铺视图方块队列栏的「删除」。</summary>
        internal void TileQueueRemoved(PendingItem item)
        {
            DropEdit(item);
            SyncInterrupt();
        }
    }
}
