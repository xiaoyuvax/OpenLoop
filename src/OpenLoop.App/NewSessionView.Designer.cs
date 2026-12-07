namespace OpenLoop.App
{
    partial class NewSessionView
    {
        private System.ComponentModel.IContainer components = null;

        private TableLayoutPanel _root;
        private TableLayoutPanel _body;
        private AntdUI.Label _lblLogo;
        private AntdUI.Label _lblSub;
        private Panel _grip;
        private Panel _composer;
        private TableLayoutPanel _composerLayout;
        private AntdUI.Input _txtInput;
        private TableLayoutPanel _toolbar;
        private FlowLayoutPanel _toolbarLeft;
        private AntdUI.Select _selProvider;
        private AntdUI.Select _selModel;
        private AntdUI.Switch _freeSwitch;
        private AntdUI.Label _lblFree;
        private AntdUI.Select _selEffort;
        private AntdUI.Button _btnSend;
        private AntdUI.Button _btnImprove;
        private AntdUI.Dropdown _btnAttach;
        private AntdUI.Label _lblAttach;
        private FlowLayoutPanel _toolbarRight;
        private TableLayoutPanel _projectRow;
        private AntdUI.Label _lblProject;
        private AntdUI.Select _selProject;
        private AntdUI.Label _lblPath;
        private ToolTip _tips;
        private CommandPopup _cmdPopup;

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tips?.Dispose();
            if (disposing) _cmdPopup?.Dispose();
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _tips = new ToolTip();

            _root = new TableLayoutPanel();
            _body = new TableLayoutPanel();
            _lblLogo = new AntdUI.Label();
            _lblSub = new AntdUI.Label();
            _grip = new Panel();
            _composer = new Panel();
            _composerLayout = new TableLayoutPanel();
            _txtInput = new AntdUI.Input();
            _toolbar = new TableLayoutPanel();
            _toolbarLeft = new FlowLayoutPanel();
            _selProvider = new AntdUI.Select();
            _selModel = new AntdUI.Select();
            _freeSwitch = new AntdUI.Switch();
            _lblFree = new AntdUI.Label();
            _selEffort = new AntdUI.Select();
            _btnSend = new AntdUI.Button();
            _btnImprove = new AntdUI.Button();
            _btnAttach = new AntdUI.Dropdown();
            _lblAttach = new AntdUI.Label();
            _toolbarRight = new FlowLayoutPanel();
            _projectRow = new TableLayoutPanel();
            _lblProject = new AntdUI.Label();
            _selProject = new AntdUI.Select();
            _lblPath = new AntdUI.Label();

            SuspendLayout();

            _root.Dock = DockStyle.Fill;
            _root.ColumnCount = 3;
            _root.RowCount = 3;
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 960F));
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            _root.BackColor = UiStyle.Page;

            _body.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _body.AutoSize = true;
            _body.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _body.ColumnCount = 1;
            _body.RowCount = 7;
            _body.BackColor = UiStyle.Page;
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _body.RowStyles.Add(new RowStyle(SizeType.Absolute, 22F));
            _body.RowStyles.Add(new RowStyle(SizeType.Absolute, 10F));
            _body.RowStyles.Add(new RowStyle(SizeType.Absolute, 236F));
            _body.RowStyles.Add(new RowStyle(SizeType.Absolute, 14F));
            _body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblLogo.Dock = DockStyle.Top;
            _lblLogo.Height = 92;
            _lblLogo.Text = "OpenLoop";
            _lblLogo.Font = new Font("Segoe UI", 40F, FontStyle.Bold);
            _lblLogo.ForeColor = Color.FromArgb(0xDE, 0xDE, 0xDE);
            _lblLogo.TextAlign = ContentAlignment.MiddleCenter;
            _lblLogo.Margin = new Padding(0, 0, 0, 2);

            _lblSub.Dock = DockStyle.Top;
            _lblSub.Height = 28;
            _lblSub.Text = Localization.T("NewSessionSubtitle");
            _lblSub.Font = new Font("Segoe UI", 10F);
            _lblSub.ForeColor = UiStyle.Muted;
            _lblSub.TextAlign = ContentAlignment.MiddleCenter;
            _lblSub.Margin = new Padding(0);

            _composer.Dock = DockStyle.Fill;
            _composer.BackColor = UiStyle.Page;
            _composer.Padding = new Padding(16, 14, 16, 12);
            _composer.Margin = new Padding(0);

            _grip.Name = "gripComposer";
            _grip.Dock = DockStyle.Fill;
            _grip.Margin = new Padding(0);
            _grip.BackColor = UiStyle.Page;
            _grip.Cursor = Cursors.SizeNS;
            _grip.Paint += OnGripPaint;
            _grip.MouseDown += OnGripMouseDown;
            _grip.MouseMove += OnGripMouseMove;
            _grip.MouseUp += OnGripMouseUp;
            _grip.MouseEnter += OnGripEnter;
            _grip.MouseLeave += OnGripLeave;

            _composerLayout.Dock = DockStyle.Fill;
            _composerLayout.ColumnCount = 1;
            _composerLayout.RowCount = 2;
            _composerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _composerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _composerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50F));
            _composerLayout.Margin = new Padding(0);

            _txtInput.Name = "txtInput";
            _txtInput.Dock = DockStyle.Fill;
            _txtInput.Multiline = true;
            // AntdUI 只在 AutoScroll 打开时画滚动条，且自己按「文本高度超出可视区」决定显不显示
            _txtInput.AutoScroll = true;
            _txtInput.Radius = 10;
            _txtInput.BorderWidth = 1;
            _txtInput.BackColor = UiStyle.Surface;
            _txtInput.Font = new Font("Segoe UI", 10F);
            _txtInput.PlaceholderText = Localization.T("NewSessionHint");
            _txtInput.Margin = new Padding(0, 0, 0, 8);
            _txtInput.VerifyKeyboard += OnComposerKeyboard;

            _toolbar.Dock = DockStyle.Fill;
            _toolbar.ColumnCount = 2;
            _toolbar.RowCount = 1;
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            _toolbar.Margin = new Padding(0);

            _toolbarLeft.Dock = DockStyle.Fill;
            _toolbarLeft.WrapContents = false;
            _toolbarLeft.Margin = new Padding(0);

            _selProvider.Name = "selProvider";
            _selProvider.Width = 140;
            _selProvider.Height = 34;
            _selProvider.Radius = 8;
            _selProvider.ListAutoWidth = true;
            _selProvider.PlaceholderText = Localization.T("Provider");
            _selProvider.Margin = new Padding(0, 0, 8, 0);
            _selProvider.SelectedValueChanged += OnProviderChanged;

            _selModel.Name = "selModel";
            _selModel.Width = 196;
            _selModel.Height = 34;
            _selModel.Radius = 8;
            _selModel.ListAutoWidth = true;
            _selModel.PrefixSvg = UiIcons.Of(UiIcons.Model, UiStyle.Muted);
            _selModel.PlaceholderText = Localization.T("模型");
            _selModel.Margin = new Padding(0, 0, 8, 0);

            _freeSwitch.Name = "freeSwitch";
            _freeSwitch.Width = 40;
            _freeSwitch.Height = 22;
            _freeSwitch.Checked = true;
            _freeSwitch.Margin = new Padding(4, 6, 0, 0);
            _freeSwitch.CheckedChanged += OnFreeToggle;

            _lblFree.Name = "lblFree";
            // AutoSize 关掉：FlowLayoutPanel 给 AutoSize 标签的槽位与 AntdUI 实测宽度会错位
            // （实测「只看免费」与强度下拉之间留出 ~88 DIP 空档），固定宽度 + 省略号更稳
            _lblFree.AutoSize = false;
            _lblFree.Width = 64;
            _lblFree.Height = 18;
            _lblFree.AutoEllipsis = true;
            _lblFree.Text = Localization.T("FreeOnly");
            _lblFree.Font = new Font("Segoe UI", 9F);
            _lblFree.ForeColor = UiStyle.Muted;
            _lblFree.Margin = new Padding(0, 9, 8, 0);

            _selEffort.Name = "selEffort";
            _selEffort.Width = 128;
            _selEffort.Height = 34;
            _selEffort.Radius = 8;
            _selEffort.PrefixSvg = UiIcons.Of(UiIcons.Effort, UiStyle.Muted);
            _selEffort.Margin = new Padding(0);
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("自动")) { Tag = "" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("低")) { Tag = "low" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("中")) { Tag = "medium" });
            _selEffort.Items.Add(new AntdUI.SelectItem(Localization.T("高")) { Tag = "high" });
            _selEffort.SelectedIndex = 0;

            _toolbarLeft.Controls.Add(_selProvider);
            _toolbarLeft.Controls.Add(_selModel);
            _toolbarLeft.Controls.Add(_freeSwitch);
            _toolbarLeft.Controls.Add(_lblFree);
            _toolbarLeft.Controls.Add(_selEffort);
            // 附件按钮/计数靠拢左侧控件组（与 LoopView 一致：附件在左组末尾，右组只留发送类按钮）
            _toolbarLeft.Controls.Add(_btnAttach);
            _toolbarLeft.Controls.Add(_lblAttach);

            //附件：与对话页同一套（下拉第一项加附件，其余每项是待移除的附件），与发送按钮同一组、贴在它左侧
            _btnAttach.Name = "btnAttach";
            _btnAttach.Width = 30;
            _btnAttach.Height = 34;
            _btnAttach.Ghost = true;
            _btnAttach.Radius = 8;
            _btnAttach.IconSvg = UiIcons.Of(UiIcons.Attach, UiStyle.Muted);
            _btnAttach.Margin = new Padding(4, 4, 4, 0);
            _btnAttach.MaxCount = 20;
            _btnAttach.SelectedValueChanged += OnAttachMenu;

            _lblAttach.Name = "lblAttach";
            _lblAttach.AutoSize = false;
            _lblAttach.Width = 48;
            _lblAttach.Height = 34;
            _lblAttach.Text = "";
            _lblAttach.Font = new Font("Segoe UI", 8.5F);
            _lblAttach.ForeColor = UiStyle.Muted;
            _lblAttach.TextAlign = ContentAlignment.MiddleLeft;
            _lblAttach.AutoEllipsis = true;
            _lblAttach.Visible = false;
            _lblAttach.Margin = new Padding(0, 4, 4, 0);

            //「改进此页」：对新建会话页起改进 Loop 会话（宿主是 MainForm 时才可用）。
            // 放在项目行右下角：Dock=Right 贴 _projectRow 右侧，Margin 上下 5 使按钮与「工作区」行垂直居中，
            // 右缘 16 与上方工具栏（_composer 右内边距 16）的「开始」按钮右对齐
            _btnImprove.Name = "btnImprove";
            _btnImprove.Width = 30;
            _btnImprove.Height = 36;
            _btnImprove.Ghost = true;
            _btnImprove.Radius = 8;
            _btnImprove.IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Muted);
            _btnImprove.Dock = DockStyle.Right;
            _btnImprove.Margin = new Padding(16, 5, 16, 5);
            _btnImprove.Click += OnImprovePage;
            _tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"));

            _btnSend.Name = "btnSend";
            _btnSend.Type = AntdUI.TTypeMini.Primary;
            _btnSend.Radius = 8;
            _btnSend.Width = 96;
            _btnSend.Height = 36;
            _btnSend.Text = Localization.T("Start");
            _btnSend.IconSvg = UiIcons.Of(UiIcons.Send, Color.White);
            _btnSend.Margin = new Padding(8, 4, 0, 4);
            _btnSend.Click += OnSend;

            // 右组：从右到左 = 开始（附件与改进已移到别处）
            _toolbarRight.FlowDirection = FlowDirection.RightToLeft;
            _toolbarRight.WrapContents = false;
            _toolbarRight.AutoSize = true;
            _toolbarRight.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _toolbarRight.Anchor = AnchorStyles.Right;
            _toolbarRight.Margin = new Padding(0);
            _toolbarRight.Controls.Add(_btnSend);

            _toolbar.Controls.Add(_toolbarLeft, 0, 0);
            _toolbar.Controls.Add(_toolbarRight, 1, 0);

            _composerLayout.Controls.Add(_txtInput, 0, 0);
            _composerLayout.Controls.Add(_toolbar, 0, 1);
            _composer.Controls.Add(_composerLayout);

            _projectRow.Dock = DockStyle.Top;
            _projectRow.Height = 46;
            _projectRow.ColumnCount = 3;
            _projectRow.RowCount = 1;
            _projectRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _projectRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380F));
            _projectRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _projectRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            // 与上方控件左对齐：项目行整体留出与 _composer.Padding.Left 相同的左边距（body 无内边距）
            _projectRow.Margin = new Padding(16, 0, 0, 0);

            _lblProject.AutoSize = true;
            _lblProject.Text = Localization.T("Workspace");
            _lblProject.Font = new Font("Segoe UI", 9F);
            _lblProject.ForeColor = UiStyle.Muted;
            // 左 margin 0：与上方工具栏控件（_composer 左内边距 16）左对齐
            _lblProject.Margin = new Padding(0, 9, 10, 0);

            _selProject.Name = "selProject";
            _selProject.Dock = DockStyle.Fill;
            _selProject.Height = 38;
            _selProject.Radius = 8;
            _selProject.ListAutoWidth = true;
            _selProject.PrefixSvg = UiIcons.Of(UiIcons.Folder, UiStyle.Muted);
            _selProject.PlaceholderText = Localization.T("PickProject");
            _selProject.Margin = new Padding(0, 3, 12, 3);
            _selProject.SelectedValueChanged += OnProjectChanged;

            _lblPath.Dock = DockStyle.Fill;
            _lblPath.Text = "";
            _lblPath.Font = new Font("Segoe UI", 8.5F);
            _lblPath.ForeColor = UiStyle.Muted;
            _lblPath.TextAlign = ContentAlignment.MiddleLeft;
            _lblPath.AutoEllipsis = true;
            _lblPath.Margin = new Padding(0);

            _projectRow.Controls.Add(_lblProject, 0, 0);
            _projectRow.Controls.Add(_selProject, 1, 0);
            _projectRow.Controls.Add(_lblPath, 2, 0);
            // 改进此页放项目行右下角：跨三列 + Dock=Right，Margin 右 16 与「开始」按钮右缘对齐
            _projectRow.Controls.Add(_btnImprove, 0, 0);
            _projectRow.SetColumnSpan(_btnImprove, 3);

            // “/” 命令与 “@” 会话联想：浮在输入区上方，不占布局（与 SessionView / LoopView 同一套浮层）
            _cmdPopup = new CommandPopup { Name = "cmdPopup", Dock = DockStyle.None, Font = new Font("Microsoft YaHei UI", 9.5F) };
            _cmdPopup.Accepted += OnCommandAccepted;
            // 挂 _composer（Panel）而非 _composerLayout（TableLayoutPanel 会按 cell 重排浮层）；
            // 浮层向上溢出 _composer 绘制（WinForms 子控件默认不裁剪，与 SessionView 浮层语义一致）
            _composer.Controls.Add(_cmdPopup);
            _cmdPopup.BringToFront();

            _body.Controls.Add(_lblLogo, 0, 0);
            _body.Controls.Add(_lblSub, 0, 1);
            _body.Controls.Add(new Panel { Margin = new Padding(0) }, 0, 2);
            _body.Controls.Add(_grip, 0, 3);
            _body.Controls.Add(_composer, 0, 4);
            _body.Controls.Add(new Panel { Margin = new Padding(0) }, 0, 5);
            _body.Controls.Add(_projectRow, 0, 6);

            _root.Controls.Add(_body, 1, 1);

            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            Controls.Add(_root);
            ResumeLayout(false);
        }
    }
}
