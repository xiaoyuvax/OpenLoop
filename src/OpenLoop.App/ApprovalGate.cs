using System.Drawing;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;

namespace OpenLoop.App
{
    /// <summary>
    /// 工具调用的审批分级入口：
    /// 工作区内、安全的操作根本不经过这里；这里只处理「工作区外访问」和「风险操作」两类。
    /// 自动审批打开、或该类此前选过「后续都许可」时，直接放行不再弹框。
    /// </summary>
    internal static class ApprovalGate
    {
        /// <summary>「后续都许可」只记在本进程内：写进 settings.json 会放开所有会话与工作区
        /// （F-0cc9bb23），用户不知情时等于关闭审批；重启壳后恢复默认，重新询问。</summary>
        private static readonly HashSet<ApprovalKind> Remembered_ = new();

        /// <summary>可跨线程调用：内部会转到 owner 的 UI 线程弹框。</summary>
        public static ApprovalDecision Ask(Control owner, Func<AppSettings> settings, ApprovalRequest request,
            string workspace = null)
        {
            var current = settings();
            if (current.AutoApprove || WorkspaceAllowed(workspace, request.Kind)
                || Remembered(current, request.Kind)) return ApprovalDecision.AllowOnce;

            if (owner == null || owner.IsDisposed || !owner.IsHandleCreated) return ApprovalDecision.Deny;
            if (owner.InvokeRequired) return (ApprovalDecision)owner.Invoke(new Func<ApprovalDecision>(() => Ask(owner, settings, request, workspace)));
            return Prompt(owner, settings, request);
        }

        private static bool Remembered(AppSettings settings, ApprovalKind kind) => Remembered_.Contains(kind);

        /// <summary>工作区级的审批豁免（侧栏详情页的两个开关）。</summary>
        private static bool WorkspaceAllowed(string workspace, ApprovalKind kind)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            var (outside, sensitive) = WorkspacePermissions.Get(workspace);
            return kind == ApprovalKind.OutsideWorkspace ? outside : sensitive;
        }

        private static ApprovalDecision Prompt(Control owner, Func<AppSettings> settings, ApprovalRequest request)
        {
            var form = owner as Form ?? owner.FindForm();
            // Loop 标签页关掉后视图不再挂在窗体上：审批框还得弹，退回当前主窗口
            if (form == null) form = Application.OpenForms.Cast<Form>().FirstOrDefault();
            if (form == null) return ApprovalDecision.Deny;

            string title = TitleFor(request);
            string text = TextFor(request);

            //AntdUI 的弹框会把内容再按 Dpi 放大一遍（LayeredFormModal → Helper.DpiAuto，连 Bounds/Margin/
            //MaximumSize 一起乘），所以内容尺寸必须给 DIP：以前按物理像素预乘了一次，250% 下被放大两次，
            //实测弹框内容 1098x1166 DIP（高过整块屏），文字下面还压着一片空。
            var (panel, remember) = BuildPanel(text, form.Font, DialogWidthDip,
                form.DeviceDpi / 96f, layout: 1f);
            var config = AntdUI.Modal.config(form, title, (object)panel);
            config.OkText = Localization.T("允许");
            config.CancelText = Localization.T("拒绝");
            // 模态框期间 UI 线程本来就停着：计一条，卡死排查时才能把它与真卡死区分开
            bool ok = UiTiming.Measure("审批弹框", () => AntdUI.Modal.open(config) == DialogResult.OK);
            if (!ok) return ApprovalDecision.Deny;

            return remember.Checked ? AllowAlways(settings, request) : ApprovalDecision.AllowOnce;
        }

        /// <summary>
        /// 探索护栏的是/否确认：与审批框同一套 Antd 模态框，标题与通知都带会话来源
        /// （2026-12-01 用户反馈：多会话并发时不知道这个「原地打转？」框是谁在问，闪过去也没留痕）。
        /// </summary>
        public static bool Confirm(Control owner, string source, string text, Func<bool> open = null)
        {
            if (owner == null || owner.IsDisposed || !owner.IsHandleCreated) return false;
            if (owner.InvokeRequired)
                return (bool)owner.Invoke(new Func<bool>(() => Confirm(owner, source, text, open)));

            var form = owner as Form ?? owner.FindForm();
            // 视图已从窗体上摘下（标签页关了但轮次还在跑）时也要能问：退回当前主窗口，与审批框同一口径
            if (form == null) form = Application.OpenForms.Cast<Form>().FirstOrDefault();
            if (form == null) return false;

            string title = Localization.T("继续执行？");
            // 记进通知记录（附「打开会话」入口），闪过去之后还能查到是哪个会话在问
            AppNotify.Show(form, title, text, false, open, AntdUI.TType.Warn, source);

            var (panel, _) = BuildPanel(text, form.Font, DialogWidthDip, form.DeviceDpi / 96f, layout: 1f,
                withRemember: false);
            var config = AntdUI.Modal.config(form,
                string.IsNullOrEmpty(source) ? title : source + " · " + title, (object)panel);
            config.OkText = Localization.T("继续");
            config.CancelText = Localization.T("停止");
            return UiTiming.Measure("探索护栏确认", () => AntdUI.Modal.open(config) == DialogResult.OK);
        }

