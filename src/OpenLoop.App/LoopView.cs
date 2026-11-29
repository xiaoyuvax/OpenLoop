using System.ComponentModel;
using System.Text;
using ChatFlow;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Trace;
using OpenLoop.Service.Media;
using OpenLoop.Service.Pending;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;

namespace OpenLoop.App
{
    /// <summary>
    /// Loop 的会话视图：与 Worker 页同一套聊天界面，但提示词是「OpenLoop 自己的 Worker」角色
    /// （源码开发与迭代编排），历史单独存（ChatStore kind="loop"）。
    /// </summary>
    public partial class LoopView : UserControl
    {
        private readonly ChatTurnBook _book = new();

        /// <summary>每轮开始前的 git 快照，供「撤回」把 Loop 写过的源码/配置还原。</summary>
        private readonly Dictionary<ChatTurn, (string Root, string Checkpoint)> _turnSnapshots = [];
        private readonly StringBuilder _streamBuffer = new();
        private Func<AppSettings> _settings;
        private CancellationTokenSource _cts;
        private string _workspace = "";
        /// <summary>/complain 的来源会话工作区（只读）；普通 Loop 页与 <see cref="_workspace"/> 相同。</summary>
        private string _sourceWorkspace = "";
        /// <summary>本地回退轮还没回调的后台命令（I 侧自己跟踪它那份）。</summary>
        private readonly List<OpenLoop.Core.Tools.Builtin.BackgroundCommand> _background = [];
        /// <summary>运行中到达的宿主消息（后台回调等）：下一个 step 边界插进当前轮，不等这一轮收尾。</summary>
        private readonly List<(string Text, string Label)> _inbox = [];
        /// <summary>已交给当前轮、还没换来下一次模型请求的宿主消息：收尾时放回队列。</summary>
        private readonly List<(string Text, string Label)> _inboxHanded = [];
        private string _sessionId = LoopRef.LegacyId;
        private string _model = "";
        private string _effort = "";
        private string _imageModel = "";
        private readonly List<string> _attachments = [];
        // 生图模型下拉默认收起，点图标按钮才展开（省工具栏宽度）
        private bool _imageOpen;
        private string _lastCost = "—";
        private int? _contextTokens;
        // 上下文占比的实时估算：本轮请求的 prompt + 已生成内容（按增量累加）
        private int _promptTokens, _liveTokens;
        private bool _running;
        /// <summary>stop source of the current turn (user-stop / shutdown / external-cancel), written into trace (F-4c02aae4).</summary>
        private string _stopSource;

        /// <summary>上一次自动总结标题（计入收尾）时的轮数：轮次结束时只在之后又聊过才再更新一次。</summary>
        private int _titleTurnCount;

        /// <summary>用户轮数：宿主消息（压缩进度之类，User 为空）不算，与 Worker 同一口径。</summary>
        private int UserTurnCount => _book.Turns.Count(t => t.User != null);
        private bool _fillingImages;
        private ModelPicker _picker;
        private bool _iterating;
        private bool _repoBusy;
        private bool _hasChanges;
        private bool _hasRollback;
        private bool _layoutReady;
        private DateTime _lastCheckpointUtc;
        /// <summary>Initialize 读出的对话条目：模型恢复 / 历史加载 / 冷启动整理共用一次文件解析。</summary>
        private List<ChatEntry> _loadedEntries;

        /// <summary>落盘队列：中途快照与收尾保存串行写，保证最后落盘的是最新那份。</summary>
        private Task _chatWrite = Task.CompletedTask;

        /// <summary>中途快照的节流间隔（账本 limit.checkpoint_interval，开轮时读一次；与 Worker 同源）。</summary>
        private TimeSpan _checkpointEvery = OpenLoop.Service.Storage.ChatHistory.DefaultCheckpointInterval;

        /// <summary>「文件」页在侧栏标签里的下标；第一次点文件路径时才加出来（-1 = 还没有）。</summary>
        private int _filePage = -1;

        /// <summary>运行中提交的文本排队（含 /complain 投递）：Enter 走「立即」插到下一步，Ctrl+Enter 等本轮返回。</summary>
        private readonly OpenLoop.Service.Pending.PendingQueue _queue = new();
        private OpenLoop.Service.Pending.PendingItem _editing;

        /// <summary>「立即」标记：当前轮在下一个 step 前收尾（进行中的工具不打断）。</summary>
        private bool _interrupt;

        /// <summary>壳最后一次告诉 I 的打断状态（null = 不知道，下次同步一律重推）；远端模式下本地标记不起作用，必须推给 I（F-95845efd）。</summary>
        private bool? _interruptOn;

        /// <summary>打断/收回按点击顺序串起来：连点「立即→等本轮」时两条请求不能反序到达，否则打断收不回来。</summary>
        private Task _interruptChain = Task.CompletedTask;

        /// <summary>用户动作计数（发消息、停、换模型、关页都会加）：免费额度自愈据此判断用户动没动过这个会话。</summary>
        private int _userEpoch;
        private bool _closed;

        /// <summary>账本归 I 所有：技能激活集从这里读，本进程不写账本。</summary>
        private OpenLoop.Service.Web.LoopApiClient _loopClient;
        private OpenLoop.Service.Web.LoopApiClient Loop => _loopClient ??= new OpenLoop.Service.Web.LoopApiClient();

        public LoopView()
        {
            InitializeComponent();
            _txtInput.VerifyKeyboard += OnComposerKeyboard;
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Busy => _running || _sideBtw.Busy;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Status => _lblStatus.Text;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Workspace => _workspace;

        /// <summary>Loop 会话 id（对话文件的 kind）；同一工作区可以有多个。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SessionId => _sessionId;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Model => _model;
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
        public int ModelOptionCount => _selModel.Items.Count;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SideTabNames => string.Join("\n",
            _sideTabs.Items.OfType<AntdUI.SegmentedItem>().Select(i => i.Text));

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

        /// <summary>只有选中的标签页持续渲染：切走暂停（Loop 轮照常写数据，切回滚到底再按最新数据重建）。
        /// 与 Worker 的 SessionView.SetActive 同一口径。</summary>
        internal void SetActive(bool active) => _chat.SuspendRendering = !active;

        /// <summary>平铺方块里点了聊天区的链接：方块放不下侧栏，宿主先把会话挂回普通标签页再走同一套分流。</summary>
        internal void OpenLinkFromTile(ChatLinkClickedEventArgs e) => OnChatLinkClicked(_chat, e);

        /// <summary>平铺方块里点了 markdown 表格标签：同上，挂回普通标签页后照常走 /loopapp 流程。</summary>
        internal void OpenTableFromTile(ChatTableAppClickedEventArgs e) => OnChatTableAppClicked(_chat, e);

        private const int BrowserPage = 5;

        /// <summary>「Harness」页在侧栏标签里的固定下标（可演进参数管理）。</summary>
        private const int HarnessPage = 2;

        /// <summary>「Puppet」页在侧栏标签里的固定下标（Action 清单，/puppet 打开）。</summary>
        private const int PuppetPage = 3;

        /// <summary>「LoopApp」页在侧栏标签里的固定下标（本工作区生成过的应用）。</summary>
        private const int LoopAppPage = 4;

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

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ComposerText
        {
            get => _txtInput.Text;
            set => _txtInput.Text = value;
        }

        /// <summary>会话语境（由宿主注入）：调查卡插到哪个会话、锚定第几轮。</summary>
        public Func<(string Id, int Turn)> SessionTarget { get; set; }

        /// <summary>壳内存里打开的会话（由宿主注入）：ReadSession 工具的数据源。</summary>
        internal Func<IReadOnlyList<Session>> Sessions { get; set; }

        /// <summary>
        /// Worker 会话的只读数据源（A 进程内存优先）：壳内 Loop 也要能读跑在 A 的 Worker 会话，
        /// 与 I 里的 LoopSessionHost 同一份实现（F-73bb7db9）。
        /// </summary>
        private OpenLoop.Service.Loop.IWorkerSessionSource WorkerSessions { get; } =
            new OpenLoop.Service.Loop.WorkerApiSessionSource();

        /// <summary>
        /// ReadSession：只放开读范围内的会话（章程 §2 的读边界照样生效），
        /// 别的项目的会话只给标题，不给内容。
        /// 协作打开时也覆盖同工作区的其他 Loop 会话（协作会话就是它们），与 Worker 的读法对齐。
        /// </summary>
        private string ReadSessions(string title, int offset, int step, int count, int steps, string query, WorkspaceScope read)
        {
            var sessions = Sessions?.Invoke() ?? [];
            // Loop 会话也在场（含已停止但窗口仍开、可续跑的）：一并列出与查找，
            // 否则 ReadSession 对 Loop 会话返回「没有找到」，表现如同被关闭（F-86e986d8）。
            var loops = (Loops?.Invoke() ?? []).Where(v => v != null && !ReferenceEquals(v, this)
                && Paths.Same(v.Workspace, _workspace)).ToList();
            var peers = _settings?.Invoke()?.EnableCollab == true
                ? (CollabPeers?.Invoke() ?? []).Where(v => v != null && !ReferenceEquals(v, this)
                    && Paths.Same(v.Workspace, _workspace)).ToList()
                : [];

            if (string.IsNullOrWhiteSpace(title))
                return SessionMemoryTool.Listing(sessions) + WorkerListing(read)
                       + (peers.Count > 0 ? "\n\n" + LoopCollabHost.Listing(peers) : "");

            var session = sessions.FirstOrDefault(s => string.Equals(s.Title, title, StringComparison.OrdinalIgnoreCase))
                ?? sessions.FirstOrDefault(s => s.Id.StartsWith(title, StringComparison.OrdinalIgnoreCase));
            if (session != null)
            {
                if (!read.TryResolve(session.Workspace, out _, out _))
                    return $"会话「{session.Title}」的工作区不在读范围，只给标题：{session.Workspace}";
                return SessionMemoryTool.Describe(session, offset, step, count, steps, query);
            }

            // 壳内存里没有它：可能是跑在 A 里、壳没打开过的 Worker 会话（/complain 的来源会话就是）。
            // A 内存优先（运行中的实时轮次），A 不在线退回对话文件（F-73bb7db9）。
            string worker = WorkerRead(title, read, offset, step, count, steps, query);
            if (worker != null) return worker;

            var peer = peers.FirstOrDefault(v => string.Equals(v.SessionId, title, StringComparison.OrdinalIgnoreCase))
                       ?? peers.FirstOrDefault(v => v.SessionId.StartsWith(title, StringComparison.OrdinalIgnoreCase))
                       ?? peers.FirstOrDefault(v => string.Equals(LoopCollabHost.PlainTitle(v), title, StringComparison.OrdinalIgnoreCase));
            if (peer == null)
                return $"没有找到会话：{title}\n" + SessionMemoryTool.Listing(sessions) + WorkerListing(read)
                       + (peers.Count > 0 ? "\n\n" + LoopCollabHost.Listing(peers) : "");
            return LoopCollabHost.Describe(peer, offset, step, count, steps, query);
        }

        /// <summary>
        /// 按 Worker 会话读（跑在 A 的会话，例如 /complain 的来源会话）：找到就返回渲染结果，没有返回 null。
        /// 读边界照样生效：不在读范围的会话只给标题。
        /// </summary>
        private string WorkerRead(string title, OpenLoop.Core.Tools.WorkspaceScope read,
            int offset, int step, int count, int steps, string query)
        {
            try
            {
                return new OpenLoop.Service.Loop.WorkerSessionReader(WorkerSessions)
                    .Read(title, workspace => read.TryResolve(workspace, out _, out _),
                        offset, step, count, steps, query);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读 Worker 会话失败（只查本进程会话）：" + ex.Message);
                return null;
            }
        }

        private string WorkerListing(OpenLoop.Core.Tools.WorkspaceScope read)
        {
            try
            {
                var rows = new OpenLoop.Service.Loop.WorkerSessionReader(WorkerSessions).Rows()
                    .Where(r => read.TryResolve(r.Workspace, out _, out _)).ToList();
                string text = OpenLoop.Service.Loop.WorkerSessionReader.Listing(rows, _ => true);
                return string.IsNullOrWhiteSpace(text) ? "" : "\n\n" + text;
            }
            catch (Exception ex)
            {
                AppLog.Warn("列 Worker 会话失败：" + ex.Message);
                return "";
            }
        }

        /// <summary>/fork：把当前 Loop 对话复制进一个新 Loop 会话，并把新请求发出去。</summary>
        internal event Action<LoopView, string, ChatTurn> ForkRequested;

        /// <summary>/new：开一个新的空 Loop 会话（沿用当前模型与强度）。</summary>
        internal event Action<LoopView, string> NewSessionRequested;

        /// <summary>/complain：把对 Loop 表现的不满交给壳新起一个 Loop 会话处理（与 Worker 同一条路径）。</summary>
        internal event Action<string> ComplaintRequested;

        /// <summary>要展开左栏（目标编辑）或右侧栏：平铺方块放不下侧栏，宿主据此挂回普通标签页。</summary>
        internal event Action NeedsFullView;

        /// <summary>标题（重新总结后）变了：宿主用它刷新标签页文本。</summary>
        internal event Action<string> TitleChanged;

        /// <summary>运行状态变了：宿主用它刷新标签页图标的颜色。</summary>
        internal event Action<LoopView> StateChanged;

        /// <summary>当前轮状态（Running=运行中，Done=上一轮正常收尾，Interrupted=停止/失败）。</summary>
        internal SessionState State { get; private set; }

        internal IReadOnlyList<ChatTurn> Turns => _book.Turns;

        /// <summary>平铺视图只读最新一轮用；与会话的 Session.Book 同形。</summary>
        internal ChatTurnBook Book => _book;

        /// <summary>
        /// 后台线程（协作监测）读轮次用：切回界面线程拍一份快照，避免与界面的增删撞车。
        /// 视图已销毁或句柄还没建时返回空表，调用方按「没有轮次」处理即可。
        /// </summary>
        internal IReadOnlyList<ChatTurn> TurnSnapshot()
        {
            if (IsDisposed) return [];
            if (!InvokeRequired) return _book.Turns.ToArray();
            try
            {
                return (IReadOnlyList<ChatTurn>)Invoke(
                    new Func<IReadOnlyList<ChatTurn>>(() => _book.Turns.ToArray()));
            }
            catch (Exception)
            {
                return [];
            }
        }

        internal void Initialize(string workspace, Func<AppSettings> settings,
            string sessionId = LoopRef.LegacyId, string sourceWorkspace = null)
        {
            _workspace = workspace ?? "";
            _sourceWorkspace = string.IsNullOrWhiteSpace(sourceWorkspace) ? _workspace : sourceWorkspace;
            _sessionId = string.IsNullOrWhiteSpace(sessionId) ? LoopRef.LegacyId : sessionId;
            _settings = settings;
            _picker = new ModelPicker(_selProvider, _selModel, _freeSwitch, _selEffort, settings);

            var current = settings();
            // 打开一个会话只解析一次对话文件（几十 MB 的 JSON 解析很贵，恢复大量标签页时尤其明显）：
            // 模型恢复、历史加载、冷启动整理共用同一份 entries。
            var entries = ChatHistory.Read(_workspace, _sessionId);
            var (savedModel, savedEffort) = ChatHistory.LastModelFrom(entries);
            // 会话按它自己上次用的模型/强度恢复（与 Worker 一致）：分叉、转交过来的会话沿用原参数，
            // 关掉标签页再打开也不会退回全局设置。没有记录时才用全局设置。
            _model = !string.IsNullOrWhiteSpace(savedModel)
                ? savedModel
                : string.IsNullOrWhiteSpace(current.Model) ? "openrouter/free" : current.Model;
            _effort = savedEffort ?? current.ReasoningEffort ?? "";
            _loadedEntries = entries;

            _picker.OnlyFree = current.OnlyFreeModels;

            FillProviders();
            // 会话恢复的模型可能属于某个提供商：提供商下拉也跟着选中它（此前一律停在「全部提供商」）。
            // 用 Select 而不是 FillModels：程序性选中要原样保留模型，不能退回该提供商的第一条。
            _model = _picker.Select(_model);
            FillImages();
            SelectEffort(_effort);
            SelectTips.Bind(_tips, _selProvider, _selModel, _selEffort);
            _tips.SetToolTip(_btnImage, Localization.T("生图模型"));
            _tips.SetToolTip(_btnAttach, Localization.T("添加附件（也可拖放或粘贴文件/图片）"));
            AttachmentsUi.EnableDrop(_inputArea, AddDroppedFiles);
            _tips.SetToolTip(_btnIterate, Localization.T("先出计划（谁升版、改了什么），确认后编译并换 A/I，最后重启壳（界面会短暂退出）"));
            _tips.SetToolTip(_btnCommit, Localization.T("提交托管仓库里的改动（工作树干净时不可用）"));
            _tips.SetToolTip(_btnPush, Localization.T("提交并推送到远端（工作树干净时不可用）"));
            _tips.SetToolTip(_btnRollback, Localization.T("把 A/I 退回上一版本，壳保持当前版本（没有上一版本时不可用）"));
            _tips.SetToolTip(_switchDOutside, Localization.T("OutsideWriteWorkspaceHint"));
            _tips.SetToolTip(_switchDSensitive, Localization.T("SensitiveWorkspaceHint"));
            SyncRepoButtons();
            _pending.Bind(_queue);
            _pending.EditRequested += BeginEdit;
            _pending.ImmediateRequested += OnImmediateRequested;
            _pending.SendNowRequested += OnQueueSendNow;
            _pending.Removed += item =>
            {
                DropEdit(item);
                // 撤回最后一条「立即」也要收回打断，否则这一轮仍会在 step 前收尾
                SyncInterrupt();
            };
            // 队列跟着会话落盘：进程被强杀也不丢已经排好的消息
            var savedQueue = PendingStore.Load(_workspace, _sessionId);
            _queue.Restore(savedQueue.Items, savedQueue.Paused);
            _queue.Changed += () => PendingStore.Save(_workspace, _sessionId, _queue);
            _pending.Sync();
            _txtInput.TextChanged += (_, _) => { UpdateSendButton(); UpdateCommandPopup(); };

            // 历史加载只做轮次投影（不重复读文件）：Initialize 开头读的那份 entries 在这里消费掉；
            // transcript 延迟回读需要文件路径，一起传下去
            _book.ReplaceAll(ChatStore.Turns(_loadedEntries, ChatHistory.PathFor(_workspace, _sessionId)), null);
            RestoreTurnCheckpoints();
            // 冷历史（小账本里最后活动早于本次壳启动）：打开时折叠区/代码块一律默认收起，降低历史渲染量
            bool cold = (LoopIndex.List().FirstOrDefault(i => LoopIndex.Match(i, _workspace, _sessionId))?.UpdatedAt
                        ?? DateTimeOffset.Now).LocalDateTime < MainForm.ProcessStart;
            _chat.ColdLoadMode = cold;
            if (cold)
                foreach (var t in _book.Turns) t.ColdLoad = true;
            ChatStore.PruneCold(_workspace, _sessionId, _model, _book.Turns, _loadedEntries);
            _loadedEntries = null;   // 只在 Initialize 用这一次，别让它挂着几十 MB 不放
            if (_book.Turns.Count > 0)
                LoopIndex.Touch(_workspace, _sessionId, _book.Turns.LastOrDefault(t => t.User != null)?.ToolStepCount);
            _chat.PlaceholderText = Localization.T("NoMessages");
            _chat.UndoRequested += OnChatUndo;
            _chat.CopyRequested += OnChatCopy;
            _chat.LinkClicked += OnChatLinkClicked;
            _chat.TableAppClicked += OnChatTableAppClicked;
            // 工具栏「操作」下拉与右键菜单的「操作」子菜单共用同一组动作
            _chat.SelectionActions = [new ChatSelectionAction("copy", Localization.T("复制")), new ChatSelectionAction("worker", Localization.T("转给 worker")), new ChatSelectionAction("delete", Localization.T("删除"))];
            _chat.SelectionActionRequested += (_, e) => RunSelectionAction(e.Key);
            _chat.SelectionModeChanged += (_, _) =>
            {
                if (_chkSelect.Checked != _chat.ShowSelection) _chkSelect.Checked = _chat.ShowSelection;
            };
            _chat.FlashInterval = SessionView.FlashIntervalMs(_workspace);   // 工具闪现区节拍（账本可演化）
            _chat.Bind(_book);
            _tips.SetToolTip(_btnSummary, Localization.T("用当前模型重新总结会话标题"));
            string savedTitle = LoopIndex.Title(_workspace, _sessionId);
            // 标题格式与 Worker 对齐（工作区文件夹名 · 内容简述），Loop 身份靠页头图标与颜色
            _lblTitle.Text = Session.ComposeTitle(_workspace, savedTitle);
            // 已有标题（历史）：末次更新只在这次之后又聊过才做；建会话时的占位标题不算
            if (LoopIndex.HasTitle(_workspace, _sessionId)) _titleTurnCount = UserTurnCount;
            else if (!string.IsNullOrWhiteSpace(savedTitle) && _book.Turns.Count > 0)
                _ = SummarizeTitleAsync(notify: false);   // 旧会话的「反馈 15:19」这类占位标题：打开时补一次
            _chat.ScrollToEnd();

            _lblStatus.TextChanged += (_, _) => ApplyDetail();
            _sideBtw.Initialize(_workspace, settings);
            _sideBtw.HostTitle = _lblTitle.Text;   // 旁路审批弹框标注来源会话
            // Harness 页：与 Worker 同一套入口，演进/回滚走 I 的 /api/loop/*
            _harness.Initialize(() => _workspace, settings, () => _model, () => _effort, Notify);
            _harness.SetBusy(_running);
            // Puppet Action 清单页：双击一行把「/puppet <action> 」填回输入框
            _puppetView.CommandRequested += command =>
            {
                _txtInput.Text = command;
                _txtInput.SelectionStart = _txtInput.Text.Length;
                _txtInput.Focus();
            };
            _puppetView.Initialize();
            // LoopApp 页：双击一行在「网页」页打开（应用的虚拟域只有壳里的 WebView 认）
            _loopAppView.Initialize(() => _workspace);
            _loopAppView.OpenRequested += slug =>
            {
                ShowBrowser();
                Browser?.LoopAppOpen(slug);
            };
            _sideBtw.ActivatePage = () => ActivatePage?.Invoke() ?? false;
            _targetPane.CloseRequested += CloseTarget;
            _harness.EditTargetRequested += OpenTarget;
            _harness.AssistRequested += page => HarnessAssistRequested?.Invoke(page);
            // 协作监测恢复：档案里有本会话发起的协作（壳重启过）就补记收尾，与 Worker 侧 ResumeCollab 同语义
            if (settings()?.EnableCollab == true)
            {
                var watch = CollabSidecar.Load(_workspace, _sessionId);
                if (watch != null && watch.Sessions.Count > 0) Collab().Resume(watch.Sessions);
            }
            ApplyDetail();
            UpdateSendButton();
            _ = RefreshRepoActionsAsync();

            ModelCatalog.Changed += OnCatalogChanged;
            Disposed += (_, _) =>
        {
            ModelCatalog.Changed -= OnCatalogChanged;
            _targetPane.Shutdown();
            _loopClient?.Dispose();
        };
        }

        /// <summary>Harness 配置窗体里点了「让Agent辅助我配置」：宿主另起一个 Loop 会话按那一页逐项改。</summary>
        internal Action<string> HarnessAssistRequested;

        private void OnSummarize(object sender, EventArgs e) => _ = SummarizeTitleAsync();

        /// <summary>
        /// 用当前模型把这段 Loop 对话总结成标题，覆盖页头并记进 loops.json。
        /// 自动触发的时机见下面各调用点（新会话开跑 5 秒那次 markTurns=false，不算已收尾）；
        /// 失败静默、不重试，点标题左侧的重算图标可手动覆盖。
        /// </summary>
        private async Task SummarizeTitleAsync(bool notify = true, bool markTurns = true)
        {
            var turns = _book.Turns;
            if (turns.Count == 0) return;

            string previous = LoopIndex.Title(_workspace, _sessionId);
            try
            {
                string title = await SessionView.AskTitleAsync(_settings(), _workspace, _model,
                    SessionView.TitleInput(turns), CancellationToken.None);
                if (title.Length == 0)
                {
                    AppLog.Warn("生成 Loop 标题：模型没有返回可用正文（轮数 " + turns.Count + "，模型 " + _model + "）");
                    return;
                }
                if (markTurns) _titleTurnCount = UserTurnCount;
                LoopIndex.Rename(_workspace, _sessionId, title);
                _lblTitle.Text = Session.ComposeTitle(_workspace, title);
                TitleChanged?.Invoke(_lblTitle.Text);
                if (notify) Notify(string.Equals(previous, title, StringComparison.Ordinal) ? Localization.T("标题未变化") : Localization.T("标题已更新"), _lblTitle.Text);
            }
            catch (Exception ex)
            {
                AppLog.Warn("生成 Loop 标题失败：" + ex.Message);
                if (notify) Notify(Localization.T("总结失败"), ex.Message, error: true);
            }
        }

        /// <summary>
        /// 新会话开跑 5 秒后补一次标题：先等主会话把首个请求发出去（否则两条会抢同一个模型），
        /// 再用这条需求起标题。失败静默、不重试。
        /// </summary>
        private async Task SummarizeStartTitleAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            if (IsDisposed || _closed || UserTurnCount == 0) return;
            if (LoopIndex.HasTitle(_workspace, _sessionId)) return;
            await SummarizeTitleAsync(notify: false, markTurns: false);
        }

