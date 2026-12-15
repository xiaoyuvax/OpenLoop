using System.ComponentModel;
using OpenLoop.Service.Pending;

namespace OpenLoop.App
{
    /// <summary>
    /// 「网页」页 ↔ LoopApp：建浏览器时把它接成**本会话专属**的界面通道。
    ///
    /// 接线点只有一处（<see cref="SessionView.ShowBrowser"/> 建视图时），因为 BrowserView 一旦
    /// 绑定 owner 就不能改：换会话要换视图，否则页面能操作到别的会话。
    /// </summary>
    public partial class SessionView
    {
        /// <summary>把新建的浏览器接成这个会话的 LoopApp 宿主（owner 由 Session 决定，页面无从指定）；接线本体在 <see cref="ChatViewBase.AttachBrowser"/>。</summary>
        protected override string BrowserOwnerId => Session?.Id ?? "";
        protected override string BrowserWorkspace => Session?.Workspace ?? "";
        protected override string BrowserTitle => Session?.Title ?? "";
        protected override string BrowserModel => _model;
        protected override int BrowserQueueLength => _queue.Count;
        protected override string SubmitFromBrowserPage(string text) => SubmitFromPage(text, immediate: true);
        protected override bool StopFromBrowserPage() => Stop();

        /// <summary>
        /// 页面提交的落点：走用户点发送的同一条路径（运行中交给 A 的 Pending，空闲直接开一轮）。
        /// 与直接从输入框发送的区别只有一条——不碰输入框和附件，也不走 / 命令分流。
        /// </summary>
        /// <returns>一句给页面看的结果说明。</returns>
        internal string SubmitFromPage(string text, bool immediate = false)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return Localization.T("内容为空，没有提交");
            if (_running)
            {
                _ = EnqueueViaAAsync(text, _mode, immediate, null, null, fromUser: true);
                return Localization.T(immediate ? "SessionQueuedNextStep" : "SessionQueuedAfterTurn");
            }
            SendTask(_mode, text, null, fromComposer: false);
            return Localization.T("SessionSent");
        }

        /// <summary>页面能看到的队列长度（与队列控件同一口径）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int QueueLength => _queue.Count;
    }
}