        /// <summary>
        /// 安全审查高风险确认（是/否）：与探索护栏确认同一套弹框，按钮按「立即处理 / 暂不处理」写死
        /// （它问的不是「继续执行」）。
        /// </summary>
        public static bool ConfirmSecurity(Control owner, string source, string text, Func<bool> open = null)
        {
            if (owner == null || owner.IsDisposed || !owner.IsHandleCreated) return false;
            if (owner.InvokeRequired)
                return (bool)owner.Invoke(new Func<bool>(() => ConfirmSecurity(owner, source, text, open)));

            var form = owner as Form ?? owner.FindForm();
            if (form == null) form = Application.OpenForms.Cast<Form>().FirstOrDefault();
            if (form == null) return false;

            string title = Localization.T("SecurityReviewAskTitle");
            AppNotify.Show(form, Localization.T("SecurityReviewNotice"), text, false, open,
                AntdUI.TType.Warn, source);

            var (panel, _) = BuildPanel(text, form.Font, DialogWidthDip, form.DeviceDpi / 96f, layout: 1f,
                withRemember: false);
            var config = AntdUI.Modal.config(form,
                string.IsNullOrEmpty(source) ? title : source + " · " + title, (object)panel);
            config.OkText = Localization.T("SecurityReviewHandle");
            config.CancelText = Localization.T("SecurityReviewLater");
            return UiTiming.Measure("安全审查确认", () => AntdUI.Modal.open(config) == DialogResult.OK);
        }

        /// <summary>非模态审批：不阻塞 UI 线程（也就不阻塞 Worker 的快照轮询），结果走回调。
        /// 一直没人点就挂着；Worker 侧 60 秒超时按拒绝处理，对话框随后自动关掉。</summary>
        public static void AskNonBlocking(Control owner, Func<AppSettings> settings, ApprovalRequest request,
            Action<ApprovalDecision> done, string workspace = null)
        {
            var current = settings();
            if (current.AutoApprove || WorkspaceAllowed(workspace, request.Kind) || Remembered(current, request.Kind))
            {
                done(ApprovalDecision.AllowOnce);
                return;
            }
            if (owner == null || owner.IsDisposed || !owner.IsHandleCreated)
            {
                done(ApprovalDecision.Deny);
                return;
            }
            if (owner.InvokeRequired)
            {
                owner.BeginInvoke(new Action(() => AskNonBlocking(owner, settings, request, done, workspace)));
                return;
            }

            var app = owner as Form ?? owner.FindForm();
            float scale = (app?.DeviceDpi ?? owner.DeviceDpi) / 96f;
            // 自绘 Form 不经过 AntdUI 的 DpiAuto：内容尺寸要物理像素（layout = scale）。
            var (panel, remember) = BuildPanel(TextFor(request), app?.Font ?? owner.Font, DialogWidthDip, scale, scale);
            panel.Dock = DockStyle.Fill;

            var allow = new Button
            {
                Text = Localization.T("允许"),
                DialogResult = DialogResult.OK,
                Size = new Size((int)(92 * scale), (int)(32 * scale)),
                Margin = new Padding((int)(8 * scale), 0, 0, 0)
            };
            var deny = new Button
            {
                Text = Localization.T("拒绝"),
                DialogResult = DialogResult.Cancel,
                Size = new Size((int)(92 * scale), (int)(32 * scale))
            };
            var bottom = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Bottom,
                Height = (int)(52 * scale),
                Padding = new Padding(0, (int)(10 * scale), (int)(14 * scale), 0)
            };
            bottom.Controls.Add(allow);   // RightToLeft：先加的排最右
            bottom.Controls.Add(deny);

            var dialog = new Form
            {
                Text = TitleFor(request),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = app == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = app == null,
                TopMost = true,
                AutoScaleMode = AutoScaleMode.None,
                BackColor = UiStyle.Surface,
                ClientSize = new Size(panel.Width + (int)(28 * scale),
                    panel.Height + bottom.Height + (int)(20 * scale))
            };
            dialog.Controls.Add(panel);
            dialog.Controls.Add(bottom);
            dialog.AcceptButton = allow;
            dialog.CancelButton = deny;

            bool answered = false;
            void Finish(ApprovalDecision decision)
            {
                if (answered) return;
                answered = true;
                done(decision);
                if (!dialog.IsDisposed) dialog.Close();
            }
            allow.Click += (_, _) => Finish(remember.Checked ? AllowAlways(settings, request) : ApprovalDecision.AllowOnce);
            deny.Click += (_, _) => Finish(ApprovalDecision.Deny);
            // 关窗（X）等同拒绝
            dialog.FormClosed += (_, _) => { if (!answered) { answered = true; done(ApprovalDecision.Deny); } };

