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
        private Func<AppSettings> _settings;
        private CancellationTokenSource _cts;
        private string _workspace = "";
        /// <summary>/complain 的来源会话工作区（只读）；普通 Loop 页与 <see cref="_workspace"/> 相同。</summary>
        private string _sourceWorkspace = "";
        private string _sessionId = LoopRef.LegacyId;
        private string _model = "";
        private string _effort = "";
        /// <summary>正在跑的那一轮实际用的模型/强度/上下文窗口；空模型 = 没在跑（详情页回落到下拉值）。</summary>
        private string _activeModel = "";
        private string _activeEffort = "";
        private int _activeContextLimit;
        private string _imageModel = "";
        private readonly List<string> _attachments = [];
        // 生图模型下拉默认收起，点图标按钮才展开（省工具栏宽度）
        private bool _imageOpen;
        private string _lastCost = "—";
        private int? _contextTokens;
        private bool _running;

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

        /// <summary>「文件」页在侧栏标签里的下标；第一次点文件路径时才加出来（-1 = 还没有）。</summary>
        private int _filePage = -1;

        /// <summary>「后台」页：宿主后台命令明细（标签、状态、已跑时长、日志路径）。</summary>
        private BackgroundTasksView _tasksView;

        /// <summary>运行中提交的文本排队（含 /complain 投递）：Enter 走「立即」插到下一步，Ctrl+Enter 等本轮返回。</summary>
        private readonly OpenLoop.Service.Pending.PendingQueue _queue = new();
        private OpenLoop.Service.Pending.PendingItem _editing;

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
            // 后台命令明细页（Shell background=true）：任务由 I 的快照推进来，点日志进「文件」页
            _tasksView = new BackgroundTasksView { Dock = DockStyle.Fill, Visible = false };
            _tasksView.OpenLog = ShowFilePage;
            _sideHost.Controls.Add(_tasksView);
            _sideTabs.Items.Insert(TasksPage, new AntdUI.SegmentedItem { Text = Localization.T("后台") });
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

        /// <summary>「旁路」页在侧栏标签里的下标；-1 = 没启用旁路，标签不出现（用过 /btw 才插）。</summary>
        private int _sideWorkPage = -1;

        /// <summary>「Puppet」/「LoopApp」页：/puppet、/loopapp 打开过才有标签（默认不存在），闲置到点收回。</summary>
        private bool _puppetTab;
        private bool _loopAppTab;

        /// <summary>旁路页插在「明细」之后，插上后后面的页整体右移一位。</summary>
        private int SideShift => _sideWorkPage >= 0 ? 1 : 0;

        /// <summary>「Harness」页在侧栏标签里的下标（可演进参数管理）。</summary>
        private int HarnessPage => 1 + SideShift;

        /// <summary>「Puppet」页在侧栏标签里的下标（只有打开后才有；没开时这一位是 LoopApp 的）。</summary>
        private int PuppetPage => HarnessPage + 1;

        /// <summary>「LoopApp」页在侧栏标签里的下标（本工作区生成过的应用，同样按需插入）。</summary>
        private int LoopAppPage => PuppetPage + (_puppetTab ? 1 : 0);

        /// <summary>「后台」页在侧栏标签里的下标（宿主后台命令明细）。</summary>
        private int TasksPage => LoopAppPage + (_loopAppTab ? 1 : 0);

        /// <summary>「网页」页在侧栏标签里的下标（内嵌浏览器）。</summary>
        private int BrowserPage => TasksPage + 1;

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

        /// <summary>旁路一轮跑完（结果落成会话页，由宿主建/复用旁路会话）。签名同 SessionView.SideWorkEvicted。</summary>
        internal event Action<string, IReadOnlyList<ChatTurn>, string, string, string> SideWorkEvicted;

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
            _chat.ThinkingClicked += OnChatThrottleClicked;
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
            UpdateSelectionMenu();
            _tips.SetToolTip(_btnSummary, Localization.T("用当前模型重新总结会话标题"));
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));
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
            if (!LoopIndex.HasTitle(_workspace, _sessionId)
                && !string.IsNullOrWhiteSpace(savedTitle) && _book.Turns.Count > 0)
                _ = SummarizeTitleAsync(notify: false);
            _chat.ScrollToEnd();

            _lblStatus.TextChanged += (_, _) => ApplyDetail();
            _sideBtw.OwnerId = _sessionId;
            _sideBtw.Initialize(_workspace, settings);
            _sideBtw.HostTitle = _lblTitle.Text;   // 旁路审批弹框标注来源会话
            // 旁路一轮跑完：落成旁路会话页（与 Worker 侧同一事件签名，MainForm 统一接 OnSideWorkEvicted）
            _sideBtw.Completed += (turns, model, effort) =>
            {
                SideWorkEvicted?.Invoke(_workspace, turns, model, effort, _sessionId);
                _sideBtw.LandToSession();
                HideSideWorkPage();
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
            _loopClient?.Dispose();
        };
        }

        /// <summary>Harness 配置窗体里点了「让Agent辅助我配置」：宿主另起一个 Loop 会话按那一页逐项改。</summary>
        internal Action<string> HarnessAssistRequested;

        private void OnSummarize(object sender, EventArgs e) => _ = SummarizeTitleAsync();

        /// <summary>「改进此页」：请求宿主针对本 Loop 聊天页/面板起一个改进会话（第二参数 = 界面区域描述）。</summary>
        private void OnImprovePage(object sender, EventArgs e) => ImprovePageRequested?.Invoke(this, "");

        /// <summary>平铺视图方块标题右键「总结标题」：强制重算一次。</summary>
        internal void Retitle() => _ = SummarizeTitleAsync();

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

        /// <summary>后台明细的签名（标签/PID/超时态）：只在变化时重建侧栏「后台」页的控件。</summary>
        internal string BackgroundSig { get; set; } = "";
        internal string Title => LoopIndex.Title(_workspace, _sessionId);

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

            _queue.Add(text, kind ?? "collab", PendingMode.NextStep, auto: true);
            _pending.Sync();
            if (_running) SyncInterrupt();
            else DrainQueue();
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
            _queue.Paused = true;
            // 轮次跑在 I：转投 API 硬停，同时取消本地轮询循环（cursors/轮询 token 不留悬空）
            StopRemote();
        }

        public void Shutdown()
        {
            _userEpoch++;
            _closed = true;
            _cts?.Cancel();
            OpenLoop.Service.Web.SessionBoard.Leaving(BoardId(), LastWords(), remote: true);
            // 旁路还没落盘成会话页的：关壳前落掉，别丢结果
            var side = _sideBtw.Snapshot();
            if (side.Count > 0)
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
            // 一句都没聊过：关窗不该把空会话留在列表里
            if (_book.Turns.Count == 0)
            {
                ChatStore.Delete(_workspace, _sessionId);
                LoopIndex.Remove(_workspace, _sessionId);
                return;
            }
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
            if (notice)
            {
                pendingFiles.Clear();
                fromComposer = false;
            }

            // Loop 的轮次循环只跑在 I（LoopSessionHost），壳只是轮询视图（LoopView.Remote.cs）。
            // 壳内本地运行时已退役：I 不可达时明确报错，不再在壳里跑一份（docs/AUDIT-PARITY.md）。
            SendRemoteOrLocalAsync(text, fromInput, notice, noticeKind, pendingFiles, fromComposer);
        }

        /// <summary>远端发送的 async 包装：先 ping（短超时）；I 不可达就明确报错，不回落本地运行时。</summary>
        private async void SendRemoteOrLocalAsync(string text, bool fromInput, bool notice, string noticeKind,
            List<string> pendingFiles, bool fromComposer)
        {
            if (!await RemoteAvailableAsync())
            {
                // 这一轮没有开跑：把消息放回队列，I 起来后（同步循环接回）还能发出去
                _queue.Paused = true;
                if (!string.IsNullOrWhiteSpace(text))
                    _queue.Add(text, notice ? noticeKind ?? "host" : "task", auto: notice);
                _pending.Sync();
                if (fromInput) _txtInput.Clear();
                SetRunning(false);
                Failed = true;
                SetState(SessionState.Interrupted);
                _lblStatus.Text = Localization.T("状态: error");
                Notify(Localization.T("Loop 不可用"),
                    Localization.T("I 进程未就绪（Loop 会话跑在 I）：稍后重试，或等壳重启后 I 起来再发。"),
                    error: true);
                return;
            }
            SendRemoteAsync(notice ? noticeKind ?? "host" : "task", text, pendingFiles.ToList(),
                fromComposer, immediate: _queue.AnyImmediate, noticeKind: notice ? noticeKind : null);
        }

        /// <summary>失败轮的正文：只写失败原因，跑了几步看思维链区。</summary>
        internal static string FailedText(string error)
            => OpenLoop.Core.Messages.ServerNotice.FailedPrefix + error;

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
            string filled = _picker.FillModels(_model);
            // 运行轮期间的重填（切提供商 / 插件就绪）不改用户所选：此时显示与采用都以运行轮为准
            if (string.IsNullOrWhiteSpace(_activeModel)) _model = filled;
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

        private void UpdateSideVisibility(int index)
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
            _tasksView.Visible = index == TasksPage;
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
            => _tasksView?.SetTasks(tasks);

        private void ApplyDetail()
        {
            UiTiming.Measure("ApplyDetail", () => ApplyDetailCore());
        }

        /// <summary>详情页显示的模型：跑着的那一轮实际用的为准，不在跑才看下拉。</summary>
        private string DetailModel => string.IsNullOrWhiteSpace(_activeModel) ? _model : _activeModel;

        /// <summary>详情页的上下文窗口：跑着按那一轮开轮时的窗口，不在跑按所选模型算。
        /// 用户刚改了上下文下拉（_ctxOverride 非 0）时优先显示新值：改完立刻有反馈，
        /// 不被下一拍轮询用旧 active 窗口刷回；开轮/收尾（UpdateActiveModel）时清掉交还给快照。</summary>
        private int DetailContextLimit()
            => _ctxOverride > 0
                ? _ctxOverride
                : !string.IsNullOrWhiteSpace(_activeModel) && _activeContextLimit > 0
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
            _lblDModel.Text = Localization.T("Model") + ": " + (string.IsNullOrWhiteSpace(DetailModel) ? "—" : DetailModel);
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
            _sideBtw.Run(request, BuildHistory(), hostNotice);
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
        internal void OpenTarget(string kind, string path = null)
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
                spec = kind == TargetSpec.FileKind ? TargetSpec.File(workspace, path)
                    : kind == TargetSpec.GlobalAgentsKind ? TargetSpec.GlobalAgents()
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
            // 全局 AGENTS.md 跨工作区、普通文件不是 Harness 对象：都不登记账本
            if (kind == TargetSpec.GlobalAgentsKind || kind == TargetSpec.FileKind) return;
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
                // 只带命令名 = 打开右侧清单；带了 action 就交给会话执行（不再顺手开页）
                string request = text[7..].Trim();
                if (request.Length == 0) ShowPuppetActions();
                else _ = RunPuppetActionAsync(request);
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
                string request = text[4..].Trim();
                // /new host：Loop 会话里本来就是开 Loop 会话，host 只是把它写明白（与 Worker 侧同一语义），消费掉不再当消息
                if (SessionView.HostTarget(request, out string rest)) request = rest;
                NewSessionRequested?.Invoke(this, request, false);
                return true;
            }

            if (SessionView.IsCommand(text, "/loopapp"))
            {
                // 只带命令名 = 打开右侧 LoopApp 页；带了描述才让会话生成界面
                string request = text[8..].Trim();
                if (request.Length == 0) ShowLoopAppPage();
                else _ = Task.Run(() => RunLoopApp(request));
                return true;
            }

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
            ("/agentsmd", Localization.T("/agentsmd <要求>：由本会话的旁路会话改 AGENTS.md（不带要求=打开编辑器）")),
            ("/globalagents", Localization.T("/globalagents <要求>：改 OpenLoop 全局 AGENTS.md（不带要求=打开编辑器）")),
            ("/compact", Localization.T("把较早的对话压缩成摘要，省下上下文")),
            ("/fork", Localization.T("选到哪一轮（含）后复制上下文开一个新的 Loop 会话（可继续对话）并跳转")),
            ("/puppet", Localization.T("打开右侧 Puppet Action 清单；/puppet <action> <参数> 直接执行")),
            ("/loopapp", Localization.T("打开右侧 LoopApp 页（本工作区生成过的应用）；/loopapp <描述> 由本会话生成一个单页界面")),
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
                var result = await client.GitCommitAsync(
                    repos.Select(r => r.Id), null, effectivePush, tokens, force: true);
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
            // 轮次跑在 I：本地标记它看不见，必须把打断推过去，
            // 否则「立即」项永远等不到 step 边界，只能等整轮跑完才发（F-95845efd）。
            RequestInterrupt(on);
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
            return ApprovalGate.Confirm(this, title ?? _lblTitle.Text, message, ActivatePage);
        }

        /// <summary>分级审批：越界访问与风险操作才问用户，可「后续都许可」。</summary>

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
