using System.ComponentModel;
using Puppet.Core;
using Puppet.Core.AppAgent;
using Puppet.Core.Extentions;
using OpenLoop.Service.OpenUI;

namespace OpenLoop.App
{
    /// <summary>
    /// 「网页」页的呈现方式与收起：
    /// LoopApp 打开后按内容决定留在竖版右侧栏还是搬进独立窗口；任务做完可以收起（隐藏页面 → 关窗 → 收标签），
    /// 实例先留着，闲置超过账本 limit.browser_idle 分钟才销毁。
    /// 判定与阈值在 <see cref="LoopAppLayout"/>（纯函数，可单测），这里只负责量、搬、收。
    /// </summary>
    public partial class BrowserView
    {
        /// <summary>收起后的闲置检查节拍：一分钟看一次就够，别为回收策略拉高 CPU。</summary>
        private const int IdleCheckMs = 60_000;

        /// <summary>页面还在渲染、量不出内容时的补量间隔。</summary>
        private const int LayoutRetryMs = 500;

        private System.Windows.Forms.Timer _idleTimer;
        private System.Windows.Forms.Timer _layoutRetry;
        private DateTime _lastUsedUtc = DateTime.UtcNow;

        /// <summary>上次是「按内容判定」搬进独立窗口的：用户手动搬的不跟着内容回来。</summary>
        private bool _autoUndocked;

        /// <summary>用户自己关过独立窗口（或主动停靠）：这一页期间不再按内容自动浮出去。</summary>
        private bool _userDocked;

        /// <summary>代码要求把独立窗口搬回侧栏（内容变窄 / 显式 dock）：这次关窗不销毁页面。</summary>
        private bool _docking;

        /// <summary>最近一次被用到的时刻（导航、执行脚本、截图都记）。</summary>
        [PuppetIgnore] public DateTime LastUsedUtc => _lastUsedUtc;

        /// <summary>收起时问宿主能不能收标签（宿主实现：隐藏「网页」页）。</summary>
        [PuppetIgnore] public Action CollapseRequested { get; set; }

        /// <summary>闲置到点：宿主应该把这个实例整个销毁（与用户右键「关闭网页」同一条路）。</summary>
        [PuppetIgnore] public Action IdleExpired { get; set; }

        /// <summary>记一次使用：收起的实例按它判断闲置了多久。</summary>
        internal void Touch() => _lastUsedUtc = DateTime.UtcNow;

        /// <summary>页面被收起来了：开始盯闲置时长（只有看不见的实例需要回收）。</summary>
        internal void MarkCollapsed()
        {
            Touch();
            _idleTimer ??= CreateIdleTimer();
            _idleTimer.Start();
        }

        /// <summary>页面又露出来了：停止回收计时。</summary>
        internal void MarkShown()
        {
            _idleTimer?.Stop();
            Touch();
        }

        private System.Windows.Forms.Timer CreateIdleTimer()
        {
            var timer = new System.Windows.Forms.Timer { Interval = IdleCheckMs };
            timer.Tick += (s, e) =>
            {
                if (IsDisposed) { timer.Stop(); return; }
                // 露着的（含独立窗口）一直算在用：用户可能正盯着它
                if (Visible || IsUndocked) { Touch(); return; }

                int limit = LoopAppLayout.IdleMinutes(LoopAppLayout.WorkspaceOf(_loopAppsRoot));
                if (limit <= 0) { Touch(); return; }
                double idleMinutes = (DateTime.UtcNow - _lastUsedUtc).TotalMinutes;
                if (idleMinutes < limit) return;

                timer.Stop();
                AppLog.Info($"网页页闲置 {idleMinutes:0} 分钟（上限 {limit} 分钟），销毁 WebView2 实例");
                IdleExpired?.Invoke();
            };
            return timer;
        }

        /// <summary>导航完成：LoopApp 页面按内容决定停靠还是独立窗口。</summary>
        private void OnNavigationCompleted()
        {
            if (IsDisposed) return;
            // 事件在 WebView2 的回调里：量 DOM 要跑脚本，等事件返回再量
            RunLater(() =>
            {
                ApplyLayout(retry: true);
                ApplyCloseKey();
                // 锁定层由 AddScriptToExecuteOnDocumentCreated 常驻注入（每个新文档解析前就跑），
                // 这里不再补注入：补注入之前用户仍能点，且会重复换脚本。
            });
        }