            // Worker 侧 60 秒超时会按拒绝收尾：这里同步关掉，别留一个点了也没用的框
            var timer = new System.Windows.Forms.Timer { Interval = 60_000 };
            timer.Tick += (_, _) => { timer.Stop(); Finish(ApprovalDecision.Deny); };
            dialog.FormClosed += (_, _) => timer.Dispose();

            dialog.Show(app);
            timer.Start();
        }

        private static string TitleFor(ApprovalRequest request)
            => request.Kind == ApprovalKind.OutsideWorkspace ? Localization.T("工作区外访问") : Localization.T("ApproveTitle");

        private static string TextFor(ApprovalRequest request)
            => request.Kind == ApprovalKind.OutsideWorkspace
                ? string.Format(Localization.T("ApproveOutsideWorkspace"), request.Text, request.Tool)
                : string.Format(Localization.T("ApproveCommand"), request.Reason, request.Detail);

        private static ApprovalDecision AllowAlways(Func<AppSettings> settings, ApprovalRequest request)
        {
            // 只记在内存：本进程内同类操作不再弹框；重启壳后恢复默认（重新询问）
            Remembered_.Add(request.Kind);
            return ApprovalDecision.AllowAlways;
        }

        /// <summary>审批框内容宽度（DIP）。420 在 250% 下约占半屏，配自动换行正好。</summary>
        private const int DialogWidthDip = 420;

        /// <summary>
        /// 组装审批框内容：文字说明 + 「后续同类操作都许可」勾选 + 一行灰色范围提示。
        /// <para>布局一律按 DIP 算，再按 <paramref name="layout"/> 换算给容器：AntdUI 的弹框会把子控件
        /// 的 Bounds/Margin/MaximumSize 再乘一遍 Dpi（传 1），自绘 Form 不乘（传 scale = 物理像素/DIP）。
        /// 文字高度用 AutoSize Label 量（WinForms 自己的排版），量完按 <paramref name="scale"/> 换回 DIP。</para>
        /// </summary>
        private static (Panel Panel, CheckBox Remember) BuildPanel(string text, Font font,
            int widthDip, float scale, float layout, bool withRemember = true)
        {
            const int gapDip = 6;
            const int checkGapDip = 2;
            font ??= Control.DefaultFont;

            var label = new System.Windows.Forms.Label
            {
                AutoSize = true,
                MaximumSize = new Size((int)Math.Round(widthDip * scale), 0),
                Text = text,
                Font = font,
                ForeColor = UiStyle.Text
            };
            int textDip = ToDip(label.PreferredSize.Height, scale);
            label.AutoSize = false;

            var panel = new Panel { Margin = new Padding(0), Padding = new Padding(0) };
            label.Bounds = new Rectangle(0, 0, Px(widthDip), Px(textDip));
            panel.Controls.Add(label);

            if (!withRemember)
            {
                panel.Size = new Size(Px(widthDip), Px(textDip));
                return (panel, null);
            }

            //CheckBox 不换行，长文案会被弹框裁掉，所以勾选项只留短句，范围说明另起一行可换行的标签
            var remember = new System.Windows.Forms.CheckBox
            {
                AutoSize = true,
                Text = Localization.T("后续同类操作都许可"),
                Font = font,
                ForeColor = UiStyle.Text
            };
            Size checkPhysical = remember.PreferredSize;
            remember.AutoSize = false;
            int checkWidthDip = Math.Min(ToDip(checkPhysical.Width, scale), widthDip);
            int checkHeightDip = ToDip(checkPhysical.Height, scale);

            var hint = new System.Windows.Forms.Label
            {
                AutoSize = true,
                MaximumSize = new Size((int)Math.Round(widthDip * scale), 0),
                Text = Localization.T("（本次会话内同类操作不再询问）"),
                Font = font,
                ForeColor = UiStyle.Muted
            };
            int hintDip = ToDip(hint.PreferredSize.Height, scale);
            hint.AutoSize = false;

            int heightDip = textDip + gapDip + checkHeightDip + checkGapDip + hintDip;
            int Px(int dip) => (int)Math.Round(dip * layout);

            label.Bounds = new Rectangle(0, 0, Px(widthDip), Px(textDip));
            remember.Bounds = new Rectangle(0, Px(textDip + gapDip), Px(checkWidthDip), Px(checkHeightDip));
            hint.Bounds = new Rectangle(0, Px(textDip + gapDip + checkHeightDip + checkGapDip), Px(widthDip), Px(hintDip));

            panel.Controls.Add(remember);
            panel.Controls.Add(hint);
            panel.Size = new Size(Px(widthDip), Px(heightDip));
            return (panel, remember);
        }

        private static int ToDip(int physical, float scale)
            => Math.Max(1, (int)Math.Ceiling(physical / scale) + 1);
    }
}
