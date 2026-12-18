using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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

        /// <summary>聊天窗（MainForm + 独立会话浮动窗）的 WS_EX_COMPOSITED 由动态开关（CreateParams 开 → OnShown 关 → Hide 开），
        /// 见 <see cref="SetComposited"/>：WS_EX_COMPOSITED 与 ChatFlow 文字重绘不兼容（转移焦点/流式换行时闪烁），
        /// 只在显示那一瞬 + Hide 期间开合成治 showing 白块，显示后关防文字闪烁。
        /// 非聊天窗（设置窗/账本/迭代窗等）各自在 CreateParams 常驻 WS_EX_COMPOSITED 治整窗白块。</summary>

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_COMPOSITED = 0x02000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        /// <summary>位运算纯函数：把 ExStyle 里的 WS_EX_COMPOSITED 位置 on/off。抽出来便于单测钉住位逻辑。</summary>
        internal static long WithComposited(long exStyle, bool on)
            => on ? (exStyle | WS_EX_COMPOSITED) : (exStyle & ~WS_EX_COMPOSITED);

        /// <summary>运行时开关窗口 WS_EX_COMPOSITED（P/Invoke 改 ExStyle，非反射、AOT 安全）。
        /// 用于聊天窗（MainForm / 独立会话浮动窗）「首次打开合成治白块、运行中非合成防 ChatFlow 文字闪烁」：
        ///   · CreateParams 开：首次打开用合成显示，不露 showing 白块；
        ///   · 首次显示后 OnVisibleChanged 延迟关一次：显示完切回非合成，ChatFlow 文字/换行/流式重绘不再被合成干扰；
        ///   · 之后 Hide→Show 不再碰 ExStyle（实测：运行时 SetWindowLong 加回 WS_EX_COMPOSITED 后，再关不生效——
        ///     ExStyle 位读出来是 0、行为仍像合成常驻 → 转移焦点/新 FCTB 闪）。合成只在建窗时带一次，之后保持非合成。
        /// 切换经 SetWindowPos(SWP_FRAMECHANGED) 生效。非聊天窗无 ChatFlow，直接常驻 WS_EX_COMPOSITED 治白块。</summary>
        internal static void SetComposited(Control control, bool on)
        {
            if (control == null || !control.IsHandleCreated) return;
            try
            {
                var ex = GetWindowLongPtr(control.Handle, GWL_EXSTYLE).ToInt64();
                long next = WithComposited(ex, on);
                if (next == ex) return;
                SetWindowLongPtr(control.Handle, GWL_EXSTYLE, new IntPtr(next));
                const uint SWP_NOMOVE = 0x2, SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_FRAMECHANGED = 0x20;
                SetWindowPos(control.Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
                // 关合成后强制整窗（含全部子窗口）重绘一次作为「恢复动作」：只 SetWindowLong 去位时，
                // Windows 已建立的合成态不会自动撤销（行为仍像合成常驻）。RDW_UPDATENOW 同步画完，不露中间帧。
                if (!on)
                {
                    const uint RDW_INVALIDATE = 0x1, RDW_ERASE = 0x4, RDW_ALLCHILDREN = 0x80, RDW_UPDATENOW = 0x100, RDW_FRAME = 0x400;
                    RedrawWindow(control.Handle, IntPtr.Zero, IntPtr.Zero,
                        RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW | RDW_FRAME);
                }
            }
            catch { /* 合成开关尽力而为 */ }
        }

        /// <summary>读窗口当前 ExStyle（含 WS_EX_COMPOSITED 位），供 Puppet 运行时确认合成开关状态。</summary>
        internal static long ExStyleOf(Control control)
        {
            if (control == null || !control.IsHandleCreated) return 0;
            try { return GetWindowLongPtr(control.Handle, GWL_EXSTYLE).ToInt64(); }
            catch { return 0; }
        }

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
            // 容器（Panel/TableLayoutPanel/FlowLayoutPanel/SplitterPanel/SplitContainer/GroupBox…）默认不双缓冲：
            // 深色下窗体 Hide→Show 重绘时，容器先按 BackColor 擦一帧浅底、再逐子控件画内容，中间帧刷上屏就是闪白。
            // 给容器开 OptimizedDoubleBuffer | AllPaintingInWmPaint（SetStyle 是 protected，反射设；UpdateStyles 让已建句柄生效），
            // 擦除与绘制合并到后台缓冲一次合成，不把「先浅后深」的中间帧刷上屏。AntdUI 自绘控件不动（AntdUI 自己管理）。
            EnsureBuffered(control);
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

        /// <summary>给 WinForms 窗体与容器开双缓冲（SetStyle 是 protected，反射设）。
        /// 只在控件**未创建句柄**时设：此时 SetStyle 直接生效，无需 UpdateStyles；控件已建句柄时 UpdateStyles 会强制
        /// RecreateHandle 重建窗口句柄，本身就会触发整窗重绘闪白（实测 HEAD 版全窗体闪白即此因），所以已建句柄的跳过，
        /// 靠 InheritDefaultBackColor 铺深色 BackColor 兜底（擦深色底就不白）。只处理非 AntdUI 的窗体与容器，
        /// 避免干扰 AntdUI 自绘控件与 TextBox 等输入控件的原生绘制。</summary>
        private static void EnsureBuffered(Control control)
        {
            if (control.IsHandleCreated) return;   // 已建句柄：SetStyle 不生效、UpdateStyles 重建句柄会闪白，跳过
            if (control is not (Form or Panel or TableLayoutPanel or FlowLayoutPanel or SplitterPanel or SplitContainer or GroupBox)) return;
            try
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(Control).GetMethod("SetStyle", flags)?.Invoke(control, new object[]
                {
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint,
                    true
                });
            }
            catch { /* 双缓冲是尽力而为，失败不阻断铺色 */ }
        }

        private static void OnParentChanged(object sender, EventArgs e)
        {
            if (sender is Control control) ApplyDefault(control);
        }

        private static void ApplyDefault(Control control)
        {
            if (control is AntdUI.Tabs tabs)
            {
                // 页签条背景 = 控件 BackColor（标签底色由 AntdUI token/Fill* 决定，BackColor 不参与）。
                // 深色下让页签条比内容区浅一档（用主题变量 SecondaryBack，深38/浅250，随主题走），
                // 头部从内容区浮出；选中/未选中标签维持 AntdUI 默认绘制，不覆写文字色（选中字走主题主色）。
                var bar = Theme == AppTheme.Dark ? UiStyle.SecondaryBack : UiStyle.Surface;
                if (tabs.BackColor != bar) tabs.BackColor = bar;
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

        // CheckedListBox 选中行：默认系统绘制用 Highlight（蓝）作底、文字仍保持控件 ForeColor（浅色主题黑字），
        // 蓝底黑字辨识度差。自绘成与未选中行完全同款（勾选框区分选中态），灰白字 + 浅色底始终清晰。
        private static readonly ConditionalWeakTable<CheckedListBox, object> CheckListThemed = new();

        /// <summary>
        /// 给 CheckedListBox 换成自绘选中行：OwnerDrawFixed + DrawItem，选中行背景与文字都用非选中行同款（勾选框区分选中态），
        /// 不再有蓝底深字/蓝底浅字。全仓库 CheckedListBox（记忆账本各栏、设置模型列表、清理临时产物列表）统一走这里。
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
            // 选中行背景与文字都用非选中行同款（勾选框区分选中态）：灰白字在浅色底上清晰，不再有蓝底深字/蓝底浅字。
            using (var back = new SolidBrush(list.BackColor))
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
