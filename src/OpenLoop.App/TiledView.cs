using System.Drawing;
using ChatFlow;
using OpenLoop.Service.Pending;

namespace OpenLoop.App
{
    /// <summary>平铺视图里的一个会话：Owner 是 Session 或 LoopView，标题/图标取它的标签页。</summary>
    internal sealed class TiledItem
    {
        public object Owner { get; init; }
        public AntdUI.TabPage Page { get; init; }
        public ChatTurnBook Book { get; init; }
        public Func<string> Title { get; init; }
        public Func<string> Icon { get; init; }
        /// <summary>方块输入框里的草稿：平铺页切走时方块连控件一起收掉，草稿留在这里，切回来原样恢复。</summary>
        public string Draft { get; set; }
        /// <summary>固定到首位：布局里永远排第一，外框加专属高亮（同一视图同时只有一个）。</summary>
        public bool Pinned { get; set; }
    }

    /// <summary>
    /// 把所有打开的会话铺成 n 行 × m 列的方块：标题栏与标签页同格式（图标 + 标题 + 关闭）。
    /// 正文用 ChatFlow 动态渲染最新一轮（与普通会话窗口同一套体验：markdown、思考区、流式）；
    /// 底部一行输入框，回车发送，进入队列时在输入框上方弹出队列栏。
    /// 拖标题可换位置；拖到标签头由宿主接管（脱离平铺视图）。
    /// </summary>
    internal sealed partial class TiledView : UserControl
    {
        private readonly List<TiledItem> _items = new();
        private readonly List<TileBox> _tiles = new();
        /// <summary>轮询刷新标题/图标，并跟一次流式正文：真实簿在轮内改字段时不发 TurnChanged
        /// （宿主直接调自己那份 ChatFlow 的 UpdateStreamingMessage），方块只能靠这个节拍读共享的轮次对象。</summary>
        private readonly System.Windows.Forms.Timer _tick = new() { Interval = 400 };
        /// <summary>平铺页是否在前台：不在前台时一个方块都不渲染（连方块本身也先不建），
        /// 后台的平铺视图不该和前台会话抢 UI 线程做实排。</summary>
        private bool _active;
        /// <summary>方块尺寸要变（拖窗体、换位、加减方块）：先攒住，停手后再排一次版。
        /// 一边改尺寸一边重排 markdown，会把一次布局叠成几十次全量重排。</summary>
        private readonly System.Windows.Forms.Timer _layoutIdle = new() { Interval = 150 };
        /// <summary>渲染是否被攒住（布局尚未停手）：这期间方块正文只进数据、不出帧。</summary>
        private bool _holding;
        /// <summary>尺寸还没量出来时等了几拍（兜底：最多等 20 拍就按现状渲染，别一直不画）。</summary>
        private int _holdRetries;
        private TiledItem _dragItem;
        private Point _dragFrom;
        private bool _moved;
        /// <summary>拖动中悬停的目标方块：外框画高亮（null = 不画）。</summary>
        private TileBox _dragTarget;

        /// <summary>方块增删（X 关方块、拖出去、加入）：宿主据此刷新表格视图等按标签栏列会话的地方。</summary>
        internal event Action ContentChanged;

        /// <summary>方块被拖到视图外：server 判断是否落在标签头区，是则脱离。</summary>
        internal event Action<TiledItem, Point> DetachRequested;

        /// <summary>方块拖动确认后每步上报指针位置（宿主移动「抓起」卡片）；null 不触发。</summary>
        internal event Action<Point> GhostShow;

        /// <summary>方块拖动结束：宿主隐藏「抓起」卡片。</summary>
        internal event Action GhostHide;

        /// <summary>
        /// 拖出进行中：指针悬停的页签（null = 不在任何页签上）与是否在页签栏内（含页签之间的空白）。
        /// 宿主据此区分两种落点：压在页签上 = 只高亮那个页签；压在栏内空白处 = 整条栏高亮。
        /// </summary>
        internal event Action<AntdUI.TabPage, bool> DetachHoverChanged;

        /// <summary>拖出进行中悬停的标签页：压住页签头 = 可脱离，指针切 Hand。</summary>
        private AntdUI.TabPage _detachHover;

        /// <summary>宿主注入：按需建会话视图（平铺视图打开时页面被收走，队列管线可能还没建）。</summary>
        internal Func<Session, SessionView> HostEnsureView { get; set; }

        /// <summary>
        /// 宿主注入：方块放不下左右侧栏——把会话移出平铺视图、挂回普通标签页并激活；
        /// 返回是否挂好（方块输入的命令随即在那边执行）。
        /// </summary>
        internal Func<object, bool> HostPromote { get; set; }

        /// <summary>宿主注入：按会话 id 查标题（会话 id 链接悬停提示用）。</summary>
        internal Func<string, string> SessionTitle { get; set; }

        /// <summary>宿主注入：把 @会话标题 解析成会话 id（方块正文里的 @标题 链接用）。</summary>
        internal Func<string, string> SessionMention { get; set; }

        /// <summary>宿主注入：按会话 id 切到对应会话，返回是否找到。</summary>
        internal Func<string, bool> OpenSessionById { get; set; }

        /// <summary>宿主注入：按 findings 账本编号查详情文本（编号链接悬停提示用）。</summary>
        internal Func<string, string> FindingTip { get; set; }

        /// <summary>宿主注入：按 findings 账本编号打开该工作区的记忆账本，返回是否找到。</summary>
        internal Func<string, bool> OpenFindingById { get; set; }

        /// <summary>启用中的技能命令（按工作区缓存 30 秒，与主输入框同一份来源）。</summary>
        private static readonly Dictionary<string, (DateTime At, IReadOnlyList<(string Command, string Description)> Items)>
            SkillCache = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>SkillCache 既在界面线程读、也在后台取回来后写：一把锁兜住。</summary>
        private static readonly object SkillLock = new();

        /// <summary>方块只剩一个（或一个不剩）：宿主解散平铺视图页，余下的会话还原成普通标签页。</summary>
        internal event Action Dissolved;

        /// <summary>方块标题右键「总结标题」：宿主按角色让会话重新起标题。</summary>
        internal event Action<TiledItem> RetitleRequested;

        /// <summary>方块标题右键「移出平铺视图」：宿主把会话挂回普通标签页。</summary>
        internal event Action<TiledItem> MoveOutRequested;
        /// <summary>「改进此页」：对方块里的会话页起改进 Loop 会话（宿主 MainForm 接线）。</summary>
        internal event Action<TiledItem> ImproveRequested;

        /// <summary>
        /// 方块标题的「会话信息」浮窗：指针压在标题行上就贴着指针弹出。
        /// 不用 WinForms ToolTip——它没有字号属性（只能吃系统 9pt），成块多行文本还会被系统
        /// 挪到离指针很远的空白处；位置与字号由 <see cref="InfoTipWindow"/> 自己算。
        /// </summary>
        private readonly InfoTipWindow _infoTip = new();
        private TileBox _infoTile;
        private bool _infoShown;

        public TiledView()
        {
            InitializeComponent();
            _tick.Tick += (_, _) => RefreshContent();
            // 尺寸还在变（拖窗体、平铺页刚摆进来）：先把渲染攒住，停手后再一次性放开
            _layoutIdle.Tick += (_, _) => ReleaseHold();
            _host.Resize += (_, _) =>
            {
                // 平铺页不在前台（方块控件都不存在）时不必管
                if (!_active) return;
                HoldRender();
                LayoutTiles();
            };
        }

        internal IReadOnlyList<TiledItem> Items => _items;

        /// <summary>协作平铺页：成员来自同一条协作 lineage，不接收「加入平铺视图」的任意会话。</summary>
        internal bool IsCollab { get; set; }