        /// <summary>排到界面消息队列末尾（句柄还没建就直接跑，别把判定丢掉）。</summary>
        private void RunLater(Action action)
        {
            if (!IsHandleCreated) { action(); return; }
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { action(); }
        }

        /// <summary>
        /// 按 agent 指定（<c>window</c>）、app.json 声明与 DOM 实测决定停靠还是独立窗口。
        /// agent 显式指定优先，其次看声明，没声明就看内容多寡；用户自己关过窗就不再自动浮出。
        /// </summary>
        /// <param name="retry">量不到内容（页面还在渲染）时补量一次：<c>ui.ready</c> 可能晚于导航完成。</param>
        private void ApplyLayout(bool retry = false)
        {
            if (IsDisposed || _userDocked) return;
            string slug = LoopAppSlug();
            if (slug.Length == 0) return;

            var hint = LoopAppLayout.ReadHint(Path.Combine(_loopAppsRoot, slug, "app.json"));
            // agent 显式指定了停靠方式：不必量 DOM
            var content = _windowMode.Length == 0
                ? LoopAppLayout.ParseContent(
                    Eval(LoopAppLayout.MeasureScript, out string value, out _) ? value : null)
                : null;

            if (_windowMode.Length == 0 && hint == null && content == null)
            {
                // 页面还没画出来：半秒后只再量一次，别让判定变成轮询
                if (retry) ScheduleLayoutRetry();
                return;
            }

            if (LoopAppLayout.PreferFloat(hint, content, _windowMode))
            {
                if (IsUndocked) return;
                ToFloat(hint?.Width ?? 0, hint?.Height ?? 0);
                _autoUndocked = _windowMode.Length == 0;
                return;
            }

            // 内容变窄了、或 agent 显式指定 dock：搬回来；用户自己搬的（非显式）不动
            if (_windowMode.Length == 0 && !_autoUndocked) return;
            if (IsUndocked) BringBack();
            _autoUndocked = false;
        }

        private void ScheduleLayoutRetry()
        {
            if (_layoutRetry != null) return;
            var timer = new System.Windows.Forms.Timer { Interval = LayoutRetryMs };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                timer.Dispose();
                _layoutRetry = null;
                ApplyLayout();
            };
            _layoutRetry = timer;
            timer.Start();
        }

        /// <summary>搬进独立窗口；声明了尺寸就按它开窗（太小照默认大小）。</summary>
        private void ToFloat(int width, int height)
        {
            OnUi(() =>
            {
                if (!IsUndocked) Undock();
                else WindowFocus.ShowOrActivate(_undocked);
                if (IsUndocked && width >= 480 && height >= 360)
                {
                    _undocked.Size = new Size(Dip(width), Dip(height));
                    CenterOnScreen();
                }
            });
        }

        /// <summary>当前 LoopApp 的应用目录名（URL 不是 LoopApp 时返回空串）。</summary>
        private string LoopAppSlug() => IsLoopAppPage ? SlugOf(Url) : "";

        /// <summary>
        /// 收起网页页：先隐藏页面内容，再把独立窗口搬回来关掉，最后收起标签。
        /// 实例留着不销毁——销毁交给闲置回收（账本 limit.browser_idle）。
        /// </summary>
        internal void HideAndCollapse()
        {
            OnUi(() =>
            {
                Navigate("about:blank", out _);
                _docking = true;   // 收起不是销毁：实例留着等闲置回收
                if (IsUndocked) _undocked.Close();
                _autoUndocked = false;
                Touch();
                CollapseRequested?.Invoke();
            });
        }

        [PuppetAction(Desc = "收起本会话的 LoopApp：隐藏页面 → 关掉独立窗口 → 收起「网页」标签；实例留着，闲置到点再销毁")]
        public OperationResult LoopAppClose()
        {
            HideAndCollapse();
            return OperationResult.Success(Localization.T("已收起网页页"));
        }

        /// <summary>视图销毁时停掉回收计时（Designer 的 Dispose 调这里）。</summary>
        private void StopIdleTimer()
        {
            _idleTimer?.Stop();
            _idleTimer?.Dispose();
            _idleTimer = null;
            _layoutRetry?.Stop();
            _layoutRetry?.Dispose();
            _layoutRetry = null;
        }
    }
}
