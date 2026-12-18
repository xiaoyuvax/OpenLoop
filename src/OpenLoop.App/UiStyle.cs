using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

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

        private static readonly ConditionalWeakTable<Form, object> ThemedForms = new();
        private static readonly ConditionalWeakTable<Control, object> Hooked = new();
        private static readonly ConditionalWeakTable<Form, object> FormPainted = new();
        private static bool ColorModeSet;

        /// <summary>窗体现在空闲时把仍是系统默认 Control 色的控件改成父容器底色（深浅主题都对齐底层初始色）；后加的子控件经 ControlAdded 同样处理。</summary>
        public static void InstallBackgroundDefaults()
        {
            Application.Idle += (_, _) =>
            {
                foreach (Form form in Application.OpenForms)
                {
                    if (form.IsDisposed || ThemedForms.TryGetValue(form, out _)) continue;
                    ThemedForms.Add(form, form);
                    InheritDefaultBackColor(form);
                }
            };
        }

        /// <summary>
        /// WinForms 容器（Panel/TableLayoutPanel/FlowLayoutPanel/SplitterPanel/TabPage/UserControl…）默认 BackColor 是系统
        /// Control 色，不会继承父容器：深色主题下它就是一块浅灰，resize 新露出的区域先被它刷出来、随后才被子控件盖住，
        /// 看起来就是闪白；系统深色模式时反过来浅色主题会闪深色。父容器先处理成主题色，再让子容器继承它。
        /// 只改容器：普通控件（Button/Label）的默认 Control 底改了会把默认深色文字压成看不清。
        /// </summary>
        internal static void InheritDefaultBackColor(Control control)
        {
            // 窗口级：父容器先画自己背景，子控件在父容器 Paint 之后才各自擦背景、画内容。
            // 若子控件 BackColor 仍是浅色，它擦背景时会把容器画好的深色盖成浅色一块，等它画完内容才盖回来，
            // 深色底上就是「控件区域先留白一瞬」。这里挂 Form 的 Paint，在每轮绘制（含首帧、resize 新露区域）
            // 里把仍为浅底的子控件递归铺成容器色，早于它们擦自己背景。
            if (control is Form form && !FormPainted.TryGetValue(form, out _))
            {
                FormPainted.Add(form, form);
                form.Paint += (_, _) => Recurse(form);
            }
            if (Hooked.TryGetValue(control, out _))
            {
                ApplyDefault(control);
                Recurse(control);
                return;
            }
            Hooked.Add(control, control);
            control.ControlAdded += OnControlAdded;
            control.ParentChanged += OnParentChanged;
            ApplyDefault(control);
            Recurse(control);
        }

        private static void Recurse(Control control)
        {
            foreach (Control child in control.Controls) InheritDefaultBackColor(child);
        }

        private static void OnParentChanged(object sender, EventArgs e)
        {
            if (sender is Control control) ApplyDefault(control);
        }

        private static void ApplyDefault(Control control)
        {
            if (control is AntdUI.Tabs tabs)
            {
                // 页签条背景 = 控件 BackColor；标签底色由 AntdUI token（Fill/FillActive）决定，BackColor 不参与。
                // 深色下若与内容区同色，固定到顶部的标签条就「看不出背景」：页签条与选中标签都用比 Surface 浅的色，
                // 头部整体浮出内容区、当前页选中态也可见。
                if (Theme == AppTheme.Dark)
                {
                    var bar = Color.FromArgb(43, 43, 43);
                    if (tabs.BackColor != bar) tabs.BackColor = bar;
                    if (tabs.FillActive == null) tabs.FillActive = Color.FromArgb(64, 64, 64);
                }
                else if (tabs.BackColor == Control.DefaultBackColor)
                {
                    tabs.BackColor = UiStyle.Surface;
                }
                // TabPage 存在 tabs.Pages（不在 tabs.Controls），上面普通 Recurse 到不了它们的内容：
                // 不铺色的话切页/打开时 TabPage 内容用初始浅底，深色主题下先浅后深闪白。逐个递归铺成父色。
                foreach (AntdUI.TabPage page in tabs.Pages)
                    InheritDefaultBackColor(page);
                return;
            }

            // 深色主题下未显式设色的控件（容器 + AntdUI/原生普通控件）首帧先画浅色轮廓、再被 OnPaint 覆盖成深色，
            // 打开窗体时就是「白色控件轮廓闪一下」。这里把仍用默认/系统浅底的控件统一铺成父容器主题色；
            // ForeColor 未显式设时跟随 SetColorMode（深色白字），配深底可读。浅色主题保持只处理容器，不改普通控件外观。
            bool isContainer = control is Panel or Form or UserControl or GroupBox or AntdUI.TabPage;
            bool hasDefaultBack = control.BackColor == Control.DefaultBackColor
                || control.BackColor.IsEmpty
                || control.BackColor == SystemColors.Control
                || control.BackColor == SystemColors.Window;
            bool isLightBack = Theme == AppTheme.Dark && control.BackColor.R > 150 && control.BackColor.G > 150 && control.BackColor.B > 150;
            if (!isContainer && Theme != AppTheme.Dark) return;
            if (!(isContainer || hasDefaultBack || isLightBack)) return;

            var target = NearestOpaque(control.Parent) ?? Surface;
            if (control.BackColor != target) control.BackColor = target;
        }

        private static void OnControlAdded(object sender, ControlEventArgs e)
        {
            if (e.Control == null) return;
            InheritDefaultBackColor(e.Control);
        }

        /// <summary>向上找最近一个不透明的底色：父链上有 Color.Transparent 时不能直接照抄（不支持透明底的控件会抛异常）。</summary>
        private static Color? NearestOpaque(Control control)
        {
            for (var c = control; c != null; c = c.Parent)
                if (!c.BackColor.IsEmpty && c.BackColor != Color.Transparent) return c.BackColor;
            return null;
        }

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
            // WinForms 内建控件的默认色（Control.DefaultBackColor / SystemColors）不跟 AntdUI.Config：
            // 深色主题下没显式设过 BackColor 的控件每次重绘都先用浅色系统底刷一遍，看起来几乎全都在闪白。
            // 框架的暗色模式把系统色整体切暗（Win11+），比逐个控件补 BackColor 彻底；只能建 UI 之前设一次。
            if (!ColorModeSet)
            {
                ColorModeSet = true;
                Application.SetColorMode(theme == AppTheme.Dark ? SystemColorMode.Dark : SystemColorMode.Classic);
            }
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
