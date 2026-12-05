using System.Runtime.CompilerServices;

namespace OpenLoop.App
{
    /// <summary>
    /// 界面字体档位。default = 当前（Microsoft YaHei UI 9pt），large = 大号（12pt，约 1.33x）。
    /// 大号档用 Application.SetDefaultFont(12pt) 触发 WinForms 的 AutoScaleMode.Font：
    /// 窗体构造时按字号比例放大所有控件的 Bounds 与「继承字体」，文字不会溢出/裁切；
    /// 实测显式 Font 与固定尺寸不会被 AutoScale 改，故用 Idle 钩子补正。
    /// AntdUI 自绘控件由 Config.Font 统一放大。
    /// Idle 钩子（幂等）：显式小字按档放大；标题/Banner/Logo/副标题（按控件名）保持原样；
    /// ChatFlow 的 ChatFont 是自定义属性，AutoScale 不管，按档显式赋值。
    /// </summary>
    internal static class AppFont
    {
        private const string Large = "large";
        private const float BaseSize = 9f;
        private const float LargeSize = 12f;

        private static readonly ConditionalWeakTable<Control, object> Done = new();
        private static readonly Dictionary<(string, float, FontStyle), Font> Cache = new();

        public static float Scale { get; private set; } = 1f;
        public static bool IsLarge => Scale > 1.01f;

        /// <summary>启动时调用一次（创建任何窗体之前）。</summary>
        public static void Initialize(string scaleSetting)
        {
            Scale = string.Equals(scaleSetting, Large, StringComparison.OrdinalIgnoreCase)
                ? LargeSize / BaseSize
                : 1f;
            if (!IsLarge) return;

            var font = Cached("Microsoft YaHei UI", LargeSize, FontStyle.Regular);
            Application.SetDefaultFont(font);
#pragma warning disable CS0612 // AntdUI 2.4.21 的 Config.Font 标了弃用但无替代。
            AntdUI.Config.Font = font;
#pragma warning restore CS0612
            Application.Idle += CorrectFonts;
        }

        /// <summary>ChatFlow 聊天字号（9pt 基准，随档位变化）。供 Designer / 动态创建处使用。</summary>
        public static Font Chat() => Cached("Microsoft YaHei UI", BaseSize * Scale, FontStyle.Regular);

        private static void CorrectFonts(object sender, System.EventArgs e)
        {
            foreach (Form form in Application.OpenForms)
                Correct(form);
        }

        private static void Correct(Control root)
        {
            if (!Done.TryGetValue(root, out _))
            {
                if (root is ChatFlow.ChatFlowControl chat)
                {
                    // ChatFlow 的 ChatFont 是自定义属性，AutoScale 不管，按档显式赋值。
                    chat.ChatFont = Chat();
                }
                else if (!IsExempt(root))
                {
                    // 显式设过的小字号不会被 SetDefaultFont 放大：按档放大一次。
                    // 继承到默认 12pt 的控件（无显式字体）Font.Size>=12 自然跳过，不会二次放大。
                    // 标题/Banner/Logo/副标题（IsExempt）保持原字体原尺寸。
                    var f = root.Font;
                    if (f != null && f.Size > 0 && f.Size < LargeSize - 0.1f)
                        root.Font = Cached(f.FontFamily.Name, Snap(f.Size * Scale), f.Style);
                }
                Done.Add(root, root);
            }
            foreach (Control child in root.Controls)
                Correct(child);
        }

        /// <summary>标题 / Banner / Logo / 副标题等展示文字保持不变（按控件名判定，确定性）。</summary>
        private static bool IsExempt(Control c)
        {
            string n = c.Name ?? "";
            return n.IndexOf("title", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("logo", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("banner", StringComparison.OrdinalIgnoreCase) >= 0
                || string.Equals(n, "lblSub", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "_lblSub", StringComparison.OrdinalIgnoreCase);
        }

        private static float Snap(float v) => (float)Math.Round(v * 2, 0) / 2f;

        private static Font Cached(string family, float size, FontStyle style)
        {
            var key = (family ?? "Segoe UI", Snap(size), style);
            lock (Cache)
            {
                if (!Cache.TryGetValue(key, out var font))
                {
                    font = new Font(key.Item1, key.Item2, style);
                    Cache[key] = font;
                }
                return font;
            }
        }
    }
}
