namespace OpenLoop.App
{
    /// <summary>
    /// 下拉框的悬停提示。默认只补全「控件太窄、选中的文字被省略」时的全文（Text + SubText）。
    /// 带说明词的绑定（<see cref="Bind(ToolTip, string, string, AntdUI.Select[])"/>）写成
    /// 「说明词：当前值」再跟一句解释：只用值当提示等于没说——用户看得见选中内容，
    /// 缺的是「这一项是什么、不同取值差在哪」。选中项变化或鼠标移入时刷新。
    /// </summary>
    internal static class SelectTips
    {
        public static void Bind(ToolTip tips, params AntdUI.Select[] selects)
            => Bind(tips, null, null, selects);

        /// <summary>
        /// 带说明词与解释的绑定。<paramref name="caption"/> 为空时退回只显示当前值；
        /// <paramref name="hint"/> 为空时不追加解释行。
        /// </summary>
        public static void Bind(ToolTip tips, string caption, string hint, params AntdUI.Select[] selects)
        {
            if (tips == null) return;
            foreach (var select in selects)
            {
                if (select == null) continue;
                var target = select;
                target.SelectedValueChanged += (_, _) => Refresh(tips, target, caption, hint);
                target.SelectedIndexChanged += (_, _) => Refresh(tips, target, caption, hint);
                target.MouseEnter += (_, _) => Refresh(tips, target, caption, hint);
                Refresh(tips, target, caption, hint);
            }
        }

        private static void Refresh(ToolTip tips, AntdUI.Select select, string caption, string hint)
        {
            if (tips == null || select == null || select.IsDisposed) return;
            string value = Describe(select);
            string text = value;
            if (!string.IsNullOrEmpty(caption))
                text = string.IsNullOrEmpty(value) ? caption : caption + "：" + value;
            if (!string.IsNullOrEmpty(hint))
                text = string.IsNullOrEmpty(text) ? hint : text + Environment.NewLine + hint;
            tips.SetToolTip(select, text);
        }

        private static string Describe(AntdUI.Select select)
        {
            int index = select.SelectedIndex;
            if (index < 0 || index >= select.Items.Count) return "";
            if (select.Items[index] is not AntdUI.SelectItem item) return "";

            string text = item.Text ?? "";
            string sub = item.SubText ?? "";
            if (sub.Length == 0) return text;
            return text.Length == 0 ? sub : text + Environment.NewLine + sub;
        }
    }
}
