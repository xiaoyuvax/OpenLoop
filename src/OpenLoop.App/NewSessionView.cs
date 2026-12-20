using System.ComponentModel;
using System.Drawing;
using OpenLoop.Service.Media;

namespace OpenLoop.App
{
    internal sealed record NewSessionRequest(string Workspace, string Text, string Model, string Effort,
        IReadOnlyList<string> Attachments = null);

    /// <summary>
    /// “新建会话”标签页：LOGO + 初始对话框（模型 / 强度 / 项目路径）。
    /// 项目既可从现有工作区里选，也可新建（选一个新路径）。
    /// </summary>
    public partial class NewSessionView : UserControl
    {
        private const string NewProjectTag = "\u0000new";

        /// <summary>输入区最多在初始高度上再拉高多少（DIP）：够写长任务，又不至于把整页顶出屏幕。</summary>
        private const int ComposerGrowDips = 180;

        private readonly List<string> _projects = new();
        private Func<AppSettings> _settings;
        private ModelPicker _picker;
        private string _project = "";
        private string _model = "";
        private string _effort = "";
        private bool _filling;
        private int _composerBase;
        private bool _gripDrag;
        private int _gripStartY;
        private int _gripStartHeight;
        private bool _gripHot;
        private readonly List<string> _attachments = [];
        private readonly List<(string Command, string Description)> _cmdMatches = [];
        /// <summary>启用中的技能命令表（与 Worker 会话页同一口径）。</summary>
        private IReadOnlyList<(string Command, string Description)> _skillCommands = [];
        private DateTime _skillsAt;
        private string _skillsWorkspace;
        /// <summary>浮层列的是命令参数、而这一段已经写成一项：回车执行，不再只补全。</summary>
        private bool ArgExact()
            => CommandArgs.Detect(_txtInput.Text ?? "", out var fragment)
                && CommandArgs.IsExact(fragment, _project);

        /// <summary>浮层当前列的是 @ 会话（否则是 / 命令）：选中后替换 @token 而不是整段输入。</summary>
        private bool _mentionMode;
        /// <summary>浮层当前列的是某条命令的参数：选中后只替换那个词。</summary>
        private CommandArgs.Fragment _argFragment;

        /// <summary>同工作区已有会话（宿主注入）：@ 引用候选的数据源。</summary>
        internal Func<IReadOnlyList<Session>> Sessions { get; set; }

        /// <summary>同工作区的 Loop 会话（宿主注入）：@ 列表与 Worker 会话一起给。</summary>
        internal Func<IReadOnlyList<LoopView>> MentionPeers { get; set; }

        public NewSessionView()
        {
            InitializeComponent();
            Load += OnViewLoad;
            Resize += OnViewResize;
            _tips.SetToolTip(_btnAttach, Localization.T("添加附件（也可拖放或粘贴文件/图片）"));
            _tips.SetToolTip(_grip, Localization.T("鼠标拖拽可扩大文本窗口"));
            AttachmentsUi.EnableDrop(_composer, AddDroppedFiles);
            _txtInput.TextChanged += (_, _) => UpdateCommandPopup();
            UpdateAttachments();
        }

        internal event Action<NewSessionRequest> Submit;

        /// <summary>「改进此页」：进入控件拾取模式（再点一次本按钮 = 改进整个新建会话页）。</summary>
        private void OnImprovePage(object sender, EventArgs e)
        {
            if (FindForm() is not MainForm main) return;
            main.BeginImprovePick(sender as Control ?? _btnImprove, new ImproveTarget("新建会话页", "新建会话", "NewSessionView",
                $"{nameof(NewSessionView)} → LOGO / 模型工具栏 / 输入区 / 项目行"));
        }

