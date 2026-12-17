using System.Drawing;

namespace OpenLoop.App
{
    /// <summary>
    /// 内联 SVG 图标（AntdUI 的 IconSvg 需要 SVG 字符串，不依赖外部文件）。
    /// 模板里的 {0} 是填充色占位符，便于同一图标在不同背景上取色。
    /// </summary>
    internal static class UiIcons
    {
        public static Icon App { get; } =
            new Icon(typeof(UiIcons).Assembly.GetManifestResourceStream("OpenLoop.App.app.ico"));

        public const string Menu =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M3 5h18v2H3zM3 11h18v2H3zM3 17h18v2H3z'/></svg>";

        public const string Plus =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M11 4h2v7h7v2h-7v7h-2v-7H4v-2h7z'/></svg>";

        public const string Close =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M6.4 5L12 10.6 17.6 5 19 6.4 13.4 12 19 17.6 17.6 19 12 13.4 6.4 19 5 17.6 10.6 12 5 6.4z'/></svg>";

        public const string Minimize =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M4 11h16v2H4z'/></svg>";

        public const string Maximize =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M5 5h14v14H5zm2 2v10h10V7z'/></svg>";

        public const string Restore =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M8 3h11v11h-2V5H8zM5 8h11v11H5zm2 2v7h7v-7z'/></svg>";

        public const string Send =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M3 20.5l18-8.5L3 3.5v6.2L15 12 3 14.3z'/></svg>";

        /// <summary>队列行「立即发送」（纸飞机）：把这条消息立刻发出并打断当前轮，与 ⚡（立即/等本轮模式切换）含义不同。</summary>
        public const string SendPlane =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M2.5 20.2L22 12 2.5 3.8l.1 6.3L16 12 2.6 13.9z'/></svg>";

        public const string Stop =
            "<svg viewBox='0 0 24 24'><rect fill='{0}' x='6' y='6' width='12' height='12' rx='2'/></svg>";

        public const string Settings =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M3 5h18v2H3zM3 17h18v2H3z'/><circle fill='{0}' cx='8' cy='6' r='3'/><circle fill='{0}' cx='16' cy='18' r='3'/></svg>";

        public const string List =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M4 5h3v3H4zM9 5h11v3H9zM4 10.5h3v3H4zM9 10.5h11v3H9zM4 16h3v3H4zM9 16h11v3H9z'/></svg>";

        public const string Folder =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M3 6a2 2 0 012-2h5l2 2h7a2 2 0 012 2v10a2 2 0 01-2 2H5a2 2 0 01-2-2z'/></svg>";

        public const string Model =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M8 3h2v3h4V3h2v3h3v3h3v2h-3v4h3v2h-3v3h-3v3h-2v-3h-4v3H8v-3H5v-3H2v-2h3v-4H2V9h3V6h3zm0 6v8h8V9z'/></svg>";

        public const string Effort =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M13 2L4 14h6l-1 8 9-12h-6z'/></svg>";

        public const string PanelOpen =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M14.4 5L16 6.6 10.6 12 16 17.4 14.4 19 7.4 12z'/></svg>";

        public const string PanelClose =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M9.6 5L8 6.6 13.4 12 8 17.4 9.6 19 16.6 12z'/></svg>";

        public const string Refresh =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 5a7 7 0 016.7 5H21l-3.5 4L14 10h2.4A5 5 0 007 12H5a7 7 0 017-7zm-6.7 9H3l3.5-4L10 14H7.6A5 5 0 0017 12h2a7 7 0 01-13.7 2z'/></svg>";

        public const string Undo =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 5V2L7 6.5 12 11V8a4.5 4.5 0 11-4.5 4.5H5A7 7 0 1012 5z'/></svg>";

        public const string Search =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M10 3a7 7 0 015.6 11.2l5.6 5.6-1.4 1.4-5.6-5.6A7 7 0 1110 3zm0 2a5 5 0 100 10 5 5 0 000-10z'/></svg>";

        /// <summary>全文搜索：放大镜 + 下方文档行（「在会话正文里搜」），与只筛标题的普通搜索区分。</summary>
        public const string FullText =
            "<svg viewBox='0 0 24 24'><g fill='none' stroke='{0}' stroke-width='1.8' stroke-linecap='round'>" +
            "<circle cx='9.6' cy='8' r='4.4'/><path d='M12.9 11.3L16 14.4'/>" +
            "<path d='M3.4 16h10.2M3.4 18.6h10.2M3.4 21.2h6.4'/></g></svg>";


        public const string Edit =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M4 20h4l10.5-10.5-4-4L4 16v4zm12.7-12.7l1.6-1.6a1 1 0 000-1.4l-2.6-2.6a1 1 0 00-1.4 0l-1.6 1.6z'/></svg>";

