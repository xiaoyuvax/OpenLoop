using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ChatFlow;
using OpenLoop.Core.Tools.Builtin;
using OpenLoop.Service.OpenUI;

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

        /// <summary>「后台」页闲置期限（分钟）：用户反馈的固定值，不走 limit.browser_idle。</summary>
        private const int TasksIdleMinutes = 30;

        /// <summary>「网页」标签被收起了，但 WebView2 实例还留着（再打开时重新插回标签）。</summary>
        protected bool _browserTabHidden;

        private System.Windows.Forms.Timer _sideIdle;
        protected DateTime _puppetSeenUtc;
        protected DateTime _loopAppSeenUtc;
        protected DateTime _tasksSeenUtc;

        protected abstract AntdUI.Segmented SideTabs { get; }
        protected abstract SplitContainer UpperSplit { get; }
        protected abstract Panel SideHost { get; }
        protected abstract PuppetActionView PuppetView { get; }
        protected abstract LoopAppView LoopAppViewSlot { get; }
        internal abstract BackgroundTasksView TasksViewSlot { get; }
        protected abstract BrowserView BrowserSlot { get; set; }
        protected abstract string SideWorkspace { get; }
        protected abstract bool Closed { get; }

        /// <summary>把新建的浏览器接成这个会话的 LoopApp 宿主（两侧 owner 与队列落点不同）。</summary>
        protected abstract void AttachLoopApp(BrowserView browser);

        protected abstract void UpdateSideVisibility(int index);
        protected abstract void OnToggleSide(object sender, EventArgs e);

        /// <summary>需要侧栏时先把本会话从平铺方块里挂回普通标签页。</summary>
        protected abstract void RequestFullView();

        /// <summary>通知条：两侧的标题与样式不同，措辞口径一致。</summary>
        protected abstract void Notify(string title, string text, bool error = false);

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
                AttachLoopApp(BrowserSlot);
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
            if (BrowserSlot == null) return;
            int selected = SideTabs.SelectIndex;
            // 标签已经被收起（实例还留着）时不再摘一次，否则删掉的是别人
            if (SideTabs.Items.Count > BrowserPage) SideTabs.Items.RemoveAt(BrowserPage);
            if (_filePage > BrowserPage) _filePage--;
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
            if (e.Button != MouseButtons.Right || BrowserSlot == null) return;
            var items = new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localization.T("关闭网页")) { ID = "closebrowser" }
            };
            AntdUI.ContextMenuStrip.open(SideTabs, item =>
            {
                if (item?.ID == "closebrowser") CloseBrowserPage();
            }, items);
        }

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

        /// <summary>
        /// 宿主推来的后台命令明细：有命令在跑就把「后台」页插回原位（不动用户正看的页），
        /// 没有就交给闲置计时收回——「后台」页默认不存在。
        /// </summary>
        protected void ApplyTasks(IReadOnlyList<BackgroundTaskView> tasks)
        {
            TasksViewSlot?.SetTasks(tasks);
            if (tasks == null || tasks.Count == 0) return;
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
        }

        /// <summary>启用旁路：把「旁路」页签插到「明细」之后并切过去（默认没有这一页）。</summary>
        protected void ShowSideWorkPage()
        {
            if (_sideWorkPage < 0)
            {
                SideTabs.Items.Insert(1, new AntdUI.SegmentedItem { Text = Localization.T("TabSideWork") });
                _sideWorkPage = 1;
                if (_filePage >= _sideWorkPage) _filePage++;
            }
            ShowSidePage(_sideWorkPage);
        }

        /// <summary>旁路结果已落成会话页：收起侧栏这一页，没有旁路时就该看不见它。</summary>
        protected void HideSideWorkPage()
        {
            if (_sideWorkPage < 0) return;
            int selected = SideTabs.SelectIndex;
            int removed = _sideWorkPage;
            SideTabs.Items.RemoveAt(removed);
            _sideWorkPage = -1;
            if (_filePage > removed) _filePage--;
            if (selected < removed) return;
            int next = Math.Max(0, selected - 1);
            SideTabs.SelectIndex = next;
            UpdateSideVisibility(next);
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
            if (!_puppetTab && !_loopAppTab && !_tasksTab) { _sideIdle?.Stop(); return; }

            bool onScreen = !UpperSplit.Panel2Collapsed;
            int selected = SideTabs.SelectIndex;
            if (onScreen && _puppetTab && selected == PuppetPage) _puppetSeenUtc = DateTime.UtcNow;
            if (onScreen && _loopAppTab && selected == LoopAppPage) _loopAppSeenUtc = DateTime.UtcNow;
            // 还在跑的命令不算闲置：明细页只在该收的时候收
            if (_tasksTab && (onScreen && selected == TasksPage || TasksViewSlot?.HasTasks == true))
                _tasksSeenUtc = DateTime.UtcNow;

            int limit = LoopAppLayout.IdleMinutes(SideWorkspace);
            var now = DateTime.UtcNow;
            if (_puppetTab && (now - _puppetSeenUtc).TotalMinutes >= limit) ClosePuppetPage();
            if (_loopAppTab && (now - _loopAppSeenUtc).TotalMinutes >= limit) CloseLoopAppPage();
            if (_tasksTab && (now - _tasksSeenUtc).TotalMinutes >= TasksIdleMinutes) CloseTasksPage();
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
