namespace OpenLoop.App
{
    /// <summary>
    /// 页内容区的滚轮不归页签条管：鼠标停在页内容（聊天区、输入框、输入区灰底）上滚动时，
    /// 内容控件没消费掉的 WM_MOUSEWHEEL 会沿父链冒泡到 AntdUI.Tabs，AntdUI 不看指针位置就
    /// 横滚页签条（页签溢出时）或切页签（EnablePageScrolling）。这里只放行页签头区域的滚轮，
    /// 页内容区一律吞掉并标记已处理，不再往父窗体冒泡。
    /// </summary>
    internal sealed class TabStrip : AntdUI.Tabs
    {
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var page = SelectedTab;
            if (page != null && page.IsHandleCreated
                && PointToScreen(e.Location).Y >= page.PointToScreen(Point.Empty).Y)
            {
                if (e is HandledMouseEventArgs handled) handled.Handled = true;
                return;
            }
            base.OnMouseWheel(e);
        }
    }
}
