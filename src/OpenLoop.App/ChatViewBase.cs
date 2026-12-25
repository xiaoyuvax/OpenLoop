using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ChatFlow;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Tools.Builtin;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Pending;
using OpenLoop.Service.Web;

namespace OpenLoop.App
{
    /// <summary>
    /// Worker 会话页与 Loop 会话页共用的侧栏页管理：按需插入的「Puppet」「LoopApp」「网页」
    /// 与「旁路」页的进退、闲置回收，以及页签下标的推导。
    /// 只放两侧逐字相同的部分；标签文字、页内容与角色相关的状态仍留在各自视图里。
    /// </summary>
    public abstract class ChatViewBase : UserControl
    {
        /// <summary>闲置检查节拍：一分钟看一次就够，别为回收策略拉高 CPU。</summary>
        private const int SideIdleCheckMs = 60_000;

        /// <summary>「文件」页在侧栏标签里的下标；第一次点文件路径时才加出来（-1 = 还没有）。</summary>
        protected int _filePage = -1;

        /// <summary>「旁路」页在侧栏标签里的下标；-1 = 没启用旁路，标签不出现（用过 /btw 才插）。</summary>
        protected int _sideWorkPage = -1;

        /// <summary>「Puppet」/「LoopApp」页：/puppet、/loopapp 打开过才有标签（默认不存在），闲置到点收回。</summary>
        protected bool _puppetTab;
        protected bool _loopAppTab;

        /// <summary>「后台」页：有后台命令在跑才摆出来（默认不存在），结束后闲置 30 分钟收回。</summary>
        protected bool _tasksTab;

        /// <summary>上一帧是否有后台命令在跑：用来识别「刚开始跑」与「全部收尾」两个切换点。</summary>
        protected bool _tasksRunning;

        /// <summary>「网页」标签被收起了，但 WebView2 实例还留着（再打开时重新插回标签）。</summary>
        protected bool _browserTabHidden;

        private System.Windows.Forms.Timer _sideIdle;
        protected DateTime _puppetSeenUtc;
        protected DateTime _loopAppSeenUtc;
        protected DateTime _tasksSeenUtc;
        protected DateTime _sideWorkSeenUtc;

        protected abstract AntdUI.Segmented SideTabs { get; }
        protected abstract SplitContainer UpperSplit { get; }
        protected abstract Panel SideHost { get; }
        protected abstract PuppetActionView PuppetView { get; }
        protected abstract LoopAppView LoopAppViewSlot { get; }
        internal abstract BackgroundTasksView TasksViewSlot { get; }
        protected abstract BrowserView BrowserSlot { get; set; }
        protected abstract string SideWorkspace { get; }
        protected abstract bool Closed { get; }

        /// <summary>底栏工具条：窄布局（宽模式关）的理想宽度由它「不展开生图引擎」时排得下算出来。</summary>
        protected abstract TableLayoutPanel Toolbar { get; }

        /// <summary>工具条里那一串控件的容器（Worker 是 _toolbarRight、Loop 是 _toolbarLeft）。</summary>
        protected abstract FlowLayoutPanel ToolbarFlow { get; }

        /// <summary>当前设置里的宽度模式开关（每次现取，设置页保存后立刻生效）。</summary>
        protected abstract bool NarrowEnabled { get; }

        /// <summary>「改进此页」：请求宿主针对本会话页起一个改进 Loop 会话（参数 = 界面区域描述，= 被右击的侧栏页名）。</summary>
        protected abstract void RequestImproveSidePage(string region);

        /// <summary>
        /// 左栏（侧栏浏览器 / TCF）右边界上下两角的小圆角：把 Panel1 的窗口区域裁成右侧带圆角的矩形，
        /// 两个角露出 SplitContainer 的页面底色（UiStyle.Page），看起来是一块圆角卡片。子控件随窗口区域一起被裁，不叠遮挡控件。
        /// </summary>
        protected static void ApplySidebarCorners(SplitContainer split)
        {
            if (split == null) return;
            var panel = split.Panel1;
            int lastW = -1, lastH = -1, lastDpi = -1;
            Region applied = null;
            void Sync()
            {
                if (panel.IsDisposed) return;
                int dpi = panel.DeviceDpi;
                int w = panel.Width, h = panel.Height;
                if (w == lastW && h == lastH && dpi == lastDpi) return;
                lastW = w; lastH = h; lastDpi = dpi;
                int r = Math.Max(1, (int)Math.Round(8 * dpi / 96.0));
                if (w <= r * 2 || h <= r * 2)
                {
                    panel.Region = null;
                    applied?.Dispose();
                    applied = null;
                    return;
                }
                using var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddLine(0, 0, w - r, 0);
                path.AddArc(w - r * 2, 0, r * 2, r * 2, 270, 90);
                path.AddLine(w, r, w, h - r);
                path.AddArc(w - r * 2, h - r * 2, r * 2, r * 2, 0, 90);
                path.AddLine(w - r, h, 0, h);
                path.CloseFigure();
                var next = new Region(path);
                var old = applied;
                applied = next;
                panel.Region = next;
                old?.Dispose();
            }
            panel.Resize += (_, _) => Sync();
            panel.DpiChangedAfterParent += (_, _) => Sync();
            Sync();
        }

        /// <summary>本会话「网页」页的内嵌浏览器（还没开过这页时为 null）；Worker 与 Loop 共用同一份取法。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public BrowserView Browser => BrowserSlot;

        public void AttachBrowser(BrowserView browser)
        {
            if (browser == null) return;
            browser.Configure(BrowserOwnerId, OpenLoop.Assets.LoopAppPaths.Root(BrowserWorkspace));
            browser.StateProvider = () => new LoopAppSessionState(
                _running, BrowserModel, BrowserTitle, BrowserQueueLength);
            browser.StopHandler = StopFromBrowserPage;
            // 任务做完收起（LoopApp 自己按内容决定停靠/独立窗口）；收起的实例闲置到点才销毁
            browser.CollapseRequested = CollapseBrowserPage;
            browser.IdleExpired = CloseBrowserPage;
            // 页面点按钮 = 用户点发送，而且是一次确认：走「立即」，本轮在下一个 step 前收尾后先发这一条。
            // 用「等本轮」在长轮次里等于没反馈（用户点了确认，会话里半天没动静，2026-11-29 实测）。
            browser.SubmitHandler = SubmitFromBrowserPage;
        }

