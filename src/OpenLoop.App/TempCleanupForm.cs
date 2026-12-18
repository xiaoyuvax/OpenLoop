using OpenLoop.Core.Store;

namespace OpenLoop.App
{
    /// <summary>
    /// 「清理临时产物」窗（非模态）：列出本会话工作区 .openloop\tmp 下各类目的占用，
    /// 勾选后整目录删除。只动这一个目录，路径校验在 <see cref="TempArtifacts"/>。
    /// 全程序只留一个实例：换会话只换工作区并重新盘点。
    /// </summary>
    internal sealed partial class TempCleanupForm : Form
    {
        /// <summary>WS_EX_COMPOSITED：整窗离屏合成后再显示，消除 showing 白块（无 ChatFlow/WebView2，无兼容副作用；非反射 AOT 安全）。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED
                return cp;
            }
        }

        private static TempCleanupForm _open;
        private string _workspace = "";

        private TempCleanupForm()
        {
            InitializeComponent();
            Icon = UiIcons.App;
        }

        /// <summary>打开（或换工作区并激活已开的）清理窗；工作区不存在时由调用方先提示。</summary>
        internal static void ShowFor(Form owner, string workspace)
        {
            string ws = (workspace ?? "").Trim();
            if (string.IsNullOrWhiteSpace(ws) || !Directory.Exists(ws)) return;

            var form = _open;
            if (form == null || form.IsDisposed)
            {
                form = new TempCleanupForm();
                _open = form;
                form.FormClosed += (_, _) =>
                {
                    if (ReferenceEquals(_open, form)) _open = null;
                    form.Dispose();
                };
            }

            form._workspace = ws;
            form.Text = Localization.T("CleanTempArtifacts");
            form.Reload();

            WindowFocus.ShowOrActivate(form, owner);
        }

        /// <summary>重新盘点并刷新列表：默认全不勾（删除不可恢复，不替用户预选）。</summary>
        private void Reload()
        {
            _list.Items.Clear();
            var plan = TempArtifacts.Plan(_workspace);
            foreach (var category in plan.Categories)
                _list.Items.Add(new Row(category), false);

            _lblTotal.Text = plan.Categories.Count == 0
                ? Localization.T("TempCleanEmpty")
                : string.Format(Localization.T("TempCleanStatus"),
                    plan.Categories.Count, FormatBytes(plan.TotalBytes), plan.TotalFiles);
        }

        /// <summary>全选 / 全不选：已经全勾就取消，否则全勾上。</summary>
        private void OnSelectAll(object sender, EventArgs e)
        {
            bool all = _list.Items.Count > 0;
            for (int i = 0; i < _list.Items.Count && all; i++)
                all = _list.GetItemChecked(i);
            for (int i = 0; i < _list.Items.Count; i++)
                _list.SetItemChecked(i, !all);
        }

        private void OnClean(object sender, EventArgs e)
        {
            var picked = new List<string>();
            long bytes = 0;
            for (int i = 0; i < _list.Items.Count; i++)
            {
                if (!_list.GetItemChecked(i) || _list.Items[i] is not Row row) continue;
                picked.Add(row.Category.Name);
                bytes += row.Category.Bytes;
            }
            if (picked.Count == 0)
            {
                MessageBox.Show(this, Localization.T("TempCleanPick"), Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this,
                    string.Format(Localization.T("TempCleanConfirm"), picked.Count, FormatBytes(bytes)),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            var result = TempArtifacts.Apply(_workspace, picked);
            string done = string.Format(Localization.T("TempCleanDone"),
                result.RemovedCategories, FormatBytes(result.FreedBytes));
            if (result.Failed.Count > 0)
                MessageBox.Show(this,
                    done + "\n\n" + Localization.T("TempCleanFailed") + "\n" + string.Join("\n", result.Failed),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
                MessageBox.Show(this, done, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Reload();
        }

        private void OnClose(object sender, EventArgs e) => Close();

        /// <summary>列表项：整行显示「类目 · 大小 · 文件数」，勾选状态由 CheckedListBox 管。</summary>
        private sealed class Row
        {
            internal Row(TempArtifactCategory category) => Category = category;

            internal TempArtifactCategory Category { get; }

            public override string ToString()
                => Category.Name + "  ·  " + FormatBytes(Category.Bytes)
                   + "  ·  " + string.Format(Localization.T("TempCleanFiles"), Category.Files);
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0.0") + " KB";
            double mb = kb / 1024.0;
            return mb < 1024 ? mb.ToString("0.0") + " MB" : (mb / 1024.0).ToString("0.00") + " GB";
        }
    }
}
