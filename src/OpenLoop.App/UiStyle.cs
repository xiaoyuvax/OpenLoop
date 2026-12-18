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

        /// <summary>CheckedListBox 选中行的背景：浅色/灰蓝主题淡蓝、深色主题深蓝，文字仍用正常前景色（选中不换字色，保证可读）。</summary>
        public static Color ListSelectedBack { get; private set; } = Color.FromArgb(229, 240, 255);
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
            // 深色底上就是「控件区域先留白一瞬」。这里给窗体开双缓冲（背景擦除与绘制合并到后台缓冲，一次到位）
            // 并挂 Paint 兜底：每轮绘制（含首帧、resize 新露区域）里把仍为浅底的子控件递归铺成容器色。
            if (control is Form form && !FormPainted.TryGetValue(form, out _))
            {
                FormPainted.Add(form, form);
                form.Paint += (_, _) => Recurse(form);
                // DoubleBuffered / SetStyle 是 protected：MainForm 自己设了双缓冲，其它窗体（设置窗/记忆账本等）没设，
                // 首帧「先擦浅色背景、再画深色内容」就闪白。这里用反射统一给所有窗体开双缓冲 + 合帧。
                SetDoubleBuffered(form);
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

        /// <summary>给窗体开双缓冲（DoubleBuffered / SetStyle 是 protected，UiStyle 静态类里用反射设）。
        /// 没有双缓冲的窗体首帧先擦浅色背景、再逐控件画深色内容，深色主题下就是「控件区域先留白一瞬」。</summary>
        private static void SetDoubleBuffered(Form form)
        {
            var setStyle = typeof(Control).GetMethod("SetStyle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (setStyle != null)
                setStyle.Invoke(form, new object[]
                {
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint,
                    true
                });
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
                    // Fill=未选中标签底（也作选中文字色）。AntdUI 深色默认 FillQuaternary 是浅色透明 token，
                    // 窗体从托盘 Hide→Show 重新显示时，AntdUI 控件重走首帧初始化，未选中标签先用浅 token 画一帧再覆盖成深色，
                    // 深色底上就是标签条闪白（resize 时控件已初始化、不触发）。显式铺深色避免这一帧。
                    if (tabs.Fill == null) tabs.Fill = bar;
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

            // 右侧栏（AntdUI.Segmented）等自绘控件默认 BackColor 是 Transparent/浅色，上面通用判定把它们跳过：
            // 深色主题下窗体从托盘 Hide→Show 重新显示时，Segmented 自身背景用浅 token 擦一帧再覆盖成深色，右侧栏闪白。
            // 显式铺成父容器深色，避免这一帧。
            if (Theme == AppTheme.Dark && control is AntdUI.Segmented seg)
            {
                // AntdUI.Segmented.BackColor 是 Color?：为空/Transparent/浅色时才铺深色
                var segBack = seg.BackColor;
                bool segDefault = segBack == null || !segBack.HasValue
                    || segBack.Value.IsEmpty || segBack.Value == Color.Transparent
                    || segBack.Value == Control.DefaultBackColor || segBack.Value == SystemColors.Control
                    || (segBack.Value.R > 150 && segBack.Value.G > 150 && segBack.Value.B > 150);
                if (segDefault)
                {
                    var segTarget = NearestOpaque(seg.Parent) ?? Surface;
                    if (seg.BackColor != segTarget) seg.BackColor = segTarget;
                }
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
                    ListSelectedBack = Color.FromArgb(38, 66, 110);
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
                    ListSelectedBack = Color.FromArgb(222, 233, 245);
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

        // CheckedListBox 选中行：默认系统绘制用 Highlight（蓝）作底、但文字仍保持控件 ForeColor（浅色主题黑字），
        // 蓝底黑字辨识度差。自绘成「浅/深蓝底 + 正常前景字」，选中仍可区分、文字始终清晰（与未选中同色）。
        private static readonly ConditionalWeakTable<CheckedListBox, object> CheckListThemed = new();

        /// <summary>
        /// 给 CheckedListBox 换成自绘选中行：OwnerDrawFixed + DrawItem，选中行背景用 <see cref="ListSelectedBack"/>、
        /// 文字用控件 ForeColor（与未选中行同色）。全仓库 CheckedListBox（记忆账本各栏、设置模型列表、清理临时产物列表）统一走这里。
        /// </summary>
        internal static void ApplyCheckList(CheckedListBox list)
        {
            if (list == null || CheckListThemed.TryGetValue(list, out _)) return;
            CheckListThemed.Add(list, list);
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.ItemHeight = list.Font.Height + 4;
            list.DrawItem += DrawCheckListItem;
        }

        private static void DrawCheckListItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var list = (CheckedListBox)sender;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(selected ? ListSelectedBack : list.BackColor))
                e.Graphics.FillRectangle(back, e.Bounds);

            int box = Math.Min(e.Bounds.Height - 4, 14);
            var boxRect = new Rectangle(e.Bounds.X + 3, e.Bounds.Y + (e.Bounds.Height - box) / 2, box, box);
            ControlPaint.DrawCheckBox(e.Graphics, boxRect,
                list.GetItemChecked(e.Index) ? ButtonState.Checked | ButtonState.Flat : ButtonState.Flat);

            var textRect = new Rectangle(e.Bounds.X + box + 8, e.Bounds.Y, e.Bounds.Width - box - 11, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, list.GetItemText(list.Items[e.Index]), list.Font, textRect, list.ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

            if (selected) e.DrawFocusRectangle();
        }
    }
}