        /// <summary>承载本视图的标签页：整体浮出成独立窗口时记下，关窗搬回时按它找回标签栏位置。</summary>
        internal AntdUI.TabPage Page { get; set; }

        /// <summary>平铺页是否在前台（方块控件是否真的存在）。</summary>
        internal bool IsActive => _active;

        /// <summary>
        /// 平铺页是否在前台。不在前台时方块控件一个都不建（ChatFlow 最贵的就是建控件与排版）：
        /// 只在 <see cref="TiledItem"/> 上留数据，切回来时按当前内容一次渲染。
        /// </summary>
        internal void SetActive(bool active)
        {
            if (_active == active) return;
            _active = active;
            if (active) Build();
            else TearDown();
        }

        internal void SetItems(IEnumerable<TiledItem> items)
        {
            _items.Clear();
            _items.AddRange(items);
            Rebuild();
            ContentChanged?.Invoke();
        }

        /// <summary>拖入一个普通标签页：追加成方块（同一会话已在平铺里就不重复收）。</summary>
        internal void Add(object owner, AntdUI.TabPage page)
        {
            if (owner == null || page == null) return;
            if (_items.Any(i => ReferenceEquals(i.Owner, owner))) return;
            var item = new TiledItem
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
            };
            _items.Add(item);
            ContentChanged?.Invoke();
            // 平铺页不在前台：只记下这个会话，切回来时一起建
            if (!_active) return;
            HoldRender();
            var tile = CreateTile(item);
            _tiles.Add(tile);
            _host.Controls.Add(tile);
            LayoutTiles();
            ReleaseHold();
            if (!_tick.Enabled) _tick.Start();
        }

        /// <summary>去掉一个方块（拖出、关闭、删除会话）；只剩一个就没有可铺的了，通知宿主解散平铺页。</summary>
        internal void Remove(TiledItem item)
        {
            if (!_items.Remove(item)) return;
            var tile = _tiles.FirstOrDefault(t => ReferenceEquals(t.Item, item));
            if (tile != null)
            {
                if (ReferenceEquals(_infoTile, tile)) HideInfoTip();
                UnbindTile(tile);
                _tiles.Remove(tile);
                _host.Controls.Remove(tile);
                tile.Dispose();
                HoldRender();
                LayoutTiles();
                ReleaseHold();
            }
            if (_items.Count <= 1)
            {
                _tick.Stop();
                if (IsHandleCreated) BeginInvoke(new Action(() => Dissolved?.Invoke()));
                else Dissolved?.Invoke();
            }
            ContentChanged?.Invoke();
        }

        /// <summary>按 _items 重排（换位后不重建方块：重建会重新解析每一轮的 markdown）。
        /// 网格尺寸不变、只是换位置，方块尺寸一个像素都不变，不必压渲染。</summary>
        private void ReorderTiles()
        {
            if (_tiles.Count == 0) return;
            var ordered = new List<TileBox>(_tiles.Count);
            foreach (var item in _items)
            {
                var tile = _tiles.FirstOrDefault(t => ReferenceEquals(t.Item, item));
                if (tile != null) ordered.Add(tile);
            }
            if (ordered.Count != _tiles.Count) return;
            _tiles.Clear();
            _tiles.AddRange(ordered);
            LayoutTiles();
        }

        private void Rebuild()
        {
            ReleaseTiles();
            if (!_active)
            {
                if (_items.Count == 0) _tick.Stop();
                return;
            }
            Build();
        }

        /// <summary>前台：按 _items 建方块、排一次版、放开渲染（每个方块整表重建一次，尺寸已是最终值）。</summary>
        private void Build()
        {
            if (_tiles.Count > 0 || _items.Count == 0) return;
            HoldRender();
            SuspendLayout();
            foreach (var item in _items)
            {
                var tile = CreateTile(item);
                _tiles.Add(tile);
                _host.Controls.Add(tile);
            }
            ResumeLayout(false);
            LayoutTiles();
            RefreshTitles();
            ReleaseHold();   // 尺寸还没量出来时它会再等一拍
            if (!_tick.Enabled) _tick.Start();
        }

        /// <summary>切走：方块控件全部撤掉（草稿留在 _items 上），只留数据与订阅关系。</summary>
        private void TearDown()
        {
            foreach (var tile in _tiles)
                if (tile.Input != null && !tile.Input.IsDisposed) tile.Item.Draft = tile.Input.Text;
            ReleaseTiles();
            _layoutIdle.Stop();
            _holding = false;
            _holdRetries = 0;
            _tick.Stop();
        }

        /// <summary>撤掉全部方块控件：先退订真实数据源上的事件（会话还活着，不能留下悬空订阅）。</summary>
        private void ReleaseTiles()
        {
            HideInfoTip();
            foreach (var tile in _tiles)
            {
                UnbindTile(tile);
                _host.Controls.Remove(tile);
                tile.Dispose();
            }
            _tiles.Clear();
        }

        /// <summary>布局还在变：方块里的正文先不渲染（数据照进镜像簿），停手后统一恢复一次。
        /// 每次调用把计时器往后推：拖动窗口/连着加减方块时，一次布局只渲染一次。</summary>
        private void HoldRender()
        {
            if (!_active) return;
            _holding = true;
            foreach (var tile in _tiles) tile.Chat.SuspendRendering = true;
            _layoutIdle.Stop();
            _layoutIdle.Start();
        }

        /// <summary>停手：把攒住的渲染放开，每个方块按最终尺寸整表重建一次。</summary>
        private void ReleaseHold()
        {
            _layoutIdle.Stop();
            if (!_holding) return;
            // 尺寸还没量出来（页签刚挂上 / 窗口最小化恢复中）：再等下一拍，别按 0 宽渲染一遍
            if (_active && (_host.ClientSize.Width <= 0 || _host.ClientSize.Height <= 0))
            {
                if (++_holdRetries < 20) { _layoutIdle.Start(); return; }
            }
            _holdRetries = 0;
            _holding = false;
            if (!_active) return;
            foreach (var tile in _tiles)
            {
                SyncMirror(tile);
                if (tile.Chat is { IsDisposed: false }) tile.Chat.SuspendRendering = false;
            }
        }

        /// <summary>方块销毁前退订真实数据源上的事件：会话还活着，不能留下悬空订阅。</summary>
        private static void UnbindTile(TileBox tile)
        {
            if (tile.BookHandler != null) tile.Item.Book.TurnChanged -= tile.BookHandler;
            if (tile.Queue != null && tile.QueueChangedHandler != null) tile.Queue.Changed -= tile.QueueChangedHandler;
        }

        /// <summary>按可用区域的纵横比挑列数，方块尽量接近方形并铺满。</summary>
        private void LayoutTiles()
        {
            int count = _tiles.Count;
            if (count == 0) return;

            int pad = Dip(8), gap = Dip(8);
            int width = _host.ClientSize.Width - pad * 2;
            int height = _host.ClientSize.Height - pad * 2;
            if (width <= 0 || height <= 0) return;

            double aspect = (double)width / height;
            int cols = Math.Max(1, (int)Math.Round(Math.Sqrt(count * aspect)));
            cols = Math.Min(cols, count);
            int rows = (count + cols - 1) / cols;
            int cellW = (width - gap * (cols - 1)) / cols;
            int cellH = (height - gap * (rows - 1)) / rows;
            if (cellW <= 0 || cellH <= 0) return;

            for (int i = 0; i < count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                _tiles[i].SetBounds(pad + col * (cellW + gap), pad + row * (cellH + gap), cellW, cellH);
            }
        }