        internal void Initialize(Func<AppSettings> settings, IEnumerable<string> projects, string defaultWorkspace)
        {
            _settings = settings;
            AppSettings current = settings?.Invoke();
            _picker = new ModelPicker(_selProvider, _selModel, _freeSwitch, _selEffort, settings);
            _projects.Clear();
            _projects.AddRange(Paths.Dedup(projects).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(defaultWorkspace) &&
                !_projects.Any(p => Paths.Same(p, defaultWorkspace)))
                _projects.Insert(0, defaultWorkspace);

            // 新会话的默认模型：最近用过的第一条，其次设置里上次选的
            _model = ModelCatalog.DefaultModel(current);
            _effort = current?.ReasoningEffort ?? "";
            // 没有指定工作区（侧栏 + 号）时默认落在「新建项目」上
            _project = string.IsNullOrWhiteSpace(defaultWorkspace)
                ? ""
                : _projects.FirstOrDefault(p => Paths.Same(p, defaultWorkspace)) ?? defaultWorkspace;

            _picker.OnlyFree = current?.OnlyFreeModels ?? true;

            FillProviders();
            // 默认模型（最近用过的第一条 / 设置里上次选的）可能属于某个提供商：提供商下拉同步反查选中，
            // 再按该提供商重填列表，否则停在「全部提供商」，要用户自己再对一次（与 SessionView / LoopView 同一口径）
            _model = _picker.SelectOrFill(_model);
            SelectEffort(_effort);
            FillProjects();
            SelectTips.Bind(_tips, _selProvider, _selModel, _selProject);
            // 强度下拉是「图标 + 一个字」的窄控件：提示写「思维强度：高」+ 一句解释
            SelectTips.Bind(_tips, Localization.T("思维强度"), Localization.T("EffortHint"), _selEffort);
        }

        /// <summary>附件数量上限按当前模型的类别取（与对话页同一口径）。</summary>
        private int AttachLimit => MediaModels.AttachmentLimit(_picker?.SelectedModel is { Length: > 0 } picked ? picked : _model);

        private void OnAttachClick(object sender, EventArgs e)
        {
            int limit = AttachLimit;
            var picked = AttachmentsUi.Pick(FindForm(), _attachments, limit, out bool overflow);
            if (picked == null) return;
            _attachments.Clear();
            _attachments.AddRange(picked);
            if (overflow) Notify(Localization.T("附件太多") + "：" + string.Format(Localization.T("TooManyAttachmentsBody"), limit), AntdUI.TState.Warn);
            UpdateAttachments(announce: true);
        }

        /// <summary>拖放到输入区的文件追加成附件（和附件按钮同一套上限与去重）。</summary>
        private void AddDroppedFiles(string[] paths)
        {
            int limit = AttachLimit;
            if (AttachmentsUi.Add(_attachments, paths, limit))
                Notify(Localization.T("附件太多") + "：" + string.Format(Localization.T("TooManyAttachmentsBody"), limit), AntdUI.TState.Warn);
            UpdateAttachments(announce: true);
        }

        private void OnAttachMenu(object sender, AntdUI.ObjectNEventArgs e)
        {
            string key = _btnAttach.SelectedValue as string;
            _btnAttach.SelectedValue = null;
            _btnAttach.Invalidate(); // AntdUI 复位 SelectedValue 不重绘，无文本的图标按钮会停在空白态
            if (string.IsNullOrEmpty(key)) return;
            if (key == AttachmentsUi.AddAttachmentTag) { OnAttachClick(sender, EventArgs.Empty); return; }
            AttachmentsUi.AskRemove(FindForm(), _attachments, key);
            UpdateAttachments();
        }

        private void UpdateAttachments(bool announce = false)
        {
            int limit = AttachLimit;
            AttachmentsUi.FillMenu(_btnAttach, _attachments);
            _lblAttach.Text = AttachmentsUi.Label(_attachments, limit);
            _lblAttach.Visible = _attachments.Count > 0;
            if (_attachments.Count > 0) _tips.SetToolTip(_lblAttach, string.Join("\n", _attachments));
            if (announce && _attachments.Count > 0)
                Notify(Localization.T("已添加附件") + " " + AttachmentsUi.Label(_attachments, limit), AntdUI.TState.Success);
        }
        private void FillProviders()
        {
            _picker.FillProviders();
            PluginRefill.WhenReady(this, FillProviders);
        }

        private void OnProviderChanged(object sender, AntdUI.ObjectNEventArgs e)
        {
            if (_filling || _picker.Filling) return;
            FillModels();
        }

        private void FillModels() => _model = _picker.FillModels(_model);

        private void OnFreeToggle(object sender, AntdUI.BoolEventArgs e)
        {
            if (_settings == null || _picker.Filling) return;
            var result = SettingsWrites.Apply(SettingsScope.Global, _settings,
                s => s.OnlyFreeModels = _picker.OnlyFree);
            if (!result.Ok) AppLog.Warn("保存设置失败：" + result.Error);
            FillModels();
        }

