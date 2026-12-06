namespace OpenLoop.Service.Models
{
    /// <summary>
    /// 模型 id 的「同一个模型」判据。服务商在同一模型上常只差一个变体后缀
    /// （<c>deepseek-v4.1-flash</c> / <c>deepseek-v4.1-flash-free</c>、<c>…:batch</c>、<c>…@AMD2</c>），
    /// 这些差异不改变上下文窗口，查内置表/目录时不该因此落空退回默认值。
    /// 只剥已知的变体后缀与 @提供商，不猜别名：宁可查不到，也不要把 A 模型的窗口套到 B 上。
    /// </summary>
    public static class ModelIdKey
    {
        /// <summary>不影响上下文窗口的变体后缀（靠前的先剥）。</summary>
        private static readonly string[] VariantSuffixes =
        [
            "-free", ":free",
            "-batch", ":batch",
            "-nitro", ":nitro",
            "-online", ":online",
            "-tee", ":tee",
            "-thinking", ":thinking"
        ];

        /// <summary>
        /// 规范形：去空白、小写、剥掉 @提供商 与已知变体后缀；剥完不剩东西就返回空（调用方据此放弃匹配）。
        /// </summary>
        public static string Canonical(string id)
        {
            string key = id?.Trim() ?? "";
            if (key.Length == 0) return "";
            key = key.ToLowerInvariant();

            // @提供商 决定走到哪个端点，但不改变模型本身的窗口。
            int at = key.LastIndexOf('@');
            if (at > 0) key = key[..at];

            bool stripped = true;
            while (stripped)
            {
                stripped = false;
                foreach (string suffix in VariantSuffixes)
                {
                    // 整串就是个后缀（"-free"）也照样剥掉：剥空 = 没有可比的模型名，调用方据此放弃匹配。
                    if (!key.EndsWith(suffix, StringComparison.Ordinal)) continue;
                    key = key[..^suffix.Length];
                    stripped = true;
                    break;
                }
            }
            return key.Trim('-', ':');
        }

        /// <summary>两个 id 是否是「同一个模型」（规范形相同且非空）。</summary>
        public static bool Same(string left, string right)
        {
            string a = Canonical(left);
            return a.Length > 0 && string.Equals(a, Canonical(right), StringComparison.Ordinal);
        }
    }
}
