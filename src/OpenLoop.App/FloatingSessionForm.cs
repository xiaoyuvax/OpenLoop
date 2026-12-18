using Puppet.Core;
using Puppet.Core.AppAgent;

namespace OpenLoop.App
{
    /// <summary>
    /// 独立会话浮动窗口（拖出 tab 页的会话/平铺/表格/关系视图）。承载 ChatFlow，与 MainForm 同一套
    /// WS_EX_COMPOSITED 开关：CreateParams 开（治首次显示白块）→ 首次显示后 OnVisibleChanged 延迟关一次（防 ChatFlow 文字闪烁）；
    /// 之后 Hide→Show 不再碰 ExStyle。逻辑见 UiStyle.SetComposited。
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

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED：整窗离屏合成后再显示，避免 Show/恢复时先露未绘制白区
                return cp;
            }
        }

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

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            // 只在首次显示时关一次合成（与 MainForm 同一套，见 MainForm.OnVisibleChanged 注释）。
            // 之后 Hide→Show 不再碰 ExStyle（RecreateHandle 重走建窗 / 运行时 SetWindowLong 加合成均已实测无效或带副作用，已回退）。
            if (Visible && !_compositedClosedOnce)
            {
                _compositedClosedOnce = true;
                BeginInvoke(new Action(() => { if (Visible) UiStyle.SetComposited(this, false); }));
            }
        }

        private bool _compositedClosedOnce;
    }
}
