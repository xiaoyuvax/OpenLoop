using OpenLoop.Service.Config;

namespace OpenLoop.Service.Media
{
    /// <summary>
    /// 生图档位：分辨率 / 长宽比，工具栏上拉菜单直接列这几项。
    /// 服务商接口不报档位，按通用模式固化；新模型的特殊档位靠 findings 记录后迭代补表，
    /// 没登记的模型也用这套通用档位（「自动」不注入任何参数，不猜字段名把请求打坏）。
    /// </summary>
    public static class ImageProfiles
    {
        public sealed class Option
        {
            public string Key { get; init; }

            public string Label { get; init; }

            /// <summary>注入 /images 端点的 size；空 = 不注入。</summary>
            public string Size { get; init; }

            /// <summary>追加到提示词的描述：chat/completions 端点没有标准尺寸字段，靠它生效。</summary>
            public string Hint { get; init; }
        }

        /// <summary>菜单里的档位（顺序即显示顺序）。</summary>
        public static readonly IReadOnlyList<Option> Options =
        [
            new Option { Key = "auto", Label = "自动（模型默认）" },
            new Option { Key = "1:1", Label = "正方形 1024×1024", Size = "1024x1024", Hint = "square 1:1 aspect ratio" },
            new Option { Key = "16:9", Label = "宽屏 16:9", Size = "1536x1024", Hint = "wide 16:9 aspect ratio" },
            new Option { Key = "9:16", Label = "竖屏 9:16", Size = "1024x1536", Hint = "portrait 9:16 aspect ratio" },
        ];

        public static Option Find(string key)
            => Options.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase));

        /// <summary>settings 里存的档位 key → 请求体附加字段；auto / 未知返回空。</summary>
        public static Dictionary<string, object> Payload(string key)
        {
            var opt = Find(key);
            return string.IsNullOrWhiteSpace(opt?.Size)
                ? []
                : new Dictionary<string, object> { ["size"] = opt.Size };
        }

        /// <summary>档位写进提示词的那段描述；auto / 未知返回空。</summary>
        public static string Hint(string key) => Find(key)?.Hint ?? "";
    }
}
