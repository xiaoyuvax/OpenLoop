namespace OpenLoop.App
{
    /// <summary>
    /// 独立会话浮动窗口（拖出 tab 页的会话/平铺/表格/关系视图）。承载 ChatFlow，与 MainForm 同一套
    /// WS_EX_COMPOSITED 开关：CreateParams 开（治首次显示白块）→ 首次显示后 OnVisibleChanged 延迟关一次（防 ChatFlow 文字闪烁）；
    /// 之后 Hide→Show 不再碰 ExStyle（运行时开合成后关不生效）。逻辑见 UiStyle.SetComposited。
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
            // 只在首次显示时关一次合成（BeginInvoke 排到 showing 那一帧之后：CreateParams 带的合成先治首帧白块，再切回非合成）。
            // 之后 Hide→Show 不再碰 ExStyle：运行时用 SetWindowLong 加回 WS_EX_COMPOSITED 后再关不生效
            // （位读出来是 0、行为仍像合成常驻 → 转移焦点/新 FCTB 闪），「加载时关一次、之后保持非合成」是唯一稳定形态。
            if (Visible && !_compositedClosedOnce)
            {
                _compositedClosedOnce = true;
                BeginInvoke(new Action(() => { if (Visible) UiStyle.SetComposited(this, false); }));
            }
        }

        private bool _compositedClosedOnce;
    }
}