        internal void SetProjects(IEnumerable<string> projects)
        {
            _projects.Clear();
            _projects.AddRange(Paths.Dedup(projects).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(_project) && !_projects.Any(p => Paths.Same(p, _project)))
                _project = _projects.FirstOrDefault() ?? "";
            FillProjects();
        }

        /// <summary>切到指定工作区；空字符串 = 落在「新建项目」上（侧栏 + 号）。</summary>
        internal void SelectProject(string workspace)
        {
            if (!string.IsNullOrWhiteSpace(workspace) && !_projects.Any(p => Paths.Same(p, workspace)))
                _projects.Add(workspace);
            _project = string.IsNullOrWhiteSpace(workspace)
                ? ""
                : _projects.FirstOrDefault(p => Paths.Same(p, workspace)) ?? "";
            FillProjects();
        }

        private void FillProjects()
        {
            _filling = true;
            try
            {
                _selProject.Items.Clear();
                _selProject.Items.Add(new AntdUI.SelectItem(Localization.T("NewProject")) { Tag = NewProjectTag });
                foreach (var path in _projects)
                {
                    string name = ProjectName(path);
                    _selProject.Items.Add(new AntdUI.SelectItem(name)
                    {
                        Tag = path
                    });
                }

                _selProject.SelectedValue =
                    _projects.FirstOrDefault(p => Paths.Same(p, _project)) ?? NewProjectTag;
                _lblPath.Text = _project;
            }
            finally
            {
                _filling = false;
            }
        }

        private void SelectEffort(string effort)
        {
            _effort = effort ?? "";
            _picker.SelectEffort(_effort);
        }

        private void OnProjectChanged(object sender, EventArgs e)
        {
            if (_filling) return;

            string value = _selProject.SelectedValue as string ?? "";
            if (!string.Equals(value, NewProjectTag, StringComparison.Ordinal))
            {
                _project = value;
                _lblPath.Text = _project;
                return;
            }

            using var dialog = new FolderBrowserDialog
            {
                Description = Localization.T("选择作为新项目的工作区文件夹"),
                SelectedPath = Directory.Exists(_project) ? _project : ""
            };
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
            {
                FillProjects();
                return;
            }

            string chosen = dialog.SelectedPath;
            //同一目录的不同写法算同一个项目：直接落到已有项目上，不新增重复条目
            string existing = _projects.FirstOrDefault(p => Paths.Same(p, chosen));
            if (existing != null)
            {
                _project = existing;
            }
            else
            {
                _projects.Add(chosen);
                _project = chosen;
            }
            FillProjects();
            _lblPath.Text = _project;
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool OnlyFreeModels
        {
            get => _picker.OnlyFree;
            set
            {
                _picker.OnlyFree = value;
                if (_settings != null)
                {
                    var result = SettingsWrites.Apply(SettingsScope.Global, _settings,
                        s => s.OnlyFreeModels = value);
                    if (!result.Ok) AppLog.Warn("保存设置失败：" + result.Error);
                }
                FillModels();
            }
        }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal int ModelOptionCount => _selModel.Items.Count;

        internal bool SelectProvider(string name)
        {
            for (int i = 0; i < _selProvider.Items.Count; i++)
            {
                if (_selProvider.Items[i] is AntdUI.SelectItem item
                    && item.Tag is ProviderConfig provider
                    && string.Equals(provider.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    _selProvider.SelectedIndex = i;
                    return true;
                }
            }
            return false;
        }

        internal string Draft
        {
            get => _txtInput.Text;
            set => _txtInput.Text = value;
        }

        internal void SubmitDraft() => OnSend(null, EventArgs.Empty);

        private const int ComposerRow = 4;

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private int ComposerHeight
        {
            get => (int)Math.Round(_body.RowStyles[ComposerRow].Height);
            set
            {
                // RowStyle.Height 变化不会自动触发布局：改完显式重排，否则拖动时界面不跟手
                _body.RowStyles[ComposerRow].Height = value;
                _body.PerformLayout();
                _root.PerformLayout();
            }
        }

        private int _bodyBase;

        private void OnViewLoad(object sender, EventArgs e)
        {
            if (_composerBase > 0) return;
            _composerBase = ComposerHeight;
            _bodyBase = (int)Math.Round(_root.ColumnStyles[1].Width);
            FitBodyWidth();
        }

        /// <summary>小屏 / 窄窗口把主体列收窄到可视宽度，避免定宽列把项目行和工具条挤出屏幕。</summary>
        private void FitBodyWidth()
        {
            if (_bodyBase <= 0) return;
            float fit = Width - Dip(24);
            if (fit <= 0) return;
            float want = Math.Min(_bodyBase, fit);
            if (Math.Abs(_root.ColumnStyles[1].Width - want) < 0.5f) return;
            _root.ColumnStyles[1].Width = want;
            _root.PerformLayout();
        }

        /// <summary>窗口变矮时把拉高的输入区收回到可视范围内（_body 会随行高长高，别把项目行顶出屏幕）。</summary>
        private void OnViewResize(object sender, EventArgs e)
        {
            FitBodyWidth();
            if (_composerBase <= 0) return;
            SetComposerHeight(ComposerHeight);
            if (_cmdPopup.IsOpen) _cmdPopup.PlaceAbove(_txtInput);
        }

        /// <summary>拖动分隔条：只改输入区高度，上限 = 初始高度 + ComposerGrowDips，且不把整页顶出可视区。</summary>
        private void OnGripMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_composerBase <= 0) _composerBase = ComposerHeight;
            _gripDrag = true;
            _gripStartY = Cursor.Position.Y;
            _gripStartHeight = ComposerHeight;
            // 分隔条自身会随拖动移动：抓取鼠标 + 屏幕坐标，避免光标离开控件后丢失事件、按控件坐标算出漂移
            _grip.Capture = true;
        }

