using OpenLoop.Service.OpenUI;

namespace OpenLoop.App
{
    /// <summary>
    /// 按命令打开、闲置到点自动收回的侧栏页（Puppet / LoopApp，默认不存在）。
    /// 与「网页」页同一套闲置策略：看得见就一直算在用，收回后超过账本 <c>limit.browser_idle</c> 分钟再摘掉。
    /// </summary>
    public partial class SessionView
    {
        /// <summary>闲置检查节拍：一分钟看一次就够，别为回收策略拉高 CPU。</summary>
        private const int SideIdleCheckMs = 60_000;

        private System.Windows.Forms.Timer _sideIdle;
        private DateTime _puppetSeenUtc;
        private DateTime _loopAppSeenUtc;

        private void StartSideIdle()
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
            if (IsDisposed) { _sideIdle?.Stop(); return; }
            if (!_puppetTab && !_loopAppTab) { _sideIdle?.Stop(); return; }

            bool onScreen = !_upperSplit.Panel2Collapsed;
            int selected = _sideTabs.SelectIndex;
            if (onScreen && _puppetTab && selected == PuppetPage) _puppetSeenUtc = DateTime.UtcNow;
            if (onScreen && _loopAppTab && selected == LoopAppPage) _loopAppSeenUtc = DateTime.UtcNow;

            int limit = LoopAppLayout.IdleMinutes(Session?.Workspace ?? "");
            var now = DateTime.UtcNow;
            if (_puppetTab && (now - _puppetSeenUtc).TotalMinutes >= limit) ClosePuppetPage();
            if (_loopAppTab && (now - _loopAppSeenUtc).TotalMinutes >= limit) CloseLoopAppPage();
        }

        private void ClosePuppetPage()
        {
            if (!_puppetTab) return;
            int page = PuppetPage;
            _puppetTab = false;
            RemoveSidePage(page, _puppetView);
        }

        private void CloseLoopAppPage()
        {
            if (!_loopAppTab) return;
            int page = LoopAppPage;
            _loopAppTab = false;
            RemoveSidePage(page, _loopAppView);
        }

        /// <summary>摘掉按需插入的一页：标签、页面一起收，选择退到相邻页。</summary>
        private void RemoveSidePage(int page, Control view)
        {
            int selected = _sideTabs.SelectIndex;
            if (_sideTabs.Items.Count > page) _sideTabs.Items.RemoveAt(page);
            if (_filePage > page) _filePage--;
            view.Visible = false;
            int next = selected == page ? 0 : Math.Max(0, selected > page ? selected - 1 : selected);
            ShowSidePage(next, promote: false);
        }

        /// <summary>视图销毁时停掉回收计时（Designer 的 Dispose 调这里）。</summary>
        private void StopSideIdle()
        {
            _sideIdle?.Stop();
            _sideIdle?.Dispose();
            _sideIdle = null;
        }
    }
}