        public const string Trash =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M9 3h6l1 2h4v2H4V5h4zM6 8h12l-1 12a1 1 0 01-1 1H8a1 1 0 01-1-1zm3 2v9h2v-9zm4 0v9h2v-9z'/></svg>";

        /// <summary>查看密钥（按住显示明文）。</summary>
        public const string Eye =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 5C6.9 5 3.1 9.3 2 12c1.1 2.7 4.9 7 10 7s8.9-4.3 10-7c-1.1-2.7-4.9-7-10-7zm0 2c3.7 0 6.7 2.7 8.3 5-1.6 2.3-4.6 5-8.3 5s-6.7-2.7-8.3-5C5.3 9.7 8.3 7 12 7zm0 2a3 3 0 100 6 3 3 0 000-6zm0 2a1 1 0 110 2 1 1 0 010-2z'/></svg>";

        /// <summary>通知记录入口。</summary>
        public const string Bell =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 2a6 6 0 016 6v3.5l1.8 3.6a1 1 0 01-.9 1.4H5.1a1 1 0 01-.9-1.4L6 11.5V8a6 6 0 016-6zm-3 16h6a3 3 0 01-6 0z'/></svg>";

        /// <summary>立即插入下一步。</summary>
        public const string Bolt =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M13 2L4 14h6l-1 8 9-12h-6z'/></svg>";

        /// <summary>地址栏「前往」。</summary>
        public const string Go =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M13 4.6L20.4 12 13 19.4l-1.4-1.4 5-5H3.6v-2h13l-5-5z'/></svg>";

        /// <summary>用系统默认浏览器打开当前页。</summary>
        public const string External =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M14 3h7v7h-2V6.4l-8.3 8.3-1.4-1.4L17.6 5H14zM4 4h6v2H6v12h12v-4h2v6H4z'/></svg>";

        /// <summary>锁定网页交互。</summary>
        public const string Lock =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 2a5 5 0 015 5v2h1a2 2 0 012 2v9a2 2 0 01-2 2H6a2 2 0 01-2-2v-9a2 2 0 012-2h1V7a5 5 0 015-5zm0 2a3 3 0 00-3 3v2h6V7a3 3 0 00-3-3zm0 8a2 2 0 00-1 3.7V19h2v-3.3A2 2 0 0012 12z'/></svg>";

        /// <summary>解锁网页交互。</summary>
        public const string Unlock =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 2a5 5 0 015 5h-2a3 3 0 00-6 0v2h8a2 2 0 012 2v9a2 2 0 01-2 2H6a2 2 0 01-2-2v-9a2 2 0 012-2h1V7a5 5 0 015-5zm0 10a2 2 0 00-1 3.7V19h2v-3.3A2 2 0 0012 12z'/></svg>";

        /// <summary>搬进独立窗口。</summary>
        public const string Undock =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M3 5h13v3h-2V7H5v10h3v2H3zM10 9h11v11H10zm2 2v7h7v-7z'/></svg>";

        /// <summary>把独立窗口搬回侧栏（undock 的二态另一半）。</summary>
        public const string Dock =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M3 5h9v2H5v10h7v2H3zM13 8h9v3h-2V10h-5v9h3v-3h-2v-2h4v9h-2v-1h-5z'/></svg>";

        /// <summary>Loop 标识：同心圆（OpenLoop 自己的 Worker），与 Worker 的纯文字标题区分。</summary>
        public const string Loop =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 2a10 10 0 110 20 10 10 0 010-20zm0 3a7 7 0 100 14 7 7 0 000-14zm0 4a3 3 0 110 6 3 3 0 010-6z'/></svg>";

        /// <summary>Bot 标识：机器人（第三种会话类型，与 Worker 的状态点、Loop 的同心圆都不同）。</summary>
        public const string Bot =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M11 2h2v2h2.5A3.5 3.5 0 0119 7.5V9h1a1 1 0 011 1v5a1 1 0 01-1 1h-1v1.5a3.5 3.5 0 01-3.5 3.5h-7A3.5 3.5 0 015 17.5V16H4a1 1 0 01-1-1v-5a1 1 0 011-1h1V7.5A3.5 3.5 0 018.5 4H11zM8.5 6A1.5 1.5 0 007 7.5v10A1.5 1.5 0 008.5 19h7a1.5 1.5 0 001.5-1.5v-10A1.5 1.5 0 0015.5 6zM9 10h2v2H9zm4 0h2v2h-2zM9.5 14h5v1.5h-5z'/></svg>";

        /// <summary>分叉会话（/fork）：主干分出一条枝（不同于 Worker 的状态点、Loop 同心圆、Bot 机器人）。</summary>
        public const string Branch =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M4 3h2v18H4zM8 6h2.4c3.1 0 5.2 1.8 5.2 5v2c0 1.7 1 2.8 2.6 2.8H20v2h-1.8c-2.9 0-4.6-1.6-4.6-4.6v-2.2C13.6 8.8 12.4 8 10.4 8H8z'/></svg>";

