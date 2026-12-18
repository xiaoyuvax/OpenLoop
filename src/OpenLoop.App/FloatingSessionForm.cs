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
            // 双向管理（Shown 只首次触发，靠它关合成会在 Hide→Show 后卡合成常驻 → 文字闪）：
            //   显示后延迟关合成（BeginInvoke 排到 showing 那一帧之后，合成已治住白块再切回非合成防 ChatFlow 文字闪）；
            //   隐藏时开合成（治下次恢复的 showing 白块，实测有效）。
            if (Visible)
                BeginInvoke(new Action(() => { if (Visible) UiStyle.SetComposited(this, false); }));
            else
                UiStyle.SetComposited(this, true);
        }
    }
}
