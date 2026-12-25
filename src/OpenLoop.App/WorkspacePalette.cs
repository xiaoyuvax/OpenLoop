using System.Drawing;

namespace OpenLoop.App
{
    /// <summary>
    /// 工作区头像配色（莫兰迪低饱和色板）：会话页项目栏、侧栏视图的项目浏览器、Web 壳共用同一组色值与同一个散列。
    /// Web 端同源常量在 src/OpenLoop.Assets/wwwroot/app.js 的 AVATAR_COLORS，改这里要同步改那边。
    /// </summary>
    internal static class WorkspacePalette
    {
        internal static readonly string[] HexColors =
        [
            "#5B7C99", "#6E9A7A", "#C08A5E", "#5E8C8A",
            "#85749E", "#B0738B", "#6E80A8", "#A8894F"
        ];

        private static readonly Color[] Colors = Build();

        /// <summary>给会话页项目栏的 AvatarColors 用的同一份色板（按槽位取色，无散列）。</summary>
        internal static Color[] ColorsArray => Colors;

        private static Color[] Build()
        {
            var colors = new Color[HexColors.Length];
            for (int i = 0; i < HexColors.Length; i++)
            {
                string hex = HexColors[i].TrimStart('#');
                colors[i] = Color.FromArgb(
                    Convert.ToInt32(hex[..2], 16),
                    Convert.ToInt32(hex.Substring(2, 2), 16),
                    Convert.ToInt32(hex.Substring(4, 2), 16));
            }
            return colors;
        }

        /// <summary>与旧 AvatarColor / app.js projectColor 同一个散列，只换色板，工作区到槽位的映射保持不变。</summary>
        internal static Color ColorFor(string seed)
        {
            int hash = 17;
            foreach (char c in seed ?? "") hash = hash * 31 + char.ToLowerInvariant(c);
            return Colors[Math.Abs(hash) % Colors.Length];
        }
    }
}
