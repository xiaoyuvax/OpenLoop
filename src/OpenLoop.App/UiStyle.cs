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

        /// <summary>壳里所有窗口一律不设窗口级 WS_EX_COMPOSITED（2026-12-19 全量迁移）：
        /// ① 它与自绘内容的重绘路径不兼容——ChatFlow 文字/流式换行闪，AntdUI.Table/CheckedListBox 等列表滚动也频繁闪；
        /// ② 运行时用 SetWindowLong 去位撤不掉已建立的合成态，Hide→Show 后行为仍像合成常驻。
        /// 显示瞬间的露白改由 <see cref="CloakOnShow"/> 的 DWM cloak 遮挡（建句柄/隐藏时遮住，切回显示后
        /// 同步重绘完整窗树再揭开），cloak 期间窗口不参与 DWM 合成、用户看不到未绘制帧；揭开时已是完整一帧，
        /// 最差也只是黑、不会白，且只在显示瞬间生效，不影响运行中重绘。
        /// ChatFlow 控件自身仍保留 WS_EX_COMPOSITED（见 ChatFlowControl.CreateParams）：它只影响控件内虚拟化行合成，
        /// 去掉会让行复用/搬移抖动回归（ChatFlow 0.1.102 实测）。
        /// 接入点：MainForm / FloatingSessionForm / SettingsForm / LedgerForm / IterationForm / AboutForm /
        /// EvalReportForm / ExtensionEditForm / FindingDetailForm / ImagePickerForm / ModelPropsForm /
        /// NotificationsForm / PluginEditForm / RuleForm / TempCleanupForm / WorkspaceHarnessForm。</summary>

        private const int GWL_EXSTYLE = -20;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        /// <summary>读窗口当前 ExStyle（含 WS_EX_COMPOSITED 位），供 Puppet 运行时确认聊天窗未带窗口级合成。</summary>
        internal static long ExStyleOf(Control control)
        {
            if (control == null || !control.IsHandleCreated) return 0;
            try { return GetWindowLongPtr(control.Handle, GWL_EXSTYLE).ToInt64(); }
            catch { return 0; }
        }

        private const int DWMWA_CLOAK = 13;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out int value, int size);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        private const uint RDW_INVALIDATE = 0x0001, RDW_ERASE = 0x0004, RDW_FRAME = 0x0400,
            RDW_ALLCHILDREN = 0x0080, RDW_UPDATENOW = 0x0100;

        internal static bool IsCloaked(Control control)
        {
            if (control == null || control.IsDisposed || !control.IsHandleCreated) return false;
            try
            {
                return DwmGetWindowAttribute(control.Handle, DWMWA_CLOAK, out int value, sizeof(int)) == 0 && value != 0;
            }
            catch { return false; }
        }

        private static bool SetCloak(Control control, bool on)
        {
            if (control == null || control.IsDisposed || !control.IsHandleCreated) return false;
            try
            {
                int value = on ? 1 : 0;
                return DwmSetWindowAttribute(control.Handle, DWMWA_CLOAK, ref value, sizeof(int)) == 0;
            }
            catch { return false; }
        }

        /// <summary>窗口显示瞬间用 DWM cloak 遮住、首帧完整绘制后再揭开（治「窗口已可见、内容还没画上」的露白帧）。
        /// 方案说明（2026-12-19 换版实测通过，见 docs/DESIGN-CHATFLOW-FLICKER.md）：
        /// · 为什么不用窗口级 WS_EX_COMPOSITED：它会让整窗常驻离屏合成，与 ChatFlow 文字重绘冲突（转移焦点/流式换行闪），
        ///   且运行时 SetWindowLong 去位撤不掉已建立的合成态（Hide→Show 后行为仍像合成常驻）；
        /// · DWM cloak（DWMWA_CLOAK）让窗口在遮住期间不参与 DWM 合成，用户看不到未绘制帧；解除前先用
        ///   Invalidate(true) + RedrawWindow(...UPDATENOW) 同步画完整窗树，揭开时就是一张完整帧——最差也是黑不是白；
        ///   cloak 只在显示瞬间生效，不常驻合成，不影响运行中重绘与 ChatFlow；
        /// · 隐藏（含 Hide→Show 循环）时重新遮上，下次显示同一路径揭开；排队解除期间又隐藏则保持遮住、排队作废，
        ///   等下次显示重新排队。状态转移抽在 <see cref="CloakLifecycle"/>（纯逻辑，单测钉住）。
        /// 调用点：MainForm / FloatingSessionForm / SettingsForm / LedgerForm / IterationForm / AboutForm / EvalReportForm /
        /// ExtensionEditForm / FindingDetailForm / ImagePickerForm / ModelPropsForm / NotificationsForm / PluginEditForm /
        /// RuleForm / TempCleanupForm / WorkspaceHarnessForm 各自构造（浮窗在 Show 前注册）；壳里所有窗口都不设窗口级 WS_EX_COMPOSITED。
        /// 注册时句柄若已建（HandleCreated 不会再触发）且窗口不可见，会立刻补遮一次。</summary>
        internal static void CloakOnShow(Form form)
        {
            if (form == null) return;
            var lifecycle = new CloakLifecycle();

            void Cloak()
            {
                if (SetCloak(form, true)) lifecycle.OnCloaked();
            }

            void Uncloak()
            {
                if (form.IsDisposed || !form.IsHandleCreated) return;
                // 排队期间又被藏起来：保持遮住，等下次显示再揭开
                if (!lifecycle.CanUncloak(form.Visible)) return;
                // 先把整窗树同步重绘完，再交给 DWM 显示：揭开时就是完整一帧
                try
                {
                    form.Invalidate(true);
                    RedrawWindow(form.Handle, IntPtr.Zero, IntPtr.Zero,
                        RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN | RDW_UPDATENOW);
                }
                catch { }
                lifecycle.OnUncloakAttempt(SetCloak(form, false));
            }

            void ScheduleUncloak()
            {
                try { form.BeginInvoke(new Action(Uncloak)); }
                catch { Uncloak(); }
            }

            form.HandleCreated += (_, _) =>
            {
                Cloak();
                if (lifecycle.OnHandleCreated(form.Visible)) ScheduleUncloak();
            };
            form.VisibleChanged += (_, _) =>
            {
                if (!form.Visible)
                {
                    lifecycle.OnVisibleChanged(false);
                    Cloak();
                    return;
                }
                // 显示消息处理完再揭开；Uncloak 会先同步画完整窗树，避免揭开时子控件还没画
                if (lifecycle.OnVisibleChanged(true)) ScheduleUncloak();
            };
            form.Shown += (_, _) => { if (lifecycle.OnShown()) ScheduleUncloak(); };
            form.Disposed += (_, _) => lifecycle.OnDisposed();
            // 注册时句柄已建（HandleCreated 不会再触发）：此刻不可见就补遮，显示事件仍会走揭开路径
            if (form.IsHandleCreated && !form.Visible) Cloak();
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
            // SplitterPanel 的父是 SplitContainer：它的 BackColor 是分隔条/页面底色（UiStyle.Page），不是面板内容底色。
            // 面板显式设了底色（如聊天区 UiStyle.Surface，浅色主题下就是白色）就不能照父色改，否则聊天留白被染成灰，
            // 且只有重排（RefreshNarrow）才改得回来——「切会话后聊天背景变灰，拖一下分隔条才恢复」（F-e9a07ef3）。
            // 「系统默认」只认 Control 底：SystemColors.Window 在浅色主题下正是显式铺的 UiStyle.Surface。
            if (control is SplitterPanel && !control.BackColor.IsEmpty
                && control.BackColor != Control.DefaultBackColor && control.BackColor != SystemColors.Control)
                return;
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

    /// <summary>
    /// DWM cloak 生命周期状态机（纯逻辑，不碰窗口句柄；P/Invoke 由 <see cref="UiStyle.CloakOnShow"/> 执行）。
    /// 钉住的状态转移：
    /// · 建句柄后 Cloak 成功 → Cloaked=true；若当时可见 → 排队解除（UncloakPending=true）；
    /// · VisibleChanged 显示：已遮住才排队；Shown：已遮住才排队（两者重复触发不会重复解除——回调里 CanUncloak 再判）；
    /// · VisibleChanged 隐藏：UncloakPending 清掉（排队回调作废），调用方重新 Cloak 遮住；
    /// · 解除回调执行时 CanUncloak(visible) = Cloaked &amp;&amp; UncloakPending &amp;&amp; visible；
    ///   解除成功 → Cloaked=false；解除失败 → 保持 Cloaked=true（下次显示再试）；
    /// · Dispose → 两个标志清零。
    /// </summary>
    internal sealed class CloakLifecycle
    {
        internal bool Cloaked { get; private set; }
        internal bool UncloakPending { get; private set; }

        /// <summary>SetCloak(true) 成功后调用：进入已遮住状态，旧排队作废。</summary>
        internal void OnCloaked()
        {
            Cloaked = true;
            UncloakPending = false;
        }

        /// <summary>句柄创建（Cloak 之后调用）：可见则排队解除，返回是否要排。</summary>
        internal bool OnHandleCreated(bool visible)
        {
            UncloakPending = Cloaked && visible;
            return UncloakPending;
        }

        /// <summary>可见性变化：隐藏时排队作废（返回 false，调用方重新 Cloak）；显示且已遮住时排队解除。</summary>
        internal bool OnVisibleChanged(bool visible)
        {
            if (!visible)
            {
                UncloakPending = false;
                return false;
            }
            if (!Cloaked) return false;
            UncloakPending = true;
            return true;
        }

        /// <summary>Shown：已遮住则排队解除。</summary>
        internal bool OnShown()
        {
            if (!Cloaked) return false;
            UncloakPending = true;
            return true;
        }

        /// <summary>解除回调现在能不能执行：仍遮住、排队有效、且窗口仍可见。</summary>
        internal bool CanUncloak(bool visible) => Cloaked && UncloakPending && visible;

        /// <summary>解除尝试结束（removed=SetCloak(false) 是否成功）：清排队，成功才离开已遮住状态。</summary>
        internal void OnUncloakAttempt(bool removed)
        {
            UncloakPending = false;
            if (removed) Cloaked = false;
        }

        internal void OnDisposed()
        {
            Cloaked = false;
            UncloakPending = false;
        }
    }
}
