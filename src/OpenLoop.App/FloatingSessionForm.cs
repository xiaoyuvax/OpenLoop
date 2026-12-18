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
