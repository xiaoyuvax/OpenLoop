using System.ComponentModel;

namespace OpenLoop.App
{
    /// <summary>
    /// Loop 会话的 LoopApp 接线：与 <c>SessionView.OpenUi</c> 同一套语义，
    /// 落点换成 Loop 自己的队列（<c>Send(text, immediate:false)</c>）。
    /// </summary>
    public partial class LoopView
    {
        /// <summary>把新建的浏览器接成这个 Loop 会话的 LoopApp 宿主；接线本体在 <see cref="ChatViewBase.AttachBrowser"/>。</summary>
        protected override string BrowserOwnerId => _sessionId;
        protected override string BrowserWorkspace => _workspace;
        protected override string BrowserTitle => Title;
        protected override string BrowserModel => _model;
        protected override int BrowserQueueLength => _queue.Count;
        protected override string SubmitFromBrowserPage(string text) => Send(text, immediate: true);
        protected override bool StopFromBrowserPage()
        {
            if (!_running) return false;
            Stop();
            return true;
        }

        /// <summary>页面能看到的队列长度（与队列控件同一口径）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int QueueCount => _queue.Count;
    }
}