        /// <summary>
        /// 会话结束时的末次标题：整段对话再总结一次（自动更新只发生在开跑 5 秒与每轮正常结束）；没活可干返回 null。
        /// 只写 loops.json、不碰控件——关窗流程会在后台线程上等它。
        /// </summary>
        internal Task TryFinalizeTitleAsync()
        {
            if (UserTurnCount <= _titleTurnCount) return null;
            string workspace = _workspace, sessionId = _sessionId, model = _model;
            string input = SessionView.TitleInput(_book.Turns);
            var settings = _settings;
            return Task.Run(async () =>
            {
                try
                {
                    string title = await SessionView.AskTitleAsync(settings(), workspace, model, input,
                        CancellationToken.None);
                    if (title.Length > 0) LoopIndex.Rename(workspace, sessionId, title);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("会话结束时总结 Loop 标题失败：" + ex.Message);
                }
            });
        }

        public void SetModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            _userEpoch++;
            _model = _picker.Select(model);
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Effort => _effort;

        public void SetEffort(string effort) => SelectEffort(effort);

        /// <summary>
        /// 宿主注入会话参数（/complain、/fork、转交、协作带过来的模型与强度）：只改本会话，
        /// 不写全局设置——沿用别人的参数不该顺手把默认模型改掉。
        /// </summary>
        internal void AdoptParameters(string model, string effort)
        {
            if (!string.IsNullOrWhiteSpace(model)) SetModel(model);
            if (effort != null) SetEffort(effort);
            ApplyDetail();
        }

        /// <summary>平铺视图方块读的排队队列：与输入框上方队列栏同一份。</summary>
        internal OpenLoop.Service.Pending.PendingQueue Queue => _queue;

        /// <summary>平铺视图方块队列栏的「编辑」：与主队列栏同一套放回输入框逻辑。</summary>
        internal void TileQueueEdit(OpenLoop.Service.Pending.PendingItem item) => BeginEdit(item);

        /// <summary>平铺视图方块队列栏的「立即/等本轮」切换。</summary>
        internal void TileQueueImmediate(OpenLoop.Service.Pending.PendingItem item) => OnImmediateRequested(item);

        /// <summary>平铺视图方块队列栏的「删除」。</summary>
        internal void TileQueueRemoved(OpenLoop.Service.Pending.PendingItem item)
        {
            DropEdit(item);
            SyncInterrupt();
        }

        /// <summary>发到 Loop：空闲直接开跑；运行中 immediate=插到下一步（软打断本轮），否则等本轮返回；只取输入框内容时 text 传 null。</summary>
        public string Send(string text = null, bool immediate = true)
        {
            if (!_running)
            {
                // 外部投递（Puppet / 别的会话）：不带输入框里的附件
                SendAsync(text, []);
                return "已发送到 Loop";
            }

            bool fromInput = text == null;
            string body = (fromInput ? _txtInput.Text : text).Trim();
            if (body.Length == 0) return "输入框为空，没有发送";
            var item = _queue.Add(body, "task", immediate ? PendingMode.NextStep : PendingMode.AfterTurn);
            _queue.Paused = false;
            if (fromInput) _txtInput.Clear();
            _pending.Sync();
            if (item != null && item.Immediate) OnImmediateRequested(item);
            return immediate ? "已插队，本轮收尾后立刻发送" : "已入队，本轮结束后发送";
        }

        /// <summary>平铺方块输入框回车：与输入框同一套分流（/命令、排队、软打断），不直接当任务发。</summary>
        internal void SubmitText(string text, bool immediate = true)
        {
            ComposerText = text;
            Submit(immediate);
        }