        private TileBox CreateTile(TiledItem item)
        {
            int headerHeight = Dip(32);
            var tile = new TileBox
            {
                Item = item,
                BackColor = UiStyle.Surface,
                Margin = new Padding(0)
            };

            var bar = new Panel
            {
                Dock = DockStyle.Top,
                Height = headerHeight,
                BackColor = UiStyle.SecondaryBack
            };
            tile.Bar = bar;
            var close = new AntdUI.Button
            {
                Dock = DockStyle.Right,
                Width = Dip(30),
                Height = headerHeight,
                Ghost = true,
                Radius = 0,
                BorderWidth = 0,
                Cursor = Cursors.Hand,
                IconSvg = UiIcons.Of(UiIcons.Close, UiStyle.Muted)
            };
            tile.Close = close;
            // 与标签页同格式：图标 + 标题
            var title = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                AutoEllipsis = true,
                Text = item.Title(),
                // 标题被省略号截断时 AntdUI 会自己弹一个全文 tooltip：它按控件矩形定位（离指针很远），
                // 与下面的「会话信息」浮窗打架。标题全文由那个浮窗负责。
                ShowTooltip = false,
                PrefixSvg = item.Icon(),
                IconGap = Dip(6),
                ForeColor = UiStyle.Text,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(Dip(8), 0, Dip(4), 0),
                Cursor = Cursors.SizeAll
            };

