namespace OpenLoop.App
{
    /// <summary>
    /// 独立会话浮动窗口（拖出 tab 页的会话/平铺/表格/关系视图）。承载 ChatFlow，与 MainForm 同一套
    /// WS_EX_COMPOSITED 动态开关：CreateParams 开（治首次显示白块）→ OnShown 关（显示后防 ChatFlow 文字闪烁）→
    /// OnVisibleChanged(false) 开（Hide 时为下次恢复治白块）。逻辑见 UiStyle.SetComposited。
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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UiStyle.SetComposited(this, false);   // 显示后切回非合成，防 ChatFlow 文字闪烁
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) UiStyle.SetComposited(this, true);   // 隐藏时开合成，为下次 Show/恢复治 showing 白块
        }
    }
}