        private void OnGripMouseMove(object sender, MouseEventArgs e)
        {
            if (!_gripDrag) return;
            // _body 在 50%/AutoSize/50% 里垂直居中：长高时上下各分一半、分隔条只移一半，所以高度按光标位移两倍算才跟手
            SetComposerHeight(_gripStartHeight + 2 * (_gripStartY - Cursor.Position.Y));
        }

        private void OnGripMouseUp(object sender, MouseEventArgs e)
        {
            if (!_gripDrag) return;
            _gripDrag = false;
            _grip.Capture = false;
            _grip.Invalidate();
        }

        private void SetComposerHeight(int height)
        {
            int min = _composerBase > 0 ? _composerBase : ComposerHeight;
            // 上限两重：初始高度 + ComposerGrowDips；以及不把整页顶出可视区（_body 会跟着长高）
            int other = Math.Max(0, _body.Height - ComposerHeight);
            int room = Height - other - Dip(16);
            int max = Math.Max(min, Math.Min(min + Dip(ComposerGrowDips), room));
            int clamped = Math.Max(min, Math.Min(max, height));
            if (clamped == ComposerHeight) return;
            ComposerHeight = clamped;
            // 输入区被拖动时联想浮层要跟着走（浮层挂在整页上，不会自己随布局移动）
            if (_cmdPopup.IsOpen) _cmdPopup.PlaceAbove(_txtInput);
        }

        /// <summary>分隔条画一条居中短横线：悬停/拖动时高亮，提示这里可以上下拉。</summary>
        private void OnGripPaint(object sender, PaintEventArgs e)
        {
            bool hot = _gripDrag || _gripHot;
            int width = Dip(hot ? 56 : 40);
            int height = Math.Max(2, Dip(3));
            int x = (_grip.Width - width) / 2;
            int y = (_grip.Height - height) / 2;
            if (width <= 0 || _grip.Height < height + 2) return;
            using var brush = new SolidBrush(hot ? UiStyle.Muted : UiStyle.Border);
            e.Graphics.FillRectangle(brush, x, y, width, height);
        }

        private void OnGripEnter(object sender, EventArgs e)
        {
            _gripHot = true;
            _grip.Invalidate();
        }

        private void OnGripLeave(object sender, EventArgs e)
        {
            if (_gripDrag) return;
            _gripHot = false;
            _grip.Invalidate();
        }

