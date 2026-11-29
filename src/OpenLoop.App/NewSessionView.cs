using System.ComponentModel;
using System.Drawing;

namespace OpenLoop.App
{
    internal sealed record NewSessionRequest(string Workspace, string Text, string Model, string Effort);

    /// <summary>
    /// “新建会话”标签页：LOGO + 初始对话框（模型 / 强度 / 项目路径）。
    /// 项目既可从现有工作区里选，也可新建（选一个新路径）。
    /// </summary>
    public partial class NewSessionView : UserControl
    {
        private const string NewProjectTag = "\u0000new";

        private readonly List<string> _projects = new();
        private AppSettings _settings;
        private ModelPicker _picker;
        private string _project = "";
        private string _model = "";
        private string _effort = "";
        private bool _filling;

        public NewSessionView()
        {
            InitializeComponent();
        }

        internal event Action<NewSessionRequest> Submit;

        internal void Initialize(AppSettings settings, IEnumerable<string> projects, string defaultWorkspace)
        {
            _settings = settings;
            _picker = new ModelPicker(_selProvider, _selModel, _freeSwitch, _selEffort, () => _settings);
            _projects.Clear();
            _projects.AddRange(Paths.Dedup(projects).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(defaultWorkspace) &&
                !_projects.Any(p => Paths.Same(p, defaultWorkspace)))
                _projects.Insert(0, defaultWorkspace);

            // 新会话的默认模型：最近用过的第一条，其次设置里上次选的
            _model = ModelCatalog.DefaultModel(settings);
            _effort = settings?.ReasoningEffort ?? "";
            // 没有指定工作区（侧栏 + 号）时默认落在「新建项目」上
            _project = string.IsNullOrWhiteSpace(defaultWorkspace)
                ? ""
                : _projects.FirstOrDefault(p => Paths.Same(p, defaultWorkspace)) ?? defaultWorkspace;

            _picker.OnlyFree = settings?.OnlyFreeModels ?? true;

            FillProviders();
            // 默认模型（最近用过的第一条 / 设置里上次选的）可能属于某个提供商：提供商下拉同步反查选中，
            // 再按该提供商重填列表，否则停在「全部提供商」，要用户自己再对一次（与 SessionView / LoopView 同一口径）
            _model = _picker.SelectOrFill(_model);
            SelectEffort(_effort);
            FillProjects();
            SelectTips.Bind(_tips, _selProvider, _selModel, _selEffort, _selProject);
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
            try
            {
                _settings.OnlyFreeModels = _picker.OnlyFree;
                _settings.Save();
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存设置失败：" + ex.Message);
            }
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
                    try
                    {
                        _settings.OnlyFreeModels = value;
                        _settings.Save();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("保存设置失败：" + ex.Message);
                    }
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

        private void OnSend(object sender, EventArgs e)
        {
            string text = _txtInput.Text?.Trim() ?? "";
            if (text.Length == 0)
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

            string model = _picker.SelectedModel;
            if (string.IsNullOrWhiteSpace(model)) model = _model;
            string effort = _picker.Effort;
            if (_settings != null)
            {
                ModelChoices.RecordUse(_settings, model);
                try { _settings.Save(); }
                catch (Exception ex) { AppLog.Warn("保存设置失败：" + ex.Message); }
            }
            Submit?.Invoke(new NewSessionRequest(_project, text, model, effort));
        }

        /// <summary>与对话页一致：Enter 发送，Shift+Enter 换行，Ctrl+Enter 发送。</summary>
        private void OnComposerKeyboard(object sender, AntdUI.InputVerifyKeyboardEventArgs e)
        {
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
            if (_txtInput.Text.Trim().Length == 0) return;
            OnSend(sender, EventArgs.Empty);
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