        /// <summary>
        /// 外部投递（/complain、协作会话派活）：空闲就立即处理，忙就排队等当前轮结束后按顺序处理。
        /// 可能在 agent 的工具线程上调用，这里负责切回界面线程。
        /// </summary>
        /// <param name="noticeKind">宿主注入的提示（如 /complain 的用户反馈）：界面按协作提示折成一行、淡黄底。</param>
        internal void Post(string text, string noticeKind = null)
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => Post(text, noticeKind))); }
                catch (InvalidOperationException) { }
                return;
            }
            _queue.Add(text, noticeKind ?? "task", auto: noticeKind != null);
            _pending.Sync();
            DrainQueue();
        }

        internal bool Running => _running;

        /// <summary>还在等回调的后台命令数（I 侧快照）：空闲时标签页与列表显示「等待回调」。</summary>
        internal int Waiting { get; set; }
        internal string Title => LoopIndex.Title(_workspace, _sessionId);

        /// <summary>宿主注入：点会话通知回到本 Loop 会话的页面（页签已关掉就重新挂上）。</summary>
        internal Func<bool> ActivatePage { get; set; }

        /// <summary>协作会话的打开方式（宿主注入）：同工作区新起一个 Loop 会话并返回视图。</summary>
        internal Func<CollabTask, LoopView> CollabOpen { get; set; }

        /// <summary>同工作区的其他 Loop 会话（宿主注入）：协作监测与读取用。</summary>
        internal Func<IReadOnlyList<LoopView>> CollabPeers { get; set; }

        /// <summary>协作会话建好后（宿主注入）：主控排第一，把这组成员摆进一个协作平铺页。</summary>
        internal Action<LoopView, IReadOnlyList<LoopView>> CollabGrouped { get; set; }

        /// <summary>全部已登记的 Loop 会话（宿主注入）：ReadSession 要能看到 Loop 会话，不再只看 Worker 会话。</summary>
        internal Func<IReadOnlyList<LoopView>> Loops { get; set; }

        private LoopCollabHost _collab;

        private LoopCollabHost Collab() => _collab ??= new LoopCollabHost(this, CollabOpen, CollabPeers, CollabGrouped);

        /// <summary>
        /// agent 自动插入一条消息（协作监测汇报）：与 Worker 侧 EnqueueAuto 同语义——
        /// 以「立即」进本会话队列并标 Auto，运行中让当前轮在下一个 step 前收尾后先发它；
        /// 队列栏用特殊底色区分；已停止（暂停）时只排队，不自己动起来。
        /// 监测循环在线程池线程上跑，这里负责切回界面线程。
        /// </summary>
        internal void EnqueueAuto(string text, string kind = "collab")
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => EnqueueAuto(text, kind))); }
                catch (InvalidOperationException) { }
                return;
            }

            _queue.Add(text, kind ?? "collab", PendingMode.NextStep, auto: true);
            _pending.Sync();
            if (_running) SyncInterrupt();
            else DrainQueue();
        }

        /// <summary>
        /// I 不可用时的本地回退轮：Shell(background=true) 交给本页盯着，结束或超时后送回本会话。
        /// 运行中直接插进当前轮（下一个 step 边界喂给模型）；空闲才按宿主提示另起一轮（与 I 侧同一套语义）。
        /// </summary>
        private void TrackBackground(OpenLoop.Core.Tools.Builtin.BackgroundCommand command)
        {
            lock (_background) _background.Add(command);
            SetWaiting();

            _ = Task.Run(async () =>
            {
                string text;
                try
                {
                    text = await command.WaitAsync();
                }
                catch (Exception ex)
                {
                    text = "【后台回调】" + command.Label + " 收尾失败：" + ex.Message;
                }

                lock (_background) _background.Remove(command);
                SetWaiting();
                Deliver(text, command.Label);
            });
        }

        /// <summary>
        /// 宿主消息的落点（与 I 侧 <c>Deliver</c> 同一口径）：正在跑就插进当前轮，否则按宿主提示另起一轮。
        /// 在界面线程判定：_running 与收尾逻辑都在界面线程上跑，判定与收尾不会交错
        /// （在工具线程上读 _running 可能读到刚过期的一拍，消息就永远等不到投递）。
        /// </summary>
        private void Deliver(string text, string label = null)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => Deliver(text, label))); }
                catch (InvalidOperationException) { }
                return;
            }

            if (_running)
            {
                lock (_inbox) _inbox.Add((text, label));
                return;
            }
            EnqueueAuto(text, "background");
        }

        /// <summary>
        /// 把待插的宿主消息交给当前轮（每个 step 边界问一次）。交出去的消息记在 _inboxHanded：
        /// 只有真正发出下一次模型请求才算送达，收尾时仍未送达的放回队列（见 <see cref="RequeueUnsentInbox"/>）。
        /// 回调行同时写进本轮的工具行（与 I/Worker 侧同一处显示），用户看得见「这一轮里插进来一条回调」。
        /// </summary>
        private List<LlmMessage> TakeInbox(ChatTurn turn)
        {
            List<(string Text, string Label)> texts;
            lock (_inbox)
            {
                if (_inbox.Count == 0) return null;
                texts = _inbox.ToList();
                _inbox.Clear();
                _inboxHanded.AddRange(texts);
            }

            RunOnUi(() =>
            {
                foreach (var (text, _) in texts)
                {
                    string line = BackgroundLine(text);
                    turn.ToolCallLines = string.IsNullOrEmpty(turn.ToolCallLines)
                        ? line
                        : turn.ToolCallLines + "\n" + line;
                    turn.ToolTraceText = turn.ToolCallLines;
                    turn.ToolsFinished();
                }
                RefreshChat();
            });
            return texts.Select(t => new LlmMessage("user", t.Text) { BackgroundLabel = t.Label }).ToList();
        }

        /// <summary>宿主消息在工具行里的一行摘要：首行（【后台回调】label）+ 结果行，去掉输出尾部。</summary>
        private static string BackgroundLine(string text)
        {
            var lines = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string head = lines.Length > 0 ? lines[0].TrimEnd('\r') : "【后台回调】";
            string status = lines.Length > 1 ? lines[1].TrimEnd('\r') : "";
            return status.Length == 0 ? head : head + " · " + status;
        }

        /// <summary>
        /// 收尾时把还没送出去的宿主消息放回队列：本轮已结束，不能再插回这一轮；
        /// 既包括「已交给本轮、但没来得及换来下一次请求」的，也包括刚落到 Inbox 还没被取走的
        /// （回调线程可能在收尾前一刻才看到 Running）。
        /// </summary>
        private void RequeueUnsentInbox()
        {
            lock (_inbox)
            {
                var texts = new List<(string Text, string Label)>(_inboxHanded.Count + _inbox.Count);
                texts.AddRange(_inboxHanded);
                texts.AddRange(_inbox);
                _inboxHanded.Clear();
                _inbox.Clear();
                foreach (var (text, _) in texts)
                    _queue.Add(text, "background", PendingMode.AfterTurn, auto: true);
            }
            _pending.Sync();
        }

        /// <summary>等待数变化要刷新标签页图标（StateChanged 的订阅者会重画图标与列表）。</summary>
        private void SetWaiting()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(SetWaiting)); }
                catch (InvalidOperationException) { }
                return;
            }

            int count;
            lock (_background) count = _background.Count;
            if (Waiting == count) return;
            Waiting = count;
            StateChanged?.Invoke(this);
        }

        /// <summary>当前轮结束后调用：优先「立即」，其次按入队顺序。</summary>
        private void DrainQueue()
        {
            if (IsDisposed || _running) return;

            var batch = _queue.TakeBatch();
            if (batch.Count == 0) return;
            _pending.Sync();
            string merged = batch.Count == 1
                ? batch[0].Text
                : string.Join("\n\n", batch.Select((b, i) => $"{i + 1}. {b.Text}"));
            // 整批都是 agent 自动塞的（协作提示 / 私信 / Puppet 动作）：记下来，界面上折成一行、淡黄底
            _noticeBatch = batch.All(b => b.Auto);
            _noticeKind = _noticeBatch ? batch[0].Tag : null;
            var files = batch.SelectMany(b => b.Attachments ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // 只带这一批自己的附件：传 null 会被 SendAsync 当成「取输入框里的附件」，宿主消息就会捎上用户的附件
            SendAsync(merged, files);
        }

        /// <summary>停止当前轮，并暂停自动续跑（队列保留），与 Worker 一致。</summary>
        public void Stop()
        {
            _userEpoch++;
            _stopSource = "user-stop";
            _queue.Paused = true;
            // 远端模式：转投 API 硬停 I 侧轮次，同时取消本地轮询循环（cursors/轮询 token 不留悬空）
            if (_remoteMode) { StopRemote(); return; }
            _cts?.Cancel();
        }

        public void Shutdown()
        {
            _userEpoch++;
            _stopSource = "shutdown";
            _closed = true;
            _cts?.Cancel();
            _collab?.Stop();
            OpenLoop.Service.Web.SessionBoard.Leaving(BoardId(), LastWords(), remote: true);
            _sideBtw.Shutdown();
            CloseBrowserPage();
            SaveLoopChat();
            // 最后那份写盘在后台：等它落地再返回，否则关窗/删除会把刚写的文件丢掉或复活已删的会话
            _chatWrite.Wait(TimeSpan.FromSeconds(5));
        }

        /// <summary>崩溃兜底：不管节流间隔，立刻把当前轮次落一次并等写盘落地（异常退出路径调用）。</summary>
        internal void FlushNow()
        {
            if (_book.Turns.Count == 0) return;
            SaveLoopChat();
            _chatWrite.Wait(TimeSpan.FromSeconds(3));
        }

        /// <summary>留言板身份（I-会话id）：壳按它把别的会话的私信投进本会话队列。</summary>
        internal string BoardIdValue => BoardId();

        /// <summary>留言板身份与 Worker 一致（A-会话id / I-会话id）：剥掉 "loop-" 前缀，与 LoopSessionHost 同一份逻辑。</summary>
        private string BoardId() => AgentIdentity.IdForLoop(_sessionId, _workspace);

        private string LastWords()
        {
            var last = _book.Turns.LastOrDefault(t => t.User != null);
            if (last?.Streaming == true) return Localization.T("（Loop 会话被关闭，任务未完成）");
            return string.IsNullOrWhiteSpace(last?.AssistantText) ? Localization.T("（Loop 会话结束）") : last.AssistantText;
        }

        /// <summary>免费额度自愈读的用户动作计数；这个 Loop 页已关/已销毁返回 null（自愈据此收工）。</summary>
        private int? UserEpochOf() => _closed || IsDisposed ? null : _userEpoch;

        /// <summary>对话正文按「工作区|会话 id」存；顺带把项目记进 Loop 索引，供 [Loop] 页列出。</summary>
        private void SaveLoopChat()
        {
            // 一句都没聊过：关窗不该把空会话留在列表里
            if (_book.Turns.Count == 0)
            {
                _chatWrite.Wait(TimeSpan.FromSeconds(3));
                ChatStore.Delete(_workspace, _sessionId);
                LoopIndex.Remove(_workspace, _sessionId);
                return;
            }
            _lastCheckpointUtc = DateTime.UtcNow;
            var saveWatch = Environment.TickCount64;
            // UI 线程只取轮次引用（浅快照）：transcript 回读与 JSON 序列化都在后台做。
            // 回读以前在 UI 线程逐轮触发整份文件解析（几十 MB × N 轮），是「保存时整块界面冻住」的来源。
            var turns = _book.Turns.ToList();
            // 步数取「上一轮」与「正在跑的这轮」的较大者，与 Worker 的 Persist 同口径
            int steps = Math.Max(_book.Turns.LastOrDefault()?.ToolStepCount ?? 0,
                _book.Turns.Count > 1 ? _book.Turns[^2].ToolStepCount : 0);
            string workspace = _workspace, sessionId = _sessionId, model = _model, effort = _effort;
            // 撤回快照在 UI 线程拍成只读副本：_turnSnapshots 是界面字典，后台写盘线程不能碰（F-d0622b16）
            var checkpoints = new Dictionary<ChatTurn, string>();
            foreach (var t in turns)
                checkpoints[t] = _turnSnapshots.TryGetValue(t, out var cp) ? cp.Checkpoint : ChatStore.Checkpoint(t);
            // 索引文件很小，留在 UI 线程写（它没有跨线程锁，别和界面的改名/删除抢读-改-写）
            LoopIndex.Touch(workspace, sessionId, steps);
            _chatWrite = _chatWrite.ContinueWith(_ =>
            {
                // 批量预热：同一份对话文件只解析一遍，后面逐轮取 transcript 就不再各解析一遍
                ChatStore.WarmTranscripts(turns);
                var snapshot = turns.Select(t => (Turn: t, Transcript: ChatStore.Transcript(t))).ToList();
                OpenLoop.Service.Storage.ChatHistory.Write(workspace, sessionId,
                    ChatStore.EntriesFromSnapshot(snapshot, model, effort,
                        t => checkpoints.TryGetValue(t, out var cp) ? cp : null));
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            var saveMs = Environment.TickCount64 - saveWatch;
            if (saveMs > 1000) OpenLoop.Service.Logging.AppLog.Warn($"[UI 卡顿] SaveLoopChat 快照排队 {saveMs} ms（含 _chatWrite 等待）");
        }

        /// <summary>
        /// 流式期间的中途快照：整轮要跑十几二十分钟，只在收尾落盘的话中途崩溃就整段丢失。
        /// 节流间隔与 Worker 同源（账本 limit.checkpoint_interval，开轮时读一次）：
        /// 对话文件可能几十 MB，每一步都写会拖慢界面。
        /// </summary>
        private void CheckpointLoopChat()
        {
            if (_book.Turns.Count == 0) return;
            if (DateTime.UtcNow - _lastCheckpointUtc < _checkpointEvery) return;
            SaveLoopChat();
        }

        /// <summary>
        /// 打开会话时把每轮的撤回快照 sha 装回内存：以前只在进程内字典里，壳重启后旧轮就撤不回了（F-d0622b16）。
        /// 快照 sha 由 <see cref="ChatStore.Turns"/> 从落盘条目挂回轮次，这里只是搬进撤回用的字典。
        /// </summary>
        private void RestoreTurnCheckpoints()
        {
            string root = OpenLoop.Service.Source.LoopScope.SourceRoot;
            if (string.IsNullOrWhiteSpace(root)) return;
            foreach (var turn in _book.Turns)
            {
                string checkpoint = ChatStore.Checkpoint(turn);
                if (!string.IsNullOrWhiteSpace(checkpoint)) _turnSnapshots[turn] = (root, checkpoint);
            }
        }

        private void OnViewLoad(object sender, EventArgs e)
        {
            if (_book.Turns.Count > 0) _chat.ScrollToEnd();
            BeginInvoke(new Action(ApplyLayout));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_layoutReady) ApplyLayout();
            ApplyTargetLayout();
            if (_cmdPopup.IsOpen) _cmdPopup.PlaceAbove(_inputArea);
        }

        private async void SendAsync(string text = null, IReadOnlyList<string> files = null)
        {
            if (_running) return;
            _userEpoch++;

            bool fromInput = text == null;
            text = (fromInput ? _txtInput.Text : text).Trim();
            bool fromComposer = files == null;
            var pendingFiles = (files ?? _attachments).ToList();
            if (text.Length == 0 && pendingFiles.Count == 0) return;
            bool notice = _noticeBatch;
            string noticeKind = _noticeKind;
            _noticeBatch = false;
            _noticeKind = null;
            // 宿主消息与用户消息完全分开：附件绝不跟随宿主消息发出（与 A 侧同一口径）
            if (notice)
            {
                pendingFiles.Clear();
                fromComposer = false;
            }

            // 远端模式：轮次循环跑在 I（LoopSessionHost），壳只是轮询视图（LoopView.Remote.cs）。
            // ping 短超时探测，I 不可达回落本地运行时（SendLocalAsync），过渡期两套并存。
            SendRemoteOrLocalAsync(text, fromInput, notice, noticeKind, pendingFiles, fromComposer);
        }

        /// <summary>远端发送的 async 包装：先 ping（短超时），不通就回落本地运行时。</summary>
        private async void SendRemoteOrLocalAsync(string text, bool fromInput, bool notice, string noticeKind,
            List<string> pendingFiles, bool fromComposer)
        {
            if (!await RemoteAvailableAsync())
            {
                // I 不可达：这一轮在壳里跑，本地 _interrupt 才起作用；远端标记必须复位，
                // 否则 SyncInterrupt 会把打断推给一个并没有在跑这一轮的 I
                _remoteMode = false;
                _interruptOn = null;
                SendLocalAsync(text, fromInput, notice, noticeKind, pendingFiles, fromComposer);
                return;
            }
            SendRemoteAsync(notice ? noticeKind ?? "host" : "task", text, pendingFiles.ToList(),
                fromComposer, immediate: _queue.AnyImmediate, noticeKind: notice ? noticeKind : null);
        }

        /// <summary>本地运行时的发送主体（原 SendAsync 830 行起的路径，原样保留）。</summary>
        private async void SendLocalAsync(string text, bool fromInput, bool notice, string noticeKind,
            List<string> pendingFiles, bool fromComposer)
        {
            var settings = _settings();
            if (!Directory.Exists(_workspace))
            {
                Notify(Localization.T("项目不可用"), Localization.T("工作区目录不存在：") + _workspace, error: true);
                return;
            }

            // 附件在本机直接复制进工作区：不走 base64，几十 MB 的录屏与 APK 也能发
            var saved = Attachments.SaveFiles(_workspace, _sessionId, pendingFiles,
                MediaModels.AttachmentLimit(_model), out string attachmentError);
            if (saved == null)
            {
                Notify(Localization.T("附件不可用"), attachmentError, error: true);
                return;
            }
            if (saved.Count > 0)
            {
                string block = Attachments.Describe(saved);
                text = text.Length == 0 ? block : text + "\n\n" + block;
                if (fromComposer)
                {
                    _attachments.Clear();
                    UpdateAttachments();
                }
            }

            string model = _model?.Trim() ?? "";
            var (baseUrl, _) = settings.EndpointFor(model);
            baseUrl = baseUrl?.Trim() ?? "";
            if (baseUrl.Length == 0 || model.Length == 0)
            {
                Notify(Localization.T("缺少配置"), Localization.T("请先在设置里填写接口地址、模型。"), error: true);
                return;
            }

            // 本会话在留言板上的身份（I-会话id，登记在 @I）：提示词、技能与 Puppet 工具都靠它识别自己。
            using var identity = AgentIdentity.Begin(BoardId(), "i", _workspace);
            OpenLoop.Service.Web.SessionBoard.Opening(
                agentId: BoardId(), role: "Loop",
                workspace: _workspace, model: model, task: text, remote: true);

            // 先把用户消息挂上并让界面画出来：技能扫描、工具注册、快照（多次 git 子进程）和 trace 都放后台，
            // 否则按下 Enter 到消息出现之间会卡好几秒。
            // 历史组装可能要回读几十 MB 的 transcript：UI 线程只拍轮次引用，读盘挪进下面的后台准备块
            var historyTurns = _book.Turns.ToList();   // 不含本轮：本轮文本随 RunAsync 单独传入

            var turn = new ChatTurn
            {
                User = new ChatMessage("user", text),
                Assistant = new ChatMessage("assistant", ""),
                Notice = notice,
                NoticeKind = noticeKind ?? "",
                Streaming = true,
                ThinkingExpanded = _settings().ThinkingExpandedByDefault
            };
            // 宿主拼在用户消息前面的说明块（技能展开 / TCF 启用提示）：界面上单独按宿主消息显示
            turn.HostPrefix = OpenLoop.Core.Agent.HostPrompt.Split(text).Host;
            _book.AddTurn(turn);
            // 用户这条要立刻画出来：首个 delta/step 之前没人刷新正文，失败轮会几分钟看不到自己发的消息
            RefreshChat();
            // 先把用户这条请求落盘（与 Worker 侧开轮即 Persist 同一口径）：整轮要跑十几二十分钟，
            // 中途崩溃时历史里至少留得下这条需求；节流间隔开轮时从账本读一次
            _checkpointEvery = OpenLoop.Service.Storage.ChatHistory.CheckpointIntervalOf(_workspace);
            SaveLoopChat();
            if (fromInput) _txtInput.Clear();
            _queue.Paused = false;   // 用户又发了一条：停止留下的暂停到此为止，本轮收尾后队列照常续发
            SetRunning(true);
            _lblStatus.Text = Localization.T("状态: 运行中");
            // 新会话：等 5 秒让主会话先跑起来，再用这条需求自动起个标题（失败静默、不重试）
            if (UserTurnCount == 1 && !LoopIndex.HasTitle(_workspace, _sessionId)) _ = SummarizeStartTitleAsync();
            await Task.Yield();
            _chat.ScrollToEnd();

            var policy = new AgentPolicy();

            // 提前建好取消令牌：准备阶段也能点「停止」，准备完会立刻按已取消处理
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _stopSource = null;   // cleared per turn: only a stop inside this turn records a source
            _sendNowPending = false;   // 每轮重置：只有这一轮内的「立即发送」才顶替它

            IReadOnlyList<SkillInfo> skills;
            IReadOnlyList<string> skillProblems;
            ToolRegistry tools;
            string root;
            string checkpoint;
            IReasoner reasoner;
            TraceWriter trace;
            List<LlmMessage> history;
            try
            {
                (skills, skillProblems, tools, root, checkpoint, reasoner, trace, history) = await Task.Run(() =>
                {
                    // 历史组装可能回读几十 MB 的 transcript：在后台做（UI 线程只拍了轮次引用 historyTurns）
                    var history = ChatStore.History(historyTurns);
                    var skillCatalog = SkillCatalog.Load(_workspace, AppSettings.GlobalSkillsPath);
                    // 与 Worker/旁路一致：策略来自当前工作区的激活集（拿不到就保持默认策略）
                    try
                    {
                        var activation = Loop.GetActivation(_workspace);
                        if (activation?.Activation != null)
                            policy = FeatureCatalog.PolicyFrom(activation.Activation, activation.Features);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("读取策略激活集失败：" + ex.Message);
                    }
                    var peers = OpenLoop.Service.Web.SessionBoard.Peers(_workspace, BoardId(), remote: true);
                    var activeSkills = BuiltinSkills.Merge(ActiveSkills(skillCatalog, out var problems),
                        peers.Select(p => p.Summary()).ToList());
                    OpenLoop.Core.Safety.ApprovalHandler approve = AskApproval;
                    // 章程 §2：Loop 只读来源会话的工作区（/complain、worker 转来）与安装/配置路径，
                    // 写只限配置/源码/安装路径
                    var (outside, _) = WorkspacePermissions.Get(_workspace);
                    var (readScope, writeScope) = OpenLoop.Service.Source.LoopScope.Create(
                        approve, sessionWorkspace: _sourceWorkspace,
                        allowOutside: settings.AllowOutsideWorkspace || settings.AutoApprove || outside);
                    var loopTools = ToolRegistry.Loop(readScope, writeScope, _workspace, approve, activeSkills,
                        OpenLoop.Service.Web.PuppetTools.For(
                            FeatureCatalog.PolicyOf(_workspace).PuppetResultLimit)
                            .Concat(ImageTools.For(_workspace, settings, _imageModel, saved))
                            // 内存会话优先：文件里的对话记录可能几十 MB，按轮读内存不受上限影响
                            .Concat([new SessionMemoryTool((title, offset, step, count, steps, query) =>
                                ReadSessions(title, offset, step, count, steps, query, readScope))])
                            // 协作：与 Worker 同一套工具，协作会话是同工作区的其他 Loop 会话。
                            // Loop 自己已有 ReadSession（已扩到能读这些会话），不再重复注册同名工具。
                            .Concat(CollabTools.For(settings.EnableCollab ? Collab() : null, _sessionId,
                                includeReadSession: false))
                            // LoopApp：与 Worker 同一份工具，owner 是本 Loop 会话
                            .Concat(OpenLoop.Service.Worker.WorkerScopeRules.LoopApp(_workspace, _sessionId)),
                        settings.WebFetchMode, FeatureCatalog.WebFetchesOf(_workspace), TrackBackground);
                    var registry = new ToolRegistry(loopTools.Tools
                        .Concat([new OpenLoop.Core.Tools.Builtin.AskUserTool(
                            _workspace, () => SessionTarget?.Invoke() ?? ("", -1))])
                        // 问题账本起的评测会话：跑候选包的一侧（真正执行在 I）
                        .Concat(OpenLoop.Service.Web.EvalTools.For(_workspace)));
                    string snapshot = Snapshots.Create(writeScope.Root, "loop");
                    if (snapshot != null) AppLog.Info("snapshot " + snapshot);
                    var created = Reasoners.Create(settings, model, _effort, writeScope.Root, approve);
                    var writer = TraceWriter.Start(_workspace, "loop", text, model);
                    return (activeSkills, problems, registry, writeScope.Root, snapshot, created, writer, history);
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("Loop 准备失败", ex);
                turn.Streaming = false;
                turn.ToolStatusText = null;
                turn.AssistantText = FailedText(ex.Message);
                _cts?.Dispose();
                _cts = null;
                // 准备阶段就失败也算这一轮结束：留言板上不能一直挂着「运行中」
                UnhookSlow();
                OpenLoop.Service.Web.SessionBoard.Finished(BoardId(), remote: true);
                SetRunning(false);
                _lblStatus.Text = Localization.T("状态: error");
                SetState(SessionState.Interrupted);
                RefreshChat();
                Notify(Localization.T("Loop 执行失败"), ex.Message, error: true);
                return;
            }

            if (checkpoint != null) _turnSnapshots[turn] = (root, checkpoint);
            trace.SkillSet(skills, skillProblems);
            trace.Message("user", text);

            _streamBuffer.Clear();
            _promptTokens = 0;
            _liveTokens = 0;
            var timeline = new RunTimeline();
            // 正文喂进时间线的进度：正文出现即分段，正文之后的思维另起一段折叠区
            int answerLen = 0;
            long lastDeltaUi = 0;
            // 把缓冲区里还没进时间线的正文补进去。250ms 节流会跳过大部分 delta，只在采样点补的话，
            // 每步正文只剩开头一两个字符（实测「现在现在现在现在现在补 `CoreCore」），工具开始前必须补一次。
            string FlushAnswer()
            {
                string snapshot;
                lock (_streamBuffer) snapshot = _streamBuffer.ToString();
                string visible = AgentToolCallParser.CutToolCallText(snapshot);
                if (visible.Length > answerLen)
                {
                    lock (timeline) timeline.Answer(visible[answerLen..]);
                    answerLen = visible.Length;
                    // 正文先进数据：标签页关掉（句柄失效）时界面更新会被跳过，重开后按数据重建
                    turn.AssistantText = LlmTextSanitizer.StripSafetyLines(visible);
                }
                return visible;
            }
            Action<string> onDelta = piece =>
            {
                lock (_streamBuffer) _streamBuffer.Append(piece);
                _liveTokens += AgentContext.EstimateTokens(piece);
                // 每个 token 都整段 ToString + 清洗再投 UI，等于 O(n²)：按 250ms 合并，收尾时用最终正文重建
                long now = Environment.TickCount64;
                if (now - Interlocked.Read(ref lastDeltaUi) < 250) return;
                Interlocked.Exchange(ref lastDeltaUi, now);
                if (FlushAnswer().Length == 0) return;
                RunOnUi(() =>
                {
                    lock (timeline) SyncPhases(turn, timeline);
                    _contextTokens = _promptTokens + _liveTokens;
                    ApplyDetail();
                    _chat.UpdateStreamingMessage(turn, null);
                });
            };

            //推理通道：推理模型只吐 reasoning 时也要有内容可看
            var reasoningBuffer = new StringBuilder();
            long lastReasoningUi = 0;
            Action<string> onReasoning = piece =>
            {
                lock (reasoningBuffer) reasoningBuffer.Append(piece);
                _liveTokens += AgentContext.EstimateTokens(piece);
                lock (timeline) timeline.Thinking(piece);
                long now = Environment.TickCount64;
                if (now - Interlocked.Read(ref lastReasoningUi) < 250) return;
                Interlocked.Exchange(ref lastReasoningUi, now);
                string snapshot;
                lock (reasoningBuffer) snapshot = reasoningBuffer.ToString();
                RunOnUi(() =>
                {
                    turn.ReasoningText = snapshot;
                    lock (timeline) turn.TimelineText = timeline.Render();
                    lock (timeline) SyncPhases(turn, timeline);
                    _contextTokens = _promptTokens + _liveTokens;
                    ApplyDetail();
                    // 与 Worker 一致：正文只由 onDelta 写（已过滤协议原文），推理增量只刷新思考区
                    _chat.UpdateStreamingMessage(turn, null);
                });
            };

            // 断流整轮重发：清掉已显示的半截正文/思考，避免重发后出现两遍
            void ResetStream()
            {
                lock (_streamBuffer) _streamBuffer.Clear();
                lock (reasoningBuffer) reasoningBuffer.Clear();
                _liveTokens = 0;
                answerLen = 0;
                lock (timeline) timeline.DropThinking();
                RunOnUi(() =>
                {
                    turn.ReasoningText = "";
                    lock (timeline) turn.TimelineText = timeline.Render();
                    lock (timeline) SyncPhases(turn, timeline);
                    _chat.UpdateStreamingMessage(turn, "", true);
                    RefreshChat();
                });
            }

            // 长命令交代：Shell/技能脚本超 5 秒时把「仍在执行」写进同一个状态行
            void ShowSlow(string s) => RunOnUi(() =>
            {
                turn.ToolStatusText = string.IsNullOrEmpty(s) ? null : s;
                RefreshChat();
            });
            OpenLoop.Core.Tools.Builtin.ProcessRunner.SlowCommand += ShowSlow;
            void UnhookSlow() => OpenLoop.Core.Tools.Builtin.ProcessRunner.SlowCommand -= ShowSlow;

            // 宿主接线（与 Worker 共用 ReasonerWiring）：即时通报 → 状态行；原生工具 → trace + 步骤流。
            // 此前 Loop 漏接这两条，免费模型长等待时界面一片空白（2026-11-25 用户反馈）。
            ReasonerWiring.Attach(reasoner, new ReasonerWiring.Host
            {
                Notice = s => RunOnUi(() =>
                {
                    // 等待审批/等待响应等即时状态写进工具状态行；null = 清除
                    turn.ToolStatusText = string.IsNullOrEmpty(s) ? null : s;
                    RefreshChat();
                }),
                NativeTool = tool =>
                {
                    trace.NativeTool(tool);
                    var step = ReasonerWiring.NativeStep(tool);
                    RunOnUi(() =>
                    {
                        turn.ToolStepCount++;
                        turn.ToolTotalMs += step.DurationMs;
                        string line = step.DisplayLine;
                        turn.ToolCallLines = string.IsNullOrEmpty(turn.ToolCallLines)
                            ? line
                            : turn.ToolCallLines + "\n" + line;
                        turn.ToolTraceText = turn.ToolCallLines;
                        lock (timeline) timeline.Tool(line);
                        lock (timeline) turn.TimelineText = timeline.Render();
                        lock (timeline) SyncPhases(turn, timeline);
                        RefreshChat();
                    });
                },
                ShouldStop = () => ct.IsCancellationRequested || _interrupt
            });

            // 原生工具密集时 onStep 可能每秒十几次：Render/SyncPhases/RefreshChat 的合计量随轮次线性涨，
            // 全部直投 UI 会把队列灌满（11-25 冻结的合成因素之一）。数据实时累计，界面按 200ms 合并刷新。
            long lastStepUi = 0;
            void ApplyStepUi(AgentStepRecord s)
            {
                turn.ToolStepCount++;
                turn.ToolTotalMs += s.DurationMs;
                string line = s.DisplayLine;
                turn.ToolCallLines = string.IsNullOrEmpty(turn.ToolCallLines)
                    ? line
                    : turn.ToolCallLines + "\n" + line;
                turn.ToolTraceText = turn.ToolCallLines;
                lock (timeline) timeline.Tool(line);
                lock (timeline) turn.TimelineText = timeline.Render();
                lock (timeline) SyncPhases(turn, timeline);
                turn.ToolsFinished();
            }
            var loop = new AgentLoop(tools, reasoner, policy,
                onStep: step =>
                {
                    ApplyStepUi(step);
                    long now = Environment.TickCount64;
                    bool due = now - Interlocked.Read(ref lastStepUi) >= 200;
                    if (due) Interlocked.Exchange(ref lastStepUi, now);
                    if (due) RunOnUi(() =>
                    {
                        RefreshChat();
                        CheckpointLoopChat();
                    });
                    trace.Step(step);
                    string note = step.DisplayLine.Replace(" >> ", "");
                    if (!string.IsNullOrEmpty(step.Summary)) note += " → " + step.Summary;
                    OpenLoop.Service.Web.SessionBoard.Working(BoardId(), note, remote: true);
                },
                onToolStart: (name, args) =>
                {
                    // 本步正文先补进时间线，再清缓冲：节流窗口里的尾巴不能跟着缓冲区一起丢掉
                    FlushAnswer();
                    lock (_streamBuffer) _streamBuffer.Clear();
                    answerLen = 0;
                    string hint = AgentStepRecord.InFlightLine(name, args);
                    RunOnUi(() =>
                    {
                        lock (timeline) SyncPhases(turn, timeline);
                        turn.AssistantText = "";
                        turn.ToolStarted(hint);
                        _chat.UpdateStreamingMessage(turn, "", true);
                        RefreshChat();
                    });
                },
                confirmContinue: AskOnUi,
                skills: skills);

            // 约定按实际动手的目录（源码根）取：Loop 从 /complain 起时会话工作区是别人的项目，
            // 那份 AGENTS.md 讲的是那个项目，不是这里要维护的仓库
            string systemPrompt = loop.BuildSystemPrompt(
                LoopPrompt.Role, LoopPrompt.Rules,
                settings.UseAgentsMd
                    ? AgentsInstructions.Load(root, AppSettings.GlobalAgentsPath)
                    : null,
                root, LoopPrompt.Access,
                appendix: OpenLoop.Service.Source.LayoutGuide.Text(_workspace, root,
                    sourceWorkspace: _sourceWorkspace));
            history.Insert(0, new LlmMessage("system", systemPrompt));
            trace.SystemPrompt(systemPrompt);

            _interrupt = false;
            string outcome = "error";
            // @ 引用的会话上下文只进模型输入：界面上用户那条消息保持原样（@标题）
            string context = MentionPicker.Context(text, MentionTargets(), SessionView.MentionTurns(_workspace));
            string prompt = context.Length == 0 ? text : text + "\n\n" + context;

            try
            {
                var result = await Task.Run(
                    () => loop.RunAsync(history, prompt, ct, ModelChoices.ContextLimit(model, settings),
                        () => ct.IsCancellationRequested || _interrupt, onDelta, onReasoning, ResetStream,
                        (messages, tokens) =>
                        {
                            _promptTokens = tokens;
                            _liveTokens = 0;
                            // 这次请求确实带上了已交给本轮的宿主消息：算送达，收尾时不再放回队列
                            lock (_inbox) _inboxHanded.Clear();
                            RunOnUi(() =>
                            {
                                _contextTokens = tokens;
                                ApplyDetail();
                            });
                        },
                        () => TakeInbox(turn)),
                    ct);

                FlushAnswer();
                // 收尾原因先算：队列里的「立即」消息顶替这一轮时，下一轮紧跟着就是它，不必标「已停止」。
                outcome = result.BudgetExhausted ? "budget"
                    : result.StoppedByUser || result.StoppedByGuard ? "stopped"
                    : "ok";
                string stopSource = SoftStopSource(outcome, result.StoppedByGuard);
                turn.Superseded = stopSource is "queue-immediate" or "notice-immediate" || _sendNowPending;
                turn.Streaming = false;
                turn.ToolStatusText = null;
                lock (reasoningBuffer) turn.ReasoningText = reasoningBuffer.ToString();
                lock (timeline) turn.TimelineText = timeline.Render();
                turn.AssistantText = result.StoppedByUser && string.IsNullOrWhiteSpace(result.FinalAnswer)
                    ? (turn.Superseded ? turn.AssistantText : Localization.T("（已停止）"))
                    // 协作提示轮允许没有正文（用户只看思考区）：不补「没有产出正文」占位
                    : turn.Notice && string.IsNullOrWhiteSpace(result.FinalAnswer)
                        ? turn.AssistantText
                        : CleanAnswer(result.FinalAnswer, result.FinishReason);
                lock (timeline) timeline.FeedAnswerTail(turn.AssistantText);
                lock (timeline) SyncPhases(turn, timeline);
                ChatStore.AttachTranscript(turn, result.Transcript);
                trace.Message("assistant", turn.AssistantText);

                trace.Finish(outcome, turn.AssistantText, result.ChatCost, result.Guards, stopSource);
                _lastCost = result.ChatCost?.ToString("0.0000") ?? "—";
                _contextTokens = result.ContextTokens ?? _contextTokens;
                _lblStatus.Text = Localization.T("状态: ") + string.Format(Localization.T("StatusStepsCost"), outcome, result.Steps.Count, _lastCost);
                SetState(outcome == "ok" ? SessionState.Done : SessionState.Interrupted);
                ApplyDetail();
            }
            catch (OperationCanceledException)
            {
                outcome = "stopped";
                turn.Streaming = false;
                turn.ToolStatusText = null;
                lock (reasoningBuffer) turn.ReasoningText = reasoningBuffer.ToString();
                if (string.IsNullOrEmpty(turn.AssistantText) && !_sendNowPending)
                    turn.AssistantText = Localization.T("（已停止）");
                var stopSource = _stopSource ?? "user-stop";
                AppLog.Info($"Loop 轮被停止：{_sessionId} 来源={stopSource}");
                trace.Finish("stopped", turn.AssistantText, stopSource: stopSource);
                if (_sendNowPending) turn.Superseded = true;
                _lblStatus.Text = Localization.T("状态: stopped");
                SetState(SessionState.Interrupted);
            }
            catch (Exception ex)
            {
                AppLog.Error("Loop 会话失败", ex);
                turn.Streaming = false;
                turn.ToolStatusText = null;
                turn.AssistantText = FailedText(ex.Message);
                trace.Finish("error", turn.AssistantText);
                _lblStatus.Text = Localization.T("状态: error");
                SetState(SessionState.Interrupted);
                Notify(Localization.T("Loop 执行失败"), ex.Message, error: true);
                // 免费额度耗尽：让 ConnMan 换节点，就绪后由它回调这里给原会话发「继续」
                if (ServerNotice.IsQuotaFailure(turn.AssistantText))
                {
                    // 自愈的「继续」是宿主生成的消息：与 Worker 侧同一口径走 Post(text, "host")，
                    // 界面按宿主提示折叠显示，不当成用户自己敲的（回调在后台线程，Post 自己切 UI 线程）
                    FreeLimitRecovery.TryStart(_sessionId, model, UserEpochOf, text =>
                    {
                        if (UserEpochOf() == null) return false;
                        Post(text, "host");
                        return true;
                    }, _workspace + "|" + _sessionId);
                }
            }
            finally
            {
                trace.Dispose();
                _cts?.Dispose();
                _cts = null;
                SetRunning(false);
                // 这一轮收尾：留言板上改回空闲，同工作区后开的会话不会再把它当成「正在跑的新会话」播报。
                // 队列里还有要发的（马上开下一轮）就不归零：两边的写都是后台任务，顺序会反过来。
                UnhookSlow();
                if (outcome == "error" || IsDisposed || _queue.Count == 0)
                OpenLoop.Service.Web.SessionBoard.Finished(BoardId(), remote: true);
                RefreshChat();
                // 正常收尾：长正文从头读（流式期间已跟随到底），避免用户打开就落在末尾
                if (outcome == "ok" && !IsDisposed && IsHandleCreated)
                    BeginInvoke(new Action(() => _chat.ScrollToAnswerStart(turn)));
                SaveLoopChat();
                // 这一轮可能改过源码/配置：仓库按钮跟着刷新
                _ = RefreshRepoActionsAsync();
                // 正常结束：主题可能执行中变了，按整段对话立刻更新一次标题（与开跑 5 秒那次配对；失败静默）
                if (!IsDisposed && IsHandleCreated && outcome == "ok" && UserTurnCount > _titleTurnCount)
                    _ = SummarizeTitleAsync(notify: false);
                // 排队文本：当前轮收尾后再发，避免重入；失败轮不续发，等新的输入激活会话
                // 正常收尾就是轮后：上一轮「停止」留下的暂停不该再挡住队列；失败轮照旧等新输入
                // 页面交回数据了：这一轮就是那个 LoopApp 的任务，收尾时把网页页收起来
                CollapseBrowserIfDone();
                // 已交给本轮、但没换来下一次请求的宿主消息（模型正好在这一步收尾）：放回队列，别让回调静默消失
                RequeueUnsentInbox();
                if (outcome is "ok" or "budget") _queue.Paused = false;
                if (outcome != "error" && !IsDisposed && IsHandleCreated) BeginInvoke(new Action(DrainQueue));
                // 立即发送顶替了这一轮：收尾后优先把那条消息发出去（失败轮不发，与失败轮不续发队列同一口径）
                if (_sendNowPending && outcome != "error" && !IsDisposed && IsHandleCreated)
                    BeginInvoke(new Action(SendNowFlush));
            }
        }

        /// <summary>失败轮的正文：只写失败原因，跑了几步看思维链区。</summary>
        internal static string FailedText(string error)
            => OpenLoop.Core.Messages.ServerNotice.FailedPrefix + error;

        /// <summary>
        /// 软停止的来源：队列里有「立即」项（用户插队 / 自动提示）还是守卫拦截。
        /// 硬取消（点停止、关标签）由 catch 里的 _stopSource 记；都不记的话事后只看到 outcome=stopped，
        /// 分不清是谁打断了这一轮（F-4c02aae4）。
        /// </summary>
        private string SoftStopSource(string outcome, bool byGuard)
        {
            if (outcome != "stopped") return null;
            if (!string.IsNullOrEmpty(_stopSource)) return _stopSource;
            if (byGuard) return "guard";
            var immediate = _queue.Items.FirstOrDefault(i => i.Immediate);
            return immediate == null ? "soft-stop" : immediate.Auto ? "notice-immediate" : "queue-immediate";
        }

        /// <summary>把时间线的分段同步进回话数据；分段正文过一遍安全行清洗，与正文区一致。</summary>
        private static void SyncPhases(ChatTurn turn, RunTimeline timeline)
        {
            // RenderPhases 整段重拼 + 逐段正则清洗随轮次线性涨：timeline 没变就复用上一份结果
            if (turn.PhasesDirty == timeline.Version) return;
            turn.Phases.Clear();
            foreach (var (thinking, answer) in timeline.RenderPhases())
                turn.Phases.Add((thinking, LlmTextSanitizer.StripSafetyLines(answer ?? "")));
            turn.PhasesDirty = timeline.Version;
        }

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

        public void NoteSurveyAnswer(string workspace, string title, string summary)
        {
            if (!string.Equals(workspace, _workspace, StringComparison.OrdinalIgnoreCase)) return;
            void Apply()
            {
                _book.AddTurn(new ChatTurn
                {
                    User = new ChatMessage("user", $"[调查回答] 「{title}」：{summary}")
                });
                SaveLoopChat();
                RefreshChat();
            }
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(new Action(Apply)); else Apply();
        }

        private List<LlmMessage> BuildHistory() => ChatStore.History(_book.Turns);

        private void FillProviders()
        {
            _picker.FillProviders();
            // 服务型插件/dsh 就绪后提供商列表会多出分组，模型列表也得跟着重填一次
            PluginRefill.WhenReady(this, () =>
            {
                _picker.FillProviders();
                FillModels();
            });
        }

        private void OnProviderChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling) return;
            FillModels();
        }

        private void FillModels()
        {
            _model = _picker.FillModels(_model);
            FillImages();
        }

        /// <summary>生图模型下拉按「只看免费」重填（与 Worker 同一口径，不按提供商过滤）；程序性恢复参数时模型侧走 Select，生图侧单独调这里。</summary>
        private void FillImages()
        {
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

        private void SelectEffort(string effort)
        {
            _effort = effort ?? "";
            _picker.SelectEffort(_effort);
        }

        private void OnCatalogChanged()
        {
            if (_running) return;
            RunOnUi(() =>
            {
                FillProviders();
                FillModels();
            });
        }

        private void OnModelChanged(object sender, EventArgs e)
        {
            if (_picker.Filling) return;
            _model = _picker.SelectedModel;
            Persist(s =>
            {
                s.Model = _model;
                ModelChoices.RecordUse(s, _model);
            });
            ApplyDetail();
        }

        private void OnEffortChanged(object sender, EventArgs e)
        {
            if (_picker.Filling) return;
            _effort = _picker.Effort;
            Persist(s => s.ReasoningEffort = _effort);
            ApplyDetail();
        }

        private void OnImageModelChanged(object sender, EventArgs e)
        {
            if (_fillingImages) return;
            if (_selImage.SelectedValue is string id) _imageModel = id;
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

        private void OnToggleImagePicker(object sender, EventArgs e)
        {
            _imageOpen = !_imageOpen;
            _btnImage.Toggle = _imageOpen;
            _btnImage.Invalidate(); // AntdUI 改 Toggle 不重绘，无文本的图标按钮会停在空白态
            _selImage.Visible = _imageOpen && _selImage.Items.Count > 0;
        }

        /// <summary>拖放到输入区的文件追加成附件（和附件按钮同一套上限与去重）。</summary>
        private void AddDroppedFiles(string[] paths)
        {
            int limit = MediaModels.AttachmentLimit(_model);
            if (AttachmentsUi.Add(_attachments, paths, limit))
                Notify(Localization.T("附件太多"), string.Format(Localization.T("TooManyAttachmentsBody"), limit), error: true);
            UpdateAttachments(announce: true);
        }

        private void OnFreeToggle(object sender, AntdUI.BoolEventArgs e)
        {
            if (_settings == null || _picker.Filling) return;
            Persist(s => s.OnlyFreeModels = _picker.OnlyFree);
            FillModels();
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
                SessionView.ApplySplit(_upperSplit, vertical: true,
                    panel1Min: Dip(400), panel2Min: Dip(360), targetPanel2: Dip(400));
                // 翻开前先把前台页准备好：详情页字段就绪、git 状态的异步查询现在发起——
                // 等展开后才做这些，用户会先看到一块没有内容/按钮全灰的侧栏，再逐项刷新（绘制慢的观感）。
                ApplyDetail();
                _ = RefreshRepoActionsAsync();
            }
            _upperSplit.Panel2Collapsed = !opening;
            _btnPanel.IconSvg = UiIcons.Of(
                _upperSplit.Panel2Collapsed ? UiIcons.PanelOpen : UiIcons.PanelClose, UiStyle.Text);
            if (opening) ApplyLayout();
            // 侧栏整体收起：旁路页即便仍停在那一项也看不到，跟着停渲染
            _sideBtw.SetActive(!_upperSplit.Panel2Collapsed && _sideTabs.SelectIndex == 1);
        }

        /// <summary>工具条纵向居中：FlowLayoutPanel 不会替子控件做垂直对齐，按当前行高等分上下留白。</summary>
        private void OnHeaderRightLayout(object sender, LayoutEventArgs e)
        {
            int row = _headerRight.ClientSize.Height - _headerRight.Padding.Vertical;
            if (row <= 0) return;
            foreach (Control control in _headerRight.Controls)
            {
                int top = Math.Max(0, (row - control.Height) / 2);
                if (control.Margin.Top == top) continue;
                control.Margin = new Padding(control.Margin.Left, top, control.Margin.Right, 0);
            }
        }

        private void OnSidePageChanged(object sender, AntdUI.IntEventArgs e)
            => UpdateSideVisibility(e?.Value ?? 0);

        private void OnContextClick(object sender, EventArgs e)
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSidePage(0);
        }

        private void UpdateSideVisibility(int index)
            => UiTiming.Measure("侧栏切页", () => UpdateSideVisibilityCore(index));

        private void UpdateSideVisibilityCore(int index)
        {
            _detailFlow.Visible = index == 0;
            _sideBtw.Visible = index == 1;
            _sideBtw.SetActive(index == 1);   // 没摆在前台的旁路页不渲染
            _harness.Visible = index == HarnessPage;
            if (index == HarnessPage) _harness.Reload();
            if (_browser != null)
            {
                _browser.Visible = index == BrowserPage;
                if (index == BrowserPage)
                {
                    _browser.EnsureLoaded();
                    _browser.MarkShown();
                }
            }
            _fileView.Visible = index >= 0 && index == _filePage;
            _puppetView.Visible = index == PuppetPage;
            if (index == PuppetPage) _puppetView.Reload();
            _loopAppView.Visible = index == LoopAppPage;
            if (index == LoopAppPage) _loopAppView.Reload();
            if (index == 0)
            {
                ApplyDetail();
                _ = RefreshRepoActionsAsync();
            }
        }

        /// <summary>点击 markdown 表格标签：提取该表格原文，走 /loopapp 流程生成 html 表格给用户查阅。</summary>
        private void OnChatTableAppClicked(object sender, ChatTableAppClickedEventArgs e)
        {
            string table = ChatFlow.ChatMarkdown.ExtractFirstTable(e?.Text);
            if (string.IsNullOrWhiteSpace(table))
            {
                Notify(Localization.T("未找到表格"), Localization.T("这一条里没有可展示的 markdown 表格。"), error: true);
                return;
            }
            RunLoopApp(SessionView.LoopAppTableRequest(table));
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

            if (ChatPathActions.HandleClick(this, e.Target, _workspace)) return;

            if (!_fileView.TryShowFile(e.Target, _workspace, out string error))
            {
                // 二进制/太大/解码失败：改问要不要用系统默认程序打开
                ChatPathActions.AskSystemOpen(this, e.Target, _workspace, error);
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

        private void ApplyDetail()
        {
            UiTiming.Measure("ApplyDetail", () => ApplyDetailCore());
        }

        private void ApplyDetailCore()
        {
            string effort = _effort switch
            {
                "low" => Localization.T("EffortLow"),
                "medium" => Localization.T("EffortMedium"),
                "high" => Localization.T("EffortHigh"),
                _ => Localization.T("EffortAuto")
            };
            string status = _lblStatus.Text;
            string prefix = Localization.Translate("状态") + ": ";
            if (status.StartsWith(prefix, StringComparison.Ordinal)) status = status[prefix.Length..];
            if (string.IsNullOrWhiteSpace(status)) status = "—";

            int contextLimit = ModelChoices.ContextLimit(_model, _settings());
            float ratio = _contextTokens.HasValue && contextLimit > 0
                ? Math.Clamp(_contextTokens.Value / (float)contextLimit, 0F, 1F)
                : 0F;
            _ctx.Value = ratio;
            _ctx.Text = _contextTokens.HasValue ? $"{ratio * 100F:0}%" : "—";

            _lblDWorkspace.Text = Localization.T("Workspace") + ": " + DetailRows.WorkspaceName(_workspace);
            if (_detailWorkspace != _workspace)
            {
                // ApplyDetail 跟着状态文本高频调用，tooltip 只在路径变了才重设
                _detailWorkspace = _workspace;
                _tips.SetToolTip(_lblDWorkspace, _workspace);
            }
            _lblDModel.Text = Localization.T("Model") + ": " + (string.IsNullOrWhiteSpace(_model) ? "—" : _model);
            _lblDEffort.Text = Localization.T("Effort") + ": " + effort;
            _lblDCtx.Text = Localization.T("Context") + ": "
                + (_contextTokens.HasValue ? _contextTokens.Value.ToString("N0") + "/" : "—");
            _fillingContext = true;
            try { DetailRows.ShowContext(_selDCtx, contextLimit); }
            finally { _fillingContext = false; }
            _lblDCost.Text = Localization.T("Cost") + ": " + _lastCost;
            _lblDStatus.Text = Localization.T("Status") + ": " + status;
            RefreshDetailPerm();
            DetailRows.Fit(_detailGrid, _detailFlow);
        }

        private bool _fillingContext;

        /// <summary>详情页工作区行的 tooltip 缓存：只在路径变了才重设，免得高频 ApplyDetail 把 tooltip 顶掉。</summary>
        private string _detailWorkspace = "";

        /// <summary>详情页的上下文下拉：写进设置里的逐模型覆盖，0 = 自动（目录 / 内置表）。</summary>
        private void OnContextLimitChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_fillingContext || string.IsNullOrWhiteSpace(_model)) return;
            int value = DetailRows.SelectedContext(_selDCtx);
            Persist(s =>
            {
                var props = s.PropsFor(_model);
                if (value <= 0)
                {
                    if (props != null) props.ContextLimit = 0;
                    return;
                }
                if (props == null) s.ModelProps[_model] = props = new ModelProps();
                props.ContextLimit = value;
            });
            ApplyDetail();
        }

        /// <summary>详情页的审批开关：只作用于本 Loop 会话工作区（全局开关在设置里）。</summary>
        private void RefreshDetailPerm()
        {
            var (outside, sensitive) = WorkspacePermissions.Get(_workspace);
            _suspendPermEvents = true;
            _switchDOutside.Checked = outside;
            _switchDSensitive.Checked = sensitive;
            _suspendPermEvents = false;
        }

        private bool _suspendPermEvents;

        private void OnDetailPermChanged(object sender, EventArgs e)
        {
            if (_suspendPermEvents) return;
            if (string.IsNullOrWhiteSpace(_workspace)) return;
            try { WorkspacePermissions.Set(_workspace, _switchDOutside.Checked, _switchDSensitive.Checked); }
            catch (Exception ex) { AppLog.Warn("保存工作区审批设置失败：" + ex.Message); }
        }

        private void RunSideWork(string request)
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSidePage(1);
            _sideBtw.SetModel(_model);
            _sideBtw.SetEffort(_effort);
            _sideBtw.Run(request, BuildHistory());
        }

        /// <summary>侧栏按钮组水平居中：FlowLayoutPanel 只按 Margin 摆放，宽度变化后重算左右留白。</summary>
        private void OnFlowLayout(object sender, LayoutEventArgs e)
        {
            FlowButtons.Center(sender as FlowLayoutPanel);
            // 详情页信息网格跟着侧栏宽度伸缩（FlowLayoutPanel 不替子控件拉伸）
            if (ReferenceEquals(sender, _detailFlow)) DetailRows.Fit(_detailGrid, _detailFlow);
        }

        /// <summary>详情页的「打开工作区」：用资源管理器打开本 Loop 会话的工作区。</summary>
        private void OnOpenWorkspace(object sender, EventArgs e)
            => ChatPathActions.OpenFolder(this, _workspace);

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private void ApplyLayout()
        {
            if (IsDisposed || _upperSplit.Width < Dip(700)) return;
            if (_upperSplit.Panel2Collapsed) return;
            SessionView.ApplySplit(_upperSplit, vertical: true,
                panel1Min: Dip(400), panel2Min: Dip(360), targetPanel2: Dip(400));
            _layoutReady = true;
        }

        /// <summary>目标面板（TCF 的 Puppet 动作按会话 id 转发到这里）。</summary>
        internal TargetPane TargetPane => _targetPane;

        /// <summary>
        /// TargetCentricSession：左栏挂可修订目标（与 Worker 侧同一套 TargetPane 语义）。
        /// 只改本会话工作区的配置，不碰 OpenLoop 的全局提示词与 AGENTS.md。
        /// </summary>
        internal void OpenTarget(string kind)
        {
            // Loop 的 Prompt / AGENTS.md 注入取自源码根（SendAsync 用 writeScope.Root），
            // 不是 /complain 来源会话的项目工作区：那份 AGENTS.md 讲的是那个项目
            string workspace = global::OpenLoop.Service.Source.LoopScope.SourceRoot;
            // 全局 AGENTS.md 跨工作区（%APPDATA%\OpenLoop），不依赖源码根
            if (kind != TargetSpec.GlobalAgentsKind
                && (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return;
            }

            TargetSpec spec;
            try
            {
                spec = kind == TargetSpec.GlobalAgentsKind ? TargetSpec.GlobalAgents()
                    : kind == PromptCatalog.AgentsKind ? TargetSpec.Agents(workspace)
                    // 「实际」页读最近一次注入的提示词：Loop 的 trace 落在会话工作区，不在源码根
                    : TargetSpec.Prompt(workspace, actualWorkspace: _workspace);
            }
            catch (Exception ex)
            {
                Notify(Localization.T("SessionTargetOpenFailed"), ex.Message, error: true);
                return;
            }

            if (!_targetPane.Bind(spec, SessionId, _ => SyncTarget(kind, workspace))) return;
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

        private void SyncTarget(string kind, string workspace)
        {
            // 全局 AGENTS.md 跨工作区，不是本工作区的 Harness 对象：不登记账本
            if (kind == TargetSpec.GlobalAgentsKind) return;
            try
            {
                // A/B 评测模式下改的是候选包：未过考核不登记、不激活
                if (HarnessMode.IsEval(workspace)) return;
                var ledger = Ledger.Open(workspace);
                if (kind == PromptCatalog.AgentsKind) PromptCatalog.SyncAgents(ledger, workspace);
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

        /// <summary>带要求的这条消息附一次启用提示（面板路径、动作、保存语义）；平时不注入。</summary>
        private string TargetDirective() => _targetPane.Prompt("self");

        /// <summary>提交输入框。immediate=true 时运行中会打断本轮，收尾后立刻发这一条（Enter 的语义）。</summary>
        private void Submit(bool immediate = false)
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
                // 编辑保存/删除也会改变「立即」项有无：打断状态跟着队列走
                SyncInterrupt();
                UpdateSendButton();
                // 本轮可能早在编辑时就收尾了（队列因搁置取不到东西）：保存后补发
                if (!removed && !_running) DrainQueue();
                return;
            }

            // /sysprompt、/agentsmd、/globalagents：打开左栏目标面板；带要求时把要求当普通消息发给本会话，
            // 由本会话的模型经 Target* 动作逐条改（不再另起旁路会话）
            if (SessionView.TargetCommand(text, out string targetKind, out string request))
            {
                OpenTarget(targetKind);
                if (request.Length == 0)
                {
                    _txtInput.Clear();
                    return;
                }
                text = TargetDirective() + "\n\n" + request;
            }

            //「/命令」先在这里分流：命令不走普通对话
            if (TryRunCommand(text))
            {
                _txtInput.Clear();
                return;
            }
            //命令写了但没写请求：只提示，不要把「/btw」本身当任务发出去
            if (SessionView.IsCommand(text, "/btw") || SessionView.IsCommand(text, "/complain")
                || SessionView.IsCommand(text, "/report") || SessionView.IsCommand(text, "/fork")
                || SessionView.IsCommand(text, "/review") || SessionView.IsCommand(text, "/optimize")) return;

            //「/技能名 请求…」展开成让 Worker 先读技能再执行的任务，后面按普通输入发送/排队
            text = SlashCommands.SkillTask(text, _skillCommands) ?? text;

            if (_running)
            {
                if (text.Length == 0 && _attachments.Count == 0)
                {
                    Stop();
                    return;
                }
                // shortcut: 排队项只存附件路径，发送时才读文件；源文件被删/改动会按当时的文件内容发送
                var files = _attachments.ToList();
                var item = _queue.Add(text, "task", immediate
                    ? OpenLoop.Service.Pending.PendingMode.NextStep
                    : OpenLoop.Service.Pending.PendingMode.AfterTurn, files);
                // 和 Worker 一样：新排一条就恢复自动续发（Stop 暂停过队列）
                _queue.Paused = false;
                _txtInput.Clear();
                if (files.Count > 0)
                {
                    _attachments.Clear();
                    UpdateAttachments();
                }
                _pending.Sync();
                if (item != null && item.Immediate) OnImmediateRequested(item);
                return;
            }

            if (text.Length == 0 && _attachments.Count == 0) return;
            _txtInput.Clear();
            SendAsync(text);
        }

        /// <summary>展开右侧栏并切到「Puppet」页（Action 清单）。</summary>
        public void ShowPuppetActions()
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSidePage(PuppetPage);
            _puppetView.Reload();
        }

        /// <summary>/loopapp：把生成指示作为宿主提示插进本会话队列，由 Loop 用 LoopApp 工具执行。</summary>
        private void RunLoopApp(string request)
        {
            try
            {
                EnqueueAuto(SessionView.LoopAppInstruction(request), "loopapp");
            }
            catch (Exception ex)
            {
                AppLog.Error("执行 /loopapp 失败", ex);
                Notify(Localization.T("未执行"), ex.Message, error: true);
            }
        }

        /// <summary>
        /// /puppet &lt;action&gt; &lt;参数…&gt;：作为「协作提示」插进本 Loop 会话队列（淡黄底），
        /// 由本会话的 agent 用 Puppet 工具执行并回报结果；Loop 会话就在壳进程里，target=self。
        /// </summary>
        private async Task RunPuppetActionAsync(string request)
        {
            try
            {
                var sheet = await PuppetActions.LoadAsync();
                EnqueueAuto(PuppetActions.NoticeText(sheet, request, "self"), "puppet");
            }
            catch (Exception ex)
            {
                AppLog.Error("执行 Puppet action 失败", ex);
                Notify(Localization.T("未执行"), ex.Message, error: true);
            }
        }

        /// <summary>反馈里的会话名：标题为空时用会话 id。</summary>
        private string FeedbackTitle()
        {
            string title = LoopIndex.Title(_workspace, _sessionId);
            return string.IsNullOrWhiteSpace(title) ? _sessionId : title;
        }

        /// <summary>识别 /btw、/fork；返回 true 表示这条输入已被命令消费。</summary>
        private bool TryRunCommand(string text)
        {
            if (SessionView.IsCommand(text, "/btw"))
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

            if (SessionView.IsCommand(text, "/complain"))
            {
                string title = FeedbackTitle();
                string complaint = text[9..].Trim();
                if (complaint.Length == 0)
                {
                    Notify(Localization.T("缺少内容"), Localization.T("/complain 后面要写具体不满，例如：/complain 它没看证据就下了结论。"), error: true);
                    return false;
                }
                ComplaintRequested?.Invoke(SessionView.ComposeComplaint(
                    "Loop", title, complaint, ChatHistory.PathFor(_workspace, _sessionId),
                    _workspace));
                return true;
            }

            if (SessionView.IsCommand(text, "/report"))
            {
                string note = text[7..].Trim();
                if (note.Length == 0)
                {
                    Notify(Localization.T("缺少内容"), Localization.T("/report 后面要写观察，例如：/report harness 思考链闪现太快。"), error: true);
                    return false;
                }
                bool ok = FindingCommand.TryRecord(_workspace, note, out string message, _sourceWorkspace);
                Notify(ok ? Localization.T("已记录") : Localization.T("未记录"), message, error: !ok);
                return true;
            }

            if (SessionView.IsCommand(text, "/puppet"))
            {
                string request = text[7..].Trim();
                ShowPuppetActions();
                if (request.Length > 0) _ = RunPuppetActionAsync(request);
                return true;
            }

            if (SessionView.IsCommand(text, "/compact"))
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

            if (SessionView.IsCommand(text, "/fork"))
            {
                string request = text[5..].Trim();
                if (request.Length == 0)
                {
                    Notify(Localization.T("缺少请求"), Localization.T("/fork 后面要写具体请求，例如：/fork 继续把第二项改完。"), error: true);
                    return false;
                }
                if (_running)
                {
                    Notify(Localization.T("正在运行"), Localization.T("请先停止当前任务，再分叉对话。"), error: true);
                    return true;
                }
                ShowForkPicker(request);
                return true;
            }

            if (SessionView.IsCommand(text, "/new"))
            {
                NewSessionRequested?.Invoke(this, text[4..].Trim());
                return true;
            }

            if (SessionView.IsCommand(text, "/loopapp"))
            {
                string request = text[8..].Trim();
                if (request.Length == 0)
                {
                    Notify(Localization.T("缺少请求"), Localization.T("/loopapp 后面要描述需要的界面，例如：/loopapp 一个展示本会话工具调用耗时的表格。"), error: true);
                    return false;
                }
                _ = Task.Run(() => RunLoopApp(request));
                return true;
            }

            bool review = SessionView.IsCommand(text, "/review");
            if (review || SessionView.IsCommand(text, "/optimize"))
            {
                string prompt = ComposeReview(FeedbackTitle(),
                    ChatHistory.PathFor(_workspace, _sessionId), _workspace, !review,
                    text[(review ? 7 : 9)..].Trim());
                // /review 新开一个会话只做盘点并切过去等确认；/optimize 留在本会话、盘点完直接改
                if (review) NewSessionRequested?.Invoke(this, prompt);
                else Post(prompt);
                return true;
            }

            return false;
        }

        /// <summary>
        /// /fork 的第一步：与 Worker 同一套轮次选择框（以用户输入为准），
        /// 选中哪一轮就复制到那一轮（含）的上下文再分叉。
        /// </summary>
        private void ShowForkPicker(string request)
        {
            if (!_book.Turns.Any(t => t.User != null))
            {
                Notify(Localization.T("分叉 "), Localization.T("没有可复制的对话。"), error: true);
                return;
            }
            NeedsFullView?.Invoke();   // 选择框画在正文上：平铺方块里要先挂回普通标签页
            _chat.ShowTurnPicker(turn => ForkRequested?.Invoke(this, request, turn));
        }

        /// <summary>
        /// /review、/optimize 的任务：先盘点来源会话里的问题再动手。清单只写问题与需求
        /// （现象/复现条件/影响面/证据），解法留给确认之后或实施时，免得还没对齐就大改。
        /// </summary>
        private static string ComposeReview(string title, string historyPath, string workspace,
            bool implement, string hint)
        {
            var sb = new StringBuilder();
            sb.Append("[审查] 先盘点 Loop 会话「").Append(title).AppendLine("」里的问题与需求，再决定改动。");
            sb.Append("来源会话记录（每轮正文、工具调用与回复都在里面，先用 ReadSession 读内存会话，读不到再读文件）：")
                .AppendLine(historyPath);
            if (!string.IsNullOrWhiteSpace(workspace))
                sb.Append("来源会话工作区：").AppendLine(workspace);
            if (!string.IsNullOrWhiteSpace(hint))
                sb.Append("用户补充的关注点：").AppendLine(hint);
            sb.AppendLine("汇总两类内容：");
            sb.AppendLine("- 避坑经验：来源会话里走过的弯路、被用户纠正的地方、重复出现的失败模式。");
            sb.AppendLine("- OpenLoop 各组件的优化点：Core/Service、Worker（A）、Loop（I）、壳（App）、Web 壳与可迭代组件。");
            sb.AppendLine("每条写清：现象、复现条件（哪一轮、哪个工具调用）、影响面、证据位置（文件:行号或 trace 路径）。没有证据的、凑数的不提。");
            sb.AppendLine(implement
                ? "只写问题与需求，不写解法；盘点完直接按优先级实施，改完跑构建与测试，最后交代改了什么、验证结果。"
                : "这一轮只输出问题与需求清单，不要写解法也不要改代码；等我确认后再实施。");
            return sb.ToString().TrimEnd();
        }

        /// <summary>下一轮 SendAsync 是否算「协作提示」（agent 自动塞进队列的整批消息）：界面折成一行、淡黄底。</summary>
        private bool _noticeBatch;
        private string _noticeKind;

        private bool _compacting;

        /// <summary>/compact：把较早的消息换成摘要并挂到最近一轮的 transcript；下一轮起按压缩后的历史发。</summary>
        private async Task CompactContextAsync()
        {
            if (_compacting) return;
            _compacting = true;
            try
            {
                await CompactContextCoreAsync();
            }
            finally
            {
                _compacting = false;
            }
        }

        /// <summary>宿主消息（不是模型回复）：写进对话流让用户看见壳在做什么；不进模型上下文。</summary>
        private ChatTurn ShowHostLine(string text)
        {
            var turn = new ChatTurn { Assistant = new ChatMessage("assistant", text) };
            _book.AddTurn(turn);
            RefreshChat();
            _chat.ScrollToEnd();
            return turn;
        }

        /// <summary>
        /// 模板化的宿主消息（如决策引擎分诊结果）：不经模型，直接写进对话并按「宿主提示」样式落盘。
        /// 分诊会话本身不跑模型，结果只能由壳写进来；以前只写 ChatStore，视图没刷新、空会话关闭时还会被删掉。
        /// </summary>
        internal void PostHostNotice(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => PostHostNotice(text))); }
                catch (InvalidOperationException) { }
                return;
            }
            _book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", text),
                Assistant = new ChatMessage("assistant", ""),
                Notice = true,
                NoticeKind = "host"
            });
            RefreshChat();
            _chat.ScrollToEnd();
            SaveLoopChat();
        }

        private async Task CompactContextCoreAsync()
        {
            var history = BuildHistory();
            if (history.Count == 0)
            {
                Notify(Localization.T("没有可压缩的上下文"), Localization.T("当前会话还没有历史。"), error: true);
                return;
            }

            string model = _model?.Trim() ?? "";
            if (model.Length == 0)
            {
                Notify(Localization.T("缺少配置"), Localization.T("请先选择模型。"), error: true);
                return;
            }

            // 压缩要调一次模型（最长 2 分钟）：先在对话里留一条宿主消息，别让用户以为命令没生效
            var host = ShowHostLine(Localization.T("正在压缩上下文…（最长约 2 分钟）"));
            string status = _lblStatus.Text;
            _lblStatus.Text = Localization.T("状态: 压缩上下文…");
            try
            {
                var settings = _settings();
                int before = AgentContext.EstimateTokens(history);
                var policy = FeatureCatalog.PolicyOf(_workspace);
                var compacted = await Task.Run(async () =>
                {
                    var reasoner = Reasoners.Create(settings, model, _effort, _workspace, AskApproval);
                    return await CompressionStep.CompressAsync(history, reasoner, CancellationToken.None,
                        AgentContext.TailTokenBudget(ModelChoices.ContextLimit(model, settings),
                            policy.CompressKeepTokens), policy.CompressKeepMessages);
                });
                if (compacted == null)
                {
                    host.AssistantText = Localization.T("未压缩") + "：" + Localization.T("上下文太短，没有可压缩的中间部分。");
                    RefreshChat();
                    Notify(Localization.T("未压缩"), Localization.T("上下文太短，没有可压缩的中间部分。"), error: true);
                    return;
                }

                // 挂到最后一条真实轮次：宿主行不进模型上下文，也不参与 transcript 回读对号（挂它重启后摘要会丢）
                var anchor = _book.Turns.LastOrDefault(t => t.User != null);
                if (anchor != null) ChatStore.AttachTranscript(anchor, compacted);
                int after = AgentContext.EstimateTokens(compacted);
                _contextTokens = after;
                host.AssistantText = Localization.T("已压缩上下文") + $"：{before:N0} → {after:N0} tokens";
                RefreshChat();
                SaveLoopChat();
                Notify(Localization.T("已压缩上下文"), $"{before:N0} → {after:N0} tokens");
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
                _lblStatus.Text = status;
                ApplyDetail();
            }
        }

        /// <summary>「/」命令表：本视图与平铺方块共用同一份（方块输入框也要提示命令）。</summary>
        internal static readonly (string Command, string Description)[] Commands =
        {
            ("/btw", Localization.T("在右侧栏用当前上下文跑一个只读旁路任务")),
            ("/complain", Localization.T("把对 Loop 表现的不满发给 Loop（不附上下文，Loop 按需读源会话）")),
            ("/report", Localization.T("把一条观察记入 findings：/report [工作区名|host] 观察内容（默认本工作区，不立即处理）")),
            ("/sysprompt", Localization.T("/sysprompt <要求>：由本会话的旁路会话改系统提示词模板（不带要求=打开编辑器）")),
            ("/agentsmd", Localization.T("/agentsmd <要求>：由本会话的旁路会话改 AGENTS.md（不带要求=打开编辑器）")),
            ("/globalagents", Localization.T("/globalagents <要求>：改 OpenLoop 全局 AGENTS.md（不带要求=打开编辑器）")),
            ("/compact", Localization.T("把较早的对话压缩成摘要，省下上下文")),
            ("/fork", Localization.T("选到哪一轮（含）后复制上下文开一个新的 Loop 会话（可继续对话）并跳转")),
            ("/puppet", Localization.T("打开右侧 Puppet Action 清单；/puppet <action> <参数> 直接执行")),
            ("/loopapp", Localization.T("/loopapp <描述>：由本会话生成一个 LoopApp 单页界面（表格/表单/图表等）")),
            ("/review", Localization.T("盘点来源会话的避坑经验与各组件优化点，新开 Loop 会话等确认后实施")),
            ("/optimize", Localization.T("盘点同上并直接实施（不切会话）")),
            ("/new", Localization.T("开一个新的 Loop 会话，沿用当前的模型与强度"))
        };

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
            string workspace = _workspace;
            var loop = Loop;
            _ = Task.Run(async () =>
            {
                var commands = await SlashCommands.SkillsAsync(loop, workspace);
                if (IsDisposed || workspace != _workspace) return;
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

        /// <summary>@ 可引用的会话：同工作区的 Worker 会话与其他 Loop 会话（都不含自己）。</summary>
        private List<MentionTarget> MentionTargets()
        {
            var targets = new List<MentionTarget>();
            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null || !Paths.Same(session.Workspace, _workspace)) continue;
                targets.Add(new MentionTarget
                {
                    Title = session.Title,
                    Id = session.Id,
                    Turns = session.Book.Turns.Count,
                    State = session.State
                });
            }
            foreach (var peer in CollabPeers?.Invoke() ?? [])
            {
                if (peer == null || ReferenceEquals(peer, this) || !Paths.Same(peer.Workspace, _workspace)) continue;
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

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (!_cmdPopup.IsOpen) return;
            if (e.KeyCode == Keys.Down) { _cmdPopup.MoveSelection(1); e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Up) { _cmdPopup.MoveSelection(-1); e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Escape) { _cmdPopup.Close(); e.SuppressKeyPress = true; return; }
        }

        private void OnSendClick(object sender, EventArgs e)
        {
            // 联想浮层开着时点发送等同回车：先选中，不把「@…」「/…」当正文发出去
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text)) { _cmdPopup.Accept(); return; }
            // 免费额度撞墙后按钮是「继续」：输入框为空时点它就把继续发出去
            if (_txtInput.Text.Trim().Length == 0 && _attachments.Count == 0 && !_running && QuotaOnLastTurn)
            {
                SendAsync(Localization.T("ContinuePrompt"), []);
                return;
            }
            // 运行中点发送与 Enter 一致：打断本轮、收尾后立刻发；要等本轮返回用 Ctrl+Enter
            Submit(immediate: true);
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

        private async void OnChatUndo(object sender, ChatFlowActionEventArgs e)
        {
            var selected = e.Turn;
            if (selected == null) return;
            if (_running)
            {
                Notify(Localization.T("正在运行"), Localization.T("请先停止当前任务，再撤回对话。"), error: true);
                return;
            }

            var turns = _book.Turns;
            int index = -1;
            for (int i = 0; i < turns.Count; i++)
                if (ReferenceEquals(turns[i], selected)) { index = i; break; }
            if (index < 0) return;

            int count = turns.Count - index;
            if (MessageBox.Show(this,
                    string.Format(Localization.T("将撤回从所选对话到最新一条的全部 {0} 组对话，并把源码工作区还原到该轮开始前（含新建的未跟踪文件，.gitignore 的除外；工作区外的写入不还原）。确定？"), count),
                    Localization.T("撤回对话"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            // I 上的历史也要丢：只删本地的话，下一次发送拿到快照会把撤回的轮次重新补回来（与 Worker 侧同一口径）。
            // 本地宿主消息行（User 为空）远端没有，按远端口径数选中轮之前的用户轮数
            int keep = 0;
            for (int i = 0; i < index; i++) if (turns[i].User != null) keep++;
            try
            {
                await SessionClient.SessionTruncateAsync(_sessionId, keep);
            }
            catch (Exception ex)
            {
                OpenLoop.Service.Logging.AppLog.Warn("撤回对话时同步 Loop 会话失败：" + ex.Message);
            }

            bool hasSnapshot = _turnSnapshots.TryGetValue(selected, out var snapshot);
            // 还原前会先把「当前」工作树存成 pre-restore ref：并发会话的未提交改动可以从这里取回（F-4fd76382）
            string backupRef = null;
            bool restoreFailed = hasSnapshot && !Snapshots.Restore(snapshot.Root, snapshot.Checkpoint, out backupRef);

            var remove = new HashSet<ChatTurn>(turns.Skip(index));
            _book.RemoveTurns(remove);
            foreach (var turn in remove) _turnSnapshots.Remove(turn);
            SaveLoopChat();
            RefreshChat();
            _chat.EnsureLastTurnVisible(true);

            string undone = selected.UserText?.Trim() ?? "";
            if (undone.Length > 0)
            {
                string draft = _txtInput.Text.Trim();
                _txtInput.Text = draft.Length == 0 ? undone : draft + "\n\n" + undone;
                _txtInput.SelectionStart = _txtInput.Text.Length;
                _txtInput.Focus();
            }

            string note = restoreFailed ? Localization.T("RevertRestoreFailed")
                : hasSnapshot ? Localization.T("，工作区已还原（.gitignore 除外）")
                  + (backupRef != null
                        ? "\n" + Localization.T("还原前的工作树已存为 ") + backupRef + Localization.T("（若期间别的会话改过同一文件，可从它取回）")
                        : "")
                : Localization.T("（该轮没有可用快照，未还原文件）");
            Notify(Localization.T("撤回完成"), string.Format(Localization.T("RevertedTurns"), remove.Count) + note, restoreFailed);
        }

        /// <summary>
        /// 壳注入的迭代动作：编译 + 发布 + 登记 A/I。Loop 的工具里没有这个入口。
        /// 返回空串 = 确认窗口已弹出（计划与进度都在窗口里），不再额外弹通知。
        /// </summary>
        public Func<Task<string>> Iterate { get; set; }

        /// <summary>壳注入：把选中的对话作为初始上下文开一个 Worker 会话。</summary>
        public Func<IReadOnlyList<ChatTurn>, bool> TransferToWorker { get; set; }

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

        /// <summary>工具栏下拉与右键「操作」子菜单的公共入口。</summary>
        private void RunSelectionAction(string key)
        {
            if (string.IsNullOrEmpty(key)) return;

            var picked = _book.Turns.Where(t => t.Selected).ToList();
            if (picked.Count == 0)
            {
                Notify(Localization.T("未选择对话"), Localization.T("先打开「选择」并勾选要处理的对话。"), error: true);
                return;
            }

            switch (key)
            {
                case "copy": CopyTurns(picked); break;
                case "worker": TransferTurns(picked); break;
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

        private void TransferTurns(IReadOnlyList<ChatTurn> turns)
        {
            if (TransferToWorker == null || !TransferToWorker(turns))
            {
                Notify(Localization.T("无法转交"), Localization.T("宿主没有提供 Worker 入口。"), error: true);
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
                    string.Format(Localization.T("删除选中的 {0} 组对话？"), turns.Count) + "\n"
                    + Localization.T("会真的从历史里删掉，不能恢复；之后的 KV cache 前缀也会从这里断开、后面要重算。"),
                    Localization.T("删除对话"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            var remove = new HashSet<ChatTurn>(turns);
            _book.RemoveTurns(remove);
            foreach (var turn in remove) _turnSnapshots.Remove(turn);
            _chat.SelectTurns(_ => false);
            SaveLoopChat();
            RefreshChat();
        }

        internal string IterateEntry => _btnIterate.Text;

        /// <summary>按钮可用性只有一处口径：有改动才能提交，有上一版本才能退回，跑迭代时整组灰掉。</summary>
        private void SyncRepoButtons()
        {
            bool idle = !_iterating && !_repoBusy;
            _btnCommit.Enabled = _btnPush.Enabled = idle && _hasChanges;
            _btnRollback.Enabled = idle && _hasRollback;
        }

        /// <summary>问 I 一次工作树与版本表：I 不可达时保持禁用（提交本来也得走 I）。</summary>
        private async Task RefreshRepoActionsAsync()
        {
            bool hasChanges = false;
            try
            {
                using var client = new OpenLoop.Service.Web.LoopApiClient();
                var status = await client.GitStatusAsync();
                hasChanges = (status?.Repos ?? []).Any(r => r.Files.Count > 0);
            }
            catch
            {
            }
            if (IsDisposed) return;
            _hasChanges = hasChanges;
            _hasRollback = RollbackTargets().Count > 0;
            SyncRepoButtons();
        }

        /// <summary>可退回的上一版本：previous.json 里有登记、目录还在，且与当前跑的不是同一份。</summary>
        private static Dictionary<string, VersionEntry> RollbackTargets()
        {
            var store = new VersionStore();
            var map = new Dictionary<string, VersionEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (string role in new[] { "a", "i" })
            {
                var entry = store.Previous(role);
                if (string.IsNullOrWhiteSpace(entry?.Dir) || !Directory.Exists(entry.Dir)) continue;
                if (string.Equals(store.Current(role)?.Dir, entry.Dir, StringComparison.OrdinalIgnoreCase)) continue;
                map[role] = entry;
            }
            return map;
        }

        private async void OnCommitClick(object sender, EventArgs e) => await CommitReposAsync(push: false);

        private async void OnPushClick(object sender, EventArgs e) => await CommitReposAsync(push: true);

        /// <summary>先取预览（每个仓库的文件清单 + token），原样带回再提交；点按钮本身就是显式确认。</summary>
        private async Task CommitReposAsync(bool push)
        {
            if (_repoBusy || _iterating) return;
            _repoBusy = true;
            SyncRepoButtons();
            _lblStatus.Text = push ? Localization.T("状态: 正在提交并推送…") : Localization.T("状态: 正在提交…");
            try
            {
                using var client = new OpenLoop.Service.Web.LoopApiClient(timeout: TimeSpan.FromMinutes(5));
                var status = await client.GitStatusAsync();
                var repos = (status?.Repos ?? []).Where(r => r.Files.Count > 0).ToList();
                string skipped = string.Join("；", (status?.Repos ?? [])
                    .Where(r => !string.IsNullOrWhiteSpace(r.Error))
                    .Select(r => $"{r.Id}: {r.Error}"));
                if (repos.Count == 0)
                {
                    _lblStatus.Text = Localization.T("状态: 没有改动");
                    Notify(Localization.T("提交"), Localization.T("工作树是干净的，没有可提交的改动。"));
                    return;
                }

                var tokens = repos.ToDictionary(r => r.Id, r => r.Token, StringComparer.OrdinalIgnoreCase);
                var result = await client.GitCommitAsync(
                    repos.Select(r => r.Id), null, push, tokens, force: true);
                var failed = (result?.Repos ?? []).Where(r => !r.Ok).ToList();
                string summary = failed.Count == 0
                    ? (push ? Localization.T("已提交并推送") : Localization.T("已提交"))
                    : Localization.T("提交未全部成功：") + string.Join("；", failed.Select(r => $"{r.Id}: {r.Error}"));
                _lblStatus.Text = Localization.T("状态: ") + summary;
                Notify(failed.Count == 0 ? Localization.T("提交") : Localization.T("提交失败"),
                    summary + (skipped.Length == 0 ? "" : "\n" + Localization.T("跳过 ") + skipped), failed.Count > 0);
            }
            catch (Exception ex)
            {
                AppLog.Error("提交失败", ex);
                _lblStatus.Text = Localization.T("状态: 提交失败");
                Notify(Localization.T("提交失败"), ex.Message, error: true);
            }
            finally
            {
                _repoBusy = false;
                SyncRepoButtons();
                _ = RefreshRepoActionsAsync();
            }
        }

        /// <summary>手动退回：把 A/I 换回上一版本并重启（壳不动），之后这些角色当「未发布」重编。</summary>
        private async void OnRollbackClick(object sender, EventArgs e)
        {
            if (_repoBusy || _iterating) return;
            var targets = RollbackTargets();
            if (targets.Count == 0)
            {
                _hasRollback = false;
                SyncRepoButtons();
                _lblStatus.Text = Localization.T("状态: 当前已经是上一轮之前的版本");
                return;
            }

            string where = string.Join("、", targets.Select(t => $"{t.Key.ToUpperInvariant()} {t.Value.Version}"));
            if (MessageBox.Show(this, string.Format(Localization.T("ConfirmRevert"), where), Localization.T("退回上一版本"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            _repoBusy = true;
            SyncRepoButtons();
            _lblStatus.Text = Localization.T("状态: 正在退回…");
            try
            {
                var steps = await IterationRunner.RollbackAsync(targets, _ => { });
                if (steps.Count > 0 && steps.All(s => s.Ok))
                {
                    VersionState.Forget(targets.Keys);
                    _lblStatus.Text = Localization.T("状态: 已退回上一版本（壳未变）");
                    Notify(Localization.T("已退回上一版本"), where + Localization.T("（壳未变）"));
                }
                else
                {
                    _lblStatus.Text = Localization.T("状态: 退回未全部成功");
                    Notify(Localization.T("退回失败"), Localization.T("worker 忙就等这一轮跑完再试。"), error: true);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("退回失败", ex);
                _lblStatus.Text = Localization.T("状态: 退回失败");
                Notify(Localization.T("退回失败"), ex.Message, error: true);
            }
            finally
            {
                _repoBusy = false;
                SyncRepoButtons();
                _ = RefreshRepoActionsAsync();
            }
        }

        private async void OnIterateClick(object sender, EventArgs e)
        {
            if (_iterating || Iterate == null) return;
            _iterating = true;
            _btnIterate.Enabled = false;
            SyncRepoButtons();
            // 取计划要走一趟 I：先给个进行中的状态，窗口出来之后把状态还给原样（进度都在窗口里）
            string previousStatus = _lblStatus.Text;
            _lblStatus.Text = Localization.T("状态: 迭代中…");
            try
            {
                // 迭代确认窗口自己摊开计划与进度，弹窗后不再另发通知（2026-11-26 用户反馈：冗余）；
                // 空返回 = 窗口已弹出，一切都在窗口里说
                string summary = await Iterate();
                if (string.IsNullOrWhiteSpace(summary))
                {
                    _lblStatus.Text = previousStatus;
                    return;
                }
                _lblStatus.Text = Localization.T("状态: ") + summary;
                Notify(Localization.T("迭代"), summary);
            }
            catch (Exception ex)
            {
                _lblStatus.Text = Localization.T("状态: 迭代失败");
                Notify(Localization.T("迭代失败"), ex.Message, error: true);
            }
            finally
            {
                _iterating = false;
                _btnIterate.Enabled = true;
                SyncRepoButtons();
                // 迭代会改版本号与工作树：两个判断都要重问
                _ = RefreshRepoActionsAsync();
            }
        }

        /// <summary>
        /// Enter 在 AntdUI 的 WM_KEYDOWN 里先被消化成换行（早于 KeyDown 事件），
        /// 所以只能在这里拦：Enter 发送（运行中=打断本轮，收尾后立刻发），
        /// Ctrl+Enter 发送（运行中=等本轮返回），Shift+Enter 换行。
        /// </summary>
        private void InsertSoftNewline() => ComposerKeys.InsertSoftNewline(_txtInput);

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
            if (shift) { InsertSoftNewline(); return; }
            // 只挂附件、不写字也是合法消息：这里必须和 Submit 的判据一致，否则回车被静默吞掉
            if (_editing == null && _txtInput.Text.Trim().Length == 0 && _attachments.Count == 0) return;
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text)) { _cmdPopup.Accept(); return; }
            Submit(immediate: !ctrl);
        }

        private IReadOnlyList<SkillInfo> ActiveSkills(
            IReadOnlyList<SkillInfo> catalog, out IReadOnlyList<string> problems)
        {
            problems = [];
            try
            {
                var payload = Loop.GetActivation(_workspace);
                if (payload?.Activation == null) return [];
                return SkillCatalog.Active(payload.Activation, payload.Features, catalog, out problems);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取技能激活集失败：" + ex.Message);
                return [];
            }
        }

        private void Persist(Action<AppSettings> change)
        {
            try
            {
                var settings = _settings();
                change(settings);
                settings.Save();
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存设置失败：" + ex.Message);
            }
        }

        private void SetRunning(bool running)
        {
            _running = running;
            if (running) SetState(SessionState.Running);
            // 打断状态跟着忙闲走：这一轮收尾后本地标记与推给 I 的状态一起复位（I 开下一轮也会自己清）
            if (!running)
            {
                _interrupt = false;
                _interruptOn = null;
            }
            else SyncInterrupt();
            _harness.SetBusy(running);   // Harness 页的演进按钮跟着会话忙闲走
            UpdateSendButton();
        }

        private void SetState(SessionState state)
        {
            if (State == state) return;
            State = state;
            // 冷历史一活跃（开始跑一轮/外部轮次接入）就退出冷加载：新内容恢复默认展开策略
            if (state == SessionState.Running && _chat.ColdLoadMode)
            {
                _chat.ColdLoadMode = false;
                foreach (var t in _book.Turns) t.ColdLoad = false;
            }
            StateChanged?.Invoke(this);
        }

        /// <summary>运行中且输入为空 = 停止；有内容 = 立即发送（打断本轮）；编辑排队项时 = 保存。</summary>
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
                var last = _book.Turns.LastOrDefault(t => t.User != null);
                return last != null && ServerNotice.IsQuotaFailure(last.AssistantText);
            }
        }

        /// <summary>
        /// 「立即」：先让当前轮在下一个 step 前收尾，收尾后 DrainQueue 会先发这一条；
        /// 改回「等本轮」时收回打断，否则这一轮照样在 step 后收尾、排队项仍被提前发出去。
        /// </summary>
        private void OnImmediateRequested(OpenLoop.Service.Pending.PendingItem item)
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

        /// <summary>打断状态以队列为准，与 Worker 的 SessionView.SyncInterrupt 同一语义。</summary>
        private void SyncInterrupt()
        {
            bool on = _running && _queue.AnyImmediate;
            _interrupt = on;
            // 远端模式：这一轮跑在 I，本地标记它看不见——必须把打断推过去，
            // 否则「立即」项永远等不到 step 边界，只能等整轮跑完才发（F-95845efd）。
            if (_remoteMode) RequestInterrupt(on);
        }

        /// <summary>把打断/收回推给 I：按点击顺序串起来，连点「立即→等本轮」时两条请求不能反序到达。</summary>
        private void RequestInterrupt(bool on = true)
        {
            if (_interruptOn == on) return;
            _interruptOn = on;
            var client = SessionClient;
            string id = _sessionId;
            _interruptChain = ChainInterruptAsync(_interruptChain, client, id, on);
        }

        private async Task ChainInterruptAsync(Task previous, OpenLoop.Service.Web.LoopApiClient client, string id, bool on)
        {
            await previous;
            try
            {
                await client.SessionInterruptAsync(id, on);
            }
            catch (Exception ex)
            {
                AppLog.Warn("打断当前轮失败：" + ex.Message);
                // 没送到就别说自己送到了：下一次同步按队列重推（否则「立即」项会一直等到整轮跑完）
                _interruptOn = null;
            }
        }

        /// <summary>
        /// 队列行的「立即发送」（✈）：这条消息立刻发出并打断当前轮。
        /// 运行中先标软打断（被顶替的轮次按 Superseded 显示，不补「（已停止）」）再硬停，
        /// 停稳后把这一条单独发出去；空闲直接发。与 Worker 的 SessionView.OnQueueSendNow 同一语义。
        /// </summary>
        private void OnQueueSendNow(OpenLoop.Service.Pending.PendingItem item)
        {
            if (item == null) return;
            if (!_running)
            {
                // 空闲：把这一条单独发出去
                SendSingle(item);
                return;
            }
            _sendNowPending = true;   // 收尾时正文不补「（已停止）」、按 Superseded 显示
            _sendNowItem = item;
            SyncInterrupt();          // _sendNowItem 不在队列 Immediate 里，手动补软打断标记
            Stop();
            // 轮次收尾（finally）里由 SendNowFlush 发出
        }

        /// <summary>把单条排队消息立即发出（发送时才读附件，与普通发送同一口径）。</summary>
        private void SendSingle(OpenLoop.Service.Pending.PendingItem item)
        {
            if (_running || item == null) return;
            _queue.Remove(item);
            _pending.Sync();
            var files = (item.Attachments ?? []).ToList();
            // 排队项是宿主消息时沿用提示样式（与 A 的 SendSingle 同一口径）
            _noticeBatch = item.Auto;
            _noticeKind = item.Auto ? item.Tag : null;
            SendAsync(item.Text, files);
        }

        /// <summary>「立即发送」顶替当前轮：收尾时不补「（已停止）」，收尾后立刻发出那条消息。</summary>
        private void SendNowFlush()
        {
            var item = _sendNowItem;
            _sendNowPending = false;
            _sendNowItem = null;
            SendSingle(item);
        }

        private bool _sendNowPending;
        private OpenLoop.Service.Pending.PendingItem _sendNowItem;

        /// <summary>队列里的条目被删掉时退出编辑态，别让「保存」留在按钮上。</summary>
        private void DropEdit(OpenLoop.Service.Pending.PendingItem item)
        {
            if (!ReferenceEquals(_editing, item)) return;
            _editing = null;
            UpdateSendButton();
        }

        /// <summary>把排队文本放回输入框编辑，发送按钮变成「保存」。</summary>
        private void BeginEdit(OpenLoop.Service.Pending.PendingItem item)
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

        /// <summary>
        /// 整表重建是一次全量重排（可见行重绑 + 高度校正）。流式期间事件比重建快，
        /// 每来一次就排一次会让 UI 线程永远追不上，所以合并成「最多一个待办」：
        /// 排队期间再来直接丢弃，执行时读的是最新状态，最终画面不会缺。
        /// </summary>
        private void RefreshChat()
        {
            if (_chatRefreshQueued || !IsHandleCreated) return;
            _chatRefreshQueued = true;
            BeginInvoke(new Action(() =>
            {
                _chatRefreshQueued = false;
                if (!IsDisposed) UiTiming.Measure("RefreshChat(RaiseTextChanged)", () => _book.RaiseTextChanged());
            }));
        }

        private bool _chatRefreshQueued;

        private void RunOnUi(Action action)
        {
            // 标签页关掉后视图不再挂在窗体上：句柄可能已销毁，BeginInvoke 会抛，直接跳过（重开时按 _book 重建界面）
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }

        private bool AskOnUi(string message) => AskOnUi(message, null);

        private bool AskOnUi(string message, string title)
        {
            if (InvokeRequired)
                return (bool)Invoke(new Func<bool>(() => AskOnUi(message, title)));
            return MessageBox.Show(FindForm(), message, title ?? Localization.T("继续执行？"), MessageBoxButtons.YesNo, MessageBoxIcon.Question)
                == DialogResult.Yes;
        }

        /// <summary>分级审批：越界访问与风险操作才问用户，可「后续都许可」。</summary>
        private OpenLoop.Core.Safety.ApprovalDecision AskApproval(OpenLoop.Core.Safety.ApprovalRequest request)
        {
            // 多个 Loop 会话并发跑时弹框必须能看出是谁在问（2026-11-26 用户反馈）
            request.Source = _lblTitle.Text;
            return ApprovalGate.Ask(this, _settings, request, _workspace);
        }

        private void Notify(string title, string text, bool error = false)
        {
            var form = FindForm();
            if (form == null) return;
            title = Localization.Translate(title);
            text = Localization.Translate(text);
            // 与 Worker 会话同一口径：留久一点，并给一键回到本会话的入口
            AppNotify.Show(form, title, text, error, ActivatePage,
                error ? AntdUI.TType.Error : AntdUI.TType.Info, _lblTitle.Text);
        }
    }
}
