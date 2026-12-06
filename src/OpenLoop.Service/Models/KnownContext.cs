using System.Text.RegularExpressions;

namespace OpenLoop.Service.Models
{
    /// <summary>
    /// 内置上下文表：服务商的 /models 不报上下文（例如 TeamRouter 只给 id/owned_by），
    /// 这些模型靠这张表回填；设置里的逐模型覆盖优先于它。
    /// 只收已确认的数值——填错会让压缩阈值失效，宁可留空回退默认值。
    /// 查询按规范形兜底：同一个模型在不同服务商那里写法常只差一个 -free / :batch 之类的变体后缀，
    /// 精确匹配落空后按 <see cref="ModelIdKey.Canonical"/> 再比一次，免得白丢已知窗口。
    /// </summary>
    public static partial class KnownContext
    {
        private static readonly Dictionary<string, int> Exact = new(StringComparer.OrdinalIgnoreCase)
        {
            ["deepseek-flash-1017"] = 1_000_000,
            // 本机 OpenCode /api/model 实测 deepseek-v4.1-flash-free 的 limit.context = 1M；
            // 各家中转写法只差一个 -free，靠规范形对上（ModelIdKey）。
            ["deepseek-v4.1-flash"] = 1_000_000,
        };

        /// <summary>按模型 id 查内置表；provider 前缀（ofm/）与 @provider 后缀先剥掉。</summary>
        public static int Lookup(string model)
        {
            string id = Normalize(model);
            if (id.Length == 0) return 0;
            if (Exact.TryGetValue(id, out int exact)) return exact;

            // id 自带窗口标记（kimi-k3[1M]、xxx[128K]），以标记为准。
            var match = SizeTag().Match(id);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int value))
            {
                int scale = match.Groups[2].Value.Equals("m", StringComparison.OrdinalIgnoreCase) ? 1_000_000 : 1024;
                return value * scale;
            }

            // 只差变体后缀（deepseek-v4.1-flash-free）时按规范形对上同一条。
            string key = ModelIdKey.Canonical(id);
            if (key.Length == 0) return 0;
            foreach (var pair in Exact)
                if (string.Equals(ModelIdKey.Canonical(pair.Key), key, StringComparison.Ordinal))
                    return pair.Value;
            return 0;
        }

        private static string Normalize(string model)
        {
            string id = model?.Trim() ?? "";
            int at = id.LastIndexOf('@');
            if (at > 0) id = id[..at];
            int slash = id.LastIndexOf('/');
            if (slash >= 0) id = id[(slash + 1)..];
            return id;
        }

        [GeneratedRegex(@"\[(\d+)([km])\]", RegexOptions.IgnoreCase)]
        private static partial Regex SizeTag();
    }
}
