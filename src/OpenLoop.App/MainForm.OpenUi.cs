using System.ComponentModel;
using Puppet.Core;
using Puppet.Core.AppAgent;
using OpenLoop.Core.Agent;
using OpenLoop.Service.OpenUI;

namespace OpenLoop.App
{
    /// <summary>
    /// agent 侧 LoopApp 的壳内入口：把「按会话 id 找浏览器」做成 Puppet 实例 <c>MainForm</c> 上的动作。
    ///
    /// 为什么不直接调 <c>LoopApp-&lt;会话id&gt;</c>：那个实例活在某个会话的「网页」页里，
    /// 而 agent 的第一次 open 恰恰发生在「网页」页还不存在的时候——先有实例才能建页，鸡生蛋。
    /// 这里只做一件事：按 owner 找到（或建出）那个会话的浏览器，再转给它自己的实例。
    /// 传进来的 sessionId 来自工具构造时注入的本会话 id，不是模型给的参数；
    /// 而且它只会找到那一个会话的浏览器——跨会话在形状上仍然不可表达。
    ///
    /// 两种会话都要认：Worker 在 <c>_sessions</c>，Loop 在 <c>_loops</c>（键是 workspace|sessionId）。
    /// </summary>
    public partial class MainForm
    {
        /// <summary>按会话 id 打开它自己的 LoopApp（应用不存在时不会凭空建）。</summary>
        [PuppetAction(Desc = "打开某个会话自己的 LoopApp；sessionId 为空=当前会话；window=dock|float|auto；closeKey 是独立窗口的关闭键")]
        public OperationResult LoopAppOpenFor(string sessionId, string name, string window = null, string closeKey = null)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppOpen(name, window, closeKey));

