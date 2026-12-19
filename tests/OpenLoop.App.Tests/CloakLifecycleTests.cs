using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 钉住 DWM cloak 生命周期状态机（UiStyle.CloakOnShow 的纯逻辑部分）。
    /// 定案方案：聊天窗（MainForm / FloatingSessionForm）不设窗口级 WS_EX_COMPOSITED（会让 ChatFlow 文字闪），
    /// 显示瞬间用 DWM cloak 遮住、首帧同步重绘完再揭开（见 UiStyle.cs 的 CloakOnShow 注释与
    /// docs/DESIGN-CHATFLOW-FLICKER.md）。真正的 DWM 属性读写与窗口句柄部分由换版后 Puppet 核验
    /// （MainForm/FloatingSessionForm.Cloaked() 正常显示后应为 false）。
    /// </summary>
    public sealed class CloakLifecycleTests
    {
        [Fact]
        public void Handle_created_while_visible_requests_uncloak()
        {
            var s = new CloakLifecycle();
            s.OnCloaked();
            Assert.True(s.OnHandleCreated(true));
            Assert.True(s.Cloaked);
            Assert.True(s.UncloakPending);
            Assert.True(s.CanUncloak(true));
        }

        [Fact]
        public void Handle_created_while_hidden_does_not_request_uncloak()
        {
            var s = new CloakLifecycle();
            s.OnCloaked();
            Assert.False(s.OnHandleCreated(false));
            Assert.True(s.Cloaked);
            Assert.False(s.UncloakPending);
            Assert.False(s.CanUncloak(false));
        }

        [Fact]
        public void Uncloak_success_clears_both_flags()
        {
            var s = new CloakLifecycle();
            s.OnCloaked();
            s.OnHandleCreated(true);
            s.OnUncloakAttempt(true);
            Assert.False(s.Cloaked);
            Assert.False(s.UncloakPending);
            Assert.False(s.CanUncloak(true));
        }

        [Fact]
        public void Uncloak_failure_keeps_cloaked_and_clears_pending_for_retry()
        {
            var s = new CloakLifecycle();
            s.OnCloaked();
            s.OnHandleCreated(true);
            s.OnUncloakAttempt(false);
            Assert.True(s.Cloaked);
            Assert.False(s.UncloakPending);
            // 下次显示（VisibleChanged/Shown）重新排队
            Assert.True(s.OnShown());
            Assert.True(s.CanUncloak(true));
        }

        [Fact]
        public void Duplicate_show_events_uncloak_only_once()
        {
            var s = new CloakLifecycle();
            s.OnCloaked();
            Assert.True(s.OnVisibleChanged(true));
            Assert.True(s.OnShown());
            Assert.True(s.CanUncloak(true));
            s.OnUncloakAttempt(true);
            // 第二个排队回调到达时不应再解除
            Assert.False(s.CanUncloak(true));
        }

        [Fact]
        public void Hide_cancels_pending_uncloak_and_keeps_cloaked()
        {
            var s = new CloakLifecycle();
            s.OnCloaked();
            s.OnHandleCreated(true);
            Assert.False(s.OnVisibleChanged(false));
            Assert.True(s.Cloaked);
            Assert.False(s.UncloakPending);
            // 排队回调迟到时窗口已不可见，必须保持遮住
            Assert.False(s.CanUncloak(false));
            // 再次显示重新排队
            Assert.True(s.OnVisibleChanged(true));
            Assert.True(s.CanUncloak(true));
        }

        [Fact]
        public void Hide_then_show_roundtrip_reclocks_then_uncloaks()
        {
            var s = new CloakLifecycle();
            // 首次显示并正常解除
            s.OnCloaked();
            s.OnHandleCreated(true);
            s.OnUncloakAttempt(true);
            Assert.False(s.Cloaked);

            // Hide 分支：VisibleChanged(false) 清排队，随后 Cloak() 成功 → OnCloaked()
            s.OnVisibleChanged(false);
            s.OnCloaked();
            // Show 分支：已遮住 → 排队解除
            Assert.True(s.OnVisibleChanged(true));
            Assert.True(s.CanUncloak(true));
            s.OnUncloakAttempt(true);
            Assert.False(s.Cloaked);
        }

        [Fact]
        public void Show_when_not_cloaked_does_not_schedule()
        {
            var s = new CloakLifecycle();
            Assert.False(s.OnVisibleChanged(true));
            Assert.False(s.OnShown());
            Assert.False(s.CanUncloak(true));
        }

        [Fact]
        public void Dispose_clears_state()
        {
            var s = new CloakLifecycle();
            s.OnCloaked();
            s.OnHandleCreated(true);
            s.OnDisposed();
            Assert.False(s.Cloaked);
            Assert.False(s.UncloakPending);
            Assert.False(s.CanUncloak(true));
        }
    }
}
