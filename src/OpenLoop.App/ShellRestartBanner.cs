using System.Drawing.Drawing2D;
using System.Drawing.Text;
using OpenLoop.Service.Shell;

namespace OpenLoop.App
{
    /// <summary>
    /// 换壳 helper 的等待横幅：helper 是个无界面进程，旧壳退出后到新壳进界面之间没有任何画面，
    /// 用户不知道进度是否还在走。这里给一个置顶小窗（旋转弧 + 扫动进度条 + 已等待秒数），
    /// 新壳写 started 标记（进到界面）后自己关掉；失败时留一句原因并稍后关闭。
    /// </summary>
    internal static class ShellRestartUi
    {
        /// <summary>helper 入口：开横幅，后台跑 <see cref="ShellUpdate"/>，结束后收起。</summary>
        public static int Run(string[] args, bool restart)
        {
            ApplicationConfiguration.Initialize();
            try
            {
                var settings = AppSettings.Load();
                Localization.Apply(settings.Language);
                UiStyle.Apply(UiStyle.Parse(settings.Theme));
            }
            catch (Exception ex)
            {
                AppLog.Warn("换壳横幅读设置失败（用默认外观）：" + ex.Message);
            }

            using var banner = new ShellRestartBanner();
            int code = -1;
            var worker = new Thread(() =>
            {
                try
                {
                    code = restart
                        ? ShellUpdate.Restart(args, banner.Report)
                        : ShellUpdate.Run(args, banner.Report);
                }
                catch (Exception ex)
                {
                    AppLog.Error("换壳 helper 异常", ex);
                    banner.Report(ShellUpdatePhase.Failed);
                    code = 3;
                }
                finally
                {
                    banner.Finish(code);
                }
            })
            {
                IsBackground = true,
                Name = "shell-restart"
            };

            banner.Shown += (_, _) => worker.Start();
            Application.Run(banner);
            return code;
        }
    }

    /// <summary>无边框置顶小横幅：全自绘，动画由 30fps 计时器驱动。</summary>
    internal sealed class ShellRestartBanner : Form
    {
        private const int LogicalWidth = 460;
        private const int LogicalHeight = 160;

        private readonly System.Windows.Forms.Timer _tick = new() { Interval = 33 };
        private readonly DateTime _started = DateTime.UtcNow;
        private Font _titleFont;
        private Font _bodyFont;
        private Font _hintFont;
        private float _scale = 1f;
        private float _angle;
        private float _sweep;
        private ShellUpdatePhase _phase = ShellUpdatePhase.WaitingForExit;
        private bool _failed;
        private bool _done;
        private bool _finished;

        public ShellRestartBanner()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            TopMost = true;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UiStyle.Surface;
            Text = Localization.T("ShellRestartTitle");

            _tick.Tick += (_, _) =>
            {
                _angle = (_angle + 9f) % 360f;
                _sweep = (_sweep + 0.014f) % 2f;
                Invalidate();
            };
            _tick.Start();
        }