        /// <summary>旁路会话（/btw 落成的历史）：主线之外绕开的一支（与分叉的主干分叉不同，也与列表图标不同）。</summary>
        public const string Btw =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M4 4h2v6h2.2c2.3 0 3.6 1.3 3.6 3.6V14h2.4c2.1 0 3.6 1.5 3.6 3.6V20h-2v-2.4c0-1.1-.7-1.8-1.8-1.8h-4.2v-2.2c0-1.1-.7-1.8-1.8-1.8H6V20H4z'/></svg>";

        /// <summary>协作视图：发起方与协作会话共用的图标（协作期间替换会话状态图标）。</summary>
        public const string Collab =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M8 11a3 3 0 110-6 3 3 0 010 6zm8 0a3 3 0 110-6 3 3 0 010 6zM2 20c0-3 2.7-5 6-5s6 2 6 5v1H2zm12.5-5c3 0 5.5 1.8 5.5 4.6V21h-5v-1c0-1.9-.7-3.6-1.9-4.8.5-.1.9-.2 1.4-.2z'/></svg>";

        /// <summary>agent 自动插入的消息（协作汇报）。</summary>
        public const string Auto =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M11 2h2v4h3a3 3 0 013 3v8a3 3 0 01-3 3H8a3 3 0 01-3-3V9a3 3 0 013-3h3zM9 10v2h2v-2zm4 0v2h2v-2zM9 14.5V16h6v-1.5z'/></svg>";

        /// <summary>等这一轮返回。</summary>
        public const string Clock =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 3a9 9 0 110 18 9 9 0 010-18zm0 2a7 7 0 100 14 7 7 0 000-14zm-1 2h2v5.6l4 2.4-1 1.7-5-3z'/></svg>";

        /// <summary>生图模型（画框 + 山 + 太阳）。</summary>
        public const string Image =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M5 4h14a2 2 0 012 2v12a2 2 0 01-2 2H5a2 2 0 01-2-2V6a2 2 0 012-2zm0 2v9.6l4.2-4.2 3.3 3.3 3.1-4.1L19 14V6z'/><circle fill='{0}' cx='15.5' cy='9' r='1.5'/></svg>";

        /// <summary>上传附件（回形针）。</summary>
        public const string Attach =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M16.5 6.5l-7.8 7.8a2.5 2.5 0 003.5 3.5l8-8a4.5 4.5 0 00-6.4-6.4l-8.3 8.3a6.5 6.5 0 009.2 9.2l6.6-6.6-1.4-1.4-6.6 6.6a4.5 4.5 0 01-6.4-6.4l8.3-8.3a2.5 2.5 0 013.5 3.5l-8 8a.5.5 0 01-.7-.7l7.8-7.8-1.3-1.3z'/></svg>";

        public const string DotShape =
            "<svg viewBox='0 0 24 24'><circle cx='12' cy='12' r='7' fill='{0}'/></svg>";

        /// <summary>保存（软盘，目标面板的四态状态位）。</summary>
        public const string Save =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M5 3h11l3 3v15H5zm2 2v4h8V5zm0 8v6h10v-6z'/></svg>";

        /// <summary>警告（保存失败 / 磁盘已变）。</summary>
        public const string Warning =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 3l10 18H2zm0 4.6L5.7 19h12.6zM11 10h2v5h-2zm0 6h2v2h-2z'/></svg>";

        /// <summary>主菜单「主题」二级菜单（调色板）。</summary>
        public const string Theme =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 3a9 9 0 000 18c1.1 0 2-.9 2-2 0-.5-.2-.9-.5-1.3-.3-.4-.5-.8-.5-1.2 0-1.1.9-2 2-2h1.5A4.5 4.5 0 0021 10c0-3.9-4-7-9-7zM7.5 12a1.5 1.5 0 110-3 1.5 1.5 0 010 3zm3-4a1.5 1.5 0 110-3 1.5 1.5 0 010 3zm5 0a1.5 1.5 0 110-3 1.5 1.5 0 010 3z'/></svg>";

        /// <summary>主菜单「语言」二级菜单（地球）。</summary>
        public const string Language =
            "<svg viewBox='0 0 24 24'><g fill='none' stroke='{0}' stroke-width='1.8'><circle cx='12' cy='12' r='9'/><ellipse cx='12' cy='12' rx='4' ry='9'/><path d='M3 12h18M4.5 7h15M4.5 17h15'/></g></svg>";

        /// <summary>关于。</summary>
        public const string Info =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M12 2a10 10 0 110 20 10 10 0 010-20zm0 2a8 8 0 100 16 8 8 0 000-16zm-1 5h2v2h-2zm0 3h2v6h-2z'/></svg>";