        protected abstract void UpdateSideVisibility(int index);
        protected abstract void OnToggleSide(object sender, EventArgs e);

        /// <summary>需要侧栏时先把本会话从平铺方块里挂回普通标签页。</summary>
        protected abstract void RequestFullView();

        /// <summary>通知条：两侧的标题与样式不同，措辞口径一致。</summary>
        protected abstract void Notify(string title, string text, bool error = false);

        // ── 宽度模式（设置 → 普通 → 宽模式）──
        // 默认窄：聊天列（聊天流 + 输入框 + 工具条）最宽只到工具条排得下的宽度，两侧留白与聊天流同底色。
        // 打开「宽模式」后铺满整个宽度。左右侧栏打开只压缩留白；留白压到 0 之后再窄就照旧铺满（控件相互遮挡是既有行为）。

        private Padding _narrowPadding;
        private Color _narrowBack;
        private bool _narrowKnown;
        private bool _narrowBusy;

        /// <summary>
        /// 重摆窄模式：开关状态与理想宽度都现取（可见控件变了——比如展开生图引擎——宽度跟着变）。
        /// 视图 Resize、面板宽度变化、设置保存后各调一次即可。
        /// </summary>
        public void RefreshNarrow()
        {
            var panel = UpperSplit.Panel1;
            if (panel.IsDisposed) return;
            if (!_narrowKnown)
            {
                _narrowKnown = true;
                _narrowPadding = panel.Padding;
                _narrowBack = panel.BackColor;
                // 侧栏开合、拖分隔条、左栏目标面板进出都只改 Panel1 宽度（视图本身不 Resize）
                panel.SizeChanged += (_, _) => RefreshNarrow();
                // 可见控件增减（生图引擎展开、附件标签出现）会改理想宽度
                ToolbarFlow.Layout += (_, _) => RefreshNarrow();
                // 定宽标签改成 AutoSize 后，宽度随文字变（换工作区、换标题），理想宽度也要跟着重算
                Toolbar.Layout += (_, _) => RefreshNarrow();
            }
            ApplyNarrowPadding(NarrowEnabled, NarrowWidth());
        }

        /// <summary>
        /// 工具条排满所需的最小宽度（像素）：可见控件宽度 + 边距，再加输入区的左右内边距。
        /// 隐藏的控件（生图模型下拉）不算——这就是「不展开生图引擎」的理想最小宽度。
        /// </summary>
        private int NarrowWidth()
        {
            int width = InputArea.Padding.Horizontal;
            foreach (Control control in Toolbar.Controls)
            {
                if (!control.Visible) continue;
                width += control == ToolbarFlow
                    ? FlowWidth()
                    : control.Width + control.Margin.Horizontal;
            }
            return width;
        }

        private int FlowWidth()
        {
            int width = ToolbarFlow.Padding.Horizontal;
            foreach (Control control in ToolbarFlow.Controls)
            {
                if (!control.Visible) continue;
                width += control.Width + control.Margin.Horizontal;
            }
            return width;
        }

        private void ApplyNarrowPadding(bool on, int needed)
        {
            var panel = UpperSplit.Panel1;
            if (_narrowBusy) return;

            // 窄模式同时隐藏聊天流的原生滚动条（透出底色、鼠标点不到，只剩滚轮滚动）；
            // 开关一关就还原。幂等，放早退之前调。
            var chat = ChatArea;
            if (chat != null) chat.ScrollBarHidden = on;

            if (!on)
            {
                if (panel.Padding == _narrowPadding && panel.BackColor == _narrowBack) return;
                _narrowBusy = true;
                try
                {
                    panel.Padding = _narrowPadding;
                    panel.BackColor = _narrowBack;
                }
                finally { _narrowBusy = false; }
                return;
            }

            int margin = Math.Max(0, (panel.Width - Math.Max(1, needed)) / 2);
            var padding = new Padding(margin, _narrowPadding.Top, margin, _narrowPadding.Bottom);
            if (panel.Padding == padding && panel.BackColor == UiStyle.Surface) return;
            _narrowBusy = true;
            try
            {
                panel.BackColor = UiStyle.Surface;   // 留白与聊天流同底色
                panel.Padding = padding;
            }
            finally { _narrowBusy = false; }
        }

        /// <summary>
        /// 「继续」护栏（F-dd9737c1）：末尾连续 N 条都是带长重置窗口的额度失败时，拦下这一条并提示等待/换模型。
        /// turns 是聊天区按时间从旧到新的顺序，这里倒序扫最近的失败轮；返回 true 表示已被拦下，调用方不要再发送。
        /// 免费额度耗尽（provider.free-limit）不在护栏范围内：它的自愈就是换节点后再发「继续」，
        /// 宿主自动发的与用户手点的都是恢复动作，拦下等于掐断自愈（判据在 ServerNotice.FailureGate）。
        /// </summary>
        protected bool BlockContinueOnLongQuotaWindow(IEnumerable<ChatTurn> turns)
        {
            if (!ServerNotice.FailureGate.ShouldBlockContinueFromHistory(
                    turns.Where(t => t.UserText?.Trim().Length > 0).Reverse().Select(t => t.AssistantText)))
                return false;
            Notify("额度窗口未重置", ServerNotice.FailureGate.ContinueBlockedText, error: true);
            return true;
        }

        /// <summary>把选中的对话组拼成纯文本复制到剪贴板（宿主消息不算对话内容）。</summary>
        protected void CopyTurns(IReadOnlyList<ChatTurn> turns)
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