        // 旧壳还在时横幅就起来了：不抢焦点，用户正在输入的内容不被打断
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW：无边框窗也要一点立体感
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _scale = Math.Max(1f, DeviceDpi / 96f);
            ClientSize = new Size(S(LogicalWidth), S(LogicalHeight));
            var area = (Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position)).WorkingArea;
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
            using var path = Rounded(new RectangleF(0, 0, Width, Height), S(18));
            Region = new Region(path);

            // 字号是「点」，由 GDI 按 DPI 渲染，这里不能再乘 _scale（那会按 DPI 放大两次）；
            // _scale 只用于窗口与像素盒尺寸。
            _titleFont = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold);
            _bodyFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            _hintFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            using (var back = new SolidBrush(UiStyle.Surface)) g.FillRectangle(back, ClientRectangle);
            using (var border = new Pen(UiStyle.Border, Math.Max(1f, _scale)))
            using (var frame = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), S(18)))
                g.DrawPath(border, frame);

            float pad = S(22);
            float cx = pad + S(16);
            float cy = pad + S(17);
            DrawBadge(g, cx, cy);

            float textX = cx + S(26);
            float textRight = Width - pad;
            using (var title = new SolidBrush(UiStyle.Text))
                g.DrawString(Localization.T("ShellRestartTitle"), _titleFont, title, textX, pad - S(4));

            if (!_done && !_failed)
            {
                string elapsed = $"{(int)(DateTime.UtcNow - _started).TotalSeconds}s";
                var size = g.MeasureString(elapsed, _hintFont);
                using var dim = new SolidBrush(UiStyle.Muted);
                g.DrawString(elapsed, _hintFont, dim, textRight - size.Width, pad);
            }

            string phase = Localization.T(PhaseKey(_phase));
            using (var body = new SolidBrush(_failed ? UiStyle.Error : UiStyle.Muted))
                g.DrawString(phase, _bodyFont, body, textX, pad + S(32));

            string hint = Localization.T(_failed ? "ShellRestartClose" : "ShellRestartHint");
            using (var dim = new SolidBrush(UiStyle.Muted))
                g.DrawString(hint, _hintFont, dim, textX, pad + S(58));

            DrawProgress(g, pad, Height - pad - S(6), Width - pad * 2);
        }

        private void DrawBadge(Graphics g, float cx, float cy)
        {
            float r = S(13);
            if (_done || _failed)
            {
                using var fill = new SolidBrush(_failed ? UiStyle.Error : UiStyle.Success);
                g.FillEllipse(fill, cx - r, cy - r, r * 2, r * 2);
                using var mark = new Pen(Color.White, S(2.4f))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                if (_failed)
                {
                    g.DrawLine(mark, cx, cy - S(6), cx, cy + S(2));
                    using var dot = new SolidBrush(Color.White);
                    g.FillEllipse(dot, cx - S(1.2f), cy + S(5), S(2.4f), S(2.4f));
                }
                else
                {
                    g.DrawLines(mark,
                    [
                        new PointF(cx - S(5.5f), cy + S(0.5f)),
                        new PointF(cx - S(1.5f), cy + S(4.5f)),
                        new PointF(cx + S(6f), cy - S(4.5f))
                    ]);
                }
                return;
            }

            using (var ring = new Pen(UiStyle.Border, S(2.5f)))
                g.DrawEllipse(ring, cx - r, cy - r, r * 2, r * 2);
            using var arc = new Pen(UiStyle.Accent, S(2.8f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawArc(arc, cx - r, cy - r, r * 2, r * 2, _angle, 110);
        }

        private void DrawProgress(Graphics g, float x, float y, float width)
        {
            float h = S(6);
            using (var track = new SolidBrush(UiStyle.Page))
            using (var trackPath = Rounded(new RectangleF(x, y, width, h), h / 2))
                g.FillPath(track, trackPath);

            if (_failed || _done)
            {
                using var full = new SolidBrush(_failed ? UiStyle.Error : UiStyle.Success);
                using var fullPath = Rounded(new RectangleF(x, y, width, h), h / 2);
                g.FillPath(full, fullPath);
                return;
            }

            // 扫动块：0→1→0 往返 + smoothstep，看起来像持续在推进而不是卡住
            float t = _sweep < 1f ? _sweep : 2f - _sweep;
            t = t * t * (3f - 2f * t);
            float segment = width * 0.32f;
            using var bar = new SolidBrush(UiStyle.Accent);
            using var barPath = Rounded(new RectangleF(x + (width - segment) * t, y, segment, h), h / 2);
            g.FillPath(bar, barPath);
        }

        /// <summary>helper 线程报阶段：切回 UI 线程。</summary>
        internal void Report(ShellUpdatePhase phase)
        {
            if (IsDisposed) return;
            try { BeginInvoke(new Action(() => Apply(phase))); } catch { }
        }

        private void Apply(ShellUpdatePhase phase)
        {
            if (IsDisposed) return;
            _phase = phase;
            if (phase == ShellUpdatePhase.Done) _done = true;
            if (phase == ShellUpdatePhase.Failed) _failed = true;
            Invalidate();
        }

        /// <summary>
        /// helper 结束：成功留一小段完成态再关（新壳窗口可能还在画）；
        /// 失败把原因留在横幅上再关；code=4（旧壳还活着、换壳被跳过）直接关，旧界面还在。
        /// </summary>
        internal void Finish(int code)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(async () =>
                {
                    _finished = true;
                    if (code != 0 && code != 4)
                    {
                        _failed = true;
                        Invalidate();
                    }
                    if (code == 0) await Task.Delay(700);
                    else if (code != 4) await Task.Delay(15000);
                    if (!IsDisposed) Close();
                }));
            }
            catch { }
        }

        /// <summary>
        /// helper 没跑完之前不许关（Alt+F4 / 任务栏关闭）：旧壳已经退出，横幅一关就没人拉起新壳，
        /// 整个界面彻底消失。失败态下点击关闭也走这里，此时 _finished 已置位。
        /// </summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_finished && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_failed) Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tick.Stop();
                _tick.Dispose();
                _titleFont?.Dispose();
                _bodyFont?.Dispose();
                _hintFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private static string PhaseKey(ShellUpdatePhase phase) => phase switch
        {
            ShellUpdatePhase.Copying => "ShellRestartCopy",
            ShellUpdatePhase.Starting => "ShellRestartStart",
            ShellUpdatePhase.Restoring => "ShellRestartRestore",
            ShellUpdatePhase.Done => "ShellRestartDone",
            ShellUpdatePhase.Failed => "ShellRestartFailed",
            _ => "ShellRestartWait"
        };

        private int S(float value) => (int)Math.Round(value * _scale);

        private static GraphicsPath Rounded(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