        /// <summary>退出（门 + 外指箭头）。</summary>
        public const string Exit =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M10 3h8a1 1 0 011 1v16a1 1 0 01-1 1h-8v-2h7V5h-7zM8.6 7.4L13.2 12l-4.6 4.6-1.4-1.4 2.2-2.2H3v-2h6.4L7.2 8.8z'/></svg>";

        /// <summary>改进此页：画笔 + 页签（针对象限外的页面/区域提出修订意见）。</summary>
        public const string Improve =
            "<svg viewBox='0 0 24 24'><path fill='{0}' d='M4 18.5l.8-3.2L14.2 5.9a1.4 1.4 0 012 2L6.8 17.3z'/>"
            + "<path fill='{0}' d='M4 21h16v1.6H4zM15.6 4.7l1.4-1.4a1.5 1.5 0 012.1 0l1.6 1.6a1.5 1.5 0 010 2.1l-1.4 1.4z'/></svg>";

        public static string Dot(Color color) => Of(DotShape, color);

        /// <summary>
        /// 等待后台回调：橙色时钟外环 + 状态色指针（叠加在会话状态上，Web 壳同一形状）。
        /// 会话空闲但还有命令在后台跑时，标签页与列表用它代替状态点。
        /// </summary>
        public static string Wait(Color color) =>
            $"<svg viewBox='0 0 24 24'><circle cx='12' cy='12' r='9' fill='none' stroke='{Hex(UiStyle.Wait)}' stroke-width='3'/>"
            + $"<path d='M12 6v7l5 3' fill='none' stroke='{Hex(color)}' stroke-width='3' stroke-linecap='round'/></svg>";

        /// <summary>睡眠（zzZ）：长时间没有思维链/工具输出，宿主将断开并继续；与「等待回调」同一橙色系、更重一档。</summary>
        public static string Sleep(Color color) =>
            $"<svg viewBox='0 0 24 24'><g fill='none' stroke='{Hex(color)}' stroke-width='2.2' stroke-linecap='round' stroke-linejoin='round'>"
            + "<path d='M3 5h5.5L3 10.5h5.5'/><path d='M10 9h7l-7 7h7'/><path d='M17 2.5h4.5L17 7h4.5'/></g></svg>";

        /// <summary>呼吸动画的帧数：运行中的标签页图标在底色与本色之间来回渐变。</summary>
        public const int BreathFrames = 8;

        /// <summary>
        /// 呼吸帧的进程内缓存：标签页节拍是 10Hz，每个运行中的页签每拍都要一串 SVG，
        /// 不缓存的话每秒要现算十几次颜色混合 + 字符串拼接（页签一多就是纯 UI 线程浪费）。
        /// 相位只取 <see cref="BreathFrames"/> 个值，配色种类又很少，命中率接近 100%。
        /// </summary>
        private static readonly Dictionary<(string Template, Color Color, int Phase), string> BreathCache = new();

        public static string Breath(string template, Color color, int phase)
        {
            var key = (template ?? "", color, phase % BreathFrames);
            if (BreathCache.TryGetValue(key, out var cached)) return cached;

            double wave = (Math.Sin(2 * Math.PI * key.Item3 / BreathFrames) + 1) / 2;
            string svg = Of(template, Mix(UiStyle.Surface, color, 0.3 + 0.7 * wave));
            BreathCache[key] = svg;
            return svg;
        }

        private static Color Mix(Color back, Color color, double ratio) => Color.FromArgb(
            (int)Math.Round(back.R + (color.R - back.R) * ratio),
            (int)Math.Round(back.G + (color.G - back.G) * ratio),
            (int)Math.Round(back.B + (color.B - back.B) * ratio));

        // 项目列表每次刷新都会重画全部头像：同（字母, 颜色, 尺寸）只画一次，位图全程复用。
        private static readonly Dictionary<(string, Color, int), Image> Avatars = new();

        public static Image Avatar(string text, Color color, int size)
        {
            string letter = string.IsNullOrWhiteSpace(text) ? "?" : text.Trim()[..1].ToUpperInvariant();
            if (Avatars.TryGetValue((letter, color, size), out var cached)) return cached;

            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            int r = Math.Max(4, size / 4);
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(0, 0, r * 2, r * 2, 180, 90);
            path.AddArc(size - r * 2, 0, r * 2, r * 2, 270, 90);
            path.AddArc(size - r * 2, size - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(0, size - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
            using var font = new Font("Segoe UI", size * 0.45F, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(letter, font, Brushes.White, new RectangleF(0, 0, size, size), sf);
            Avatars[(letter, color, size)] = bmp;
            return bmp;
        }

        public static string Of(string template, Color color) => string.Format(template, Hex(color));

        private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
