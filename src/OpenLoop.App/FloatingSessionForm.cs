namespace OpenLoop.App
{
    /// <summary>
    /// 独立会话浮动窗口（拖出 tab 页的会话/平铺/表格/关系视图）。承载 ChatFlow，与 MainForm 同一套
    /// WS_EX_COMPOSITED 动态开关：CreateParams 开（治首次显示白块）→ 每次显示后 OnVisibleChanged 延迟关（防 ChatFlow 文字闪烁）→
    /// 隐藏时 OnVisibleChanged 开（为下次恢复治白块）。逻辑见 UiStyle.SetComposited。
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
            // 显示后延迟关合成（BeginInvoke 排到 showing 那一帧之后，合成已治住白块再切回非合成防 ChatFlow 文字闪烁）；
            // 隐藏时开合成，为下次 Show/恢复治 showing 白块。
            // 不依赖 OnShown：Shown 只在首次真正显示触发一次，Hide→Show 循环不会再次触发，靠它关合成会让窗口卡在合成常驻。
            if (Visible)
                BeginInvoke(new Action(() => { if (Visible) UiStyle.SetComposited(this, false); }));
            else
                UiStyle.SetComposited(this, true);
        }
    }
}
