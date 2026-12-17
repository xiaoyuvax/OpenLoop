namespace OpenLoop.App
{
    /// <summary>聊天区 findings 编号链接：点击先弹菜单，让用户选打开记忆账本查看该条目还是复制 ID。</summary>
    internal static class FindingLinkActions
    {
        internal static void ShowMenu(Control anchor, string findingId, Action<string> open)
        {
            if (anchor == null || string.IsNullOrWhiteSpace(findingId)) return;
            var items = new AntdUI.IContextMenuStripItem[]
            {
                new AntdUI.ContextMenuStripItem(Localization.T("打开记忆账本查看此条目")) { ID = "open" },
                new AntdUI.ContextMenuStripItem(Localization.T("复制 ID")) { ID = "copy" }
            };
            AntdUI.ContextMenuStrip.open(anchor, item =>
            {
                if (item?.ID == "copy")
                {
                    try { Clipboard.SetText(findingId); } catch { }
                    return;
                }
                if (item?.ID == "open") open?.Invoke(findingId);
            }, items);
        }
    }
}
