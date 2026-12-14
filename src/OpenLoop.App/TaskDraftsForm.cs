using System.Text;
using System.Text.Json;
using OpenLoop.Core.Store;
using Puppet.Core;

namespace OpenLoop.App
{
    /// <summary>Loop 起草的考核题：人在这里确认、编辑或丢弃；确认后才写入 eval/tasks。</summary>
    internal sealed partial class TaskDraftsForm : Form, IPuppet
    {
        [PuppetIgnore] string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        [PuppetIgnore] Common.Logging.ILog IPuppet.AgentLog => AppLog.Log;

        /// <summary>实例名带工作区可读名（同 LedgerForm）：多工作区各开一份时不互相遮蔽。</summary>
        string IPuppet.AgentInstanceName => "TaskDraftsForm-" + WorkspaceNames.NameOf(_workspace, null);

        private bool _puppetRegistered;

        /// <summary>显示时注册成独立 Puppet 实例（先例：IterationForm.OnShown）；CaptureAction 画的是本窗客户区。</summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_puppetRegistered) return;
            PuppetRegistry.Register(this);
            _puppetRegistered = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_puppetRegistered)
            {
                PuppetRegistry.Unregister("TaskDraftsForm-" + WorkspaceNames.NameOf(_workspace, null));
                _puppetRegistered = false;
            }
            base.OnFormClosed(e);
        }

        private static readonly Dictionary<string, TaskDraftsForm> Instances = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>非模态打开题目候选页：同一工作区复用已开实例，关窗后回调宿主刷新。</summary>
        internal static void Open(Form owner, string workspace, Func<EvalTask, CancellationToken, Task<string>> smoke,
            Action changed, Action onClosed)
        {
            string key = Paths.Normalize(workspace);
            if (Instances.TryGetValue(key, out var existing) && !existing.IsDisposed)
            {
                existing._onClosed = onClosed;
                WindowFocus.ShowOrActivate(existing, owner);
                return;
            }

            var form = new TaskDraftsForm(workspace, smoke);
            Instances[key] = form;
            form._onClosed = onClosed;
            form.Changed += changed;
            form.FormClosed += (_, _) =>
            {
                Instances.Remove(key);
                var callback = form._onClosed;
                form._onClosed = null;
                try { callback?.Invoke(); } catch { /* 调用方自己的刷新逻辑异常不影响关窗 */ }
                form.Dispose();
            };
            form.Show(owner);
        }

        private Action _onClosed;

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly string _workspace;
        private readonly Func<EvalTask, CancellationToken, Task<string>> _smoke;
        private List<TaskDraft> _drafts = [];
        private bool _editing;
        private bool _refreshing;

        public TaskDraftsForm(string workspace, Func<EvalTask, CancellationToken, Task<string>> smoke = null)
        {
            _workspace = workspace;
            _smoke = smoke;
            InitializeComponent();
            Icon = UiIcons.App;
            _chkSmoke.Visible = smoke != null;
            RefreshList();
        }

        public event Action Changed;

        private TaskDraft Selected => (_lstDrafts.SelectedItem as DraftItem)?.Draft;

        private void RefreshList(string selectId = null)
        {
            _refreshing = true;
            try
            {
                _drafts = TaskDrafts.Load(_workspace)
                    .OrderBy(d => d.Status == TaskDrafts.StatusDraft ? 0 : 1)
                    .ThenByDescending(d => d.CreatedAt, StringComparer.Ordinal)
                    .ToList();
                _lstDrafts.Items.Clear();
                foreach (var draft in _drafts)
                    _lstDrafts.Items.Add(new DraftItem(draft));

                int index = 0;
                if (selectId != null)
                {
                    for (int i = 0; i < _lstDrafts.Items.Count; i++)
                        if (((DraftItem)_lstDrafts.Items[i]).Draft.Id == selectId) { index = i; break; }
                }
                if (_lstDrafts.Items.Count > 0) _lstDrafts.SelectedIndex = index;
            }
            finally
            {
                _refreshing = false;
            }

            _editing = false;
            _txtPreview.ReadOnly = true;
            _btnSave.Visible = false;
            UpdateButtons();
            ShowDraft(Selected);
        }

        private void OnDraftSelected(object sender, EventArgs e)
        {
            if (_refreshing) return;
            _editing = false;
            _txtPreview.ReadOnly = true;
            _btnSave.Visible = false;
            UpdateButtons();
            ShowDraft(Selected);
        }

        private void ShowDraft(TaskDraft draft)
        {
            _lblStatus.Text = "";
            if (draft == null)
            {
                _txtPreview.Text = _drafts.Count == 0
                    ? Localization.T("DraftsEmpty")
                    : Localization.T("PickDraft");
                return;
            }

            if (_editing)
            {
                _txtPreview.Text = JsonSerializer.Serialize(draft.Task, Json);
                return;
            }

            _txtPreview.Text = Format(draft);
        }

        private static string Format(TaskDraft draft)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Localization.T("状态: ") + draft.Status);
            sb.AppendLine(Localization.T("草稿: ") + draft.Id);
            sb.AppendLine(Localization.T("题目 id: ") + draft.Task.Id);
            sb.AppendLine(Localization.T("问题: ") + (draft.Task.Problem ?? ""));
            sb.AppendLine(Localization.T("理由: ") + (draft.Reason ?? ""));
            sb.AppendLine(Localization.T("来源: ") + (draft.Source?.Summary ?? "—"));
            sb.AppendLine(Localization.T("创建: ") + (draft.CreatedAt ?? ""));
            if (!string.IsNullOrWhiteSpace(draft.DecidedAt))
                sb.AppendLine(string.Format(Localization.T("DraftDecisionLine"), draft.Status, draft.DecidedBy, draft.DecidedAt));
            sb.AppendLine();
            sb.AppendLine(Localization.T("提示词:"));
            sb.AppendLine(draft.Task.Prompt ?? "");
            sb.AppendLine();

            sb.AppendLine(Localization.T("起始文件:"));
            if (draft.Task.Seed is { Count: > 0 })
            {
                foreach (var pair in draft.Task.Seed)
                    sb.Append("  ").Append(pair.Key).Append("  (").Append((pair.Value ?? "").Length).AppendLine(Localization.T(" 字符)"));
            }
            else
            {
                sb.AppendLine(Localization.T("  （无）"));
            }
            sb.AppendLine();

            sb.AppendLine(Localization.T("判定条件:"));
            foreach (var check in draft.Task.Checks ?? [])
            {
                sb.Append("  - ").Append(check.Type);
                if (!string.IsNullOrWhiteSpace(check.Path)) sb.Append("  ").Append(check.Path);
                if (!string.IsNullOrWhiteSpace(check.Text)) sb.Append("  「").Append(check.Text).Append('」');
                if (check.Args is { Count: > 0 }) sb.Append("  [").Append(string.Join(" ", check.Args)).Append(']');
                if (check.Type == "command") sb.Append("  expectExit=").Append(check.ExpectExit);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private void UpdateButtons()
        {
            bool canDecide = Selected != null && Selected.Status == TaskDrafts.StatusDraft && !_editing;
            _btnAccept.Enabled = canDecide;
            _btnEdit.Enabled = canDecide;
            _btnDiscard.Enabled = canDecide;
        }

        private bool SaveEdit()
        {
            var draft = Selected;
            if (draft == null) return false;

            EvalTask task;
            try
            {
                task = JsonSerializer.Deserialize<EvalTask>(_txtPreview.Text, Json);
            }
            catch (JsonException ex)
            {
                _lblStatus.Text = Localization.T("JSON 解析失败：") + ex.Message;
                return false;
            }

            try
            {
                TaskDrafts.Update(_workspace, draft.Id, task);
                _editing = false;
                _txtPreview.ReadOnly = true;
                _btnSave.Visible = false;
                RefreshList(draft.Id);
                _lblStatus.Text = Localization.T("已保存修改。");
                return true;
            }
            catch (Exception ex)
            {
                _lblStatus.Text = ex.Message;
                return false;
            }
        }

        private void OnEdit(object sender, EventArgs e)
        {
            var draft = Selected;
            if (draft == null) return;
            _editing = true;
            _txtPreview.ReadOnly = false;
            _btnSave.Visible = true;
            UpdateButtons();
            ShowDraft(draft);
            _lblStatus.Text = Localization.T("正在编辑 JSON；保存后回到预览。");
            _txtPreview.Focus();
        }

        private void OnSaveEdit(object sender, EventArgs e) => SaveEdit();

        private async void OnAccept(object sender, EventArgs e)
        {
            if (_editing && !SaveEdit()) return;

            var draft = Selected;
            if (draft == null) return;
            try
            {
                string path = TaskDrafts.Accept(_workspace, draft.Id);
                _lblStatus.Text = Localization.T("DraftAccepted") + " " + Path.GetFileName(path);
                Changed?.Invoke();
                RefreshList(draft.Id);

                if (_chkSmoke.Checked && _smoke != null)
                {
                    _btnAccept.Enabled = false;
                    _lblStatus.Text = Localization.T("BaselineRunning");
                    try
                    {
                        string result = await _smoke(draft.Task, CancellationToken.None);
                        if (!IsDisposed) _lblStatus.Text = result;
                    }
                    catch (Exception ex)
                    {
                        if (!IsDisposed) _lblStatus.Text = Localization.T("基线试跑失败：") + ex.Message;
                    }
                    finally
                    {
                        if (!IsDisposed) UpdateButtons();
                    }
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = ex.Message;
            }
        }

        private void OnDiscard(object sender, EventArgs e)
        {
            var draft = Selected;
            if (draft == null) return;
            if (MessageBox.Show(this, Localization.T("丢弃草稿「") + draft.Task.Id + Localization.T("」？不会删除已有题集。"), Localization.T("丢弃草稿"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                TaskDrafts.Reject(_workspace, draft.Id);
                Changed?.Invoke();
                RefreshList();
            }
            catch (Exception ex)
            {
                _lblStatus.Text = ex.Message;
            }
        }

        private void OnClose(object sender, EventArgs e) => Close();

        /// <summary>「改进此页」：进入控件拾取模式（再点一次本按钮 = 改进整个题目候选页）。</summary>
        private void OnImprovePage(object sender, EventArgs e)
        {
            if (Owner is not MainForm main) return;
            main.BeginImprovePick(sender as Control ?? _btnImprove, new ImproveTarget("题目候选页", "题目候选", "题目候选窗体",
                $"{nameof(TaskDraftsForm)} → 草稿列表 / 预览 / 采纳编辑（{_workspace}）"));
        }

        private sealed class DraftItem
        {
            public DraftItem(TaskDraft draft) => Draft = draft;

            public TaskDraft Draft { get; }

            public override string ToString()
            {
                string mark = Draft.Status switch
                {
                    TaskDrafts.StatusDraft => Localization.T("待确认"),
                    TaskDrafts.StatusAccepted => Localization.T("已采纳"),
                    _ => Localization.T("已丢弃")
                };
                string title = Draft.Task?.Problem ?? Draft.Task?.Id ?? Draft.Id;
                if (title.Length > 18) title = title[..18] + "…";
                return mark + " · " + title;
            }
        }
    }
}