        /// <summary>旁路页插在「明细」之后，插上后后面的页整体右移一位。</summary>
        protected int SideShift => _sideWorkPage >= 0 ? 1 : 0;

        /// <summary>「Harness」页在侧栏标签里的下标（可演进参数管理）。</summary>
        protected int HarnessPage => 1 + SideShift;

        /// <summary>「Puppet」页在侧栏标签里的下标（只有打开后才有；没开时这一位是 LoopApp 的）。</summary>
        protected int PuppetPage => HarnessPage + 1;

        /// <summary>「LoopApp」页在侧栏标签里的下标（本工作区生成过的应用，同样按需插入）。</summary>
        protected int LoopAppPage => PuppetPage + (_puppetTab ? 1 : 0);

        /// <summary>「后台」页在侧栏标签里的下标（宿主后台命令明细）。</summary>
        protected int TasksPage => LoopAppPage + (_loopAppTab ? 1 : 0);

        /// <summary>「网页」页在侧栏标签里的下标（内嵌浏览器）。</summary>
        protected int BrowserPage => TasksPage + (_tasksTab ? 1 : 0);

        /// <summary>
        /// 切右侧栏页。<paramref name="promote"/> = 需要侧栏时先把本会话从平铺方块里挂回普通标签页
        /// （用户点侧栏才需要）；Puppet 动作面只是「切一页」，不该顺手改掉用户当前的布局。
        /// </summary>
        public void ShowSidePage(int index, bool promote = true)
        {
            if (promote) RequestFullView();
            SideTabs.SelectIndex = index;
            UpdateSideVisibility(index);
        }

        /// <summary>「网页」页现在是不是摆在侧栏里（收起后实例还在，但标签摘了）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool BrowserVisible => BrowserSlot != null && !_browserTabHidden;