        private void OnSend(object sender, EventArgs e)
        {
            // 联想浮层开着时点发送等同回车：先选中，不把「@…」「/…」当正文发出去（已敲全的命令/参数直接发）
            if (_cmdPopup.IsOpen && !_cmdPopup.IsExact(_txtInput.Text) && !ArgExact()) { _cmdPopup.Accept(); return; }
            string text = _txtInput.Text?.Trim() ?? "";
            // 只挂附件、不写字也是合法消息（与对话页同一口径）
            if (text.Length == 0 && _attachments.Count == 0)
            {
                Notify(Localization.T("请先描述任务"), AntdUI.TState.Warn);
                _txtInput.Focus();
                return;
            }
            if (string.IsNullOrWhiteSpace(_project))
            {
                Notify(Localization.T("请选择项目或新建项目"), AntdUI.TState.Warn);
                return;
            }

            //「/技能名 请求…」与 Worker 会话页同一口径：展开成让 Worker 先读技能再执行的任务
            text = SlashCommands.SkillTask(text, _skillCommands) ?? text;

            string model = _picker.SelectedModel;
            if (string.IsNullOrWhiteSpace(model)) model = _model;
            string effort = _picker.Effort;
            if (_settings != null)
            {
                var result = SettingsWrites.Apply(SettingsScope.Global, _settings,
                    s => ModelChoices.RecordUse(s, model));
                if (!result.Ok) AppLog.Warn("保存设置失败：" + result.Error);
            }
            Submit?.Invoke(new NewSessionRequest(_project, text, model, effort,
                _attachments.Count > 0 ? _attachments.ToList() : null));
        }

        /// <summary>与对话页一致：Enter 发送，Shift+Enter 换行，Ctrl+Enter 发送。</summary>
        private void OnComposerKeyboard(object sender, AntdUI.InputVerifyKeyboardEventArgs e)
        {
            if (e.KeyData == (Keys.Control | Keys.V))
            {
                int pasteLimit = AttachLimit;
                if (AttachmentsUi.TryPaste(_attachments, pasteLimit, out bool overflow))
                {
                    e.Result = false;
                    if (overflow) Notify(Localization.T("附件太多") + "：" + string.Format(Localization.T("TooManyAttachmentsBody"), pasteLimit), AntdUI.TState.Warn);
                    UpdateAttachments(announce: true);
                    return;
                }
            }
            // 联想浮层开着：上下键移动、Tab/回车确认、Esc 关闭（与 SessionView / LoopView 同一套键位）
            if (_cmdPopup.IsOpen)
            {
                if (e.KeyData == Keys.Down) { _cmdPopup.MoveSelection(1); e.Result = false; return; }
                if (e.KeyData == Keys.Up) { _cmdPopup.MoveSelection(-1); e.Result = false; return; }
                if (e.KeyData == Keys.Escape) { _cmdPopup.Close(); e.Result = false; return; }
                if ((e.KeyData & Keys.KeyCode) == Keys.Tab) { _cmdPopup.Accept(); e.Result = false; return; }
                if (e.KeyData == Keys.Enter && !_cmdPopup.IsExact(_txtInput.Text) && !ArgExact()) { _cmdPopup.Accept(); e.Result = false; return; }
            }
            if (e.KeyData == Keys.Up && ComposerKeys.MoveToFirstLineStart(_txtInput))
            {
                e.Result = false;
                return;
            }
            bool shift = e.KeyData == (Keys.Shift | Keys.Enter);
            bool ctrl = e.KeyData == (Keys.Control | Keys.Enter);
            if (!shift && e.KeyData != Keys.Enter && !ctrl) return;

            e.Result = false;
            if (shift) { ComposerKeys.InsertSoftNewline(_txtInput); return; }
            if (_txtInput.Text.Trim().Length == 0 && _attachments.Count == 0) return;
            OnSend(sender, EventArgs.Empty);
        }