        /// <summary>在某个会话自己的 LoopApp 里执行 JS。</summary>
        [PuppetAction(Desc = "在某个会话自己的 LoopApp 里执行 JS；sessionId 为空=当前会话")]
        public OperationResult LoopAppEvalFor(string sessionId, string js)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppEval(js));

        /// <summary>直接把 markdown 表格渲染进某个会话自己的浏览器（不写盘，最快）。</summary>
        [PuppetAction(Desc = "把 markdown 表格直接渲染进某个会话自己的浏览器（不写盘）；sessionId 为空=当前会话；window=dock|float")]
        public OperationResult LoopAppTableFor(string sessionId, string markdown, string window = null)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppTable(markdown, window));

        /// <summary>重新加载某个会话自己的 LoopApp（改完文件用这个）。</summary>
        [PuppetAction(Desc = "重新加载某个会话自己的 LoopApp；sessionId 为空=当前会话")]
        public OperationResult LoopAppReloadFor(string sessionId)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppReload());

        /// <summary>截取某个会话自己的 LoopApp。</summary>
        [PuppetAction(Desc = "截取某个会话自己的 LoopApp；sessionId 为空=当前会话")]
        public OperationResult LoopAppShotFor(string sessionId)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppShot());

        /// <summary>把某个会话自己的 LoopApp 搬进独立窗口（可顺带指定关闭键）。</summary>
        [PuppetAction(Desc = "把某个会话自己的 LoopApp 搬进独立窗口；sessionId 为空=当前会话；closeKey 是关闭键")]
        public OperationResult LoopAppUndockFor(string sessionId, string closeKey = null)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppUndock(closeKey));

        /// <summary>把某个会话自己的 LoopApp 搬回右侧栏。</summary>
        [PuppetAction(Desc = "把某个会话自己的 LoopApp 搬回右侧栏；sessionId 为空=当前会话")]
        public OperationResult LoopAppDockFor(string sessionId)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppDock());

        /// <summary>锁定/解锁某个会话自己的 LoopApp。</summary>
        [PuppetAction(Desc = "锁定/解锁某个会话自己的 LoopApp；sessionId 为空=当前会话")]
        public OperationResult LoopAppInteractFor(string sessionId, bool enabled)
            => OnLoopAppBrowser(sessionId, browser => browser.LoopAppInteract(enabled));

        /// <summary>收起某个会话自己的 LoopApp：隐藏页面 → 关掉独立窗口 → 收起「网页」标签。</summary>
        [PuppetAction(Desc = "收起某个会话自己的 LoopApp（任务做完就收，实例闲置到点再销毁）；sessionId 为空=当前会话")]
        public OperationResult LoopAppCloseFor(string sessionId)
        {
            var browser = FindBrowserById(sessionId, create: false);
            return browser?.LoopAppClose() ?? OperationResult.Success(Localization.T("没有打开的网页页"));
        }

        /// <summary>某个会话的 LoopApp 状态：锁定/浮动/地址。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string LoopAppStateFor(string sessionId)
        {
            var browser = FindBrowserById(sessionId, create: false);
            return browser?.LoopAppState ?? Localization.T("没有网页页");
        }

        /// <summary>
        /// 找到会话的浏览器并把动作转给它。会话必须已经存在（Worker 或 Loop）：
        /// 找不到就拒绝，不会顺手新建一个会话。
        /// </summary>
        private OperationResult OnLoopAppBrowser(string sessionId, Func<BrowserView, OperationResult> action)
        {
            var browser = FindBrowserById(sessionId, create: true);
            if (browser == null)
                return OperationResult.Failure(string.IsNullOrWhiteSpace(sessionId)
                    ? Localization.T("没有打开的会话")
                    : string.Format(Localization.T("SessionNotFound"), sessionId));
            return action(browser);
        }

        /// <summary>
        /// 按 id 找那个会话的浏览器：先找 Worker 会话，再找 Loop 会话（Loop 的 id 形如 <c>loop-xxxx</c>）。
        /// <paramref name="create"/> = 没有「网页」页就建一个（会顺手接线）。
        /// 不切标签页：后台会话调工具不该把用户正看的东西换掉。
        ///
        /// <paramref name="sessionId"/> 为空**不再回落当前标签页**：会话级动作只认显式会话 id
        /// （agent 侧由宿主注入本会话 id，见 PuppetTool 的会话级动作名单）。
        /// 回落会让后台会话误改用户正看的那个会话（2026-12-11 实测 TCF 串台），
        /// 所以这里宁可返回空、让调用方报「没有打开的会话」。
        /// </summary>
        private BrowserView FindBrowserById(string sessionId, bool create)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return null;

            // 板身份带角色前缀（A- / I-），老会话是裸 id、老 Loop 是 loop- 前缀：按去掉前缀的键比
            string key = SessionKey(sessionId);
            var session = _sessions.FirstOrDefault(s => SessionKey(s.Id) == key);
            if (session != null)
            {
                var view = EnsureView(session);
                if (view == null) return null;
                if (create && !view.BrowserVisible) view.ShowBrowser();
                return view.Browser;
            }

            // Loop 会话：键是 workspace|sessionId，值里有视图与页面（老单例 id "loop" 靠 IdForLoop 的工作区散列认）
            var loop = _loops.Values.FirstOrDefault(e => e.View != null && IsSameSession(e.View.SessionId, e.View.Workspace, sessionId));
            if (loop.View == null)
            {
                // Loop 会话跑在 I，壳里可能还没为它开过页：按索引起一个不选中的页（不换掉用户正看的东西）
                var entry = LoopIndex.List().FirstOrDefault(l => IsSameSession(l.SessionId, l.Workspace, sessionId));
                if (entry == null) return null;
                var created = EnsureLoop(entry.Workspace, select: false, sessionId: entry.SessionId);
                if (created == null) return null;
                if (create && !created.BrowserVisible) created.ShowBrowser();
                return created.Browser;
            }
            if (create && !loop.View.BrowserVisible) loop.View.ShowBrowser();
            return loop.View.Browser;
        }

        /// <summary>Loop 会话 id 的比较：新 id 按去前缀的键，老单例 "loop" 按 IdForLoop 的工作区散列。</summary>
        private static bool IsSameSession(string candidate, string workspace, string sessionId)
            => SessionKey(candidate) == SessionKey(sessionId)
               || string.Equals(AgentIdentity.IdForLoop(candidate, workspace), sessionId, StringComparison.OrdinalIgnoreCase);

        /// <summary>会话 id 去掉角色/旧 Loop 前缀后的比较键（A-xxxx / I-xxxx / loop-xxxx / 裸 id 都归一）。</summary>
        private static string SessionKey(string sessionId)
        {
            string text = (sessionId ?? "").Trim();
            if (text.StartsWith("A-", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("I-", StringComparison.OrdinalIgnoreCase))
                text = text[2..];
            else if (text.StartsWith("loop-", StringComparison.OrdinalIgnoreCase))
                text = text["loop-".Length..];
            return text;
        }
    }
}
