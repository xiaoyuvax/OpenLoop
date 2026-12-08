using System.Drawing;

namespace OpenLoop.App
{
    internal enum AppTheme
    {
        Light,
        Dark,
        GrayBlue
    }

    /// <summary>三套配色：浅色（Ant Design 默认）、深色、灰蓝。启动时按设置应用。</summary>
    internal static class UiStyle
    {
        public static Color Accent { get; private set; } = Color.FromArgb(22, 119, 255);
        public static Color AccentHover { get; private set; } = Color.FromArgb(64, 150, 255);
        public static Color Surface { get; private set; } = Color.White;
        public static Color Page { get; private set; } = Color.FromArgb(245, 245, 245);
        public static Color Muted { get; private set; } = Color.FromArgb(140, 140, 140);
        public static Color Border { get; private set; } = Color.FromArgb(232, 232, 232);
        public static Color Text { get; private set; } = Color.FromArgb(31, 31, 31);
        public static Color SecondaryBack { get; private set; } = Color.FromArgb(250, 250, 250);
        public static Color Success { get; private set; } = Color.FromArgb(82, 196, 26);
        public static Color Error { get; private set; } = Color.FromArgb(255, 77, 79);
        public static Color Loop { get; private set; } = Color.FromArgb(114, 46, 209);
        public static Color Puppet { get; private set; } = Color.FromArgb(19, 194, 194);

        /// <summary>等待后台回调（时钟外环）：与 Web 壳同一颗橙色。</summary>
        public static Color Wait { get; private set; } = Color.FromArgb(250, 173, 20);

        /// <summary>睡眠/静默（zzZ 图标）：橙色系里更重的一档，与「等待回调」区分。</summary>
        public static Color Sleep { get; private set; } = Color.FromArgb(230, 126, 34);

        /// <summary>agent 自动插入的提示（协作提示 / 协作监测汇报）底色：Windows 标准色 LightYellow。</summary>
        public static Color AutoInsertBack { get; private set; } = Color.FromArgb(255, 255, 224);

        public static AppTheme Theme { get; private set; } = AppTheme.Light;

        /// <summary>路径只显示末段（盘符根保留原样）；完整路径放 tooltip。</summary>
        public static string ShortPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string trimmed = path.TrimEnd('\\', '/');
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? path : name;
        }

        public static AppTheme Parse(string value) => value?.Trim().ToLowerInvariant() switch
        {
            "dark" => AppTheme.Dark,
            "grayblue" => AppTheme.GrayBlue,
            _ => AppTheme.Light
        };

        public static void Apply(AppTheme theme)
        {
            Theme = theme;
            switch (theme)
            {
                case AppTheme.Dark:
                    Accent = Color.FromArgb(64, 150, 255);
                    AccentHover = Color.FromArgb(96, 170, 255);
                    Surface = Color.FromArgb(31, 31, 31);
                    Page = Color.FromArgb(20, 20, 20);
                    Muted = Color.FromArgb(166, 166, 166);
                    Border = Color.FromArgb(48, 48, 48);
                    Text = Color.FromArgb(232, 232, 232);
                    SecondaryBack = Color.FromArgb(38, 38, 38);
                    Success = Color.FromArgb(82, 196, 26);
                    Error = Color.FromArgb(255, 120, 117);
                    Loop = Color.FromArgb(179, 127, 235);
                    Puppet = Color.FromArgb(94, 219, 219);
                    AutoInsertBack = Color.FromArgb(70, 62, 24);
                    break;
                case AppTheme.GrayBlue:
                    Accent = Color.FromArgb(59, 110, 165);
                    AccentHover = Color.FromArgb(84, 136, 194);
                    Surface = Color.White;
                    Page = Color.FromArgb(238, 242, 246);
                    Muted = Color.FromArgb(107, 114, 128);
                    Border = Color.FromArgb(220, 227, 234);
                    Text = Color.FromArgb(31, 41, 55);
                    SecondaryBack = Color.FromArgb(245, 248, 250);
                    Success = Color.FromArgb(82, 196, 26);
                    Error = Color.FromArgb(220, 60, 60);
                    Loop = Color.FromArgb(124, 107, 176);
                    Puppet = Color.FromArgb(38, 166, 154);
                    AutoInsertBack = Color.FromArgb(255, 253, 224);
                    break;
                default:
                    Accent = Color.FromArgb(22, 119, 255);
                    AccentHover = Color.FromArgb(64, 150, 255);
                    Surface = Color.White;
                    Page = Color.FromArgb(245, 245, 245);
                    Muted = Color.FromArgb(140, 140, 140);
                    Border = Color.FromArgb(232, 232, 232);
                    Text = Color.FromArgb(31, 31, 31);
                    SecondaryBack = Color.FromArgb(250, 250, 250);
                    Success = Color.FromArgb(82, 196, 26);
                    Error = Color.FromArgb(255, 77, 79);
                    Loop = Color.FromArgb(114, 46, 209);
                    Puppet = Color.FromArgb(19, 194, 194);
                    AutoInsertBack = Color.FromArgb(255, 255, 224);
                    break;
            }

            AntdUI.Config.IsDark = theme == AppTheme.Dark;
            // 失败轮正文前缀（与 A 侧落盘/通知同一口径）：ChatFlow 据此把「执行失败」染深红、整段弱化
            ChatFlow.ChatTextStyler.FailurePrefix = OpenLoop.Core.Messages.ServerNotice.FailedPrefix;
            ApplyChatTheme(theme);
        }

        private static void ApplyChatTheme(AppTheme theme)
        {
            // 浅色 = 调色板为空（控件回退内置配色）。不重置的话，深色切回浅色后聊天区仍是深色。
            if (theme == AppTheme.Light)
            {
                ChatFlow.ChatTheme.Set(null);
                return;
            }

            bool dark = theme == AppTheme.Dark;
            ChatFlow.ChatTheme.Set(new ChatFlow.ChatPalette
            {
                Back = dark ? Color.FromArgb(31, 31, 31) : Page,
                Fore = Text,
                ForeDim = Muted,
                Accent = Accent,
                Border = Border,
                Control = dark ? Color.FromArgb(43, 43, 43) : Surface,
                MenuHover = dark ? Color.FromArgb(55, 55, 55) : Color.FromArgb(235, 240, 246),
                MenuBack = dark ? Color.FromArgb(50, 50, 50) : Color.FromArgb(245, 248, 252),
                InputBack = Surface,
                InputFore = Text,
                ChatFore = Text,
                ChatThinkingFore = Muted,
                // 协作提示底色：Window 标准色 LightYellow；深色主题压暗一档，否则亮黄在暗底上刺眼
                NoticeBack = dark ? Color.FromArgb(70, 62, 24) : Color.FromArgb(255, 255, 224),
                // 失败说明前缀「执行失败：」：浅色主题用深红，深色主题提亮一档（深红在暗底上看不清）
                FailureFore = dark ? Color.FromArgb(0xF0, 0x8A, 0x7A) : Color.FromArgb(0x8B, 0x00, 0x00)
            });
        }
    }
}
