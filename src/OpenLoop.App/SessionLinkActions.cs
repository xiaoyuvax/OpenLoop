namespace OpenLoop.App
{
    internal static class SessionLinkActions
    {
        internal static void ShowMenu(Control anchor, string sessionId, Action<string> open)
        {
            if (anchor == null || string.IsNullOrWhiteSpace(sessionId)) return;
            var items = new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localization.T("前往会话")) { ID = "open" },
                new AntdUI.ContextMenuStripItem(Localization.T("复制 ID")) { ID = "copy" }
            };
            AntdUI.ContextMenuStrip.open(anchor, item =>
            {
                if (item?.ID == "copy")
                {
                    try { Clipboard.SetText(sessionId); } catch { }
                    return;
                }
                if (item?.ID == "open") open?.Invoke(sessionId);
            }, items);
        }
    }
}