        /// <summary>启用中的技能也进「/」列表；30 秒内复用上次结果，避免每敲一个字都去问 I（与 Worker 会话页同一口径）。</summary>
        private void EnsureSkillCommands()
        {
            string workspace = _project;
            if (string.IsNullOrWhiteSpace(workspace)) { _skillCommands = []; return; }
            if (!string.Equals(_skillsWorkspace, workspace, StringComparison.OrdinalIgnoreCase))
            {
                _skillsWorkspace = workspace;
                _skillCommands = [];
                _skillsAt = DateTime.MinValue;
            }
            if (DateTime.UtcNow - _skillsAt < TimeSpan.FromSeconds(30)) return;
            _skillsAt = DateTime.UtcNow;
            _ = Task.Run(async () =>
            {
                IReadOnlyList<(string Command, string Description)> commands;
                try
                {
                    using var loop = new OpenLoop.Service.Web.LoopApiClient();
                    commands = await SlashCommands.SkillsAsync(loop, workspace);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("读取技能命令失败：" + ex.Message);
                    return;
                }
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed || !string.Equals(workspace, _project, StringComparison.OrdinalIgnoreCase)) return;
                        _skillCommands = commands;
                        UpdateCommandPopup();
                    }));
                }
                catch (ObjectDisposedException) { }
            });
        }

        /// <summary>输入以 / 开头且还没写参数时列命令；某条带参数命令后面写参数时列该词的候选；末尾是 @token 时列同工作区其他会话。</summary>
        private void UpdateCommandPopup()
        {
            string text = _txtInput.Text ?? "";
            bool want = text.StartsWith('/') && !text.Contains(' ') && !text.Contains('\n');
            _cmdMatches.Clear();
            _mentionMode = false;
            _argFragment = null;
            string hint = "";
            if (want)
            {
                EnsureSkillCommands();
                foreach (var command in SessionView.Commands)
                    if (command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                        _cmdMatches.Add(command);
                foreach (var command in _skillCommands)
                    if (!SessionView.Commands.Any(c => string.Equals(c.Command, command.Command, StringComparison.OrdinalIgnoreCase))
                        && command.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                        _cmdMatches.Add(command);
            }
            else if (CommandArgs.Detect(text, out var fragment))
            {
                var (items, argHint) = CommandArgs.Items(fragment, _project);
                _argFragment = items.Count > 0 ? fragment : null;
                _cmdMatches.AddRange(items);
                hint = argHint;
            }
            else if (MentionPicker.Detect(text) is { } mention)
            {
                _mentionMode = true;
                _cmdMatches.AddRange(MentionPicker.Items(MentionTargets(), mention.Query));
            }

            if (_cmdMatches.Count == 0)
            {
                _mentionMode = false;
                _argFragment = null;
                _cmdPopup.Close();
                return;
            }

            _cmdPopup.Open(_cmdMatches, hint);
            _cmdPopup.PlaceAbove(_txtInput);   // 浮层挂在整页上，锚点按输入框的屏幕位置换算
            _cmdPopup.BringToFront();
        }

        /// <summary>选中命令/会话/参数：命令整段替换，@ 与命令参数只替换对应那个词。</summary>
        private void OnCommandAccepted(string command)
        {
            string text = _mentionMode || _argFragment != null ? _txtInput.Text ?? "" : "";
            if (_mentionMode && MentionPicker.Detect(text) is { } mention) text = text[..mention.Start];
            text = _argFragment != null ? CommandArgs.Complete(text, _argFragment, command) : text + command + " ";
            _mentionMode = false;
            _argFragment = null;
            _txtInput.Text = text;
            _txtInput.SelectionStart = _txtInput.Text.Length;
            _txtInput.Focus();
        }

        /// <summary>@ 可引用的会话：同工作区、除自己外（新建页没有“自己”，列全部）。</summary>
        private List<MentionTarget> MentionTargets()
        {
            var targets = new List<MentionTarget>();
            foreach (var session in Sessions?.Invoke() ?? [])
            {
                if (session == null) continue;
                targets.Add(new MentionTarget
                {
                    Title = session.Title,
                    Id = session.Id,
                    Workspace = session.Workspace,
                    Turns = session.Book.Turns.Count,
                    State = session.State
                });
            }
            foreach (var peer in MentionPeers?.Invoke() ?? [])
            {
                if (peer == null) continue;
                targets.Add(new MentionTarget
                {
                    Title = peer.Title,
                    Id = peer.SessionId,
                    Workspace = peer.Workspace,
                    Turns = peer.Turns.Count,
                    State = peer.State
                });
            }
            return targets;
        }

        private void Notify(string text, AntdUI.TState state)
        {
            var form = FindForm();
            if (form == null) return;
            if (state == AntdUI.TState.Warn) AppNotify.warn(form, Localization.T("新建会话"), text, AntdUI.TAlignFrom.TR, Font, 3);
            else AppNotify.info(form, Localization.T("新建会话"), text, AntdUI.TAlignFrom.TR, Font, 3);
        }

        private static string ProjectName(string path)
        {
            try
            {
                string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return string.IsNullOrEmpty(name) ? path : name;
            }
            catch
            {
                return path;
            }
        }
    }
}
