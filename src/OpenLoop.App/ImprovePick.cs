using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace OpenLoop.App
{
    /// <summary>
    /// 一次「改进此页」的目标描述。命中具体控件时 <see cref="Note"/> 带控件定位指导，
    /// 由 <c>MainForm.UiImprovePrompt</c> 原样落进会话的「说明」字段。
    /// </summary>
    internal sealed record ImproveTarget(string Kind, string Name, string Owner, string Path, string Note = "")
    {
        /// <summary>换一段说明（页面对象不变，只补控件定位指导）。</summary>
        public ImproveTarget WithNote(string note) => this with { Note = note ?? "" };
    }

    /// <summary>
    /// 「改进此页」的两段式控件拾取：点按钮进入拾取模式（扳手光标 + 描边高亮 + 说明气泡），
    /// 再点目标控件落定；拾取期间再点同一个按钮 = 改进整个页面；Esc / 右键 / 点到壳外 = 取消。
    ///
    /// 机制借鉴 Windows 对话框的帮助按钮（SC_CONTEXTHELP：系统捕获鼠标 → 命中窗口 → WM_HELP），
    /// 不用 OLE 拖放、不给任何控件挂 AllowDrop：进入拾取后自己捕获鼠标、自己 WindowFromPoint 命中。
    /// 因此 TextBox / WebView2 这类自带 drop target 的控件也不会漏，AntdUI 的自绘控件同样无需配合。
    /// </summary>
    internal static class ImprovePick
    {
        private static Session _live;

        public static bool Active => _live != null;

        /// <summary>
        /// 进入拾取模式。<paramref name="source"/> 是「改进此页」入口按钮本身：
        /// 拾取期间再点它 = 放弃拾取、直接改进整页（不需要指定控件时的语义）。
        /// </summary>
        public static void Enter(Control source, ImproveTarget page, Action<ImproveTarget> open)
        {
            if (source == null || page == null || open == null) return;

            // 已经在拾取：再进一次不是开第二个会话。
            // 同一个按钮 → 改进整页（正常情况下该点击被拾取层吞掉、走 Session.Settle 的整页分支，这里兜底）；
            // 不同按钮（例如拾取中切到另一个窗体的入口）→ 停掉旧拾取、按新入口重新开始。
            if (_live != null)
            {
                bool same = ReferenceEquals(_live.Source, source);
                Cancel();
                if (same)
                {
                    open(page);
                    return;
                }
            }

            Form form = source.FindForm();
            if (form == null || !form.IsHandleCreated || form.IsDisposed) return;

            var session = new Session(source, page, open);
            _live = session;
            session.Start();
        }

        /// <summary>退出拾取模式（无副作用）。</summary>
        public static void Cancel()
        {
            Session live = _live;
            _live = null;
            live?.Stop();
        }

        /// <summary>落定：先把全局状态摘掉，别让落定后的点击再进一次拾取。</summary>
        private static void Release(Session session)
        {
            if (ReferenceEquals(_live, session)) _live = null;
        }

        /// <summary>
        /// 命中控件 → 给 agent 的定位指导：控件路径 + 标识 + 代码线索 + 端适用范围。
        /// 用户不必描述控件名，agent 照这段就能直接落到源码。
        /// </summary>
        internal static string Describe(Control hit, ImproveTarget page)
        {
            if (hit == null) return "";

            var lines = new List<string>
            {
                "用户把「改进此页」切到控件拾取模式后直接点选了这个控件（无需口头描述控件名）：",
                "",
                $"- 控件：{hit.GetType().Name}{Named(hit)}{TextOf(hit)}",
                $"- 控件路径：{ControlPath(hit)}"
            };

            string clue = SourceClue(hit);
            if (clue.Length > 0) lines.Add("- 代码线索：" + clue);

            lines.Add("");
            lines.Add("- 端适用范围：" + Scope(hit, page));
            return string.Join("\n", lines);
        }

        private static string Named(Control c)
            => string.IsNullOrWhiteSpace(c.Name) ? "" : $" · Name={c.Name}";

        private static string TextOf(Control c)
        {
            string text = "";
            try { text = c.Text ?? ""; } catch { }
            text = text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (text.Length == 0) return "";
            if (text.Length > 40) text = text[..40] + "…";
            return $" · 文本「{text}」";
        }

        /// <summary>控件路径：窗体 → 各层控件（类型[Name]），从外到内。</summary>
        internal static string ControlPath(Control c)
        {
            var chain = new List<string>();
            for (Control cur = c; cur != null; cur = cur.Parent)
            {
                string piece = cur.GetType().Name;
                string name = cur.Name;
                if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, piece, StringComparison.Ordinal))
                    piece += $"[{name}]";
                chain.Insert(0, piece);
                if (cur is Form) break;
            }
            return string.Join(" → ", chain);
        }

        /// <summary>
        /// 双端分野：目标属 WinForms 壳还是共用层，改动在哪一端生效。
        /// 只对一端生效的改动不能让 agent 顺手当成两端同步。
        /// </summary>
        private static string Scope(Control hit, ImproveTarget page)
        {
            string owner = page?.Owner ?? "";
            bool browser = hit is BrowserView
                || hit.GetType().Name.Contains("WebView", StringComparison.OrdinalIgnoreCase)
                || owner.Contains("网页", StringComparison.Ordinal);

            if (browser)
            {
                string url = "";
                try { url = (hit as BrowserView)?.Url ?? ""; } catch { }
                string where = string.IsNullOrWhiteSpace(url) ? "" : $"（当前页面：{url}）";
                return "该控件是右侧内嵌浏览器（WebView2），界面实现属 Web 壳 src/OpenLoop.Assets/wwwroot（app.js、style.css），"
                    + $"改动只对 Web 端生效{where}。"
                    + "若该行为在 WinForms 壳（src/OpenLoop.App）也有对应实现，需回填另一侧保持一致；"
                    + "涉及业务逻辑/协议/状态/文案等通用功能的，应落在共用层（OpenLoop.Service / Core），两端同源生效。";
            }

            return "该控件属 WinForms 壳（src/OpenLoop.App）。"
                + "通用功能（业务逻辑、协议、状态、提示文案、两端行为一致的部分）应落在共用层（OpenLoop.Service / Core），改完两端同源生效；"
                + "改共用层时同轮检查 Web 壳（src/OpenLoop.Assets/wwwroot/app.js）是否有对应实现需同步。"
                + "纯壳交互与布局（WinForms 控件树、Designer、AntdUI 绘制）只影响 WinForms 端。";
        }

        /// <summary>
        /// 源码线索：在源码树的 Designer 文件里找 <c>Name = "xxx"</c> 的首个命中行。
        /// 源码不在本机时返回空串，不阻断拾取。
        /// </summary>
        private static string SourceClue(Control c)
        {
            string name = c?.Name ?? "";
            if (string.IsNullOrWhiteSpace(name)) return "";
            try
            {
                var facts = global::OpenLoop.Service.Source.EnvironmentGuide.Cached;
                if (facts == null || !facts.SourcePresent) return "";
                string appRoot = Path.Combine(facts.SourceRoot, "src", "OpenLoop.App");
                string root = Directory.Exists(appRoot) ? appRoot : facts.SourceRoot;
                if (!Directory.Exists(root)) return "";

                string needle = $"Name = \"{name}\"";
                int files = 0;
                foreach (string file in Directory.EnumerateFiles(root, "*.Designer.cs", SearchOption.AllDirectories))
                {
                    if (++files > 400) break;
                    if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
                    if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
                    if (new FileInfo(file).Length > 2 * 1024 * 1024) continue;

                    int line = 0;
                    foreach (string text in File.ReadLines(file))
                    {
                        line++;
                        if (text.Contains(needle, StringComparison.Ordinal))
                            return $"{Rel(facts.SourceRoot, file)}:{line}（搜 {needle}）";
                    }
                }
            }
            catch
            {
                // 检索失败不影响拾取：note 里少一行线索而已
            }
            return "";
        }

        private static string Rel(string root, string file)
        {
            try
            {
                string full = Path.GetFullPath(file);
                string bas = Path.GetFullPath(root);
                if (full.StartsWith(bas, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(bas.Length).TrimStart('\\', '/').Replace('\\', '/');
            }
            catch { }
            return file;
        }

        /// <summary>
        /// 命中测试：屏幕坐标 → 本进程的控件。高亮窗自己带 WS_EX_TRANSPARENT，不会被命中；
        /// 点到别的进程返回 null（= 取消）。
        /// </summary>
        internal static Control HitTest(Point screen)
        {
            IntPtr hwnd = WindowFromPoint(new POINT { X = screen.X, Y = screen.Y });
            if (hwnd == IntPtr.Zero) return null;
            Control hit = Control.FromChildHandle(hwnd);
            if (hit is Hud) return null;
            return Deepen(hit, screen);
        }

        /// <summary>
        /// 非窗口化子控件（AntdUI 自绘控件、Label、PictureBox 等没有独立 HWND）不会出现在
        /// WindowFromPoint 的结果里：拿到承载窗口后再按屏幕坐标在控件树里向下钻到最深的那一个，
        /// 拾取才能精确到用户真正看到的那一格。向下钻用 GetChildAtPoint，它按真实 z 序命中。
        /// </summary>
        private static Control Deepen(Control root, Point screen)
        {
            if (root == null) return null;
            Control cur = root;
            for (int depth = 0; depth < 16; depth++)
            {
                if (cur.Controls.Count == 0) break;
                Point local;
                try { local = cur.PointToClient(screen); } catch { break; }
                if (!cur.ClientRectangle.Contains(local)) break;

                Control child;
                try { child = cur.GetChildAtPoint(local, GetChildAtPointSkip.None); }
                catch { break; }
                if (child == null || ReferenceEquals(child, cur)) break;
                cur = child;
            }
            return cur;
        }

        /// <summary>
        /// 把命中细化成「用户眼里的控件」：纯布局容器（panel/tableLayoutPanel 这类没名字的）
        /// 上溯到最近一个有标识的祖先，免得高亮一片空白却给不出可定位的名字。
        /// </summary>
        internal static Control Refine(Control hit)
        {
            if (hit == null) return null;
            for (Control cur = hit; cur != null; cur = cur.Parent)
            {
                if (cur is Form) break;
                if (HasIdentity(cur)) return cur;
            }
            return hit;
        }

        private static bool HasIdentity(Control c)
        {
            string name = c.Name ?? "";
            if (name.Length > 0
                && !name.StartsWith("panel", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("tableLayoutPanel", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("flowLayoutPanel", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("splitContainer", StringComparison.OrdinalIgnoreCase))
                return true;
            string text = "";
            try { text = c.Text ?? ""; } catch { }
            return text.Trim().Length > 0;
        }

        /// <summary>命中结果是不是「整页」语义（命中入口按钮本身/它的子控件、窗体）。</summary>
        private static bool IsWholePage(Control hit, Control source, Form form)
        {
            if (hit == null) return true;
            if (source != null)
            {
                if (ReferenceEquals(hit, source)) return true;
                // 按钮内部的子控件（图标/文字层）也是「点的是这个按钮」
                for (Control cur = hit.Parent; cur != null; cur = cur.Parent)
                {
                    if (ReferenceEquals(cur, source)) return true;
                    if (cur is Form) break;
                }
            }
            return hit is Form && ReferenceEquals(hit, form);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);

        /// <summary>一次拾取会话：捕获鼠标、跟手高亮、落定或取消。</summary>
        private sealed class Session : IMessageFilter
        {
            private const int WM_MOUSEMOVE = 0x0200;
            private const int WM_LBUTTONDOWN = 0x0201;
            private const int WM_LBUTTONUP = 0x0202;
            private const int WM_LBUTTONDBLCLK = 0x0203;
            private const int WM_RBUTTONDOWN = 0x0204;
            private const int WM_RBUTTONUP = 0x0205;
            private const int WM_KEYDOWN = 0x0100;
            private const int WM_CAPTURECHANGED = 0x0215;
            private const int VK_ESCAPE = 0x1B;

            private readonly Control _source;
            private readonly Form _form;
            private readonly Action<ImproveTarget> _open;
            private readonly Hud _box = new();
            private readonly Cursor _previousCursor;
            private Control _hover;
            private Control _boxedControl;
            private Rectangle _boxedRect;
            private string _boxedLabel;
            private bool _settled;
            private bool _stopped;
            private int _lastHintTick;

            public Session(Control source, ImproveTarget page, Action<ImproveTarget> open)
            {
                _source = source;
                _form = source.FindForm();
                _open = open;
                Page = page;
                _previousCursor = source.Cursor;
            }

            public ImproveTarget Page { get; }

            public Control Source => _source;

            public void Start()
            {
                Application.AddMessageFilter(this);
                if (_form != null) _form.FormClosed += OnFormClosed;
                _source.Cursor = WrenchCursor.Value;
                _source.Capture = true;
                Point at = Cursor.Position;
                UpdateHover(at);
                Hint.Show(at);
            }

            private void OnFormClosed(object sender, FormClosedEventArgs e) => Cancel();

            public void Stop()
            {
                if (_stopped) return;
                _stopped = true;
                Application.RemoveMessageFilter(this);
                if (_form != null) _form.FormClosed -= OnFormClosed;
                Hint.Hide();
                try { _source.Cursor = _previousCursor ?? Cursors.Default; } catch { }
                try { if (_source.IsHandleCreated) _source.Capture = false; } catch { }
                Cursor.Current = Cursors.Default;
                _box.HideLayer();
                _box.Dispose();
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (_stopped) return false;
                // 落定后到弹窗之间的空档：吞掉输入，避免又走一次入口
                if (_settled) return m.Msg is WM_MOUSEMOVE or WM_LBUTTONDOWN or WM_LBUTTONUP
                    or WM_LBUTTONDBLCLK or WM_RBUTTONDOWN or WM_RBUTTONUP or WM_KEYDOWN;

                switch (m.Msg)
                {
                    case WM_MOUSEMOVE:
                        // 捕获期间没有别的窗口发 WM_SETCURSOR，逐帧维持扳手光标最稳
                        Cursor.Current = WrenchCursor.Value;
                        UpdateHover(Cursor.Position);
                        return true;

                    case WM_LBUTTONDOWN:
                    case WM_LBUTTONDBLCLK:
                        if (HitTest(Cursor.Position) == null)
                        {
                            Cancel();
                            return false;
                        }
                        return true;

                    case WM_LBUTTONUP:
                        return Settle();

                    case WM_RBUTTONDOWN:
                    case WM_RBUTTONUP:
                        Cancel();
                        return true;

                    case WM_KEYDOWN:
                        if ((int)m.WParam == VK_ESCAPE)
                        {
                            Cancel();
                            return true;
                        }
                        return false;

                    case WM_CAPTURECHANGED:
                        // 点到别的应用、系统弹了窗、或宿主窗被激活抢走捕获：直接退出拾取，
                        // 否则会留下一个「光标是扳手、点哪儿都没反应」的僵态
                        if (!_settled) Cancel();
                        return false;

                    default:
                        return false;
                }
            }

            private bool Settle()
            {
                if (_settled) return true;
                _settled = true;
                ImprovePick.Release(this);

                // 只用移动过程中已经算好的命中：松手瞬间再算一次会拿到没被 Refine 过的控件
                Control hit = _hover;
                if (hit == null)
                {
                    // 落在壳外：静默取消，这一下点击还给下面的窗口
                    Stop();
                    return false;
                }

                bool wholePage = IsWholePage(hit, _source, _form);
                ImproveTarget target = wholePage ? Page : Page.WithNote(Describe(hit, Page));

                Application.RemoveMessageFilter(this);
                try { _source.Cursor = _previousCursor ?? Cursors.Default; } catch { }
                try { if (_source.IsHandleCreated) _source.Capture = false; } catch { }
                Cursor.Current = Cursors.Default;

                // 定格高亮一小会儿再收：确认窗一弹出，用户就看不到刚才选的是哪个控件了
                var timer = new System.Windows.Forms.Timer { Interval = 200 };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    Stop();
                    try { _open(target); }
                    catch (Exception ex) { AppLog.Warn("改进此页拾取落定失败：" + ex.Message); }
                };
                timer.Start();
                return true;
            }

            private void Cancel()
            {
                if (_settled) return;
                _settled = true;
                ImprovePick.Release(this);
                Stop();
            }

            private void UpdateHover(Point screen)
            {
                if (_settled) return;

                Control hit = HitTest(screen);
                if (hit == null)
                {
                    _hover = null;
                    _boxedControl = null;
                    _boxedLabel = null;
                    _box.HideLayer();
                    return;
                }

                _hover = Refine(hit);
                Rectangle box = _hover.RectangleToScreen(_hover.ClientRectangle);
                if (box.Width <= 0 || box.Height <= 0) box = _hover.RectangleToScreen(_hover.Bounds);

                // 只在目标或位置真的变了时重画分层窗：鼠标在同一个控件里移动不该整块重绘
                bool self = IsWholePage(_hover, _source, _form);
                string label = self ? Localization.T("再次点击 = 改进整个页面") : Label(_hover);
                if (!ReferenceEquals(_boxedControl, _hover) || _boxedRect != box || _boxedLabel != label)
                {
                    _boxedControl = _hover;
                    _boxedRect = box;
                    _boxedLabel = label;
                    _box.ShowBox(box, label, self);
                }

                int now = Environment.TickCount;
                if (now - _lastHintTick < 16) return;
                _lastHintTick = now;
                Hint.Show(screen);
            }

            private static string Label(Control c)
            {
                string type = c.GetType().Name;
                string name = c.Name ?? "";
                string text = "";
                try { text = (c.Text ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); } catch { }
                if (text.Length > 18) text = text[..18] + "…";

                var parts = new List<string> { type };
                if (name.Length > 0) parts.Add(name);
                if (text.Length > 0) parts.Add(text);
                return string.Join(" · ", parts);
            }
        }

        /// <summary>拾取期间跟随光标的说明气泡（无焦点、点击穿透、不进 Alt-Tab）。</summary>
        private static class Hint
        {
            private static Hud _tip;
            private static string _text;
            private static Point _at;

            private const string Default =
                "点击要改进的控件；不需要指定控件时，再次点击「改进此页」按钮 = 改进整个页面；Esc 取消";

            public static void Show(Point screen)
            {
                string text = Localization.T(Default);
                if (_tip == null || _tip.IsDisposed) _tip = new Hud();
                if (_at == screen && _text == text) return;
                _at = screen;
                _text = text;
                _tip.ShowText(screen, text);
            }

            public static void Hide()
            {
                _tip?.HideLayer();
                _at = Point.Empty;
                _text = null;
            }
        }

        /// <summary>
        /// 拾取光标：扳手（Segoe Fluent Icons / Segoe MDL2 Assets 的 Repair 字形 \uE90F，运行时渲染，
        /// 不带 .cur 资源；字体缺失时手绘扳手，仍失败则退回十字）。
        /// </summary>
        private static class WrenchCursor
        {
            private static Cursor _cursor;
            private static bool _tried;

            public static Cursor Value
            {
                get
                {
                    if (!_tried)
                    {
                        _tried = true;
                        try { _cursor = Build(); } catch { _cursor = null; }
                    }
                    return _cursor ?? Cursors.Cross;
                }
            }

            private static Cursor Build()
            {
                int size = Math.Max(32, SystemInformation.CursorSize.Width);
                using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    string family = PickFamily();
                    if (family != null) DrawGlyph(g, size, family);
                    else DrawFallback(g, size);
                }
                return new Cursor(bmp.GetHicon());
            }

            private static void DrawGlyph(Graphics g, int size, string family)
            {
                using var font = new Font(family, size * 0.80f, FontStyle.Regular, GraphicsUnit.Pixel);
                using var format = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                using var path = new GraphicsPath();
                path.AddString("\uE90F", font.FontFamily, (int)font.Style, font.Size, new PointF(0, 0), format);

                // 居中：字形基线与中心不一致，按实际包围盒摆正
                var bounds = path.GetBounds();
                using var place = new Matrix();
                place.Translate((size - bounds.Width) / 2f - bounds.X, (size - bounds.Height) / 2f - bounds.Y);
                path.Transform(place);

                // 白色描边让扳手在任何底色上都看得见
                using var outline = new Pen(Color.FromArgb(235, 255, 255, 255), Math.Max(1.4f, size / 18f));
                using var brush = new SolidBrush(UiStyle.Accent);
                g.DrawPath(outline, path);
                g.FillPath(brush, path);
            }

            private static string PickFamily()
            {
                string[] wanted = ["Segoe Fluent Icons", "Segoe MDL2 Assets"];
                foreach (FontFamily family in FontFamily.Families)
                {
                    foreach (string want in wanted)
                    {
                        if (string.Equals(family.Name, want, StringComparison.OrdinalIgnoreCase)) return want;
                    }
                }
                return null;
            }

            /// <summary>字体缺失时手绘扳手：斜柄 + 顶端开口的环。</summary>
            private static void DrawFallback(Graphics g, int size)
            {
                float s = size;
                using var white = new Pen(Color.White, Math.Max(3.4f, s / 7.5f))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                using var accent = new Pen(UiStyle.Accent, Math.Max(1.8f, s / 15f))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };

                var a = new PointF(s * 0.72f, s * 0.88f);
                var b = new PointF(s * 0.38f, s * 0.52f);
                g.DrawLine(white, a, b);
                g.DrawLine(accent, a, b);

                var head = new RectangleF(s * 0.36f, s * 0.06f, s * 0.40f, s * 0.40f);
                g.DrawArc(white, head, 45, 270);
                g.DrawArc(accent, head, 45, 270);
                g.DrawLine(white, s * 0.56f, s * 0.06f, s * 0.72f, s * 0.22f);
                g.DrawLine(accent, s * 0.56f, s * 0.06f, s * 0.72f, s * 0.22f);
            }
        }
    }
}
