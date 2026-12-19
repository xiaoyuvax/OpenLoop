using Puppet.Core;
using Puppet.Core.AppAgent;

namespace OpenLoop.App
{
    /// <summary>
    /// 独立会话浮动窗口（拖出 tab 页的会话/平铺/表格/关系视图）。承载 ChatFlow。
    /// 不开窗口级 WS_EX_COMPOSITED：实测拖出后整窗合成与 ChatFlow 自身合成叠加会闪，建窗时带合成也压不住
    /// （运行时关合成对已建窗口不生效），故这里完全不设，重绘交给 ChatFlow 自己的合成。
    /// </summary>
    internal sealed class FloatingSessionForm : Form, IPuppet
    {
        [PuppetIgnore] string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        [PuppetIgnore] Common.Logging.ILog IPuppet.AgentLog => AppLog.Log;

        /// <summary>实例名带窗口文本（区分同开着多个浮动窗）；Puppet 只用于读合成位确认。</summary>
        string IPuppet.AgentInstanceName
        {
            get
            {
                string t = Text ?? "";
                return string.IsNullOrWhiteSpace(t) ? "FloatingSessionForm" : "Floating-" + t.Trim();
            }
        }

        private bool _puppetRegistered;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_puppetRegistered) return;
            PuppetRegistry.Register(this);
            _puppetRegistered = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_puppetRegistered)
            {
                PuppetRegistry.Unregister(((IPuppet)this).AgentInstanceName ?? GetType().Name);
                _puppetRegistered = false;
            }
            base.OnFormClosed(e);
        }

        /// <summary>读本浮动窗当前 ExStyle（含 WS_EX_COMPOSITED 位 0x02000000），供运行时确认合成开关状态。</summary>
        [PuppetAction(Desc = "读浮动窗当前扩展样式 ExStyle（含 WS_EX_COMPOSITED 位 0x2000000 即合成开）")]
        public long CompositedExStyle() => UiStyle.ExStyleOf(this);

        [PuppetAction(Desc = "读浮动窗 DWM cloak 状态（true=仍被遮住；正常显示后应为 false）")]
        public bool Cloaked() => UiStyle.IsCloaked(this);
    }
}