            // 正文：ChatFlow 绑定镜像簿（只含最新一轮），渲染体验与普通会话窗口一致
            SyncMirror(tile);
            var chat = new ChatFlowControl
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                BackColor = UiStyle.Surface
            };
            chat.ChatFont = AppFont.Chat();
            chat.SessionTitle = id => SessionTitle?.Invoke(id);
            chat.SessionMention = title => SessionMention?.Invoke(title);
            chat.FindingTip = id => FindingTip?.Invoke(id);
            chat.FlashInterval = SessionView.FlashIntervalMs(WorkspaceOf(item));
            // 先把渲染压住再 Bind：Bind 会整表重建一次，此刻方块的尺寸还没定下来（没排过版），
            // 那一趟渲染纯属白做。布局停手时由 ReleaseHold 按最终尺寸一次性渲染。
            chat.SuspendRendering = true;
            chat.Bind(tile.Mirror);
            // 「工作中…」胶囊的进度（N 步 · M 分钟）：方块里的 ChatFlow 要显示与普通会话页同一份
            chat.SetThinkingProgress(ThinkingProgressOf(item));
            // 方块正文里的链接/表格都要在侧栏里展示：方块放不下侧栏，先挂回普通标签页再交给原视图处理
            // （延后一轮：别在方块自己的事件派发里把方块拆了）
            chat.LinkClicked += (_, e) =>
            {
                if (e.Kind == ChatTextStyler.ChatLinkKind.Session)
                {
                    SessionLinkActions.ShowMenu(chat, e.Target, id =>
                    {
                        if (!(OpenSessionById?.Invoke(id) ?? false)) NotifyUnhandled(Localization.T("找不到会话") + "：" + id);
                    });
                    return;
                }
                if (e.Kind == ChatTextStyler.ChatLinkKind.Finding)
                {
                    FindingLinkActions.ShowMenu(chat, e.Target, id =>
                    {
                        if (!(OpenFindingById?.Invoke(id) ?? false)) NotifyUnhandled(Localization.T("找不到账本条目") + "：" + id);
                    });
                    return;
                }
                FromTile(item, v => v.OpenLinkFromTile(e), l => l.OpenLinkFromTile(e));
            };
            chat.TableAppClicked += (_, e) => FromTile(item, v => v.OpenTableFromTile(e), l => l.OpenTableFromTile(e));
            chat.ImagePreviewRequested += (_, e) => ImageRowPreview.Show(chat, e);
            // 「工作中…」胶囊的右键菜单（催促 / 让他收尾）：直接弹在方块聊天区上，不把会话挂回标签页
            chat.ThinkingMenuRequested += (_, _) => FromTileMenu(item, chat, v => v.ShowThinkingMenu(chat), l => l.ShowThinkingMenu(chat));

            // 队列栏（进入队列时弹出的「上拉框」）+ 单行输入框，都贴底
            var popup = new PendingQueueView { Dock = DockStyle.Bottom };
            // 命令联想（「上拉提示」）：与主输入框同一套浮层，列表来自本角色的命令表 + 启用中的技能
            var cmds = new CommandPopup { Visible = false, Font = new Font("Microsoft YaHei UI", 9.5F) };
            var input = new AntdUI.Input
            {
                Dock = DockStyle.Bottom,
                Height = Dip(34),
                PlaceholderText = Localization.T("TileInputHint"),
                Radius = 10,
                BorderWidth = 1,
                BackColor = UiStyle.Surface,
                Font = new Font("Segoe UI", 9.5F),
                Margin = new Padding(0)
            };
            // 平铺页切回去重建方块：把上次没发出去的草稿放回输入框
            if (!string.IsNullOrEmpty(item.Draft)) input.Text = item.Draft;

            // Dock 后加的先贴边：bar(Top) → input(Bottom) → popup(Bottom，输入框上方) → chat 填余下空间
            bar.Controls.Add(title);
            bar.Controls.Add(close);
            tile.Controls.Add(chat);
            tile.Controls.Add(popup);
            tile.Controls.Add(input);
            tile.Controls.Add(bar);
            tile.Controls.Add(cmds);         // 命令联想浮层：自己摆位置，盖在正文上方
            cmds.BringToFront();
            tile.Controls.Add(tile.Overlay);   // 置顶：高亮画在最上层，Enabled=false 不吃命中
            tile.Overlay.BringToFront();
            tile.Title = title;
            tile.Input = input;
            tile.Chat = chat;
            tile.Commands = cmds;

            BindQueue(tile, popup);
            WireQueueActions(tile, popup);

            // 方块输入框也支持命令：敲 / 弹命令联想（上拉提示），Tab/回车确认，上下键选择，Esc 关闭
            input.TextChanged += (_, _) => UpdateCommands(tile);
            input.KeyDown += (_, e) =>
            {
                if (!cmds.IsOpen) return;
                if (e.KeyCode == Keys.Down) { cmds.MoveSelection(1); e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Up) { cmds.MoveSelection(-1); e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Escape) { cmds.Close(); e.SuppressKeyPress = true; }
            };
            cmds.Accepted += command =>
            {
                // 选中后把命令名/参数补进输入框（TextChanged 会自己收起浮层），焦点留在输入框
                input.Text = tile.Arg != null ? CommandArgs.Complete(input.Text ?? "", tile.Arg, command) : command + " ";
                tile.Arg = null;
                input.SelectionStart = input.Text.Length;
                input.Focus();
            };
            tile.Resize += (_, _) => PlaceCommands(tile);

            close.Click += (_, _) => BeginInvoke(new Action(() => Remove(item)));

            // 标题右键：总结标题 / 移出平铺视图 / 固定到首位 / 改进此页
            title.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                HideInfoTip();
                var items = new List<AntdUI.IContextMenuStripItem>
                {
                    new AntdUI.ContextMenuStripItem(Localization.T("总结标题")) { ID = "retitle" },
                    new AntdUI.ContextMenuStripItem(Localization.T("移出平铺视图")) { ID = "detach" },
                    new AntdUI.ContextMenuStripItemDivider(),
                    new AntdUI.ContextMenuStripItem(Localization.T("MenuImprovePage")) { ID = "improve" },
                    new AntdUI.ContextMenuStripItemDivider(),
                    item.Pinned
                        ? new AntdUI.ContextMenuStripItem(Localization.T("取消固定")) { ID = "unpin" }
                        : new AntdUI.ContextMenuStripItem(Localization.T("固定到首位")) { ID = "pin" }
                };
                // 菜单锚在本视图上：回调里会把方块（连同 title）拆掉，别让锚变成已销毁的控件
                var config = new AntdUI.ContextMenuStrip.Config(this, chosen => RunFromMenu(item, chosen?.ID), items.ToArray())
                {
                    PaddRatio = [0.7f, 0.2f]
                };
                config.SetGap(0.12f);
                AntdUI.ContextMenuStrip.open(config);
            };
            // 标题栏悬停：弹出「会话信息」浮窗（工作区/提供商/模型/强度/上下文/轮数/步数）
            title.MouseMove += (_, e) =>
            {
                // 正在拖动方块：不弹（松手后指针还在标题上，下一次移动再弹）
                if (_dragItem != null) { HideInfoTip(); return; }
                // 已经在该方块标题上弹着：不再跟着指针挪（位置乱跳反而更难读）
                if (_infoShown && ReferenceEquals(_infoTile, tile)) return;
                _infoTile = tile;
                _infoShown = true;
                if (tile.FindForm() is { } owner) _infoTip.SetOwner(owner);
                // 锚在指针处：浮窗贴指针右下弹出，不按控件矩形定位
                _infoTip.ShowAt(title.PointToScreen(new Point(e.X, e.Y)), InfoText(item));
            };
            title.MouseLeave += (_, _) => HideInfoTip();
            // 边框用画的不占布局：header/正文/输入框都是 Dock，塞不进额外的线。
            // 圆角只在外框：方块本体 Region 裁圆角，于是标题条的上两角、正文的下两角是圆的，
            // 标题条与正文之间那条横线保持直角——方块内部不出现弧形缺口。
            int radius = Dip(8);   // 轻度圆角：与整体风格配合（AntdUI 控件普遍 6-12 DIP 圆角）
            // 子控件靠父控件 Region 裁剪，WinForms 没有别的路子
            Action syncTileRegion = () =>
            {
                int r = Math.Max(1, Math.Min(radius, Math.Min(tile.Width, tile.Height) / 2));
                if (tile.Width <= r * 2 || tile.Height <= r * 2) { tile.Region?.Dispose(); tile.Region = null; return; }
                using var path = RoundedPath(0, 0, tile.Width - 1, tile.Height - 1, radius);
                tile.Region?.Dispose();
                tile.Region = new Region(path);
            };
            // 高亮 = 一圈实色圆角边框（置顶、不吃命中）。不能用透明面板：WinForms 的
            // Color.Transparent 会让父控件背景重画进来，反而在标题条上盖出一条白边。
            // 普通态 = 空 Region，什么都不画；颜色变了由 ApplyState 重建。
            // 几何一律按方块自身尺寸算：Overlay 的 Dock 结果不可信（它排在 z 序最前，
            // Fill 只拿到标题栏排完后的剩余区域），用它的 Width/Height 会把外框画成
            // 「标题栏以下那个方框」的边，正文区上沿就多出两个圆角和两个缺口。
            Action syncFrameRegion = () =>
            {
                int w = tile.ClientSize.Width, h = tile.ClientSize.Height;
                tile.Overlay.Region?.Dispose();
                if (w <= 0 || h <= 0 || tile.State.A == 0)
                {
                    tile.Overlay.Region = new Region(Rectangle.Empty);
                    return;
                }
                int thick = Math.Max(Dip(2), 2);
                using var outer = RoundedPath(0, 0, w - 1, h - 1, radius);
                using var inner = RoundedPath(thick, thick, Math.Max(1, w - 1 - thick * 2), Math.Max(1, h - 1 - thick * 2),
                    Math.Max(1, radius - thick));
                var region = new Region(outer);
                region.Exclude(inner);
                tile.Overlay.Region = region;
            };
            tile.FrameSync = syncFrameRegion;
            // 普通态 1px 灰边；高亮态外框本身是状态色，灰边让位，免得框外套一圈灰线
            tile.Paint += (_, e) =>
            {
                if (tile.State.A != 0) return;
                using var pen = new Pen(UiStyle.Border, 1);
                DrawRounded(e.Graphics, pen, 1, 1, tile.Width - 2, tile.Height - 2, radius);
            };
            tile.Overlay.Resize += (_, _) => syncFrameRegion();
            tile.Resize += (_, _) =>
            {
                // 置顶层显式铺满整块（不用 Dock：见 TileBox.Overlay 的说明）
                tile.Overlay.Bounds = tile.ClientRectangle;
                syncFrameRegion();
                syncTileRegion();
            };
            tile.Overlay.Bounds = tile.ClientRectangle;
            syncFrameRegion();
            syncTileRegion();

            // AntdUI 的 Enter 在 WM_KEYDOWN 里先被消化成换行（早于 KeyDown）：只能在这里拦。
            // 单行输入框：Enter（运行中=插队）与 Ctrl+Enter（等本轮）都发送，Shift+Enter 让它换行去。
            // Tab 与回车一样确认联想（/ 命令）；联想没开时照旧把焦点交给下一个控件。
            input.VerifyKeyboard += (_, e) =>
            {
                if ((e.KeyData & Keys.KeyCode) == Keys.Tab)
                {
                    if (!cmds.IsOpen) return;
                    e.Result = false;
                    cmds.Accept();
                    return;
                }
                bool ctrl = e.KeyData == (Keys.Control | Keys.Enter);
                if (e.KeyData != Keys.Enter && !ctrl) return;
                e.Result = false;
                // 联想浮层开着且还没敲全命令/参数：这一下只补全，不发送（与主输入框一致）
                if (cmds.IsOpen && !cmds.IsExact(input.Text) && !ArgExact(tile)) { cmds.Accept(); return; }
                // 与主输入框同一套键位语义：Enter=本步后发送（软打断），Ctrl+Enter=本轮后发送（入队）
                SendFromTile(tile, immediate: !ctrl);
            };

            // 真实簿换轮（新轮次）→ 立刻镜像进方块；轮内流式由 400ms 节拍跟进
            EventHandler onBookChanged = (_, _) => SyncMirror(tile);
            item.Book.TurnChanged += onBookChanged;
            tile.BookHandler = onBookChanged;

            void Down(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                // 固定到首位的方块不能拖动调整顺序：不进入拖拽（松开也不会触发 Drop）
                if (item.Pinned) return;
                HideInfoTip();   // 开始拖动就把悬停浮窗收掉，别跟着指针走
                _dragItem = item;
                _dragFrom = Cursor.Position;
                _moved = false;
                ((Control)sender).Capture = true;
            }

            void Move(object sender, MouseEventArgs e)
            {
                if (_dragItem != item) return;
                if (!_moved)
                {
                    var now = Cursor.Position;
                    if (Math.Abs(now.X - _dragFrom.X) < 4 && Math.Abs(now.Y - _dragFrom.Y) < 4) return;
                    _moved = true;
                    Cursor = Cursors.SizeAll;
                    GhostShow?.Invoke(Cursor.Position);
                }
                UpdateDragTarget(Cursor.Position);
                if (_moved) GhostShow?.Invoke(Cursor.Position);
            }

            void Up(object sender, MouseEventArgs e)
            {
                if (_dragItem != item) return;
                ((Control)sender).Capture = false;
                Cursor = Cursors.Default;
                bool moved = _moved;
                _dragItem = null;
                _moved = false;
                ClearDragTarget();
                GhostHide?.Invoke();
                if (!moved) return;
                var screen = Cursor.Position;
                // 事件里别拆掉正在派发的方块：把重排/脱离留到消息循环下一轮
                BeginInvoke(new Action(() => Drop(item, screen)));
            }

            title.MouseDown += Down;
            title.MouseMove += Move;
            title.MouseUp += Up;
            bar.MouseDown += Down;
            bar.MouseMove += Move;
            bar.MouseUp += Up;
            return tile;
        }

        /// <summary>方块输入框回车：复用普通会话视图的发送管线（空闲直接开跑，运行中进队列）。
        /// immediate=true = 本步后发送（软打断）；false = 本轮后发送（Ctrl+Enter，进队列）。</summary>
        private void SendFromTile(TileBox tile, bool immediate = true)
        {
            string text = tile.Input.Text.Trim();
            if (text.Length == 0) return;
            tile.Commands?.Close();

            var owner = tile.Item.Owner;
            // 这条命令要展开左右侧栏：方块放不下，先挂回普通标签页再执行。
            // 「先挂回」会把方块拆掉（连同触发这次按键的控件），所以整段延后到消息循环下一轮。
            // 输入框等真的交出去再清：延后那一步可能落空（宿主没接上、视图没建出来），
            // 先清就等于把用户敲的东西丢了，还看不出是没发出去。
            if (SessionView.CommandNeedsFullView(text))
            {
                InvokeOnHost(() =>
                {
                    Promote(owner);
                    if (SendTo(owner, text, immediate)) ClearInput(tile);
                    else RestoreInput(tile, text);
                });
                return;
            }
            if (SendTo(owner, text, immediate))
            {
                ClearInput(tile);
                // 普通消息立即回显到方块里（命令不产生对话轮次，不 Echo）
                if (!text.StartsWith('/')) ShowEcho(tile, text);
            }
        }

        /// <summary>清空方块输入框（方块可能已被摘掉）。</summary>
        private static void ClearInput(TileBox tile)
        {
            if (tile == null || tile.IsDisposed) return;
            tile.Input.Clear();
        }

        /// <summary>没交出去就把文字放回输入框（已经又敲了新内容就不动），并说明一句。</summary>
        private void RestoreInput(TileBox tile, string text)
        {
            if (tile != null && !tile.IsDisposed && tile.Input.Text.Trim().Length == 0)
            {
                tile.Input.Text = text;
                tile.Input.SelectionStart = text.Length;
                tile.Input.Focus();
            }
            NotifyUnhandled(Localization.T("TiledInputNotSent"));
        }

        /// <summary>
        /// 延后到消息循环下一轮执行（别在方块的按键/点击派发里把方块拆了）。
        /// 不走本控件的 BeginInvoke：最后一个方块被摘掉时平铺视图本身会被关掉，
        /// 排在自己身上的动作就再也发不出来了；改挂在宿主窗体上。
        /// </summary>
        private void InvokeOnHost(Action action)
        {
            var form = FindForm();
            try
            {
                if (form != null && !form.IsDisposed) form.BeginInvoke(action);
                else if (!IsDisposed) BeginInvoke(action);
                else action();
            }
            catch (ObjectDisposedException ex) { AppLog.Warn("平铺方块的动作没排上（窗口已销毁）：" + ex.Message); }
            catch (InvalidOperationException ex) { AppLog.Warn("平铺方块的动作没排上：" + ex.Message); }
        }

        /// <summary>发出消息后把这条用户输入立即显示到方块里。
        /// 真实簿（Session/Loop）要等 A/I 的回帧才出现，方块里会有一段时间「发了却没显示」，
        /// 用户看起来像没发出去。这里在镜像簿上先占一行（Echo），真实帧到达后由 SyncMirror 撤掉。</summary>
        private void ShowEcho(TileBox tile, string text)
        {
            if (string.IsNullOrWhiteSpace(text) || tile.IsDisposed) return;
            var turn = new ChatFlow.ChatTurn
            {
                User = new ChatFlow.ChatMessage("user", text),
                Assistant = new ChatFlow.ChatMessage("assistant", ""),
                Notice = false
            };
            var oldEcho = tile.Echo;
            tile.Echo = turn;
            if (oldEcho != null && tile.Mirror.Turns.Contains(oldEcho))
                tile.Mirror.RemoveTurns(new HashSet<ChatFlow.ChatTurn> { oldEcho });
            tile.Mirror.AddTurn(turn);
            tile.Chat?.ScrollToEnd();
        }

        /// <summary>真实簿里是否已经有这条用户消息（A/I 回帧后就有）：有就不再补 Echo。</summary>
        private static bool BookHasUserText(ChatTurnBook book, string text)
            => string.IsNullOrWhiteSpace(text) == false
               && book?.Turns.Any(t => t.User != null
                                       && string.Equals(t.User.Text, text, StringComparison.Ordinal)) == true;

        /// <summary>Echo 还在且真实簿没跟上时补进镜像；真实帧已包含这条用户消息则撤掉（含从镜像删除占位）。</summary>
        private static void ApplyEcho(TileBox tile, ChatTurnBook book)
        {
            if (tile.Echo == null) return;
            if (BookHasUserText(book, tile.Echo.User?.Text))
            {
                var echo = tile.Echo;
                tile.Echo = null;
                if (tile.Mirror.Turns.Contains(echo)) tile.Mirror.RemoveTurns(new HashSet<ChatFlow.ChatTurn> { echo });
                return;
            }
            if (!tile.Mirror.Turns.Contains(tile.Echo)) tile.Mirror.AddTurn(tile.Echo);
        }

        /// <summary>
        /// 把一段输入交给会话/Loop 自己的发送管线（/命令、排队、软打断都在那一侧处理）。
        /// 返回是否真的交出去了：会话视图没建出来时必须如实回 false，调用方据此保留输入框内容。
        /// </summary>
        private bool SendTo(object owner, string text, bool immediate = true)
        {
            switch (owner)
            {
                case Session session:
                    // 队列与发送管线都在 SessionView 上：平铺视图打开时页面被收走，可能还没建视图
                    if (session.View == null && HostEnsureView != null) HostEnsureView(session);
                    if (session.View == null) return false;
                    session.View.ComposerText = text;
                    session.View.SendMode("task", immediate);
                    return true;
                case LoopView loop:
                    loop.SubmitText(text, immediate);
                    return true;
            }
            return false;
        }

        /// <summary>把方块里的会话移出平铺视图、挂回普通标签页并激活（宿主实现）。</summary>
        private bool Promote(object owner) => HostPromote?.Invoke(owner) ?? false;

        /// <summary>
        /// 方块里触发的、结果要摆进左右侧栏的动作（聊天区链接、markdown 表格开界面）：
        /// 方块放不下侧栏，先挂回普通标签页并激活，再交给真实视图按原逻辑处理。
        /// 延后到消息循环下一轮：别在方块自己的事件派发里把方块拆了。
        /// </summary>
        private void FromTile(TiledItem item, Action<SessionView> onSession, Action<LoopView> onLoop)
        {
            InvokeOnHost(() =>
            {
                var owner = item.Owner;
                // 挂回普通标签页可能落空（会话已经不在平铺里、宿主没接上）：下面照旧尝试执行，
                // 一处都执行不了时给一句提示——侧栏在方块里根本看不见，静默吞掉等于点击没反应
                Promote(owner);
                switch (owner)
                {
                    case Session session:
                        if (session.View == null && HostEnsureView != null) HostEnsureView(session);
                        if (session.View != null) onSession(session.View);
                        else NotifyUnhandled(Localization.T("TiledActionNoView"));
                        break;
                    case LoopView loop:
                        onLoop(loop);
                        break;
                    default:
                        NotifyUnhandled(Localization.T("TiledActionUnknown"));
                        break;
                }
            });
        }

        /// <summary>方块里右键胶囊：直接交给真实视图弹同一份菜单，弹在方块聊天区上（不挂回标签页）。</summary>
        private void FromTileMenu(TiledItem item, Control anchor, Action<SessionView> onSession, Action<LoopView> onLoop)
        {
            switch (item.Owner)
            {
                case Session session:
                    // 视图可能还没建（会话刚从别的标签拖进平铺）：补建后再弹，菜单动作走真实视图的发送管线
                    if (session.View == null && HostEnsureView != null) HostEnsureView(session);
                    if (session.View != null) onSession(session.View);
                    else NotifyUnhandled(Localization.T("TiledActionNoView"));
                    break;
                case LoopView loop:
                    onLoop(loop);
                    break;
            }
        }

        /// <summary>「工作中…」胶囊的进度后缀：取真实视图当前显示的那一份（Worker / Loop 同口径）。</summary>
        private static string ThinkingProgressOf(TiledItem item) => item.Owner switch
        {
            Session session => session.View?.ThinkingProgress ?? "",
            LoopView loop => loop.ThinkingProgress,
            _ => ""
        };

        /// <summary>动作没落到任何视图上：记日志 + 弹提示（方块里看不到侧栏，不说一句就像卡住）。</summary>
        private void NotifyUnhandled(string text)
        {
            AppLog.Warn(text);
            var form = FindForm();
            if (form != null && !form.IsDisposed)
                AppNotify.warn(form, "平铺视图", Localization.Translate(text), AntdUI.TAlignFrom.TR, null, 6);
        }

        /// <summary>
        /// 方块输入框的联想：以 / 开头且还没写参数时列本角色的命令表 + 启用中的技能；
        /// 某条带参数命令后面写参数时列该词的候选（与主输入框同一套，<see cref="CommandArgs"/>）。
        /// 列的是提示，不拦发送；确认后把命令名/参数补进输入框。
        /// </summary>
        private void UpdateCommands(TileBox tile)
        {
            var popup = tile.Commands;
            if (popup == null || popup.IsDisposed) return;
            string text = tile.Input.Text ?? "";
            bool want = text.StartsWith('/') && !text.Contains(' ') && !text.Contains('\n');
            if (!want)
            {
                if (!CommandArgs.Detect(text, out var fragment))
                {
                    popup.Close();
                    return;
                }
                var (argItems, hint) = CommandArgs.Items(fragment, WorkspaceOf(tile.Item));
                if (argItems.Count == 0)
                {
                    popup.Close();
                    return;
                }
                tile.Arg = fragment;
                popup.Open(argItems, hint);
                PlaceCommands(tile);
                return;
            }

            var table = CommandsOf(tile.Item.Owner);
            var matches = new List<(string Command, string Description)>();
            foreach (var command in table)
                if (command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                    matches.Add(command);
            foreach (var command in SkillCommandsOf(WorkspaceOf(tile.Item)))
                if (!table.Any(c => string.Equals(c.Command, command.Command, StringComparison.OrdinalIgnoreCase))
                    && command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                    matches.Add(command);

            if (matches.Count == 0)
            {
                popup.Close();
                return;
            }
            tile.Arg = null;
            popup.Open(matches);
            PlaceCommands(tile);
        }

        /// <summary>联想浮层贴着输入框上沿摆：队列栏摆着时再往上让一格，别和排队项叠在一起。</summary>
        private static void PlaceCommands(TileBox tile)
        {
            var popup = tile.Commands;
            if (popup == null || !popup.IsOpen) return;
            popup.PlaceAbove(tile.Popup is { Visible: true } queue ? queue : tile.Input);
        }

        /// <summary>浮层列的是命令参数、而这一段已经写成一项：回车应当直接发送，不再只补全。</summary>
        private static bool ArgExact(TileBox tile)
            => CommandArgs.Detect(tile.Input.Text ?? "", out var fragment)
                && CommandArgs.IsExact(fragment, WorkspaceOf(tile.Item));

        /// <summary>本角色的命令表：Worker 与 Loop 各用自己那一份（与主输入框同源）。</summary>
        private static (string Command, string Description)[] CommandsOf(object owner) => owner switch
        {
            LoopView => LoopView.Commands,
            _ => SessionView.Commands
        };

        /// <summary>
        /// 启用中的技能也进「/」列表：每工作区 30 秒一次，避免方块里每敲一个字都去问 I。
        /// 取不到就先用空表（命令表本身照常提示）。
        /// </summary>
        private IReadOnlyList<(string Command, string Description)> SkillCommandsOf(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return [];
            IReadOnlyList<(string Command, string Description)> items;
            lock (SkillLock)
            {
                SkillCache.TryGetValue(workspace, out var cached);
                if (cached.Items != null && DateTime.UtcNow - cached.At < TimeSpan.FromSeconds(30))
                    return cached.Items;
                items = cached.Items ?? [];
                SkillCache[workspace] = (DateTime.UtcNow, items);   // 先占位，30 秒内不重复发起
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    using var loop = new OpenLoop.Service.Web.LoopApiClient();
                    var loaded = await SlashCommands.SkillsAsync(loop, workspace);
                    lock (SkillLock) SkillCache[workspace] = (DateTime.UtcNow, loaded);
                }
                catch (Exception ex)
                {
                    // 构造客户端（读 key / 发现端点）也会抛，且不会被 SkillsAsync 内部兜住：
                    // 这里兜住并清掉占位，下一次敲 / 就重新取，别让空表卡满 30 秒。
                    AppLog.Warn("取技能命令失败：" + ex.Message);
                    lock (SkillLock) SkillCache.Remove(workspace);
                }
            });
            return items;
        }

        /// <summary>把会话/Loop 的排队队列绑进方块：有排队项时队列栏自动出现在输入框上方。</summary>
        private void BindQueue(TileBox tile, PendingQueueView popup)
        {
            PendingQueue queue = tile.Item.Owner switch
            {
                Session session => session.View?.Queue,
                LoopView loop => loop.Queue,
                _ => null
            };
            if (queue == null) return;
            tile.Queue = queue;
            tile.Popup = popup;
            popup.Bind(queue);
            Action changed = () =>
            {
                if (popup.IsDisposed || !popup.IsHandleCreated) return;
                if (popup.InvokeRequired) popup.BeginInvoke(new Action(popup.Sync));
                else popup.Sync();
            };
            queue.Changed += changed;
            tile.QueueChangedHandler = changed;
        }

        /// <summary>队列栏的动作转发回会话视图：编辑/立即/删除走同一套打断与输入框逻辑。</summary>
        private static void WireQueueActions(TileBox tile, PendingQueueView popup)
        {
            popup.EditRequested += item => RunOwner(tile, v => v.TileQueueEdit(item), l => l.TileQueueEdit(item));
            popup.ImmediateRequested += item => RunOwner(tile, v => v.TileQueueImmediate(item), l => l.TileQueueImmediate(item));
            popup.SendNowRequested += item => RunOwner(tile, v => v.TileQueueSendNow(item), l => l.TileQueueSendNow(item));
            popup.Removed += item => RunOwner(tile, v => v.TileQueueRemoved(item), l => l.TileQueueRemoved(item));
        }

        private static void RunOwner(TileBox tile, Action<SessionView> onSession, Action<LoopView> onLoop)
        {
            switch (tile.Item.Owner)
            {
                case Session session when session.View != null: onSession(session.View); break;
                case LoopView loop: onLoop(loop); break;
            }
        }

        /// <summary>方块标题右键菜单的动作：菜单回调所在时机可能正拆控件，统一延后到消息循环下一轮。</summary>
        private void RunFromMenu(TiledItem item, string id)
        {
            Action act = id switch
            {
                "retitle" => () => RetitleRequested?.Invoke(item),
                "detach" => () => MoveOutRequested?.Invoke(item),
                "pin" => () => Pin(item),
                "unpin" => () => Unpin(item),
                "improve" => () => ImproveRequested?.Invoke(item),
                _ => null
            };
            if (act == null) return;
            if (IsHandleCreated) BeginInvoke(act);
            else act();
        }

        /// <summary>固定到首位：同一视图里只固定一个，排到最前并画专属高亮。</summary>
        private void Pin(TiledItem item)
        {
            if (!_items.Contains(item)) return;
            foreach (var other in _items) other.Pinned = ReferenceEquals(other, item);
            _items.Remove(item);
            _items.Insert(0, item);
            ReorderTiles();
            foreach (var tile in _tiles) ApplyState(tile);
        }

        /// <summary>按 owner 固定到首位（表格视图行右键「置顶」用）：该会话不在本视图就忽略。</summary>
        internal void PinOwner(object owner)
        {
            var item = _items.FirstOrDefault(i => ReferenceEquals(i.Owner, owner));
            if (item != null) Pin(item);
        }

        private void Unpin(TiledItem item)
        {
            if (!item.Pinned) return;
            item.Pinned = false;
            foreach (var tile in _tiles) ApplyState(tile);
        }

        /// <summary>拖放换位后把固定项挪回首位：固定就是固定，不许被拖走。</summary>
        private void EnsurePinnedFirst()
        {
            var pinned = _items.FirstOrDefault(i => i.Pinned);
            if (pinned == null || _items.IndexOf(pinned) == 0) return;
            _items.Remove(pinned);
            _items.Insert(0, pinned);
        }

        private void HideInfoTip()
        {
            _infoShown = false;
            _infoTile = null;
            _infoTip.HideTip();
        }

        /// <summary>「会话信息」tooltip 正文：一行一项，空值跳过，模型按 provider/名称 拆开。</summary>
        private static string InfoText(TiledItem item)
        {
            string workspace = "", model = "", effort = "", id = "";
            int tokens = 0, limit = 0, steps = 0;
            switch (item.Owner)
            {
                case Session session:
                    id = session.Id;
                    workspace = session.Workspace;
                    model = session.View?.Model ?? "";
                    effort = session.View?.Effort ?? "";
                    tokens = session.View?.ContextTokens ?? 0;
                    limit = session.View?.ContextLimitUsed ?? 0;
                    steps = session.Book?.Turns.Count > 0 ? MainForm.TotalSteps(session.Book) : session.Steps;
                    break;
                case LoopView loop:
                    id = loop.SessionId;
                    workspace = loop.Workspace;
                    model = loop.Model ?? "";
                    effort = loop.Effort ?? "";
                    tokens = loop.ContextTokens;
                    limit = loop.ContextLimitUsed;
                    steps = loop.TotalSteps;
                    break;
            }

            string provider = "", name = model;
            int slash = model.IndexOf('/');
            if (slash > 0)
            {
                provider = model[..slash];
                name = model[(slash + 1)..];
            }

            var lines = new List<string>();
            if (id.Length > 0) lines.Add(Localization.T("SessionId") + "：" + id);
            lines.Add(Localization.T("工作区") + "：" + workspace);
            if (provider.Length > 0) lines.Add(Localization.T("提供商") + "：" + provider);
            if (name.Length > 0) lines.Add(Localization.T("模型") + "：" + name);
            lines.Add(Localization.T("强度") + "：" + (effort.Length > 0 ? effort : Localization.T("默认")));
            string context = limit > 0
                ? $"{tokens:N0} / {limit:N0}（{tokens * 100.0 / limit:0}%）"
                : tokens.ToString("N0");
            lines.Add(Localization.T("上下文") + "：" + context);
            lines.Add(Localization.T("轮数") + "：" + (item.Book?.Turns.Count ?? 0));
            if (steps > 0) lines.Add(Localization.T("步数") + "：" + steps);
            return string.Join("\n", lines);
        }

        private static string WorkspaceOf(TiledItem item) => item.Owner switch
        {
            Session session => session.Workspace,
            LoopView loop => loop.Workspace,
            _ => ""
        };

        /// <summary>
        /// 把真实簿的最新一轮镜像进方块：轮次对象与真实簿共享，字段原地变化（流式）时
        /// 就地重绑方块那一行（顺带维持闪现节拍）；换轮次则整簿重挂。
        /// </summary>
        private void SyncMirror(TileBox tile)
        {
            if (tile.IsDisposed) return;
            if (tile.InvokeRequired)
            {
                try { tile.BeginInvoke(new Action(() => SyncMirror(tile))); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }

            var book = tile.Item.Book;
            var turn = book?.Turns.LastOrDefault(t => t.User != null) ?? book?.Turns.LastOrDefault();
            if (ReferenceEquals(turn, tile.Mirrored))
            {
                if (turn == null) return;
                bool wasStreaming = tile.Streaming;
                tile.Streaming = turn.Streaming;
                // Echo 还没撤（真实帧未跟上）：真实轮次变化时补进镜像；真实帧已含该用户消息则撤掉
                ApplyEcho(tile, book);
                if (turn.Streaming) tile.Chat?.UpdateStreamingMessage(turn, null);   // 原地重绑，别每拍整表重建
                else if (wasStreaming) tile.Mirror.RaiseChanged();                   // 刚收尾：重排一次撤掉「工作中」指示行
                return;
            }
            tile.Mirrored = turn;
            tile.Streaming = turn?.Streaming == true;
            tile.Mirror.Clear();
            if (turn != null) tile.Mirror.AddTurn(turn);
            ApplyEcho(tile, book);   // 真实帧还没跟上的用户消息，作为 Echo 补在镜像末尾
        }

        /// <summary>
        /// 拖动中的落点指示：平铺内换位高亮目标方块外框；拖出时把悬停的页签/是否在页签栏内报给宿主。
        /// </summary>
        private void UpdateDragTarget(Point screen)
        {
            var client = _host.PointToClient(screen);
            bool inside = _host.ClientRectangle.Contains(client);
            var box = inside ? _tiles.Find(t => t.Bounds.Contains(client)) : null;
            // 拖出视图：压住页签头 = 悬停该页签；压在页签栏空白处 = header 为真、悬停页签为空
            var hover = inside ? null : MainForm.HoveredTabAt(screen);
            bool header = !inside && MainForm.TabHeaderAt(screen);
            if (ReferenceEquals(box, _dragTarget))
            {
                // 方块没变也可能在标签栏上换页签：悬停目标照样上报
                if (!inside) ReportDetachHover(hover, header);
                return;
            }
            var old = _dragTarget;
            _dragTarget = box;
            if (old != null) ApplyState(old);
            if (box != null) ApplyState(box);
            // 拖到视图外：目标方块不再高亮，标签栏落点交给宿主；拖回平铺内则取消指示
            ReportDetachHover(hover, header);
        }

        /// <summary>
        /// 上报拖出落点并切指针：指针由这里切（Capture 在本控件上，宿主改 Form.Cursor 不生效）。
        /// 页签栏内（页签上或空白处）都是可落点，切 Hand；其余保持 SizeAll。
        /// </summary>
        private void ReportDetachHover(AntdUI.TabPage hover, bool header)
        {
            _detachHover = hover;
            DetachHoverChanged?.Invoke(hover, header);
            Cursor = hover != null || header ? Cursors.Hand : Cursors.SizeAll;
        }

        private void ClearDragTarget()
        {
            if (_dragTarget != null)
            {
                var old = _dragTarget;
                _dragTarget = null;
                ApplyState(old);
            }
            _detachHover = null;
            DetachHoverChanged?.Invoke(null, false);
        }

        private void Drop(TiledItem item, Point screen)
        {
            if (!_items.Contains(item)) return;
            var client = _host.PointToClient(screen);
            if (!_host.ClientRectangle.Contains(client))
            {
                DetachRequested?.Invoke(item, screen);
                return;
            }

            int to = _tiles.FindIndex(t => t.Bounds.Contains(client));
            if (to < 0)
            {
                // 落在缝里：按中心最近的一格算
                to = _tiles
                    .Select((t, i) => (i, Distance(t.Bounds, client)))
                    .OrderBy(p => p.Item2)
                    .Select(p => p.i)
                    .DefaultIfEmpty(-1)
                    .First();
            }
            int from = _items.IndexOf(item);
            if (from < 0 || to < 0 || to == from) return;
            _items.RemoveAt(from);
            _items.Insert(to, item);
            // 固定到首位的方块不许被拖离首位
            EnsurePinnedFirst();
            // 只换位置：方块控件复用，别重建（重建 = 每轮 markdown 重新解析一遍）
            ReorderTiles();
        }

        private static int Distance(Rectangle rect, Point point)
        {
            int dx = point.X - (rect.Left + rect.Width / 2);
            int dy = point.Y - (rect.Top + rect.Height / 2);
            return dx * dx + dy * dy;
        }

        /// <summary>标题/图标兜底；队列还没绑上（视图是后建的）就补绑一次；流式正文按节拍跟一次。</summary>
        private void RefreshContent()
        {
            foreach (var tile in _tiles)
            {
                var item = tile.Item;
                string title = item.Title();
                if (tile.Title.Text != title) tile.Title.Text = title;
                string icon = item.Icon();
                if (tile.Title.PrefixSvg != icon) tile.Title.PrefixSvg = icon;
                if (tile.Queue == null) BindQueue(tile, tile.Popup);
                // A/I 快照整份 Restore 不触发 queue.Changed，浮窗行可能停在旧内容；
                // Sync 按内容指纹去重，没变就是零开销（2026-12-09 队列浮窗按钮失效）。
                tile.Popup?.Sync();
                if (!_holding) SyncMirror(tile);   // 布局还没停手：正文等 ReleaseHold 一次渲染
                // 「工作中…」胶囊进度：普通会话页每帧更新，方块这里跟同一个节拍取
                if (tile.Chat is { IsDisposed: false }) tile.Chat.SetThinkingProgress(ThinkingProgressOf(item));
                ApplyState(tile);                  // 状态高亮（异常/停止/固定/拖放）按需重画
                if (tile.Input != null && !tile.Input.IsDisposed) item.Draft = tile.Input.Text;
            }
        }

        /// <summary>
        /// 状态高亮：标题栏底色 + 方块外框用同一个颜色连成整体，标题与关闭图标转浅色。
        /// 优先级 异常中止 &gt; 睡眠 &gt; 固定 &gt; 正常停止；拖放落点是瞬时指示，只画框不染标题栏。
        /// </summary>
        private void ApplyState(TileBox tile)
        {
            var item = tile.Item;
            var kind = SessionVisuals.KindOf(item.Owner, item.Pinned);
            Color status = SessionVisuals.TileBack(kind);
            // 置顶（固定到首位）是位置标记，不是运行状态：运行中/协作/等待这些状态本来没有状态色，
            // 固定项就只剩「排在首位」看不到任何高亮（2026-12-09 协作页主控固定后没有高亮）。
            if (status.A == 0 && item.Pinned) status = SessionVisuals.TileBack(SessionVisualKind.Pinned);
            Color state = status.A != 0 ? status
                : ReferenceEquals(_dragTarget, tile) ? UiStyle.Accent
                : Color.Transparent;
            if (tile.State == state) return;
            tile.State = state;
            bool lit = status.A != 0;
            Color fore = lit ? SessionVisuals.ContrastOn(state) : Color.Empty;
            tile.Overlay.BackColor = state;
            if (tile.Bar != null && !tile.Bar.IsDisposed)
                tile.Bar.BackColor = lit ? state : UiStyle.SecondaryBack;
            if (tile.Title != null && !tile.Title.IsDisposed)
                tile.Title.ForeColor = lit ? fore : UiStyle.Text;
            if (tile.Close != null && !tile.Close.IsDisposed)
                tile.Close.IconSvg = UiIcons.Of(UiIcons.Close, lit ? fore : UiStyle.Muted);
            tile.FrameSync?.Invoke();
            tile.Invalidate();
        }

        /// <summary>只刷标题与图标（建方块时用：正文由 ChatFlow 的 Bind 自己出帧）。</summary>
        private void RefreshTitles()
        {
            foreach (var tile in _tiles)
            {
                string title = tile.Item.Title();
                if (tile.Title.Text != title) tile.Title.Text = title;
                string icon = tile.Item.Icon();
                if (tile.Title.PrefixSvg != icon) tile.Title.PrefixSvg = icon;
            }
        }

        /// <summary>只刷方块头图标：标签页图标被收走后由宿主的呼吸节拍每 100ms 改一次，这里跟着取。</summary>
        internal void RefreshIcons()
        {
            foreach (var tile in _tiles)
            {
                string icon = tile.Item.Icon();
                if (tile.Title.PrefixSvg != icon) tile.Title.PrefixSvg = icon;
            }
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        /// <summary>画圆角矩形边框：宽度/高度为矩形总尺寸，笔按外沿内收半个线宽绘制，四角一致。</summary>
        private static void DrawRounded(Graphics g, Pen pen, int x, int y, int w, int h, int radius)
        {
            if (w <= 0 || h <= 0) return;
            using var path = RoundedPath(x, y, w, h, radius);
            g.DrawPath(pen, path);
        }

        /// <summary>圆角矩形路径（方块 Region / 边框 / 高亮圈共用一份，圆角按可用尺寸钳制）。</summary>
        private static System.Drawing.Drawing2D.GraphicsPath RoundedPath(int x, int y, int w, int h, int radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            int r = Math.Max(1, Math.Min(radius, Math.Min(w, h) / 2));
            int d = r * 2;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private sealed class TileBox : Panel
        {
            public TiledItem Item { get; init; }
            /// <summary>置顶透明层：拖放高亮画在这里，不会被正文 FCTB 等子控件盖住；
            /// 命中测试放行（Enabled=false），输入照旧落到下面的控件。</summary>
            public Panel Overlay { get; private set; }

            public TileBox()
            {
                Overlay = new Panel
                {
                    // 不 Dock：Dock=Fill 排在 z 序最前，只会拿到标题栏排完后的剩余区域，
                    // 高亮外框就画成了正文区的边。尺寸由方块 Resize 显式铺满整块。
                    Enabled = false,   // 命中放行：鼠标事件穿透到下面的输入框/正文
                    BackColor = Color.Transparent
                };
            }
            public AntdUI.Label Title { get; set; }
            /// <summary>标题行关闭按钮：高亮态图标转浅色。</summary>
            public AntdUI.Button Close { get; set; }
            public AntdUI.Input Input { get; set; }
            /// <summary>浮层当前列的是命令参数时的片段（用于只替换那个词）；null = 列的是命令名。</summary>
            public CommandArgs.Fragment Arg { get; set; }
            /// <summary>标题条（Panel）：状态高亮时背景跟着状态色一起变。</summary>
            public Panel Bar { get; set; }
            /// <summary>当前状态色（Transparent = 普通）：标题栏底色与外框高亮共用这一个值。</summary>
            public Color State { get; set; } = Color.Transparent;
            /// <summary>按当前宽度/状态重算高亮圈 Region（方块建好后由宿主注入）。</summary>
            public Action FrameSync { get; set; }
            /// <summary>输入框上方的命令联想浮层（「上拉提示」）。</summary>
            public CommandPopup Commands { get; set; }
            public ChatFlowControl Chat { get; set; }
            /// <summary>只装最新一轮的镜像簿：ChatFlow 的数据源，轮次对象与真实簿共享。</summary>
            public ChatTurnBook Mirror { get; } = new();
            /// <summary>上一次镜像进来的轮次：用于判断是原地变化还是换轮。</summary>
            public ChatTurn Mirrored { get; set; }
            /// <summary>上一拍看到的流式状态：用于在收尾那一刻整表重排一次。</summary>
            public bool Streaming { get; set; }
            /// <summary>用户消息的本地回显占位（真实簿回帧前）：真实帧跟上后由 SyncMirror 撤掉。</summary>
            public ChatFlow.ChatTurn Echo { get; set; }
            /// <summary>本会话的排队队列（由真实视图注入）；null = 还没建视图或取不到。</summary>
            public PendingQueue Queue { get; set; }
            public PendingQueueView Popup { get; set; }
            public Action QueueChangedHandler { get; set; }
            public EventHandler BookHandler { get; set; }
        }
    }
}
