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
using OpenLoop.Service.Config;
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
    public partial class LoopView : ChatViewBase
    {
        private readonly ChatTurnBook _book = new();

        /// <summary>每轮开始前的 git 快照，供「撤回」把 Loop 写过的源码/配置还原。</summary>
        private readonly Dictionary<ChatTurn, (string Root, string Checkpoint)> _turnSnapshots = [];
        private Func<AppSettings> _settings;
        private CancellationTokenSource _cts;
        private string _workspace = "";
        private string _sessionId = LoopRef.LegacyId;
        private string _model = "";
        private string _effort = "";
        /// <summary>正在跑的那一轮实际用的模型/强度/上下文窗口；空模型 = 没在跑（详情页回落到下拉值）。</summary>
        private string _activeModel = "";
        private string _activeEffort = "";
        private int _activeContextLimit;
        private string _imageModel = "";
        private string _imageProfile = "";
        private Form _imagePicker;
        // 生图模型改为上拉菜单，点图标按钮展开（省工具栏宽度）
        private string _lastCost = "—";
        private int? _contextTokens;

        private bool _fillingImages;
        private ModelPicker _picker;
        private bool _iterating;
        private bool _repoBusy;
        private bool _hasChanges;
        private bool _hasRollback;
        /// <summary>要提交的仓库只有本地副本（没有 origin 或 origin 是官方仓库）：推送按钮灰掉并说明原因。</summary>
        private bool _pushBlocked;
        private string _pushNote = "";
        private bool _layoutReady;
        private DateTime _lastCheckpointUtc;
        /// <summary>Initialize 读出的对话条目：模型恢复 / 历史加载 / 冷启动整理共用一次文件解析。</summary>
        private List<ChatEntry> _loadedEntries;

        /// <summary>「后台」页：宿主后台命令明细（标签、状态、已跑时长、日志路径）。</summary>
        private BackgroundTasksView _tasksView;

        /// <summary>运行中提交的文本排队（含 /complain 投递）：Enter 走「立即」插到下一步，Ctrl+Enter 等本轮返回。</summary>
        private readonly OpenLoop.Service.Pending.PendingQueue _queue = new();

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
            ApplySidebarCorners(_targetSplit);
            _txtInput.VerifyKeyboard += OnComposerKeyboard;
            // 后台命令明细页（Shell background=true）：任务由 I 的快照推进来，点日志进「文件」页
            _tasksView = new BackgroundTasksView { Dock = DockStyle.Fill, Visible = false };
            _tasksView.OpenLog = ShowFilePage;
            _tasksView.KillTask = t => KillBackgroundTask(t);
            _sideHost.Controls.Add(_tasksView);
            // 「后台」页按需出现：有后台命令在跑时才插这一页（见 ApplyTasks）
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Busy => AnyBusy;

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

        /// <summary>只有选中的标签页持续渲染：切走暂停（Loop 轮照常写数据，切回滚到底再按最新数据重建）。
        /// 与 Worker 的 SessionView.SetActive 同一口径。</summary>
        internal void SetActive(bool active) => _chat.SuspendRendering = !active;

        /// <summary>平铺方块里点了聊天区的链接：方块放不下侧栏，宿主先把会话挂回普通标签页再走同一套分流。</summary>
        internal void OpenLinkFromTile(ChatLinkClickedEventArgs e) => OnChatLinkClicked(_chat, e);

        /// <summary>平铺方块里点了 markdown 表格标签：同上，挂回普通标签页后照常走 /loopapp 流程。</summary>
        internal void OpenTableFromTile(ChatTableAppClickedEventArgs e) => OnChatTableAppClicked(_chat, e);

        /// <summary>全文搜索结果点进来：跳到第 turn 轮 step 步并高亮关键字（0 起轮号；step 0 = 用户消息/回复）。</summary>
        internal bool JumpToHit(int turn, int step, string query)
        {
            if (_chat == null || _chat.IsDisposed) return false;
            // 会话页在后台会暂停渲染：先恢复，否则滚到的行还没实例化，高亮无处可刷
            _chat.SuspendRendering = false;
            return _chat.JumpToHit(turn, step, query);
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

            // 板身份与裸短 id 都归一再比（会话 id 自带 A-/I- 前缀）：与 I 侧 WorkerSessionReader 同口径。
            static string Bare(string sid) => AgentIdentity.Bare(sid ?? "");
            // session="self"/"本会话"：上下文被压缩后模型未必记得自己的 id
            if (SessionQuery.IsSelf(title)) title = _sessionId;
            string key = Bare(title);
            if (key.Length == 0)
                return SessionMemoryTool.Listing(sessions) + WorkerListing(read)
                       + (peers.Count > 0 ? "\n\n" + LoopCollabHost.Listing(peers) : "");
            // 本会话自己的轮次也能读：上下文被压缩丢掉（「较早的对话已省略」）时只剩这条路能读回任务，
            // 与 I 侧 LoopSessionHost.ReadSession 同口径（列清单时仍不重复列自己）。
            string self = Bare(_sessionId);
            if (self.Length > 0 && self.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                return LoopCollabHost.Describe(this, offset, step, count, steps, query);
            var session = sessions.FirstOrDefault(s => string.Equals(s.Title, title, StringComparison.OrdinalIgnoreCase))
                ?? sessions.FirstOrDefault(s => string.Equals(Bare(s.Id), key, StringComparison.OrdinalIgnoreCase))
                ?? sessions.FirstOrDefault(s => Bare(s.Id).StartsWith(key, StringComparison.OrdinalIgnoreCase));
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

            var peer = peers.FirstOrDefault(v => string.Equals(Bare(v.SessionId), key, StringComparison.OrdinalIgnoreCase))
                       ?? peers.FirstOrDefault(v => Bare(v.SessionId).StartsWith(key, StringComparison.OrdinalIgnoreCase))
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

        /// <summary>/new：开一个新的空 Loop 会话（沿用当前模型与强度）。第三参数 true = 这条请求是宿主拼的（/review 的盘点清单），按宿主提示落进会话。</summary>
        internal event Action<LoopView, string, bool> NewSessionRequested;

        /// <summary>「改进此页」：请求宿主针对本 Loop 聊天页/面板起一个改进会话（第二参数 = 界面区域描述）。</summary>
        internal event Action<LoopView, string> ImprovePageRequested;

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
            // 聊天流自己有右键（行内操作菜单）：命中 _chat 时让给 ChatFlow，别双弹
            if (region == "Panel1" && _chat != null &&
                _chat.RectangleToScreen(_chat.ClientRectangle).Contains(split.PointToScreen(e.Location)))
                return;
            var item = new AntdUI.ContextMenuStripItem(Localization.T("改进此面板"))
            { ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text) };
            AntdUI.ContextMenuStrip.open(split, selected =>
            {
                if (selected?.ID == "improve") ImprovePageRequested?.Invoke(this, menu(region));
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
                    if (selected?.ID == "improve") ImprovePageRequested?.Invoke(this, region);
                }, new AntdUI.IContextMenuStripItem[] { item });
            };
        }

        /// <summary>/complain：把对 Loop 表现的不满交给壳新起一个 Loop 会话处理（与 Worker 同一条路径）。</summary>
        internal event Action<string> ComplaintRequested;

        /// <summary>要展开左栏（目标编辑）或右侧栏：平铺方块放不下侧栏，宿主据此挂回普通标签页。</summary>
        internal event Action NeedsFullView;

        /// <summary>标题（重新总结后）变了：宿主用它刷新标签页文本。</summary>
        internal event Action<string> TitleChanged;

        /// <summary>旁路一轮跑完（结果落进会话历史，但不开标签页；结果留在侧栏「旁路」页）。签名同 SessionView.SideWorkEvicted。</summary>
        internal event Func<string, IReadOnlyList<ChatTurn>, string, string, string, string> SideWorkEvicted;

        /// <summary>运行状态变了：宿主用它刷新标签页图标的颜色。</summary>
        internal event Action<LoopView> StateChanged;

        /// <summary>当前轮状态（Running=运行中，Done=上一轮正常收尾，Interrupted=停止/失败）。</summary>
        internal SessionState State { get; private set; }

        /// <summary>最近一轮非正常中止（接口报错/额度耗尽等，不含用户停止）：平铺视图据此画警示色外框。</summary>
        internal bool Failed { get; private set; }

        /// <summary>平铺视图「会话信息」tooltip：上下文占用与上限（模型/强度用已有的 Model/Effort）。</summary>
        internal int ContextTokens => _contextTokens ?? 0;
        internal int ContextLimitUsed => DetailContextLimit();

        internal IReadOnlyList<ChatTurn> Turns => _book.Turns;

        /// <summary>Book 已被宿主释放（内存压力下降级）：只剩轮数计数，点开会话时重建。</summary>
        internal bool BookReleased { get; private set; }
        internal int ReleasedBookTurns { get; private set; }

        /// <summary>全会话累计步数：各轮工具步数之和（回调轮不算，与详情页口径一致）。</summary>
        internal int TotalSteps
        {
            get
            {
                int steps = 0;
                foreach (var turn in _book.Turns)
                    if (turn.User != null) steps += turn.ToolStepCount;
                return steps;
            }
        }

        /// <summary>平铺视图只读最新一轮用；与会话的 Session.Book 同形。</summary>
        internal ChatTurnBook Book => _book;

        /// <summary>
        /// 内存压力下的降级（Book LRU，宿主调用）：把整份历史从内存里放下，只留轮数计数
        /// （会话列表/关系图/平铺的步数与轮数不缺）。重开时 <see cref="RestoreBookAsync"/> 按
        /// chats 文件重建——用户接受「点开历史会话时有加载延迟」。运行中不降级（轮次还在写 _book）。
        /// </summary>
        internal void ReleaseBook()
        {
            if (BookReleased || _running || _sideBtw.Busy) return;
            ReleasedBookTurns = _book.Turns.Count;
            _book.Clear();
            BookReleased = true;
        }

        /// <summary>历史轮次按全局设置落定默认折叠状态：ChatFlow 对未设值轮次按「有时间线就展开」兜底，不认设置。
        /// 冷历史保持一律收起（降低打开历史时的渲染量），不受设置影响。</summary>
        private List<ChatTurn> WithDefaultThinking(List<ChatTurn> turns, bool cold = false)
        {
            if (cold) return turns;
            bool expanded = _settings().ThinkingExpandedByDefault;
            foreach (var t in turns) t.ThinkingExpanded = expanded;
            return turns;
        }

        /// <summary>点开已被降级的会话页：按对话文件重建整份历史（与 Initialize 同一条投影路径）。</summary>
        internal async Task RestoreBookAsync()
        {
            if (!BookReleased || IsDisposed) return;
            BookReleased = false;
            int turns = ReleasedBookTurns;
            ReleasedBookTurns = 0;
            var entries = await Task.Run(() => ChatHistory.Read(_workspace, _sessionId));
            _book.ReplaceAll(WithDefaultThinking(ChatStore.Turns(entries, ChatHistory.PathFor(_workspace, _sessionId))), null);
            if (_book.Turns.Count == 0 && turns > 0)
                OpenLoop.Service.Logging.AppLog.Warn(
                    $"Loop 会话 {_sessionId}（{_workspace}）重建历史为空（降级前 {turns} 轮），对话文件读取失败或为空");
            RestoreTurnCheckpoints();
            if (_book.Turns.Count > 0)
            {
                _chat.SuspendRendering = true;
                try { _book.RaiseChanged(); }
                finally { if (!IsDisposed) _chat.SuspendRendering = false; }
                _chat.ScrollToEnd();
            }
            // 重建后轮数对不上（期间 I 又写了几轮）：以重建结果为准把账本步数刷一次
            if (_book.Turns.Count != turns)
                LoopIndex.Touch(_workspace, _sessionId, _book.Turns.LastOrDefault(t => t.User != null)?.ToolStepCount);
        }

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
            _imageProfile = current.ImageProfile ?? "";
            _loadedEntries = entries;

            _picker.OnlyFree = current.OnlyFreeModels;

            FillProviders();
            // 会话恢复的模型可能属于某个提供商：提供商下拉也跟着选中它（此前一律停在「全部提供商」）。
            // 用 Select 而不是 FillModels：程序性选中要原样保留模型，不能退回该提供商的第一条。
            _model = _picker.Select(_model);
            FillImages();
            SelectEffort(_effort);
            SelectTips.Bind(_tips, _selProvider, _selModel);
            // 强度下拉是「图标 + 一个字」的窄控件：提示写「思维强度：高」+ 一句解释
            SelectTips.Bind(_tips, Localization.T("思维强度"), Localization.T("EffortHint"), _selEffort);
            _tips.SetToolTip(_btnImage, Localization.T("生图模型"));
            _tips.SetToolTip(_btnAttach, Localization.T("添加附件（也可拖放或粘贴文件/图片）"));
            AttachmentsUi.EnableDrop(_inputArea, AddDroppedFiles);
            _tips.SetToolTip(_btnIterate, Localization.T("先出计划（谁升版、改了什么），确认后编译并换 A/I，最后重启壳（界面会短暂退出）"));
            _tips.SetToolTip(_btnCommit, Localization.T("提交托管仓库里的改动（工作树干净时不可用）"));
            _tips.SetToolTip(_btnPush, Localization.T("提交并推送到远端（工作树干净时不可用）"));
            _tips.SetToolTip(_btnRollback, Localization.T("把 A/I 退回上一版本，壳保持当前版本（没有上一版本时不可用）"));
            _tips.SetToolTip(_switchDOutside, Localization.T("OutsideWriteWorkspaceHint"));
            _tips.SetToolTip(_switchDSensitive, Localization.T("SensitiveWorkspaceHint"));
            _tips.SetToolTip(_switchDSecurityReview, Localization.T("SecurityReviewWorkspaceHint"));
            SyncRepoButtons();
            _pending.Bind(_queue);
            _pending.EditRequested += BeginEdit;
            _pending.ImmediateRequested += OnImmediateRequested;
            _pending.SendNowRequested += OnQueueSendNow;
            // 方案 B：队列行的增改删都以 I 的 Pending 为准；本机只驱动 I 的 /pending 端点。
            _pending.Removed += item =>
            {
                DropEdit(item);
                int index = IndexOfQueued(item);
                if (index >= 0) _ = PendingOpAsync(index, "remove");
            };
            // 启动时先看 I 的快照：I 内存里的 Pending 是真相源，PendingStore 只是旧版本镜像缓存。
            // 这里不发起网络请求，首次拿到快照时 MirrorPending 会用 I 的 Pending 覆盖这份缓存。
            var savedQueue = PendingStore.Load(_workspace, _sessionId);
            _queue.Restore(savedQueue.Items, savedQueue.Paused);
            _queue.Changed += () =>
            {
                if (!_mirrorFromSnapshot) PendingStore.Save(_workspace, _sessionId, _queue);
            };
            _pending.Sync();
            _txtInput.TextChanged += (_, _) => { UpdateSendButton(); UpdateCommandPopup(); };

            // 历史加载只做轮次投影（不重复读文件）：Initialize 开头读的那份 entries 在这里消费掉；
            // transcript 延迟回读需要文件路径，一起传下去
            // 冷历史（小账本里最后活动早于本次壳启动）：打开时折叠区/代码块一律默认收起，降低历史渲染量
            bool cold = (LoopIndex.List().FirstOrDefault(i => LoopIndex.Match(i, _workspace, _sessionId))?.UpdatedAt
                        ?? DateTimeOffset.Now).LocalDateTime < MainForm.ProcessStart;
            _book.ReplaceAll(WithDefaultThinking(ChatStore.Turns(_loadedEntries, ChatHistory.PathFor(_workspace, _sessionId)), cold), null);
            RestoreTurnCheckpoints();
            _chat.ColdLoadMode = cold;
            if (cold)
                foreach (var t in _book.Turns) t.ColdLoad = true;
            ChatStore.PruneCold(_workspace, _sessionId, _model, _book.Turns, _loadedEntries);
            _loadedEntries = null;   // 只在 Initialize 用这一次，别让它挂着几十 MB 不放
            RefreshStartedAt();
            if (_book.Turns.Count > 0)
                LoopIndex.Touch(_workspace, _sessionId, _book.Turns.LastOrDefault(t => t.User != null)?.ToolStepCount);
            _chat.PlaceholderText = Localization.T("NoMessages");
            _chat.UndoRequested += OnChatUndo;
            _chat.CopyRequested += OnChatCopy;
            _chat.LinkClicked += OnChatLinkClicked;
            _chat.SessionTitle = id => (FindForm() as MainForm)?.SessionTitleById(id);
            _chat.SessionMention = title => (FindForm() as MainForm)?.SessionMentionTarget(title);
            _chat.TableAppClicked += OnChatTableAppClicked;
            _chat.ImagePreviewRequested += (_, e) => ImageRowPreview.Show(_chat, e);
            _chat.ThinkingClicked += OnChatThrottleClicked;
            _chat.ThinkingActionClicked += (_, _) => SendThinking(SessionView.ThinkingFinishText);
            _chat.ThinkingMenuRequested += OnChatThinkingMenu;
            _chat.SetThinkingActionText(Localization.T("让他收尾"));
            // 工具栏「操作」下拉与右键菜单的「操作」子菜单共用同一组动作
            _chat.SelectionActions = [new ChatSelectionAction("copy", Localization.T("复制")), new ChatSelectionAction("worker", Localization.T("转给 worker")), new ChatSelectionAction("delete", Localization.T("删除"))];
            _chat.SelectionActionRequested += (_, e) => RunSelectionAction(e.Key);
            _chat.SelectionModeChanged += (_, _) =>
            {
                if (_chkSelect.Checked != _chat.ShowSelection) _chkSelect.Checked = _chat.ShowSelection;
            };
            _chat.SelectionChanged += (_, _) => UpdateSelectionMenu();
            _chat.FlashInterval = SessionView.FlashIntervalMs(_workspace);   // 工具闪现区节拍（账本可演化）
            _chat.Bind(_book);
            // 调查卡（AskUser）：与 Worker 会话页同一套投影与回写；Loop 的卡落在本工作区 .openloop/loop/surveys
            _chat.SurveySubmitted += OnSurveySubmitted;
            OpenLoop.Core.Store.SurveyStore.Changed += OnSurveyChanged;
            _chat.SurveySkipped += (_, _) => { };
            LoadSurveys();
            UpdateSelectionMenu();
            _tips.SetToolTip(_btnSummary, Localization.T("用当前模型重新总结会话标题"));
            // SplitContainer 面板的「改进此面板」：宿主取 Panel 内 Dock=Fill 的内容控件，右键在聊天流/侧栏/目标面板上呼出
            AttachSplitMenus(region => region switch
            {
                "Panel1" => "目标面板（左栏）",
                "Panel2" => "右侧栏",
                _ => region
            });
            AttachPanelMenu(_side, "右侧栏");
            AttachPanelMenu(_targetPane, "目标面板（左栏）");
            string savedTitle = LoopIndex.Title(_workspace, _sessionId);
            // 标题格式与 Worker 对齐（工作区文件夹名 · 内容简述），Loop 身份靠页头图标与颜色
            _lblTitle.Text = Session.ComposeTitle(_workspace, savedTitle);
            // 建会话时的占位标题不算：旧会话的「反馈 15:19」这类标题打开时补一次
            //（标题为空也一样：这类会话往往从没成功生成过标题，打开时补比永远空着好；
            // 每个会话本进程只补一次，反复开不该反复打模型）
            if (!LoopIndex.HasTitle(_workspace, _sessionId) && _book.Turns.Count > 0
                && TitleBackfill.Mark(_workspace, _sessionId))
                _ = SummarizeTitleAsync(notify: false);
            _chat.ScrollToEnd();

            _lblStatus.TextChanged += (_, _) => ApplyDetail();
            _sideBtw.OwnerId = _sessionId;
            _sideBtw.Initialize(_workspace, settings);
            _sideBtw.HostTitle = _lblTitle.Text;   // 旁路审批弹框标注来源会话
            // 旁路一轮跑完：结果留在右侧栏「旁路」页（不摘标签、不开会话页），
            // 同时落一份会话历史——用户要翻的时候去会话列表找得到，可继续对话
            _sideBtw.Completed += (turns, model, effort) =>
            {
                string sessionId = SideWorkEvicted?.Invoke(_workspace, turns, model, effort, _sessionId);
                _sideBtw.LandToSession(sessionId);
            };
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
            // 目标面板 gutter 表格图标：与聊天区表格标签同一条宿主直渲路径（不占主会话、不走模型）
            _targetPane.TableAppRequested += table => OpenTableInLoopApp(table);
            // 文件夹管理器里单击/右键打开文件：换成本会话的文件目标（面板不另开）
            _targetPane.FileOpenRequested += path => OpenTarget(TargetSpec.FileKind, path);
            // 标题栏右键「改进此页」：与面板本体右键同一对象
            _targetPane.ImproveRequested += () => ImprovePageRequested?.Invoke(this, "目标面板（左栏）");
            _harness.EditTargetRequested += kind => OpenTarget(kind);
            _harness.AssistRequested += page => HarnessAssistRequested?.Invoke(page);
            ApplyDetail();
            UpdateSendButton();
            _ = RefreshRepoActionsAsync();

            ModelCatalog.Changed += OnCatalogChanged;
            // OpenCode 目录是异步刷新的（Build 里 EnsureFresh 触发）：目录就绪/重刷后重填下拉，
            // 否则 opencode 刚重启时目录为空，页面已经填过一次就永远空着。
            OpenLoop.Service.Models.OpenCodeHub.Changed += OnCatalogChanged;
            Disposed += (_, _) =>
        {
            ModelCatalog.Changed -= OnCatalogChanged;
            OpenLoop.Service.Models.OpenCodeHub.Changed -= OnCatalogChanged;
            _targetPane.Shutdown();
            ReleaseHeldEditThenDispose();
        };
        }

        /// <summary>Harness 配置窗体里点了「让Agent辅助我配置」：宿主另起一个 Loop 会话按那一页逐项改。</summary>
        internal Action<string> HarnessAssistRequested;

        private void OnSummarize(object sender, EventArgs e) => _ = SummarizeTitleAsync();

        /// <summary>侧栏页签右键「改进此页」：对象是当前选中的侧栏页。</summary>
        protected override void RequestImproveSidePage(string region)
            => ImprovePageRequested?.Invoke(this, string.IsNullOrEmpty(region) ? "" : "侧栏「" + region + "」页");

        /// <summary>平铺视图方块标题右键「总结标题」：强制重算一次。</summary>
        internal void Retitle() => _ = SummarizeTitleAsync();

        /// <summary>重命名框「让AI总结」：用本会话当前模型/轮次取标题，只返回文本。</summary>
        internal Task<string> SuggestTitleForRename()
            => SessionView.SuggestTitleAsync(_settings, _workspace, _model, _book.Turns);

        /// <summary>标题以 loops.json 为准（I 自动生成的、手动总结的都写在那里）：轮次收尾后回显一次。</summary>
        private void AdoptTitle()
        {
            string title = LoopIndex.Title(_workspace, _sessionId);
            if (string.IsNullOrWhiteSpace(title)) return;
            string shown = Session.ComposeTitle(_workspace, title);
            if (string.Equals(shown, _lblTitle.Text, StringComparison.Ordinal)) return;
            _lblTitle.Text = shown;
            TitleChanged?.Invoke(shown);
        }

        /// <summary>
        /// 用当前模型把这段 Loop 对话总结成标题，覆盖页头并记进 loops.json（与 Worker 同一份生成逻辑）。
        /// 自动生成在 I 的首轮收尾做，这里只剩手动重算与旧占位标题的补一次；失败静默、不重试。
        /// </summary>
        private Task SummarizeTitleAsync(bool notify = true)
            => SessionView.GenerateTitleAsync(_settings(), _workspace, _model, _book.Turns,
                LoopIndex.Title(_workspace, _sessionId),
                title =>
                {
                    LoopIndex.Rename(_workspace, _sessionId, title);
                    OpenLoop.Service.Web.SessionBoard.TitleChanged(BoardId(), title, remote: true);
                    _lblTitle.Text = Session.ComposeTitle(_workspace, title);
                    TitleChanged?.Invoke(_lblTitle.Text);
                    return _lblTitle.Text;
                }, "生成 Loop 标题", notify, Notify);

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

        /// <summary>平铺视图方块队列栏的「立即发送」。</summary>
        internal void TileQueueSendNow(OpenLoop.Service.Pending.PendingItem item) => OnQueueSendNow(item);

        /// <summary>平铺视图方块队列栏的「删除」。</summary>
        internal void TileQueueRemoved(OpenLoop.Service.Pending.PendingItem item)
        {
            DropEdit(item);
            int index = IndexOfQueued(item);
            if (index >= 0) _ = PendingOpAsync(index, "remove");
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
            // 方案 B：运行中直接交给 I 入 Pending（唯一真相源），回包镜像；壳不再本机入队/打断。
            _ = EnqueueViaIAsync(body, "task", immediate, null, null);
            if (fromInput) _txtInput.Clear();
            return immediate ? "已插队，本轮收尾后立刻发送" : "已入队，本轮结束后发送";
        }

        /// <summary>平铺方块输入框回车：与输入框同一套分流（/命令、排队、软打断），不直接当任务发。</summary>
        internal void SubmitText(string text, bool immediate = true)
        {
            ComposerInput.Text = text;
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
            // 方案 B：外部投递交给 I 的 /notice 入队（自动提示语义），回包镜像；壳不再本机入队/续发。
            _ = NoticeViaIAsync(text, noticeKind ?? "task");
        }

        internal bool Running => _running;

        /// <summary>还在等回调的后台命令数（I 侧快照）：空闲时标签页与列表显示「等待回调」。</summary>
        internal int Waiting { get; set; }

        /// <summary>发起方还在等几个协作会话的回调（I 侧快照）：标签页显示「· 协作 N」。</summary>
        internal int CollabWaiting { get; set; }

        /// <summary>运行中静默超过账本阈值（I 侧快照）：标签页换 zzZ、平铺视图淡橙高亮。</summary>
        internal bool Sleeping { get; set; }

        /// <summary>展示状态：运行中照旧；空闲但有回调在等时是「等待回调」，与正常停止区分（列表可按它筛选）。</summary>
        internal SessionState DisplayState => State == SessionState.Running || (Waiting == 0 && CollabWaiting == 0)
            ? State
            : SessionState.Waiting;

        /// <summary>后台明细的签名（标签/PID/超时态）：只在变化时重建侧栏「后台」页的控件。</summary>
        internal string BackgroundSig { get; set; } = "";
        internal string Title => LoopIndex.Title(_workspace, _sessionId);

        /// <summary>派生用途（SessionLineage.Purpose：fork / btw / collab / complain / transfer / target-edit）：图标据此区分分叉与旁路。</summary>
        internal string Purpose => global::OpenLoop.Service.Storage.SessionLineage.Get(_sessionId)?.Purpose ?? "";

        internal bool IsFork => string.Equals(Purpose, global::OpenLoop.Service.Storage.SessionLineage.Fork,
            StringComparison.OrdinalIgnoreCase);

        internal bool IsBtw => string.Equals(Purpose, global::OpenLoop.Service.Storage.SessionLineage.Btw,
            StringComparison.OrdinalIgnoreCase);

        /// <summary>宿主注入：点会话通知回到本 Loop 会话的页面（页签已关掉就重新挂上）。</summary>
        internal Func<bool> ActivatePage { get; set; }

        /// <summary>同工作区的其他 Loop 会话（宿主注入）：@ 引用与 ReadSession 的清单用。</summary>
        internal Func<IReadOnlyList<LoopView>> CollabPeers { get; set; }

        /// <summary>全部已登记的 Loop 会话（宿主注入）：ReadSession 要能看到 Loop 会话，不再只看 Worker 会话。</summary>
        internal Func<IReadOnlyList<LoopView>> Loops { get; set; }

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

            // 方案 B：自动提示交给 I 的 /notice 入队（I 侧按「立即 + Auto」处理并驱动打断），回包镜像。
            _ = NoticeViaIAsync(text, kind ?? "collab");
        }

        /// <summary>
        /// 方案 B：续发已由 I 侧轮后 TakeBatch 负责，壳不再从本机队列取批次发送。
        /// 保留入口供既有调用方编译，实际只做一次队列栏同步（镜像会以最新快照为准）。
        /// </summary>
        private void DrainQueue()
        {
            if (IsDisposed) return;
            _pending.Sync();
        }

        /// <summary>停止当前轮，并暂停自动续跑（队列保留），与 Worker 一致。</summary>
        public void Stop()
        {
            _userEpoch++;
            _stopping = true;
            _queue.Paused = true;
            // 轮次跑在 I：转投 API 硬停，同时取消本地轮询循环（cursors/轮询 token 不留悬空）
            StopRemote();
            UpdateSendButton();
        }

        /// <summary>被 Stop 暂停的队列（与 Worker 同一判据：批量「继续」按它决定出不出现）。</summary>
        internal override bool QueuePaused => _queue.Paused;

        /// <summary>恢复被 Stop 暂停的队列：交 I 的 /resume（与 Worker 的 A 侧同一语义），回包镜像。</summary>
        internal override void ResumeQueue() => _ = ResumeQueueAsync();

        private async Task ResumeQueueAsync()
        {
            try
            {
                var snapshot = await SessionClient.SessionResumeAsync(_sessionId);
                if (snapshot == null) return;
                _queue.Paused = false;
                Remote.ApplySnapshot(new Remote.LoopRemoteSnapshot(snapshot));
            }
            catch (Exception ex)
            {
                AppLog.Warn("恢复排队失败：" + ex.Message);
                Notify(Localization.T("恢复排队失败"), ex.Message, error: true);
            }
        }

        public void Shutdown()
        {
            _userEpoch++;
            _closed = true;
            _cts?.Cancel();
            OpenLoop.Service.Web.SessionBoard.Leaving(BoardId(), LastWords(), remote: true);
            // 旁路还没落过会话历史的：关壳前落一份，别丢结果（已落过的只留在会话历史里）
            var side = _sideBtw.Snapshot();
            if (side.Count > 0 && !_sideBtw.Landed)
                SideWorkEvicted?.Invoke(_workspace, side, _sideBtw.Model, _sideBtw.Effort, _sessionId);
            _sideBtw.Shutdown();
            CloseBrowserPage();
            SaveLoopChat();
        }

        /// <summary>崩溃兜底：把索引（标题/步数）立刻落一次（正文由 I 自己按 checkpoint 写）。</summary>
        internal void FlushNow()
        {
            if (_book.Turns.Count == 0) return;
            SaveLoopChat();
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

        /// <summary>
        /// 只落索引（标题/步数/项目），不写对话正文：轮次循环与历史都只在 I，I 自己按 checkpoint 节拍
        /// 写同一份 chats 文件。壳是纯轮询视图，再整表写一次只会用较旧的视图覆盖 I 刚写完的内容
        /// （缺 transcript 时只靠 CarryTranscripts 兜底，先后顺序决定谁留下）。
        /// </summary>
        private void SaveLoopChat()
        {
            // 壳只是轮询视图：本地 book 为空不代表会话真的没内容（I 可能还没回快照、历史还没加载）。
            // 以前在这里删账本与对话文件，会把 I 刚建好的会话连标题一起抹掉（I-8c9493af：对话文件在、
            // loops.json 没有、标题永远停在占位名）。空会话本来就没有账本条目，删除交给用户的删除动作。
            if (_book.Turns.Count == 0) return;
            _lastCheckpointUtc = DateTime.UtcNow;
            // 步数取「上一轮」与「正在跑的这轮」的较大者，与 Worker 的 Persist 同口径
            int steps = Math.Max(_book.Turns.LastOrDefault()?.ToolStepCount ?? 0,
                _book.Turns.Count > 1 ? _book.Turns[^2].ToolStepCount : 0);
            LoopIndex.Touch(_workspace, _sessionId, steps);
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
            BeginInvoke(new Action(RefreshNarrow));
            if (_explorerWanted && !_targetPane.IsExpanded) ApplyExplorerLayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_layoutReady) ApplyLayout();
            ApplyTargetLayout();
            RefreshNarrow();
            if (_cmdPopup.IsOpen) _cmdPopup.PlaceAbove(_inputArea);
        }

        private async void SendAsync(string text = null, IReadOnlyList<string> files = null)
        {
            // 这一批是不是宿主消息（DrainQueue 里整批 Auto）：先取走并复位——
            // 下面若因运行中早退，标记也不能漏给下一条用户消息（与 SessionView.SendTask 同一顺序）
            bool notice = _noticeBatch;
            string noticeKind = _noticeKind;
            _noticeBatch = false;
            _noticeKind = null;
            if (_running) return;
            _userEpoch++;

            bool fromInput = text == null;
            text = (fromInput ? _txtInput.Text : text).Trim();
            bool fromComposer = files == null;
            var pendingFiles = (files ?? _attachments).ToList();
            if (text.Length == 0 && pendingFiles.Count == 0) return;
            // 宿主消息与用户消息完全分开：附件绝不跟随宿主消息发出（与 A 侧同一口径）
            bool directiveSent = false;
            if (notice)
            {
                pendingFiles.Clear();
                fromComposer = false;
            }
            else
            {
                // TCF：面板开着且目标变了时带启用提示；宿主提示不拼
                text = WithTargetDirective(text, out directiveSent);
                // 用户主动发送：恢复自动跟随（收尾的 ScrollToAnswerStart 曾把它置 false）；
                // 宿主自动消息（notice）不抢滚动位置
                _chat.ScrollToEnd();
            }

            // Loop 的轮次循环只跑在 I（LoopSessionHost），壳只是轮询视图（LoopView.Remote.cs）。
            // 壳内本地运行时已退役：I 不可达时明确报错，不再在壳里跑一份（docs/AUDIT-PARITY.md）。
            SendRemoteOrLocalAsync(text, fromInput, notice, noticeKind, pendingFiles, fromComposer, directiveSent);
        }

        /// <summary>远端发送的 async 包装：先 ping（短超时）；I 不可达就明确报错，不回落本地运行时。</summary>
        private async void SendRemoteOrLocalAsync(string text, bool fromInput, bool notice, string noticeKind,
            List<string> pendingFiles, bool fromComposer, bool directiveSent)
        {
            if (!await RemoteAvailableAsync())
            {
                // 方案 B：_queue 只是 I 的镜像，不能当真相源塞消息（下次快照会覆盖导致丢失）。
                // I 不可达就把正文/附件放回输入框，提示用户重试。
                if (!string.IsNullOrWhiteSpace(text) && _txtInput.Text.Trim().Length == 0)
                    _txtInput.Text = text;
                if (pendingFiles is { Count: > 0 })
                {
                    _attachments.AddRange(pendingFiles);
                    UpdateAttachments();
                }
                SetRunning(false);
                Failed = true;
                SetState(SessionState.Interrupted);
                _lblStatus.Text = Localization.T("状态: error");
                Notify(Localization.T("Loop 不可用"),
                    Localization.T("I 进程未就绪（Loop 会话跑在 I）：稍后重试，或等壳重启后 I 起来再发。"),
                    error: true);
                return;
            }
            // 方案 B：队列是 I 的镜像、续发由 I 负责；空闲开新轮不需要 immediate 标记（I 空闲分支直接 Start）。
            SendRemoteAsync(notice ? noticeKind ?? "host" : "task", text, pendingFiles.ToList(),
                fromComposer, immediate: false, noticeKind: notice ? noticeKind : null, directiveSent: directiveSent);
        }

        /// <summary>失败轮的正文：只写失败原因，跑了几步看思维链区。</summary>
        internal static string FailedText(string error)
            => OpenLoop.Core.Messages.ServerNotice.FailedPrefix + error;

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

        /// <summary>调查卡（AskUser）：与本会话的轮次一起渲染；数据在 .openloop/loop/surveys/&lt;会话&gt;.json。</summary>
        private void LoadSurveys()
        {
            if (string.IsNullOrWhiteSpace(_workspace) || string.IsNullOrWhiteSpace(_sessionId)) return;
            _chat.SetSurveys(SurveyCards.Build(
                OpenLoop.Core.Store.SurveyStore.Load(_workspace, _sessionId)));
        }

        private void OnSurveyChanged(string workspace, string sessionId)
        {
            if (!string.Equals(workspace, _workspace, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(sessionId, _sessionId, StringComparison.Ordinal)) return;
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { BeginInvoke(new Action(LoadSurveys)); return; }
            LoadSurveys();
        }

        private void OnSurveySubmitted(object sender, ChatSurveyEventArgs e)
            => OpenLoop.Core.Store.SurveyStore.Answer(_workspace, _sessionId, e.Survey.Id, SurveyCards.SummaryOf(e));

        private List<LlmMessage> BuildHistory() => ChatStore.History(_book.Turns);

        private void FillProviders()
        {
            _picker.FillProviders();
            // 服务型插件/dsh 就绪后提供商列表会多出分组，模型列表也得跟着重填一次
            PluginRefill.WhenReady(this, () =>
            {
                _picker.FillProviders();
                // 插件/服务型提供商就绪后若只是重填下拉而不按模型反查，下拉会退回第 0 项「全部提供商」（FillProviders 只按当前选中保留），
                // 每轮 OnCatalogChanged 也会重沿这条回落。用 Select：按当前模型（运行中按实际在跑的）反查提供商并原样保留模型。
                string keep = string.IsNullOrWhiteSpace(_activeModel) ? _model : _activeModel;
                string filled = _picker.Select(keep);
                if (string.IsNullOrWhiteSpace(_activeModel)) _model = filled;
            });
        }

        private void OnProviderChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_picker.Filling) return;
            FillModels(images: false);
        }

        private void FillModels(bool images = true)
        {
            string filled = _picker.FillModels(_model);
            // 运行轮期间的重填（切提供商 / 插件就绪）不改用户所选：此时显示与采用都以运行轮为准
            if (string.IsNullOrWhiteSpace(_activeModel)) _model = filled;
            if (images) FillImages();
        }

        /// <summary>生图模型下拉按「只看免费」重填（与 Worker 同一口径，不按提供商过滤）；程序性恢复参数时模型侧走 Select，生图侧单独调这里。</summary>
        private void FillImages()
        {
            _fillingImages = true;
            try
            {
                var images = ModelChoices.Images(_settings(), _picker.OnlyFree, _workspace);
                _btnImage.Visible = images.Count > 0;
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
                // 重填提供商只按「当前选中」保留，插件分组尚未就绪时会回落「全部提供商」：
                // 必须像 Initialize 那样按模型反查选中归属的提供商（Select），不能只 FillProviders + FillModels。
                string keep = string.IsNullOrWhiteSpace(_activeModel) ? _model : _activeModel;
                string filled = _picker.Select(keep);
                if (string.IsNullOrWhiteSpace(_activeModel)) _model = filled;
            });
        }

        private void OnModelChanged(object sender, EventArgs e)
        {
            if (_picker.Filling) return;
            // 手选模型后反查并选中它所属的提供商、按新提供商重填模型列表（F-ae6f2e93）
            _picker.OnUserModelSelected(_picker.SelectedModel);
            // 运行中改了也照收：下一轮用它（轮内不拉回，与 Worker 同一口径）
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
            // 运行中改了也照收：下一轮用它（与模型下拉同一口径）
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
                }, _workspace);
            _imagePicker = picker;
            picker.FormClosed += (_, _) => { if (ReferenceEquals(_imagePicker, picker)) _imagePicker = null; };
            picker.PlaceAbove(_btnImage as Control);
            picker.Show(FindForm());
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
            _sideBtw.SetActive(!_upperSplit.Panel2Collapsed && _sideTabs.SelectIndex == _sideWorkPage);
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

        protected override void UpdateSideVisibility(int index)
            => UiTiming.Measure("侧栏切页", () => UpdateSideVisibilityCore(index));

        private void UpdateSideVisibilityCore(int index)
        {
            _detailFlow.Visible = index == 0;
            _sideBtw.Visible = index == _sideWorkPage;
            _sideBtw.SetActive(index == _sideWorkPage);   // 没摆在前台的旁路页不渲染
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
            _puppetView.Visible = _puppetTab && index == PuppetPage;
            if (_puppetView.Visible) { _puppetView.Reload(); _puppetSeenUtc = DateTime.UtcNow; }
            _loopAppView.Visible = _loopAppTab && index == LoopAppPage;
            if (_loopAppView.Visible) { _loopAppView.Reload(); _loopAppSeenUtc = DateTime.UtcNow; }
            _tasksView.Visible = _tasksTab && index == TasksPage;
            if (_tasksView.Visible) _tasksSeenUtc = DateTime.UtcNow;
            if (index == 0)
            {
                ApplyDetail();
                _ = RefreshRepoActionsAsync();
            }
        }

        /// <summary>点击 markdown 表格标签：宿主直接截取表格 markdown 渲染进右侧栏浏览器（不占主会话、不走模型）。</summary>
        private void OnChatTableAppClicked(object sender, ChatTableAppClickedEventArgs e)
        {
            string table = e?.Text;
            if (ChatFlow.ChatMarkdown.FindTables(table).Count == 0) table = ChatFlow.ChatMarkdown.ExtractFirstTable(table);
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

        /// <summary>目标面板 gutter 表格图标 → 宿主直渲：与聊天区表格标签同一路径（LoopAppTable 内部按 openui 模板渲染成 html 表格）。</summary>
        private void OpenTableInLoopApp(string table)
        {
            if (string.IsNullOrWhiteSpace(table)) return;
            ShowBrowser();
            Browser.LoopAppTable(table, "float");
        }

        /// <summary>「后台」页右键「强制结束」：让 I 杀进程树并以宿主消息告知会话。</summary>
        private async void KillBackgroundTask(OpenLoop.Core.Tools.Builtin.BackgroundTaskView task)
        {
            if (task == null || _sessionId == null) return;
            try { await SessionClient.SessionKillBackgroundAsync(_sessionId, task.StartedAtMs); }
            catch (Exception ex)
            {
                OpenLoop.Service.Logging.AppLog.Warn("强制结束后台命令失败：" + ex.Message);
                Notify(Localization.T("强制结束失败"), ex.Message, error: true);
            }
        }

        /// <summary>本会话当前是否卡在本地限流等待里（右键菜单据此追加跳过限流）。</summary>
        private bool _throttleActive;
        /// <summary>「工作中…」指示行的进度后缀（N 步 · M 分钟）：平铺方块里的 ChatFlow 也读这一份。</summary>
        private string _thinkingProgress = "";

        private void SendThinking(string text) => _ = EnqueueViaIAsync(text, "task", true, null, null);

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
            Add(menu, images, Localization.T("催促一下"), false, SessionView.ThinkingHurryText);
            Add(menu, images, Localization.T("让他收尾"), true, SessionView.ThinkingFinishText);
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
                item.Click += async (_, _) =>
                {
                    try
                    {
                        await SessionClient.SessionSkipThrottleAsync(_sessionId, minutes);
                    }
                    catch (Exception ex)
                    {
                        OpenLoop.Service.Logging.AppLog.Warn("跳过限流失败：" + ex.Message);
                        Notify(Localization.T("跳过限流失败"), ex.Message, error: true);
                    }
                };
                menu.Items.Add(item);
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
                SessionLinkActions.ShowMenu(_chat, e.Target, id =>
                {
                    if (FindForm() is MainForm main)
                    {
                        if (!main.OpenSessionById(id))
                            Notify(Localization.T("找不到会话"), id, error: true);
                    }
                });
                return;
            }
            if (e.Kind == ChatTextStyler.ChatLinkKind.Finding)
            {
                FindingLinkActions.ShowMenu(_chat, e.Target, id =>
                {
                    if (FindForm() is MainForm main)
                    {
                        if (!main.OpenFindingById(id, _workspace))
                            Notify(Localization.T("找不到账本条目"), id, error: true);
                    }
                });
                return;
            }

            if (ChatPathActions.HandleClick(this, e.Target, _workspace)) return;
            ShowFilePage(e.Target);
        }

        /// <summary>把本地文件显示在右侧「文件」页（聊天区链接、后台日志路径都走这里）；读不了再问是否用系统程序打开。</summary>
        private void ShowFilePage(string target)
        {
            if (!_fileView.TryShowFile(target, _workspace, out string error))
            {
                // 二进制/太大/解码失败：改问要不要用系统默认程序打开
                ChatPathActions.AskSystemOpen(this, target, _workspace, error);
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

        /// <summary>宿主推来的后台命令明细（与 I 的快照同源）：侧栏「后台」页显示。</summary>
        internal void SetBackgroundTasks(IReadOnlyList<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> tasks)
            => ApplyTasks(tasks);

        private void ApplyDetail()
        {
            UiTiming.Measure("ApplyDetail", () => ApplyDetailCore());
        }

        /// <summary>「跑着的那一轮的参数」是否可用：只有真在跑、且拿得到那一轮的模型时才算
        /// （停止/中断收尾时快照可能与 Stop 赛跑，留下的 running 帧不能当权威值）。</summary>
        private bool HasActiveParams => _running && !string.IsNullOrWhiteSpace(_activeModel);

        /// <summary>详情页显示的模型：跑着的那一轮实际用的为准，不在跑才看下拉。
        /// 不按「_activeModel 有没有值」判断——停止/中断收尾时快照可能与 Stop 赛跑，
        /// 残留一个 running 帧就会把旧模型钉在详情页上，用户以为切了模型没生效。</summary>
        private string DetailModel => HasActiveParams ? _activeModel : _model;

        /// <summary>详情页的上下文窗口：跑着按那一轮开轮时的窗口，不在跑按所选模型算。
        /// 用户刚改了上下文下拉（_ctxOverride 非 0）时优先显示新值：改完立刻有反馈，
        /// 不被下一拍轮询用旧 active 窗口刷回；开轮/收尾（UpdateActiveModel）时清掉交还给快照。</summary>
        private int DetailContextLimit()
            => _ctxOverride > 0
                ? _ctxOverride
                : HasActiveParams && _activeContextLimit > 0
                    ? _activeContextLimit
                    : ModelChoices.ContextLimit(DetailModel, _settings());

        /// <summary>底部模型下拉只在轮次切换（开轮/收尾）时跟着实际在用的那一轮刷一次：
        /// 轮内不跟用户抢——中途选的模型留给下一轮。</summary>
        private void SyncPickerModel()
        {
            string model = DetailModel;
            if (string.IsNullOrWhiteSpace(model)) return;
            if (!string.Equals(model, _picker.SelectedModel, StringComparison.Ordinal))
                _picker.Select(model);   // 内含按模型反查提供商并选中
            // 开轮时以实际在用的为准：外部换过模型，下一轮也跟着它
            if (!string.Equals(model, _model, StringComparison.Ordinal)) _model = model;
            string effort = HasActiveParams ? _activeEffort : _effort;
            if (!string.Equals(effort, _picker.Effort, StringComparison.Ordinal)) _picker.SelectEffort(effort);
            if (!string.Equals(effort, _effort, StringComparison.Ordinal)) _effort = effort;
        }

        private void ApplyDetailCore()
        {
            string effortValue = HasActiveParams ? _activeEffort : _effort;
            string effort = effortValue switch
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

            int contextLimit = DetailContextLimit();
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
            _lblDSessionId.Text = Localization.T("SessionId") + ": " + (string.IsNullOrWhiteSpace(_sessionId) ? "—" : _sessionId);
            _lblDModel.Text = Localization.T("Model") + ": " + (string.IsNullOrWhiteSpace(DetailModel) ? "—" : DetailModel);
            _lblDEffort.Text = Localization.T("Effort") + ": " + effort;
            _lblDCtx.Text = Localization.T("Context") + ": "
                + (_contextTokens.HasValue ? _contextTokens.Value.ToString("N0") : "—")
                + "/" + (contextLimit > 0 ? contextLimit.ToString("N0") : "—");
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
            _lblDCost.Text = Localization.T("Cost") + ": " + _lastCost;
            _lblDStatus.Text = Localization.T("Status") + ": " + status;
            _lblDStarted.Text = Localization.T("Start") + ": " + StartedText();
            // 轮数 = 用户发起的轮次（协作提示也占一轮）；两种步分开数：模型步 = 模型请求数
            // （与折叠头「第 N 步」同源），工具步 = 工具调用数（并行/原生调用会多得多）。
            // 只数界面上真有用户行的轮次：回调轮（SuppressUi）没有用户行，与 Worker 详情页同一口径。
            int rounds = 0;
            int toolSteps = 0;
            int modelSteps = 0;
            foreach (var turn in _book.Turns)
            {
                if (turn.User == null) continue;
                rounds++;
                toolSteps += turn.ToolStepCount;
                modelSteps += turn.ModelSteps;
            }
            _lblDRounds.Text = Localization.T("Rounds") + $": {rounds} · {modelSteps} {Localization.T("ModelSteps")}"
                + $" · {toolSteps} {Localization.T("ToolSteps")}";
            RefreshDetailPerm();
            DetailRows.Fit(_detailGrid, _detailFlow);
        }

        private bool _fillingContext;

        /// <summary>用户刚改的上下文上限（>0 时优先显示）；开轮/收尾快照刷新时清掉交还真实值。</summary>
        private int _ctxOverride;

        /// <summary>详情页工作区行的 tooltip 缓存：只在路径变了才重设，免得高频 ApplyDetail 把 tooltip 顶掉。</summary>
        private string _detailWorkspace = "";

        /// <summary>详情页的上下文下拉：写进设置里的逐模型覆盖，0 = 自动（目录 / 内置表）。
        /// 保存后推给 I 重算会话上限：只写设置的话 I 侧 session.ContextLimit 不变，
        /// 轮询快照回来又把下拉刷回旧档（32K 锁死、改了被改回即此例）。</summary>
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
            // 让 I 侧立即按新覆盖重算会话上限（/model 会走 ModelCatalog.ContextLimit）：
            // 失败也不回滚设置，只留日志；下次开轮/换模型会自然读到新覆盖。
            _ctxOverride = value;
            if (!string.IsNullOrWhiteSpace(_sessionId))
                _ = PushContextLimitAsync(value);
            ApplyDetail();
        }

        /// <summary>把上下文覆盖推给 I：/model 端点重算会话 ContextLimit 并触发 Changed。
        /// 只 ApplySnapshot 让快照统一更新显示：运行中 ActiveContextLimit（当前轮窗口）不变、如实显示旧值；
        /// 空闲时 ActiveContextLimit=0，DetailContextLimit 回退到按新设置算出的值。</summary>
        private async Task PushContextLimitAsync(int value)
        {
            try
            {
                var snapshot = await SessionClient.SessionSetModelAsync(_sessionId, _model, _effort, CancellationToken.None);
                if (snapshot != null)
                    Remote.ApplySnapshot(new Remote.LoopRemoteSnapshot(snapshot));
            }
            catch (Exception ex)
            {
                AppLog.Warn("推送上下文上限失败：" + ex.Message);
            }
        }

        /// <summary>详情页的审批开关：只作用于本 Loop 会话工作区（全局开关在设置里）。</summary>
        private void RefreshDetailPerm()
        {
            var (outside, sensitive) = WorkspacePermissions.Get(_workspace);
            _suspendPermEvents = true;
            _switchDOutside.Checked = outside;
            _switchDSensitive.Checked = sensitive;
            _switchDSecurityReview.Checked = WorkspaceSettings.Load(_workspace)?.SecurityReview
                ?? _settings?.Invoke()?.SecurityReview ?? true;
            _suspendPermEvents = false;
        }

        private void OnDetailSecurityReviewChanged(object sender, EventArgs e)
        {
            if (_suspendPermEvents) return;
            if (string.IsNullOrWhiteSpace(_workspace)) return;
            try
            {
                var result = SettingsMan.Update(SettingsScope.ForWorkspace(_workspace), new SettingsPatch()
                    .SetScalar("SecurityReview", _switchDSecurityReview.Checked));
                if (!result.Ok) AppLog.Warn("保存工作区安全回顾设置失败：" + result.Error);
            }
            catch (Exception ex) { AppLog.Warn("保存工作区安全回顾设置失败：" + ex.Message); }
        }

        private bool _suspendPermEvents;

        private void OnDetailPermChanged(object sender, EventArgs e)
        {
            if (_suspendPermEvents) return;
            if (string.IsNullOrWhiteSpace(_workspace)) return;
            try { WorkspacePermissions.Set(_workspace, _switchDOutside.Checked, _switchDSensitive.Checked); }
            catch (Exception ex) { AppLog.Warn("保存工作区审批设置失败：" + ex.Message); }
        }

        protected override void RunSideWork(string request)
        {
            if (_upperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            ShowSideWorkPage();
            _sideBtw.SetModel(_model);
            _sideBtw.SetEffort(_effort);
            // 与 Worker 侧同口径：只保留最新一条旁路，上一条已落过会话历史的就不再重复落
            var previous = _sideBtw.Snapshot();
            if (previous.Count > 0)
            {
                if (!_sideBtw.Landed)
                    SideWorkEvicted?.Invoke(_workspace, previous, _sideBtw.Model, _sideBtw.Effort, _sessionId);
                _sideBtw.Reset();
            }
            // 跑完只落一份会话历史（[Loop] 列表里找得到，可继续对话），结果留在右侧栏这一页
            _sideBtw.Run(request, BuildHistory(), false);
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

        /// <summary>详情页「清理临时产物」：盘点本会话工作区 .openloop\tmp，打开非模态清理窗。</summary>
        private void OnCleanTempArtifacts(object sender, EventArgs e)
        {
            if (!Directory.Exists(_workspace)) return;
            TempCleanupForm.ShowFor(FindForm(), _workspace);
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        /// <summary>详情页「开始」：会话开始时间（首次登账那一刻）。
        /// 只在 Initialize 与收尾各取一次，不在 ApplyDetail 里读盘——它跟着状态文本高频调用。</summary>
        private DateTimeOffset? _startedAt;

        private string StartedText()
            => _startedAt.HasValue ? _startedAt.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "—";

        /// <summary>刷新详情页「开始」：优先取小账本里首次登账的时间（loops.json），
        /// 还没有账本条目（新会话第一次落盘前）就退回对话文件的创建时间；都没有就留空。
        /// 只由 Initialize 与收尾调用——快照每 250ms 一拍，别在 ApplySnapshot 里反复读盘。</summary>
        private void RefreshStartedAt()
        {
            var started = LoopIndex.StartedAt(_workspace, _sessionId);
            if (started == null && !string.IsNullOrWhiteSpace(_workspace))
            {
                try
                {
                    string path = ChatHistory.PathFor(_workspace, _sessionId);
                    if (File.Exists(path))
                        started = new DateTimeOffset(File.GetCreationTime(path));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("读取会话文件创建时间失败：" + ex.Message);
                }
            }
            _startedAt = started;
            _startedProbed = true;
        }

        /// <summary>壳侧账本已经查过（无论有没有值）：旧 I 的快照不带开始时间，别每拍都去读一次 loops.json。</summary>
        private bool _startedProbed;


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

        /// <summary>目标编辑面板：释放判据用（有未保存编辑时不能放下视图）。</summary>
        private protected override TargetPane TargetSlot => _targetPane;

        /// <summary>右侧旁路视图：忙闲与释放判据共用。</summary>
        protected override SideWorkView SideWorkSlot => _sideBtw;

        /// <summary>
        /// TargetCentricSession：左栏挂可修订目标（与 Worker 侧同一套 TargetPane 语义）。
        /// 只改本会话工作区的配置，不碰 OpenLoop 的全局提示词与 AGENTS.md。
        /// </summary>
        internal bool OpenTarget(string kind, string path = null)
        {
            // Loop 的 Prompt / AGENTS.md 注入取自源码根（SendAsync 用 writeScope.Root），
            // 不是 /complain 来源会话的项目工作区：那份 AGENTS.md 讲的是那个项目
            string workspace = global::OpenLoop.Service.Source.LoopScope.SourceRoot;
            // 全局 AGENTS.md 跨工作区（%APPDATA%\OpenLoop），不依赖源码根
            if (kind != TargetSpec.GlobalAgentsKind
                && (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)))
            {
                Notify(Localization.T("请选择工作目录"), Localization.T("工作目录不存在：") + workspace, error: true);
                return false;
            }

            TargetSpec spec;
            try
            {
                // 与 Worker 侧同一套路径解析：空路径 = 源码根文件夹，命中文件夹开文件夹管理器
                spec = kind is TargetSpec.FileKind or TargetSpec.FolderKind
                    ? TargetSpec.FromPath(workspace, path, ApproveOutside)
                    : kind == TargetSpec.GlobalAgentsKind ? TargetSpec.GlobalAgents()
                    : kind == PromptCatalog.AgentsKind ? TargetSpec.Agents(workspace)
                    // 「实际」页读最近一次注入的提示词：Loop 的 trace 落在会话工作区，不在源码根
                    : TargetSpec.Prompt(workspace, actualWorkspace: _workspace);
            }
            catch (Exception ex)
            {
                Notify(Localization.T("SessionTargetOpenFailed"), ex.Message, error: true);
                return false;
            }

            // 用解析后的实际类型登记：/tcf 传的是 folder，命中文件时不能按 folder 去同步提示词
            if (!_targetPane.Bind(spec, SessionId, _ => SyncTarget(spec.Kind, workspace))) return false;
            NeedsFullView?.Invoke();
            // 侧栏视图下打开 TCF：TCF 取代左栏的项目/会话浏览器
            _explorer.Visible = false;
            _targetPane.BringToFront();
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
                       "打开工作区外的路径", Title), workspace: global::OpenLoop.Service.Source.LoopScope.SourceRoot)
               != ApprovalDecision.Deny;

        /// <summary>关闭只是折叠：内容与脏标志留在面板里（TCF 的「关闭=隐藏」）。</summary>
        private void CloseTarget()
        {
            _targetPane.Collapse();
            // 侧栏视图下：TCF 关掉就把左栏让回给项目/会话浏览器
            if (_explorerWanted)
            {
                _explorer.Visible = true;
                _explorer.BringToFront();
                _targetSplit.Panel1Collapsed = false;
                ApplyExplorerLayout();
            }
            else
            {
                _targetSplit.Panel1Collapsed = true;
            }
        }

        /// <summary>「侧栏视图」的项目/会话浏览器：取代左栏 TCF 位置（TCF 开着时让位给 TCF）。</summary>
        internal SidebarExplorer Explorer => _explorer;

        private bool _explorerWanted;

        internal void ShowExplorer(bool show)
        {
            if (IsDisposed) return;
            _explorerWanted = show;
            if (show && _targetPane.IsExpanded)
            {
                // TCF 开着：左栏归 TCF，浏览器让位
                _explorer.Visible = false;
                return;
            }
            _explorer.Visible = show;
            if (show)
            {
                _explorer.BringToFront();
                _targetSplit.Panel1Collapsed = false;
                _targetSplit.Panel1MinSize = 240;
                ApplyExplorerLayout();
            }
            else
            {
                if (_targetPane.IsExpanded) _targetPane.BringToFront();
                else _targetSplit.Panel1Collapsed = true;
            }
        }

        private void ApplyExplorerLayout()
        {
            if (!IsHandleCreated)
            {
                // 视图刚建、句柄还没出来：等 OnViewLoad 时再量
                return;
            }
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || _targetSplit.IsDisposed) return;
                _targetSplit.PerformLayout();
                if (_targetSplit.Panel1Collapsed) _targetSplit.Panel1Collapsed = false;
                int max = _targetSplit.Width - _targetSplit.SplitterWidth - Math.Max(_targetSplit.Panel2MinSize, Dip(360));
                int distance = Math.Min(Dip(320), max);
                if (distance >= _targetSplit.Panel1MinSize) _targetSplit.SplitterDistance = distance;
            }));
        }

        private void SyncTarget(string kind, string workspace)
        {
            // 全局 AGENTS.md 跨工作区、普通文件与文件夹不是 Harness 对象：都不登记账本
            if (kind == TargetSpec.GlobalAgentsKind || kind == TargetSpec.FileKind || kind == TargetSpec.FolderKind) return;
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

        /// <summary>面板开着且目标/状态变了才给一次启用提示（面板路径、动作、保存语义）；没变返回空串。</summary>
        private string TargetDirective() => _targetPane.DirectiveForMessage("self");

        /// <summary>
        /// 面板开着、且这条用户消息需要时拼上启用提示。同一条消息只拼一次；目标没变的后续消息不重复拼。
        /// <paramref name="directiveSent"/> 只在这次真拼了时为 true，消息发出后据此登记（没发出去下次还能补）。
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

        /// <summary>提交输入框。immediate=true 时运行中会打断本轮，收尾后立刻发这一条（Enter 的语义）。</summary>
        private void Submit(bool immediate = false)
        {
            string text = _txtInput.Text.Trim();

            // 正在编辑排队项：这一下只把新正文交给 I（空文本按撤回），不发送。
            // 编辑态点「编辑」时已同时在 I 端冻结（hold）；保存/撤回后由快照重建镜像。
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
                    return;
                }
                // 已被 I 收走（轮后续发/别的入口删掉）：没有可编辑项，保留输入让用户重发
                _txtInput.Text = savedText;
                return;
            }

            // /tcf [路径]：不带路径 = 源码根文件夹；写法不要求精确（plan.md、docs/plan.md、/docs/plan.md 都行），
            // 命中文件夹开文件夹管理器，命中文件按扩展名选编辑器（svg / html / gltf 带预览）
            if (SessionView.TargetFileCommand(text, out string targetPath, out string targetRequest))
            {
                if (!OpenTarget(TargetSpec.FolderKind, targetPath))
                {
                    _txtInput.Clear();
                    return;
                }
                if (targetRequest.Length == 0)
                {
                    _txtInput.Clear();
                    return;
                }
                // 不在这里拼启用提示：发送入口（SendAsync）对用户消息统一拼，避免重复
                text = targetRequest;
            }

            // /sysprompt、/agentsmd（/agentsmd global 改全局 AGENTS.md，原 /globalagents 并入）：打开左栏目标面板；
            // 带要求时把要求当普通消息发给本会话，由本会话的模型经 Target* 动作逐条改（不再另起旁路会话）。
            // A/B 模式下编辑面只走直配（§9 界面收紧）：命令只读，不打开编辑面、不落盘。
            if (SessionView.TargetCommand(text, out string targetKind, out string request))
            {
                if (HarnessMode.IsEval(Workspace ?? ""))
                {
                    Notify(Localization.T("HarnessModeTitle"), Localization.T("HarnessPromptEditReadOnlyInEval"));
                    return;
                }
                OpenTarget(targetKind);
                if (request.Length == 0)
                {
                    _txtInput.Clear();
                    return;
                }
                // 不在这里拼启用提示：发送入口统一拼，避免重复
                text = request;
            }

            //「/命令」先在这里分流：命令不走普通对话
            if (TryRunCommand(text))
            {
                _txtInput.Clear();
                return;
            }
            // /bot-init、/init 只对 Worker 会话有效：Loop 里明确拒绝，不当普通消息发出去
            if (SessionView.IsCommand(text, "/bot-init"))
            {
                Notify(Localization.T("命令不可用"),
                    Localization.T("/bot-init 只对 Worker 会话有效。"), error: true);
                return;
            }
            if (SessionView.IsCommand(text, "/init"))
            {
                Notify(Localization.T("命令不可用"),
                    Localization.T("/init 只对 Worker 会话有效。"), error: true);
                return;
            }
            //命令写了但没写请求：只提示，不要把「/btw」本身当任务发出去
            if (SessionView.IsCommand(text, "/btw") || SessionView.IsCommand(text, "/complain")
                || SessionView.IsCommand(text, "/report")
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
                // 方案 B：运行中直接交给 I 的 /messages 入 Pending（唯一真相源），
                // 轮后 TakeBatch 自动续发、Immediate 驱动打断；壳只读回包镜像，不再本机入队/打断。
                var pendingFiles = _attachments.ToList();
                _ = EnqueueViaIAsync(text, "task", immediate, pendingFiles, null, fromUser: true);
                _txtInput.Clear();
                if (pendingFiles.Count > 0)
                {
                    _attachments.Clear();
                    UpdateAttachments();
                }
                // 用户主动发消息（排队/插队）：恢复自动跟随，新消息出现时滚到尾部
                _chat.ScrollToEnd();
                return;
            }

            if (text.Length == 0 && _attachments.Count == 0) return;
            _txtInput.Clear();
            SendAsync(text);
        }

        /// <summary>
        /// /puppet &lt;action&gt; &lt;参数…&gt;：作为「协作提示」插进本 Loop 会话队列（淡黄底），
        /// 由本会话的 agent 用 Puppet 工具执行并回报结果；Loop 会话就在壳进程里，target=self。
        /// </summary>
        protected override async Task RunPuppetActionAsync(string request)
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
            if (SessionView.IsCommand(text, "/btw")) return TryBtwCommand(text);

            if (SessionView.IsCommand(text, "/complain"))
                return TryComplainCommand(text,
                    complaint => SessionView.ComposeComplaint("Loop", FeedbackTitle(), complaint,
                        ChatHistory.PathFor(_workspace, _sessionId), _workspace, _sessionId),
                    feedback => ComplaintRequested?.Invoke(feedback));

            if (SessionView.IsCommand(text, "/report"))
                return FindingCommand.TryRun(_workspace, text, Notify);

            if (SessionView.IsCommand(text, "/puppet")) return TryPuppetCommand(text);

            if (SessionView.IsCommand(text, "/compact")) return TryCompactCommand();

            if (SessionView.IsCommand(text, "/fork"))
                return TryForkCommand(text, RequestFork);

            if (SessionView.IsCommand(text, "/new"))
                return TryNewCommand(text,
                    request => NewSessionRequested?.Invoke(this, request, false),
                    request => NewSessionRequested?.Invoke(this, request, false));

            if (SessionView.IsCommand(text, "/loopapp")) return TryLoopAppCommand(text);

            bool review = SessionView.IsCommand(text, "/review");
            if (review || SessionView.IsCommand(text, "/optimize"))
            {
                string prompt = ComposeReview(FeedbackTitle(),
                    ChatHistory.PathFor(_workspace, _sessionId), _workspace, !review,
                    text[(review ? 7 : 9)..].Trim());
                // /review 新开一个会话只做盘点并切过去等确认；/optimize 留在本会话、盘点完直接改。
                // 盘点清单是宿主拼的（用户只敲了命令）：新会话里按宿主提示落，不冒充用户输入。
                if (review) NewSessionRequested?.Invoke(this, prompt, true);
                else Post(prompt, "host");
                return true;
            }

            return false;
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

        /// <summary>/compact：把较早的消息换成摘要并挂到最近一轮的 transcript；下一轮起按压缩后的历史发。</summary>
        protected override async Task CompactContextAsync()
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

        /// <summary>
        /// 滞后发送的宿主消息：只落进会话历史并在聊天区按「宿主提示」样式渲染，
        /// 不立刻触发模型轮。用户发第一条消息时 I 从对话文件读出这一条、随该请求一并提交给模型。
        /// 用于「改进此页」这类「先告知、等用户选好模型再开工」的入口。
        /// </summary>
        internal void PostDeferredNotice(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(() => PostDeferredNotice(text))); }
                catch (InvalidOperationException) { }
                return;
            }
            // 不由壳补本地轮次：I 上没有这一条时，下一次快照会按序号把它和用户首条消息当成同一轮合并
            // （User 取本地的宿主提示），用户的正文就整条不显示（实测「改进此页」会话直接开始推理）。
            // 提示一律经 I 落盘，再按快照渲染；历史会随用户首条消息一起提交给模型。
            string sessionId = _sessionId;
            _ = Task.Run(async () =>
            {
                string failure = null;
                OpenLoop.Service.Loop.LoopSessionSnapshot snapshot = null;
                try
                {
                    // 新建的 Loop 页在 I 上还没有会话：先登记再写提示（直接 defer 会 404，提示静默丢掉）
                    snapshot = await PostEnsuringSessionAsync(
                        () => SessionClient.SessionDeferNoticeAsync(sessionId, text, "host"));
                    if (snapshot == null) failure = "滞后宿主提示未写入 I：" + sessionId;
                }
                catch (Exception ex)
                {
                    failure = "滞后宿主提示未写入 I：" + ex.Message;
                }
                if (failure != null) AppLog.Warn(failure);

                void Apply()
                {
                    if (IsDisposed) return;
                    if (snapshot == null)
                    {
                        // 写不进 I 就不留本地「用户轮次」（会与首条消息错位合并，用户正文整条不显示），
                        // 只留一条宿主说明，别让窗口空着
                        ShowHostLine(Localization.T("改进提示未写入会话（I 未就绪）。稍后直接在输入框里说明要改什么即可。"));
                        return;
                    }
                    // 用户手快、提示落地前已经发过首条消息：轮询会把这条提示带回来，
                    // 这里别用较旧的快照回退正在流式的正文
                    if (_running || snapshot.Revision <= _remoteRevision) return;
                    Remote.ApplySnapshot(new Remote.LoopRemoteSnapshot(snapshot));
                    _chat.ScrollToEnd();
                    SaveLoopChat();
                }
                if (IsDisposed) return;
                if (InvokeRequired) BeginInvoke(new Action(Apply)); else Apply();
            });
        }

        private async Task CompactContextCoreAsync()
        {
            if (_book.Turns.Count == 0)
            {
                Notify(Localization.T("没有可压缩的上下文"), Localization.T("当前会话还没有历史。"), error: true);
                return;
            }

            // 压缩要调一次模型（最长 2 分钟）：先在对话里留一条宿主消息，别让用户以为命令没生效
            var host = ShowHostLine(Localization.T("正在压缩上下文…（最长约 2 分钟）"));
            string status = _lblStatus.Text;
            _lblStatus.Text = Localization.T("状态: 压缩上下文…");
            try
            {
                // 历史与轮次循环都在 I：压缩也在那边做，否则压缩的是壳里这份副本（下一次快照就丢了）
                var result = await SessionClient.SessionCompactAsync(_sessionId);
                if (result == null)
                {
                    host.AssistantText = Localization.T("压缩失败") + "：I 上找不到这个会话";
                    RefreshChat();
                    Notify(Localization.T("压缩失败"), Localization.T("I 上找不到这个会话。"), error: true);
                    return;
                }
                if (!result.Ok)
                {
                    host.AssistantText = Localization.T("未压缩") + "：" + (result.Error ?? "");
                    RefreshChat();
                    Notify(Localization.T("未压缩"), result.Error ?? "", error: true);
                    return;
                }

                int before = result.Before, after = result.After;
                _contextTokens = after;
                // 与 I 同一份写法：压缩结果作为一条宿主消息挂在最近一轮末尾（摘要在折叠区里）
                var anchor = _book.Turns.LastOrDefault(t => t.User != null);
                if (anchor != null && result.Messages is { Count: > 0 })
                    anchor.Notes.Add(new ChatNote
                    {
                        Kind = "compact",
                        Text = ChatHistory.CompactionNote(before, after, AgentContext.SummaryOf(result.Messages))
                    });
                // 进度行功成身退：压缩结果已挂成宿主消息
                _book.RemoveTurns(new HashSet<ChatTurn> { host });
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
            ("/tcf", Localization.T("TargetCommandFileDesc")),
            ("/.", Localization.T("TargetFileAliasDesc")),
            ("/dir", Localization.T("TargetFileAliasDesc")),
            ("/ls", Localization.T("TargetFileAliasDesc")),
            ("/agentsmd", Localization.T("/agentsmd <要求>：改 AGENTS.md（不带要求=打开编辑器）；/agentsmd global <要求> 改全局 AGENTS.md（原 /globalagents 并入）")),
            ("/compact", Localization.T("把较早的对话压缩成摘要，省下上下文")),
            ("/fork", Localization.T("复制上下文开一个新的 Loop 会话；从浮层选起点（含该轮），或直接写首条消息（从当前轮开始）")),
            ("/puppet", Localization.T("打开右侧 Puppet Action 清单；/puppet <action> <参数> 直接执行")),
            ("/loopapp", Localization.T("打开右侧 LoopApp 页（本工作区生成过的应用）；/loopapp <描述> 由本会话生成一个单页界面")),
            ("/review", Localization.T("盘点来源会话的避坑经验与各组件优化点，新开 Loop 会话等确认后实施")),
            ("/optimize", Localization.T("盘点同上并直接实施（不切会话）")),
            ("/new", Localization.T("开一个新的 Loop 会话，沿用当前的模型与强度"))
        };

        // ── ChatViewBase 抽象接点（命令联想/发送按钮共用逻辑的差异面）──

        internal override string ComposerWorkspace => _workspace;
        protected override void RequestFork(string request, ChatTurn upTo)
            => ForkRequested?.Invoke(this, request, upTo);
        internal override (string Command, string Description)[] CommandItems => Commands;
        internal override OpenLoop.Service.Web.LoopApiClient LoopClient => Loop;
        internal override AntdUI.Input ComposerInput => _txtInput;
        internal override CommandPopup CommandPopupControl => _cmdPopup;
        internal override TableLayoutPanel InputArea => _inputArea;
        internal override AntdUI.Button SendButton => _btnSend;
        internal override bool QuotaOnLastTurn
        {
            get
            {
                var last = _book.Turns.LastOrDefault(t => t.User != null);
                return last != null && ServerNotice.IsQuotaFailure(last.AssistantText);
            }
        }
        internal override List<MentionTarget> MentionTargets()
        {
            var targets = new List<MentionTarget>();
            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null || !Paths.Same(session.Workspace, _workspace)) continue;
                targets.Add(new MentionTarget
                {
                    Title = session.Title,
                    Id = session.Id,
                    Workspace = session.Workspace,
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
                    Workspace = peer.Workspace,
                    Turns = peer.Turns.Count,
                    State = peer.State
                });
            }
            return targets;
        }

        private void OnSendClick(object sender, EventArgs e)
        {
            // 联想浮层开着时点发送等同回车：先选中，不把「@…」「/…」当正文发出去（已敲全的命令/参数直接发）
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text) && !ArgExact()) { _cmdPopup.Accept(); return; }
            // 免费额度撞墙后按钮是「继续」：输入框为空时点它就把继续发出去
            if (_txtInput.Text.Trim().Length == 0 && _attachments.Count == 0 && !_running && QuotaOnLastTurn)
            {
                if (BlockContinueOnLongQuotaWindow(_book.Turns)) return;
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
            // keep 用远端原始下标（含 User 为空的宿主轮与 SuppressUi 回调轮）：只数本地可见用户轮会少算隐藏轮、多删前轮
            int keep = OpenLoop.App.Remote.RemoteTurnAligner.KeepCountFor(turns, index);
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

        /// <summary>没有勾选对话时「操作」下拉置灰：否则点开选一项才弹「未选择对话」。</summary>
        private void UpdateSelectionMenu()
            => _selMenu.Enabled = _book.Turns.Any(t => t.Selected);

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
            _btnCommit.Enabled = idle && _hasChanges;
            // 只有本地副本时推送按钮无效：按钮灰掉，原因写进 tooltip 与状态行（不弹框）
            _btnPush.Enabled = idle && _hasChanges && !_pushBlocked;
            _btnRollback.Enabled = idle && _hasRollback;
            _tips.SetToolTip(_btnPush, _pushBlocked && _pushNote.Length > 0
                ? _pushNote
                : Localization.T("提交并推送到远端（工作树干净时不可用）"));
        }

        /// <summary>问 I 一次工作树与版本表：I 不可达时保持禁用（提交本来也得走 I）。</summary>
        private async Task RefreshRepoActionsAsync()
        {
            bool hasChanges = false;
            string pushNote = "";
            bool pushBlocked = false;
            try
            {
                using var client = new OpenLoop.Service.Web.LoopApiClient();
                var status = await client.GitStatusAsync();
                var pending = (status?.Repos ?? []).Where(r => r.Files.Count > 0).ToList();
                hasChanges = pending.Count > 0;
                var blocked = pending.FirstOrDefault(r => r.PushBlocked);
                pushBlocked = blocked != null;
                pushNote = blocked?.PushNote ?? "";
            }
            catch
            {
            }
            if (IsDisposed) return;
            _hasChanges = hasChanges;
            _pushBlocked = pushBlocked;
            _pushNote = pushNote;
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
                // 只有本地副本的仓库推不出去：只提交不推送，把原因说清楚，别让用户以为已经同步了
                var blocked = repos.Where(r => r.PushBlocked).ToList();
                bool effectivePush = push && blocked.Count == 0;
                // 组件多、推送慢时逐个显示：每完成一个仓库就把它的结果写进状态栏，不等全部推完
                var result = await client.GitCommitEachAsync(
                    repos.Select(r => r.Id), null, effectivePush, tokens,
                    onStart: id => _lblStatus.Text = Localization.T("状态: 正在提交并推送…") + " " + id,
                    onDone: repo =>
                    {
                        string line = repo.Ok
                            ? repo.Pushes.Count > 0
                                ? string.Join(" · ", repo.Pushes.Select(p => (p.Ok ? "✓" : "✗")
                                    + (p.Mirror ? Localization.T("IterPushMirror") : Localization.T("IterPushOrigin"))
                                    + " " + GitService.TargetLabel(p.Target)
                                    + (p.Ok ? "" : "：" + p.Error)))
                                : Localization.T("已提交")
                            : Localization.T("提交失败") + "：" + repo.Error;
                        _lblStatus.Text = Localization.T("状态: ") + repo.Id + " " + line;
                    },
                    force: true);
                var failed = (result?.Repos ?? []).Where(r => !r.Ok).ToList();
                // 镜像推失败时不能只说「已提交并推送」：状态跟逐远端结果一致，失败的远端列在下面
                bool pushFailed = effectivePush && (result?.Repos ?? []).Any(r => r.Pushes.Any(p => !p.Ok));
                string summary = failed.Count == 0
                    ? (pushFailed ? Localization.T("IterPushPartial")
                        : effectivePush ? Localization.T("已提交并推送")
                        : push ? Localization.T("已提交（只有本地副本，未推送）")
                        : Localization.T("已提交"))
                    : Localization.T("提交未全部成功：") + string.Join("；", failed.Select(r => $"{r.Id}: {r.Error}"));
                if (blocked.Count > 0)
                    summary += "\n" + string.Join("；", blocked.Select(r => $"{r.Id}: {r.PushNote}"));
                // 各组件按 origin + 镜像逐个推：把每个远端的结果列出来，别只给一句「已推送」
                var pushes = (result?.Repos ?? []).Where(r => r.Pushes.Count > 0).ToList();
                if (pushes.Count > 0)
                    summary += "\n" + string.Join("\n", pushes.Select(r => r.Id + "：" + string.Join(" · ",
                        r.Pushes.Select(item => (item.Ok ? "✓" : "✗")
                            + (item.Mirror ? Localization.T("IterPushMirror") : Localization.T("IterPushOrigin"))
                            + " " + GitService.TargetLabel(item.Target)
                            + (item.Ok ? "" : " · " + item.Error)))));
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
                var steps = await IterationRunner.RollbackAsync(targets, _ => { }, local: true);
                if (steps.Count > 0 && steps.All(s => s.Ok))
                {
                    VersionState.Forget(targets.Keys);
                    _lblStatus.Text = Localization.T("状态: 已退回上一版本（壳未变）");
                    Notify(Localization.T("已退回上一版本"), where + Localization.T("（壳未变）"));
                }
                else
                {
                    string reason = AppNotify.RollbackFailureText(steps);
                    _lblStatus.Text = Localization.T("状态: 退回未全部成功") + reason;
                    Notify(Localization.T("退回失败"), reason, error: true);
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
            if (shift) { InsertSoftNewline(); return; }
            // 只挂附件、不写字也是合法消息：这里必须和 Submit 的判据一致，否则回车被静默吞掉
            if (_editing == null && _txtInput.Text.Trim().Length == 0 && _attachments.Count == 0) return;
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text) && !ArgExact()) { _cmdPopup.Accept(); return; }
            Submit(immediate: !ctrl);
        }

        /// <summary>浮层列的是命令参数、而这一段已经写成一项：回车应当直接执行。</summary>
        private bool ArgExact()
            => CommandArgs.Detect(_txtInput.Text ?? "", out var fragment)
                && CommandArgs.IsExact(fragment, _workspace);


        private void Persist(Action<AppSettings> change)
        {
            try
            {
                var result = SettingsWrites.Apply(SettingsScope.Global, _settings, change);
                if (!result.Ok) AppLog.Warn("保存设置失败：" + result.Error);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存设置失败：" + ex.Message);
            }
        }

        private void SetRunning(bool running)
        {
            _running = running;
            _stopping = false;   // 收尾完成：停止中状态到此为止，按钮交还给普通语义
            if (running) SetState(SessionState.Running);
            else
            {
                // 这一轮已经结束：清掉「正在跑的那一轮」的参数，详情页与下拉交还给用户所选
                // （_activeModel 有值就压过下拉，见 DetailModel）。不清的话停止/中断后
                // 残留的旧模型会让「切模型」看起来不生效——下拉选完，详情页与下一次
                // 快照刷新又把它按旧值拉回去（2026-12-02 实测）。
                _activeModel = "";
                _activeEffort = "";
                _activeContextLimit = 0;
                _ctxOverride = 0;
                SyncPickerModel();
            }
            // 打断状态跟着忙闲走：这一轮收尾后推给 I 的状态一起复位（I 开下一轮也会自己清）
            if (!running) _interruptOn = null;
            else SyncInterrupt();
            _harness.SetBusy(running);   // Harness 页的演进按钮跟着会话忙闲走
            UpdateSendButton();
        }

        private void SetState(SessionState state)
        {
            if (State == state) return;
            State = state;
            // 又开始跑了：上一轮的失败标记到此为止，平铺视图的警示外框跟着恢复正常
            if (state == SessionState.Running) Failed = false;
            // 冷历史一活跃（开始跑一轮/外部轮次接入）就退出冷加载：新内容恢复默认展开策略；
            // 旧轮次落定为收起（否则 ThinkingExpanded=null + 时间线会让整屏折叠头一起弹开）
            if (state == SessionState.Running && _chat.ColdLoadMode)
            {
                _chat.ColdLoadMode = false;
                LeaveColdLoad(_book.Turns);
            }
            StateChanged?.Invoke(this);
        }

        /// <summary>
        /// I 侧已经不跑而本地视图还挂着「运行中」（跟随外部轮次断线后的残留）时由壳的 3 秒同步复位：
        /// 不复位的话标签页一直呼吸、列表一直显示运行中（≙ Worker 侧的 stale 复位，同一次改动对齐两侧）。
        /// </summary>
        internal void ResetStaleRunning()
        {
            if (State != SessionState.Running || Busy) return;
            SetState(SessionState.Idle);
        }

        /// <summary>
        /// 队列行「立即/等本轮」切换：PendingQueueView 已本机切了模式，这里把切换交给 I。
        /// I 的 Pending.Immediate 驱动软打断与轮后续发，壳不再 RequestInterrupt / DrainQueue。
        /// </summary>
        private void OnImmediateRequested(OpenLoop.Service.Pending.PendingItem item)
        {
            int index = IndexOfQueued(item);
            if (index >= 0) _ = PendingOpAsync(index, "toggle");
        }

        /// <summary>
        /// 方案 B：打断由 I 侧 Pending.Immediate 驱动，壳不再推本地打断标记。
        /// 保留方法供 SetRunning 等既有调用方编译，实际不做事。
        /// </summary>
        private void SyncInterrupt()
        {
        }

        /// <summary>保留字段与方法以兼容既有调用方；方案 B 下不再作为发送/打断驱动。</summary>
        private void RequestInterrupt(bool on = true)
        {
        }

        /// <summary>
        /// 队列行的「立即发送」（✈）：让 I 立刻发出这一条并打断当前轮，界面跟着回包镜像刷新。
        /// </summary>
        private void OnQueueSendNow(OpenLoop.Service.Pending.PendingItem item)
        {
            int index = IndexOfQueued(item);
            if (index >= 0) _ = PendingOpAsync(index, "send");
        }

        /// <summary>方案 B：单条立即发送已由 I 的 /pending?action=send 负责，本机不再发送。</summary>
        private void SendSingle(OpenLoop.Service.Pending.PendingItem item)
        {
        }

        /// <summary>方案 B：SendNowFlush 不再需要，保留兼容；实际发送由 I 完成。</summary>
        private void SendNowFlush()
        {
            _sendNowPending = false;
            _sendNowItem = null;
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

        private bool _freezingEdit;

        /// <summary>把排队文本放回输入框编辑，发送按钮变成「保存」。</summary>
        private async void BeginEdit(OpenLoop.Service.Pending.PendingItem item)
        {
            // 自动插入的宿主消息（协作提示/自愈「继续」）不给编辑：带回输入框会覆盖用户正在敲的内容
            if (item == null || item.Auto || !_queue.Items.Contains(item) || _freezingEdit) return;
            int index = IndexOfQueued(item);
            if (index < 0) return;
            // 换一条编辑：先把上一条解冻，否则它会一直停在 I 的队列里不再续发
            if (_editing != null && !ReferenceEquals(_editing, item)) ReleaseEdit();
            _freezingEdit = true;
            // 本地先冻结这一行（✈ 立刻收掉），服务端回包到之前也不给发编辑前的旧正文
            _queue.Hold(item);
            _pending.Sync();
            try
            {
                // 先让 I 冻结这一条（轮后/步后都不再取走），确认成功后才打开编辑器；
                // 否则点「编辑」的瞬间它可能正好被发出（2026-12-10 用户反馈）
                var snapshot = await SessionClient.SessionPendingAsync(_sessionId, index, "hold", null, item.Text);
                if (IsDisposed) return;
                if (snapshot == null)
                {
                    _queue.Release(item);
                    _pending.Sync();
                    Notify(Localization.T("SessionEditTooLate"), Localization.T("SessionEditTooLateBody"), error: true);
                    return;
                }
                ApplyLoopSnapshot(snapshot);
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

        /// <summary>编辑保存/撤回：交给 I 的 pending/edit 端点，空文本按撤回；失败走 PendingOps 的统一善后（与 SessionView 同一套）。</summary>
        private async Task SubmitEditAsync(int index, string text, string expected)
        {
            try
            {
                var snapshot = await SessionClient.SessionPendingAsync(_sessionId, index, "edit", text, expected);
                if (snapshot != null) ApplyLoopSnapshot(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存排队项失败：" + ex.Message);
                await PendingOps.EditSaveFailed(index, text, expected, ex.Message,
                    saved => _txtInput.Text = saved, Notify,
                    (i, action, exp) => SessionClient.SessionPendingAsync(_sessionId, i, action, null, exp));
            }
        }

        /// <summary>关视图前解冻正在编辑的排队项，等释放请求发完再销毁客户端（与 SessionView 同一口径）。</summary>
        private async void ReleaseHeldEditThenDispose()
        {
            var editing = _editing;
            _editing = null;
            if (editing != null)
            {
                int index = IndexOfQueued(editing);
                if (index >= 0)
                {
                    try { await SessionClient.SessionPendingAsync(_sessionId, index, "release", null, editing.Text); }
                    catch (Exception ex) { AppLog.Warn("解冻排队项失败：" + ex.Message); }
                }
            }
            _sessionClient?.Dispose();
            _loopClient?.Dispose();
        }

        /// <summary>退出编辑但没保存（换一条编辑）：解除 I 端的冻结。</summary>
        private void ReleaseEdit()
        {
            var editing = _editing;
            _editing = null;
            UpdateSendButton();
            if (editing == null) return;
            int index = IndexOfQueued(editing);
            if (index >= 0) _ = PendingOpAsync(index, "release", editing.Text);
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
            return ApprovalGate.Confirm(this, title ?? _lblTitle.Text, message, ActivatePage);
        }

        /// <summary>分级审批：越界访问与风险操作才问用户，可「后续都许可」。</summary>

        protected override void Notify(string title, string text, bool error = false)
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
