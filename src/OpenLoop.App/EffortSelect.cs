namespace OpenLoop.App
{
    /// <summary>
    /// 「推理强度」下拉的宽度（96 DPI 设计单位，由容器的 AutoScaleMode.Font 随 DPI / 字号档放大）。
    /// 强度值只是一个字（自动 / 低 / 中 / 高），够放下前缀图标 + 一个字 + 右侧箭头即可；
    /// 展开的列表靠 ListAutoWidth 显示全称，悬停由 SelectTips 补全，不必常年占着 128 的宽度
    /// （这一格直接决定聊天列「不展开生图引擎」时的最小必要宽度，见 ChatViewBase.NarrowWidth）。
    /// </summary>
    internal static class EffortSelect
    {
        /// <summary>
        /// 控件宽度（96 DPI 设计单位）：左内边距 12 + 前缀图标 18 + 图标与文字间距 4 + 一个汉字约 13
        /// + 省略号约 6 + 右侧箭头带 22 ≈ 75，取 78 留一点余量。以前常占 128。
        /// 「自动」这类两个字的值会在下拉里省略成「自…」，全称由展开列表（ListAutoWidth）与
        /// 悬停提示（SelectTips）补全——这是本项的需求口径：保证一个字完整即可。
        /// </summary>
        public const int Width = 78;
    }
}