        /// <summary>展开右侧栏并切到「网页」页（Agent 用内嵌浏览器时的入口）；页被关掉时重新建。</summary>
        public void ShowBrowser()
        {
            if (UpperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            if (BrowserSlot == null)
            {
                BrowserSlot = new BrowserView { Dock = DockStyle.Fill, Visible = false };
                AttachBrowser(BrowserSlot);
                SideHost.Controls.Add(BrowserSlot);
                SideTabs.Items.Insert(BrowserPage, new AntdUI.SegmentedItem { Text = Localization.T("网页") });
                if (_filePage >= BrowserPage) _filePage++;
            }
            else if (_browserTabHidden)
            {
                // 收起来过：实例还在，把标签插回原位就是（不重建 WebView2）
                SideTabs.Items.Insert(BrowserPage, new AntdUI.SegmentedItem { Text = Localization.T("网页") });
                if (_filePage >= BrowserPage) _filePage++;
                _browserTabHidden = false;
            }
            ShowSidePage(BrowserPage);
        }

        /// <summary>关掉「网页」页：销毁 WebView2 实例释放内存，再用时由 ShowBrowser 重建。</summary>
        public void CloseBrowserPage()
        {
            // 视图已被 Dispose（关标签时先释放视图再关浏览器）：控件树已随视图销毁，别再碰侧栏控件
            if (IsDisposed || BrowserSlot == null) return;
            int selected = SideTabs.SelectIndex;
            // 标签已经被收起（实例还留着）时不再摘一次，否则删掉的是别人
            if (!_browserTabHidden && SideTabs.Items.Count > BrowserPage) SideTabs.Items.RemoveAt(BrowserPage);
            if (!_browserTabHidden && _filePage > BrowserPage) _filePage--;
            var browser = BrowserSlot;
            BrowserSlot = null;
            SideHost.Controls.Remove(browser);
            browser.Dispose();
            _browserTabHidden = false;
            // 关掉的不是当前页就停在原页（下标可能前移一位）
            ShowSidePage(selected == BrowserPage ? 0 : Math.Max(0, selected > BrowserPage ? selected - 1 : selected));
        }

        protected void OnSideTabsMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            // 被右击的那一页优先（不一定是当前页）；拿不到时退回当前选中页，并在文案里写明是哪一页
            int hit = SideTabAt(e.Location);
            int index = hit >= 0 ? hit : SideTabs.SelectIndex;
            string page = index >= 0 && index < SideTabs.Items.Count ? SideTabs.Items[index].Text : "";
            string improve = hit >= 0 || string.IsNullOrEmpty(page)
                ? Localization.T("改进此页")
                : string.Format(Localization.T("改进此页（{0}）"), page);
            var items = new List<AntdUI.IContextMenuStripItem>
            {
                new AntdUI.ContextMenuStripItem(improve)
                { ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text) }
            };
            if (index == _sideWorkPage)
            {
                if (SideWorkSlot.Busy)
                    items.Add(new AntdUI.ContextMenuStripItem(Localization.T("中断"))
                    { ID = "interruptsidework", IconSvg = UiIcons.Of(UiIcons.Stop, UiStyle.Text) });
                if (!string.IsNullOrEmpty(SideWorkSlot.SessionId))
                    items.Add(new AntdUI.ContextMenuStripItem(Localization.T("打开会话")) { ID = "opensession" });
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("关闭")) { ID = "closesidework" });
            }
            if (BrowserSlot != null)
                items.Add(new AntdUI.ContextMenuStripItem(Localization.T("关闭网页")) { ID = "closebrowser" });
            AntdUI.ContextMenuStrip.open(SideTabs, item =>
            {
                if (item?.ID == "improve") RequestImproveSidePage(page);
                else if (item?.ID == "opensession")
                {
                    string sessionId = SideWorkSlot.SessionId;
                    if (!string.IsNullOrEmpty(sessionId) && FindForm() is MainForm main && !main.OpenSessionById(sessionId))
                        Notify(Localization.T("找不到会话"), sessionId, error: true);
                }
                else if (item?.ID == "closesidework") CloseSideWorkPage();
                else if (item?.ID == "interruptsidework") SideWorkSlot.Stop();
                else if (item?.ID == "closebrowser") CloseBrowserPage();
            }, items.ToArray());
        }

        /// <summary>AntdUI.Segmented 的页签矩形（internal），反射取一次：没有公开命中测试。</summary>
        private static readonly System.Reflection.PropertyInfo SegmentedItemRect =
            typeof(AntdUI.SegmentedItem).GetProperty("Rect",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        /// <summary>按控件坐标找被点的页签下标；取不到（库升级改了实现）返回 -1。</summary>
        private int SideTabAt(Point point)
        {
            if (SegmentedItemRect == null) return -1;
            for (int i = 0; i < SideTabs.Items.Count; i++)
            {
                if (SideTabs.Items[i] is not AntdUI.SegmentedItem item) continue;
                if (SegmentedItemRect.GetValue(item) is not Rectangle rect) continue;
                if (rect.Contains(point)) return i;
            }
            return -1;
        }

        // ── 「/」命令联想与发送按钮（SessionView 与 LoopView 逐字相同的部分）──

        private readonly List<(string Command, string Description)> _cmdMatches = [];
        /// <summary>启用中的技能命令表（派生类 Submit 时也要读它做「/技能名」展开）。</summary>
        protected IReadOnlyList<(string Command, string Description)> _skillCommands = [];
        private DateTime _skillsAt;
        /// <summary>浮层当前列的是 @ 会话（否则是 / 命令）：选中后替换 @token 而不是整段输入。</summary>
        private bool _mentionMode;
        /// <summary>浮层当前列的是某条命令的参数（<c>/tcf docs\</c> 这种）：选中后只替换那个词。</summary>
        private CommandArgs.Fragment _argFragment;
        /// <summary>/fork 浮层里列出的起点（标签 → 轮次）：选一轮就开一个空的分叉会话。</summary>
        private readonly List<(string Label, ChatTurn Turn)> _forkChoices = [];

        /// <summary>启用中的技能也进「/」列表；30 秒内复用上次结果，避免每敲一个字都去问 I。</summary>
        protected void EnsureSkillCommands()
        {
            if (DateTime.UtcNow - _skillsAt < TimeSpan.FromSeconds(30)) return;
            _skillsAt = DateTime.UtcNow;
            string workspace = ComposerWorkspace;
            var loop = LoopClient;
            _ = Task.Run(async () =>
            {
                var commands = await SlashCommands.SkillsAsync(loop, workspace);
                if (IsDisposed || workspace != ComposerWorkspace) return;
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

        /// <summary>输入以 / 开头且还没写参数时列命令；某条带参数命令后面写参数时列该词的候选；末尾是 @token 时列同工作区其他会话。</summary>
        protected void UpdateCommandPopup()
        {
            string text = ComposerInput?.Text ?? "";
            // /fork：命令本身就是选起点——浮层直接列出可复制的轮次（选一轮 = 空会话；
            // 继续写首条消息则由 TryForkCommand 从当前轮分叉）。
            if (string.Equals(text, "/fork", StringComparison.OrdinalIgnoreCase))
            {
                ShowForkChoices();
                return;
            }
            if (_forkChoices.Count > 0) _forkChoices.Clear();
            bool want = text.StartsWith('/') && !text.Contains(' ') && !text.Contains('\n');
            _cmdMatches.Clear();
            _mentionMode = false;
            _argFragment = null;
            string hint = "";
            if (want)
            {
                EnsureSkillCommands();
                foreach (var command in CommandItems)
                    if (command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                        _cmdMatches.Add(command);
                foreach (var command in _skillCommands)
                    if (!CommandItems.Any(c => string.Equals(c.Command, command.Command, StringComparison.OrdinalIgnoreCase))
                        && command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                        _cmdMatches.Add(command);
            }
            else if (CommandArgs.Detect(text, out var fragment))
            {
                var (items, argHint) = CommandArgs.Items(fragment, ComposerWorkspace);
                _argFragment = items.Count > 0 ? fragment : null;
                _cmdMatches.AddRange(items);
                hint = argHint;
            }
            else if (MentionPicker.Detect(text) is { } mention)
            {
                _mentionMode = true;
                _cmdMatches.AddRange(MentionPicker.Items(MentionTargets(), mention.Query));
            }

            if (_cmdMatches.Count == 0)
            {
                _mentionMode = false;
                _argFragment = null;
                CommandPopupControl.Close();
                return;
            }

            CommandPopupControl.Open(_cmdMatches, hint);
            CommandPopupControl.PlaceAbove(InputArea);
        }

        /// <summary>选中命令/会话/参数：命令整段替换，@ 与命令参数只替换对应那个词。</summary>
        protected void OnCommandAccepted(string command)
        {
            // /fork 的起点：选中即开一个空的分叉会话（不把标签当命令补进输入框）。
            if (_forkChoices.Count > 0)
            {
                foreach (var (label, turn) in _forkChoices)
                    if (string.Equals(label, command, StringComparison.Ordinal))
                    {
                        _forkChoices.Clear();
                        ComposerInput.Text = "";
                        RequestFork("", turn);
                        return;
                    }
                _forkChoices.Clear();
            }
            string text = _mentionMode || _argFragment != null ? ComposerInput?.Text ?? "" : "";
            if (_mentionMode && MentionPicker.Detect(text) is { } mention) text = text[..mention.Start];
            text = _argFragment != null ? CommandArgs.Complete(text, _argFragment, command) : text + command + " ";
            _mentionMode = false;
            _argFragment = null;
            ComposerInput.Text = text;
            ComposerInput.SelectionStart = ComposerInput.Text.Length;
            ComposerInput.Focus();
        }

        protected void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (!CommandPopupControl.IsOpen) return;
            if (e.KeyCode == Keys.Down) { CommandPopupControl.MoveSelection(1); e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Up) { CommandPopupControl.MoveSelection(-1); e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Escape) { _forkChoices.Clear(); CommandPopupControl.Close(); e.SuppressKeyPress = true; return; }
        }

        /// <summary>运行中：输入框有内容 = 立即发送（打断本轮），清空 = 停止；编辑排队项时按钮是「保存」。</summary>
        protected void UpdateSendButton()
        {
            bool editing = _editing != null;
            bool hasAttachments = _attachments.Count > 0;
            bool stop = !editing && _running && !hasAttachments && (ComposerInput?.Text.Trim().Length ?? 0) == 0;
            bool retry = !editing && !stop && !hasAttachments && (ComposerInput?.Text.Trim().Length ?? 0) == 0 && QuotaOnLastTurn;
            SendButton.Text = editing
                ? Localization.T("SettingsSave")
                : _stopping
                    ? Localization.T("Stopping")
                    : Localization.T(retry ? "Continue" : stop ? "Stop" : "Send");
            SendButton.IconSvg = UiIcons.Of(stop ? UiIcons.Stop : UiIcons.Send,
                stop ? UiStyle.Error : Color.White);
            SendButton.Type = stop ? AntdUI.TTypeMini.Error : AntdUI.TTypeMini.Primary;
            SendButton.Ghost = stop;
            // 已请求停止：收尾完成前不再响应点击（防连点把停止又变成发送/打断）
            SendButton.Enabled = !_stopping;
        }

        /// <summary>已点了停止、还在等 A/I 把这一轮收尾：按钮置灰显示「停止中…」，不再接受第二次点击。</summary>
        protected bool _stopping;

        // ── 派生类接线：输入框/浮层/按钮与命令表、@ 候选、额度、附件、队列编辑 ──

        /// <summary>附件清单：非空时发送按钮的停止/继续语义被附件盖住。</summary>
        protected readonly List<string> _attachments = [];
        /// <summary>正在编辑的排队项：编辑状态下发送按钮是「保存」。</summary>
        protected PendingItem _editing;
        /// <summary>本会话忙闲：运行中（输入为空 = 停止按钮）。</summary>
        protected bool _running;
        /// <summary>上下文压缩进行中（同一时刻只允许一次）。</summary>
        protected bool _compacting;

        /// <summary>
        /// 关标签页时能不能把视图与轮次从内存里放下（Worker/Loop 同一套判据，宿主再叠自己的条件）：
        /// 主轮或旁路还在跑、正在压缩、输入框有未发送的草稿/附件/正在编辑的排队项、
        /// 目标面板有未保存编辑的，都不能放——放下就丢了，或打断正在进行的事。
        /// </summary>
        internal bool CanReleaseView
            => !_running && !SideWorkSlot.Busy && !_compacting && !HasDraft && TargetSlot is not { IsDirty: true };

        /// <summary>活动视图闲置回收判据（侧栏视图 30 分钟未激活）：比 CanReleaseView 更严——在等回调、在平铺、在独立窗口、有未保存编辑的都不收。</summary>
        internal bool CanRecycleIdleView
            => !_running && !SideWorkSlot.Busy && !_compacting && !HasDraft && TargetSlot is not { IsDirty: true }
               && !(this is LoopView lv && (lv.Waiting > 0 || lv.CollabWaiting > 0));

        /// <summary>右侧旁路（/btw）视图：忙闲判断与释放判据共用。</summary>
        protected abstract SideWorkView SideWorkSlot { get; }

        /// <summary>目标编辑面板：有未保存编辑时不能放下视图（编辑内容只在控件里）。</summary>
        private protected abstract TargetPane TargetSlot { get; }

        /// <summary>内嵌浏览器（「网页」页）读到的本会话状态：Worker 与 Loop 各自给出取值落点，接线共用 <see cref="AttachBrowser"/>。</summary>
        protected abstract string BrowserOwnerId { get; }
        protected abstract string BrowserWorkspace { get; }
        protected abstract string BrowserTitle { get; }
        protected abstract string BrowserModel { get; }
        protected abstract int BrowserQueueLength { get; }
        /// <summary>页面提交的数据作为一条用户消息发出去（立即：运行中收尾后先发）；返回一句给页面看的结果说明。</summary>
        protected abstract string SubmitFromBrowserPage(string text);
        /// <summary>停止本会话当前轮；返回是否本来在跑。</summary>
        protected abstract bool StopFromBrowserPage();

        /// <summary>
        /// 输入框里还有没发出去的内容（草稿 / 附件 / 正在编辑的排队项）：释放视图会丢掉它们，宿主据此跳过回收。
        /// </summary>
        internal bool HasDraft => ComposerInput.Text.Length > 0 || _attachments.Count > 0 || _editing != null;

        /// <summary>主轮或右侧旁路还在跑（换 A/I 会一起中断，释放视图也会打断旁路）。</summary>
        internal bool AnyBusy => _running || SideWorkSlot.Busy;

        /// <summary>只有右侧旁路在跑。</summary>
        internal bool SideBusy => SideWorkSlot.Busy;

        /// <summary>输入框控件（设计器字段）。</summary>
        internal abstract AntdUI.Input ComposerInput { get; }
        /// <summary>命令联想浮层（设计器字段，浮层摆在其上沿）。</summary>
        internal abstract CommandPopup CommandPopupControl { get; }
        /// <summary>输入区容器（设计器字段）。</summary>
        internal abstract TableLayoutPanel InputArea { get; }
        /// <summary>发送按钮（设计器字段）。</summary>
        internal abstract AntdUI.Button SendButton { get; }
        /// <summary>本视图的「/」命令表（静态表，与平铺方块共用）。</summary>
        internal abstract (string Command, string Description)[] CommandItems { get; }
        /// <summary>LoopApiClient：取启用技能用。</summary>
        internal abstract OpenLoop.Service.Web.LoopApiClient LoopClient { get; }
        /// <summary>@ 可引用的会话（同工作区、除自己外）。</summary>
        internal abstract List<MentionTarget> MentionTargets();
        /// <summary>按 <paramref name="upTo"/>（null = 全部已收尾轮次）分叉；<paramref name="request"/> 为空只开空会话，否则发出这条首消息。</summary>
        protected abstract void RequestFork(string request, ChatTurn upTo);

        /// <summary>上一轮是否免费额度失败（决定「继续」按钮）。</summary>
        internal abstract bool QuotaOnLastTurn { get; }
        /// <summary>当前工作区（取技能命令用）。</summary>
        internal abstract string ComposerWorkspace { get; }
        /// <summary>被 Stop 暂停、还在等恢复的排队队列（批量「继续」与行内按钮同一判据，Worker/Loop 两侧同源）。</summary>
        internal abstract bool QueuePaused { get; }
        /// <summary>恢复被 Stop 暂停的队列：Worker 走 A 的 /resume，Loop 走 I 的 /resume。</summary>
        internal abstract void ResumeQueue();

        /// <summary>展开右侧栏并切到「Puppet」页（Action 清单）：页默认不存在，第一次打开时才插入。</summary>
        public void ShowPuppetActions()
        {
            if (UpperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            if (!_puppetTab)
            {
                int page = PuppetPage;
                SideTabs.Items.Insert(page, new AntdUI.SegmentedItem { Text = "Puppet" });
                _puppetTab = true;
                _puppetSeenUtc = DateTime.UtcNow;
                if (_filePage >= page) _filePage++;
                StartSideIdle();
            }
            ShowSidePage(PuppetPage);
            PuppetView.Reload();
        }

        /// <summary>展开右侧栏并切到「LoopApp」页（本工作区生成过的应用）：与 Puppet 页同一套按需插入。</summary>
        public void ShowLoopAppPage()
        {
            if (UpperSplit.Panel2Collapsed) OnToggleSide(null, EventArgs.Empty);
            if (!_loopAppTab)
            {
                int page = LoopAppPage;
                SideTabs.Items.Insert(page, new AntdUI.SegmentedItem { Text = "LoopApp" });
                _loopAppTab = true;
                _loopAppSeenUtc = DateTime.UtcNow;
                if (_filePage >= page) _filePage++;
                StartSideIdle();
            }
            ShowSidePage(LoopAppPage);
            LoopAppViewSlot.Reload();
        }

        /// <summary>会话聊天区：Worker/Loop 各自的 ChatFlow（/fork 浮层按它的轮次列起点）。</summary>
        internal abstract ChatFlowControl ChatArea { get; }

        /// <summary>
        /// 冷历史退出时把旧轮次落定成「收起」：冷加载期间轮次的 ThinkingExpanded 未设值（null = 按时间线兜底展开），
        /// 只清 ColdLoad 会让旧轮次失去收起依据、发送新消息后整屏折叠头自动弹开（用户反馈）。
        /// 用户手动点开过的轮次/分段已有显式状态，保留不动。
        /// </summary>
        internal static void LeaveColdLoad(IEnumerable<ChatTurn> turns)
        {
            if (turns == null) return;
            foreach (var turn in turns)
            {
                if (turn == null) continue;
                turn.ThinkingExpanded ??= false;
                turn.ColdLoad = false;
            }
        }

        /// <summary>
        /// 用户消息先落本地再发（Worker/Loop 同一套）：不等 A/I 回包，回车即在聊天区出现；
        /// 回包里的同一轮由 RemoteTurnAligner 按正文认领，不会重复。
        /// </summary>
        protected void EchoUserTurn(string text, bool thinkingExpanded)
        {
            if (string.IsNullOrWhiteSpace(text) || ChatArea?.DataSource is not { } book) return;
            book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", text),
                // 必须有 Assistant：AssistantText 的 setter 只在它非空时写入，回包的正文否则会丢
                Assistant = new ChatMessage("assistant", ""),
                Streaming = true,
                ThinkingExpanded = thinkingExpanded
            });
        }

        /// <summary>
        /// 把一条宿主提示投进本会话队列（不冒充用户输入）：Worker 走 A 的 notice 接口，Loop 直接进壳内队列。
        /// 返回 false = 会话不在线/不认识，调用方据此提示失败。
        /// </summary>
        protected abstract Task<bool> PostHostNoticeAsync(string text, string kind);

        /// <summary>/loopapp：把生成指示作为宿主提示交给本会话的 agent，用 LoopApp 工具做成单页界面。</summary>
        protected async Task RunLoopAppAsync(string request)
        {
            try
            {
                if (!await PostHostNoticeAsync(SessionView.LoopAppInstruction(request), "loopapp"))
                {
                    Notify(Localization.T("未执行"), Localization.T("会话不在线，稍后再试。"), error: true);
                    return;
                }
                Notify(Localization.T("已交给会话执行"), request);
            }
            catch (Exception ex)
            {
                AppLog.Error("执行 /loopapp 失败", ex);
                Notify(Localization.T("未执行"), ex.Message, error: true);
            }
        }

        /// <summary>
        /// /fork 的起点选择：在命令浮层里列出可复制的轮次（最近的在最上面，正在跑的那一轮不列）。
        /// 选一轮就开一个空的分叉会话；用户不选、继续写首条消息时由 <see cref="TryForkCommand"/> 从当前轮分叉。
        /// </summary>
        private void ShowForkChoices()
        {
            _forkChoices.Clear();
            var candidates = new List<ChatTurn>();
            foreach (var turn in ChatArea?.DataSource?.Turns ?? [])
                if (turn?.User != null && !turn.Notice && !turn.Streaming) candidates.Add(turn);
            if (candidates.Count == 0)
            {
                CommandPopupControl.Close();
                return;
            }
            var items = new List<(string Command, string Description)>(candidates.Count);
            for (int i = candidates.Count - 1; i >= 0; i--)
            {
                string label = (i + 1) + "/" + candidates.Count;
                _forkChoices.Add((label, candidates[i]));
                items.Add((label, global::OpenLoop.Core.Agent.PromptTemplate.OneLine(candidates[i].UserBody, 90)));
            }
            CommandPopupControl.Open(items, Localization.T("选一轮作为分叉起点（含该轮）；直接接着写首条消息则从当前轮开始"));
            CommandPopupControl.PlaceAbove(InputArea);
        }

        /// <summary>/fork 的公共骨架（Worker/Loop 同一套）：带首条消息就从当前轮分叉并发出这条消息；不带消息只开空会话。</summary>
        protected bool TryForkCommand(string text, Action<string, ChatTurn> fork)
        {
            fork(text[5..].Trim(), null);
            return true;
        }

        /// <summary>/loopapp 的公共骨架（Worker/Loop 同一套）：只带命令名开侧栏页，带了描述交给本会话 agent 生成。</summary>
        protected bool TryLoopAppCommand(string text)
        {
            string request = text[8..].Trim();
            if (request.Length == 0) ShowLoopAppPage();
            else _ = RunLoopAppAsync(request);
            return true;
        }

        /// <summary>/btw 的公共骨架（Worker/Loop 同一套）：缺请求只提示，否则起一次旁路。</summary>
        protected bool TryBtwCommand(string text)
        {
            string request = text[4..].Trim();
            if (request.Length == 0)
            {
                Notify(Localization.T("缺少请求"),
                    Localization.T("/btw 后面要写具体请求，例如：/btw 顺便看看还有哪些调用点。"), error: true);
                return false;
            }
            RunSideWork(request);
            return true;
        }

        /// <summary>
        /// /complain 的公共骨架（Worker/Loop 同一套）：缺内容只提示，否则用 <paramref name="compose"/> 按角色
        /// 拼出反馈正文、交给 <paramref name="deliver"/>（Worker 转给 Loop 会话，Loop 起自己的反馈会话）。
        /// </summary>
        protected bool TryComplainCommand(string text, Func<string, string> compose, Action<string> deliver)
        {
            string complaint = text[9..].Trim();
            if (complaint.Length == 0)
            {
                Notify(Localization.T("缺少内容"),
                    Localization.T("/complain 后面要写具体不满，例如：/complain 它没查调用点就改了方法签名。"), error: true);
                return false;
            }
            deliver(compose(complaint));
            return true;
        }

        /// <summary>/puppet 的公共骨架（Worker/Loop 同一套）：只带命令名开右侧清单，带了 action 交给本会话执行。</summary>
        protected bool TryPuppetCommand(string text)
        {
            string request = text[7..].Trim();
            if (request.Length == 0) ShowPuppetActions();
            else _ = RunPuppetActionAsync(request);
            return true;
        }

        /// <summary>
        /// /compact 的公共骨架（Worker/Loop 同一套）：运行中或正在压缩时只提示、不排队；
        /// 真正的压缩交给各自的 <see cref="CompactContextAsync"/>。
        /// </summary>
        protected bool TryCompactCommand()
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

        /// <summary>
        /// /new 的公共骨架（Worker/Loop 同一套）：/new host 走「开一个 Loop 会话」的回调，
        /// 其余走「开一个同工作区会话」的回调（Loop 里两者是同一个动作）。
        /// </summary>
        protected bool TryNewCommand(string text, Action<string> newSession, Action<string> newLoopSession)
        {
            string request = text[4..].Trim();
            if (SessionView.HostTarget(request, out string rest)) newLoopSession(rest);
            else newSession(request);
            return true;
        }

        /// <summary>起一次旁路（Worker/Loop 各自的右侧栏实现）。</summary>
        protected abstract void RunSideWork(string request);

        /// <summary>把较早的消息换成摘要（/compact 的执行体）。</summary>
        protected abstract Task CompactContextAsync();

        /// <summary>把 /puppet 的动作作为协作提示交给本会话的 agent 执行。</summary>
        protected abstract Task RunPuppetActionAsync(string request);

        /// <summary>
        /// 宿主推来的后台命令明细：有命令在跑就把「后台」页插回原位（不动用户正看的页），
        /// 没有就交给闲置计时收回——「后台」页默认不存在。
        /// </summary>
        protected void ApplyTasks(IReadOnlyList<BackgroundTaskView> tasks)
        {
            TasksViewSlot?.SetTasks(tasks);
            bool running = tasks != null && tasks.Count > 0;
            bool started = running && !_tasksRunning;
            bool finished = !running && _tasksRunning;
            _tasksRunning = running;
            if (running)
            {
                if (!_tasksTab)
                {
                    int page = TasksPage;
                    int selected = SideTabs.SelectIndex;
                    SideTabs.Items.Insert(page, new AntdUI.SegmentedItem { Text = Localization.T("后台") });
                    _tasksTab = true;
                    if (_filePage >= page) _filePage++;
                    StartSideIdle();
                    // 插在用户正看的页前面时把选择一起右移，别让内容与标签错位
                    if (selected >= page) SideTabs.SelectIndex = selected + 1;
                    // 插页可能让控件自己重置选中：按当前下标重算一次可见性，别让页内容与标签错位
                    UpdateSideVisibility(SideTabs.SelectIndex);
                }
                _tasksSeenUtc = DateTime.UtcNow;
                // 后台任务刚起来且右侧栏开着：自动切到「后台」页让用户看到进度；侧栏收着不去展开
                if (started && !UpperSplit.Panel2Collapsed && SideTabs.SelectIndex != TasksPage)
                    ShowSidePage(TasksPage, promote: false);
                return;
            }
            // 全部后台任务收尾：自动收掉「后台」页；还停在那一页就切回详情页
            if (finished && _tasksTab) CloseTasksPage();
        }

        /// <summary>启用旁路：把「旁路」页签插到「明细」之后并切过去（默认没有这一页）。</summary>
        protected void ShowSideWorkPage()
        {
            if (_sideWorkPage < 0)
            {
                SideTabs.Items.Insert(1, new AntdUI.SegmentedItem { Text = Localization.T("TabSideWork") });
                _sideWorkPage = 1;
                if (_filePage >= _sideWorkPage) _filePage++;
                StartSideIdle();
            }
            _sideWorkSeenUtc = DateTime.UtcNow;
            ShowSidePage(_sideWorkPage);
        }

        /// <summary>收起「旁路」页：摘掉标签、清空并暂停页面（下次 /btw 再插回）。</summary>
        private void CloseSideWorkPage()
        {
            if (_sideWorkPage < 0) return;
            if (SideWorkSlot.Busy)
            {
                Notify(Localization.T("旁路任务进行中"), Localization.T("等当前旁路任务结束后再关闭。"), error: true);
                return;
            }
            int page = _sideWorkPage;
            _sideWorkPage = -1;
            // 暂停态下清空只记脏标记、旧渲染行还留在池里：先清数据，再恢复一次渲染把行释放掉
            // （顺序不能反：先恢复会按旧内容整表重排一遍 markdown，白花时间）
            SideWorkSlot.Reset();
            SideWorkSlot.SetActive(true);
            SideWorkSlot.SetActive(false);
            RemoveSidePage(page, SideWorkSlot);
        }

        /// <summary>
        /// 收起「网页」页：摘掉标签、隐藏页面；实例留着，闲置到点由 <c>IdleExpired</c> 销毁。
        /// 与右键「关闭网页」的区别就在这里——那个是立刻销毁。
        /// </summary>
        protected void CollapseBrowserPage()
        {
            var browser = BrowserSlot;
            if (browser == null || _browserTabHidden) return;

            int selected = SideTabs.SelectIndex;
            if (SideTabs.Items.Count > BrowserPage) SideTabs.Items.RemoveAt(BrowserPage);
            if (_filePage > BrowserPage) _filePage--;
            _browserTabHidden = true;
            browser.Visible = false;
            browser.MarkCollapsed();
            ShowSidePage(selected == BrowserPage ? 0 : Math.Max(0, selected > BrowserPage ? selected - 1 : selected));
        }

        protected void StartSideIdle()
        {
            _sideIdle ??= CreateSideIdle();
            _sideIdle.Start();
        }

        private System.Windows.Forms.Timer CreateSideIdle()
        {
            var timer = new System.Windows.Forms.Timer { Interval = SideIdleCheckMs };
            timer.Tick += (s, e) => CheckSideIdle();
            return timer;
        }

        /// <summary>一分钟看一次：正在看的那一页算在用，没在看的到点收回。</summary>
        private void CheckSideIdle()
        {
            if (Closed) { _sideIdle?.Stop(); return; }
            if (!_puppetTab && !_loopAppTab && !_tasksTab && _sideWorkPage < 0) { _sideIdle?.Stop(); return; }

            bool onScreen = !UpperSplit.Panel2Collapsed;
            int selected = SideTabs.SelectIndex;
            if (onScreen && _puppetTab && selected == PuppetPage) _puppetSeenUtc = DateTime.UtcNow;
            if (onScreen && _loopAppTab && selected == LoopAppPage) _loopAppSeenUtc = DateTime.UtcNow;
            // 还在跑的命令不算闲置：明细页只在该收的时候收
            if (_tasksTab && (onScreen && selected == TasksPage || TasksViewSlot?.HasTasks == true))
                _tasksSeenUtc = DateTime.UtcNow;
            // 旁路正在跑不算闲置；摆在前台算在用
            if (_sideWorkPage >= 0 && (SideWorkSlot.Busy || onScreen && selected == _sideWorkPage))
                _sideWorkSeenUtc = DateTime.UtcNow;

            int limit = LoopAppLayout.IdleMinutes(SideWorkspace);
            var now = DateTime.UtcNow;
            if (limit <= 0)
            {
                _puppetSeenUtc = _loopAppSeenUtc = _tasksSeenUtc = _sideWorkSeenUtc = now;
                return;
            }
            if (_puppetTab && (now - _puppetSeenUtc).TotalMinutes >= limit) ClosePuppetPage();
            if (_loopAppTab && (now - _loopAppSeenUtc).TotalMinutes >= limit) CloseLoopAppPage();
            if (_tasksTab && (now - _tasksSeenUtc).TotalMinutes >= limit) CloseTasksPage();
            if (_sideWorkPage >= 0 && (now - _sideWorkSeenUtc).TotalMinutes >= limit) CloseSideWorkPage();
        }

        private void ClosePuppetPage()
        {
            if (!_puppetTab) return;
            int page = PuppetPage;
            _puppetTab = false;
            RemoveSidePage(page, PuppetView);
        }

        private void CloseLoopAppPage()
        {
            if (!_loopAppTab) return;
            int page = LoopAppPage;
            _loopAppTab = false;
            RemoveSidePage(page, LoopAppViewSlot);
        }

        /// <summary>收起「后台」页：标签、明细一起收，再要用时等下一次后台命令重新插入。</summary>
        private void CloseTasksPage()
        {
            if (!_tasksTab) return;
            int page = TasksPage;
            _tasksTab = false;
            RemoveSidePage(page, TasksViewSlot);
        }

        /// <summary>摘掉按需插入的一页：标签、页面一起收，选择退到相邻页。</summary>
        private void RemoveSidePage(int page, Control view)
        {
            int selected = SideTabs.SelectIndex;
            if (SideTabs.Items.Count > page) SideTabs.Items.RemoveAt(page);
            if (_filePage > page) _filePage--;
            view.Visible = false;
            int next = selected == page ? 0 : Math.Max(0, selected > page ? selected - 1 : selected);
            ShowSidePage(next, promote: false);
        }

        /// <summary>视图销毁时停掉回收计时（Designer 的 Dispose 调这里）。</summary>
        protected void StopSideIdle()
        {
            _sideIdle?.Stop();
            _sideIdle?.Dispose();
            _sideIdle = null;
        }
    }
}
