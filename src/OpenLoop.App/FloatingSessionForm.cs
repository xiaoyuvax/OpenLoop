namespace OpenLoop.App
{
    /// <summary>
    /// 独立会话浮动窗口（拖出 tab 页的会话/平铺/表格/关系视图）。承载 ChatFlow，与 MainForm 同一套
    /// WS_EX_COMPOSITED 开关：CreateParams 开（治首次显示白块）→ 显示后 OnVisibleChanged 延迟关（防 ChatFlow 文字闪烁）→
    /// Hide 时开合成（治下次恢复的 showing 白块）。逻辑见 UiStyle.SetComposited。
    /// </summary>
    internal sealed class FloatingSessionForm : Form
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED：整窗离屏合成后再显示，避免 Show/恢复时先露未绘制白区
                return cp;
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_recreatingHandle) return;
            // 双向管理（与 MainForm 同一套）：显示后延迟关合成；隐藏时 RecreateHandle 重走建窗（CreateParams 重新执行、带合成）。
            // 运行时 SetWindowLong 加合成后再关不生效（RedrawWindow 恢复动作也不够），所以 Hide 时重建句柄模拟初始加载。
            if (Visible)
                BeginInvoke(new Action(() => { if (Visible) UiStyle.SetComposited(this, false); }));
            else
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || Visible || !IsHandleCreated) return;
                    _recreatingHandle = true;
                    try { RecreateHandle(); }
                    catch { /* 重建失败则保持现状 */ }
                    finally { _recreatingHandle = false; }
                }));
        }

        private bool _recreatingHandle;
    }
}
