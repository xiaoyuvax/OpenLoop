using System.Threading.Tasks;
using System.Windows.Forms;

namespace OpenLoop.App
{
    /// <summary>
    /// 侧栏页管理的共用实现见 <see cref="ChatViewBase"/>；这里只补 Worker 会话自己的接点：
    /// 工作区取当前会话、关窗判定只看控件释放。
    /// </summary>
    public partial class SessionView
    {
        protected override AntdUI.Segmented SideTabs => _sideTabs;
        protected override SplitContainer UpperSplit => _upperSplit;
        protected override Panel SideHost => _sideHost;
        protected override PuppetActionView PuppetView => _puppetView;
        protected override LoopAppView LoopAppViewSlot => _loopAppView;
        internal override BackgroundTasksView TasksViewSlot => _tasksView;

        protected override BrowserView BrowserSlot
        {
            get => _browser;
            set => _browser = value;
        }

        protected override string SideWorkspace => Session?.Workspace ?? "";
        protected override bool Closed => IsDisposed;
        protected override void RequestFullView() => NeedsFullView?.Invoke();
        internal override ChatFlow.ChatFlowControl ChatArea => _chat;

        protected override TableLayoutPanel Toolbar => _toolbar;
        protected override FlowLayoutPanel ToolbarFlow => _toolbarRight;
        protected override bool NarrowEnabled => _settings?.Invoke()?.NarrowMode == true;

        protected override async Task<bool> PostHostNoticeAsync(string text, string kind)
            => await Client.NoticeAsync(Session.Id, text, kind) != null;
    }
}
