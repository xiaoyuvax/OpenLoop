using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using ChatFlow;
using ChatMessage = ChatFlow.ChatMessage;
using OpenLoop.Core.Agent;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;
using Puppet.Core;
using Puppet.Core.AppAgent;
using SurveyStore = OpenLoop.Core.Store.SurveyStore;

namespace OpenLoop.App
{
    /// <summary>
    /// 主窗体：顶栏（菜单/新建/设置）+ Antd Tabs。
    /// Tab0 是会话总览，其余每个 Tab 是一个会话；关闭 Tab 只移除页面，不停止会话。
    /// </summary>
    public partial class MainForm : Form, IPuppet
    {
        private readonly List<Session> _sessions = new();
        /// <summary>定时把 A 那边（API / 网页 / 别的 agent 建的）会话并进界面。</summary>
        private readonly System.Windows.Forms.Timer _workerSync = new() { Interval = 3000 };
        /// <summary>运行中标签页图标的呼吸动画：没有运行中的页就停。</summary>
        private readonly System.Windows.Forms.Timer _tabPulse = new() { Interval = 100 };
        private int _tabPulsePhase;
        /// <summary>标签页状态写盘去抖：切页只更内存，300ms 合并一次磁盘写。</summary>
        private readonly System.Windows.Forms.Timer _saveTabsDelay = new() { Interval = 300 };
        private bool _tabsDirty;
        private bool _syncingRemote;
        private AppSettings _settings = new();
        private Action<SettingsScope> _settingsChanged;
        private bool _menuBusy;
        private AntdUI.TabPage _newPage;
        private AntdUI.TabPage _loopPage;
        /// <summary>已经摆进协作平铺页的协作会话 id：A 侧每 3 秒同步一次，同一批只摆一次；新一批协作再摆。</summary>
        private readonly HashSet<string> _collabSeen = new(StringComparer.OrdinalIgnoreCase);
        private LoopView _loopView;
        private readonly Dictionary<string, (LoopView View, AntdUI.TabPage Page)> _loops = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Loop 视图的 Book LRU（F-b67d81b3，方案 A）：最近点开的时间（线程不用精确，Ticks 就够）。
        /// 存活视图超过上限时把最久没看的空闲视图 Book 降级成轮数计数，点开时再按 chats 文件重建。</summary>
        private readonly Dictionary<LoopView, long> _loopBookTouch = new();
        private const int LoopBookLimit = 12;
        /// <summary>
        /// 关标签那一刻被守卫挡下、还没释放掉的 Loop 视图（按 <see cref="LoopKey"/>）：
        /// 交 3 秒节拍复检（<see cref="RetryPendingLoopReleases"/>），条件满足后照样放下。
        /// </summary>
        private readonly HashSet<string> _loopReleasePending = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// 用户主动关掉标签且视图已释放的协作 Loop 会话（LoopKey）：3 秒一次的 Loop 同步不再补建标签页
        /// （已结束协作会话的 Parent 永远在，不记的话关掉 3 秒后又被摆回来）。用户点列表/通知「打开会话」时移除。
        /// </summary>
        private readonly HashSet<string> _loopClosedByUser = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 同一批协作会话只摆进平铺页一次（Worker 与 Loop 侧共用）：全成员都已登记返回 false；
        /// 有新成员就把本批全部登记并返回 true。Parent 在会话结束后一直在，不按批去重的话
        /// 每 3 秒同步都会重建平铺页。
        /// </summary>
        private bool MarkCollabSeenOnce(IEnumerable<string> memberIds)
        {
            List<string> batch = null;
            foreach (var id in memberIds)
            {
                if (_collabSeen.Contains(id)) continue;
                (batch ??= []).Add(id);
            }
            if (batch == null) return false;
            foreach (var id in batch) _collabSeen.Add(id);
            return true;
        }
        private readonly Dictionary<string, (PuppetView View, AntdUI.TabPage Page)> _puppets = new(StringComparer.Ordinal);
        private WebShellHost _webShell;
        private Session _lastSession;
        private bool _closing;
        private bool _restoringTabs;
        /// <summary>「会话总览视图」页（Worker + Loop 全部会话的全局表格，按需创建）。</summary>
        private AntdUI.TabPage _gridPage;
        private SessionGrid _grid;
        /// <summary>「会话关系图」页（MSAGL 画的衍生关系，按需创建）。</summary>
        private AntdUI.TabPage _graphPage;
        private SessionGraphView _graph;

        /// <summary>标签拖进平铺视图的进行态：MouseDown 记住按下的页与落点，MouseUp 落在平铺视图内容区就收进来。</summary>
        private AntdUI.TabPage _tabDragDown;
        private Point _tabDragFrom;
        /// <summary>拖入进行中：把「平铺视图」页签头画成可落点高亮。</summary>
        private bool _tabDragActive;
        /// <summary>拖入光标正压住「平铺视图」页签头：强高亮 + Hand。</summary>
        private bool _tabDragToTiled;
        /// <summary>拖出进行中：平铺视图报上来的悬停页签，画成可落点高亮（null = 不画）。</summary>
        private AntdUI.TabPage _tabDropTarget;
        /// <summary>拖出进行中：指针压在页签栏的空白处（不在任何页签上）= 整条页签栏高亮。</summary>
        private bool _tabBlankHover;

        /// <summary>
        /// 左键按下后指针下的页签：拖动高亮只看指针，不看是哪个控件持有 Capture。
        /// 平铺方块的拖动挂在方块标题上（Capture 在方块里），Tabs 自己收不到 MouseMove，
        /// 所以用消息过滤器直接看鼠标消息，谁也挡不住。
        /// </summary>
        private AntdUI.TabPage _tabHover;
        private AntdUI.TabPage _tabTipPage;
        private bool _tabHoverDown;
        private bool _tabHoverMoved;
        private Point _tabHoverFrom;
        private TabHoverFilter _tabHoverFilter;

        /// <summary>拖出成独立窗口的会话：owner → 承载它的窗口（关窗时把视图搬回标签页）。</summary>
        private readonly Dictionary<object, Form> _floatingWindows = new();

        /// <summary>标签拖出中：指针离开页签头落在内容区，松开就脱离成独立窗口。</summary>
        private bool _tabDragFloat;

        /// <summary>
        /// AntdUI 2.4.15/2.4.16 的 Tabs 只在 MouseMove 里更新拖动锚点 oldXY，MouseDown 不重置，
        /// 于是按下的第一次移动就必然越过 TouchThreshold（20 DIP），点页签或关闭按钮都会变成重排。
        /// 这里按它的本意把锚点放回按下点；字段名变了就取不到，退回原行为（不会崩）。
        /// </summary>
        private static readonly System.Reflection.FieldInfo TabDragAnchor =
            typeof(AntdUI.Tabs).GetField("oldXY", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        /// <summary>
        /// 页签栏的横向滚动量。AntdUI 的 Style.GetTabRect 给的是布局坐标（不含滚动），
        /// 画页签前按 TranslateTransform(-scroll_x, …) 平移（Tabs.cs:843）。
        /// 自己要补画的页签底色必须取它一起平移，否则页签栏一滑就错位（2026-12-11 用户反馈）。
        /// 字段改名就取不到 → 不画底色（宁可少一层提示，也不留一块跟不上滚动的色块）。
        /// </summary>
        private static readonly System.Reflection.FieldInfo TabScrollField =
            typeof(AntdUI.Tabs).GetField("_scroll_x", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        /// <summary>当前页签栏的横向滚动量（取不到按 0）。</summary>
        private int TabScrollX
        {
            get
            {
                try { return TabScrollField?.GetValue(_tabs) is int x ? x : 0; }
                catch { return 0; }
            }
        }

        /// <summary>标签/方块拖放中的「抓起」卡片：首次拖动时建，之后隐藏复用（不销毁）。</summary>
        private TabDragGhost _dragGhost;

        /// <summary>3 秒一次的同步和打开会话都复用它：每次 new 一个客户端等于每次新建 HttpClient。</summary>
        private WorkerApiClient _workerClient;

        /// <summary>Loop 侧的同一个道理：3 秒一次的 Loop 会话同步若每次 new，会反复丢弃连接池。</summary>
        private LoopApiClient _loopClient = null;

        /// <summary>Bot 模式（OpenBot）：工作区、名字；只这一种会话，界面裁掉多会话入口。</summary>
        internal bool BotMode { get; private set; }
        internal string BotWorkspace { get; private set; }
        internal string BotName { get; private set; }

        /// <summary>托盘图标（docs/DESIGN-BOT-MODE.md §2.7）：关窗=隐藏，退出走菜单/托盘右键。</summary>
        private TrayIcon _tray;
        private bool _exitRequested;

        /// <summary>Bot 自愈接点（§5.2）：Bot 壳挂上后在每次快照里观察状态，判停滞/发呆/连续失败。</summary>
        internal Action<string, int, bool, bool> SessionObserved { get; set; }

        /// <summary>用户动了会话（发消息/停止）：自愈的连续计数清零。</summary>
        internal Action UserActed { get; set; }

        /// <summary>当前 Bot 会话 id（看门狗据此判断观察的是哪个会话）。</summary>
        internal string BotSessionId => BotMode ? _sessions.FirstOrDefault()?.Id : null;

        /// <summary>给 Bot 会话插一条宿主提示（自愈提示走这条，不进用户消息）。</summary>
        internal void ShowBotNotice(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var session = _sessions.FirstOrDefault();
            session?.View?.PostNotice(text);
        }

        public MainForm(bool botMode = false, string botWorkspace = null, string botName = null)
        {
            BotMode = botMode;
            BotWorkspace = botWorkspace ?? "";
            BotName = botName ?? "";
            DecisionEngine.AllowPersist = () => !BotMode;

            SurveyStore.Changed += OnSurveyStoreChanged;            SurveyStore.Answered += OnSurveyAnswered;
            InitializeComponent();
            WireExplorer(_sidebarExplorer);
            _settingsChanged = OnSettingsChanged;
            SettingsMan.Changed += _settingsChanged;
            DoubleBuffered = true;   // 拖动缩放时整窗重画走后台缓冲，少一层闪烁
            UiStyle.CloakOnShow(this);   // 定案：显示瞬间 DWM cloak 遮住、首帧同步重绘后揭开，治露白（不用窗口级 WS_EX_COMPOSITED，见 UiStyle.cs）
            Icon = UiIcons.App;
            // Bot 形态：主窗体只当宿主（消息循环/会话/托盘），唯一可见窗口是浮出的会话窗（§5.1 单窗口）
            ShowInTaskbar = !botMode;
            // 异常退出前的兜底：Loop 的正文只有壳自己写（A 的 Persist 只管 Worker 会话）
            Program.EmergencySave = EmergencySave;
            _tabPulse.Tick += OnTabPulseTick;
            _saveTabsDelay.Tick += (_, _) => FlushOpenTabs();
            _tabHoverFilter = new TabHoverFilter(this);
            Application.AddMessageFilter(_tabHoverFilter);
            // 页签顺序：新增页、拖动换位之后都按「会话 + 平铺/表格/关系视图固定在最左」重排一次
            _tabs.ControlAdded += (_, e) => { if (e.Control is AntdUI.TabPage) ScheduleTabOrder(); };
            _tabs.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) ScheduleTabOrder(); };
            _maxBoundsTimer.Tick += (_, _) =>
            {
                _maxBoundsTimer.Stop();
                if (WindowState == FormWindowState.Normal) ApplyMaximizedBounds();
            };
            // 托盘：两种形态共享（关窗=隐藏，退出走菜单/托盘右键）
            _tray = new TrayIcon(this, BotMode,
                BotMode ? "OpenLoop Bot " + (string.IsNullOrWhiteSpace(BotName) ? "" : BotName) : "OpenLoop",
                show: ShowFromTray,
                exit: RequestExit,
                newSession: BotMode ? null : () => OpenNewSessionTab(""),
                rescanSkills: BotMode ? RescanSkills : null,
                openWorkspace: OpenCurrentWorkspaceFolder,
                openLogs: OpenLogsFolder);
            // 窗口切换就重算托盘标题：独立窗口的会话不在标签栏，靠选中页判不出来
            Activated += (_, _) => UpdateTrayState();
            FormClosed += (_, _) =>
            {
                if (_settingsChanged != null) SettingsMan.Changed -= _settingsChanged;
                Application.RemoveMessageFilter(_tabHoverFilter);
                _maxBoundsTimer.Dispose();
                HideDragGhost();
            };
            HoveredTabRequested = screen =>
            {
                if (!_tabs.RectangleToScreen(_tabs.ClientRectangle).Contains(screen)) return null;
                var hit = _tabs.PointToClient(screen);
                return _tabs.ContainsTabPage(hit.X, hit.Y);
            };
            TabHeaderRequested = IsTabHeaderPoint;
            // 监管进程的三次失败告警：弹常驻通知并留通知记录（A/I 连不上时用户能看到）
            Program.HealthAlert = (title, text) =>
            {
                try
                {
                    if (InvokeRequired) BeginInvoke(new Action(() => HealthAlertUi(title, text)));
                    else HealthAlertUi(title, text);
                }
                catch { }
            };
            UiHeartbeat.Start();   // UI 线程心跳：卡死留痕
        }

        private void HealthAlertUi(string title, string text)
        {
            AppNotify.error(this, title, text, AntdUI.TAlignFrom.TR, null, 0);
        }

        [PuppetIgnore] string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        [PuppetIgnore] Common.Logging.ILog IPuppet.AgentLog => AppLog.Log;
        string IPuppet.AgentInstanceName => PuppetHost.InstanceName;

        private Session Active => (_tabs.SelectedTab as AntdUI.TabPage)?.Tag as Session;
        private Session Current => Active ?? _lastSession;
        private WorkerApiClient Worker => _workerClient ??= new WorkerApiClient();

        /// <summary>Loop 会话的长期客户端（3 秒同步用）：与 <see cref="Worker"/> 同一条理由。</summary>
        private LoopApiClient LoopClient => _loopClient ??= new LoopApiClient();

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SessionCount => _sessions.Count;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SessionSummary => string.Join("\n",
            _sessions.Select(s => $"{s.Id}\t{s.State}\t{s.Title}\t{s.Workspace}"));

        /// <summary>Puppet 用：读内存里某个会话最近的记录（Loop 的 ReadSession 工具走同一条实现）。</summary>
        public string SessionTurns(string title, int count = 6)
            => ReadSessions(title, 0, 0, count, 0, null);

        /// <summary>按标题（再按 id 前缀）找会话；title 为空时列出打开的会话。</summary>
        internal string ReadSessions(string title, int offset, int step, int count, int steps, string query)
        {
            var loops = OnUi(() => _loops.Values.Select(e => e.View).Where(v => v != null).ToList());
            if (string.IsNullOrWhiteSpace(title))
                return SessionMemoryTool.Listing(_sessions)
                       + (loops.Count > 0 ? "\n\n" + LoopCollabHost.Listing(loops) : "");
            // 会话 id 现在自带 A-/I- 前缀：查询串与行上的 id 都归一成裸短 id 再比，照抄板身份也能命中。
            static string Bare(string sid) => AgentIdentity.Bare(sid ?? "");
            string key = Bare(title);
            if (key.Length == 0)
                return SessionMemoryTool.Listing(_sessions)
                       + (loops.Count > 0 ? "\n\n" + LoopCollabHost.Listing(loops) : "");
            var session = FindByTitle(title)
                ?? _sessions.FirstOrDefault(s => string.Equals(Bare(s.Id), key, StringComparison.OrdinalIgnoreCase))
                ?? _sessions.FirstOrDefault(s => Bare(s.Id).StartsWith(key, StringComparison.OrdinalIgnoreCase));
            if (session != null) return SessionMemoryTool.Describe(session, offset, step, count, steps, query);
            var loop = loops.FirstOrDefault(v => string.Equals(Bare(v.SessionId), key, StringComparison.OrdinalIgnoreCase))
                ?? loops.FirstOrDefault(v => Bare(v.SessionId).StartsWith(key, StringComparison.OrdinalIgnoreCase))
                ?? loops.FirstOrDefault(v => string.Equals(LoopCollabHost.PlainTitle(v), title, StringComparison.OrdinalIgnoreCase));
            return loop == null
                ? $"没有找到会话：{title}\n" + SessionMemoryTool.Listing(_sessions)
                  + (loops.Count > 0 ? "\n\n" + LoopCollabHost.Listing(loops) : "")
                : LoopCollabHost.Describe(loop, offset, step, count, steps, query);
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ActiveSession
        {
            get
            {
                var session = Active;
                return session == null ? "" : string.Join("\t", session.Id, session.State, session.Title);
            }
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ActiveTabText => Active?.Page?.Text ?? "";

        /// <summary>Puppet 用：当前选中的标签页文字（Loop 页不算 Session，ActiveTabText 会是空的）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SelectedTabText => (_tabs.SelectedTab as AntdUI.TabPage)?.Text ?? "";

        /// <summary>A 面自检：当前会话用的模型。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ActiveModel => Active?.View?.Model ?? "";

        /// <summary>A 面自检：当前会话的运行状态（running/idle | 正文长度 | 步数）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ActiveRunStatus => Active?.View?.RunStatus ?? "";

        /// <summary>已配置的提供商摘要（A 面自检用）：与下拉同源，插件贡献的也在里面。</summary>
        public string ProviderSummary => string.Join("; ", ProviderList.All(_settings)
            .Select(p => $"{p.Name}|{(string.IsNullOrWhiteSpace(p.Tag?.Kind) ? "插件" : p.Tag.Kind)}|{p.Tag?.BaseUrl}"));

        /// <summary>AntdUI 实际使用的字体（A 面自检用）。</summary>
        public string UiFont
        {
            get
            {
                // AntdUI 2.4.21 起 Config.Font 标了 [Obsolete]（无说明、无替代）：
                // ThemeConfig 只管配色、库里没有别的全局字体读口，属预告弃用。
                // 读口保留到库提供替代 API，这里显式抑制 CS0612。
#pragma warning disable CS0612
                var font = AntdUI.Config.Font;
#pragma warning restore CS0612
                return $"{font?.Name}|{font?.SizeInPoints}|{Font.Name}|{Font.SizeInPoints}";
            }
        }

        public string Workspace => Active?.Workspace ?? "";

        public string AskDemo(string title)
        {
            var tool = new OpenLoop.Core.Tools.Builtin.AskUserTool(
                Current?.Workspace ?? Workspace, () => (Current?.Id ?? "", (Current?.Book.Turns.Count ?? 1) - 1));
            var args = new OpenLoop.Core.Tools.ToolArgs(new() { ["title"] = title, ["body"] = "它在没读文件的情况下直接改写了配置。", ["dimension"] = "tool_usage" });
            var r = tool.ExecuteAsync(args, default).GetAwaiter().GetResult();
            return r.Ok ? r.Data : r.Error;
        }

        // ---- 操作面（面向 B 的 Action，A 面 /agent/invoke 同名方法同样可用） ----
        // 范式：public 实例方法 + 返回 OperationResult/bool = 成败可观察，A/B 两面对同一次调用得到同一结果。

        private OperationResult OnActive(Action<SessionView> action, string done)
        {
            var view = Active?.View;
            if (view == null) return OperationResult.Failure("没有打开的会话");
            action(view);
            return OperationResult.Success(done);
        }

        private OperationResult OnCurrent(Action<SessionView> action, string done)
        {
            var view = Current?.View;
            if (view == null) return OperationResult.Failure("还没有会话");
            action(view);
            return OperationResult.Success(done);
        }

        private OperationResult PendingAt(int index, Action<SessionView, int> action, string done)
        {
            var view = Active?.View;
            if (view == null) return OperationResult.Failure("没有打开的会话");
            if (index < 0 || index >= view.PendingCount)
                return OperationResult.Failure($"排队项序号越界：现有 {view.PendingCount} 项（从 0 开始）");
            action(view, index);
            return OperationResult.Success(done);
        }

        private (Session Session, string Error) ResolveSession(string title)
        {
            var session = string.IsNullOrWhiteSpace(title) ? Active : FindByTitle(title);
            if (session == null)
                return (null, string.IsNullOrWhiteSpace(title) ? "没有打开的会话" : $"找不到会话「{title}」");
            // 视图是按需建的：先建出来，停止/打断这类动作才不会因为「没有视图」被误报成没有任务
            EnsureView(session);
            return session.View != null
                ? (session, null)
                : (null, string.IsNullOrWhiteSpace(title) ? "没有打开的会话" : $"找不到会话「{title}」");
        }

        [PuppetAction(Desc = "回答最近一条 AskUser 询问")]
        public OperationResult AnswerLastSurvey(string summary)
            => OnCurrent(v => v.AnswerLastSurvey(summary), "已回答最近一条询问");

        public string AddDemoSurvey(string title, string body)
            => Current?.View?.AddSurvey(title, body, "choice") ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Mode => Active?.View?.Mode ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Busy => Active?.View?.Busy ?? false;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Status => Active?.View?.Status ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Model => Active?.View?.Model ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int ModelOptionCount => Active?.View?.ModelOptionCount ?? 0;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ProviderOptionNames => Active?.View?.ProviderOptionNames ?? "";

        /// <summary>B 面状态：当前会话可选的模型名（SetModel 的合法取值）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ModelOptionNames => Active?.View?.ModelOptionNames ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ReasoningText => Active?.View?.ReasoningText ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ChatDiagnostics => Active?.View?.ChatDiagnostics ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int PendingCount => Active?.View?.PendingCount ?? 0;

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string PendingSummary => Active?.View?.PendingSummary ?? "";

        [PuppetAction(Desc = "移除第 index 个排队请求（从 0 开始）")]
        public OperationResult RemovePending(int index)
            => PendingAt(index, (v, i) => v.RemovePending(i), "已移除排队项");

        [PuppetAction(Desc = "把第 index 个排队请求放回输入框编辑")]
        public OperationResult RetractPending(int index)
            => PendingAt(index, (v, i) => v.RetractPending(i), "已把排队项放回输入框，改完再 Send");

        [PuppetAction(Desc = "把第 index 个排队请求改成「立即」，当前轮会在下一个 step 前收尾")]
        public OperationResult SendPendingNow(int index)
            => PendingAt(index, (v, i) => v.SendPendingNow(i), "排队项已改为立即发送");

        [PuppetAction(Desc = "恢复被停止暂停的队列并按序发送全部排队请求")]
        public OperationResult SendAllPending()
            => OnActive(v => v.SendAllPending(), "已恢复排队并开始发送");

        /// <summary>Puppet 用：只入队不发送，验证队列控件与两种插入模式。</summary>
        [PuppetAction(Desc = "加入排队但不发送；immediate=false（默认，等同 Ctrl+Enter）=本轮结束后发，true（等同 Enter）=立即（软打断本轮，收尾后先发）")]
        public OperationResult EnqueuePending(string text, bool immediate = false)
            => string.IsNullOrWhiteSpace(text)
                ? OperationResult.Failure("排队内容不能为空")
                : OnActive(v => v.EnqueueText(text, immediate), immediate ? "已加入排队（立即）" : "已加入排队（等本轮）");

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ComposerSendText => Active?.View?.SendText ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool EvolveEnabled => Active?.View?.EvolveEnabled ?? false;

        [PuppetAction(Desc = "打开该会话工作区的「记忆账本」窗口（分诊 findings / 启动评测 / 采纳候选包）")]
        public OperationResult StartEvolve()
        {
            var view = Active?.View;
            if (view == null) return OperationResult.Failure("没有打开的会话");
            if (!view.EvolveEnabled) return OperationResult.Failure("记忆账本不可用：需要存在的工作区与已配置的模型端点");
            view.StartEvolve();
            return OperationResult.Success("已打开记忆账本");
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int NewSessionModelOptionCount => NewPageView?.ModelOptionCount ?? 0;

        public bool NewSessionOnlyFree
        {
            get => NewPageView?.OnlyFreeModels ?? true;
            set
            {
                if (NewPageView != null) NewPageView.OnlyFreeModels = value;
            }
        }

        public bool SelectNewSessionProvider(string name)
            => NewPageView?.SelectProvider(name) ?? false;

        private NewSessionView NewPageView => _newPage?.Tag as NewSessionView;

        public bool OnlyFreeModels
        {
            get => Active?.View?.OnlyFreeModels ?? true;
            set
            {
                if (Active?.View != null) Active.View.OnlyFreeModels = value;
            }
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string ComposerText
        {
            get => Active?.View?.ComposerText ?? "";
            set
            {
                if (Active?.View != null) Active.View.ComposerText = value;
            }
        }

        [PuppetAction(Desc = "切换右侧边栏页：0=明细，1=Harness，2=Puppet，更靠后的=LoopApp/后台/网页/文件（旁路页用过 /btw 才出现，不改动平铺视图布局）")]
        public OperationResult ShowSidePage(int index)
            => OnActive(v => v.ShowSidePage(index, promote: false), $"侧栏切到第 {index} 页");

        public string ProbeTrace(string path)
        {
            var view = Active?.View;
            if (view == null) return "no view";
            view.SetTraceDebug(path);
            return view.TraceDebug;
        }

        public OperationResult SetModel(string model)
            => string.IsNullOrWhiteSpace(model)
                ? OperationResult.Failure("模型名不能为空")
                : OnActive(v => v.SetModel(model), $"模型 → {model}");

        public OperationResult SetEffort(string effort)
            => OnActive(v => v.SetEffort(effort), string.IsNullOrWhiteSpace(effort) ? "思考强度 → 默认" : $"思考强度 → {effort}");

        public OperationResult SelectMode(string mode)
            => mode is "task" or "criterion" or "correction"
                ? OnActive(v => v.SelectMode(mode), $"模式 → {mode}")
                : OperationResult.Failure("模式只能是 task / criterion / correction");

        [PuppetAction(Desc = "发送输入框内容：空闲=发送；运行中 immediate=true（默认，等同 Enter）=软打断本轮，收尾后先发这一条；immediate=false（等同 Ctrl+Enter）=等本轮返回后再发；运行中且输入框为空=停止当前轮")]
        public OperationResult Send(string mode = "task", bool immediate = true)
        {
            var view = Active?.View;
            if (view == null) return OperationResult.Failure("没有打开的会话");
            var (ok, message) = view.SendMode(mode, immediate);
            return ok ? OperationResult.Success(message) : OperationResult.Failure(message);
        }

        /// <summary>把文字放进当前会话的输入框（不发送），A 面驱动用。</summary>
        [PuppetAction(Desc = "只写入输入框，不发送；发送请调用 Send")]
        public OperationResult SetComposerText(string text)
            => OnCurrent(v => v.ComposerText = text ?? "",
                $"已写入输入框（{(text ?? "").Length} 字），发送请调用 Send");

        public OperationResult NewSession(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) workspace = _settings.Workspace;
            if (string.IsNullOrWhiteSpace(workspace)) workspace = Directory.GetCurrentDirectory();
            var session = CreateSession(workspace);
            ShowSession(session);
            return OperationResult.Success($"已新建会话「{session.Title}」", session.Id);
        }

        public OperationResult OpenSession(string title)
        {
            var session = FindByTitle(title);
            if (session == null) return OperationResult.Failure($"找不到会话「{title}」");
            ShowSession(session);
            return OperationResult.Success($"已切到会话「{session.Title}」", session.Id);
        }

        /// <summary>按会话 id（A-xxxxxxxx / I-xxxxxxxx，旧 loop- 形态也认）切到对应会话：Worker 打开它的标签页，Loop 交给 EnsureLoop。</summary>
        internal bool OpenSessionById(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return false;
            string id = sessionId.Trim();
            string key = SessionKey(id);
            if (key.Length == 0) return false;

            bool looksLoop = id.StartsWith("I-", StringComparison.OrdinalIgnoreCase)
                             || id.StartsWith("loop-", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(id, LoopRef.LegacyId, StringComparison.OrdinalIgnoreCase);
            if (looksLoop)
            {
                var live = _loops.Values.FirstOrDefault(e => e.View != null && IsSameSession(e.View.SessionId, e.View.Workspace, id));
                if (live.View != null)
                    return EnsureLoop(live.View.Workspace, select: true, sessionId: live.View.SessionId) != null;
                var entry = LoopIndex.List().FirstOrDefault(l => IsSameSession(l.SessionId, l.Workspace, id));
                return entry != null && EnsureLoop(entry.Workspace, select: true, sessionId: entry.SessionId) != null;
            }

            var session = _sessions.FirstOrDefault(s => SessionKey(s.Id) == key);
            if (session != null)
            {
                ShowSession(session);
                return true;
            }
            // 当前壳没登记的已存 Worker 会话（旧索引/别的壳起的）：按对话索引找回来再打开
            var saved = ChatStore.SavedSessions().FirstOrDefault(s => SessionKey(s.Id) == key);
            if (saved == null) return false;
            session = CreateSession(saved.Workspace, saved.Id, saved.Title, saved.StartedAt, saved.LastActiveAt,
                saved.Steps, saved.TitleManual);
            ShowSession(session);
            return true;
        }

        /// <summary>按会话 id 查标题（会话 id 链接的悬停提示用）：内存里的 Worker/Loop 优先，再退回索引；查不到返回 null。</summary>
        internal string SessionTitleById(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return null;
            string id = sessionId.Trim();
            string key = SessionKey(id);
            if (key.Length == 0) return null;

            var session = _sessions.FirstOrDefault(s => SessionKey(s.Id) == key);
            if (session != null) return session.Title;

            foreach (var e in _loops.Values)
                if (e.View != null && IsSameSession(e.View.SessionId, e.View.Workspace, id))
                    return DisplayTitle(e.View);

            var loop = LoopIndex.List().FirstOrDefault(l => IsSameSession(l.SessionId, l.Workspace, id));
            if (loop != null) return Session.ComposeTitle(loop.Workspace, loop.Title);

            var saved = ChatStore.SavedSessions().FirstOrDefault(s => SessionKey(s.Id) == key);
            return saved != null ? Session.ComposeTitle(saved.Workspace, saved.Title) : null;
        }

        /// <summary>@会话标题 → 会话 id（聊天里 @标题 链接的解析）；标题认不出唯一会话时返回 null，不渲染链接。</summary>
        internal string SessionMentionTarget(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            return SessionMentionMap().TryGetValue(title.Trim(), out string id) ? id : null;
        }

        private (DateTime At, Dictionary<string, string> Map) _mentionMap;

        /// <summary>标题 → 会话 id：完整标题与内容简述都认，重名标题一律不认（点哪个都不对）。
        /// shortcut: 每 5 秒才重建一次索引，新会话的标题最多晚 5 秒才能被 @ 识别。</summary>
        private Dictionary<string, string> SessionMentionMap()
        {
            if (_mentionMap.Map != null && (DateTime.UtcNow - _mentionMap.At).TotalSeconds < 5)
                return _mentionMap.Map;

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var duplicate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string id, string text)
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                string key = text.Trim();
                if (duplicate.Contains(key)) return;
                if (map.TryGetValue(key, out string existing))
                {
                    // 同一会话的完整标题与简述撞在一起：仍是它，不是重名
                    if (string.Equals(existing, id, StringComparison.OrdinalIgnoreCase)) return;
                    map.Remove(key);
                    duplicate.Add(key);
                    return;
                }
                map[key] = id;
            }

            foreach (var s in _sessions)
            {
                string id = global::OpenLoop.Core.Agent.AgentIdentity.IdFor("A", s.Id);
                Add(id, s.Title);
                Add(id, s.CustomTitle);
            }
            foreach (var e in _loops.Values)
            {
                if (e.View == null) continue;
                string id = global::OpenLoop.Core.Agent.AgentIdentity.IdForLoop(e.View.SessionId, e.View.Workspace);
                Add(id, DisplayTitle(e.View));
                Add(id, e.View.Title);
            }
            foreach (var l in LoopIndex.List())
                Add(global::OpenLoop.Core.Agent.AgentIdentity.IdForLoop(l.SessionId, l.Workspace),
                    Session.ComposeTitle(l.Workspace, l.Title));
            foreach (var s in ChatStore.SavedSessions())
                Add(global::OpenLoop.Core.Agent.AgentIdentity.IdFor("A", s.Id),
                    Session.ComposeTitle(s.Workspace, s.Title));

            _mentionMap = (DateTime.UtcNow, map);
            return map;
        }

        /// <summary>按 findings 账本编号打开它所在工作区的记忆账本；找不到返回 false。</summary>
        internal bool OpenFindingById(string findingId, string workspace = null)
        {
            if (string.IsNullOrWhiteSpace(findingId)) return false;
            string id = findingId.Trim();
            foreach (string ws in FindingWorkspaces(workspace))
                if (FindingMap(ws).TryGetValue(id, out _))
                {
                    OpenLedgerForWorkspace(ws);
                    return true;
                }
            return false;
        }

        /// <summary>findings 编号 → 条目（"账本里有这条吗"）：workspace →（账本文件签名, 缓存表）。</summary>
        private readonly Dictionary<string, (string Sig, Dictionary<string, OpenLoop.Core.Store.FindingEntry> Map)> _findingMaps = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>可能记着这条 finding 的工作区：当前会话的工作区在前，再是项目列表与 OpenLoop 自身工作区。</summary>
        private IEnumerable<string> FindingWorkspaces(string workspace)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(workspace)) seen.Add(Paths.Normalize(workspace));
            foreach (string p in _settings.Projects)
                if (!string.IsNullOrWhiteSpace(p)) seen.Add(Paths.Normalize(p));
            string host = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (!string.IsNullOrWhiteSpace(host)) seen.Add(Paths.Normalize(host));
            return seen.Where(Directory.Exists);
        }

        /// <summary>读某工作区的 findings + triage 建成 id→条目；文件签名没变时走缓存。</summary>
        private Dictionary<string, OpenLoop.Core.Store.FindingEntry> FindingMap(string workspace)
        {
            string findingsPath = global::OpenLoop.Core.Store.FindingsLog.FilePath(workspace);
            string triagePath = global::OpenLoop.Core.Store.FindingTriage.FilePath(workspace);
            if (!File.Exists(findingsPath)) return new Dictionary<string, OpenLoop.Core.Store.FindingEntry>(StringComparer.OrdinalIgnoreCase);
            string sig;
            try
            {
                var f = new FileInfo(findingsPath);
                var t = new FileInfo(triagePath);
                sig = f.Length + "|" + f.LastWriteTimeUtc.Ticks + "|"
                      + (t.Exists ? t.Length + "|" + t.LastWriteTimeUtc.Ticks : "-");
            }
            catch (IOException)
            {
                return new Dictionary<string, OpenLoop.Core.Store.FindingEntry>(StringComparer.OrdinalIgnoreCase);
            }
            if (_findingMaps.TryGetValue(workspace, out var cached) && cached.Sig == sig) return cached.Map;

            var map = new Dictionary<string, OpenLoop.Core.Store.FindingEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var entry in global::OpenLoop.Core.Store.FindingTriage.Entries(workspace))
                    if (!string.IsNullOrWhiteSpace(entry.Finding?.Id))
                        map[entry.Finding.Id] = entry;
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取 findings 账本失败：" + ex.Message);
            }
            _findingMaps[workspace] = (sig, map);
            return map;
        }

        [PuppetAction(Desc = "关闭会话页（只是移除标签页，会话与正在跑的任务继续）")]
        public OperationResult CloseSession(string title)
        {
            var session = FindByTitle(title);
            if (session?.Page == null) return OperationResult.Failure($"找不到打开的会话页「{title}」");
            CloseTab(session.Page);
            return OperationResult.Success($"已关闭页面（会话「{session.Title}」仍在运行）", session.Id);
        }

        [PuppetAction(Desc = "停止会话的当前轮（硬停，本轮的产出作废）；title 省略 = 当前标签页")]
        public OperationResult StopSession(string title = null)
        {
            var (session, error) = ResolveSession(title);
            if (session == null) return OperationResult.Failure(error);
            return session.View?.Stop() == true
                ? OperationResult.Success($"已停止会话「{session.Title}」的当前轮", session.Id)
                : OperationResult.Failure($"会话「{session.Title}」没有正在运行的任务");
        }

        [PuppetAction(Desc = "软打断会话的当前轮：在下一个 step 前收尾，忙着的工具不打断；title 省略 = 当前标签页")]
        public OperationResult InterruptSession(string title = null)
        {
            var (session, error) = ResolveSession(title);
            if (session == null) return OperationResult.Failure(error);
            return session.View?.Interrupt() == true
                ? OperationResult.Success($"已请求软打断会话「{session.Title}」", session.Id)
                : OperationResult.Failure($"会话「{session.Title}」没有正在运行的任务");
        }

        public OperationResult ShowOverview()
        {
            SelectOverview();
            return OperationResult.Success("已切到会话总览");
        }

        /// <summary>「会话」总览页是否挂在标签栏上（侧栏视图下它被隐藏）。</summary>
        private bool OverviewOnStrip => _overviewPage != null && _tabs.Pages.Contains(_overviewPage);

        /// <summary>切到「会话」总览页；侧栏视图下它被隐藏，先退出侧栏视图再切过去。</summary>
        private void SelectOverview()
        {
            if (_overviewPage == null) return;
            if (_sidebarView && !OverviewOnStrip) SetSidebarView(false);
            if (_tabs.Pages.Contains(_overviewPage)) _tabs.SelectTab(_overviewPage);
        }

        /// <summary>关掉/浮出当前页后的落点：左边的页 → 「会话」总览；侧栏视图下总览被隐藏时退回根会话页。</summary>
        private void SelectAfterClose(AntdUI.TabPage previous)
        {
            if (previous != null && _tabs.Pages.Contains(previous)) { _tabs.SelectTab(previous); return; }
            if (OverviewOnStrip) { _tabs.SelectTab(_overviewPage); return; }
            var root = SidebarRootPage();
            if (root != null && _tabs.Pages.Contains(root)) { _tabs.SelectTab(root); return; }
            if (_tabs.Pages.Count == 0)
            {
                // 页面全关完：还停在侧栏视图就先退出（总览页由退出流程放回首位），否则把隐藏的总览页放回来
                if (_sidebarView) SetSidebarView(false);
                else RestoreOverviewPageInSidebar();
                if (!_tabs.Pages.Contains(_overviewPage)) return;
                if (_tabs.SelectedIndex != 0) { _tabs.SelectedIndex = 0; return; }
                // AntdUI：SelectedIndex 本来就是 0 时 SelectTab 不发 SelectedIndexChanged，手工补一次状态同步
                OnSelectedTabChanged(_tabs, new AntdUI.IntEventArgs(0));
                return;
            }
            // 没有可回的命名落点：退回第一页。AntdUI 删掉第 0 页时不改 SelectedIndex，
            // 不会发 SelectedIndexChanged——当前选中已落在新第 0 页时手工补一次状态同步。
            var first = _tabs.Pages[0];
            if (_tabs.SelectedTab == first)
                OnSelectedTabChanged(_tabs, new AntdUI.IntEventArgs(_tabs.SelectedIndex));
            else
                _tabs.SelectTab(first);
        }

        // ---- 窗口几何 ----
        // DIP 动作由 Puppet 框架统一提供（MoveDipAction/ResizeDipAction/SetBoundsDipAction，跨屏各用各的
        // 缩放比，见 Screens state 的 scale）；这里只留一个状态给 A/B 两面核对实际落点。

        /// <summary>B 面状态：窗口的物理矩形 + 所在屏（DIP 动作换算的核对依据）。</summary>
        public string WindowBounds
        {
            get
            {
                Rectangle rect = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                return $"{rect.X},{rect.Y} {rect.Width}x{rect.Height} "
                    + $"screen={Array.IndexOf(Screen.AllScreens, Screen.FromControl(this))} dpi={DeviceDpi}";
            }
        }

        // ---- 内嵌浏览器（右侧栏「网页」页）：默认只读，Agent 驱动 ----
        // 每个会话有自己的 BrowserView（ChatViewBase.ShowBrowser 按会话建）；带 For 的入口收会话 id，
        // 由宿主工具把本会话 id 注入成第一个参数——模型构造不出别的会话，浏览器不会再开在当前标签页那个会话里。

        private BrowserView Browser => VisibleLoop?.Browser ?? Current?.View?.Browser;

        /// <summary>取内嵌浏览器：sessionId 为空=当前标签页；否则取那个会话自己的（没有「网页」页就顺手建）。</summary>
        private BrowserView EnsureBrowserFor(string sessionId)
        {
            if (!string.IsNullOrWhiteSpace(sessionId)) return FindBrowserById(sessionId, create: true);
            if (VisibleLoop != null)
            {
                if (VisibleLoop.Browser == null) VisibleLoop.ShowBrowser();
                return VisibleLoop.Browser;
            }

            var view = Current?.View;
            if (view == null) return null;
            if (view.Browser == null) view.ShowBrowser();
            return view.Browser;
        }

        /// <summary>
        /// 浏览器入口找不到目标时的文案：空 sessionId 说明调用方没注入本会话 id（无参入口则是一个标签页都没开），
        /// 提示补传；非空说明这个 id 对不上任何会话。两种情形别再混成一句「还没有会话」。
        /// </summary>
        private static OperationResult NoBrowserFor(string sessionId)
            => OperationResult.Failure(string.IsNullOrWhiteSpace(sessionId)
                ? "当前没有打开的会话标签页，请传 sessionId"
                : $"找不到会话 {sessionId}");

        /// <summary>选中标签页如果是 Loop 页，就返回它（Loop 页有自己的右侧栏与「网页」页）。</summary>
        private LoopView VisibleLoop => (_tabs.SelectedTab as AntdUI.TabPage)?.Tag as LoopView;

        /// <summary>切到 owner 会话的标签页（浏览器是给人看的/点的；后台会话调 Navigate/Eval 不该换掉用户的页面）。</summary>
        private void ActivateOwner(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return;
            string key = SessionKey(sessionId);
            var session = _sessions.FirstOrDefault(s => SessionKey(s.Id) == key);
            if (session != null)
            {
                ShowSession(session);
                return;
            }
            var loop = _loops.Values.FirstOrDefault(e => e.View != null && IsSameSession(e.View.SessionId, e.View.Workspace, sessionId));
            loop.View?.ActivatePage?.Invoke();
        }

        [PuppetAction(Desc = "打开右侧栏「网页」页的内嵌浏览器；url 省略 = 只切页")]
        public OperationResult OpenBrowser(string url = null) => OpenBrowserFor(null, url);

        [PuppetAction(Desc = "打开某个会话自己的内嵌浏览器并切到它的标签页；sessionId 为空=当前会话")]
        public OperationResult OpenBrowserFor(string sessionId, string url = null)
        {
            var browser = EnsureBrowserFor(sessionId);
            if (browser == null) return NoBrowserFor(sessionId);
            ActivateOwner(sessionId);
            if (string.IsNullOrWhiteSpace(url)) return OperationResult.Success("已打开网页页");
            return browser.Navigate(url, out string error)
                ? OperationResult.Success("已打开 " + url, browser.Url)
                : OperationResult.Failure(error);
        }

        [PuppetAction(Desc = "在内嵌浏览器里导航到 url")]
        public OperationResult NavigateBrowser(string url) => NavigateBrowserFor(null, url);

        [PuppetAction(Desc = "在某个会话自己的内嵌浏览器里导航到 url")]
        public OperationResult NavigateBrowserFor(string sessionId, string url)
        {
            var browser = EnsureBrowserFor(sessionId);
            if (browser == null) return NoBrowserFor(sessionId);
            return browser.Navigate(url, out string error)
                ? OperationResult.Success("已导航到 " + url, browser.Url)
                : OperationResult.Failure(error);
        }

        [PuppetAction(Desc = "在内嵌浏览器里执行 JS；data 是 WebView2 的 JSON 结果串（字符串结果带引号）")]
        public OperationResult EvalBrowserScript(string script) => EvalBrowserScriptFor(null, script);

        [PuppetAction(Desc = "在某个会话自己的内嵌浏览器里执行 JS；data 是 WebView2 的 JSON 结果串（字符串结果带引号）")]
        public OperationResult EvalBrowserScriptFor(string sessionId, string script)
        {
            var browser = EnsureBrowserFor(sessionId);
            if (browser == null) return NoBrowserFor(sessionId);
            return browser.Eval(script, out string value, out string error)
                ? OperationResult.Success("已执行", value)
                : OperationResult.Failure(error);
        }

        [PuppetAction(Desc = "截取内嵌浏览器当前页面（PNG，作为可下载产物返回）")]
        public OperationResult BrowserScreenshot() => BrowserScreenshotFor(null);

        [PuppetAction(Desc = "截取某个会话自己的内嵌浏览器（PNG，作为可下载产物返回）")]
        public OperationResult BrowserScreenshotFor(string sessionId)
        {
            var browser = EnsureBrowserFor(sessionId);
            if (browser == null) return NoBrowserFor(sessionId);
            if (!browser.Screenshot(out string png, out string error)) return OperationResult.Failure(error);
            return OperationResult.Success("已截图",
                new PuppetArtifact("browser.png", "image/png", Convert.FromBase64String(png)));
        }

        [PuppetAction(Desc = "解锁/锁定内嵌浏览器：解锁后用户可以直接点按网页")]
        public OperationResult SetBrowserInteract(bool enabled) => SetBrowserInteractFor(null, enabled);

        [PuppetAction(Desc = "解锁/锁定某个会话自己的内嵌浏览器")]
        public OperationResult SetBrowserInteractFor(string sessionId, bool enabled)
        {
            var browser = EnsureBrowserFor(sessionId);
            if (browser == null) return NoBrowserFor(sessionId);
            browser.SetInteract(enabled);
            return OperationResult.Success(enabled ? "已解锁：用户可以操作网页" : "已锁定：网页由 Agent 控制");
        }

        [PuppetAction(Desc = "把内嵌浏览器搬进独立窗口")]
        public OperationResult UndockBrowser() => UndockBrowserFor(null);

        [PuppetAction(Desc = "把某个会话自己的内嵌浏览器搬进独立窗口")]
        public OperationResult UndockBrowserFor(string sessionId)
        {
            var browser = EnsureBrowserFor(sessionId);
            if (browser == null) return NoBrowserFor(sessionId);
            browser.Undock();
            return OperationResult.Success("已搬进独立窗口");
        }

        [PuppetAction(Desc = "把独立窗口里的浏览器搬回右侧栏")]
        public OperationResult DockBrowser() => DockBrowserFor(null);

        [PuppetAction(Desc = "把某个会话自己的独立浏览器窗口搬回右侧栏")]
        public OperationResult DockBrowserFor(string sessionId)
        {
            var browser = EnsureBrowserFor(sessionId);
            if (browser == null) return NoBrowserFor(sessionId);
            browser.BringBack();
            return OperationResult.Success("已搬回右侧栏");
        }

        public string BrowserUrl => Browser?.Url ?? "";

        public string BrowserState => BrowserStateOf(Browser);

        /// <summary>某个会话自己的浏览器地址（A 面核对用）。</summary>
        public string BrowserUrlFor(string sessionId) => FindBrowserById(sessionId, create: false)?.Url ?? "";

        /// <summary>某个会话自己的浏览器状态：锁定/浮动/地址（A 面核对用）。</summary>
        public string BrowserStateFor(string sessionId) => BrowserStateOf(FindBrowserById(sessionId, create: false));

        private static string BrowserStateOf(BrowserView browser) => browser is { } b
            ? $"{(b.InteractEnabled ? "unlocked" : "locked")} | {(b.IsUndocked ? "undocked" : "docked")} | {b.Url}"
            : Localization.T("无会话");

        public bool LoopBusy => _loopView?.Busy ?? false;

        public string LoopStatus => _loopView?.Status ?? "";

        public string LoopModel => _loopView?.Model ?? "";

        [PuppetAction(Desc = "发送到 Loop：空闲=立即开跑；运行中 immediate=true（默认，等同 Enter）=软打断本轮，收尾后先发；false（等同 Ctrl+Enter）=等本轮返回后再发")]
        public OperationResult SendLoop(string text, bool immediate = true)
        {
            if (_loopView == null) return OperationResult.Failure("没有打开的 Loop 页，先调用 OpenLoop");
            return OperationResult.Success(_loopView.Send(text, immediate));
        }

        /// <summary>
        /// 留言板私信（别的会话 say 带 to）投到某个 Loop 会话的队列：与协作提示同一形状，
        /// 运行中当前轮在下一个 step 前收尾后先发它；找不到视图就报失败，调用方据此说明对方没收到。
        /// </summary>
        [PuppetAction(Desc = "把一条私信（留言板 say 带 to）投进某个 Loop 会话的队列，走协作提示样式")]
        public OperationResult DeliverNotice(string agentId, string text, string tag = "mention")
        {
            if (string.IsNullOrWhiteSpace(agentId)) return OperationResult.Failure("agentId 为空");
            if (string.IsNullOrWhiteSpace(text)) return OperationResult.Failure("text 为空");
            string id = agentId.Trim();
            // 板身份（A-/I-）、旧 loop- 前缀、裸短 id 都要能对上：完整板 id 与剥前缀后的都试一次
            string bare = id.Length > 2
                && (id.StartsWith("I-", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("A-", StringComparison.OrdinalIgnoreCase)) ? id[2..] : id;
            return OnUi(() =>
            {
                var view = _loops.Values.Select(e => e.View)
                    .FirstOrDefault(v => v != null && (string.Equals(v.BoardIdValue, bare, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(v.BoardIdValue, id, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(v.SessionId, bare, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(v.SessionId, id, StringComparison.OrdinalIgnoreCase)
                        || string.Equals("loop-" + bare, v.SessionId, StringComparison.OrdinalIgnoreCase)));
                if (view == null || view.IsDisposed) return OperationResult.Failure($"没有打开的 Loop 会话：{agentId}（壳里没有这个会话的页面，私信只留在留言板上）");
                view.EnqueueAuto(text, tag);
                return OperationResult.Success($"已投递到 {agentId} 的队列");
            });
        }

        [PuppetAction(Desc = "停止 Loop 当前轮")]
        public OperationResult StopLoop()
        {
            if (_loopView == null) return OperationResult.Failure("没有打开的 Loop 页");
            if (!_loopView.Busy) return OperationResult.Failure("Loop 没有在运行");
            _loopView.Stop();
            return OperationResult.Success("已停止 Loop 当前轮");
        }

        [PuppetAction(Desc = "打开某个工作区的 Loop 页；workspace 省略 = OpenLoop 自身工作区（Loop 会话恒属该工作区）")]
        public OperationResult OpenLoop(string workspace = null)
        {
            var view = EnsureLoop(workspace, select: true);
            return view == null
                ? OperationResult.Failure("打不开 Loop：先打开一个会话，或给出存在的工作区")
                : OperationResult.Success($"已打开 Loop（{view.Workspace} / {view.SessionId}）");
        }

        /// <summary>按会话 id 打开某个 Loop 会话（Puppet 用：[Loop] 页的一行）。</summary>
        [PuppetAction(Desc = "按会话 id 打开某个 Loop 会话（LoopSessions 状态里的一行）；sessionId 为空 = 新建")]
        public OperationResult OpenLoopSession(string workspace, string sessionId)
        {
            // 给了 id 就必须真有这个 Loop 会话：Puppet 常把 chats 文件名哈希误当会话 id（实测
            // 一个空 Loop 页被建出来、还抢走当前标签页）。空 id 才是「新建」。
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                string target = string.IsNullOrWhiteSpace(workspace)
                    ? global::OpenLoop.Service.Source.LoopScope.SessionWorkspace
                    : workspace;
                bool known = LoopIndex.List().Any(l => Paths.Same(l.Workspace, target) && l.SessionId == sessionId)
                    || (!string.IsNullOrWhiteSpace(target) && File.Exists(ChatHistory.PathFor(target, sessionId)));
                if (!known) return OperationResult.Failure($"没有这个 Loop 会话：{sessionId}");
            }
            // 探针只让它出现在标签栏，绝不把用户当前页拽走（与 /complain 同口径）
            var view = EnsureLoop(workspace, select: false, sessionId);
            return view == null
                ? OperationResult.Failure("打不开 Loop：先打开一个会话，或给出存在的工作区")
                : OperationResult.Success($"已打开 Loop（{view.Workspace} / {view.SessionId}）");
        }

        private TestSurface _test;

        /// <summary>
        /// Puppet 用：AntdUI 等自绘控件的统一调试动作（临时测试面，见 TestSurface）。
        /// 整体移除测试入口时：删 PuppetTestSurface.cs + 这几行（字段 / 方法）。
        /// </summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public object Test(string verb, string arg1 = "", string arg2 = "")
            => (_test ??= new TestSurface(this)).Run(verb, arg1, arg2);

        // ---- Puppet 检查面：项目 / [Loop] / provider 的状态与选中 ----

        public string[] OverviewMenu() => _overview.MenuItems();

        public string LoopEntry => _overview.LoopEntryText;

        /// <summary>B 面状态：[Puppet] 入口文案。</summary>
        public string PuppetEntry => _overview.PuppetEntryText;

        /// <summary>B 面状态：留言板上的会话（宿主 + id + 最近一句）。</summary>
        public string[] PuppetSessions() => PuppetBoard.Sessions()
            .Select(s => s.Host + "\t" + s.Id + "\t" + (s.LastText ?? ""))
            .ToArray();

        public int PuppetTabs => _puppets.Count;

        public string OverviewSelection => _overview.Selection;

        public string[] OverviewRows() => _overview.RowTitles();

        /// <summary>Puppet 用：会话列表里勾选了的行。</summary>
        public string[] OverviewChecked() => _overview.CheckedRows();

        /// <summary>Puppet 用：会话列表的全文搜索（关键字 + 是否走全文），返回命中的子行（「第 n 轮 m 步：…」）。</summary>
        public string[] SearchSessions(string query, bool fullText = true)
        {
            ShowOverview();
            _overview.SetSearch(query);
            return fullText ? _overview.RunFullTextAndWait() : _overview.SearchHitLines();
        }

        public bool SelectLoopOverview()
        {
            ShowOverview();
            return _overview.SelectLoop();
        }

        public string[] LoopWorkspaces() => LoopIndex.List().Select(l => l.Workspace)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        /// <summary>Puppet 用：[Loop] 页的行（会话 id + 工作区）。</summary>
        public string[] LoopSessions() => LoopIndex.List()
            .Select(l => l.SessionId + "\t" + l.Workspace).ToArray();

        /// <summary>B 面状态：与 LoopSessions 同数据，每行「会话 id + 工作区」。</summary>
        public string LoopSessionsText => string.Join("\n", LoopSessions());

        /// <summary>B 面状态：会话总览里的项目行，每行一项。</summary>
        public string ProjectList => string.Join("\n", _overview.RowTitles());

        public int LoopTabs => _loops.Count;

        /// <summary>Puppet 用：关系图当前画出的节点数（0 = 关系图页没开或画布为空）。</summary>
        public int GraphNodeCount => _graph?.NodeCount ?? 0;

        /// <summary>Puppet 用：关系图计数标签当前文字。</summary>
        public string GraphCountText => _graph?.CountText ?? "";

        public string LoopIterateEntry => _loopView?.IterateEntry ?? "";

        public string LoopSideTabs => _loopView?.SideTabNames ?? "";

        public int LoopModelOptionCount => _loopView?.ModelOptionCount ?? 0;

        public bool LoopOnlyFree => _loopView?.OnlyFreeModels ?? false;

        public string[] Providers() => ProviderList.All(_settings).Select(p => p.Name).ToArray();

        public string[] ModelsOf(string provider)
        {
            foreach (var (name, tag) in ProviderList.All(_settings))
                if (string.Equals(name, provider, StringComparison.OrdinalIgnoreCase))
                    return (tag.Models ?? []).ToArray();
            return [];
        }

        /// <summary>Puppet 用：不落盘，只看一个路径在 Loop 的读/写边界里是否放行。</summary>
        public string LoopScopeProbe(string path)
        {
            var (read, write) = global::OpenLoop.Service.Source.LoopScope.Create();
            bool canRead = read.TryResolve(path, out _, out _);
            bool canWrite = write.TryResolve(path, out _, out _);
            return (canRead ? "read=ok" : "read=denied") + " " + (canWrite ? "write=ok" : "write=denied");
        }

        /// <summary>
        /// /complain：每条反馈独立起一个 Loop 会话，不并到最近的会话里；不抢当前标签页。
        /// 新会话沿用来源 Worker 会话的模型与强度（视图没建过就取它落盘的记录）。
        /// </summary>
        private void OnComplaint(Session session, string text)
        {
            var (model, effort) = session.View != null
                ? (session.View.Model, session.View.Effort)
                : ChatHistory.LastModel(session.Workspace, session.Id);
            PostComplaint(session.Workspace, text, model, effort, session.Id, "worker", session.Workspace);
        }

        private void PostComplaint(string workspace, string text, string model = null, string effort = null,
            string sourceId = null, string sourceRole = null, string sourceWorkspace = null)
        {
            // /complain 是跨工作区的：Loop 会话建在 OpenLoop 工作区，来源会话的工作区只读
            string host = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            var view = EnsureLoop(host, select: false, sessionId: "",
                title: Localization.T("反馈 ") + DateTime.Now.ToString("HH:mm"), model: model, effort: effort,
                seedTitle: true, sourceWorkspace: workspace);
            if (view == null) return;
            LinkSession(view.SessionId, "loop", view.Workspace,
                sourceId, sourceRole, sourceWorkspace ?? workspace, SessionLineage.Complain);
            view.Post(text, "feedback");
        }

        /// <summary>登记衍生会话的源会话（回溯用）；没有源会话（如 Puppet 页）就不记。</summary>
        private static void LinkSession(string id, string role, string workspace,
            string sourceId, string sourceRole, string sourceWorkspace, string purpose, string target = null)
        {
            // 候选生成会话（purpose=candidate）没有源会话，只记用途与候选 id（Target）
            bool candidate = string.Equals(purpose, global::OpenLoop.Service.Storage.SessionLineage.Candidate,
                StringComparison.OrdinalIgnoreCase);
            if (!candidate && string.IsNullOrWhiteSpace(sourceId)) return;
            SessionLineage.Link(new SessionLink
            {
                Id = id,
                Role = role,
                Workspace = workspace,
                SourceId = sourceId,
                SourceRole = sourceRole ?? "",
                SourceWorkspace = sourceWorkspace ?? "",
                Purpose = purpose,
                Target = target ?? ""
            });
        }

        /// <summary>
        /// 取（必要时创建）某个项目的 Loop 会话。历史按「项目 + 会话 id」分开存，
        /// 改进产物（修订提案、源码修改）仍落在全局。
        /// </summary>
        /// <param name="sessionId">null = 该项目最近的 Loop 会话（没有就新建）；"" = 总是新建。</param>
        /// <param name="title">新建时的标题；null = 用索引里已有的标题。</param>
        private LoopView EnsureLoop(string workspace, bool select, string sessionId = null, string title = null,
            string model = null, string effort = null, bool seedTitle = false, string sourceWorkspace = null)
        {
            string target = workspace;
            if (string.IsNullOrWhiteSpace(target)) target = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(target)) target = _settings.Projects.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
            {
                AppNotify.warn(this, "Loop", Localization.T("请先打开一个会话，Loop 需要工作区。"), AntdUI.TAlignFrom.TR, null, 3);
                return null;
            }

            string id = sessionId;
            if (id == null)
                id = LoopIndex.List()
                    .FirstOrDefault(l => Paths.Same(l.Workspace, target))?.SessionId
                    ?? LoopRef.LegacyId;
            else if (id.Length == 0)
                id = AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]);

            // 恢复标签页时从衍生关系找回 /complain 的来源会话工作区（只读）
            if (string.IsNullOrWhiteSpace(sourceWorkspace))
                sourceWorkspace = SessionLineage.Get(id)?.SourceWorkspace;

            string key = LoopKey(target, id);
            if (_loops.TryGetValue(key, out var existing))
            {
                if (_floatingWindows.TryGetValue(existing.View, out var floatForm))
                {
                    WindowFocus.ShowOrActivate(floatForm, this);
                    _loopView = existing.View;
                    _loopPage = existing.Page;
                    return existing.View;
                }
                DetachFromTiled(existing.View);
                // 关掉的标签页只是从标签栏移除：会话与视图继续存活，这里把页面挂回去
                if (existing.Page.Parent == null) _tabs.Pages.Add(existing.Page);
                if (select) _tabs.SelectTab(existing.Page);
                _loopView = existing.View;
                _loopPage = existing.Page;
                UpdateTabIcon(existing.Page);
                SaveOpenTabs();
                if (!select) _graph?.RefreshGraph();
                return existing.View;
            }

            if (title != null) LoopIndex.Rename(target, id, title, seed: seedTitle);

            // 用户显式打开（总览/表格/关系图/搜索跳转）＝撤销「主动关闭」标记；自动补建被守卫挡在调用方，
            // 到不了这里。不清的话关闭→重开→再关闭的循环里标记虽然幂等，语义上却是「开着还当关着」。
            _loopClosedByUser.Remove(key);

            var view = new LoopView { Dock = DockStyle.Fill };
            // 没选中的 Loop 页先暂停渲染：Initialize 读历史的那次全量构建也不要白做（与 EnsureView 同口径）
            view.SetActive(select);
            view.SessionTarget = () => (Current?.Id ?? "", (Current?.Book.Turns.Count ?? 1) - 1);
            view.Sessions = () => _sessions;
            view.Iterate = () => ShowIterationAsync(target);
            view.HarnessAssistRequested += page => OpenHarnessAssistant(target, page);
            view.TransferToWorker = turns => TransferToWorker(target, turns, view.Model, view.Effort, view.SessionId);
            view.ForkRequested += ForkLoop;
            view.NewSessionRequested += NewLoopSession;
            view.ComplaintRequested += text => PostComplaint(target, text, view.Model, view.Effort,
                view.SessionId, "loop", target);
            // 「名称」取页头同一份显示标题：LoopView.Title 是 loops.json 的裸标题，自动总结前为空；
            // ComposeTitle 会补上工作区名与「新会话」兜底，避免提示词里「- 名称：」空着。
            view.ImprovePageRequested += (v, region) => OpenImproveSession("Loop 页", DisplayTitle(v),
                "Loop 会话", $"{nameof(LoopView)} → {v.SessionId}（{v.Workspace}）", region);
            // 平铺方块放不下左右侧栏：要展开侧栏时先摘出平铺视图（延后一轮，别在方块输入框的按键事件里拆方块）
            view.NeedsFullView += () => PromoteFromTiledLater(view);
            // 协作的启动与监测都在 I（LoopSessionHost.StartCollab/CollabMonitor）：
            // 壳只提供「同工作区其他 Loop 会话」的列举（@ 引用与 ReadSession 清单用）。
            // 这条委托会在 agent 的工具线程上被调用，列举会话要回到界面线程。
            view.CollabPeers = () => OnUi(() => _loops.Values
                .Select(e => e.View)
                .Where(v => v != null && Paths.Same(v.Workspace, target))
                .ToList());
            view.Loops = () => OnUi(() => _loops.Values.Select(e => e.View).Where(v => v != null).ToList());
            view.Initialize(target, () => _settings, id, sourceWorkspace);
            // 同 SessionView：transcript 延迟回读在后台预热，别让第一次 checkpoint 在 UI 线程踩回读
            if (view.Book.Turns.Count > 0)
                _ = Task.Run(() => ChatStore.WarmTranscripts(view.Book.Turns));
            // 来源会话（/complain、/fork、转交、协作）带过来的模型与强度：新会话按它起步
            if (!string.IsNullOrWhiteSpace(model)) view.AdoptParameters(model, effort);
            var page = new AntdUI.TabPage
            {
                Text = LoopTabText(target, id),
                IconSvg = UiIcons.Of(UiIcons.Loop, UiStyle.Muted),
                ReadOnly = false,
                Tag = view,
                Dock = DockStyle.Fill
            };
            page.Controls.Add(view);
            view.TargetPane.ExpandedChanged += SyncSidebarExplorer;
            RememberViewSeen(view);
            view.StateChanged += v =>
            {
                UpdateTabIcon(page);
                // 标签页关掉后只剩会话列表能看状态：[Loop] 页的行跟着刷新
                RefreshOverview();
            };
            view.TitleChanged += text =>
            {
                page.Text = text;
                RefreshOverview();
            };
            // Loop 侧旁路跑完：与 Worker 侧同一处理——只落会话历史（标题硬标「旁路」），不开标签页
            view.SideWorkEvicted += OnSideWorkEvicted;
            // Loop 通知上的「打开会话」：页签关掉了就重新挂上再选中
            view.ActivatePage = () =>
            {
                if (!_loops.ContainsKey(key)) return false;   // 会话已删：别再挂回一个孤儿页
                if (page.Parent == null) _tabs.Pages.Add(page);
                _tabs.SelectTab(page);
                return true;
            };
            _tabs.Pages.Add(page);
            // 先登记再选中：OnSelectedTabChanged 按 _loops 逐个设激活态，晚登记会让新页漏在暂停态
            _loops[key] = (view, page);
            TouchLoopBook(view);
            TrimLoopBooks();
            // 新建页面不主动跳转：/complain 只让它出现在标签栏，用户自己去点
            if (select) _tabs.SelectTab(page);
            _loopView = view;
            _loopPage = page;
            SaveOpenTabs();
            if (!select) _graph?.RefreshGraph();
            return view;
        }

        /// <summary>这个 Loop 视图刚被用户看过：Book LRU 的「最近使用」时间。</summary>
        private void TouchLoopBook(LoopView view)
        {
            if (view == null) return;
            _loopBookTouch[view] = DateTime.Now.Ticks;
            if (view.BookReleased) _ = view.RestoreBookAsync();
        }

        /// <summary>Book LRU 超上限：把最久没看的空闲 Loop 视图历史降级成计数（F-b67d81b3 方案 A）。</summary>
        private void TrimLoopBooks()
        {
            List<LoopView> dead = null;
            foreach (var kv in _loopBookTouch)
            {
                // 视图已销毁，或它的条目已不在 _loops（ReleaseLoopView 摘掉了）——LRU 表里一起清掉
                bool alive = !kv.Key.IsDisposed && _loops.Values.Any(e => ReferenceEquals(e.View, kv.Key));
                if (!alive) (dead ??= new List<LoopView>()).Add(kv.Key);
            }
            if (dead != null) foreach (var v in dead) _loopBookTouch.Remove(v);
            while (_loopBookTouch.Count > LoopBookLimit)
            {
                LoopView oldest = null;
                long oldestAt = long.MaxValue;
                foreach (var kv in _loopBookTouch)
                {
                    if (kv.Value < oldestAt) { oldestAt = kv.Value; oldest = kv.Key; }
                }
                if (oldest == null) break;
                _loopBookTouch.Remove(oldest);
                if (!oldest.IsDisposed) oldest.ReleaseBook();
            }
        }

        private static string LoopKey(string workspace, string sessionId)
            => Paths.Normalize(workspace) + "|" + sessionId;

        /// <summary>后台线程（agent 工具线程）要碰界面时切回界面线程；已在界面线程就直接执行。</summary>
        private T OnUi<T>(Func<T> work)
            => InvokeRequired ? (T)Invoke(work) : work();

        /// <summary>同上，只求副作用（忽略返回值）。</summary>
        private void OnUi(Action work)
        {
            if (work == null) return;
            if (InvokeRequired) Invoke(work);
            else work();
        }

        private static string LoopTabText(string workspace, string sessionId)
        {
            string summary = LoopIndex.Title(workspace, sessionId);
            // 与 Worker 标签同格式（工作区文件夹名 · 内容简述），Loop 身份由 Loop 图形区分，
            // 颜色跟 Worker 一样表示状态：运行中紫色、中断/失败红色、空闲灰色
            string text = Session.ComposeTitle(workspace, summary);
            // 同一项目可以有多个 Loop 会话：还没总结出标题时补 id 尾段，免得标签页文本一模一样
            if (string.IsNullOrWhiteSpace(summary)
                && !string.Equals(sessionId, LoopRef.LegacyId, StringComparison.Ordinal))
                text += " · " + (sessionId?.StartsWith("loop-", StringComparison.Ordinal) == true
                    ? sessionId["loop-".Length..]
                    : sessionId);
            return text;
        }

        /// <summary>[Puppet] 页点开聊天室：一个工作区一个聊天室一个标签页（key 只用房间 key），内容由聊天室定时刷新。</summary>
        private PuppetView EnsurePuppet(string host, string workspace)
        {
            string room = PuppetBoard.RoomKey(workspace);
            string key = room.Length > 0 ? room : (host ?? "@A");
            if (_puppets.TryGetValue(key, out var existing))
            {
                _tabs.SelectTab(existing.Page);
                UpdateTabIcon(existing.Page);
                return existing.View;
            }

            var view = new PuppetView { Dock = DockStyle.Fill };
            string FeedbackWorkspace() => _lastSession?.Workspace ?? SourceSync.InstallRoot;
            view.ComplaintRequested += text => PostComplaint(FeedbackWorkspace(), text);
            var info = PuppetBoard.Rooms().FirstOrDefault(r => string.Equals(r.Workspace, room, StringComparison.OrdinalIgnoreCase));
            var page = new AntdUI.TabPage
            {
                Text = "Puppet · " + (info?.Title ?? (room.Length > 0 ? room : host ?? "@A")),
                IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Muted),
                ReadOnly = false,
                Tag = view,
                Dock = DockStyle.Fill
            };
            page.Controls.Add(view);
            _tabs.Pages.Add(page);
            view.StateChanged += v => UpdateTabIcon(page);
            view.Initialize(host, room);
            _tabs.SelectTab(page);
            view.Reload();
            _puppets[key] = (view, page);
            return view;
        }

        public OperationResult SelectProject(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return OperationResult.Failure("工作区不能为空");
            _overview.FocusProject(workspace);
            RefreshOverview();
            return OperationResult.Success($"已选中项目 {workspace}");
        }

        public OperationResult OpenNewSession(string workspace = "")
        {
            OpenNewSessionTab(workspace ?? "");
            return OperationResult.Success("已打开新建会话页");
        }

        public string NewSessionDraft
        {
            set
            {
                if (_newPage?.Tag is NewSessionView view) view.Draft = value ?? "";
            }
        }

        [PuppetAction(Desc = "把草稿写进新建会话页的输入框（不提交）")]
        public OperationResult SetNewSessionDraft(string text)
        {
            if (_newPage?.Tag is not NewSessionView view) return OperationResult.Failure("没有新建会话页，先调用 OpenNewSession");
            view.Draft = text ?? "";
            return OperationResult.Success("已写入新建会话草稿");
        }

        [PuppetAction(Desc = "提交新建会话页的草稿并创建会话")]
        public OperationResult SubmitNewSession()
        {
            if (_newPage?.Tag is not NewSessionView view) return OperationResult.Failure("没有新建会话页，先调用 OpenNewSession");
            view.SubmitDraft();
            return OperationResult.Success("已提交新建会话（校验不通过会弹出提示）");
        }

        /// <summary>
        /// 全文搜索命中跳转：打开会话（Worker 打开标签页，Loop 建/切 Loop 页）后，
        /// 滚到命中的那一轮那一步并高亮关键字。轮次是 1 起（SessionHit.Turn），聊天区按 0 起。
        /// </summary>
        private void JumpToHit(object owner, OpenLoop.Core.Tools.SessionHit hit)
        {
            if (hit == null) return;
            int turn = Math.Max(0, hit.Turn - 1);
            string query = hit.Match;
            if (owner is LoopRef loop)
            {
                var view = EnsureLoop(loop.Workspace, select: true, loop.SessionId);
                if (view != null) OnUi(() => view.JumpToHit(turn, hit.Step, query));
                return;
            }
            if (owner is not Session session) return;
            if (session.Id.StartsWith("loop:", StringComparison.Ordinal))
            {
                var view = EnsureLoop(session.Workspace, select: true, session.Id["loop:".Length..]);
                if (view != null) OnUi(() => view.JumpToHit(turn, hit.Step, query));
                return;
            }
            if (session.Id.StartsWith("puppet:", StringComparison.Ordinal)) return;   // 留言板会话没有本地正文
            ShowSession(session);
            // 视图是按需建的（冷会话要读历史）：排到本轮界面消息之后，等行建出来再滚
            if (session.View != null) OnUi(() => session.View.JumpToHit(turn, hit.Step, query));
        }

        /// <summary>Puppet 用：点全文搜索命中子行（第 turn 轮 1 起、step 0=用户/回复），返回是否落到会话视图。</summary>
        public bool JumpToSearchHit(string sessionTitle, int turn, int step, string word)
        {
            var session = FindByTitle(sessionTitle)
                ?? _sessions.FirstOrDefault(s => s.Id.StartsWith(sessionTitle ?? "", StringComparison.OrdinalIgnoreCase));
            if (session == null) return false;
            ShowSession(session);
            EnsureView(session);
            return OnUi(() => session.View?.JumpToHit(Math.Max(0, turn - 1), step, word) ?? false);
        }

        private Session FindByTitle(string title)
            => _sessions.FirstOrDefault(s => string.Equals(s.Title, title, StringComparison.OrdinalIgnoreCase));

        private async void OnFormLoad(object sender, EventArgs e)
        {
            // 重启脚本靠这个标记判断新壳已经进到界面（比只看进程存活可靠）
            IterationRunner.MarkShellStarted();
            _overview.Initialize();
            _overview.OpenRequested += ShowSession;
            _overview.LoopRequested += (workspace, sessionId) => EnsureLoop(workspace, true, sessionId);
            // 会话列表里 Loop 行的状态取自仍然存活的视图（标签页关掉后仍在跑）
            _overview.LoopState = (workspace, sessionId) =>
                _loops.TryGetValue(LoopKey(workspace, sessionId), out var live)
                    ? live.View.DisplayState
                    : SessionState.Idle;
            // 全文搜索：活着的 Loop 视图内存里有轮次，关掉标签页的回读对话文件
            _overview.LiveLoop = (workspace, sessionId) =>
                _loops.TryGetValue(LoopKey(workspace, sessionId), out var live) ? live.View : null;
            _overview.PuppetRequested += (host, agentId) => EnsurePuppet(host, agentId);
            _overview.NewSessionRequested += OpenNewSessionTab;
            _overview.DeleteRequested += OnDeleteRequested;
            _overview.RemoveProjectRequested += OnRemoveProjectRequested;
            _overview.LedgerRequested += OpenLedgerForWorkspace;
            _overview.LoopIterateRequested += () => _ = ShowIterationAsync(global::OpenLoop.Service.Source.LoopScope.SessionWorkspace);
            _overview.LoopLedgerRequested += () => OpenLedgerForWorkspace(global::OpenLoop.Service.Source.LoopScope.SessionWorkspace);
            _overview.OpenActiveSessionsRequested += OpenActiveSessions;
            // 全文搜索命中子行：打开会话后跳到那一轮那一步，并把关键字高亮出来
            _overview.HitRequested += (owner, hit) => JumpToHit(owner, hit);

            _settings = BotMode && !string.IsNullOrWhiteSpace(BotWorkspace)
                ? AppSettings.For(BotWorkspace)
                : AppSettings.Load();
            ChatFlow.ChatFlowControl.MarkdownMaxChars = _settings.MarkdownMaxChars;
            ChatFlow.ChatFlowControl.MarkdownEnabled = _settings.MarkdownEnabled;
            if (string.IsNullOrWhiteSpace(_settings.Workspace))
                _settings.Workspace = TryGetDevRepoWorkspace() ?? Directory.GetCurrentDirectory();
            await OpenCodeHub.RefreshAsync();

            // Bot 模式：只建一个 Bot 会话并浮出成单窗口（不摆总览/标签栏、不恢复上次标签）
            if (BotMode)
            {
                await OpenBotSessionAsync();
                RestoreWindowBounds();
                _ = RefreshCatalogAsync();
                return;
            }

            _tabs.SelectTab(_overviewPage);
            RestoreSessions();
            RestoreTabs();
            if (_settings.Projects.Count == 0 && _sessions.Count == 0) OpenNewSessionTab("");
            else RefreshOverview();
            _ = BackfillStepsAsync();

            RestoreWindowBounds();
            _ = RefreshCatalogAsync();
            _ = CheckSourcesAsync();

            // 壳刚被迭代重启过：回到原来的 Loop 会话，再把结果报告弹出来
            if (!string.IsNullOrWhiteSpace(Startup.Loop)) OpenLoop(Startup.Loop);
            if (Startup.Iteration) ShowIterationReportOnStartup();
            else if (IterationRunner.TakeShellFailure())
            {
                ExitTrace.Write("壳重启失败：新壳没起来，已回退旧版本");   // 非迭代重启的失败标记别带到下一轮迭代
                MessageBox.Show(this, Localization.T("上一次换壳没有完成：当前仍是旧版本。可重新执行迭代。"),
                    Localization.T("迭代"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            _workerSync.Tick += OnWorkerSyncTick;
            _workerSync.Start();
            _autoIterateGrace = DateTime.Now.AddSeconds(AutoIterateGraceSeconds);
        }

        private void OnWorkerSyncTick(object sender, EventArgs e)
        {
            // 关标签时被守卫挡下的 Loop 视图在这里复检（同一节拍，不另起 Timer）
            RetryPendingLoopReleases();
            _ = SyncWorkerSessionsAsync();
            CheckAutoIterate();
        }

        /// <summary>
        /// 自动迭代：I 在启动/入账时算好「源码攒够提交没有」，这里只负责人——没会话在跑才触发，
        /// 15/10/5 秒三次预告通知后自动拉起迭代窗口并自动开始；有会话在跑就等它跑完（下个 tick 再判）。
        /// 开关在设置里，默认关。
        /// </summary>
        private void CheckAutoIterate()
        {
            if (!_settings.AutoIterate || _closing) return;
            if (_iterationStatus is "running" or "restarting") return;
            if (_iterationForm is { IsDisposed: false }) return;
            if (DateTime.Now < _autoIterateGrace) return;

            var state = AutoIterate.Load();
            if (!state.Available)
            {
                _autoIterateNotices.Clear();
                return;
            }

            string head = state.Head ?? "";
            if (string.IsNullOrEmpty(head)) return;
            if (string.Equals(head, _autoIterateHead, StringComparison.OrdinalIgnoreCase)) return;

            // 有会话在跑就不进倒计时：等它们跑完（换版会中断），也顺便给自动核验会话让路
            if (BusySessions().Length > 0)
            {
                _autoIterateNotices.Clear();
                return;
            }

            if (_autoIterateNotices.Count == 0)
            {
                _autoIterateHead = head;
                _autoIterateStartAt = DateTime.Now.AddSeconds(AutoIterateNoticeSeconds[0]);
                _autoIterateNotices.AddRange(AutoIterateNoticeSeconds);
            }

            var now = DateTime.Now;
            int remaining = Math.Max(0, (int)Math.Ceiling((_autoIterateStartAt - now).TotalSeconds));

            // 到预告点就弹一次并移除：15 → 10 → 5
            while (_autoIterateNotices.Count > 0 && remaining <= _autoIterateNotices[0])
            {
                int seconds = _autoIterateNotices[0];
                _autoIterateNotices.RemoveAt(0);
                AppNotify.info(this, Localization.T("准备自动更新"),
                    string.Format(Localization.T("源码已累积 {0} 次提交，{1} 秒后自动更新 A/I"), state.Commits, seconds),
                    AntdUI.TAlignFrom.TR, null, 4);
            }

            if (_autoIterateNotices.Count > 0) return;   // 还没到开始时刻

            // 5 秒预告已弹、又过了 AutoIterateAfterLastSeconds：自动开始
            if (now < _autoIterateStartAt.AddSeconds(AutoIterateAfterLastSeconds)) return;

            _autoIterateHead = head;

            // 自动开始：拉出迭代窗口（用户看得见进度）并直接点「开始」，不再问「有会话在跑」——这里已经保证空闲
            _ = ShowIterationAsync(null, autoStart: true);
        }

        /// <summary>
        /// 启动时对比源码与运行版本（章程 §3）。这里只报状态：
        /// 迭代轮次由 Loop 执行，不在这里偷偷编译/替换。
        /// </summary>
        private async Task CheckSourcesAsync()
        {
            try
            {
                // 预探测环境缺口（缺 git / dotnet SDK / 源码树）：缓存 5 分钟，供「改进此页」与会话开场提示同步取用
                _ = global::OpenLoop.Service.Source.EnvironmentGuide.ProbeAsync();
                var check = await global::OpenLoop.Service.Source.SourceSync.CheckAsync();
                AppLog.Info("源码同步：" + check);

                if (check.State == global::OpenLoop.Service.Source.SourceState.NoGit)
                    AppNotify.warn(this, Localization.T("未找到 git"),
                        Localization.T("撤回对话、迭代与版本溯源都依赖 git，请安装并加入 PATH 后重启。"),
                        AntdUI.TAlignFrom.TR, null, 8);
                else if (check.UpstreamNewer)
                    AppNotify.warn(this, Localization.T("上游有更新"), check.Detail,
                        AntdUI.TAlignFrom.TR, null, 6);
                else if (check.State == global::OpenLoop.Service.Source.SourceState.Newer)
                    AppNotify.info(this, Localization.T("源码有更新"),
                        string.Format(Localization.T("源码 {0} 高于运行版本 {1}，可以迭代。"), check.SourceVersion, check.RunningVersion),
                        AntdUI.TAlignFrom.TR, null, 5);
                else if (check.State == global::OpenLoop.Service.Source.SourceState.Older)
                    AppNotify.warn(this, Localization.T("源码过旧"),
                        string.Format(Localization.T("源码 {0} 低于运行版本 {1}："), check.SourceVersion, check.RunningVersion) +
                        Localization.T("IterNoteSourceOlderChoice"),
                        AntdUI.TAlignFrom.TR, null, 6);

                foreach (var (spec, sync) in await global::OpenLoop.Service.Source.SourceSync.CheckComponentsAsync())
                {
                    AppLog.Info(spec.Label + " 同步：" + sync);
                    if (sync.State == global::OpenLoop.Service.Source.SourceState.Failed)
                        AppNotify.warn(this, spec.Label + Localization.T(" 同步失败"), sync.Detail,
                            AntdUI.TAlignFrom.TR, null, 8);
                    else if (sync.Forked)
                        AppNotify.info(this, spec.Label + Localization.T(" 已换 fork"), sync.Detail,
                            AntdUI.TAlignFrom.TR, null, 8);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("源码同步失败：" + ex.Message);
            }
        }

        private readonly List<string> _iterationSteps = new();
        private string _iterationStatus = "idle";
        private IterationForm _iterationForm;

        /// <summary>自动迭代：壳启动后先安定一会儿再读 I 的判据。</summary>
        private DateTime _autoIterateGrace;
        /// <summary>倒计时开始时刻（从 15 秒预告起算，5 秒预告后 5 秒自动开始）。</summary>
        private DateTime _autoIterateStartAt;
        /// <summary>还没弹过的预告秒数（15 → 10 → 5 逐个弹完）；空 = 没在倒计时。</summary>
        private readonly List<int> _autoIterateNotices = [];
        /// <summary>已经提示/处理过的那次 HEAD，避免同一个状态反复弹。</summary>
        private string _autoIterateHead;
        private const int AutoIterateGraceSeconds = 30;
        /// <summary>倒计时预告点（秒）：到每个点各弹一次通知，最后一次 5 秒后自动开始。</summary>
        private static readonly int[] AutoIterateNoticeSeconds = [15, 10, 5];
        /// <summary>最后一个预告点（5 秒）之后再等多久自动开始。</summary>
        private const int AutoIterateAfterLastSeconds = 5;

        /// <summary>Puppet 用：上一轮迭代状态（idle / running / ok / staged / failed）与逐步结果。</summary>
        public string IterationStatus => _iterationStatus;

        public string IterationSteps => string.Join("\n", _iterationSteps.Select(IterationRunner.ProgressLine));

        /// <summary>Puppet 用：打开迭代确认窗口（只出计划，不自动开始）。</summary>
        public OperationResult OpenIterationDialog()
        {
            _ = ShowIterationAsync(null);
            return OperationResult.Success("已打开迭代确认窗口");
        }

        /// <summary>Puppet 用：在确认窗口里点「开始迭代」。</summary>
        public bool StartIterationDialog()
        {
            if (_iterationForm is not { IsDisposed: false }) return false;
            _iterationForm.StartFromPuppet();
            return true;
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string IterationPlanText => _iterationForm?.PlanText ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string IterationDialogLog => _iterationForm?.LogText ?? "";

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string IterationDialogStatus => _iterationForm?.StatusText ?? "";

        /// <summary>Puppet 用：不开窗口跑一轮（编译/发布/登记 + 换 A/I，不动壳），轮询 IterationStatus。</summary>
        [PuppetAction(Desc = "后台跑一轮迭代（编译/发布/登记并换掉 A/I），进度看 IterationStatus/IterationSteps")]
        public OperationResult StartIteration()
        {
            _ = RunIterationAsync();
            return OperationResult.Success("已开始迭代，轮询 IterationStatus");
        }

        /// <summary>Puppet 用：重启 A/I 到已登记版本。</summary>
        [PuppetAction(Desc = "把 A/I 重启到已登记的版本（不动壳）")]
        public OperationResult ApplyStaged()
        {
            _ = ApplyStagedAsync();
            return OperationResult.Success("已请求把 A/I 换到已登记版本，结果看 IterationStatus");
        }

        private async Task<string> ApplyStagedAsync()
        {
            _iterationStatus = "restarting";
            bool applied = true;
            foreach (string role in new[] { global::OpenLoop.Service.Bus.BusRoles.A, global::OpenLoop.Service.Bus.BusRoles.I })
            {
                var step = await global::OpenLoop.Service.Source.Iteration.RestartAsync(role);
                _iterationSteps.Add(step.ToString());
                applied &= step.Ok;
                await Task.Delay(1500);   // A 先回来，再换 I
            }
            AppLog.Info("迭代换版：" + string.Join(" | ", _iterationSteps.TakeLast(2)));
            _iterationStatus = applied ? "ok" : "staged";
            return applied ? "已请求重启" : "重启被拒（忙），稍后再试";
        }

        /// <summary>
        /// 壳重启的内部工具（壳调试/迭代都走这一条）：先起交接 helper，确认它起来了才退出；
        /// helper 等本进程退出后再拉起新壳，进到界面才算成功（失败重试 3 次）。helper 没起来就留在当前壳。
        /// </summary>
        [PuppetAction(Risk = "High", Desc = "重启壳：默认同一份二进制；from 给一个含 OpenLoop.exe 的目录则重启到那一份（先备份、失败回滚）。只换壳，A/I 与正在跑的 Worker 会话不动")]
        public OperationResult RestartShell(string workspace = "", string from = "")
        {
            string target = workspace;
            if (string.IsNullOrWhiteSpace(target)) target = _loopView?.Workspace ?? "";
            if (string.IsNullOrWhiteSpace(target)) target = Workspace;
            if (string.IsNullOrWhiteSpace(target)) target = _settings.Workspace ?? "";

            string busy = BusyInShell();
            if (busy.Length > 0)
                return OperationResult.Failure("壳自己进程里的活还在跑（重启会中断），先停下：\n" + busy);
            if (_iterationStatus is "running" or "restarting")
                return OperationResult.Failure("迭代正在进行，等它自己重启壳");

            bool started = string.IsNullOrWhiteSpace(from)
                ? IterationRunner.LaunchShellRestart(target)
                : IterationRunner.LaunchRestarter(new ShellStage(from.Trim(), ""), target);
            ExitTrace.Write("壳重启请求（RestartShell）：started=" + started + " from=" + from + " workspace=" + target);
            if (!started)
                return OperationResult.Failure("交接 helper 没起来，壳保持运行；看 logs/iteration-restart.log");

            // 交接标记：A/I 不随旧壳退出，等新壳发布 pid 后改守护它；新壳按落盘的标签页接回原会话
            // 让这次 Puppet 响应先写回去，再退出
            ExitForShellHandoff();
            return OperationResult.Success("交接 helper 已起来，壳即将退出并由它拉起新壳（A/I 与 Worker 会话保持运行）");
        }

        /// <summary>
        /// 交接 helper 已起来：打交接标记、让本次响应先写回去，再退出本进程。
        /// 迭代成功后重启壳（IterationForm.ShellRestart）与 Puppet 的 RestartShellOnly 共用这一处。
        /// </summary>
        private void ExitForShellHandoff()
        {
            // 迭代窗口的回调在线程池线程上（LoopApiClient 全程 ConfigureAwait(false)），
            // 那里 new 的 Forms.Timer 永远不 Tick、Application.Exit 也就从不发生：旧壳原地活着，
            // helper 干等（2026-12-11 实测 3 分 46 秒，最后靠用户手工关窗）。
            // 标记与看门狗先落，再回 UI 线程发起退出。
            ShellHandoff.Begin();
            ExitTrace.Write("退出：交接 helper 已起来，请求 Application.Exit");
            ForceExitIfStuck();
            if (InvokeRequired)
            {
                if (!IsHandleCreated) return;
                try { BeginInvoke(new Action(() => StartExitTimer())); } catch { }
                return;
            }
            StartExitTimer();
        }

        /// <summary>给本次响应留 500ms 写回去再退出（必须在 UI 线程上建，Forms.Timer 靠窗口消息驱动）。</summary>
        private static void StartExitTimer()
        {
            var exit = new System.Windows.Forms.Timer { Interval = 500 };
            exit.Tick += (_, _) =>
            {
                exit.Stop();
                exit.Dispose();
                Application.Exit();
            };
            exit.Start();
        }

        /// <summary>
        /// Application.Exit 不生效时的兜底：交接标记已经落盘，A/I 会等新壳接手；这里到点强制退出，
        /// 不让换壳卡在「旧壳不肯退、helper 干等」上（helper 的等待窗口是 300 秒）。
        /// 收摊已经开始（<see cref="_closing"/>）时只给更宽的硬上限，别在 Flush 中途把进程砍掉。
        /// </summary>
        private void ForceExitIfStuck(string note = "（交接标记已落，A/I 等新壳）")
        {
            var watchdog = new Thread(() =>
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
                while (DateTime.UtcNow < deadline)
                {
                    if (_closing) break;   // 正常收摊开始了，交给 OnFormClosing 走完
                    Thread.Sleep(500);
                }
                if (_closing)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(60));
                    ExitTrace.Write("退出：收摊 60 秒仍未结束，强制退出" + note);
                }
                else
                {
                    ExitTrace.Write("退出：Application.Exit 30 秒仍未生效，强制退出" + note);
                }
                // Environment.Exit 不执行 using 的 Dispose：先收掉 Supervisor 的 A/I（交接重启时 StopAll 自己会跳过）
                try { Program.StopWorkers?.Invoke(); } catch { }
                Environment.Exit(0);
            })
            { IsBackground = true, Name = "exit-watchdog" };
            watchdog.Start();
        }

        /// <summary>
        /// 壳已发布：起交接 helper，确认起来了才退出本进程；返回 false = 这次不重启（留在当前壳）。
        /// 迭代窗口的「壳重启」与 Puppet 的 RestartShellOnly 共用这一处，别各写一份。
        /// </summary>
        private bool RestartToShell(string dir, string version, string workspace)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                AppLog.Error("壳重启跳过：没有发布目录");
                return false;
            }
            bool started = IterationRunner.LaunchRestarter(new ShellStage(dir, version), workspace);
            ExitTrace.Write("壳重启请求：started=" + started + " dir=" + dir);
            if (!started)
            {
                // helper 没起来就退出等于把整个壳丢掉（没人接手）：留在当前版本，把原因说清楚
                AppLog.Error("壳重启没有启动起来，继续用当前壳：" + dir);
                return false;
            }
            // 交接标记：A/I 不随旧壳退出，新壳启动后接手；正在跑的 Worker 会话不断
            ExitForShellHandoff();
            return true;
        }

        /// <summary>迭代窗口/无窗口迭代用的工作区：会话、Loop 页、设置依次兜底。</summary>
        private string IterationWorkspace(string workspace)
        {
            string target = workspace;
            if (string.IsNullOrWhiteSpace(target)) target = _loopView?.Workspace ?? "";
            if (string.IsNullOrWhiteSpace(target)) target = Workspace;
            if (string.IsNullOrWhiteSpace(target)) target = _lastSession?.Workspace ?? "";
            if (string.IsNullOrWhiteSpace(target)) target = _settings.Workspace ?? "";
            return target;
        }

        /// <summary>
        /// Puppet 用：只换壳——先出计划，壳没有变化就直接拒绝；有变化则后台跑一轮「只发布壳」的迭代，
        /// 成功后走同一条交接链路重启自己。A/I 不发布、不登记、不重启（换版期间它们照常跑）。
        /// </summary>
        [PuppetAction(Risk = "High",
            Desc = "只换壳：编译并发布壳，成功后重启界面（A/I 不发布、不登记、不重启）；壳没有变化时直接拒绝。进度看 IterationStatus/IterationSteps")]
        public async Task<OperationResult> RestartShellOnly(string workspace = "")
        {
            string target = IterationWorkspace(workspace);

            string busy = BusyInShell();
            if (busy.Length > 0)
                return OperationResult.Failure("壳自己进程里的活还在跑（重启会中断），先停下：\n" + busy);
            if (_iterationStatus is "running" or "restarting")
                return OperationResult.Failure("迭代正在进行，等它自己重启壳");

            IterationPlanResult planned;
            try
            {
                using var client = new LoopApiClient();
                planned = await client.IterationPlanAsync(target);
            }
            catch (Exception ex)
            {
                return OperationResult.Failure("算不出迭代计划：" + ex.Message);
            }

            var shell = (planned?.Plan ?? []).FirstOrDefault(p => p.Role == "shell");
            if (shell?.Update != true)
                return OperationResult.Failure("壳没有变化（当前 " +
                    (string.IsNullOrWhiteSpace(shell?.Current) ? "未知" : shell.Current) + "），不需要换壳");

            _iterationStatus = "running";
            _iterationSteps.Clear();
            _iterationSteps.Add("plan shell-only " + shell.Current + "→" + shell.Target);
            // 其他节点也有改动时照实说：这一轮不会应用它们（它们要等全量迭代）
            string others = string.Join("、", (planned?.Plan ?? [])
                .Where(p => p.Role != "shell" && p.Update).Select(p => p.Label));
            if (others.Length > 0) _iterationSteps.Add("本轮不换：" + others);
            _ = RunShellOnlyAsync(target);
            return OperationResult.Success("已开始只换壳的迭代（" + shell.Current + " → " + shell.Target +
                "），成功后壳会退出并由交接 helper 拉起；A/I 不动" +
                (others.Length > 0 ? "（" + others + " 本轮也不换）" : ""));
        }

        /// <summary>只换壳的后台一轮：提交 → 轮询 → 发布目录到手就切壳。</summary>
        private async Task RunShellOnlyAsync(string workspace)
        {
            try
            {
                using var client = new LoopApiClient();
                await client.StartIterationAsync(workspace, shell: true, publishMode: null, ct: default,
                    shellOnly: true);
                var state = await client.WaitIterationAsync(workspace, line => _iterationSteps.Add(line));

                var report = state.Report ?? new IterationReport { Workspace = workspace };
                report.Ok = state.Ok;
                report.Version = state.Version;
                report.ShellDir = state.ShellDir;
                report.RolledBack = state.RolledBack;

                if (state.State != "done" || string.IsNullOrWhiteSpace(report.ShellDir))
                {
                    _iterationStatus = "failed";
                    string why = state.Error ?? "没有拿到壳的发布目录";
                    _iterationSteps.Add("FAIL 只换壳：" + why);
                    AppLog.Error("只换壳迭代失败：" + why);
                    return;
                }

                IterationRunner.WriteReport(report);
                if (RestartToShell(report.ShellDir, report.Version, report.Workspace)) return;

                // 壳已发布但没切过去（helper 没起来）：留在当前壳，目录写进状态等下一轮
                _iterationStatus = "staged";
                _iterationSteps.Add("壳已发布但没切过去：" + report.ShellDir);
            }
            catch (Exception ex)
            {
                AppLog.Error("只换壳迭代失败", ex);
                _iterationSteps.Add("FAIL " + ex.Message);
                _iterationStatus = "failed";
            }
        }

        /// <summary>
        /// Loop 页「迭代」：先弹确认框（谁、从哪个版本到哪个版本、改了什么），用户点头才编译与换版。
        /// 无窗口版本留给 Puppet：跳过壳，只换 A/I。
        /// </summary>
        private async Task<string> ShowIterationAsync(string workspace, bool autoStart = false)
        {
            if (_iterationForm is { IsDisposed: false })
            {
                WindowFocus.ShowOrActivate(_iterationForm, this);
                return "";   // 窗口已经开着：激活即可，别再弹通知
            }

            IterationPlanResult planned;
            try
            {
                using var client = new LoopApiClient();
                planned = await client.IterationPlanAsync(workspace ?? "");
            }
            catch (Exception ex)
            {
                return Localization.T("获取迭代计划失败：") + ex.Message;
            }

            var plan = planned?.Plan ?? [];
            string summary = planned?.Summary ?? "";

            string target = IterationWorkspace(workspace);
            var form = new IterationForm(target, plan, summary, planned?.UpstreamNewer == true, IterationNotes(planned));
            // 回调可能在线程池线程上（LoopApiClient 全程 ConfigureAwait(false)）：碰控件与弹框先回界面线程
            form.ShellRestart = report => OnUi(() =>
            {
                // 壳重启只换壳：A/I 与 Worker 会话继续跑；只有壳自己进程里的 Loop 轮/旁路会被中断
                string busy = BusyInShell();
                if (busy.Length > 0 && MessageBox.Show(form,
                        Localization.T("SessionsStillRunning") + busy + Localization.T("ConfirmRestartBusy"),
                        Localization.T("还有会话在运行"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    AppLog.Info("用户暂不重启壳，仍在运行：" + busy.Replace('\n', '；'));
                    return false;
                }

                IterationRunner.WriteReport(report);
                return RestartToShell(report.ShellDir, report.Version, report.Workspace);
            });
            form.FormClosed += (_, _) => _iterationForm = null;
            _iterationForm = form;
            ShowOnOwnScreen(form);
            form.Show(this);
            form.Activate();

            // 自动迭代：窗口摊开后直接点「开始」（用户看得见进度，仍可随时 Stop / 关窗中止）
            if (autoStart && form is { IsDisposed: false })
                form.StartFromPuppet();

            // 窗口里已经摊开了计划，调用方不用再弹通知
            return "";
        }

        /// <summary>
        /// 迭代窗口顶部的环境说明：缺 git、源码拉不下来、只有本地副本。
        /// 这些不阻断计划（二进制照常跑），但必须在窗口里写清楚，别让用户以为点下去就能换版。
        /// </summary>
        private static IReadOnlyList<string> IterationNotes(IterationPlanResult planned)
        {
            var notes = new List<string>();
            if (planned?.GitMissing == true)
                notes.Add(Localization.T("IterNoteNoGit"));
            if (!string.IsNullOrWhiteSpace(planned?.SourceOlder))
                notes.Add(Localization.T("IterNoteSourceOlder") + planned.SourceOlder);
            if (!string.IsNullOrWhiteSpace(planned?.SourceUnavailable))
                notes.Add(Localization.T("IterNoteSourceUnavailable") + planned.SourceUnavailable);
            if (!string.IsNullOrWhiteSpace(planned?.PushBlocked))
                notes.Add(Localization.T("IterPushBlocked") + planned.PushBlocked);
            if (!string.IsNullOrWhiteSpace(planned?.PushUnverified))
                notes.Add(Localization.T("IterPushUnverified") + planned.PushUnverified);
            return notes;
        }

        /// <summary>无窗口的一轮（Puppet）：不碰壳，由 I 执行，失败由 I 按迭代前的版本回退。</summary>
        private async Task<string> RunIterationAsync()
        {
            if (_iterationStatus is "running" or "restarting") return Localization.T("已有迭代在跑");
            _iterationStatus = "running";
            _iterationSteps.Clear();
            try
            {
                using var client = new LoopApiClient();
                var planned = await client.IterationPlanAsync(Workspace);
                _iterationSteps.Add("plan " + string.Join(" | ", (planned?.Plan ?? [])
                    .Select(p => $"{p.Label} {p.Current}→{p.Target} {(p.Update ? Localization.T("升版") : Localization.T("不变"))}")));

                await client.StartIterationAsync(Workspace, shell: false);
                var state = await client.WaitIterationAsync(Workspace, line => _iterationSteps.Add(line));
                if (state.State != "done")
                {
                    _iterationStatus = "failed";
                    return Localization.T("迭代失败：") + (state.Error ?? _iterationSteps.LastOrDefault() ?? "");
                }

                _iterationStatus = "ok";
                return Localization.T("迭代完成：") + state.Version;
            }
            catch (Exception ex)
            {
                AppLog.Error("迭代失败", ex);
                _iterationSteps.Add("FAIL " + ex.Message);
                _iterationStatus = "failed";
                return Localization.T("迭代失败：") + ex.Message;
            }
        }

        /// <summary>壳刚被迭代重启过：回到原来的 Loop 会话，并把结果/回退情况弹出来。</summary>
        private void ShowIterationReportOnStartup()
        {
            var report = IterationRunner.TakeReport();
            if (report == null) return;

            if (IterationRunner.TakeShellFailure())
            {
                report.Ok = false;
                report.Steps.Add(new Iteration.Step("restart shell", false, Localization.T("新壳没起来，已回退旧版本")));
            }
            report.ShellRestarted = report.Ok;

            if (!string.IsNullOrWhiteSpace(report.Workspace)) EnsureLoop(report.Workspace, select: true);
            var form = new IterationForm(report);
            form.FormClosed += (_, _) => _iterationForm = null;
            _iterationForm = form;
            ShowOnOwnScreen(form);
            form.Show(this);
            form.Activate();
        }

        /// <summary>
        /// 子窗口统一摆到主窗口所在屏幕的正中：跨屏时 CenterParent 会按主屏算，窗口就跑到另一块屏上。
        /// </summary>
        private void ShowOnOwnScreen(Form form)
        {
            if (form == null) return;
            // 最小化时控件矩形不可靠（在屏幕外），按还原后的位置取屏
            var area = (WindowState == FormWindowState.Minimized
                ? Screen.FromRectangle(RestoreBounds)
                : Screen.FromControl(this)).WorkingArea;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = CenterIn(area, form.Size);   // 先落到正确屏幕，避免先闪在别的屏
            // 建好句柄后自动缩放会改尺寸（高分屏）：尺寸定下来再正一次
            form.Shown += (_, _) =>
            {
                form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
                form.Location = CenterIn(area, form.Size);
            };
        }

        private static Point CenterIn(Rectangle area, Size size)
            => new(area.X + Math.Max(0, (area.Width - size.Width) / 2),
                   area.Y + Math.Max(0, (area.Height - size.Height) / 2));

        /// <summary>还在跑一轮的会话（Worker 轮 / Loop 轮 / 右侧旁路）：换 A/I 会把它们一起中断。</summary>
        private string BusySessions()
        {
            var running = new List<string>();
            foreach (var session in _sessions)
            {
                if (session.View?.AnyBusy == true || session.State == SessionState.Running)
                    running.Add("Worker「" + session.Title + "」");
            }
            foreach (var loop in _loops.Values)
            {
                if (loop.View?.Busy == true) running.Add("Loop「" + loop.Page?.Text + "」");
            }
            return string.Join("\n", running);
        }

        /// <summary>
        /// 壳自己进程里在跑的活（Loop 轮 / Worker 旁路）：重启壳会把它们一起中断。
        /// Worker 主轮在 A 里，壳重启不动它，所以不在这里拦。
        /// </summary>
        private string BusyInShell()
        {
            var running = new List<string>();
            foreach (var session in _sessions)
            {
                if (session.View?.SideBusy == true) running.Add(string.Format(Localization.T("Worker「{0}」的旁路"), session.Title));
                // 目标编辑只在壳内存里，重启壳会连同未保存的修改一起丢掉
                if (session.View?.TargetPane is { IsDirty: true })
                    running.Add(string.Format(Localization.T("Worker「{0}」的目标编辑（未保存）"), session.Title));
            }
            foreach (var loop in _loops.Values)
            {
                if (loop.View?.Busy == true) running.Add(string.Format(Localization.T("Loop「{0}」"), loop.Page?.Text));
                if (loop.View?.TargetPane is { IsDirty: true })
                    running.Add(string.Format(Localization.T("Loop「{0}」的目标编辑（未保存）"), loop.Page?.Text));
            }
            return string.Join("\n", running);
        }

        /// <summary>恢复上次窗口位置：原屏幕还在就原位启动，不在则回主屏居中（保留尺寸）。</summary>
        private void RestoreWindowBounds()
        {
            int width = _settings.WindowWidth;
            int height = _settings.WindowHeight;
            if (width < DipMin || height < DipMin) return;   // 首次运行：用设计器默认

            var saved = new Rectangle(_settings.WindowX, _settings.WindowY, width, height);
            StartPosition = FormStartPosition.Manual;

            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved)))
            {
                Bounds = saved;
            }
            else
            {
                var area = Screen.PrimaryScreen.WorkingArea;
                Size = new Size(Math.Min(width, area.Width), Math.Min(height, area.Height));
                Location = new Point(
                    area.X + (area.Width - Width) / 2,
                    area.Y + (area.Height - Height) / 2);
            }

            if (_settings.WindowMaximized) ToggleMaximize();
        }

        private void SaveWindowBounds()
        {
            // Bot 形态不写全局设置：窗口几何是正式壳的偏好，Bot 的单会话窗不该改它（§5.5）
            if (BotMode) return;
            // 最大化时 Bounds 是屏幕尺寸，要存还原后的矩形
            var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var result = WriteSettings(new SettingsPatch()
                .SetScalar("WindowX", bounds.X)
                .SetScalar("WindowY", bounds.Y)
                .SetScalar("WindowWidth", bounds.Width)
                .SetScalar("WindowHeight", bounds.Height)
                .SetScalar("WindowMaximized", WindowState == FormWindowState.Maximized));
            if (!result.Ok) AppLog.Warn("保存窗口位置失败：" + result.Error);
        }

        private const int DipMin = 200;

        // ---- 无标题栏窗口：Banner 拖动 + 系统缩放/阴影 ----

        private const int WmNcLButtonDown = 0x00A1;
        private const int HtCaption = 2;

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// FormBorderStyle.None 会连缩放边框和阴影一起丢掉；补 WS_THICKFRAME 找回系统缩放/贴边，
        /// 不加 WS_CAPTION，所以不会重新长出标题栏。
        /// </summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00040000 | 0x00010000;   // WS_THICKFRAME | WS_MAXIMIZEBOX
                // 不设窗口级 WS_EX_COMPOSITED（定案见 docs/DESIGN-CHATFLOW-FLICKER.md）：
                // 它会让 ChatFlow 文字/流式重绘闪，且运行时去位撤不掉已建立的合成态（Hide→Show 后仍像合成常驻）。
                // 显示瞬间的露白由 UiStyle.CloakOnShow 的 DWM cloak 遮挡（建句柄/隐藏时遮住，显示后同步重绘完整窗树再揭开），
                // 不靠窗口级合成；ChatFlow 控件自身的 WS_EX_COMPOSITED 保留（只管控件内虚拟化行合成，去掉会抖）。
                return cp;
            }
        }

        /// <summary>读主窗体当前 ExStyle（含 WS_EX_COMPOSITED 位 0x02000000），供运行时确认合成开关状态。
        /// 返回值含 WS_EX_COMPOSITED 位 = 合成开，否则关。</summary>
        [PuppetAction(Desc = "读主窗体当前扩展样式 ExStyle（含 WS_EX_COMPOSITED 位 0x2000000 即合成开）")]
        public long CompositedExStyle() => UiStyle.ExStyleOf(this);

        [PuppetAction(Desc = "读主窗体 DWM cloak 状态（true=仍被遮住；正常显示后应为 false）")]
        public bool Cloaked() => UiStyle.IsCloaked(this);

        private DateTime _bannerClickAt;

        private void OnBannerMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            // 第一次按下就进系统拖动循环，拿不到 WM_LBUTTONDBLCLK，按双击间隔自己判定
            var now = DateTime.UtcNow;
            bool doubleClick = e.Clicks == 2
                || (now - _bannerClickAt).TotalMilliseconds < SystemInformation.DoubleClickTime;
            _bannerClickAt = doubleClick ? DateTime.MinValue : now;
            if (doubleClick) { ToggleMaximize(); return; }

            ReleaseCapture();
            SendMessage(Handle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
        }

        private void OnMinimize(object sender, EventArgs e) => WindowState = FormWindowState.Minimized;

        private void OnToggleMaximize(object sender, EventArgs e) => ToggleMaximize();

        private void OnCloseWindow(object sender, EventArgs e) => Close();

        private void ToggleMaximize()
        {
            if (WindowState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
                return;
            }

            ApplyMaximizedBounds();
            WindowState = FormWindowState.Maximized;
        }

        /// <summary>
        /// 无边框窗口默认会连任务栏一起盖住；这里把工作区当客户区，再把缩放边框算到屏幕外，
        /// 最大化后不留边框色带。
        /// 注意：MaximizedBounds 的位置是相对主屏的，Windows 会自行加上目标屏偏移；
        /// 传屏幕绝对坐标会在副屏上再加一次原点（窗口跑到整个桌面之外）。
        /// </summary>
        private void ApplyMaximizedBounds()
        {
            var work = Screen.FromControl(this).WorkingArea;
            int dx = Width - ClientSize.Width;
            int dy = Height - ClientSize.Height;
            MaximizedBounds = new Rectangle(-dx / 2, -dy / 2, work.Width + dx, work.Height + dy);
        }

        private void OnWindowResize(object sender, EventArgs e)
        {
            bool maximized = WindowState == FormWindowState.Maximized;
            if (maximized != _maxIconRestore)
            {
                _maxIconRestore = maximized;
                _btnMax.IconSvg = UiIcons.Of(maximized ? UiIcons.Restore : UiIcons.Maximize, UiStyle.Text);
            }
            if (WindowState != FormWindowState.Normal) return;
            // MaximizedBounds 只取决于所在屏的工作区：拖动时每像素重算一次纯属浪费，合并到停手后一次
            _maxBoundsTimer.Stop();
            _maxBoundsTimer.Start();
        }

        private bool _maxIconRestore;

        private readonly System.Windows.Forms.Timer _maxBoundsTimer = new() { Interval = 120 };

        private void RefreshOverview()
        {
            _overview.RefreshSessions(_sessions, _settings.Projects);
            // 侧栏视图开着：最近会话的状态图标跟着会话状态一起刷新（与 Tab 页同源）
            if (_sidebarView && ActiveExplorer() is { } explorer)
            {
                explorer.RefreshRecent();
                if (explorer.TickPulse(_tabPulsePhase) && !_tabPulse.Enabled) _tabPulse.Start();
            }
            // 表格视图开着且在前台（或已拖出成独立窗口）就一起刷：它列的是全局会话，状态与模型随时变
            if (_grid != null && GridShowing)
            {
                _grid.RefreshRows();
                // 表格里还有运行中行（它们的标签页可能在平铺页里，页签不刷图标）却没节拍在跑：这里兜底拉起
                if (_grid.HasRunningRow() && !_tabPulse.Enabled) _tabPulse.Start();
            }
            // 关系图同理：页在前台才重画（后台只更新计数标签，画布留到切回前台再重建）；
            // 签名没变时控件自己会跳过，且按 1 秒节流（F-d978e8c2）
            if (_graph != null) _graph.RefreshGraph();
            UpdateTrayState();
        }

        /// <summary>托盘标题跟当前激活的会话走（没有激活会话时回到 OpenLoop），状态点仍看该会话的空闲/运行中/失败。</summary>
        private void UpdateTrayState()
        {
            if (_tray == null || IsDisposed) return;
            // 独立窗口的会话不在标签栏里：焦点在它上面时也算激活会话
            object active = _floatingWindows.FirstOrDefault(kv => kv.Value.ContainsFocus).Key
                ?? (_tabs.SelectedTab as AntdUI.TabPage)?.Tag;
            Session session = active as Session;
            if (BotMode && session == null && _sessions.Count > 0) active = session = _sessions[0];
            string title = active switch
            {
                Session s => s.Title,
                LoopView l => l.Title,
                _ => null
            };
            bool failed = session?.Failed ?? false;
            string state = session?.State == SessionState.Running ? "running" : "idle";
            _tray.UpdateState(state, failed, title);
        }

        /// <summary>表格视图是否正在显示：在标签栏前台，或已拖出成独立窗口（两种情况都要跑定时刷新）。</summary>
        private bool GridShowing => _grid != null && _gridPage != null
            && (_floatingWindows.ContainsKey(_grid) || _tabs.SelectedTab == _gridPage);

        /// <summary>关系图是否正在显示（同一口径：标签栏前台或独立窗口）。</summary>
        private bool GraphShowing => _graph != null && _graphPage != null
            && (_floatingWindows.ContainsKey(_graph) || _tabs.SelectedTab == _graphPage);

        /// <summary>
        /// Bot 模式启动：建一个**新** Bot 会话并浮出成单窗口。
        /// 不继承上次的会话（每次启动都是新的一次运行，§5.1），旧会话留在工作区的 .openloop/chats 里。
        /// </summary>
        private async Task OpenBotSessionAsync()
        {
            try
            {
                // 工作区固定为启动路径；不写进全局 Projects（Bot 的工作区不是用户项目）
                string workspace = Paths.Normalize(BotWorkspace);
                var session = CreateSession(workspace, title: BotName, botMode: true);
                // Bot 自愈观察点（§5.2）：会话视图收到快照就喂给看门狗
                if (session.View != null) session.View.SessionObserved = SessionObserved;
                await Worker.CreateAsync(session.Id, workspace, _settings.Model ?? "", _settings.ReasoningEffort ?? "",
                    default, "bot");
                ShowSession(session);
                FloatTabWindow(session.Page);
                // 单窗口：会话窗已浮出，主窗体退到后台（仍承载消息循环/托盘）；托盘「显示」直接唤回会话窗
                if (_floatingWindows.TryGetValue(session, out var botForm) && !botForm.IsDisposed)
                    botForm.Text = "OpenBot · " + BotName;
                Hide();
                Text = "OpenBot · " + BotName;
                AppLog.Info($"Bot 会话已建立：{session.Id}");
            }
            catch (Exception ex)
            {
                AppLog.Error("建立 Bot 会话失败", ex);
                AppNotify.Show(this, "OpenBot", "建立会话失败：" + ex.Message, error: true);
            }
        }

        private void OnFormShown(object sender, EventArgs e)
        {
            PuppetHost.Start(this);
            StartWebShell();
            if (PuppetHost.Endpoint != null)
                Text = $"OpenLoop · Puppet {PuppetHost.Endpoint}";
        }

        private void StartWebShell()
        {
            try
            {
                _webShell = new WebShellHost(new WebShellOptions
                {
                    Mode = BotMode ? WebShellMode.Bot : WebShellMode.Formal,
                    BotWorkspace = BotMode ? BotWorkspace : "",
                    BotName = BotMode ? BotName : ""
                });
                if (!_webShell.Start())
                {
                    _webShell.Dispose();
                    _webShell = null;
                    AppNotify.Show(this, Localization.T("WebPage"), Localization.T("WebStartFailed"), error: true);
                    return;
                }
                ShellRegistry.Heartbeat(PuppetHost.Endpoint, BotMode ? "bot" : "shell",
                    BotMode ? BotWorkspace : "", BotMode ? BotName : "OpenLoop", _webShell.Endpoint);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Web 宿主启动异常：" + ex.Message);
                _webShell = null;
            }
        }

        private string WebShellUrl()
            => _webShell == null ? "" : "http://" + _webShell.Endpoint + "/?key=" + Uri.EscapeDataString(_webShell.Key);

        private void OpenWebShell()
        {
            string url = WebShellUrl();
            if (url.Length == 0) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { AppNotify.Show(this, Localization.T("MenuOpenWeb"), ex.Message, error: true); }
        }

        private void CopyWebShellUrl()
        {
            string url = WebShellUrl();
            if (url.Length == 0) return;
            try
            {
                Clipboard.SetText(url);
                AppNotify.info(this, Localization.T("MenuCopyWebUrl"), Localization.T("WebUrlCopied"), AntdUI.TAlignFrom.TR, null, 2);
            }
            catch (Exception ex) { AppNotify.Show(this, Localization.T("MenuCopyWebUrl"), ex.Message, error: true); }
        }

        /// <summary>
        /// 异常退出前的兜底落盘：A 只保 Worker 的历史，Loop 的正文全靠壳自己。
        /// 未处理的界面异常还在 UI 线程上，轮次仍可读，立刻各写一次（不等中途快照的节流）。
        /// </summary>
        internal void EmergencySave()
        {
            foreach (var loop in _loops.Values)
            {
                try
                {
                    loop.View.FlushNow();
                }
                catch (Exception ex)
                {
                    AppLog.Warn("异常退出前保存 Loop 会话失败：" + ex.Message);
                }
            }
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            // 顶栏 X / Alt+F4 / 任务栏关闭 = 缩到托盘，不是退出（docs/DESIGN-BOT-MODE.md §2.7）：
            // 长期后台跑的壳/ Bot 被随手关掉就断了；真正退出走主菜单或托盘右键「退出」。
            // 迭代与主题切换走 Application.Exit()（ApplicationExitCall），不在此拦，免得自动重启被卡住。
            if (e.CloseReason == CloseReason.UserClosing && !_exitRequested)
            {
                e.Cancel = true;
                Hide();
                _tray?.HintHidden();
                return;
            }
            // 菜单/托盘「退出」仍要二次确认（用户拍板：退出必须显式且可撤）
            if (_exitRequested && e.CloseReason == CloseReason.UserClosing && MessageBox.Show(this,
                    Localization.T("ConfirmExit"), Localization.T("ConfirmExitTitle"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _exitRequested = false;
                e.Cancel = true;
                return;
            }
            ExitTrace.Write("退出：窗体关闭（" + e.CloseReason + "）");
            _closing = true;
            // 收摊里要同步保存会话历史，万一界面卡在写盘上也要有退出上限（F-54e50989）
            ForceExitIfStuck("");
            // 独立窗口里的视图先搬回标签页（别随 Form 一起 Dispose），再由下面的 Shutdown 统一收场
            foreach (var owner in _floatingWindows.Keys.ToList()) DockFloatingBack(owner);
            _workerSync.Stop();
            _workerSync.Dispose();
            _tabPulse.Stop();
            _tabPulse.Dispose();
            _viewIdle.Stop();
            _viewIdle.Dispose();
            _saveTabsDelay.Dispose();
            UiHeartbeat.Stop();
            SaveWindowBounds();
            _saveTabsDelay.Stop();
            FlushOpenTabs();
            foreach (var session in _sessions)
            {
                session.View?.FlushSideWork();
                session.View?.Shutdown();
            }
            foreach (var loop in _loops.Values) loop.View.Shutdown();
            foreach (var puppet in _puppets.Values) puppet.View.Shutdown();
            _workerClient?.Dispose();
            _loopClient?.Dispose();
            try { _webShell?.Stop(); } catch { }
            _webShell = null;
            PuppetHost.Stop();
            // 托盘最后收：Dispose 前先隐藏，否则图标残留在通知区（点不动也删不掉）
            _tray?.Dispose();
            _tray = null;
            ExitTrace.Write("退出：收摊完成");
        }

        /// <summary>托盘「显示主窗口」/ 双击：从隐藏态恢复并激活。</summary>
        internal void ShowFromTray()
        {
            if (IsDisposed) return;
            if (BotMode)
            {
                // 单窗口：主窗体退到后台，托盘「显示」只把浮出的 Bot 会话窗唤回
                var session = _sessions.FirstOrDefault();
                if (session != null && _floatingWindows.TryGetValue(session, out var floatForm)
                    && !floatForm.IsDisposed)
                {
                    WindowFocus.ShowOrActivate(floatForm);
                    return;
                }
            }
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            // 显示瞬间已由 UiStyle.CloakOnShow 的 DWM cloak 遮住（首帧同步重绘后揭开）；这里再强制同步整窗重绘一次，
            // 保证恢复时露出的就是完整帧（不用窗口级合成，所以不会让 ChatFlow 文字闪）。
            Invalidate(true);
            Update();
        }

        /// <summary>托盘「退出」与主菜单「退出」都走这里：标记后关闭窗体（关窗流程负责收摊）。</summary>
        private void RequestExit()
        {
            if (IsDisposed) return;
            ExitTrace.Write("退出：收到退出请求");
            _exitRequested = true;
            ShowFromTray();
            Close();
        }

        /// <summary>托盘「重扫技能」（Bot 形态）：让 A 重新扫一遍 .openloop/skills。</summary>
        private void RescanSkills()
        {
            string workspace = BotMode ? BotWorkspace : _settings.Workspace;
            if (string.IsNullOrWhiteSpace(workspace)) return;
            _ = Task.Run(() =>
            {
                try
                {
                    var payload = global::OpenLoop.Service.Loop.LocalActivation.Sync(workspace);
                    AppLog.Info($"重扫技能：激活 {payload?.Skills?.Count ?? 0} 个 · {workspace}");
                }
                catch (Exception ex)
                {
                    AppLog.Warn("重扫技能失败：" + ex.Message);
                }
            });
        }

        private void OpenCurrentWorkspaceFolder()
        {
            string workspace = BotMode ? BotWorkspace : (_sessions.FirstOrDefault()?.Workspace ?? _settings.Workspace);
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(workspace) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Warn("打开工作区目录失败：" + ex.Message); }
        }

        private void OpenLogsFolder()
        {
            string logs = Path.Combine(global::OpenLoop.Service.Runtime.AppPaths.DataRoot, "logs");
            try
            {
                Directory.CreateDirectory(logs);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(logs) { UseShellExecute = true });
            }
            catch (Exception ex) { AppLog.Warn("打开日志目录失败：" + ex.Message); }
        }

        private async Task RefreshCatalogAsync()
        {
            try
            {
                var models = await OpenRouterCatalog.FetchModelsAsync(AppSettings.ResolveKey(_settings));
                if (models.Count == 0) return;
                ModelCatalog.Set(models);
                AppLog.Info($"模型目录已刷新：{models.Count} 个可用");
            }
            catch (Exception ex)
            {
                AppLog.Warn("模型目录刷新失败：" + ex.Message);
            }
        }

        private Session CreateSession(string workspace, string sessionId = null, string title = null,
            DateTime? startedAt = null, DateTime? lastActiveAt = null, int steps = 0, bool titleManual = false,
            bool cold = false, bool isSideWork = false, bool botMode = false)
        {
            workspace = Paths.Normalize(workspace);
            // Bot 会话的工作区不是用户项目：注册进全局 Projects / Workspace 会把正式壳的默认工作区
            // 改到 Bot 目录上（§5.5 只写工作区 settings.json）。复用已有写法这一步照做，免得同一目录两种写法。
            string existingProject = _settings.Projects.FirstOrDefault(p => Paths.Same(p, workspace));
            if (botMode)
            {
                workspace = existingProject ?? workspace;
            }
            else if (existingProject != null)
            {
                workspace = existingProject;
            }
            else if (workspace.Length > 0)
            {
                var read = SettingsMan.Read(SettingsScope.Global);
                if (read.Ok)
                {
                    var projects = new List<string>(read.Value.Values.Projects ?? []);
                    if (!projects.Contains(workspace, StringComparer.OrdinalIgnoreCase)) projects.Add(workspace);
                    var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch()
                        .ReplaceCollection("Projects", projects, read.Value.Revision)
                        .SetScalar("Workspace", workspace));
                    if (!result.Ok) AppLog.Warn("保存项目列表失败：" + result.Error);
                }
                else AppLog.Warn("保存项目列表失败：" + read.Error);
            }
            else
            {
                workspace = "";
            }

            var session = new Session
            {
                Workspace = workspace,
                Id = string.IsNullOrWhiteSpace(sessionId) ? AgentIdentity.IdFor("A", Guid.NewGuid().ToString("N")[..8]) : sessionId,
                StartedAt = startedAt ?? DateTime.Now,
                LastActiveAt = lastActiveAt ?? startedAt ?? DateTime.Now,
                Steps = steps,
                ManualTitle = titleManual,
                ColdHistory = cold,
                IsSideWork = isSideWork,
                Mode = botMode
                    ? global::OpenLoop.Service.Sessions.SessionModes.Bot
                    : global::OpenLoop.Service.Sessions.SessionModes.Worker
            };
            session.CustomTitle = title;
            if (!string.IsNullOrWhiteSpace(sessionId))
                session.Purpose = SessionLineage.Get(sessionId)?.Purpose ?? "";
            // 旁路会话：标题由 Title getter 统一拼「旁路 ·」前缀，这里存原始内容（去掉已带的前缀，避免恢复时重复拼）
            if (isSideWork && !string.IsNullOrWhiteSpace(title))
            {
                string prefix = Localization.T("旁路");
                session.CustomTitle = title.StartsWith(prefix, StringComparison.Ordinal)
                    ? title[prefix.Length..].TrimStart(' ', '·', '\u00b7')
                    : title;
            }
            session.Page = new AntdUI.TabPage
            {
                Text = session.Title,
                IconSvg = UiIcons.Dot(UiStyle.Muted),
                ReadOnly = false,
                Tag = session,
                Dock = DockStyle.Fill
            };
            _sessions.Add(session);
            return session;
        }

        /// <summary>
        /// 会话视图按需创建：启动恢复的会话先只登记元数据，点开时才读历史、建控件。
        /// </summary>
        private SessionView EnsureView(Session session)
        {
            if (session == null) return null;
            if (session.View != null) return session.View;

            var view = new SessionView { Dock = DockStyle.Fill };
            session.View = view;
            // 没选中的会话页先暂停渲染：初始化读历史的那次全量构建也不要白做
            view.SetActive(session.Page == _tabs.SelectedTab);
            view.Initialize(session, () => _settings);
            view.Sessions = () => _sessions;
            view.MentionPeers = () => OnUi(() => _loops.Values
                .Select(e => e.View)
                .Where(v => v != null)
                .ToList());
            view.StateChanged += OnSessionStateChanged;
            view.ComplaintRequested += OnComplaint;
            view.ImprovePageRequested += (s, region) => OpenImproveSession("聊天页", s.Title,
                "Worker 会话", $"{nameof(SessionView)} → {s.Title}（{s.Workspace}）", region);
            view.ForkRequested += ForkSession;
            view.NewSessionRequested += NewSessionFrom;
            view.LoopSessionRequested += NewLoopFromWorker;
            view.TransferToLoop = turns => TransferToLoop(session.Workspace, turns,
                view.Model, view.Effort, session.Id);
            view.TitleChanged += OnSessionTitleChanged;
            view.SideWorkEvicted += OnSideWorkEvicted;
            view.HarnessAssistRequested += page => OpenHarnessAssistant(session.Workspace, page, worker: true);
            // 平铺方块放不下左右侧栏：要展开侧栏时先摘出平铺视图（延后一轮，别在方块输入框的按键事件里拆方块）
            view.NeedsFullView += () => PromoteFromTiledLater(session);
            // 会话通知上的「打开会话」：页签关掉了就重新挂上再选中
            view.ActivatePage = () =>
            {
                if (!_sessions.Contains(session)) return false;   // 会话已删：别再挂回一个孤儿页
                ShowSession(session);
                return true;
            };
            session.Page?.Controls.Add(view);
            view.TargetPane.ExpandedChanged += SyncSidebarExplorer;
            RememberViewSeen(session);
            // 大会话的 transcript 延迟回读别留给 UI 线程：后台把登记的轮次一次性预热，
            // 之后 BuildHistory/Save 走 UI 线程时就不会再逐轮解析整份文件（AppHang 的主因之一）
            if (session.Book.Turns.Count > 0)
                _ = Task.Run(() => ChatStore.WarmTranscripts(session.Book.Turns));
            return view;
        }

        private void OnSurveyStoreChanged(string workspace, string sessionId)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == sessionId);
            if (session?.Page == null) return;
            void Apply()
            {
                int pending = SurveyStore.Load(workspace, sessionId).Count(r => r.State == "pending");
                session.SurveyPending = pending;
                UpdateTabText(session);
            }
            if (InvokeRequired) BeginInvoke(new Action(Apply)); else Apply();
        }

        private void OnSurveyAnswered(string workspace, string sessionId, string surveyId, string summary)
        {
            var record = SurveyStore.Load(workspace, sessionId).FirstOrDefault(r => r.Id == surveyId);
            _loopView?.NoteSurveyAnswer(workspace, record?.Title ?? surveyId, summary);
            OnSurveyStoreChanged(workspace, sessionId);
        }

        /// <summary>重启后把上次的会话摆回会话页：会话文件按 工作目录+id 分桶，靠索引才找得回来。</summary>
        /// <summary>壳进程启动时刻：会话列表据此区分「本次启动前活跃」的历史会话（灰图标）与本次活跃过的。</summary>
        internal static readonly DateTime ProcessStart = System.Diagnostics.Process.GetCurrentProcess().StartTime;

        private void RestoreSessions()
        {
            try
            {
                foreach (var saved in ChatStore.SavedSessions())
                {
                    if (_sessions.Any(s => s.Id == saved.Id)) continue;
                    if (!Directory.Exists(saved.Workspace)) continue;
                    // 本次启动前活跃的历史会话：灰图标；打开时折叠区/代码块一律默认收起（ColdHistory）
                    // 标题以「旁路」开头的（旁路跑完落成的会话页）：恢复成带旁路标记的会话页（列表/标签图标可辨）
                    bool sideWork = IsSideWorkTitle(saved.Title);
                    CreateSession(saved.Workspace, saved.Id, saved.Title, saved.StartedAt, saved.LastActiveAt,
                        saved.Steps, saved.TitleManual, cold: saved.LastActiveAt < ProcessStart, isSideWork: sideWork);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("恢复会话失败", ex);
            }
        }

        /// <summary>
        /// 上次开着哪些标签页：重启后按顺序摆回，并选回原来那一页。
        /// 页面照常按需建（历史在 EnsureView 里读），不逐页去对 A，交给 3 秒同步。
        /// </summary>
        private void RestoreTabs()
        {
            // 固定记录先修剪：会话/项目删掉之后残留的键不该留到下一次启动（没有要恢复的页签也要修）
            PrunePinnedKeys();
            if (_settings.OpenTabs.Count == 0) return;
            _restoringTabs = true;
            try
            {
                var loops = LoopIndex.List();
                AntdUI.TabPage active = null;
                foreach (var key in _settings.OpenTabs)
                {
                    AntdUI.TabPage page = null;
                    if (key.StartsWith("w|", StringComparison.Ordinal))
                    {
                        var session = _sessions.FirstOrDefault(s => s.Id == key[2..]);
                        if (session == null) continue;
                        EnsureView(session);
                        if (session.Page.Parent == null) _tabs.Pages.Add(session.Page);
                        UpdateTabIcon(session.Page);
                        page = session.Page;
                    }
                    else if (key.StartsWith("l|", StringComparison.Ordinal))
                    {
                        var parts = key[2..].Split('|', 2);
                        if (parts.Length != 2) continue;
                        // 小账本里没有这条 Loop 会话（删掉了）就不再复活一个空页
                        if (!loops.Any(l => Paths.Same(l.Workspace, parts[0]) && l.SessionId == parts[1])) continue;
                        if (EnsureLoop(parts[0], select: false, sessionId: parts[1]) != null
                            && _loops.TryGetValue(LoopKey(parts[0], parts[1]), out var entry))
                            page = entry.Page;
                    }
                    if (page != null && string.Equals(key, _settings.ActiveTab, StringComparison.OrdinalIgnoreCase))
                        active = page;
                }

                if (active != null)
                {
                    _tabs.SelectTab(active);
                    if (active.Tag is Session selected)
                    {
                        _lastSession = selected;
                        _overview.FocusProject(selected.Workspace);
                    }
                    if (active.Tag is LoopView loop) _overview.FocusProject(loop.Workspace);
                }
                RefreshOverview();
            }
            catch (Exception ex)
            {
                AppLog.Warn("恢复标签页失败：" + ex.Message);
            }
            finally
            {
                _restoringTabs = false;
            }
        }

        /// <summary>把标签栏记进设置（只存 Worker / Loop 页），下次启动按原顺序摆回来。</summary>
        private void SaveOpenTabs()
        {
            if (_restoringTabs) return;
            // Bot 形态：只有一个浮出会话窗、没有标签栏可恢复；写进去会让正式壳下次启动去恢复 Bot 会话（§5.5）
            if (BotMode) return;
            var tabs = new List<string>();
            foreach (var page in _tabs.Pages)
            {
                switch (page.Tag)
                {
                    case Session session: tabs.Add(SavedKey(session)); break;
                    // 空会话页（0 轮）不落盘：Puppet 探针误建的空页不该在重启后再冒出来
                    case LoopView loop when !string.IsNullOrWhiteSpace(loop.Workspace)
                        && (loop.Book.Turns.Count > 0 || loop.ReleasedBookTurns > 0):
                        tabs.Add("l|" + loop.Workspace + "|" + loop.SessionId); break;
                    // 平铺视图页不落盘：里面的会话按普通标签页记，重启后各自摆回来
                    case TiledView tiled:
                        tabs.AddRange(tiled.Items.Select(i => SavedKey(i.Owner)).Where(k => k.Length > 0));
                        break;
                }
            }

            string active = _tabs.SelectedTab switch
            {
                var page when page?.Tag is Session session => SavedKey(session),
                var page when page?.Tag is LoopView loop && !string.IsNullOrWhiteSpace(loop.Workspace)
                    && (loop.Book.Turns.Count > 0 || loop.ReleasedBookTurns > 0)
                    => "l|" + loop.Workspace + "|" + loop.SessionId,
                _ => ""
            };
            if (active.Length == 0 && _tabs.SelectedTab?.Tag is TiledView activeTiled && activeTiled.Items.Count > 0)
                active = SavedKey(activeTiled.Items[0].Owner);

            if (active == _settings.ActiveTab && tabs.SequenceEqual(_settings.OpenTabs)) return;
            _settings.OpenTabs = tabs;
            _settings.ActiveTab = active;
            // 切页是高频动作：内存状态立即更新（保证后续读取正确），磁盘写合并到 300ms 后一次。
            // 关闭流程会用 FlushOpenTabs 保证最后一批落盘。
            _tabsDirty = true;
            _saveTabsDelay.Stop();
            _saveTabsDelay.Start();
        }

        private void FlushOpenTabs()
        {
            _saveTabsDelay.Stop();
            if (!_tabsDirty) return;
            _tabsDirty = false;
            var result = WriteSettings(new SettingsPatch()
                .ReplaceCollection("OpenTabs", new List<string>(_settings.OpenTabs ?? []))
                .SetScalar("ActiveTab", _settings.ActiveTab ?? ""));
            if (!result.Ok) AppLog.Warn("保存标签页失败：" + result.Error);
        }

        private static string SavedKey(object owner) => owner switch
        {
            Session session => "w|" + session.Id,
            // Book 被降级（BookReleased）的 Loop 页也在 Tab 上：按轮数计数判断，别当成空会话丢掉恢复记录
            LoopView loop when !string.IsNullOrWhiteSpace(loop.Workspace)
                && (loop.Book.Turns.Count > 0 || loop.ReleasedBookTurns > 0)
                => "l|" + loop.Workspace + "|" + loop.SessionId,
            _ => ""
        };

        /// <summary>
        /// 旧索引没有「最后一轮步数」：后台把缺步数的会话各读一次对话文件补上，补完刷新列表。
        /// 只对缺步数的条目做一次，之后冷启动不再读对话文件。
        /// </summary>
        private async Task BackfillStepsAsync()
        {
            try
            {
                var worker = await Task.Run(ChatStore.BackfillSteps);
                // 旧登记没迁移的 Loop 会话（loop-xxx → I-xxx 那次换版）先补进 loops.json，否则它们两个索引都没有、
                // 界面上整批消失（F-a5a7ee95）；只补登记 loops.json，不动对话正文
                int migrated = await Task.Run(LoopIndex.MigrateOrphans);
                if (migrated > 0) AppLog.Info("补登记 Loop 会话：" + migrated);
                // 孤儿清理只删对话文件、不删登记时，loops.json 会堆「工作区目录与文件都不在」的幽灵条目，
                // [Loop] 列表全是打不开的空壳（F-b974e732）：启动顺手清一遍
                int ghosts = await Task.Run(LoopIndex.PruneGhosts);
                if (ghosts > 0) AppLog.Info("清理幽灵 Loop 登记：" + ghosts);
                // chats/index.json 里同类的幽灵登记（对话文件早已不在、登记还留着）也一并清掉：
                // 列表侧 SavedSessions 只是过滤不显示，索引体积与逐条 stat 的成本一直涨（F-b974e732）
                int indexGhosts = await Task.Run(ChatStore.PruneIndex);
                if (indexGhosts > 0) AppLog.Info("清理幽灵会话索引登记：" + indexGhosts);
                int loops = await Task.Run(LoopIndex.BackfillSteps);
                if (_closing || (worker.Count == 0 && loops == 0 && migrated == 0 && indexGhosts == 0)) return;
                foreach (var session in _sessions)
                    if (session.Steps == 0 && worker.TryGetValue(session.Id, out int steps))
                        session.Steps = steps;
                RefreshOverview();
            }
            catch (Exception ex)
            {
                AppLog.Warn("补会话步数失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 壳只认识自己建的会话；直接走 A 的 API / 网页 / 别的 agent 建的会话靠这里补进列表。
        /// 打开着的页面顺带同步进度；没打开的只更新状态，不碰控件。
        /// </summary>
        private async Task SyncWorkerSessionsAsync()
        {
            if (_syncingRemote || _closing || WindowState == FormWindowState.Minimized) return;
            _syncingRemote = true;
            try
            {
                bool created = false;
                bool stepsChanged = false;
                string newestWorkspace = null;
                // 索引是一整份 JSON + 每条 File.Exists：磁盘读放后台，别让每 3 秒一次的同步卡住界面
                var saved = await Task.Run(ChatStore.SavedSessions);
                if (_closing) return;
                foreach (var item in saved)
                {
                    if (global::OpenLoop.Service.Storage.ChatHistory.IsTempWorkspace(item.Workspace)) continue;
                    if (_sessions.Any(s => s.Id == item.Id) || !Directory.Exists(item.Workspace)) continue;
                    CreateSession(item.Workspace, item.Id, item.Title, item.StartedAt, item.LastActiveAt, item.Steps,
                        item.TitleManual, isSideWork: IsSideWorkTitle(item.Title));
                    created = true;
                }

                var client = Worker;
                if (!await client.PingAsync()) return;
                var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var collab = new Dictionary<string, List<Session>>(StringComparer.OrdinalIgnoreCase);
                foreach (var brief in await client.ListAsync(summary: true))
                {
                    if (brief?.Id == null) continue;
                    known.Add(brief.Id);
                    var session = _sessions.FirstOrDefault(s => s.Id == brief.Id);
                    if (session == null)
                    {
                        if (!Directory.Exists(brief.Workspace)) continue;
                        if (global::OpenLoop.Service.Storage.ChatHistory.IsTempWorkspace(brief.Workspace)) continue;
                        session = CreateSession(brief.Workspace, brief.Id, steps: brief.Steps);
                        created = true;
                        newestWorkspace ??= brief.Workspace;
                    }
                    else if (brief.Steps > 0 && session.Steps != brief.Steps)
                    {
                        // 别的壳 / 网页 / agent 跑过的会话：列表步数别停在旧值
                        session.Steps = brief.Steps;
                        stepsChanged = true;
                    }

                    // 运行中的会话由自己的 250ms 循环驱动快照；这里再 GetAsync 一次是重复拉取（会话多时叠加卡顿）。
                    // 只在视图没有在跟随（外部/网页/别的 agent 发起的轮次）时才补一次跟随。
                    if (session.Page?.Parent != null
                        && (brief.State == WorkerSessionHost.Running || session.State == SessionState.Running)
                        && session.View?.Busy != true)
                        session.View?.SyncFromWorker(await client.GetAsync(brief.Id) ?? brief);

                    var state = StateOf(brief.State);
                    int waiting = brief.Waiting;
                    int collabWaiting = brief.CollabWaiting;
                    bool sleeping = brief.Sleeping;
                    if (session.State != state || session.Waiting != waiting || session.CollabWaiting != collabWaiting
                        || session.Sleeping != sleeping)
                    {
                        session.State = state;
                        session.Waiting = waiting;
                        session.CollabWaiting = collabWaiting;
                        session.Sleeping = sleeping;
                        session.SilentSeconds = brief.SilentSeconds;
                        // 平铺视图的警示色外框：A 侧判成接口报错/额度耗尽才算，用户停止不算
                        session.Failed = state == SessionState.Interrupted && brief.Outcome == "error";
                        OnSessionStateChanged(session);
                    }
                    ApplyBackground(session, brief.BackgroundTasks);

                    // A 侧起的协作会话（Parent = 发起方）：壳里也摆进一个平铺页；
                    // 只收正在跑的成员：已结束的旧一批协作不混进新协作视图（_collabParent 在 A 侧不清除）
                    if (!string.IsNullOrWhiteSpace(brief.Parent)
                        && string.Equals(brief.State, WorkerSessionHost.Running, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!collab.TryGetValue(brief.Parent, out var members))
                            collab[brief.Parent] = members = [];
                        members.Add(session);
                    }
                }

                //A 重启或忘了这个会话：本地别一直挂着「运行中」
                foreach (var stale in _sessions.Where(s => s.State == SessionState.Running
                                                           && s.View?.Busy != true
                                                           && !known.Contains(s.Id)))
                {
                    stale.State = SessionState.Idle;
                    stale.Waiting = 0;
                    stale.CollabWaiting = 0;
                    stale.Background = [];
                    stale.BackgroundSig = "";
                    stale.View?.SetBackgroundTasks([]);
                    OnSessionStateChanged(stale);
                }

                if (created || stepsChanged) RefreshOverview();
                // 同一批协作会话只摆一次：Parent 会一直在，别每 3 秒重建一次页面；新一批协作再摆
                foreach (var (parent, members) in collab)
                {
                    if (!MarkCollabSeenOnce(members.Select(m => m.Id))) continue;
                    var initiator = _sessions.FirstOrDefault(s => s.Id == parent);
                    if (initiator != null) OpenCollabView(initiator, members);
                }
                //新会话可能在别的项目下；列表是按项目过滤的，不跳过去就等于「看不见」
                if (newestWorkspace != null) _overview.FocusProject(newestWorkspace);
            }
            catch (Exception ex)
            {
                AppLog.Warn("同步 A 的会话失败：" + ex.Message);
            }
            finally
            {
                // I 侧同步不依赖 Worker 侧同步成功：Worker 侧解析/网络异常不能把协作页一起吞掉
                try { await SyncLoopSessionsAsync(); }
                finally { _syncingRemote = false; }
            }
        }

        /// <summary>
        /// I 上的 Loop 会话同步：壳里打开着的 Loop 页发现 I 侧有外部来源的轮次（协作提示、
        /// 网页、别的 agent 发起的），把视图接回去跟着跑到底（≙ Worker 侧的 SyncFromWorker 分支）。
        /// </summary>
        private async Task SyncLoopSessionsAsync()
        {
            try
            {
                // 复用一个客户端：每 3 秒 new 一个会反复丢弃连接池、每次都重读 bus key
                var client = LoopClient;
                var loopCollab = new Dictionary<string, List<LoopView>>(StringComparer.OrdinalIgnoreCase);
                // I 内存里的会话清单：账本丢了（别的进程覆盖）时靠它补登记，否则 I 一退出就整批消失（F-2fc11012）
                var live = new List<(string Workspace, string Id)>();
                foreach (var brief in await client.SessionListAsync(summary: true))
                {
                    if (brief?.Id == null) continue;
                    live.Add((brief.Workspace, brief.Id));
                    var view = LoopOf(brief.Id);
                    // I 侧起的协作会话：壳里没有视图时补建一个，否则它既不进会话列表也没有平铺页可摆。
                    // 只补「上一次同步之后才变得该露脸」的成员：
                    //   · running：源会话一按 CollabStart，I 的快照里 members 就是 running；
                    //   · 已停手但壳从没见过、账本里有登记（上一帧还是 running、这一帧就停的一批，刚起完就崩/秒停）；
                    // 用户主动关掉的由 _loopClosedByUser 挡；见过又停手的不再补（Parent 永远在，补了关掉的标签 3 秒后又回来）。
                    // 补建的页必须真的挂进 _tabs：select:false 的 EnsureLoop 只把页塞进 _loops，
                    // 标签栏看不到；而列表/关系图按「标签栏上开着」筛（IsOpenOnTabStrip）→ 整批隐身。
                    if (view == null && !string.IsNullOrWhiteSpace(brief.Parent)
                        && !_loopClosedByUser.Contains(LoopKey(brief.Workspace, brief.Id)))
                    {
                        bool running = string.Equals(brief.State, "running", StringComparison.OrdinalIgnoreCase);
                        bool everSeen = _collabSeen.Contains(brief.Id);
                        bool indexed = !running && !everSeen && LoopIndex.List().Any(l => l.SessionId == brief.Id
                            && Paths.Same(l.Workspace, brief.Workspace));
                        if (running || indexed)
                        {
                            view = EnsureLoop(brief.Workspace, select: false, sessionId: brief.Id);
                            // 挂进标签栏但不抢焦点（不打断用户正在看的页）；
                            // 交给 loopCollab 的成员随即被 OpenCollabView 收成全屏协作平铺页，不会多占页签
                            if (view != null && _loops.TryGetValue(LoopKey(view.Workspace, view.SessionId), out var createdEntry)
                                && !_tabs.Pages.Contains(createdEntry.Page))
                            {
                                _tabs.Pages.Add(createdEntry.Page);
                                // 静默挂页不触发选中事件：关系图开在后台时这里顺手刷计数（F-d978e8c2）
                                _graph?.RefreshGraph();
                            }
                        }
                    }
                    if (view == null || view.IsDisposed) continue;
                    // 空闲但还有后台命令在跑：标签页换成「等待回调」图标、标题带「· 后台 N」；
                    // 明细同时推给侧栏「后台」页（运行中也显示，不只在空闲时）
                    bool sleepingChanged = view.Sleeping != brief.Sleeping;
                    view.Sleeping = brief.Sleeping;
                    if (sleepingChanged) RefreshOverview();
                    ApplyBackground(view, brief);
                    // I 侧已不跑而本地还挂着「运行中」（跟随外部轮次断线后的残留）：复位，别让标签页
                    // 一直呼吸、列表一直显示运行中（≙ Worker 侧的 stale 复位）
                    if (!string.Equals(brief.State, "running", StringComparison.OrdinalIgnoreCase))
                        view.ResetStaleRunning();
                    if (_loops.TryGetValue(LoopKey(view.Workspace, view.SessionId), out var entry))
                    {
                        UpdateLoopTabText(entry);
                        UpdateTabIcon(entry.Page);
                    }
                    // I 侧起的协作会话（Parent = 发起方）：与 Worker 侧同一套，摆进一个平铺页；
                    // 只收正在跑的成员：已结束的旧一批协作不混进新协作视图
                    if (!string.IsNullOrWhiteSpace(brief.Parent)
                        && string.Equals(brief.State, "running", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!loopCollab.TryGetValue(brief.Parent, out var members))
                            loopCollab[brief.Parent] = members = [];
                        members.Add(view);
                    }
                    // 不能写 LoopSessionHost.Running：MainForm.OpenLoop 方法名把 Loop 命名空间遮住了
                    if (!string.Equals(brief.State, "running", StringComparison.OrdinalIgnoreCase)) continue;
                    // 只同步打开着且空闲的页：页自己在跑（远端或本地发起）就不用接
                    if (view.Busy) continue;
                    var snapshot = await client.SessionGetAsync(brief.Id);
                    if (snapshot != null) view.SyncFromI(snapshot);
                }

                // I 的会话还在内存里、账本里却没有：补登记（壳只读不补的话，I 一退出这些会话就从列表消失）
                if (LoopIndex.Register(live) > 0) RefreshOverview();

                // 同一批协作会话只摆一次（Parent 会一直在，别每 3 秒重建页面）；新一批协作再摆
                foreach (var (parent, members) in loopCollab)
                {
                    if (!MarkCollabSeenOnce(members.Select(m => m.SessionId))) continue;
                    // 主控会话没开着也要建出视图：平铺页固定把它排第一，标题取它的。
                    // 建出的页先挂进标签栏（select:false，不抢焦点）：OpenCollabView 收进平铺页时摘走，
                    // 方块不足（只有一个）时留在普通标签页，用户点得到。
                    var initiator = LoopOf(parent)
                        ?? EnsureLoop(members[0].Workspace, select: false, sessionId: parent);
                    if (initiator != null)
                    {
                        if (_loops.TryGetValue(LoopKey(initiator.Workspace, initiator.SessionId), out var initEntry)
                            && !_tabs.Pages.Contains(initEntry.Page))
                            _tabs.Pages.Add(initEntry.Page);
                        OpenCollabView(initiator, members);
                        _graph?.RefreshGraph();
                    }
                }
            }
            catch (Exception ex)
            {
                // I 没起/没开协作都很正常，静默；异常也别打断 Worker 侧同步
                if (_loops.Count > 0) AppLog.Warn("同步 I 的 Loop 会话失败：" + ex.Message);
            }
        }

        /// <summary>壳里已建好的 Loop 会话视图（按 I 侧会话 id 找）。</summary>
        private LoopView LoopOf(string sessionId) => _loops.Values
            .FirstOrDefault(e => e.View != null && !e.View.IsDisposed
                                 && string.Equals(e.View.SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
            .View;

        /// <summary>打开一条会话时先对一次 A：它可能在别处又跑过几轮，界面还是旧的。</summary>
        private async Task SyncSessionAsync(Session session)
        {
            if (session == null) return;
            try
            {
                var snapshot = await Worker.GetAsync(session.Id);
                if (snapshot == null) return;
                session.View?.SyncFromWorker(snapshot);
                var state = StateOf(snapshot.State);
                if (session.State != state || session.Waiting != snapshot.Waiting
                    || session.CollabWaiting != snapshot.CollabWaiting
                    || session.Sleeping != snapshot.Sleeping)
                {
                    session.State = state;
                    session.Waiting = snapshot.Waiting;
                    session.CollabWaiting = snapshot.CollabWaiting;
                    session.Sleeping = snapshot.Sleeping;
                    session.SilentSeconds = snapshot.SilentSeconds;
                    OnSessionStateChanged(session);
                }
                ApplyBackground(session, snapshot.BackgroundTasks);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取会话状态失败：" + ex.Message);
            }
        }

        /// <summary>删除一条会话时也让 A 忘掉它，否则同步定时器 3 秒后又把行拾回来。</summary>
        private async Task ForgetOnWorkerAsync(string id)
        {
            try
            {
                await Worker.DeleteAsync(id);
            }
            catch (Exception ex)
            {
                AppLog.Warn("通知 A 删除会话失败：" + ex.Message);
            }
        }

        private static SessionState StateOf(string workerState) => workerState switch
        {
            WorkerSessionHost.Running => SessionState.Running,
            WorkerSessionHost.Done => SessionState.Done,
            WorkerSessionHost.Interrupted => SessionState.Interrupted,
            _ => SessionState.Idle
        };

        private void ShowSession(Session session)
        {
            if (session == null) return;
            if (_floatingWindows.TryGetValue(session, out var floatForm))
            {
                WindowFocus.ShowOrActivate(floatForm, this);
                _lastSession = session;
                return;
            }
            if (session.Page != null) DetachFromTiled(session);
            _lastSession = session;
            EnsureView(session);
            if (session.Page.Parent == null) _tabs.Pages.Add(session.Page);
            UpdateTabIcon(session.Page);
            _tabs.SelectTab(session.Page);
            _overview.FocusProject(session.Workspace);
            RefreshOverview();
            _ = SyncSessionAsync(session);
        }

        /// <summary>/fork：把所选轮（含）之前的上下文复制进新会话；带首条消息就顺手发出去，空则只开一个空会话。</summary>
        private void ForkSession(Session source, string request, ChatTurn upTo)
        {
            if (source == null) return;
            var session = CreateSession(source.Workspace);
            //克隆可见历史：新会话既是「带着上下文」起步，后续追问也仍带上下文
            session.Book.ReplaceAll(ForkTurns(source.Book.Turns, upTo).Select(CloneTurn), null);
            // 分叉沿用源会话的模型与强度：写进历史，重开这个会话也还是它
            ChatStore.Save(session.Workspace, session.Book.Turns, session.Id,
                source.View?.Model, source.View?.Effort);
            LinkSession(session.Id, "worker", session.Workspace,
                source.Id, "worker", source.Workspace, SessionLineage.Fork);
            session.Purpose = SessionLineage.Fork;
            if (session.Page != null) UpdateTabIcon(session.Page);
            ShowSession(session);
            if (string.IsNullOrWhiteSpace(request)) return;
            session.View.ComposerText = request;
            session.View.SendMode("task");
        }

        /// <summary>Loop 的 /fork：复制所选轮（含）之前的上下文开一个新 Loop 会话；带首条消息就顺手发出去，空则只开一个空会话。</summary>
        private void ForkLoop(LoopView source, string request, ChatTurn upTo)
        {
            if (source == null) return;
            // Loop 会话的工作区永远是 OpenLoop 自身工作区（LoopScope.SessionWorkspace）：
            // 分叉只继承来源 Loop 会话的上下文与参数，不把它的（或它来源会话的）工作区当成新会话的工作区
            string workspace = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(workspace)) return;

            string id = AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]);
            // 分叉沿用源 Loop 会话的模型与强度
            ChatStore.Save(workspace, ForkTurns(source.Turns, upTo).Select(CloneTurn).ToList(), id, source.Model, source.Effort);
            // Loop 会话只登记在 loops.json：写 chats/index.json 会让它被当成 Worker 会话恢复出来、出现在项目列表并用 Worker 启动
            LoopIndex.Rename(workspace, id, Localization.T("分叉 ") + DateTime.Now.ToString("HH:mm"), seed: true);
            var forked = EnsureLoop(workspace, select: true, sessionId: id, model: source.Model, effort: source.Effort,
                sourceWorkspace: source.Workspace);
            if (forked == null) return;
            LinkSession(forked.SessionId, "loop", forked.Workspace,
                source.SessionId, "loop", source.Workspace, SessionLineage.Fork);
            if (!string.IsNullOrWhiteSpace(request)) forked.Send(request);
        }

        /// <summary>分叉取到所选轮（含）为止；所选轮已被删掉就取全部已收尾的轮次（正在跑的那一轮复制不过去）。</summary>
        private static List<ChatTurn> ForkTurns(IReadOnlyList<ChatTurn> turns, ChatTurn upTo)
        {
            if (upTo != null)
                for (int i = 0; i < turns.Count; i++)
                    if (ReferenceEquals(turns[i], upTo)) return turns.Take(i + 1).Where(t => !t.Streaming).ToList();
            return turns.Where(t => !t.Streaming).ToList();
        }

        /// <summary>/new：开一个空会话，沿用来源会话的模型与强度；带请求就顺手发出去。与来源会话无衍生关系（不进 lineage）。</summary>
        private void NewSessionFrom(Session source, string request)
        {
            if (source == null) return;
            var session = CreateSession(source.Workspace);
            var view = EnsureView(session);
            view.SetModel(source.View?.Model);
            view.SetEffort(source.View?.Effort);
            ShowSession(session);
            if (string.IsNullOrWhiteSpace(request)) return;
            session.View.ComposerText = request;
            session.View.SendMode("task");
        }

        /// <summary>
        /// Worker 会话里的 /new host：直接开一个新的 Loop 会话（工作区 = OpenLoop 自身工作区，与 /report host 同义），
        /// 沿用来源会话的模型与强度；带首条消息就顺手发出去。新会话是独立的，不登记衍生关系。
        /// </summary>
        private void NewLoopFromWorker(Session source, string request)
        {
            if (source == null) return;
            string target = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(target)) return;
            var (model, effort) = source.View != null
                ? (source.View.Model, source.View.Effort)
                : ChatHistory.LastModel(source.Workspace, source.Id);
            var view = EnsureLoop(target, select: true, sessionId: "", model: model, effort: effort);
            if (view == null) return;
            if (string.IsNullOrWhiteSpace(request)) return;
            view.Send(request);
        }

        /// <summary>Loop 的 /new：开一个空 Loop 会话，沿用当前模型与强度；带请求就顺手发出去（notice=true 时按宿主提示发）。新会话独立，不登记衍生关系。</summary>
        private void NewLoopSession(LoopView source, string request, bool notice = false)
        {
            if (source == null) return;
            // 新 Loop 会话的工作区仍是 OpenLoop 自身工作区（与源会话属于哪个工作区无关）
            string target = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(target)) return;
            var view = EnsureLoop(target, select: true, sessionId: "");
            if (view == null) return;
            view.SetModel(source.Model);
            view.SetEffort(source.Effort);
            if (string.IsNullOrWhiteSpace(request)) return;
            if (notice) view.Post(request, "host");
            else view.Send(request);
        }

        /// <summary>记忆账本：起一个同工作区的 Loop 会话（评测用；OpenLoop 自身工作区的源码 findings 处理也走这里）。返回会话 id。</summary>
        internal string OpenLedgerSession(string workspace, string title, string model, string effort, string prompt,
            string purpose = null, string target = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(prompt)) return "";
            var view = EnsureLoop(workspace, select: true, sessionId: "", title: title,
                model: model, effort: effort, seedTitle: true);
            if (view == null) return "";
            if (!string.IsNullOrWhiteSpace(purpose))
                LinkSession(view.SessionId, "loop", view.Workspace, "", "", view.Workspace, purpose, target);
            view?.Post(prompt, "host");
            return view.SessionId;
        }

        /// <summary>
        /// 在本工作区起一个 Worker 会话干工作区内部的事（记忆账本的分诊/源码处理、Harness 配置辅助）：
        /// 这些操作都属于该工作区项目，与 OpenLoop 自身无关；OpenLoop 自身工作区走 OpenLedgerSession（Loop）。
        /// 返回会话 id。
        /// </summary>
        internal string OpenWorkerSession(string workspace, string title, string model, string effort, string prompt)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(prompt)) return "";
            // 标题只是「处理源码 findings 09:46」这类占位（带时:分）：不标手动，
            // 否则自动总结永远不会把它换成真正的主题
            var session = CreateSession(workspace, title: title);
            if (session == null) return "";
            ShowSession(session);
            var view = session.View;
            if (view == null) return "";
            if (!string.IsNullOrWhiteSpace(model)) view.SetModel(model);
            if (!string.IsNullOrWhiteSpace(effort)) view.SetEffort(effort);
            // 提示词是宿主拼的（用户只是触发）：按宿主消息落进会话，不冒充用户输入
            view.PostNotice(prompt);
            return session.Id;
        }

        /// <summary>
        /// Loop 页「转给 worker」：先把选中的对话落成新会话的历史，
        /// Worker 首次 Create 时会读这份历史当初始上下文；再开这个会话让用户接着追问。
        /// </summary>
        private bool TransferToWorker(string workspace, IReadOnlyList<ChatTurn> turns,
            string model = null, string effort = null, string sourceId = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || turns == null || turns.Count == 0) return false;
            workspace = Paths.Normalize(workspace);
            string id = Guid.NewGuid().ToString("N")[..8];
            string title = Localization.T("转交 ") + DateTime.Now.ToString("HH:mm");
            var cloned = turns.Select(CloneTurn).ToList();
            // 沿用来源 Loop 会话的模型与强度：Worker 打开时按这份记录恢复
            ChatStore.Save(workspace, cloned, id, model, effort);
            ChatStore.Touch(workspace, id, title);
            var session = CreateSession(workspace, id, title);
            LinkSession(session.Id, "worker", session.Workspace,
                sourceId, "loop", workspace, SessionLineage.Transfer);
            ShowSession(session);
            return true;
        }

        /// <summary>
        /// Worker 页「转给 Loop」：把选中的对话落成新 Loop 会话的历史，
        /// Loop 页打开时会读这份历史当初始上下文。
        /// </summary>
        private bool TransferToLoop(string workspace, IReadOnlyList<ChatTurn> turns,
            string model = null, string effort = null, string sourceId = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || turns == null || turns.Count == 0) return false;
            // 转交只把对话正文带过去：新 Loop 会话的工作区仍是 OpenLoop 自身工作区，
            // 来源 Worker 会话的工作区降为只读来源（写进衍生关系，不写进新会话的 workspace）
            string source = Paths.Normalize(workspace);
            string target = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(target)) return false;
            string id = AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]);
            string title = Localization.T("转交 ") + DateTime.Now.ToString("HH:mm");
            // 沿用来源 Worker 会话的模型与强度：Loop 打开时按这份记录恢复
            ChatStore.Save(target, turns.Select(CloneTurn).ToList(), id, model, effort);
            // Loop 会话只登记在 loops.json：写 chats/index.json 会让它被当成 Worker 会话恢复出来
            LoopIndex.Rename(target, id, title, seed: true);
            var view = EnsureLoop(target, true, id, model: model, effort: effort, sourceWorkspace: source);
            if (view == null) return false;
            LinkSession(view.SessionId, "loop", view.Workspace,
                sourceId, "worker", source, SessionLineage.Transfer);
            return true;
        }

        private static ChatTurn CloneTurn(ChatTurn t)
        {
            var clone = new ChatTurn
            {
                User = new ChatMessage("user", t.UserText),
                Assistant = new ChatMessage("assistant", t.AssistantText),
                ReasoningText = t.ReasoningText,
                ToolTraceText = t.ToolTraceText,
                ToolCallLines = t.ToolCallLines,
                ToolDetails = t.ToolDetails?.ToList() ?? [],
                TimelineText = t.TimelineText,
                ImageRows = t.ImageRows?.Select(r => new ChatImageRow
                {
                    Paths = r.Paths?.ToList() ?? [], Rows = r.Rows, Cols = r.Cols, Caption = r.Caption
                }).ToList() ?? [],
                ToolStepCount = t.ToolStepCount,
                ModelSteps = t.ModelSteps,
                ToolTotalMs = t.ToolTotalMs,
                ThinkingExpanded = t.ThinkingExpanded
            };
            clone.Phases.AddRange(t.Phases);
            return clone;
        }

        /// <summary>界面上删除会话：先确认再执行。Worker 会话与 [Loop] 会话都走这里。</summary>
        private void OnDeleteRequested(IReadOnlyList<Session> sessions)
        {
            if (sessions == null || sessions.Count == 0) return;
            if (MessageBox.Show(this,
                    string.Format(Localization.T("删除 {0} 个会话？对话记录会一并删除，不能恢复。"), sessions.Count),
                    Localization.T("删除会话"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            int loops = 0;
            foreach (var row in sessions.Where(IsLoopRow).ToList())
            {
                DeleteLoopSession(row.Workspace, row.Id[LoopRowPrefix.Length..]);
                loops++;
            }
            DeleteSessions(sessions.Where(s => !IsLoopRow(s)).Select(s => s.Id));
            if (loops > 0) RefreshOverview();
        }

        private const string LoopRowPrefix = "loop:";

        private static bool IsLoopRow(Session session)
            => session.Id.StartsWith(LoopRowPrefix, StringComparison.Ordinal);

        /// <summary>删掉一个 Loop 会话：先关标签（关标签会落盘），再删对话文件与索引。</summary>
        private void DeleteLoopSession(string workspace, string sessionId)
        {
            string key = LoopKey(workspace, sessionId);
            if (_loops.TryGetValue(key, out var entry))
            {
                DetachFromTiled(entry.View);
                // releaseView: false —— 下面要自己 Shutdown（会把旁路结果落成会话），
                // 不能让 CloseTab 先把视图与 _loops 条目放掉
                if (_tabs.Pages.Contains(entry.Page)) CloseTab(entry.Page, releaseView: false);
                entry.View.Shutdown();
                _loops.Remove(key);
                if (_loopPage == entry.Page) { _loopPage = null; _loopView = null; }
            }
            ForgetLoopPinned(workspace, sessionId);
            ChatStore.Delete(workspace, sessionId);
            LoopIndex.Remove(workspace, sessionId);
        }

        /// <summary>界面上移除项目：项目下的会话（含磁盘对话）一并删除，否则下次启动会把项目带回来。</summary>
        private void OnRemoveProjectRequested(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;

            int count = _sessions.Count(s => Paths.Same(s.Workspace, workspace));
            string name = Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(name)) name = workspace;

            string prompt = count == 0
                ? string.Format(Localization.T("移除项目“{0}”？"), name)
                : string.Format(Localization.T("移除项目“{0}”？") + "\n" + Localization.T("该项目下 {1} 个会话及其对话记录会一并删除，不能恢复。"), name, count);
            if (MessageBox.Show(this, prompt, Localization.T("移除项目"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            RemoveProject(workspace);
        }

        /// <summary>项目行右键「记忆账本」：打开该工作区的记忆账本窗口（每工作区单例、非模态）。
        /// public 是为了让 Puppet A 面能调它——账本核验条目（V-4fa347a0）把它当可自动执行的验证步骤。
        /// 返回 void 属范式外，[PuppetAction] 把它收录进 B 面清单，否则用户 Agent 的 describe 里看不到。</summary>
        [PuppetAction(Desc = "打开某个工作区的「记忆账本」窗口（每工作区单例、非模态）；workspace 是工作区绝对路径")]
        public void OpenLedgerForWorkspace(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            {
                AppNotify.error(this, Localization.T("记忆账本"),
                    Localization.T("WorkspaceMissing") + workspace, AntdUI.TAlignFrom.TR, null, 6);
                return;
            }

            LedgerForm.Open(this, workspace, () => _settings, () => _settings.Model, () => _settings.ReasoningEffort,
                (title, text, error) => AppNotify.Show(this, title, text, error));
        }

        /// <summary>移除项目：连同该项目下的会话、Loop 会话与对话记录一起删掉（否则重启时会被带回来）。</summary>
        [PuppetAction(Risk = "High", Desc = "移除项目：该项目下的会话、Loop 会话与对话记录一并删除，不可恢复")]
        public int RemoveProject(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return 0;

            foreach (var loop in LoopIndex.List().Where(l => Paths.Same(l.Workspace, workspace)).ToList())
                DeleteLoopSession(workspace, loop.SessionId);

            int removed = DeleteSessions(
                _sessions.Where(s => Paths.Same(s.Workspace, workspace)).Select(s => s.Id));
            var read = SettingsMan.Read(SettingsScope.Global);
            if (!read.Ok)
            {
                AppLog.Warn("保存项目列表失败：" + read.Error);
            }
            else
            {
                var projects = new List<string>(read.Value.Values.Projects ?? []);
                projects.RemoveAll(p => Paths.Same(p, workspace));
                var patch = new SettingsPatch().ReplaceCollection("Projects", projects, read.Value.Revision);
                if (Paths.Same(read.Value.Values.Workspace, workspace)) patch.SetScalar("Workspace", "");
                var result = SettingsMan.Update(SettingsScope.Global, patch);
                if (!result.Ok) AppLog.Warn("保存项目列表失败：" + result.Error);
            }
            RefreshOverview();
            if (_newPage?.Tag is NewSessionView view) view.SetProjects(ProjectChoices());
            return removed;
        }

        private IEnumerable<string> ProjectChoices()
            => _settings.Projects
                .Concat(_sessions.Select(s => s.Workspace))
                .Where(w => !string.IsNullOrWhiteSpace(w));

        /// <summary>删除会话（含磁盘上的对话与索引），A 面与界面共用同一个入口。</summary>
        [PuppetAction(Risk = "High", Desc = "删除会话：会话页、磁盘对话记录与索引一并删除，不可恢复")]
        public int DeleteSessions(IEnumerable<string> sessionIds)
        {
            var ids = new HashSet<string>(sessionIds ?? [], StringComparer.Ordinal);
            var targets = _sessions.Where(s => ids.Contains(s.Id)).ToList();
            foreach (var session in targets)
            {
                DetachFromTiled(session);
                session.View?.Shutdown();
                if (session.Page != null) CloseTab(session.Page);
                ForgetPinned(session);   // 没开页（只在平铺里）时 CloseTab 走不到，这里兜住
                ChatStore.Delete(session.Workspace, session.Id);
                _ = ForgetOnWorkerAsync(session.Id);
                _sessions.Remove(session);
                if (_lastSession == session) _lastSession = null;
            }
            if (targets.Count > 0) RefreshOverview();
            return targets.Count;
        }

        /// <summary>这条会话属于某个协作（发起方，或在协作会话的衍生链上）时返回发起方 id，否则 null。</summary>
        private static string CollabRootId(object owner)
        {
            string id = owner switch
            {
                Session session => session.Id,
                LoopView loop => loop.SessionId,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(id)) return null;
            string root = null;
            string cur = id;
            // 沿 lineage 向上走：最上面那条 collab 边的源会话就是发起方
            for (int i = 0; i < 64 && !string.IsNullOrWhiteSpace(cur); i++)
            {
                var link = SessionLineage.Get(cur);
                if (link == null) break;
                if (string.Equals(link.Purpose, SessionLineage.Collab, StringComparison.OrdinalIgnoreCase))
                    root = link.SourceId;
                cur = link.SourceId;
            }
            // 发起方自己没有 collab 入边：协作还在跑（CollabWaiting>0）时也算
            if (root == null && CollabWaitingOf(owner) > 0) root = id;
            return root;
        }

        private static int CollabWaitingOf(object owner) => owner switch
        {
            Session session => session.CollabWaiting,
            LoopView loop => loop.CollabWaiting,
            _ => 0
        };

        /// <summary>
        /// 右键「协作视图」：从发起方出发按 lineage 收集协作会话（多层都收），
        /// 重新铺成一个协作视图；只纳入正在跑的会话，已停手的协作会话不铺（避免拉进一堆历史页面）。
        /// 有旧协作视图先收掉（OpenCollabView 内处理）。
        /// </summary>
        private void OpenCollabFromLineage(string rootId)
        {
            if (string.IsNullOrWhiteSpace(rootId)) return;
            object root = (object)_sessions.FirstOrDefault(
                              s => string.Equals(s.Id, rootId, StringComparison.OrdinalIgnoreCase))
                          ?? LoopOf(rootId);
            if (root == null)
            {
                var edge = SessionLineage.All()
                    .LastOrDefault(l => string.Equals(l.SourceId, rootId, StringComparison.OrdinalIgnoreCase));
                if (string.Equals(edge?.SourceRole, "loop", StringComparison.OrdinalIgnoreCase))
                    root = EnsureLoop(edge.SourceWorkspace, select: false, sessionId: rootId);
            }
            if (root == null) return;
            // 成员由 OpenCollabView 按 lineage 递归展开（只沿协作边）
            OpenCollabView(root, [], activeOnly: true);
        }

        private static string IdOf(object owner) => owner switch
        {
            Session session => session.Id,
            LoopView loop => loop.SessionId,
            LoopRef loop => loop.SessionId,
            _ => null
        };

        /// <summary>按 lineage 把给定会话的协作衍生会话（多层）展开成同一个列表；非协作（旁路 / complain 等）不纳入，未知的保留原样。
        /// activeOnly 只过滤沿 lineage 展开的衍生会话；作为种子的会话（主控/直接成员）无条件保留，
        /// 否则主控没在跑时会被滤掉，既进不了协作视图也无法置顶。</summary>
        private List<object> ExpandLineage(IEnumerable<object> owners, bool activeOnly = false)
        {
            var result = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seeds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<object>();
            foreach (var owner in owners)
            {
                queue.Enqueue(owner);
                string seedId = IdOf(owner);
                if (seedId != null) seeds.Add(seedId);
            }
            while (queue.Count > 0)
            {
                var owner = queue.Dequeue();
                string id = IdOf(owner);
                if (id == null)
                {
                    if (!activeOnly || IsActiveOwner(owner)) result.Add(owner);
                    continue;
                }
                if (!seen.Add(id)) continue;
                if (!activeOnly || seeds.Contains(id) || IsActiveOwner(owner)) result.Add(owner);
                foreach (var link in SessionLineage.Derived(id))
                {
                    if (!string.Equals(link.Purpose, SessionLineage.Collab, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(link.Id) || seen.Contains(link.Id)) continue;
                    var child = ResolveSession(link);
                    if (child != null) queue.Enqueue(child);
                }
            }
            return result;
        }

        /// <summary>按 lineage 记录把一条衍生会话解析成壳里的会话视图（Worker 取已载入的，Loop 必要时建页）。</summary>
        private object ResolveSession(SessionLink link)
        {
            if (string.Equals(link.Role, "loop", StringComparison.OrdinalIgnoreCase))
                return LoopOf(link.Id) ?? EnsureLoop(link.Workspace, select: false, sessionId: link.Id);
            return _sessions.FirstOrDefault(s => string.Equals(s.Id, link.Id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 「会话总览视图」：Worker + Loop 一张表，行严格对齐标签栏——普通标签页、平铺/协作视图里的方块、
        /// 已拖出成独立窗口的那一份都算「开着」；标签页关掉对应行立刻消失（判据 <see cref="IsOpenOnTabStrip"/>）。
        /// 没开过标签页的会话不列（要它出现在表里就先给它标签页）。单例复用。
        /// 与「会话」页（按工作区分组、只列当前项目）无关，独立成页。
        /// </summary>
        public OperationResult OpenSessionGrid()
        {
            if (_gridPage == null || _grid == null)
            {
                _grid = new SessionGrid { Dock = DockStyle.Fill };
                _grid.Sessions = () => _sessions;
                _grid.Loops = () => LoopIndex.List();
                _grid.Settings = () => _settings;
                _grid.LiveLoop = (workspace, sessionId) =>
                    _loops.TryGetValue(LoopKey(workspace, sessionId), out var live) ? live.View : null;
                _grid.IsOpen = IsOpenOnTabStrip;
                _grid.IsPinned = IsPinnedSession;
                _grid.Relation = RelationText;
                _grid.OpenRequested += ShowSession;
                _grid.LoopRequested += (workspace, sessionId) => EnsureLoop(workspace, true, sessionId);
                _grid.HitRequested += (owner, hit) => JumpToHit(owner, hit);
                _grid.CloseRequested += CloseGridView;
                _grid.PinRequested += PinGridRow;
                _gridPage = new AntdUI.TabPage
                {
                    Text = Localization.T("表格视图"),
                    IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Accent),
                    ReadOnly = false,
                    Tag = _grid,
                    Dock = DockStyle.Fill
                };
                _gridPage.Controls.Add(_grid);
                _tabs.Pages.Add(_gridPage);
                _grid.Initialize();
            }
            else
            {
                _grid.RefreshRows();
            }
            // 表格视图已拖出成独立窗口：把那个窗口拉到前面（页不在标签栏里，SelectTab 无从选起）
            if (_floatingWindows.TryGetValue(_grid, out var gridForm) && !gridForm.IsDisposed)
            {
                WindowFocus.ShowOrActivate(gridForm, this);
                return OperationResult.Success("表格视图已在独立窗口");
            }
            _tabs.SelectTab(_gridPage);
            return OperationResult.Success("已打开表格视图");
        }

        /// <summary>
        /// 表格视图批量「关闭」：普通标签页直接关；平铺方块摘掉；独立窗口先搬回标签页再关。
        /// 一律等价于关掉页面——会话与正在跑的任务继续。
        /// </summary>
        private void CloseGridView(object owner)
        {
            object target = owner switch
            {
                LoopRef loop => _loops.TryGetValue(LoopKey(loop.Workspace, loop.SessionId), out var entry) ? entry.View : null,
                _ => owner
            };
            if (target == null) return;

            foreach (var tiledPage in TiledPages())
            {
                var tiled = (TiledView)tiledPage.Tag;
                var item = tiled.Items.FirstOrDefault(i => ReferenceEquals(i.Owner, target));
                if (item == null) continue;
                tiled.Remove(item);
                return;
            }

            if (_floatingWindows.ContainsKey(target)) DockFloatingBack(target);

            AntdUI.TabPage page = target switch
            {
                Session session => session.Page,
                LoopView loopView => _loops.TryGetValue(LoopKey(loopView.Workspace, loopView.SessionId), out var live) ? live.Page : null,
                _ => null
            };
            if (page != null && _tabs.Pages.Contains(page)) CloseTab(page);
        }

        /// <summary>
        /// 表格行右键「置顶」：把会话收进平铺视图并固定到首位（与平铺方块右键「固定到首位」同一语义，
        /// 表格行随之 PinnedColor 高亮）。会话不在平铺视图里就先加入通用平铺页。
        /// </summary>
        private void PinGridRow(object owner)
        {
            object target = owner switch
            {
                LoopRef loop => _loops.TryGetValue(LoopKey(loop.Workspace, loop.SessionId), out var entry) ? entry.View : null,
                _ => owner
            };
            if (target is not (Session or LoopView)) return;

            // 已在平铺视图里：直接固定到首位即可（行高亮随平铺置顶状态同步）
            if (InAnyTiled(target))
            {
                foreach (var page in TiledPages()) ((TiledView)page.Tag).PinOwner(target);
                _grid?.RefreshRows();
                return;
            }

            // 不在平铺视图：会话必须挂标签栏才收得进平铺（表格行严格对齐标签栏，正常都有）
            var tp = TiledPageOf(target);
            if (tp == null || !_tabs.Pages.Contains(tp)) return;
            var host = TiledPages().FirstOrDefault(p => !((TiledView)p.Tag).IsCollab);
            if (host == null)
            {
                OpenTiledView();   // 没有通用平铺页：建一个（收编所有打开的会话）
                host = TiledPages().FirstOrDefault(p => !((TiledView)p.Tag).IsCollab);
            }
            if (host == null) return;
            if (!InAnyTiled(target)) MoveInto((TiledView)host.Tag, tp);
            foreach (var page in TiledPages()) ((TiledView)page.Tag).PinOwner(target);
            _tabs.SelectTab(host);
            SaveOpenTabs();
            _grid?.RefreshRows();
        }

        /// <summary>
        /// 「会话关系图」：把标签栏开着的会话按 lineage 画成有向图（源会话在左、衍生会话在右）。
        /// 与「表格视图」同一口径——关掉标签页又停手的会话不画；点节点打开对应会话。单例复用。
        /// </summary>
        public OperationResult OpenSessionGraph()
        {
            if (_graphPage == null || _graph == null)
            {
                _graph = new SessionGraphView { Dock = DockStyle.Fill };
                _graph.Source = BuildLineageGraph;
                _graph.MessageSource = BuildPrivateMessages;
                _graph.ShowPrivate = _settings.GraphShowPrivate;
                _graph.PrivateToggled += on =>
                {
                    var result = WriteSettings(new SettingsPatch().SetScalar("GraphShowPrivate", on));
                    if (!result.Ok) AppLog.Warn("保存关系视图设置失败：" + result.Error);
                };
                _graph.OpenRequested += (id, role) => OpenFromGraph(id, role);
                _graph.DmRequested += (host, agent, seq) => OpenFromGraphMessage(host, agent, seq);
                _graph.MenuCommand += (node, cmd) => RunGraphMenu(node, cmd);
                _graphPage = new AntdUI.TabPage
                {
                    Text = Localization.T("关系视图"),
                    IconSvg = UiIcons.Of(UiIcons.Collab, UiStyle.Accent),
                    ReadOnly = false,
                    Tag = _graph,
                    Dock = DockStyle.Fill
                };
                _graphPage.Controls.Add(_graph);
                _tabs.Pages.Add(_graphPage);
                // 先按当前会话把图与计数建出来：随后 SelectTab 若因已是选中页不发事件，也不会停在空计数（F-d978e8c2）
                _graph.RefreshGraph(force: true);
            }
            else
            {
                _graph.RefreshGraph(force: true);
            }
            // 关系图已拖出成独立窗口：把那个窗口拉到前面
            if (_floatingWindows.TryGetValue(_graph, out var graphForm) && !graphForm.IsDisposed)
            {
                WindowFocus.ShowOrActivate(graphForm, this);
                return OperationResult.Success("关系视图已在独立窗口");
            }
            _tabs.SelectTab(_graphPage);
            return OperationResult.Success("已打开关系视图");
        }

        /// <summary>
        /// 关系图的数据：节点 = 标签栏开着的会话（标签页 / 平铺方块 / 独立窗口），与表格视图同一口径；
        /// 边 = lineage 里两端都在节点集里的记录。截断与去重都在 <see cref="SessionLineageGraph"/>。
        /// </summary>
        private LineageGraph BuildLineageGraph()
        {
            var nodes = new List<LineageNode>();
            foreach (var session in _sessions)
            {
                if (session == null) continue;
                if (!IsOpenOnTabStrip(session)) continue;
                nodes.Add(new LineageNode
                {
                    Id = session.Id,
                    Role = "worker",
                    Workspace = session.Workspace ?? "",
                    Title = session.Title ?? "",
                    State = StateToken(session.DisplayState),
                    Model = session.View?.Model ?? "",
                    // 与表格/平铺同一口径：Book 已释放（只剩落盘步数）时用会话上的累计值，别显示 0
                    Steps = session.Book.Turns.Count > 0 ? TotalSteps(session.Book) : session.Steps,
                    ActiveAt = session.LastActiveAt.ToUniversalTime(),
                    Purpose = session.Purpose,
                    Kind = session.IsBot ? "bot" : "worker",
                    Waiting = session.Waiting,
                    CollabWaiting = session.CollabWaiting,
                    Sleeping = session.Sleeping,
                    Failed = session.Failed,
                    Pinned = false
                });
            }
            foreach (var loop in LoopIndex.List())
            {
                if (loop == null || string.IsNullOrWhiteSpace(loop.Workspace)) continue;
                var view = _loops.TryGetValue(LoopKey(loop.Workspace, loop.SessionId), out var live)
                    ? live.View
                    : null;
                if (!IsOpenOnTabStrip(view ?? (object)loop)) continue;
                nodes.Add(new LineageNode
                {
                    Id = loop.SessionId,
                    Role = "loop",
                    Workspace = loop.Workspace,
                    Title = loop.Title ?? view?.Title ?? "",
                    State = view != null ? StateToken(view.DisplayState) : "",
                    Model = view?.Model ?? "",
                    Steps = view?.TotalSteps ?? loop.Steps,
                    ActiveAt = loop.UpdatedAt.UtcDateTime,
                    Purpose = view?.Purpose
                        ?? global::OpenLoop.Service.Storage.SessionLineage.Get(loop.SessionId)?.Purpose ?? "",
                    Kind = "loop",
                    Waiting = view?.Waiting ?? 0,
                    CollabWaiting = view?.CollabWaiting ?? 0,
                    Sleeping = view?.Sleeping ?? false,
                    Failed = view?.Failed ?? false,
                    Pinned = false
                });
            }
            return SessionLineageGraph.Build(nodes, SessionLineage.All());
        }

        /// <summary>
        /// 关系图的私信：留言板上还没过保留期的 to 消息（与 [Puppet] 会话读的是同一块板，保留时长一致）。
        /// 在后台线程上取，节点归属留给 <see cref="SessionLineageGraph.FilterMessages"/> 判定。
        /// </summary>
        private static IReadOnlyList<LineageMessage> BuildPrivateMessages()
            => PuppetBoard.PrivateMessages()
                .Select(m => new LineageMessage
                {
                    From = m.AgentId ?? "", To = m.To ?? "", Text = m.Text ?? "",
                    At = m.At, Host = m.Host ?? "", Seq = m.Seq
                })
                .ToList();

        /// <summary>关系图节点上的状态词：小写机器词，画图时再转成界面文案与颜色。</summary>
        private static string StateToken(SessionState state) => state switch
        {
            SessionState.Running => "running",
            SessionState.Waiting => "waiting",
            SessionState.Done => "done",
            SessionState.Interrupted => "interrupted",
            _ => "idle"
        };

        /// <summary>全会话累计步数：各轮工具步数之和（回调轮不算，与详情页同一口径），不是最后一轮的步数。</summary>
        internal static int TotalSteps(ChatTurnBook book)
        {
            if (book == null) return 0;
            int steps = 0;
            foreach (var turn in book.Turns)
                if (turn.User != null) steps += turn.ToolStepCount;
            return steps;
        }

        /// <summary>关系图里点了节点：把那条会话的标签页摆到前台（没开过标签页的按工作区建出来）。</summary>
        private void OpenFromGraph(string id, string role)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            if (string.Equals(role, "loop", StringComparison.OrdinalIgnoreCase))
            {
                var edge = SessionLineage.Get(id);
                string workspace = edge?.Workspace;
                if (string.IsNullOrWhiteSpace(workspace)
                    && _loops.Values.Any(entry => string.Equals(entry.View.SessionId, id, StringComparison.OrdinalIgnoreCase)))
                    workspace = _loops.Values.First(entry =>
                        string.Equals(entry.View.SessionId, id, StringComparison.OrdinalIgnoreCase)).View.Workspace;
                EnsureLoop(workspace, select: true, sessionId: id);
                return;
            }
            var session = _sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (session != null) ShowSession(session);
        }

        /// <summary>关系图里点了私信虚线：打开发送方所在聊天室（工作区房间），并滚到这条消息。</summary>
        private void OpenFromGraphMessage(string host, string agent, long seq)
        {
            if (string.IsNullOrWhiteSpace(agent)) return;
            string ws = PuppetBoard.Sessions()
                .FirstOrDefault(s => string.Equals(s.Id, agent, StringComparison.OrdinalIgnoreCase))?.Workspace ?? "";
            string room = PuppetBoard.RoomKey(ws);
            if (room.Length == 0) return;
            EnsurePuppet(host, room).FocusMessage(seq);
        }

        /// <summary>关系图节点右键菜单命令：open 打开会话 / workspace 打开工作区 / close 关闭页面 / stop 停止当前轮。</summary>
        private void RunGraphMenu(LineageNode node, string cmd)
        {
            if (node == null) return;
            switch (cmd)
            {
                case "open":
                    OpenFromGraph(node.Id, node.Role);
                    break;
                case "workspace":
                    OpenGraphWorkspace(node.Workspace);
                    break;
                case "close":
                    CloseGraphPage(node);
                    break;
                case "stop":
                    StopGraphSession(node);
                    break;
            }
        }

        private void OpenGraphWorkspace(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(workspace) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Warn("打开工作区目录失败：" + ex.Message); }
        }

        private void CloseGraphPage(LineageNode node)
        {
            if (string.Equals(node.Role, "loop", StringComparison.OrdinalIgnoreCase))
            {
                var entry = _loops.Values.FirstOrDefault(l =>
                    string.Equals(l.View.SessionId, node.Id, StringComparison.OrdinalIgnoreCase));
                if (entry.View != null && entry.Page != null && _tabs.Pages.Contains(entry.Page)) CloseTab(entry.Page);
                return;
            }
            var session = _sessions.FirstOrDefault(s => string.Equals(s.Id, node.Id, StringComparison.OrdinalIgnoreCase));
            if (session?.Page != null && _tabs.Pages.Contains(session.Page)) CloseTab(session.Page);
        }

        private void StopGraphSession(LineageNode node)
        {
            if (string.Equals(node.Role, "loop", StringComparison.OrdinalIgnoreCase))
            {
                var entry = _loops.Values.FirstOrDefault(l =>
                    string.Equals(l.View.SessionId, node.Id, StringComparison.OrdinalIgnoreCase));
                if (entry.View != null) entry.View.Stop();
                return;
            }
            var session = _sessions.FirstOrDefault(s => string.Equals(s.Id, node.Id, StringComparison.OrdinalIgnoreCase));
            session?.View?.Stop();
        }

        /// <summary>
        /// 「平铺视图」：把还没进任何平铺视图的会话收进一个页面按 n×m 铺开，其它标签页关掉（会话不停）。
        /// 已在别的平铺视图（协作视图等）里的会话不再收，多个平铺页可以并存；已有通用平铺页就只把新会话补进去。
        /// </summary>
        private void OpenTiledView()
        {
            var alreadyTiled = TiledOwners();
            var items = new List<TiledItem>();
            foreach (var tabPage in _tabs.Pages)
            {
                switch (tabPage.Tag)
                {
                    case Session session:
                        if (alreadyTiled.Contains(session)) continue;   // 已在别的平铺视图里：不收
                        items.Add(new TiledItem
                        {
                            Owner = session, Page = tabPage, Book = session.Book,
                            Title = () => tabPage.Text, Icon = () => tabPage.IconSvg
                        });
                        break;
                    case LoopView loop:
                        if (alreadyTiled.Contains(loop)) continue;
                        items.Add(new TiledItem
                        {
                            Owner = loop, Page = tabPage, Book = loop.Book,
                            Title = () => tabPage.Text, Icon = () => tabPage.IconSvg
                        });
                        break;
                }
            }

            var tiledPages = TiledPages();
            var generic = tiledPages.FirstOrDefault(p => !((TiledView)p.Tag).IsCollab);
            if (items.Count == 0)
            {
                // 没有新会话可吸收：切到已有的平铺页（通用页优先）
                var target = generic ?? tiledPages.LastOrDefault();
                if (target != null) _tabs.SelectTab(target);
                return;
            }
            if (generic != null)
            {
                // 已有通用平铺页：把新会话补成方块，不再另建一页
                foreach (var item in items) MoveInto((TiledView)generic.Tag, item.Page);
                _tabs.SelectTab(generic);
                SaveOpenTabs();
                return;
            }
            // 没有通用页、又不够铺一页（只剩一个）：不建新页
            if (items.Count <= 1)
            {
                var target = tiledPages.LastOrDefault();
                if (target != null) _tabs.SelectTab(target);
                return;
            }

            // 平铺视图（本页收编所有打开的会话）：属于切换视图，先退出侧栏视图
            SetSidebarView(false);
            foreach (var other in _tabs.Pages.ToList())
                if (other.Tag is Session or LoopView or PuppetView or NewSessionView) CloseTab(other, releaseView: false);

            OpenTiledPage(Localization.T("平铺视图"), items);
        }

        /// <summary>
        /// 会话是否还挂在标签栏上（表格视图的行严格按它出）：
        /// 普通标签页、任何平铺/协作视图里的方块（含整页拖出成独立窗口的那种）、已拖出成独立窗口的那一份。
        /// 只看 <c>_tabs.Pages</c> 会漏掉后两类，反过来只看平铺会漏掉普通页签。
        /// </summary>
        private bool IsOpenOnTabStrip(object owner) => owner switch
        {
            Session session => session.Page != null && _tabs.Pages.Contains(session.Page)
                               || _floatingWindows.ContainsKey(session)
                               || InAnyTiled(session),
            LoopView loop => _loops.Values.Any(entry => ReferenceEquals(entry.View, loop)
                                                         && (_tabs.Pages.Contains(entry.Page)
                                                             || _floatingWindows.ContainsKey(loop)))
                             || InAnyTiled(loop),
            // Loop 只有小账本条目、本壳里还没开过页时没有标签页可挂：不列它
            _ => false
        };

        /// <summary>
        /// 会话是否在任意平铺/协作视图里：平铺页可能还在标签栏，也可能整页拖出成独立窗口
        /// （那时它已不在 <c>_tabs.Pages</c> 里，但方块仍摆着）。
        /// </summary>
        private bool InAnyTiled(object owner)
            => TiledOwners().Contains(owner)
               || _floatingWindows.Keys.OfType<TiledView>()
                   .Any(v => v.Items.Any(i => ReferenceEquals(i.Owner, owner)));

        /// <summary>已纳入任意平铺视图（含协作平铺页）的会话 owner 集合，供「是否已平铺」判断。</summary>
        private HashSet<object> TiledOwners()
        {
            var set = new HashSet<object>();
            foreach (var page in TiledPages())
                foreach (var item in ((TiledView)page.Tag).Items)
                    set.Add(item.Owner);
            return set;
        }

        /// <summary>会话（Worker / Loop）是否在任意平铺视图里置顶；表格视图据此同步置顶高亮。</summary>
        private bool IsPinnedSession(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            foreach (var page in TiledPages())
                foreach (var item in ((TiledView)page.Tag).Items)
                {
                    if (!item.Pinned) continue;
                    string key = item.Owner is LoopView ? "loop:" + IdOf(item.Owner) : IdOf(item.Owner);
                    if (string.Equals(key, id, StringComparison.OrdinalIgnoreCase)) return true;
                }
            return false;
        }

        /// <summary>
        /// lineage 关系文本缓存：表格每行都问一次关系，lineage.json 只读一次（1 秒内复用）。
        /// ByChild = 衍生会话 → 其关系边；Masters = 协作主控（被别人 collab 引用为源）。
        /// </summary>
        private (DateTime At, Dictionary<string, global::OpenLoop.Service.Storage.SessionLink> ByChild,
            HashSet<string> Masters) _relationCache;

        /// <summary>
        /// 刷新（1 秒内复用）；<see cref="TabKindPrefix"/> 也走它，页签 tooltip 与关系列同一份判据。
        /// </summary>
        private (DateTime At, Dictionary<string, global::OpenLoop.Service.Storage.SessionLink> ByChild,
            HashSet<string> Masters) RelationCache()
        {
            var now = DateTime.UtcNow;
            if (_relationCache.At == default || (now - _relationCache.At).TotalSeconds > 1)
            {
                var byChild = new Dictionary<string, global::OpenLoop.Service.Storage.SessionLink>(
                    StringComparer.OrdinalIgnoreCase);
                var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var edge in global::OpenLoop.Service.Storage.SessionLineage.All())
                {
                    if (string.IsNullOrWhiteSpace(edge.Id)) continue;
                    byChild[edge.Id] = edge;   // 与 SessionLineage.Get 一致：同一 id 取最后一条
                    if (string.Equals(edge.Purpose, global::OpenLoop.Service.Storage.SessionLineage.Collab,
                            StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(edge.SourceId))
                        masters.Add(edge.SourceId);
                }
                _relationCache = (now, byChild, masters);
            }
            return _relationCache;
        }

        private string RelationText(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "";
            var cache = RelationCache();
            // 协作主控优先：它是别的协作会话的发起方（本会话 id 就是主控 id）
            if (cache.Masters.Contains(id)) return Localization.T("协作主控") + id;
            if (!cache.ByChild.TryGetValue(id, out var link)) return "";
            string src = link.SourceId ?? "";
            if (string.Equals(link.Purpose, global::OpenLoop.Service.Storage.SessionLineage.Collab,
                    StringComparison.OrdinalIgnoreCase)) return Localization.T("协作参与") + src;
            if (string.Equals(link.Purpose, global::OpenLoop.Service.Storage.SessionLineage.Btw,
                    StringComparison.OrdinalIgnoreCase)) return Localization.T("旁路自") + src;
            if (string.Equals(link.Purpose, global::OpenLoop.Service.Storage.SessionLineage.Fork,
                    StringComparison.OrdinalIgnoreCase)) return Localization.T("分叉自") + src;
            if (string.Equals(link.Purpose, global::OpenLoop.Service.Storage.SessionLineage.Complain,
                    StringComparison.OrdinalIgnoreCase)) return Localization.T("发起自") + src;
            return "";
        }

        /// <summary>
        /// 页签 tooltip 的会话类型前缀（«前缀：id»）：普通会话返回 ""（只显示裸 id）。
        /// 判据与 <see cref="RelationText"/> 共用同一份 lineage 缓存与 Purpose 词表。
        /// </summary>
        private string TabKindPrefix(object owner, string id)
        {
            if (owner == null || string.IsNullOrWhiteSpace(id)) return "";
            if (owner is Session s && s.IsBot) return Localization.T("Bot") + ": ";
            if (owner is Session side && side.IsSideWork) return Localization.T("旁路") + ": ";
            // 主控 = collab 发起方：被别人 collab 引用为源，或正在等协作回调（CollabWaiting > 0）
            var cache = RelationCache();
            if (cache.Masters.Contains(id) || CollabWaitingOf(owner) > 0) return Localization.T("主控") + ": ";
            if (cache.ByChild.TryGetValue(id, out var link))
            {
                var p = link.Purpose ?? "";
                if (string.Equals(p, global::OpenLoop.Service.Storage.SessionLineage.Collab, StringComparison.OrdinalIgnoreCase))
                    return Localization.T("协作") + ": ";
                if (string.Equals(p, global::OpenLoop.Service.Storage.SessionLineage.Btw, StringComparison.OrdinalIgnoreCase))
                    return Localization.T("旁路") + ": ";
                if (string.Equals(p, global::OpenLoop.Service.Storage.SessionLineage.Fork, StringComparison.OrdinalIgnoreCase))
                    return Localization.T("分叉") + ": ";
                if (string.Equals(p, global::OpenLoop.Service.Storage.SessionLineage.Transfer, StringComparison.OrdinalIgnoreCase))
                    return Localization.T("转交") + ": ";
                if (string.Equals(p, global::OpenLoop.Service.Storage.SessionLineage.Complain, StringComparison.OrdinalIgnoreCase))
                    return Localization.T("发起自") + ": ";
                if (string.Equals(p, global::OpenLoop.Service.Storage.SessionLineage.TargetEdit, StringComparison.OrdinalIgnoreCase))
                    return Localization.T("目标编辑") + ": ";
            }
            // 其余：Loop 会话 / Worker 会话本身不算「类型前缀」，普通会话只显示裸 id
            return "";
        }

        /// <summary>标签栏里的平铺页（通用页与协作页都在 _tabs.Pages 里）。</summary>
        private List<AntdUI.TabPage> TiledPages() =>
            _tabs.Pages.Where(p => p.Tag is TiledView).ToList();

        /// <summary>持有某个会话的平铺视图（同一会话只应出现在一个平铺页里）。</summary>
        private TiledView TiledViewOf(object owner) =>
            TiledPages().Select(p => (TiledView)p.Tag)
                .FirstOrDefault(v => v.Items.Any(i => ReferenceEquals(i.Owner, owner)));

        /// <summary>把一个标签页从标签栏挪进平铺视图（会话页释放 WebView2，切回来时重建）。</summary>
        private void MoveInto(TiledView view, AntdUI.TabPage page)
        {
            if (view == null || page == null) return;
            if (_tabs.Pages.Contains(page)) _tabs.Pages.Remove(page);
            CloseBrowserOf(page.Tag);
            view.Add(page.Tag, page);
            UpdateTabIcon(page);
        }

        /// <summary>
        /// 「加入平铺视图」：只把这一页收进去，其它标签页一个都不动。
        /// 只往通用平铺页里加；没有通用页时菜单不出现。
        /// </summary>
        private void AddToTiled(AntdUI.TabPage page)
        {
            if (page?.Tag is not (Session or LoopView)) return;
            var target = TiledPages().FirstOrDefault(p => !((TiledView)p.Tag).IsCollab);
            if (target == null) return;
            if (InTiled(page.Tag))
            {
                _tabs.SelectTab(target);
                return;
            }
            MoveInto((TiledView)target.Tag, page);
            _tabs.SelectTab(target);
            SaveOpenTabs();
        }

        /// <summary>
        /// 协作启动：主控排第一，协作会话依次摆进同一个平铺页，页标题「协作：&lt;主控标题&gt;」。
        /// 只收这一组成员，其它标签页不动；同时只留一个平铺页，旧的先收掉（方块还原成标签页）。
        /// activeOnly：右键按 lineage 重建时用，已停手的会话不铺。
        /// </summary>
        internal void OpenCollabView(object initiator, IEnumerable<object> members, bool activeOnly = false)
        {
            if (initiator == null) return;
            // 旧的协作页先解散（方块还原成标签页）；通用平铺页不动，成员从所在页单独摘出
            foreach (var page in TiledPages())
                if (((TiledView)page.Tag).IsCollab) CloseTab(page);

            var seedMembers = (members ?? []).Where(m => m != null && !ReferenceEquals(m, initiator)).ToList();
            // 直接成员已由调用方限定为本批：只从成员向下展开多层协作子级，不从主控捞回历史批次；
            // 没有成员（右键按 lineage 重建）才从主控展开
            var owners = seedMembers.Count == 0
                ? ExpandLineage([initiator], activeOnly)
                : new List<object> { initiator }
                    .Concat(ExpandLineage(seedMembers, activeOnly).Where(o => !ReferenceEquals(o, initiator)))
                    .ToList();
            var items = new List<TiledItem>();
            foreach (var owner in owners)
            {
                // 成员可能已在通用平铺页里：先摘出来，别让两个平铺页共用同一个标签页
                DetachFromTiled(owner);
                var page = TiledPageOf(owner);
                if (page == null) continue;
                items.Add(new TiledItem
                {
                    Owner = owner,
                    Page = page,
                    Book = owner switch
                    {
                        Session session => session.Book,
                        LoopView loop => loop.Book,
                        _ => null
                    },
                    Title = () => page.Text,
                    Icon = () => page.IconSvg
                });
            }
            if (items.Count <= 1) return;   // 只有一个会话就没有可铺的：留在普通标签页

            // 主控固定到首位：协作视图里它永远排第一并带专属高亮（与普通平铺视图同一个「固定」语义）
            var pinnedItem = items.FirstOrDefault(i => ReferenceEquals(i.Owner, initiator));
            if (pinnedItem != null) pinnedItem.Pinned = true;
            // 收进平铺的会话不再占标签页（CloseTab 只摘页面，视图马上要在方块里显示，不能释放）
            foreach (var item in items)
                if (item.Page.Parent != null) CloseTab(item.Page, releaseView: false);
            OpenTiledPage(Localization.T("协作：") + items[0].Page.Text, items, collab: true);
            if (_sidebarView) ApplySidebarView();   // 协作页替代根页签；其它 lineage 成员照旧
        }

        /// <summary>取（必要时建）一个会话的标签页：平铺页与标签页共用同一个容器。</summary>
        private AntdUI.TabPage TiledPageOf(object owner)
        {
            switch (owner)
            {
                case Session session:
                    EnsureView(session);
                    return session.Page;
                case LoopView loop:
                    if (EnsureLoop(loop.Workspace, select: false, sessionId: loop.SessionId) == null) return null;
                    return _loops.TryGetValue(LoopKey(loop.Workspace, loop.SessionId), out var entry) ? entry.Page : null;
            }
            return null;
        }

        private void OpenTiledPage(string title, IReadOnlyList<TiledItem> items, bool collab = false)
        {
            var view = new TiledView { Dock = DockStyle.Fill };
            view.DetachRequested += OnTiledDetach;
            view.DetachHoverChanged += OnTiledDetachHover;
            // 方块拖动中的「抓起」卡片与普通页签同一颗（复用实例）
            view.GhostShow += ShowDragGhost;
            view.GhostHide += HideDragGhost;
            view.Dissolved += () => OnTiledDissolved(view);
            // 方块增删（X 关方块、拖出回标签页、拖入）：表格视图的行跟着标签栏走，立刻对齐一次
            // （只在它显示着时刷：没显示时切到前台由 SetActive 刷，别为一次「全部关闭」刷十几遍）
            view.ContentChanged += () => { if (GridShowing) _grid.RefreshRows(); };
            // 方块标题右键：按角色让会话重新起标题 / 把这一块摘回普通标签页
            view.RetitleRequested += item =>
            {
                switch (item.Owner)
                {
                    case Session session: session.View?.Retitle(); break;
                    case LoopView loop: loop.Retitle(); break;
                }
            };
            view.MoveOutRequested += item => PromoteFromTiled(item.Owner);
            // 平铺方块「改进此页」：让对应会话页按角色带上下文起改进 Loop 会话
            view.ImproveRequested += item =>
            {
                switch (item.Owner)
                {
                    case Session session:
                        OpenImproveSession("平铺页", session.Title, "Worker 会话",
                            $"{nameof(TiledView)} → {session.Title}（{session.Workspace}）", "");
                        break;
                    case LoopView loop:
                        OpenImproveSession("平铺页", loop.Title, "Loop 会话",
                            $"{nameof(TiledView)} → {loop.SessionId}（{loop.Workspace}）", "");
                        break;
                }
            };
            view.HostEnsureView = session => EnsureView(session);
            // 方块输入的命令要展开左右侧栏时：先把会话摘出平铺视图、挂回普通标签页并激活
            view.HostPromote = PromoteOwner;
            view.SessionTitle = SessionTitleById;
            view.SessionMention = SessionMentionTarget;
            view.OpenSessionById = OpenSessionById;
            view.OpenFindingById = id => OpenFindingById(id, null);
            var page = new AntdUI.TabPage
            {
                Text = title,
                IconSvg = collab
                    ? UiIcons.Of(UiIcons.Collab, UiStyle.Accent)
                    : UiIcons.Of(UiIcons.List, UiStyle.Muted),
                ReadOnly = false,
                Tag = view,
                Dock = DockStyle.Fill
            };
            page.Controls.Add(view);
            view.Page = page;

            view.IsCollab = collab;
            _tabs.Pages.Add(page);
            view.SetItems(items);
            // 页面刚被收走：按当前状态刷一次图标，跑着的会话要靠它把呼吸节拍器叫起来
            foreach (var item in items) UpdateTabIcon(item.Page);
            _tabs.SelectTab(page);
            // 切页签事件没触发（例如本就选着这一页）时这里补一刀：方块只在平铺页前台时建
            view.SetActive(_tabs.SelectedTab == page);
            SaveOpenTabs();
        }

        private void OnTiledDissolved(TiledView view)
        {
            // 延后到这里才解散：余下的会话由 CloseTab 还原成普通标签页（一个不剩时只收页）
            // 多平铺页并存：只解散触发事件的那一个，其它平铺页不动
            var page = _tabs.Pages.FirstOrDefault(p => ReferenceEquals(p.Tag, view));
            if (page == null) return;
            var last = view.Items.FirstOrDefault();
            bool wasSelected = _tabs.SelectedTab == page;
            CloseTab(page);
            // 正看着平铺页就顺势看那个剩下的会话，别把用户丢回「会话」总览
            if (wasSelected && last?.Page?.Parent != null)
            {
                _tabs.SelectTab(last.Page);
                SaveOpenTabs();   // CloseTab 里的那次落盘记的是「会话」总览
            }
        }

        /// <summary>
        /// 平铺方块拖出中：压在某个页签上就高亮那个页签（松开落回成标签页），
        /// 压在页签栏空白处就整条高亮（落点是这一整条），离开标签栏就都取消。
        /// </summary>
        /// <remarks>指针由 TiledView 自己切（它持有 Capture，窗体级 Cursor 不生效）。</remarks>
        private void OnTiledDetachHover(AntdUI.TabPage hover, bool header)
        {
            bool blank = header && hover == null;
            if (ReferenceEquals(_tabDropTarget, hover) && _tabBlankHover == blank) return;
            _tabDropTarget = hover;
            _tabBlankHover = blank;
            InvalidateTabHeader();
        }

        /// <summary>只重绘页签头那一条（拖动中每步都刷，不重画下面的会话正文）。</summary>
        private void InvalidateTabHeader()
        {
            int height = _tabs.SelectedTab?.Top ?? 0;
            if (height <= 0) _tabs.Invalidate();
            else _tabs.Invalidate(new Rectangle(0, 0, _tabs.ClientSize.Width, height));
        }

        /// <summary>方块拖出视图：落在标签页头才脱离（开回普通标签页），否则方块不动。</summary>
        private void OnTiledDetach(TiledItem item, Point screen)
        {
            if (item == null || !IsTabHeaderPoint(screen)) return;
            TiledViewOf(item.Owner)?.Remove(item);
            switch (item.Owner)
            {
                case Session session: ShowSession(session); break;
                case LoopView loop: EnsureLoop(loop.Workspace, select: true, sessionId: loop.SessionId); break;
            }
        }

        /// <summary>屏幕坐标下悬停的标签页；标签栏外返回 null（平铺视图拖出指示用）。</summary>
        internal static AntdUI.TabPage HoveredTabAt(Point screen)
        {
            return HoveredTabRequested?.Invoke(screen);
        }

        /// <summary>按页签矩形直接判悬停页：与绘制用的是同一份矩形，命中与高亮不会错位。</summary>
        private AntdUI.TabPage TabAt(Point screen)
        {
            var client = _tabs.PointToClient(screen);
            // 先用 AntdUI 自己的命中（点页签走的就是这套），再退回逐页矩形
            var hit = _tabs.ContainsTabPage(client.X, client.Y);
            if (hit != null) return hit;
            for (int i = 0; i < _tabs.Pages.Count; i++)
                if (_tabs.Style?.GetTabRect(i).Rect.Contains(client) == true) return _tabs.Pages[i];
            return null;
        }

        /// <summary>
        /// 拖动落点高亮只看鼠标消息，不看 Capture 落在哪个控件上：
        /// 平铺方块拖出时 Capture 在方块标题里，Tabs 收不到 MouseMove，
        /// 之前挂在 TiledView.MouseMove 上的通知一旦不触发就没有任何反馈。
        /// </summary>
        private sealed class TabHoverFilter : IMessageFilter
        {
            private const int WM_MOUSEMOVE = 0x0200;
            private const int WM_LBUTTONDOWN = 0x0201;
            private const int WM_LBUTTONUP = 0x0202;

            private readonly MainForm _owner;

            public TabHoverFilter(MainForm owner) => _owner = owner;

            public bool PreFilterMessage(ref Message m)
            {
                switch (m.Msg)
                {
                    case WM_LBUTTONDOWN:
                        _owner.BeginTabHover(Cursor.Position);
                        break;
                    case WM_MOUSEMOVE:
                        _owner.MoveTabHover(Cursor.Position);
                        break;
                    case WM_LBUTTONUP:
                        _owner.EndTabHover();
                        break;
                }
                return false;   // 只观察，不改消息
            }
        }

        /// <summary>左键按下：记住起点，移动超过 4px 才算拖动（普通点页签不亮）。</summary>
        private void BeginTabHover(Point screen)
        {
            _tabHoverDown = true;
            _tabHoverMoved = false;
            _tabHoverFrom = screen;
        }

        private void MoveTabHover(Point screen)
        {
            if (!_tabHoverDown)
            {
                if (Control.MouseButtons == MouseButtons.None) EndTabHover();
                UpdateTabTip(screen);
                return;
            }
            if (!_tabHoverMoved)
            {
                if (Math.Abs(screen.X - _tabHoverFrom.X) < 4 && Math.Abs(screen.Y - _tabHoverFrom.Y) < 4) return;
                _tabHoverMoved = true;
            }
            SetTabHover(TabAt(screen));
        }

        private void EndTabHover()
        {
            _tabHoverDown = false;
            _tabHoverMoved = false;
            SetTabHover(null);
            HideDragGhost();   // 松手兜底：任何左键松开（含捕获丢失）都收起抓起卡片
        }

        private void SetTabHover(AntdUI.TabPage page)
        {
            if (ReferenceEquals(page, _tabHover)) return;
            _tabHover = page;
            InvalidateTabHeader();
        }

        /// <summary>
        /// 悬停页签时用 tooltip 显示会话 id：多个会话标题相近时靠它确认是哪一个。
        /// ToolTip 挂在 Tabs 上——页签内容被页控件盖住，只有页签头会弹。
        /// </summary>
        private void UpdateTabTip(Point screen)
        {
            var page = IsTabHeaderPoint(screen) ? TabAt(screen) : null;
            if (ReferenceEquals(page, _tabTipPage)) return;
            _tabTipPage = page;
            string id = page?.Tag switch
            {
                Session session => session.Id,
                LoopView loop => loop.SessionId,
                _ => ""
            };
            if (id.Length == 0)
            {
                _tips.Hide(_tabs);
                return;
            }
            string tip = TabKindPrefix(page?.Tag, id) + id;
            // 显式 Show：同一控件（Tabs）换页签时 SetToolTip 改文本不会重弹，会把上一个页签的 id 留在屏幕上。
            // 显式 Show 的 tooltip 不随鼠标离开自动消失，duration 定短一些，别在移开窗口后还挂着。
            var at = _tabs.PointToClient(screen);
            _tips.Show(tip, _tabs, at.X + Dip(12), at.Y + Dip(18), 4000);
        }

        /// <summary>HoveredTabAt 的实现（主窗体构造时把自己的 _tabs 转出来）。</summary>
        internal static Func<Point, AntdUI.TabPage> HoveredTabRequested;

        /// <summary>落点是否在页签栏（含页签之间的空白）；平铺方块拖出时区分「空白处」与「某个页签」。</summary>
        internal static Func<Point, bool> TabHeaderRequested;

        internal static bool TabHeaderAt(Point screen) => TabHeaderRequested?.Invoke(screen) == true;

        /// <summary>落点在标签页头（选中页内容区之上）才算「拖到标签栏」。</summary>
        private bool IsTabHeaderPoint(Point screen)
        {
            if (!_tabs.RectangleToScreen(_tabs.ClientRectangle).Contains(screen)) return false;
            var page = _tabs.SelectedTab;
            return page != null && screen.Y < page.PointToScreen(Point.Empty).Y;
        }

        /// <summary>方块里的会话要展开侧栏：摘出平铺视图、挂回普通标签页（ShowSession/EnsureLoop 自己会摘）。</summary>
        private void PromoteFromTiled(object owner) => _ = PromoteOwner(owner);

        /// <summary>同上，延后到消息循环下一轮：别在方块自己的事件派发里把方块拆了。</summary>
        private void PromoteFromTiledLater(object owner)
        {
            // 不在平铺视图里（普通标签页切侧栏页）什么都不用做，别白排一次回到消息循环
            if (TiledViewOf(owner) == null) return;
            BeginInvoke(new Action(() => PromoteFromTiled(owner)));
        }

        /// <summary>同上，返回是否已经挂回普通标签页（方块输入的命令要接着在那边执行）。</summary>
        private bool PromoteOwner(object owner)
        {
            if (TiledViewOf(owner) == null) return false;
            switch (owner)
            {
                case Session session:
                    ShowSession(session);
                    return true;
                case LoopView loop:
                    return EnsureLoop(loop.Workspace, select: true, sessionId: loop.SessionId) != null;
            }
            return false;
        }

        /// <summary>某个会话又被当成普通标签打开：先从所有平铺视图里摘掉，免得同一个会话出现两次。</summary>
        private void DetachFromTiled(object owner)
        {
            foreach (var page in _tabs.Pages.ToList())
                if (page.Tag is TiledView tiled)
                {
                    var item = tiled.Items.FirstOrDefault(i => ReferenceEquals(i.Owner, owner));
                    if (item != null) tiled.Remove(item);
                }
        }

        /// <summary>Tab 页拖出成独立窗口：把视图搬进顶层 Form，标签页从栏里摘掉（会话继续跑）。</summary>
        private void FloatTabWindow(AntdUI.TabPage page)
        {
            if (page == null || page == _overviewPage) return;
            object owner = page.Tag;
            Control view = owner switch
            {
                Session session => EnsureView(session),
                LoopView loop => loop,
                TiledView tiled => tiled,
                PuppetView puppet => puppet,
                SessionGrid grid => grid,
                SessionGraphView lineage => lineage,
                _ => null
            };
            if (view == null || _floatingWindows.ContainsKey(owner)) return;

            DetachFromTiled(owner);
            var form = new FloatingSessionForm
            {
                Text = page.Text,
                Icon = UiIcons.App,
                Width = Dip(1100),
                Height = Dip(800),
                StartPosition = FormStartPosition.CenterScreen,
                ShowInTaskbar = true
            };
            // 关窗 = 把视图搬回标签页（会话与任务不停）；主窗体退出时一并把独立窗口收掉
            form.Activated += (_, _) => UpdateTrayState();
            form.FormClosing += (_, e) =>
            {
                if (_closing) return;   // 主窗体退出已在 OnFormClosing 里统一 Shutdown
                e.Cancel = true;        // 自己关：别让 Form 连同视图一起 Dispose
                if (BotMode && owner is Session)
                {
                    // Bot 单窗口：主窗体已隐藏，X 关会话窗=缩到托盘（不搬回空壳主窗体）
                    BeginInvoke(new Action(() => { form.Hide(); _tray?.HintHidden(); }));
                    return;
                }
                BeginInvoke(new Action(() => DockFloatingBack(owner)));
            };
            bool wasSelected = _tabs.SelectedTab == page;
            if (page.Parent != null) _tabs.Pages.Remove(page);
            if (page.Controls.Contains(view)) page.Controls.Remove(view);
            form.Controls.Add(view);
            view.Dock = DockStyle.Fill;
            _floatingWindows[owner] = form;
            // 独立窗口始终可见 = 始终渲染：关掉主窗体里的「暂停」状态
            switch (owner)
            {
                case Session s: s.View?.SetActive(true); break;
                case LoopView l: l.SetActive(true); break;
                case TiledView t: t.SetActive(true); break;
                case PuppetView p: break;   // Puppet 视图按 Visible 自行刷新，浮出后窗口可见即继续刷新
                case SessionGrid g: g.SetActive(true); break;
                case SessionGraphView g: g.SetActive(true); break;
            }
            UiStyle.CloakOnShow(form);   // 同主窗体：显示瞬间 DWM cloak 遮住、首帧同步重绘后揭开
            form.Show();
            if (wasSelected) SelectAfterClose(null);
            RefreshOverview();
            SaveOpenTabs();
        }

        /// <summary>独立窗口关掉（用户点 X / 主窗体退出）：把视图搬回原页面并挂回标签栏。</summary>
        private void DockFloatingBack(object owner)
        {
            if (!_floatingWindows.Remove(owner, out var form)) return;
            AntdUI.TabPage page = owner switch
            {
                Session s => s.Page,
                LoopView l => _loops.TryGetValue(LoopKey(l.Workspace, l.SessionId), out var e) ? e.Page : null,
                TiledView t => t.Page,
                PuppetView p => _puppets.FirstOrDefault(x => x.Value.View == p).Value.Page,
                SessionGrid => _gridPage,
                SessionGraphView => _graphPage,
                _ => null
            };
            if (page != null && !page.IsDisposed)
            {
                Control view = owner switch
                {
                    Session s => s.View,
                    LoopView l => l,
                    TiledView t => t,
                    PuppetView p => p,
                    SessionGrid g => g,
                    SessionGraphView g => g,
                    _ => null
                };
                if (view != null)
                {
                    if (form.Controls.Contains(view)) form.Controls.Remove(view);
                    if (!page.Controls.Contains(view)) page.Controls.Add(view);
                    view.Dock = DockStyle.Fill;
                }
                if (page.Parent == null) _tabs.Pages.Add(page);
                UpdateTabIcon(page);
                // 搬回的视图按主窗体当前选中页恢复渲染：选中就渲染，没选中就暂停
                bool active = _tabs.SelectedTab == page;
                switch (owner)
                {
                    case Session s: s.View?.SetActive(active); break;
                    case LoopView l: l.SetActive(active); break;
                    case TiledView t: t.SetActive(active); break;
                    case PuppetView p: break;
                    case SessionGrid g: g.SetActive(active); break;
                    case SessionGraphView g: g.SetActive(active); break;
                }
            }
            form.Dispose();
            if (!_closing) { RefreshOverview(); SaveOpenTabs(); }
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        /// <summary>关平铺视图时把方块还原成普通标签页；会话本身早就在跑，只补页面。</summary>
        private void ReopenTiledItem(TiledItem item)
        {
            switch (item.Owner)
            {
                case Session session:
                    EnsureView(session);
                    if (session.Page.Parent == null) _tabs.Pages.Add(session.Page);
                    UpdateTabIcon(session.Page);
                    break;
                case LoopView loop:
                    EnsureLoop(loop.Workspace, select: false, sessionId: loop.SessionId);
                    break;
            }
        }

        /// <summary>
        /// 关掉一个会话（Worker 或 Loop）右侧栏的「网页」页：关标签/收进平铺时统一走这里，
        /// Worker 与 Loop 同一口径——WebView2 销毁、重开页面时由 ShowBrowser 重建。
        /// </summary>
        private static void CloseBrowserOf(object owner) => (owner switch
        {
            Session session => (ChatViewBase)session.View,
            LoopView loop => loop,
            _ => null
        })?.CloseBrowserPage();

        private void CloseTab(AntdUI.TabPage page, bool releaseView = true)
        {
            // 关平铺视图 = 把里面的会话还原成普通标签页
            if (page.Tag is TiledView tiled)
            {
                var items = tiled.Items.ToList();
                bool wasSelected = _tabs.SelectedTab == page;
                bool collab = tiled.IsCollab;
                _tabs.Pages.Remove(page);
                tiled.Dispose();
                foreach (var item in items) ReopenTiledItem(item);
                if (wasSelected) SelectAfterClose(null);
                // 侧栏视图下协作页被 dismiss：成员按 lineage 回到标签栏，根页签归位
                if (collab && _sidebarView) OnCollabDismissedInSidebarView(items);
                RefreshOverview();
                SaveOpenTabs();
                return;
            }

            bool selected = _tabs.SelectedTab == page;
            int closedIndex = _tabs.Pages.IndexOf(page);
            AntdUI.TabPage previous = closedIndex > 0 ? _tabs.Pages[closedIndex - 1] : null;
            _tabs.Pages.Remove(page);
            if (page == _newPage) _newPage = null;
            // 总览视图页关掉即弃视图：重开按当前会话重建成新表（Dispose 会一并带走它的定时器）
            if (page == _gridPage)
            {
                _gridPage = null;
                _grid = null;
                page.Dispose();
            }
            // 关系图页同理：关掉即弃，重开按当时的会话重建
            if (page == _graphPage)
            {
                _graphPage = null;
                _graph = null;
                page.Dispose();
            }
            // Loop 标签关掉：停手且没有草稿的视图与 Book 一起放下（重开时 EnsureLoop 按对话文件重建），
            // 否则关过的每个 Loop 页都把整份历史留在壳内存里（F-20fb218a：30 个 Loop 视图 = 数百 MB）。
            // Loop 轮跑在 I，壳只是轮询视图，放掉视图不影响正在跑的会话。
            // Loop 标签关掉与 Session 同一口径：先摘掉右侧「网页」页（WebView2 立即销毁，重开由 ShowBrowser 重建），
            // 再按守卫决定是否放下视图（守卫不成立时视图留着，浏览器也已释放）。
            if (page.Tag is LoopView loop)
            {
                CloseBrowserOf(loop);
                if (releaseView) ReleaseLoopView(loop);
                _loopBookTouch.Remove(loop);
            }

            if (page.Tag is PuppetView puppet)
            {
                var entry = _puppets.FirstOrDefault(p => p.Value.Page == page);
                if (!string.IsNullOrEmpty(entry.Key)) _puppets.Remove(entry.Key);
                puppet.Shutdown();
            }
            else
            {
                // 会话页关掉就释放 WebView2（页面重开时由 ShowBrowser 重建）；Worker 与 Loop 同一口径
                // （Loop 已在上面那段里关掉浏览器，这里只处理 Session）
                if (page.Tag is not LoopView) CloseBrowserOf(page.Tag);
                if (page.Tag is Session session && releaseView) ReleaseSessionView(session);
            }

            // 关掉当前页就回到它左边那一页（前一页）；没有前一页（关的是最左一张）才回「会话」总览。
            if (selected) SelectAfterClose(previous);
            RefreshOverview();
            SaveOpenTabs();
        }

        /// <summary>
        /// 会话页关掉了：视图与轮次从内存里放下（重开时 <see cref="EnsureView"/> 按对话文件重建）。
        /// 判定与 Loop 侧共用 <see cref="ChatViewBase.CanReleaseView"/>，这里只叠 Worker 特有条件。
        /// </summary>
        private void ReleaseSessionView(Session session)
        {
            if (session?.View is not { } view) return;
            // Worker 特有：会话本身的状态（A 侧仍在跑 / 等回调 / 协作）由会话行持有，视图上看不到。
            // AnyBusy 已含主轮与旁路，这里不重复判 _running。
            if (session.State == SessionState.Running || session.Waiting > 0 || session.CollabWaiting > 0) return;
            if (InTiled(session)) return;
            if (!view.CanReleaseView) return;

            session.ReleasedTurns = session.Book.Turns.Count;
            session.View = null;
            session.Page?.Controls.Remove(view);
            view.Dispose();
            session.Book.Clear();
        }

        /// <summary>
        /// Loop 页关掉了：视图与轮次从内存里放下（重开时 <see cref="EnsureLoop"/> 按对话文件重建，
        /// 标题/步数仍在 loops.json 里）。判定与 Worker 侧共用 <see cref="ChatViewBase.CanReleaseView"/>，
        /// 这里只叠 Loop 特有条件（等回调、平铺方块、独立窗口）。
        /// 守卫成立时不再一走了之，而是记进 <see cref="_loopReleasePending"/> 由节拍复检（F-d31b9d5b）。
        /// </summary>
        private void ReleaseLoopView(LoopView view)
        {
            if (view == null) return;
            string key = LoopKey(view.Workspace, view.SessionId);
            if (view.IsDisposed || !_loops.TryGetValue(key, out var entry) || !ReferenceEquals(entry.View, view))
            {
                _loopReleasePending.Remove(key);
                return;
            }

            // 页面又挂回标签栏了（用户重开、通知里点了「打开会话」）：视图正在显示，待释放作废。
            // 只看 _tabs.Pages：从标签栏移除后 pages 立即不含它，而 Parent 什么时候被置空由 AntdUI 决定，不可靠
            if (_tabs.Pages.Contains(entry.Page))
            {
                _loopReleasePending.Remove(key);
                return;
            }
            if (!CanReleaseLoopView(view))
            {
                _loopReleasePending.Add(key);
                return;
            }

            _loopReleasePending.Remove(key);
            _loops.Remove(key);
            // 用户关掉过的协作会话不再被 3 秒同步自动摆回标签栏（守卫在 SyncLoopSessionsAsync）：
            // 与 Worker 侧同一口径——A 的会话同步只登记元数据、从不自动开标签页
            _loopClosedByUser.Add(key);
            if (_loopView == view) { _loopView = null; _loopPage = null; }
            entry.Page?.Controls.Remove(view);
            // 不调 Shutdown：它会给留言板发「会话结束」，而这条 Loop 会话在 I 里还活着，只是壳不再看它。
            // 释放条件是「确实停手」（!Busy，轮次与旁路都不在跑），停手只说明这一刻没在跑，
            // 会话本身仍是活的、能被 /new、协作、ReadSession 唤起；发「会话结束」会把板上一条活会话标死。
            view.Dispose();
            ReleaseLoopPage(entry.Page);
        }

        /// <summary>
        /// 这个 Loop 视图现在能不能放下：共用判据（忙闲/草稿/未保存的目标编辑）之外再加 Loop 特有的
        /// 「等回调、在平铺方块里、在独立窗口里」——这些状态下壳要看它，放下就等于把它藏起来。
        /// </summary>
        private bool CanReleaseLoopView(LoopView view)
            => view.Waiting == 0 && view.CollabWaiting == 0 && !InTiled(view)
               && !_floatingWindows.ContainsKey(view) && view.CanReleaseView;

        /// <summary>
        /// 视图放下后连它的空 TabPage 一起收掉（已从标签栏移除、无父级时）：留着它等于留着一条
        /// Tag → 已销毁视图的引用，以及它自己的一整棵容器状态。
        /// </summary>
        private void ReleaseLoopPage(AntdUI.TabPage page)
        {
            if (page == null || page.IsDisposed) return;
            if (page.Parent != null || _tabs.Pages.Contains(page)) return;
            if (ReferenceEquals(_tabHover, page)) _tabHover = null;
            if (ReferenceEquals(_tabDropTarget, page)) _tabDropTarget = null;
            if (ReferenceEquals(_tabTipPage, page)) _tabTipPage = null;
            page.Dispose();
        }

        /// <summary>
        /// 关标签那一刻被守卫挡下的 Loop 视图，趁 3 秒节拍再看一眼：轮次跑完、草稿清掉、
        /// 从平铺方块或独立窗口搬回后就能放（F-d31b9d5b：原先守卫一成立就再没有第二次机会，
        /// 视图与整棵控件树永久留在 _loops 里——实测 33 个 Loop 视图而 OpenTabs 只有 7）。
        /// </summary>
        private void RetryPendingLoopReleases()
        {
            if (_loopReleasePending.Count == 0 || _closing) return;
            foreach (var key in _loopReleasePending.ToList())
            {
                if (!_loops.TryGetValue(key, out var entry) || entry.View == null)
                {
                    _loopReleasePending.Remove(key);   // 会话删了 / 条目已换：待释放作废
                    continue;
                }
                ReleaseLoopView(entry.View);           // 守卫仍成立就继续排队，下个节拍再看
            }
        }

        private bool OnClosingPage(object sender, AntdUI.ClosingPageEventArgs e)
        {
            if (e?.Value != null) CloseTab(e.Value);
            return true;
        }

        /// <summary>
        /// 拖普通标签进平铺视图：MouseDown 记住按下的页，MouseUp 落在「平铺视图」页签头上就收进去。
        /// AntdUI 的 DragOrder 重排没有对外钩子，但按下后系统自动 Capture，整个拖动的
        /// MouseUp 都发回 _tabs，正好在这里判落点。拖动时被拖页处于选中态，平铺的内容区
        /// 看不见，页签头是唯一稳定的落点；落点不在页签头上就交给 AntdUI 换位。
        /// </summary>
        private void OnTabTiledDragDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                TabDragAnchor?.SetValue(_tabs, e.X);   // 页签栏固定顶部：锚点取横坐标
            _tabDragDown = e.Button == MouseButtons.Left ? _tabs.ContainsTabPage(e.X, e.Y) : null;
            _tabDragFrom = e.Location;
            _tabDragToTiled = false;
            _tabDragFloat = false;
            _tabDragActive = false;
            _tabDropTarget = null;
            _tabBlankHover = false;
            HideDragGhost();
        }

        /// <summary>
        /// 拖动中的视觉反馈：一离开原位就进入可拖入态（指针 SizeAll），
        /// 压住「平铺视图」页签头 = 指针变 Hand + 页签头高亮（可落点）。
        /// 按下后系统自动 Capture，MouseMove 全程发回 _tabs，这里按客户坐标判悬停。
        /// </summary>
        private void OnTabTiledDragMove(object sender, MouseEventArgs e)
        {
            if (_tabDragDown == null || e.Button != MouseButtons.Left) return;
            if (Math.Abs(e.X - _tabDragFrom.X) < 4 && Math.Abs(e.Y - _tabDragFrom.Y) < 4) return;
            if (_tabDragDown == _overviewPage
                || _tabDragDown.Tag is not (Session or LoopView or TiledView or PuppetView or SessionGrid or SessionGraphView)) return;
            if (!_tabDragActive)
            {
                _tabDragActive = true;
                _tabs.Invalidate();
            }
            bool header = IsTabHeaderPoint(_tabs.PointToScreen(e.Location));
            bool overTiled = header && _tabs.ContainsTabPage(e.X, e.Y)?.Tag is TiledView;
            // 松手点落在内容区（页签头以下）= 拖出成独立窗口；落在页签头（含平铺页签）= 收编或换位
            // 平铺页签本身拖到别的平铺页签头只是 AntdUI 换位（TiledItem.Book 不能为 null，平铺页不进任何平铺视图）
            bool floating = !header;
            if (overTiled != _tabDragToTiled || floating != _tabDragFloat)
            {
                _tabDragToTiled = overTiled;
                _tabDragFloat = floating;
                _tabs.Invalidate();
            }
            // 落点明确：平铺页签头 = Hand；其余拖动过程（页签头区 / 内容区）都保持可拖动指针
            Cursor = overTiled ? Cursors.Hand : Cursors.SizeAll;
            ShowDragGhost(_tabs.PointToScreen(e.Location));
        }

        /// <summary>拖动结束（MouseUp/捕获丢失）清掉高亮与指针。</summary>
        private void OnTabTiledDragEnd()
        {
            _tabDragDown = null;
            _tabDragToTiled = false;
            _tabDragFloat = false;
            _tabDragActive = false;
            _tabDropTarget = null;
            _tabBlankHover = false;
            _tabs.Invalidate();
            Cursor = Cursors.Default;
            HideDragGhost();
        }

        /// <summary>拖动中把「抓起」卡片移到指针旁；首拖时建实例，之后只移动（不销毁）。</summary>
        private void ShowDragGhost(Point screen)
        {
            if (_dragGhost == null) _dragGhost = new TabDragGhost();
            if (_dragGhost.IsDisposed) _dragGhost = new TabDragGhost();
            _dragGhost.ShowAt(screen);
        }

        /// <summary>拖动结束/主窗退出时隐藏卡片；实例留着复用。</summary>
        private void HideDragGhost()
        {
            if (_dragGhost != null && !_dragGhost.IsDisposed) _dragGhost.Hide();
        }

        /// <summary>
        /// 拖动落点的页签头高亮（画在 AntdUI 自绘之上），一进一出两种落点：
        /// 平铺方块拖到页签栏空白处 = 整条页签栏高亮（松开就还原成普通标签页）；
        /// 拖普通标签进平铺 / 方块落在某个页签上 = 只高亮那一个页签头。
        /// 页签矩形走 _tabs.Style.GetTabRect（AntdUI 每次布局后保存的绘制矩形，
        /// 含滚动偏移，与 ContainsTabPage 同一坐标系）。
        /// 方块拖出时按绘制那一刻的指针位置现算悬停页：不依赖 MouseMove 上报，也不怕事件丢。
        /// </summary>
        private void OnTabsPaintDropHint(object sender, AntdUI.DrawEventArgs e)
        {
            // 拖出到页签栏空白处：整条铺半透明强调色（同页签高亮的强调色，压在文字上仍可读）
            if (_tabBlankHover)
            {
                int header = _tabs.SelectedTab?.Top ?? 0;
                if (header > 0)
                {
                    using var strip = new SolidBrush(Color.FromArgb(90, UiStyle.Accent));
                    e.Canvas.Fill(strip, new Rectangle(0, 0, _tabs.ClientSize.Width, header));
                }
                return;
            }

            // 拖出成独立窗口：内容区整块淡色提示「松手就脱离」
            if (_tabDragFloat)
            {
                int top = _tabs.SelectedTab?.Top ?? 0;
                var area = new Rectangle(0, top, _tabs.ClientSize.Width, Math.Max(0, _tabs.ClientSize.Height - top));
                if (area.Width > 0 && area.Height > 0)
                {
                    using var strip = new SolidBrush(Color.FromArgb(40, UiStyle.Accent));
                    e.Canvas.Fill(strip, area);
                }
                return;
            }

            void DrawHint(AntdUI.TabPage page, bool strong)
            {
                int index = _tabs.Pages.IndexOf(page);
                if (index < 0) return;
                // 同样减掉页签栏滚动量：高亮块要和页签一起走，不能留在原处
                var rect = _tabs.Style?.GetTabRect(index).Rect ?? Rectangle.Empty;
                if (rect.Width <= 0) return;
                rect = new Rectangle(rect.X - TabScrollX, rect.Y, rect.Width, rect.Height);
                // 整块页签头铺半透明强调色：压在文字上也不挡字
                using var brush = new SolidBrush(Color.FromArgb(strong ? 90 : 30, UiStyle.Accent));
                e.Canvas.Fill(brush, rect);
            }

            PaintPinnedHeaders(e.Canvas);

            if (_tabHover != null) { DrawHint(_tabHover, true); return; }        // 指针现算（拖动中最可靠）
            if (_tabDragToTiled)
            {
                var tiled = TiledPages().FirstOrDefault();
                if (tiled != null) DrawHint(tiled, true);
                return;
            }
            if (_tabDropTarget != null) { DrawHint(_tabDropTarget, true); return; }
            if (_tabDragActive && !_tabDragFloat)   // 拖入全程：所有平铺页签弱高亮提示落区
                foreach (var page in TiledPages()) DrawHint(page, false);
        }

        /// <summary>
        /// 固定页签（表格/关系/平铺视图 + 固定到头部 的会话）的页头底色加深：表示它们不参与拖动换位。
        /// 页签底色只能靠自己补画（AntdUI 的 StyleCard 不给单个页签设底色），画在 Tabs.Draw 里；
        /// 关键是跟 AntdUI 用同一套坐标：先按页签栏的滚动量平移，再按布局矩形铺，
        /// 这样页签栏横滑时色块跟着走。不用「整块铺满再盖两块」那种绝对坐标写法。
        /// 颜色按选中态分两档（选中更深），与原有的视觉区分一致。
        /// 形状跟 AntdUI 画页签时同一套：同一个矩形 + 同一个圆角函数（Helper.RoundPath），
        /// 只圆页签栏所在的那一边，所以遮罩与页头严丝合缝，不会在四角露出直角。
        /// </summary>
        private void PaintPinnedHeaders(AntdUI.Canvas canvas)
        {
            if (TabScrollField == null) return;   // 取不到滚动量就不画：宁可不加深，也不留一块跟不上滚动的色块
            var style = _tabs.Style;
            if (style == null || _tabs.Pages.Count == 0) return;
            // 圆角与 AntdUI 同源：StyleCard.Radius（默认 6）按 Dpi 放大，
            // 只圆上方两角（页签栏在顶部，AntdUI 就是这么画的）
            int radius = (int)(((style as AntdUI.Tabs.StyleCard)?.Radius ?? 6) * _tabs.Dpi);
            int offsetX = TabScrollX;
            var client = _tabs.ClientRectangle;
            // 与 AntdUI 自己画页签时同一块裁剪区：页签栏溢出时右侧（滚到头时左侧）有翻页按钮，别盖住它
            var clip = _tabs.PaintExceedPre(client, style.GetTabRect(0).Rect);
            if (clip.Width <= 0 || clip.Height <= 0) return;
            canvas.SetClip(clip);
            try
            {
                for (int i = 0; i < _tabs.Pages.Count; i++)
                {
                    var page = _tabs.Pages[i];
                    if (!IsPinnedHeader(page)) continue;
                    var layout = style.GetTabRect(i).Rect;
                    if (layout.Width <= 0) continue;
                    var rect = new Rectangle(layout.X - offsetX, layout.Y, layout.Width, layout.Height);
                    if (rect.Right <= clip.Left || rect.Left >= clip.Right) continue;   // 整块滑出可视区
                    using var tint = new SolidBrush(Color.FromArgb(
                        ReferenceEquals(page, _tabs.SelectedTab) ? 40 : 24, 0, 0, 0));
                    using var path = AntdUI.Helper.RoundPath(rect, radius, roundTL: true, roundTR: true, roundBR: false, roundBL: false);
                    canvas.Fill(tint, path);
                }
            }
            finally { canvas.ResetClip(); }
        }

        private void OnTabTiledDragUp(object sender, MouseEventArgs e)
        {
            var page = _tabDragDown;
            // 用松手那一刻的坐标现算落点：不依赖最后一次 MouseMove 是否上报（快速拖动会丢事件）
            bool header = IsTabHeaderPoint(_tabs.PointToScreen(e.Location));
            bool floatOut = !header;
            var hit = header ? _tabs.ContainsTabPage(e.X, e.Y) : null;
            bool overTiled = hit?.Tag is TiledView;
            OnTabTiledDragEnd();
            if (page == null || e.Button != MouseButtons.Left) return;
            if (Math.Abs(e.X - _tabDragFrom.X) < 4 && Math.Abs(e.Y - _tabDragFrom.Y) < 4) return;
            if (page == _overviewPage || page.Tag is not (Session or LoopView or TiledView or PuppetView or SessionGrid or SessionGraphView)) return;

            // AntdUI 还要在这次 MouseUp 里做 DragOrder 内部重排：别在它处理集合时同步改
            // Pages（IndexOf 会拿到 -1），把摘页/脱离都留到消息循环下一轮。
            // 落点在内容区（页签头以下）= 拖出成独立窗口；只落在「平铺视图」页签头 = 收编；
            // 落在别的页签头就交给 AntdUI 自己换位（轻拉松开不再误收编）。
            if (floatOut)
            {
                BeginInvoke(new Action(() => FloatTabWindow(page)));
                return;
            }
            // 平铺页 / Puppet 页不能再收进平铺视图（TiledItem 的 Book 数据源来自会话/Loop）：
            // 只落在它们自己或其它平铺页签头上都是 AntdUI 换位，与普通会话页的收编逻辑分开。
            if (page.Tag is TiledView or PuppetView) return;
            if (!overTiled || hit?.Tag is not TiledView target) return;
            BeginInvoke(new Action(() =>
            {
                if (!_tabs.Pages.Contains(hit)) return;
                if (page.Tag is not (Session or LoopView)) return;
                MoveInto(target, page);
                _tabs.SelectTab(hit);
                SaveOpenTabs();
            }));
        }

        private void OnTabMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var page = _tabs.ContainsTabPage(e.X, e.Y) ?? _tabs.SelectedTab as AntdUI.TabPage;
            if (page == null) return;

            //「会话」页标签没有「自己」可关/可重命名，只给全局动作。
            // 一级只留「打开」「关闭」两组（子项去掉开/关字样），另加当前标签自己的「重命名」。
            bool global = page == _overviewPage;
            bool tiledItem = !global && IsSessionTab(page) && !InTiled(page.Tag)
                && TiledPages().Any(p => !((TiledView)p.Tag).IsCollab);

            var open = new System.Collections.Generic.List<AntdUI.IContextMenuStripItem>
            {
                new AntdUI.ContextMenuStripItem(Localization.T("所有活动会话")) { ID = "openactive" },
                new AntdUI.ContextMenuStripItem(Localization.T("最近5个会话")) { ID = "recent5" }
            };

            var close = new System.Collections.Generic.List<AntdUI.IContextMenuStripItem>();
            if (!global)
            {
                close.Add(new AntdUI.ContextMenuStripItem(Localization.T("当前页面")) { ID = "close" });
                close.Add(new AntdUI.ContextMenuStripItem(Localization.T("其他页面")) { ID = "others" });
                close.Add(new AntdUI.ContextMenuStripItem(Localization.T("左侧所有页面")) { ID = "left" });
                close.Add(new AntdUI.ContextMenuStripItem(Localization.T("右侧所有页面")) { ID = "right" });
                close.Add(new AntdUI.ContextMenuStripItemDivider());
            }
            close.Add(new AntdUI.ContextMenuStripItem(Localization.T("所有非活动会话")) { ID = "closenactive" });
            close.Add(new AntdUI.ContextMenuStripItemDivider());
            close.Add(new AntdUI.ContextMenuStripItem(Localization.T("所有 Worker 会话")) { ID = "closeworker" });
            close.Add(new AntdUI.ContextMenuStripItem(Localization.T("所有 Loop 会话")) { ID = "closeloop" });
            close.Add(new AntdUI.ContextMenuStripItemDivider());
            close.Add(new AntdUI.ContextMenuStripItem(Localization.T("全部页面")) { ID = "all" });

            var items = new System.Collections.Generic.List<AntdUI.IContextMenuStripItem>();
            // 协作视图放菜单顶部：这一页属于某个协作（发起方或在衍生链上）时，可按 lineage 重建协作视图。
            // 不要插进「打开」/「Close」之间：那是一对偶命令，必须相邻（见下方备注）。
            if (!global && IsSessionTab(page) && CollabRootId(page.Tag) != null)
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("协作视图")) { ID = "collabview" });
            // 固定视图页（一级，不进「打开」子菜单），顺序与 Ctrl+1/2/3 一致：表格 / 关系 / 平铺。
            // 「会话」页是全局视图：收编所有打开的会话；聊天页只把自己加入已有的平铺视图。
            // 没有平铺页时不给「加入平铺视图」：只剩一个会话就解散平铺页，单会话平铺页没有意义。
            if (global)
            {
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("表格视图"), "Ctrl+1") { ID = "grid" });
                // 会话关系图（lineage 衍生关系）：与表格视图同一口径，只画标签栏开着的会话
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("关系视图"), "Ctrl+2") { ID = "graph" });
                // 平铺视图（本页收编所有打开的会话）
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("平铺视图"), "Ctrl+3") { ID = "tile" });
                // 侧栏视图：只留当前 lineage 标签 + 左栏项目/会话浏览器
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("侧栏视图"), "Ctrl+0") { ID = "sidebarview" });
            }
            else if (tiledItem)
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("加入平铺视图")) { ID = "addtile" });
            // 会话页签：固定到头部 / 解除固定（固定的页签头底色加深，排在固定视图页右侧）
            if (!global && IsSessionTab(page))
                items.Add(new AntdUI.ContextMenuStripItem(
                    Localization.T(IsPinnedTab(page) ? "解除固定" : "固定到头部"))
                { ID = "pin" });
            if (items.Count > 0)
                items.Add(new AntdUI.ContextMenuStripItemDivider());
            if (!global && page.Tag is not (SessionGrid or SessionGraphView))
            {
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("重命名")) { ID = "rename" });
                // 「与主窗口分离」与「重命名」同属针对当前页的动作，放在一起（会话/Loop/平铺页才分离）。
                // 它是新加的命令：按上面的约定，不要插进「打开」/「Close」之间。
                if (IsSessionTab(page) || page.Tag is TiledView)
                    items.Add(new AntdUI.ContextMenuStripItem(Localization.T("与主窗口分离")) { ID = "detach" });
                items.Add(new AntdUI.ContextMenuStripItemDivider());
            }
            else if (page.Tag is SessionGrid or SessionGraphView)
            {
                // 表格视图 / 关系视图标题固定（不给重命名），但可以拖出成独立窗口：信息量大，常要单独摆一块屏
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("与主窗口分离")) { ID = "detach" });
                items.Add(new AntdUI.ContextMenuStripItemDivider());
            }
            // 「打开」与「Close」是一对偶命令，务必相邻：后续新增命令请加在别处，不要插进二者之间。
            items.Add(new AntdUI.ContextMenuStripItem(Localization.T("打开")) { Sub = open.ToArray() });
            items.Add(new AntdUI.ContextMenuStripItem(Localization.T("Close")) { Sub = close.ToArray() });
            items.Add(new AntdUI.ContextMenuStripItemDivider());
            // 最后一项：改进此 Tab 页（统一图标，起改进 Loop 会话，输入框预填界面层次信息）
            items.Add(new AntdUI.ContextMenuStripItem(Localization.T("改进此Tab页"))
                { ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text) });

            // 条目偏多：缩小行内边距与行间距，避免菜单拉得过长（AntdUI 的条目高度按文字高度 × 比例算）
            var config = new AntdUI.ContextMenuStrip.Config(_tabs, selected => OnTabMenu(page, selected?.ID), items.ToArray())
            {
                PaddRatio = [0.7f, 0.2f]
            };
            config.SetGap(0.12f);
            AntdUI.ContextMenuStrip.open(config);
        }

        private void OnTabMenu(AntdUI.TabPage target, string id)
        {
            switch (id)
            {
                case "close": CloseTab(target); break;
                case "rename": RenameTab(target); break;
                case "detach": FloatTabWindow(target); break;
                case "openactive": OpenActiveTabs(); break;
                case "recent5": OpenRecentSessions(5); break;
                case "closenactive":
                    CloseTabsWhere(page => IsSessionTab(page) && !IsActiveTab(page));
                    _grid?.RemoveInactive();
                    break;
                case "tile": OpenTiledView(); break;
                case "grid": OpenSessionGrid(); break;
                case "graph": OpenSessionGraph(); break;
                case "pin": TogglePinnedTab(target); break;
                case "addtile": AddToTiled(target); break;
                case "collabview": OpenCollabFromLineage(CollabRootId(target.Tag)); break;
                case "sidebarview": ToggleSidebarView(); break;
                case "right": CloseRange(target, 1); break;
                case "left": CloseRange(target, -1); break;
                case "closeworker": CloseTabsWhere(page => page.Tag is Session); break;
                case "closeloop": CloseTabsWhere(page => page.Tag is LoopView); break;
                case "others": CloseOthers(target); break;
                case "all": CloseAll(); break;
                case "improve":
                    OpenImproveSession("Tab 页", target.Text, "主窗体",
                        $"{nameof(MainForm)} → AntdUI.Tabs[{_tabs.Pages.IndexOf(target)}] 页签", "");
                    break;
            }
        }

        /// <summary>标签页上的会话是否正在跑：Worker 看会话状态/视图，Loop 看轮状态/旁路。</summary>
        private static bool IsActiveTab(AntdUI.TabPage page) => IsActiveOwner(page?.Tag);

        /// <summary>会话是否正在跑（与 IsActiveTab 同一套判据，owner 可能还没有标签页）。</summary>
        private static bool IsActiveOwner(object owner) => owner switch
        {
            Session session => session.State == SessionState.Running || session.View?.Busy == true,
            LoopView loop => loop.State == SessionState.Running || loop.Busy,
            _ => false
        };

        private static bool IsSessionTab(AntdUI.TabPage page) => page.Tag is Session or LoopView;

        /// <summary>把正在跑的会话（含已经关掉标签、仍在后台跑的）全部摆回标签栏，不抢当前选中页。</summary>
        private void OpenActiveTabs() => OpenActiveSessions(null);

        /// <summary>把指定工作区正在跑的会话（Worker + Loop）摆回标签栏；workspace 为空 = 全部。不抢当前选中页。</summary>
        private void OpenActiveSessions(string workspace)
        {
            var selected = _tabs.SelectedTab;
            // 平铺里已经摆着的会话不再开标签页：那会把它从平铺里摘出来
            foreach (var session in _sessions
                         .Where(s => (workspace == null || Paths.Same(s.Workspace, workspace)) && IsActiveOwner(s))
                         .ToList())
                if (session.Page.Parent == null && !InTiled(session)) ShowSession(session);
            foreach (var (view, page) in _loops.Values.ToList())
                if (IsActiveOwner(view)
                    && (workspace == null || Paths.Same(view.Workspace, workspace))
                    && page.Parent == null && !InTiled(view))
                    EnsureLoop(view.Workspace, select: false, sessionId: view.SessionId);
            if (selected != null && _tabs.Pages.Contains(selected)) _tabs.SelectTab(selected);
        }

        /// <summary>
        /// 「最近 N 个会话」：把最近活动的 N 个会话（Worker + Loop 合在一起按最后活动时间排，不限状态与类型）摆回标签栏。
        /// 会话页与聊天页都能点；已开标签、在平铺里的不动，不抢当前选中页。
        /// </summary>
        private void OpenRecentSessions(int count)
        {
            var selected = _tabs.SelectedTab;
            var recent = _sessions
                .Select(s => (At: new DateTimeOffset(s.LastActiveAt), Session: s, Loop: (LoopRef)null))
                .Concat(LoopIndex.List().Select(l => (At: l.UpdatedAt, Session: (Session)null, Loop: l)))
                .OrderByDescending(x => x.At)
                .Take(count)
                .ToList();
            foreach (var x in recent)
            {
                if (x.Session != null)
                {
                    if (x.Session.Page.Parent == null && !InTiled(x.Session)) ShowSession(x.Session);
                }
                else if (x.Loop != null && _loops.TryGetValue(LoopKey(x.Loop.Workspace, x.Loop.SessionId), out var entry))
                {
                    if (entry.Page.Parent == null && !InTiled(entry.View))
                        EnsureLoop(entry.View.Workspace, select: false, sessionId: entry.View.SessionId);
                }
            }
            if (selected != null && _tabs.Pages.Contains(selected)) _tabs.SelectTab(selected);
        }

        private bool InTiled(object owner) => TiledOwners().Contains(owner);

        private void CloseTabsWhere(Func<AntdUI.TabPage, bool> match)
        {
            foreach (var page in _tabs.Pages.ToList())
                if (match(page)) CloseTab(page);
            // 平铺方块没有标签页：同一批会话操作也要作用到方块上（会话本身仍在后台跑）
            CloseTilesWhere(item => match(item.Page));
        }

        /// <summary>批量关掉平铺里的方块，等同关掉它们的标签页（会话继续在后台跑）。作用于全部平铺页。</summary>
        private void CloseTilesWhere(Func<TiledItem, bool> match)
        {
            foreach (var page in _tabs.Pages.ToList())
            {
                if (page.Tag is not TiledView tiled) continue;
                var items = tiled.Items.Where(match).ToList();
                if (items.Count == 0) continue;
                foreach (var item in items)
                {
                    CloseBrowserOf(item.Owner);
                    tiled.Remove(item);
                }
            }
            SaveOpenTabs();
        }

        /// <summary>工作区在标题里的展示名（「OpenLoop」/ 文件夹名），与 ComposeTitle 的规格同一套。</summary>
        private static string WorkspaceTitlePrefix(string workspace, bool loop) => Session.TitlePrefix(workspace, loop);

        private void RenameTab(AntdUI.TabPage page)
        {
            if (page?.Tag is SessionGrid or SessionGraphView) return;   // 总览页/关系图标题固定，不给重命名
            var session = page.Tag as Session;
            var loop = page.Tag as LoopView;
            // 「让AI总结」只对有对话内容的 Worker / Loop 会话有意义；总览页等保持原来的纯输入框。
            Func<Task<string>> suggest = null;
            if (session?.View != null && session.Book.Turns.Count > 0)
                suggest = () => session.View.SuggestTitleForRename();
            else if (loop != null && loop.Turns.Count > 0)
                suggest = () => loop.SuggestTitleForRename();

            // 重命名框只编辑标题主体：标签页文本里的自动前缀（工作区名 / 「旁路 ·」）与自动后缀
            // （「 · 协作 N」「 · 后台 N」「 ●」、空标题补的 id 尾段）不在输入框里，免得用户改了出现
            // 「OpenLoop · OpenLoop · …」「… · 协作 1 · 协作 1」。完整标题才进输入框时，就按显示出来的切。
            string prefix = session != null
                ? WorkspaceTitlePrefix(session.Workspace, session.IsLoop)
                : loop != null ? WorkspaceTitlePrefix(loop.Workspace, false) : "";
            string current = page.Text ?? "";
            string body = TitleBody(current, prefix, session?.IsSideWork == true);

            var input = new AntdUI.Input
            {
                Text = body,
                Width = 320,
                Height = 34,
                Radius = 8,
                BorderWidth = 1
            };

            object content = input;
            AntdUI.Button suggestBtn = null;
            if (suggest != null)
            {
                // AntdUI Modal 会按 DPI 再缩放内容，尺寸给 DIP（见 LoopAppView.Edit 同一约定）。
                // FlowLayoutPanel 里的 AntdUI.Button 必须显式给 Height，否则算成 0 看不见。
                var panel = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    AutoSize = false,
                    Size = new Size(320, 82),
                    Padding = Padding.Empty,
                    Margin = Padding.Empty
                };
                input.Margin = Padding.Empty;
                suggestBtn = new AntdUI.Button
                {
                    Text = Localization.T("让AI总结"),
                    Width = 110,
                    Height = 34,
                    Margin = new Padding(0, 8, 0, 0)
                };
                panel.Controls.Add(input);
                panel.Controls.Add(suggestBtn);
                content = panel;

                suggestBtn.Click += async (_, _) =>
                {
                    if (!suggestBtn.Enabled) return;
                    string prior = suggestBtn.Text;
                    suggestBtn.Enabled = false;
                    suggestBtn.Text = Localization.T("总结中…");
                    try
                    {
                        string title = (await suggest() ?? "").Trim();
                        // 只填回输入框，不在这儿落盘：弹框还开着，用户可以接着改，点确定才生效。
                        if (title.Length > 0) input.Text = title;
                        else AppNotify.warn(this, Localization.T("让AI总结"),
                            Localization.T("模型没有返回可用标题。"), AntdUI.TAlignFrom.TR, null, 3);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("重命名 AI 总结失败：" + ex.Message);
                        AppNotify.error(this, Localization.T("让AI总结"), ex.Message,
                            AntdUI.TAlignFrom.TR, null, 4);
                    }
                    finally
                    {
                        suggestBtn.Enabled = true;
                        suggestBtn.Text = prior;
                    }
                };
            }

            if (AntdUI.Modal.open(AntdUI.Modal.config(this, Localization.T("重命名"), content)) != DialogResult.OK) return;

            string name = TitleBody(input.Text, prefix, session?.IsSideWork == true);
            if (name.Length == 0) return;

            if (session != null)
            {
                session.CustomTitle = name;
                session.ManualTitle = true;
                ChatStore.Touch(session.Workspace, session.Id, name, manual: true);
                global::OpenLoop.Service.Web.SessionBoard.TitleChanged(
                    global::OpenLoop.Core.Agent.AgentIdentity.IdFor("A", session.Id), name, remote: true);
                // 标签页文本带运行统计后缀（协作 N 等）：手动改完也走同一套拼接，别把后缀抹掉
                UpdateTabText(session);
                if (_floatingWindows.TryGetValue(session, out var form) && !form.IsDisposed) form.Text = page.Text;
            }
            else if (loop != null)
            {
                LoopIndex.Rename(loop.Workspace, loop.SessionId, name);
                global::OpenLoop.Service.Web.SessionBoard.TitleChanged(
                    global::OpenLoop.Core.Agent.AgentIdentity.IdForLoop(loop.SessionId, loop.Workspace), name, remote: true);
                if (_loops.TryGetValue(LoopKey(loop.Workspace, loop.SessionId), out var entry))
                    UpdateLoopTabText(entry);
            }
            else
            {
                page.Text = name;
            }
            RefreshOverview();
        }

        private void CloseRange(AntdUI.TabPage target, int direction)
        {
            var pages = _tabs.Pages.ToList();
            int index = pages.IndexOf(target);
            if (index < 0) return;

            for (int i = index + direction; i >= 0 && i < pages.Count; i += direction)
                if (pages[i] != _overviewPage) CloseTab(pages[i]);
        }

        private void CloseOthers(AntdUI.TabPage target)
        {
            // 目标就是平铺页时，方块是它的内容，不算「其他页面」
            if (target?.Tag is not TiledView) CloseTilesWhere(_ => true);
            foreach (var page in _tabs.Pages.ToList())
                if (page != target && page != _overviewPage) CloseTab(page);
        }

        private void CloseAll()
        {
            // 先收方块再关页：反过来的话关平铺页会把方块又还原成标签页
            CloseTilesWhere(_ => true);
            foreach (var page in _tabs.Pages.ToList())
                if (page != _overviewPage) CloseTab(page);
        }

        private void OnSelectedTabChanged(object sender, AntdUI.IntEventArgs e)
        {
            var selected = _tabs.SelectedTab;
            // 独立窗口的会话没有标签页：按标签选中态算会是 false，一被主窗体切页就重新挂起
            // （FloatTabWindow 刚 SetActive(true) 紧接 SelectTab(总览) 就踩中），chatflow 停更。
            foreach (var session in _sessions)
                session.View?.SetActive(_floatingWindows.ContainsKey(session) || session.Page == selected);
            foreach (var loop in _loops.Values)
                loop.View.SetActive(_floatingWindows.ContainsKey(loop.View) || loop.Page == selected);
            // 选中的 Loop 页刚被用户看到：Book LRU 记一次最近使用，降级过的当场按磁盘重建
            if (selected?.Tag is LoopView seenLoop)
            {
                TouchLoopBook(seenLoop);
                TrimLoopBooks();
            }
            // 页头底色按新的选中态重画（固定页签的加深底色区分选中/未选中）
            InvalidateTabHeader();
            // 平铺页：不在前台时方块控件全撤（后台不渲染），切回来再按当前内容建一次
            foreach (var page in _tabs.Pages.ToList())
            {
                if (page.Tag is not TiledView tiled) continue;
                bool active = selected == page;
                tiled.SetActive(active);
                // 切回来：方块头的呼吸图标要接着走（_tick 刚才停着，图标停在切走那一刻）
                if (active)
                {
                    // 方块正文读共享的 Session.Book（400ms 节拍），这些会话虽没有独立标签页，
                    // 但正在前台渲染：视图必须保持激活，否则快照延迟分支会把 Book 停在旧帧、方块停更。
                    foreach (var item in tiled.Items)
                    {
                        UpdateTabIcon(item.Page);
                        if (item.Owner is Session tiledSession) tiledSession.View?.SetActive(true);
                    }
                }
            }
            if (selected == _overviewPage) _overview.FocusProject(_lastSession?.Workspace);
            if (selected?.Tag is Session or LoopView) RememberViewSeen(selected.Tag);
            OnSidebarTabChanged();
            SyncSidebarExplorer();
            HideOverviewPageInSidebar();   // 刚挂上会话页、总览页还在标签栏时顺手摘掉
            // 表格视图只在「头条或独立窗口」时跑定时刷新
            if (_grid != null) _grid.SetActive(GridShowing);
            if (_graph != null) _graph.SetActive(GraphShowing);
            RefreshOverview();
            SaveOpenTabs();
        }

        /// <summary>
        /// 固定页签槽位：第 0 位永远是「会话」页，其后是「表格视图」「关系视图」「平铺视图」（载入了才有，
        /// 与 Ctrl+1/2/3 同一顺序），再后面是用户「固定到头部」的会话（按固定时的顺序），
        /// 其余页签（会话页、Loop 页、协作平铺页、Puppet 页……）只能排在它们右侧，相对顺序保持原样。
        /// 页签挂上标签栏、拖动换位、改固定状态之后都按这一条重排一次。
        /// </summary>
        private void NormalizeTabOrder()
        {
            if (_closing || _tabs == null || _overviewPage == null) return;
            var pages = _tabs.Pages.ToArray();
            if (pages.Length == 0) return;

            var ordered = new List<AntdUI.TabPage>(pages.Length);
            if (pages.Contains(_overviewPage)) ordered.Add(_overviewPage);
            if (_gridPage != null && pages.Contains(_gridPage)) ordered.Add(_gridPage);
            if (_graphPage != null && pages.Contains(_graphPage)) ordered.Add(_graphPage);
            // 通用平铺页（协作平铺页不算：它是普通页，跟着会话走）
            ordered.AddRange(pages.Where(p => p.Tag is TiledView tiled && !tiled.IsCollab));
            // 侧栏视图：根会话固定首位，不能改序
            var rootPage = SidebarRootPage();
            if (rootPage != null && pages.Contains(rootPage) && !ordered.Contains(rootPage)) ordered.Add(rootPage);
            // 固定到头部 的会话：按记录顺序紧跟固定视图页，落在上面的才算（键对不上的记录先跳过）
            foreach (var key in PinnedKeys)
            {
                var page = pages.FirstOrDefault(p => !ordered.Contains(p)
                    && string.Equals(SavedKey(p.Tag), key, StringComparison.OrdinalIgnoreCase));
                if (page != null) ordered.Add(page);
            }
            ordered.AddRange(pages.Where(p => !ordered.Contains(p)));
            if (ordered.SequenceEqual(pages)) return;

            // 只换位置，不增删：InsertAntRemove 不动 Controls（Add/Remove 会重新挂控件）
            var selected = _tabs.SelectedTab;
            for (int i = 0; i < ordered.Count; i++)
                if (_tabs.Pages.IndexOf(ordered[i]) != i) _tabs.Pages.InsertAntRemove(i, ordered[i]);
            if (selected != null && _tabs.Pages.Contains(selected)) _tabs.SelectTab(selected);
        }

        /// <summary>排队到本轮消息循环之后再重排（AntdUI 在 MouseUp 里还要自己做 DragOrder 换位，别在它处理集合时异步改）。</summary>
        private void ScheduleTabOrder()
        {
            if (_closing) return;
            if (IsHandleCreated) BeginInvoke(new Action(NormalizeTabOrder));
            else NormalizeTabOrder();
        }

        /// <summary>「固定到头部」的会话键（w|会话id / l|工作区|Loop会话id），顺序即页签顺序。</summary>
        private List<string> PinnedKeys => _settings.PinnedTabs ??= [];

        /// <summary>拆固定键：w|会话id → ("w","",id)、l|工作区|Loop会话id → ("l",工作区,id)；认不出的返回空串。</summary>
        internal static (string Kind, string Workspace, string Id) ParsePinnedKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return ("", "", "");
            if (key.StartsWith("w|", StringComparison.Ordinal)) return ("w", "", key[2..]);
            if (key.StartsWith("l|", StringComparison.Ordinal))
            {
                var parts = key[2..].Split('|', 2);
                if (parts.Length == 2) return ("l", parts[0], parts[1]);
            }
            return ("", "", "");
        }

        /// <summary>
        /// 摘掉一段固定记录并落盘。剔除 0 条时不动设置（关闭页签是高频动作，别每次都写盘）。
        /// </summary>
        private void ForgetPinnedWhere(Func<string, bool> match)
        {
            var read = SettingsMan.Read(SettingsScope.Global);
            if (!read.Ok)
            {
                AppLog.Warn("保存固定页签失败：" + read.Error);
                return;
            }
            var keys = new List<string>(read.Value.Values.PinnedTabs ?? []);
            if (keys.Count == 0 || keys.RemoveAll(key => match(key)) == 0) return;
            var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch()
                .ReplaceCollection("PinnedTabs", keys, read.Value.Revision));
            if (!result.Ok) AppLog.Warn("保存固定页签失败：" + result.Error);
        }

        /// <summary>
        /// 会话被真正删掉（删会话 / 删项目）时摘掉它的固定记录。
        /// 注意：只关页签不摘——会话还在，固定是会话属性，重开该页时它本来就该回到头部。
        /// </summary>
        private void ForgetPinned(object owner)
        {
            var (kind, _, id) = ParsePinnedKey(SavedKey(owner));
            if (kind.Length == 0) return;
            ForgetPinnedWhere(key =>
            {
                var parsed = ParsePinnedKey(key);
                return parsed.Kind == kind && string.Equals(parsed.Id, id, StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>删掉一个 Loop 会话的固定记录：工作区按 Same 比（保存时的写法可能与调用方不同）。</summary>
        private void ForgetLoopPinned(string workspace, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(sessionId)) return;
            ForgetPinnedWhere(key =>
            {
                var parsed = ParsePinnedKey(key);
                return parsed.Kind == "l" && Paths.Same(parsed.Workspace, workspace)
                    && string.Equals(parsed.Id, sessionId, StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>
        /// 启动时修剪陈旧固定记录：键指向的会话 / Loop 会话已经不存在（删过项目、清过 chats、认不出的老格式）
        /// 就摘掉。会话还在、只是当前没开页的键要保留——固定是会话属性，不是页签属性，页签回来它还得在头部。
        /// </summary>
        private void PrunePinnedKeys()
        {
            var keys = _settings.PinnedTabs;
            if (keys == null || keys.Count == 0) return;
            // 存在性以落盘索引为准，不看 _sessions：工作区暂时连不上（网络盘）时不至于把固定记录清掉
            var sessions = new HashSet<string>(
                ChatStore.SavedSessions().Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            var loops = LoopIndex.List().Where(l => !string.IsNullOrWhiteSpace(l.Workspace)).ToList();
            ForgetPinnedWhere(key =>
            {
                var parsed = ParsePinnedKey(key);
                return parsed.Kind switch
                {
                    "w" => !sessions.Contains(parsed.Id),
                    "l" => !loops.Any(l => Paths.Same(l.Workspace, parsed.Workspace)
                        && string.Equals(l.SessionId, parsed.Id, StringComparison.OrdinalIgnoreCase)),
                    _ => true
                };
            });
        }

        /// <summary>某个页签是否属于「固定到头部」的会话（视图页与「会话」页不算）。</summary>
        private bool IsPinnedTab(AntdUI.TabPage page)
        {
            if (page == null || !IsSessionTab(page)) return false;
            string key = SavedKey(page.Tag);
            if (key.Length == 0) return false;
            return PinnedKeys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>页头底色加深的页签：固定在头部的视图页（表格/关系/通用平铺）与「固定到头部」的会话页。</summary>
        private bool IsPinnedHeader(AntdUI.TabPage page)
            => page.Tag is SessionGrid or SessionGraphView
               || page.Tag is TiledView tiled && !tiled.IsCollab
               || IsPinnedTab(page);

        /// <summary>
        /// 会话页签「固定到头部」/「解除固定」：固定的排在固定视图页右侧（见 NormalizeTabOrder），
        /// 取消固定就回到普通区。落盘跟着 PinnedTabs 走，重启后仍在头部。
        /// </summary>
        private void TogglePinnedTab(AntdUI.TabPage page)
        {
            if (page == null || !IsSessionTab(page)) return;
            string key = SavedKey(page.Tag);
            if (key.Length == 0) return;
            var read = SettingsMan.Read(SettingsScope.Global);
            if (!read.Ok)
            {
                AppLog.Warn("保存固定页签失败：" + read.Error);
                return;
            }
            var keys = new List<string>(read.Value.Values.PinnedTabs ?? []);
            int at = keys.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            bool pinned;
            if (at >= 0)
            {
                keys.RemoveAt(at);
                pinned = false;
            }
            else
            {
                keys.Add(key);
                pinned = true;
            }
            var saved = SettingsMan.Update(SettingsScope.Global, new SettingsPatch()
                .ReplaceCollection("PinnedTabs", keys, read.Value.Revision));
            if (!saved.Ok) AppLog.Warn("保存固定页签失败：" + saved.Error);
            NormalizeTabOrder();
            InvalidateTabHeader();
            RefreshOverview();
            AppNotify.info(this, "OpenLoop",
                Localization.T(pinned ? "已固定到头部" : "已解除固定"), AntdUI.TAlignFrom.TR, null, 2000);
        }

        /// <summary>Ctrl+1：切到「平铺视图」；还没这一页就按菜单同一条路建一个。</summary>
        private void ActivateTiledView()
        {
            SetSidebarView(false);
            var existing = TiledPages().FirstOrDefault(p => !((TiledView)p.Tag).IsCollab);
            if (existing != null)
            {
                if (_tabs.SelectedTab != existing) _tabs.SelectTab(existing);
                return;
            }
            // 通用平铺页整页拖出成独立窗口时不在标签栏里：直接把那个窗口拉到前面
            foreach (var (owner, form) in _floatingWindows)
                if (owner is TiledView { IsCollab: false } && !form.IsDisposed)
                {
                    WindowFocus.ShowOrActivate(form, this);
                    return;
                }
            OpenTiledView();
        }

        /// <summary>
        /// Ctrl+`：切到「会话」页（隐藏快捷键，菜单里不显示）；Ctrl+1/2/3 = 表格视图 / 关系视图 / 平铺视图。
        /// 输入框里的这些组合不上报，会一路冒泡到这里。
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.Oem3:
                    SelectOverview();
                    return true;
                case Keys.Control | Keys.D1: OpenSessionGrid(); return true;
                case Keys.Control | Keys.D2: OpenSessionGraph(); return true;
                case Keys.Control | Keys.D3: ActivateTiledView(); return true;
                case Keys.Control | Keys.D0: ToggleSidebarView(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OnSessionStateChanged(Session session)
        {
            if (session == null) return;
            // 有新活动就浮到列表顶部（启动时的状态校正也会走到这里，代价只是多刷新一次）
            session.LastActiveAt = DateTime.Now;
            if (session.Page != null)
                UpdateTabIcon(session.Page);
            UpdateTabText(session);
            RefreshOverview();
        }

        private void OnSessionTitleChanged(Session session)
        {
            UpdateTabText(session);
            ChatStore.Touch(session.Workspace, session.Id, session.CustomTitle);
            global::OpenLoop.Service.Web.SessionBoard.TitleChanged(
                global::OpenLoop.Core.Agent.AgentIdentity.IdFor("A", session.Id), session.CustomTitle, remote: true);
            RefreshOverview();
        }

        /// <summary>
        /// 旁路跑完/关窗：结果落进会话历史（标题硬标「旁路」，会话列表/历史里找得到、可继续对话），
        /// 但**不打开标签页**——旁路结果就留在所属会话右侧栏的「旁路」页里，用户要翻再去会话历史点开。
        /// </summary>
        private string OnSideWorkEvicted(string workspace, IReadOnlyList<ChatTurn> turns,
            string model = null, string effort = null, string sourceId = null)
        {
            if (turns == null || turns.Count == 0) return null;
            // OpenLoop 自身工作区的旁路属于 Loop（它才是 OpenLoop 的 Worker）：落成 Loop 会话
            if (Paths.Same(workspace, global::OpenLoop.Service.Source.LoopScope.SessionWorkspace))
            {
                return EvictSideWorkToLoop(workspace, turns, model, effort, sourceId);
            }
            int steps = turns[^1].ToolStepCount;
            if (_closing)
            {
                // 关窗时只落盘，不建视图、不再请求模型；标题写「旁路」让重启后能认出旁路会话
                string id = Guid.NewGuid().ToString("N")[..8];
                ChatStore.Save(workspace, turns, id, model, effort);
                ChatStore.Touch(workspace, id, Localization.T("旁路"), steps, manual: true);
                LinkSession(id, "worker", workspace,
                    sourceId, "worker", workspace, SessionLineage.Btw);
                return id;
            }
            // 只登记元数据（会话列表/历史里一行），不挂标签页：页面在用户点开时才由 EnsureView 按需建
            var session = CreateSession(workspace, steps: steps, isSideWork: true, titleManual: true);
            ChatStore.Save(workspace, turns, session.Id, model, effort);
            ChatStore.Touch(workspace, session.Id, Localization.T("旁路"), steps, manual: true);
            LinkSession(session.Id, "worker", session.Workspace,
                sourceId, "worker", workspace, SessionLineage.Btw);
            RefreshOverview();
            return session.Id;
        }

        /// <summary>标题以「旁路」开头 = 旁路跑完落成的会话（恢复/同步时都要按旁路会话登记，图标与标题才一致）。</summary>
        private static bool IsSideWorkTitle(string title)
            => title?.StartsWith(Localization.T("旁路"), StringComparison.Ordinal) == true;

        /// <summary>
        /// OpenLoop 自身工作区的旁路落成 Loop 会话（Loop 才是 OpenLoop 的 Worker）：
        /// 历史写进 LoopIndex，[Loop] 列表里找得到，用户点开时才建视图、可继续对话——不主动开标签页。
        /// </summary>
        private string EvictSideWorkToLoop(string workspace, IReadOnlyList<ChatTurn> turns,
            string model, string effort, string sourceId)
        {
            string target = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(target)) return null;
            string id = AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]);
            ChatStore.Save(target, turns.Select(CloneTurn).ToList(), id, model, effort);
            LoopIndex.Rename(target, id, Localization.T("旁路"), seed: true);
            string role = _loops.Values.Any(l => string.Equals(l.View?.SessionId, sourceId, StringComparison.Ordinal))
                ? "loop"
                : "worker";
            LinkSession(id, "loop", target, sourceId, role, workspace, SessionLineage.Btw);
            // [Loop] 列表立刻出现这一条（不建标签页，用户点开时才建视图）
            if (!_closing) RefreshOverview();
            return id;
        }

        /// <summary>标签页标题里交给用户编辑的标题主体：自动拼的前缀/后缀一律不在里面。</summary>
        private static string TitleBody(string fullTitle, string prefix, bool sideWork)
        {
            (int Start, int End) = Session.TitleBodyBounds(fullTitle, prefix, sideWork);
            return fullTitle[Start..End].Trim();
        }

        /// <summary>会话标签页标题：标题 + 待答问卷 ● + 后台命令数 + 协作会话数（都可共存）。</summary>
        private static string TabText(Session session)
            => session.Title + Session.TitleTail(session.SurveyPending, session.Waiting, session.CollabWaiting);

        private void UpdateTabText(Session session)
        {
            if (session?.Page == null) return;
            string text = TabText(session);
            if (!string.Equals(session.Page.Text, text, StringComparison.Ordinal)) session.Page.Text = text;
            if (_floatingWindows.TryGetValue(session, out var form) && !form.IsDisposed) form.Text = text;
        }

        private static string BackgroundSig(IReadOnlyList<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> tasks)
            => string.Join("|", tasks.Select(x => (x?.Label ?? "") + "#" + x?.Pid + "#" + x?.TimedOut));

        /// <summary>
        /// 后台命令明细变了（数量/标签/超时态）：推给侧栏「后台」页，并刷新标签后缀与列表徽标。
        /// 时长不在这里驱动——「后台」页按本地时钟自算，快照只带开始时刻。
        /// </summary>
        private void ApplyBackground(Session session, IReadOnlyList<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> tasks)
        {
            tasks ??= [];
            string sig = BackgroundSig(tasks);
            if (string.Equals(session.BackgroundSig, sig, StringComparison.Ordinal)) return;
            session.BackgroundSig = sig;
            session.Background = tasks.ToList();
            session.View?.SetBackgroundTasks(tasks);
            UpdateTabText(session);
            if (session.Page != null) UpdateTabIcon(session.Page);
            RefreshOverview();
        }

        private void ApplyBackground(LoopView view, OpenLoop.Service.Loop.LoopSessionSnapshot brief)
        {
            if (view == null) return;
            var tasks = brief?.BackgroundTasks ?? [];
            string sig = BackgroundSig(tasks);
            int waiting = brief?.Waiting ?? tasks.Count;
            int collab = brief?.CollabWaiting ?? 0;
            // 等待数变了要刷会话列表：[Loop] 页的「等待回调」徽标读 DisplayState，只靠标签页刷新看不到
            bool counts = view.Waiting != waiting || view.CollabWaiting != collab;
            view.Waiting = waiting;
            view.CollabWaiting = collab;
            if (counts) RefreshOverview();
            if (string.Equals(view.BackgroundSig, sig, StringComparison.Ordinal)) return;
            view.BackgroundSig = sig;
            view.SetBackgroundTasks(tasks);
        }

        /// <summary>Loop 标签页标题：会话标题 + 后台命令数 + 协作会话数（与 Worker 侧同一套）。</summary>
        private void UpdateLoopTabText((LoopView View, AntdUI.TabPage Page) entry)
        {
            if (entry.Page == null) return;
            string text = LoopTabText(entry.View.Workspace, entry.View.SessionId)
                + Session.TitleTail(0, entry.View.Waiting, entry.View.CollabWaiting);
            if (!string.Equals(entry.Page.Text, text, StringComparison.Ordinal)) entry.Page.Text = text;
            if (_floatingWindows.TryGetValue(entry.View, out var form) && !form.IsDisposed) form.Text = text;
        }

        /// <summary>
        /// 标签页图标与会话列表的圆点同义：运行中呼吸、正常停止绿色、中断红色、过往（本次启动前）灰色。
        /// Loop / Puppet 用各自的特征图标，运行中同样是呼吸动画。
        /// </summary>
        private void UpdateTabIcon(AntdUI.TabPage page)
        {
            if (page == null) return;
            string svg = page.Tag switch
            {
                Session session => SessionVisuals.Icon(session, false, _tabPulsePhase),
                LoopView loop => SessionVisuals.Icon(loop, false, _tabPulsePhase),
                PuppetView puppet => SessionVisuals.Icon(puppet, false, _tabPulsePhase),
                _ => null
            };
            // 只有图标真的变了才赋值：10Hz 的呼吸节拍里，赋一个相同字符串也会让控件重解析 SVG、整块重绘
            if (svg != null && !string.Equals(page.IconSvg, svg, StringComparison.Ordinal))
                page.IconSvg = svg;
            if (SessionVisuals.IsRunning(page.Tag) && !_tabPulse.Enabled) _tabPulse.Start();
        }

        private static bool IsRunningTab(AntdUI.TabPage page) => SessionVisuals.IsRunning(page?.Tag);

        private void OnTabPulseTick(object sender, EventArgs e)
        {
            _tabPulsePhase++;
            bool any = false;
            foreach (var page in _tabs.Pages)
            {
                if (!IsRunningTab(page)) continue;
                any = true;
                UpdateTabIcon(page);
            }
            // 表格视图状态列图标与 Tab 页同一套 SessionVisuals 与节拍：运行中才跟着呼吸
            if (_grid != null && GridShowing && _grid.HasRunningRow())
            {
                any = true;
                _grid.TickPulse(_tabPulsePhase);
            }
            // 平铺方块没有标签页：页面被收走后没人再刷它的图标，方块头会停在开始那一刻
            // 平铺页不在前台时方块控件都不存在（SetActive 撤掉了），不必刷
            foreach (var page in _tabs.Pages.ToList())
            {
                if (page.Tag is not TiledView tiled || !tiled.IsActive) continue;
                foreach (var item in tiled.Items)
                {
                    if (!IsRunningTab(item.Page)) continue;
                    any = true;
                    UpdateTabIcon(item.Page);
                }
                tiled.RefreshIcons();
            }
            // 侧栏浏览器的「最近会话」状态图标与 Tab 页同相位：运行中的条目跟着呼吸
            if (ActiveExplorer()?.TickPulse(_tabPulsePhase) == true) any = true;
            if (!any) _tabPulse.Stop();
        }

        private void OpenNewSessionTab(string workspace)
        {
            if (_newPage != null)
            {
                if (_newPage.Tag is NewSessionView open) open.SelectProject(workspace ?? "");
                _tabs.SelectTab(_newPage);
                return;
            }

            var view = new NewSessionView { Dock = DockStyle.Fill };
            view.Initialize(() => _settings, ProjectChoices(), workspace ?? "");
            view.Sessions = () => _sessions;
            view.MentionPeers = () => OnUi(() => _loops.Values
                .Select(e => e.View)
                .Where(v => v != null)
                .ToList());
            view.Submit += request =>
            {
                var page = _newPage;
                if (page != null) CloseTab(page);

                var session = CreateSession(request.Workspace);
                ShowSession(session);
                session.View.SetModel(request.Model);
                session.View.SetEffort(request.Effort);
                if (request.Attachments is { Count: > 0 }) session.View.AddAttachments(request.Attachments);
                session.View.ComposerText = request.Text;
                session.View.SendMode("task");
            };

            _newPage = new AntdUI.TabPage
            {
                Text = Localization.T("NewSession"),
                IconSvg = UiIcons.Of(UiIcons.Edit, UiStyle.Muted),
                ReadOnly = false,
                Tag = view,
                Dock = DockStyle.Fill
            };
            _newPage.Controls.Add(view);
            _tabs.Pages.Add(_newPage);
            _tabs.SelectTab(_newPage);
        }

        /// <summary>二级菜单的单选项：当前生效的那一项打勾。</summary>
        private static AntdUI.ContextMenuStripItem Choice(string key, string id, bool selected)
            => new(Localization.T(key)) { ID = id, Checked = selected };

        /// <summary>
        /// 顶栏主菜单：按类别分组（组间分隔线），主题/语言收进二级菜单（当前项打勾），重要操作带图标。
        /// </summary>
        private AntdUI.IContextMenuStripItem[] BuildMainMenu()
        {
            string themeNow = string.IsNullOrWhiteSpace(_settings.Theme) ? "light" : _settings.Theme;
            string langNow = _settings.Language ?? "";
            var theme = new List<AntdUI.IContextMenuStripItem>
            {
                Choice("MenuThemeLight", "theme-light", themeNow == "light"),
                Choice("MenuThemeDark", "theme-dark", themeNow == "dark"),
                Choice("MenuThemeGrayBlue", "theme-grayblue", themeNow == "grayblue")
            };
            var language = new List<AntdUI.IContextMenuStripItem>
            {
                Choice("MenuLanguageAuto", "lang-auto", langNow.Length == 0),
                Choice("MenuLanguageZh", "lang-zh", langNow == "zh"),
                Choice("MenuLanguageEn", "lang-en", langNow == "en")
            };
            return
            [
                new AntdUI.ContextMenuStripItem(Localization.T("MenuNewSession"))
                {
                    ID = "new", IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Text),
                    // Bot 形态：只有一个会话，没有「新建」
                    Enabled = !BotMode
                },
                new AntdUI.ContextMenuStripItem(Localization.T("MenuSessionList"))
                {
                    ID = "list", IconSvg = UiIcons.Of(UiIcons.List, UiStyle.Text),
                    // Bot 形态：没有多会话总览（历史走 /tcf bot，§14.3）
                    Enabled = !BotMode
                },
                new AntdUI.ContextMenuStripItem(Localization.T("MenuNotifications"))
                {
                    ID = "notifications", IconSvg = UiIcons.Of(UiIcons.Bell, UiStyle.Text)
                },
                new AntdUI.ContextMenuStripItem(Localization.T("MenuOpenWeb"))
                {
                    ID = "web", IconSvg = UiIcons.Of(UiIcons.External, UiStyle.Text),
                    Enabled = _webShell != null
                },
                new AntdUI.ContextMenuStripItem(Localization.T("MenuCopyWebUrl"))
                {
                    ID = "weburl", Enabled = _webShell != null
                },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("MenuLoop"))
                {
                    ID = "loop", IconSvg = UiIcons.Of(UiIcons.Loop, UiStyle.Text),
                    // Bot 形态：没有 I，也就没有 Loop 会话
                    Enabled = !BotMode
                },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("MenuTheme"))
                {
                    IconSvg = UiIcons.Of(UiIcons.Theme, UiStyle.Text), Sub = theme.ToArray()
                },
                new AntdUI.ContextMenuStripItem(Localization.T("MenuLanguage"))
                {
                    IconSvg = UiIcons.Of(UiIcons.Language, UiStyle.Text), Sub = language.ToArray()
                },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("MenuSettings"))
                {
                    ID = "settings", IconSvg = UiIcons.Of(UiIcons.Settings, UiStyle.Text)
                },
                new AntdUI.ContextMenuStripItem(Localization.T("MenuImprovePage"))
                {
                    ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text)
                },
                new AntdUI.ContextMenuStripItemDivider(),
                new AntdUI.ContextMenuStripItem(Localization.T("MenuAbout"))
                {
                    ID = "about", IconSvg = UiIcons.Of(UiIcons.Info, UiStyle.Muted)
                },
                new AntdUI.ContextMenuStripItem(Localization.T("MenuExit"))
                {
                    ID = "exit", IconSvg = UiIcons.Of(UiIcons.Exit, UiStyle.Text)
                }
            ];
        }

        private void OnMenuClick(object sender, EventArgs e)
            => AntdUI.ContextMenuStrip.open(_btnMenu, item => OnMenuSelect(item?.ID), BuildMainMenu());

        private void OnMenuSelect(string key)
        {
            if (_menuBusy || string.IsNullOrEmpty(key)) return;
            _menuBusy = true;
            try
            {
                switch (key)
                {
                    case "new": OpenNewSessionTab(""); break;
                    case "list": ShowOverview(); break;
                    case "notifications": NotificationsForm.ShowLog(this); break;
                    case "web": OpenWebShell(); break;
                    case "weburl": CopyWebShellUrl(); break;
                    case "loop": OpenLoop(); break;
                    case "theme-light": ApplyTheme("light"); break;
                    case "theme-dark": ApplyTheme("dark"); break;
                    case "theme-grayblue": ApplyTheme("grayblue"); break;
                    case "lang-auto": ApplyLanguage(""); break;
                    case "lang-zh": ApplyLanguage("zh"); break;
                    case "lang-en": ApplyLanguage("en"); break;
                    case "settings": OpenSettings(); break;
                    case "improve": ImproveCurrentPage(); break;
                    case "about": ShowAbout(); break;
                    case "exit": RequestExit(); break;
                }
            }
            finally
            {
                _menuBusy = false;
            }
        }

        private void OnSettings(object sender, EventArgs e) => OpenSettings();

        /// <summary>顶栏「改进此页」按钮：进入控件拾取模式（再点一次本按钮 = 改进整个当前页）。</summary>
        private void OnImprove(object sender, EventArgs e)
        {
            var page = _tabs.SelectedTab as AntdUI.TabPage;
            if (page == null) return;
            BeginImprovePick(sender as Control ?? _btnImprove, new ImproveTarget("页", page.Text, "主窗体",
                $"{nameof(MainForm)} → AntdUI.Tabs[{_tabs.Pages.IndexOf(page)}] 页签"));
        }

        /// <summary>
        /// 「改进此页」：以用户当前看到的页面/区域为对象，另起一个 Loop 会话。
        /// 启动前先弹框确认并告知用户可向 Agent 描述改进需求；确认后提示词由宿主
        /// 按「宿主提示」落进会话（不冒充用户输入），等待用户录入修订意见。
        /// 会话工作区恒为 OpenLoop 自身工作区（改动落在 OpenLoop 源码树），当前项目只读。
        /// </summary>
        internal void OpenImproveSession(string kind, string name, string owner, string path, string note)
        {
            // 前提：本机要有源码与编译/换版工具链。不满足时提示用户补齐，别起了会话却改不了、也换不了版。
            var env = global::OpenLoop.Service.Source.EnvironmentGuide.Cached;
            string block = global::OpenLoop.Service.Source.EnvironmentGuide.BlockReason(env);
            if (block.Length > 0)
            {
                AntdUI.Modal.open(AntdUI.Modal.config(this,
                    Localization.T("无法改进此页"),
                    Localization.T("当前部署布局不满足改进前提：") + block,
                    AntdUI.TType.Warn));
                return;
            }

            var ask = AntdUI.Modal.config(this, Localization.T("MenuImprovePage"),
                string.Format(Localization.T(
                    "确认要对「{0}」的功能和外观进行改进吗？确认后将开启一个 OpenLoop 工作区会话窗口，可以选择模型后提交改进需求。"), name),
                AntdUI.TType.Info);
            ask.OkText = Localization.T("Start");
            ask.CancelText = Localization.T("SettingsCancel");
            if (AntdUI.Modal.open(ask) != DialogResult.OK) return;

            string workspace = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(workspace))
                workspace = Current?.Workspace ?? _settings.Projects.FirstOrDefault()
                    ?? global::OpenLoop.Service.Runtime.AppPaths.DataRoot;
            var view = EnsureLoop(workspace, select: true, sessionId: "",
                title: Localization.T("改进 ") + DateTime.Now.ToString("HH:mm"), seedTitle: true);
            if (view == null) return;
            // 滞后发送：提示先落进会话历史并在聊天区渲染（不立刻触发模型轮），
            // 用户选好模型发第一条消息时由 I 从历史读出、随该请求一并提交
            view.PostDeferredNotice(UiImprovePrompt(kind, name, owner, path, note));
        }

        /// <summary>
        /// 改进会话「名称」取页头显示的同一份标题：LoopView.Title 是 loops.json 里的裸摘要标题，
        /// I 自动总结之前为空，直接塞进提示词就成了「- 名称：」空行；ComposeTitle 会补工作区名
        /// 并在全空时兜底「新会话」，与用户在该页签上看到的标题一致。
        /// </summary>
        private static string DisplayTitle(LoopView view)
        {
            if (view == null) return Localization.T("新会话");
            string shown = Session.ComposeTitle(view.Workspace, view.Title);
            return string.IsNullOrWhiteSpace(shown) ? Localization.T("新会话") : shown;
        }

        /// <summary>顶栏按钮/菜单「改进此页」：对象 = 当前选中的 Tab 页（或该页内当前可见的会话/面板区域）。</summary>
        private void ImproveCurrentPage()
        {
            var page = _tabs.SelectedTab as AntdUI.TabPage;
            if (page == null) return;
            OpenImproveSession("页", page.Text, "主窗体",
                $"{nameof(MainForm)} → AntdUI.Tabs[{_tabs.Pages.IndexOf(page)}] 页签", "");
        }

        /// <summary>
        /// 「改进此页」两段式入口：先进入控件拾取模式，用户再点目标控件；
        /// 拾取期间再点同一个按钮 = 跳过拾取、直接改进整个页面（<paramref name="page"/> 原样落进会话）。
        /// <paramref name="source"/> 必须是按钮控件本身：拾取层靠它判断「再次点击 = 整页」。
        /// </summary>
        internal void BeginImprovePick(Control source, ImproveTarget page)
        {
            if (source == null || page == null) return;
            ImprovePick.Enter(source, page, target =>
                OpenImproveSession(target.Kind, target.Name, target.Owner, target.Path, target.Note));
        }

        /// <summary>
        /// 落进改进会话的宿主提示：告诉模型本次会话的目标（定位源码并等待修订意见）。
        /// 措辞必须明确要求模型先输出定位正文、再等待用户提需求——实测「不要做任何动作」会让模型空回复收尾（F-54531b3a）。
        /// </summary>
        internal static string UiImprovePrompt(string kind, string name, string owner, string path, string note)
        {
            if (string.IsNullOrWhiteSpace(name)) name = Localization.T("新会话");
            return $"""
            {ImproveHeadline(name)}：请先只读定位并输出下面的界面元素对应的源码位置（文件:行号），然后等待用户提出具体的改进需求；定位未完成前不要空回复收尾。

            - 类型：{kind}
            - 名称：{name.Trim()}
            - 归属：{owner}
            - 界面层次路径：{path}
            {(string.IsNullOrWhiteSpace(note) ? "" : $"- 说明：{note}\n")}
            用户接下来会描述对当前区域的改进意见，请逐条答复并落盘。
            """;
        }

        /// <summary>
        /// 改进提示的首行抬头：「改进此页（页面名）」——折叠成一行时标题只取首行，
        /// 不带页名的话一排改进会话看起来都一样，认不出哪条对应哪个页面。
        /// </summary>
        internal static string ImproveHeadline(string name)
            => string.IsNullOrWhiteSpace(name)
                ? "改进此页"
                : $"改进此页（{name.Trim()}）";

        /// <summary>顶栏铃铛：随时打开通知记录。</summary>
        private void OnNotifications(object sender, EventArgs e) => NotificationsForm.ShowLog(this);

        /// <summary>Puppet 用：与「关于」窗口同一份版本数据（壳 / Worker / Loop）。</summary>
        public string Versions => string.Join(" | ", AboutForm.VersionLines());

        /// <summary>Puppet 用：主菜单的条目文本（含二级菜单，确认「关于」在菜单里）。</summary>
        public string MenuTexts
        {
            get
            {
                var names = new List<string>();
                foreach (var item in BuildMainMenu())
                {
                    if (item is not AntdUI.ContextMenuStripItem entry) continue;
                    names.Add(entry.Text ?? "");
                    if (entry.Sub == null) continue;
                    foreach (var sub in entry.Sub)
                        if (sub is AntdUI.ContextMenuStripItem child) names.Add(child.Text ?? "");
                }
                return string.Join(",", names);
            }
        }

        private void ShowAbout()
        {
            AboutForm dialog;
            try
            {
                dialog = new AboutForm();
            }
            catch (Exception ex)
            {
                AppLog.Error("打开关于窗口失败", ex);
                AppNotify.error(this, Localization.T("MenuAbout"),
                    Localization.T("AboutOpenFailed") + ex.Message, AntdUI.TAlignFrom.TR, null, 6);
                return;
            }
            bool restart;
            using (dialog)
            {
                dialog.ShowDialog(this);
                restart = dialog.RollbackRestartRequested;
                // 「拖最新原仓源码并迭代」：源码刚对齐官方最新，接着摊开迭代窗口让用户确认换版
                if (dialog.PullLatestRequested) _ = ShowIterationAsync(null);
            }
            // 「退回上一个版本并重启」：A/I 已退回并重启，壳跟着重启一次；
            // 重启被拒（壳里有活在跑）时版本已是退回后的，只把原因说清楚
            if (!restart) return;
            var result = RestartShell();
            if (!result.Ok)
                AppNotify.warn(this, Localization.T("退回上一个版本并重启"),
                    Localization.T("已退回上一版本，但重启未执行：") + result.Message,
                    AntdUI.TAlignFrom.TR, null, 6);
        }

        private void ApplyLanguage(string language)
        {
            if (BotMode) return;
            var result = WriteSettings(new SettingsPatch().SetScalar("Language", language));
            if (!result.Ok) AppLog.Warn("保存语言失败：" + result.Error);
            AppNotify.info(this, "Language", Localization.T("LanguageChanged"), AntdUI.TAlignFrom.TR, null, 3);
        }

        private void ApplyTheme(string theme)
        {
            if (BotMode) return;
            string current = string.IsNullOrWhiteSpace(_settings.Theme) ? "light" : _settings.Theme;
            if (string.Equals(current, theme, StringComparison.OrdinalIgnoreCase))
            {
                AppNotify.info(this, Localization.T("主题"), Localization.T("当前已是该主题。"), AntdUI.TAlignFrom.TR, null, 2);
                return;
            }
            var result = WriteSettings(new SettingsPatch().SetScalar("Theme", theme));
            if (!result.Ok) AppLog.Warn("保存主题失败：" + result.Error);
            RestartForUiSetting();
        }

        /// <summary>
        /// 配色/字体/语言只在启动时应用（Program.cs:35-37）：保存后走壳交接重启生效，
        /// A/I 与正在跑的 Worker 会话不动；壳自己进程里有活或目标编辑未保存时拒绝并提示。
        /// </summary>
        private void RestartForUiSetting()
        {
            var restart = RestartShell();
            if (restart.Ok)
                AppNotify.success(this, Localization.T("界面设置"), Localization.T("已保存，正在重启 OpenLoop 生效（A/I 与会话保持运行）。"), AntdUI.TAlignFrom.TR, null, 3);
            else
                AppNotify.warn(this, Localization.T("界面设置"), Localization.T("已保存，稍后重启 OpenLoop 生效。") + "\n" + restart.Message, AntdUI.TAlignFrom.TR, null, 6);
        }

        /// <summary>非模态设置窗只有一份：重复点菜单时把已打开的那份提前。</summary>
        private SettingsForm _settingsForm;

        private void OpenSettings()
        {
            if (_settingsForm is { IsDisposed: false })
            {
                WindowFocus.ShowOrActivate(_settingsForm, this);
                return;
            }

            SettingsForm dialog;
            try
            {
                string currentWorkspace = Current?.Workspace ?? _lastSession?.Workspace ?? _settings.Projects.FirstOrDefault() ?? "";
                var options = new List<StatsSessionOption>();
                // 只列当前标签栏/平铺视图里可见的会话（不论是否在运行）：统计下拉跟着可见页走，关掉的会话不占位
                foreach (var s in _sessions)
                    if (!string.IsNullOrWhiteSpace(s.Workspace) && s.Page != null
                        && (_tabs.Pages.Contains(s.Page) || InTiled(s)))
                        options.Add(new StatsSessionOption(s.Title, s.Workspace));
                foreach (var entry in _loops.Values)
                    if (entry.View != null && !string.IsNullOrWhiteSpace(entry.View.Workspace) && entry.Page != null
                        && (_tabs.Pages.Contains(entry.Page) || InTiled(entry.View)))
                        options.Add(new StatsSessionOption(
                            LoopCollabHost.PlainTitle(entry.View) + " · " + entry.View.SessionId,
                            entry.View.Workspace));
                dialog = new SettingsForm(_settings, currentWorkspace, options,
                    workspaceOnly: BotMode && !string.IsNullOrWhiteSpace(BotWorkspace));
            }
            catch (Exception ex)
            {
                AppLog.Error("打开设置失败", ex);
                AppNotify.error(this, Localization.T("设置失败"), ex.Message, AntdUI.TAlignFrom.TR, null, 6);
                return;
            }

            _settingsForm = dialog;
            // 非模态：保存/取消都由窗口自己 Close，宿主在事件里做原来 ShowDialog 之后的事
            dialog.Saved += form => ApplySettings(form);
            dialog.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_settingsForm, dialog)) _settingsForm = null;
                // 「让 AI 帮我配置」：窗口按取消关闭，关掉后再起 Loop 会话（用户才看得到它）
                string page = dialog.AiConfigPage;
                // 非模态窗口不会自己释放：关完之后统一处置（延后一拍，别在自己关闭的事件里释放）
                try
                {
                    BeginInvoke(() =>
                    {
                        dialog.Dispose();
                        if (!string.IsNullOrWhiteSpace(page)) OpenSettingsAssistant(page);
                    });
                }
                catch (Exception ex)
                {
                    // 壳正在退出（句柄已拆）：窗口随进程一起走，不必再处置
                    AppLog.Warn("设置窗关闭后处置失败：" + ex.Message);
                }
            };
            dialog.Show(this);
        }

        /// <summary>写全局设置：只发补丁里的字段；成功后由 Changed 刷新只读快照 _settings。</summary>
        private SettingsResult<SettingsSnapshot> WriteSettings(SettingsPatch patch)
            => SettingsMan.Update(SettingsScope.Global, patch);

        /// <summary>历史遗留的「工作区默认值」只活在内存里，重读快照时保留它。</summary>
        private void ReloadSettings()
        {
            try
            {
                string workspace = _settings?.Workspace;
                var fresh = BotMode && !string.IsNullOrWhiteSpace(BotWorkspace)
                    ? AppSettings.For(BotWorkspace)
                    : AppSettings.Load();
                if (fresh == null) return;
                if (string.IsNullOrWhiteSpace(fresh.Workspace) && !string.IsNullOrWhiteSpace(workspace))
                    fresh.Workspace = workspace;
                _settings = fresh;
            }
            catch (Exception ex)
            {
                AppLog.Warn("刷新设置快照失败：" + ex.Message);
            }
        }

        private void OnSettingsChanged(SettingsScope scope)
        {
            try
            {
                if (IsDisposed) return;
                if (InvokeRequired)
                {
                    if (IsHandleCreated) BeginInvoke(new Action(() => OnSettingsChanged(scope)));
                    return;
                }
                if (BotMode && !string.IsNullOrWhiteSpace(BotWorkspace))
                {
                    if (scope.Kind == SettingsScopeKind.Global || scope == SettingsScope.ForWorkspace(BotWorkspace))
                        ReloadSettings();
                    return;
                }
                if (scope.Kind == SettingsScopeKind.Global) ReloadSettings();
            }
            catch (Exception ex)
            {
                AppLog.Warn("刷新设置快照失败：" + ex.Message);
            }
        }

        /// <summary>设置窗点了「保存」：把差量补丁落到对应作用域并刷新依赖它的东西（原 ShowDialog 之后的全部逻辑）。</summary>
        private void ApplySettings(SettingsForm dialog)
        {
            string themeBefore = _settings.Theme;
            string fontBefore = string.IsNullOrWhiteSpace(_settings.UiFontScale) ? "default" : _settings.UiFontScale;
            string langBefore = _settings.Language;
            bool bot = BotMode && !string.IsNullOrWhiteSpace(BotWorkspace);
            var scope = bot ? SettingsScope.ForWorkspace(BotWorkspace) : SettingsScope.Global;
            var patch = dialog.Patch ?? new SettingsPatch();
            SettingsResult<SettingsSnapshot> applied;
            try
            {
                applied = patch.IsEmpty ? SettingsMan.Read(scope) : SettingsMan.Update(scope, patch);
            }
            catch (Exception ex)
            {
                applied = SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.IoError, ex.Message);
            }
            if (!applied.Ok)
            {
                AppLog.Error("保存设置失败：" + applied.Error);
                AppNotify.error(this, Localization.T("保存失败"), applied.Error, AntdUI.TAlignFrom.TR, null, 4);
                return;
            }
            ReloadSettings();
            ChatFlow.ChatFlowControl.MarkdownMaxChars = _settings.MarkdownMaxChars;
            ChatFlow.ChatFlowControl.MarkdownEnabled = _settings.MarkdownEnabled;
            RefreshNarrowMode();
            ModelCatalog.Set(ModelCatalog.All.ToList());
            AppNotify.success(this, Localization.T("设置已保存"), Localization.T("配置写入本地。"),
                AntdUI.TAlignFrom.TR, null, 2);
            if (bot) return;
            // 刚在设置页改过模型：重新辨认决策模型（已明确类型的会跳过）
            _ = DecisionEngine.DetectAsync(_settings, force: true);
            bool themeChanged = !string.Equals(
                string.IsNullOrWhiteSpace(themeBefore) ? "light" : themeBefore,
                string.IsNullOrWhiteSpace(_settings.Theme) ? "light" : _settings.Theme,
                StringComparison.OrdinalIgnoreCase);
            string fontAfter = string.IsNullOrWhiteSpace(_settings.UiFontScale) ? "default" : _settings.UiFontScale;
            bool fontChanged = !string.Equals(fontBefore, fontAfter, StringComparison.OrdinalIgnoreCase);
            bool langChanged = !string.Equals(langBefore ?? "", _settings.Language ?? "", StringComparison.OrdinalIgnoreCase);
            if (themeChanged || fontChanged || langChanged) RestartForUiSetting();
        }

        /// <summary>
        /// 设置页「让 AI 帮我配置」：另起一个 Loop 会话，按当前配置页引导用户补参数，
        /// 再由 Loop 用 Puppet 动作（SetSetting / ConfigureProvider）写回并复核。
        /// </summary>
        private void OpenSettingsAssistant(string page)
        {
            // Loop 会话的工作区永远是 OpenLoop 自身工作区；当前项目只读，不当作配置会话的工作区
            string workspace = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(workspace))
                workspace = Current?.Workspace ?? _settings.Projects.FirstOrDefault()
                    ?? global::OpenLoop.Service.Runtime.AppPaths.DataRoot;
            var view = EnsureLoop(workspace, select: true, sessionId: "",
                title: Localization.T("配置 ") + DateTime.Now.ToString("HH:mm"), seedTitle: true);
            view?.Post(SettingsPrompt(page), "host");
        }

        /// <summary>
        /// Harness 配置窗体的「让Agent辅助我配置」：按会话角色起同角色的会话（Worker 页起 Worker、Loop 页起 Loop），
        /// 但 OpenLoop 自身工作区的激活集归 Loop（Agent 辅助配置就是面向 OpenLoop 工作区的），不看来源会话角色。
        /// 按当前页先把现状讲清，再逐项问、逐项改（改的是本工作区激活集）。
        /// </summary>
        private void OpenHarnessAssistant(string workspace, string page, bool worker = false)
        {
            string target = string.IsNullOrWhiteSpace(workspace)
                ? (_settings.Projects.FirstOrDefault() ?? "")
                : workspace;
            if (string.IsNullOrWhiteSpace(target)) return;

            string title = Localization.T("HarnessConfigPrompt") + " " + DateTime.Now.ToString("HH:mm");
            string prompt = HarnessPrompt(page, target);
            if (worker && !Paths.Same(target, global::OpenLoop.Service.Source.LoopScope.SourceRoot))
            {
                OpenWorkerSession(target, title, null, null, prompt);
                return;
            }

            // Loop 会话的工作区永远是 OpenLoop 自身工作区；被配置的那个工作区写进 prompt
            //（HarnessPrompt 里带绝对路径），同时作为只读来源登记
            string host = global::OpenLoop.Service.Source.LoopScope.SessionWorkspace;
            if (string.IsNullOrWhiteSpace(host)) return;
            var view = EnsureLoop(host, select: true, sessionId: "", title: title, seedTitle: true,
                sourceWorkspace: target);
            view?.Post(prompt, "host");
        }

        private static string HarnessPrompt(string page, string workspace) => $"""
            用户在工作区 Harness 配置窗体里点了「让Agent辅助我配置」，现在停在「{page}」页，工作区是 {workspace}。

            做法：
            1. 先读现状：Puppet(target="shell", action=get, instance={PuppetHost.InstanceName}, path=HarnessSummary)，用两三行说明这一页现在有什么、缺什么，不要复述整份清单。
            2. 一次只问一个必要参数，给出可选项与默认值。用户没说的不要编造。
            3. 用户答复后自己动手改，不要直接编辑 .openloop/ledger.jsonl（账本归 I 写，手改会让激活记录与特征对不上）：
               - 列表：Puppet(target="shell", action=invoke, instance={PuppetHost.InstanceName}, method=ListHarnessObjects, args=["{workspace}","skill|rule|limit|guard"])。
               - 改一件：method=SetHarnessObject，args=[工作区, 类, id, 动作, 参数文本]；
                 动作是 enable / disable / params（参数文本形如 "max=2, enabled=true"）/ default（参数回默认值）。
               - 整类回默认：method=ResetHarnessObjects，args=[工作区, 类]。
            4. 改完再读一次列表与 HarnessSummary，把实际生效的值告诉用户；用户要回退就用 Harness 页的「回滚上一版」。
            5. 规则正文与提示词文本只能由用户确认后再写：拿不准就问，不要猜。
            """;

        private static string SettingsPrompt(string page) => $"""
            用户点了设置页的「让 AI 帮我配置」，现在停在「{page}」页。

            做法：
            1. 先读现状：Puppet(target="shell", action=get, instance={PuppetHost.InstanceName}, path=SettingsSummary)，用两三行说明本页现状与缺什么，不要复述整份配置。
            2. 一次只问一个必要参数，给出候选与默认值。用户没说的不要编造，尤其密钥、接口地址、模型 id。
            3. 用户答复后自己动手改，不要直接改 settings.json（运行中的壳不会重新读取）：
               - 开关与下拉：Puppet(target="shell", action=invoke, instance={PuppetHost.InstanceName}, method=SetSetting, args=["字段名","新值"])，字段名用 SettingsSummary 里的名字。
               - 提供商与模型：method=ConfigureProvider，args=["名称","接口地址","kind","模型1,模型2","密钥"]；密钥只在用户明确给出时填，没有就传空字符串（表示沿用已保存的）。
               - 「完全许可」「自动审批」「工作区外访问」会放宽安全边界，必须逐项拿到用户明确同意才改。
            4. 改完再读一次 SettingsSummary，把实际生效的值告诉用户。主题与语言要重启 OpenLoop 才生效；模型要用户点设置页的「测试连接」或发一条消息验证。
            5. 技能页的启用/停用/安装只能由用户点按钮，你负责说清该动哪个（技能名与来源），用户改完请他确认。
            拿不准就问，不要猜。
            """;

        /// <summary>
        /// B 面：本工作区 Harness 激活集的摘要（配置页的「让Agent辅助我配置」先读它）。
        /// 只报每类启用件数与当前版本，不复述整份清单。
        /// </summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string HarnessSummary
        {
            get
            {
                string workspace = Current?.Workspace ?? _lastSession?.Workspace
                    ?? _settings.Projects.FirstOrDefault() ?? "";
                if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
                    return "没有工作区";
                try
                {
                    var ledger = global::OpenLoop.Core.Store.Ledger.Open(workspace);
                    var current = ledger.Current;
                    var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                    var active = (current?.Features ?? [])
                        .Where(r => r != null)
                        .GroupBy(r => features.TryGetValue(r.Id, out var f)
                            ? f.Kind
                            : global::OpenLoop.Core.Store.HarnessObjects.KindOfSeedId(r.Id))
                        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
                    var lines = new List<string>
                    {
                        "Workspace=" + workspace,
                        "HarnessMode=" + global::OpenLoop.Core.Store.HarnessMode.Get(workspace),
                        "ActivationVersion=v" + (current?.Version ?? 0)
                    };
                    foreach (string kind in global::OpenLoop.Core.Store.HarnessObjects.Kinds)
                        lines.Add($"{kind}={active.GetValueOrDefault(kind)} 启用 / " +
                            $"{features.Values.Count(f => f.Kind == kind)} 登记");
                    return string.Join("\n", lines);
                }
                catch (Exception ex)
                {
                    return "读取 Harness 失败：" + ex.Message;
                }
            }
        }

        /// <summary>Puppet：列某一类 Harness 对象（kind = skill / rule / limit / guard / hook / mcp）。</summary>
        [PuppetAction(Desc = "列本工作区某一类 Harness 对象：kind = skill / rule / limit / guard / hook / mcp")]
        public OperationResult ListHarnessObjects(string workspace, string kind)
        {
            string ws = ResolveWorkspace(workspace);
            if (!Directory.Exists(ws)) return OperationResult.Failure("工作区不存在：" + ws);
            try
            {
                using var loop = new global::OpenLoop.Service.Web.LoopApiClient();
                var items = loop.ListObjects(ws, kind);
                string text = string.Join("\n", items.Select(item =>
                    $"{item.Id} | {item.Name} | {(item.Active ? "启用" : "停用")} | " +
                    (item.ParamsText.Length == 0 ? "无参数" : item.ParamsText) +
                    (!item.Active && item.Text.Length > 0 ? " | " + item.Text : "")));
                return OperationResult.Success(text.Length == 0 ? "这一类没有对象" : text);
            }
            catch (Exception ex)
            {
                return OperationResult.Failure(ex.Message);
            }
        }

        /// <summary>Puppet：改一件 Harness 对象（enable / disable / params / default）。</summary>
        [PuppetAction(Desc = "改一件 Harness 对象：action = enable / disable / params / default（参数回默认值）")]
        public OperationResult SetHarnessObject(string workspace, string kind, string id, string action, string parameters = null)
        {
            string ws = ResolveWorkspace(workspace);
            if (!Directory.Exists(ws)) return OperationResult.Failure("工作区不存在：" + ws);
            try
            {
                using var loop = new global::OpenLoop.Service.Web.LoopApiClient();
                string version = loop.SetObject(ws, kind, id, action, parameters);
                return OperationResult.Success($"已生效：新激活版本 v{version}");
            }
            catch (Exception ex)
            {
                return OperationResult.Failure(ex.Message);
            }
        }

        /// <summary>Puppet：把某一类整体恢复成出厂默认（技能没有默认值）。</summary>
        [PuppetAction(Desc = "把某一类 Harness 对象整体恢复成出厂默认：kind = rule / limit / guard")]
        public OperationResult ResetHarnessObjects(string workspace, string kind)
        {
            string ws = ResolveWorkspace(workspace);
            if (!Directory.Exists(ws)) return OperationResult.Failure("工作区不存在：" + ws);
            try
            {
                using var loop = new global::OpenLoop.Service.Web.LoopApiClient();
                string version = loop.SetObject(ws, kind, "", "reset", null);
                return OperationResult.Success($"已恢复默认：新激活版本 v{version}");
            }
            catch (Exception ex)
            {
                return OperationResult.Failure(ex.Message);
            }
        }

        /// <summary>空工作区就是当前会话的工作区（界面里的调用不传）。</summary>
        private string ResolveWorkspace(string workspace)
        {
            if (!string.IsNullOrWhiteSpace(workspace)) return workspace.Trim();
            return Current?.Workspace ?? _lastSession?.Workspace ?? "";
        }

        /// <summary>B 面：当前设置摘要（密钥只报是否已设置），AI 配置页先读它。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SettingsSummary
        {
            get
            {
                var lines = new List<string>
                {
                    "Language=" + (_settings.Language ?? ""),
                    "Theme=" + (_settings.Theme ?? ""),
                    "FullAccess=" + _settings.FullAccess,
                    "AutoApprove=" + _settings.AutoApprove,
                    "AllowOutsideWorkspace=" + _settings.AllowOutsideWorkspace,
                    "WebFetchMode=" + (_settings.WebFetchMode ?? ""),
                    "UseAgentsMd=" + _settings.UseAgentsMd,
                    "ThinkingExpandedByDefault=" + _settings.ThinkingExpandedByDefault,
                    "StreamStyle=" + (_settings.StreamStyle ?? ""),
                    "MarkdownEnabled=" + _settings.MarkdownEnabled,
                    "WideMode=" + _settings.WideMode,
                    "AutoEvolve=" + _settings.AutoEvolve,
                    "AutoIterate=" + _settings.AutoIterate
                };
                foreach (var provider in _settings.Providers ?? [])
                    lines.Add($"Provider={provider.Name} kind={provider.Kind} url={provider.BaseUrl} " +
                        $"key={(string.IsNullOrEmpty(provider.KeyProtected) ? "未设置" : "已设置")} " +
                        $"models=[{string.Join(", ", provider.Models ?? [])}]");
                lines.Add($"当前生效模型={_settings.Model} 接口={_settings.BaseUrl}");
                return string.Join("\n", lines);
            }
        }

        [PuppetAction(Desc = "改一个设置项：key 取 SettingsSummary 里的字段名，value 为新值")]
        public OperationResult SetSetting(string key, string value)
        {
            if (BotMode) return OperationResult.Failure("Bot 形态不写全局设置，请在正式壳修改");
            string k = (key ?? "").Trim();
            string v = (value ?? "").Trim();
            bool flag = string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) || v == "1";
            string field;
            object newValue;
            switch (k)
            {
                case "Language":
                    if (v is not ("" or "zh" or "en")) return OperationResult.Failure("Language 只能是空（跟随系统）、zh 或 en");
                    field = "Language"; newValue = v; break;
                case "Theme":
                    if (v is not ("light" or "dark" or "grayblue")) return OperationResult.Failure("Theme 只能是 light / dark / grayblue");
                    field = "Theme"; newValue = v; break;
                case "WebFetchMode":
                    if (v is not ("allow" or "ask" or "off")) return OperationResult.Failure("WebFetchMode 只能是 allow / ask / off");
                    field = "WebFetchMode"; newValue = v; break;
                case "StreamStyle":
                    if (v is not ("round" or "step" or "step-tools"))
                        return OperationResult.Failure("StreamStyle 只能是 round / step / step-tools");
                    field = "StreamStyle"; newValue = v; break;
                case "FullAccess": field = "FullAccess"; newValue = flag; break;
                case "AutoApprove": field = "AutoApprove"; newValue = flag; break;
                case "AllowOutsideWorkspace": field = "AllowOutsideWorkspace"; newValue = flag; break;
                case "UseAgentsMd": field = "UseAgentsMd"; newValue = flag; break;
                case "ThinkingExpandedByDefault": field = "ThinkingExpandedByDefault"; newValue = flag; break;
                case "MarkdownEnabled": field = "MarkdownEnabled"; newValue = flag; break;
                case "NarrowMode": field = "WideMode"; newValue = !flag; break;   // 旧键保留：NarrowMode=true 仍表示收窄
                case "WideMode": field = "WideMode"; newValue = flag; break;
                case "AutoEvolve": field = "AutoEvolve"; newValue = flag; break;
                case "AutoIterate": field = "AutoIterate"; newValue = flag; break;
                default:
                    return OperationResult.Failure($"不支持的设置项：{k}（可用 Language/Theme/FullAccess/AutoApprove/AllowOutsideWorkspace/" +
                        "WebFetchMode/UseAgentsMd/ThinkingExpandedByDefault/StreamStyle/MarkdownEnabled/WideMode/AutoEvolve/AutoIterate）");
            }
            return SaveSettings(new SettingsPatch().SetScalar(field, newValue), "已保存 " + k + "=" + value);
        }

        [PuppetAction(Desc = "新增或覆盖一个提供商并设为默认：name、baseUrl、kind、models（逗号分隔）、apiKey（明文，空=沿用已保存的）")]
        public OperationResult ConfigureProvider(string name, string baseUrl, string kind, string models, string apiKey)
        {
            if (BotMode) return OperationResult.Failure("Bot 形态不写全局设置，请在正式壳修改");
            string n = (name ?? "").Trim();
            if (n.Length == 0) return OperationResult.Failure("name 不能为空");

            var providers = new List<ProviderConfig>(_settings.Providers ?? []);
            var existing = providers.FirstOrDefault(p =>
                string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase));
            ProviderConfig provider;
            if (existing == null)
            {
                provider = new ProviderConfig { Name = n, Kind = "custom", BaseUrl = "" };
                providers.Add(provider);
            }
            else
            {
                provider = SettingsWrites.CloneProvider(existing);
                providers[providers.IndexOf(existing)] = provider;
            }
            if (!string.IsNullOrWhiteSpace(kind)) provider.Kind = kind.Trim();
            if (!string.IsNullOrWhiteSpace(baseUrl)) provider.BaseUrl = baseUrl.Trim();
            if (!string.IsNullOrWhiteSpace(apiKey)) provider.KeyProtected = AppSettings.Protect(apiKey.Trim());
            if (!string.IsNullOrWhiteSpace(models))
            {
                provider.Models ??= [];
                foreach (string id in models.Split([',', '，', ';', '\n', '\r', '\t', ' '],
                             StringSplitOptions.RemoveEmptyEntries))
                    if (!provider.Models.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase))
                        provider.Models.Add(id.Trim());
            }

            // 与设置页保存一致：旧的单地址/单模型回退字段跟随第一个有模型的提供商
            var patch = new SettingsPatch().UpsertProvider(provider);
            var first = providers.FirstOrDefault(p => p.Models.Count > 0)
                ?? providers.FirstOrDefault();
            string model = _settings.Model;
            if (first != null)
            {
                model = first.Models.FirstOrDefault() ?? _settings.Model;
                patch.SetScalar("BaseUrl", first.BaseUrl);
                patch.SetScalar("Model", model);
                patch.SetScalar("KeyProtected", first.KeyProtected);
            }
            var result = SaveSettings(patch, $"已保存提供商「{provider.Name}」，当前生效模型 {model}");
            return result.Ok ? OperationResult.Success(result.Message) : result;
        }

        /// <summary>
        /// 宽度模式（宽/窄）是纯界面开关、不影响 A/I：设置页保存后让已开的会话页当场重摆留白，
        /// 不必像配色/字体那样重启壳。新建会话页在 Initialize/OnLoad 时自己取当前设置。
        /// 默认窄；宽模式开启 = 聊天区铺满。
        /// </summary>
        private void RefreshNarrowMode()
        {
            foreach (var session in _sessions)
                session.View?.RefreshNarrow();
            foreach (var loop in _loops.Values)
                loop.View?.RefreshNarrow();
        }

        /// <summary>AI 配置动作的落盘点：与设置页保存后做同样的运行时同步。</summary>
        private OperationResult SaveSettings(SettingsPatch patch, string message)
        {
            try
            {
                var result = WriteSettings(patch);
                if (!result.Ok)
                {
                    AppLog.Error("保存设置失败：" + result.Error);
                    return OperationResult.Failure("保存设置失败：" + result.Error);
                }
                ChatFlow.ChatFlowControl.MarkdownMaxChars = _settings.MarkdownMaxChars;
                ChatFlow.ChatFlowControl.MarkdownEnabled = _settings.MarkdownEnabled;
                ModelCatalog.Set(ModelCatalog.All.ToList());
                RefreshNarrowMode();
                return OperationResult.Success(message);
            }
            catch (Exception ex)
            {
                AppLog.Error("保存设置失败", ex);
                return OperationResult.Failure("保存设置失败：" + ex.Message);
            }
        }

        /// <summary>开发模式下默认工作区取源码仓根（从程序位置向上找 .git/HEAD 或 OpenLoop.App.csproj）；
        /// 找不到就是部署模式，退回当前目录。</summary>
        private static string TryGetDevRepoWorkspace()
        {
            try
            {
                var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory.TrimEnd('\\', '/'));
                for (int i = 0; i < 8 && dir != null; i++)
                {
                    if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, ".git", "HEAD")) ||
                        System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "OpenLoop.App", "OpenLoop.App.csproj")))
                        return dir.FullName;
                    dir = dir.Parent;
                }
                return null;
            }
            catch { return null; }
        }
    }
}
