using OpenLoop.Service.Storage;
using IOPath = System.IO.Path;

namespace OpenLoop.App
{
    /// <summary>
    /// Bot 会话历史目标（docs/DESIGN-BOT-MODE.md §14.3）：左栏单列列表 + 只读轮次预览。
    ///
    /// 数据由**宿主**读：<c>&lt;workspace&gt;/.openloop/chats/index.json</c> 与同名对话文件。
    /// .openloop 受 WorkspaceScope 保护（agent 的文件工具读不到），这正是它必须走 TCF 的原因——
    /// TCF 是宿主设施，不是 agent 的工具。
    ///
    /// 纯只读：没有保存、没有删除、没有文本动作；要清理历史就整目录删（历史是产物）。
    /// </summary>
    internal sealed partial class TargetPane
    {
        private TreeView _botList;
        private bool _botListLoading;

        private void EnsureBotList()
        {
            if (_botList != null) return;
            _botList = new TreeView
            {
                Name = "targetBotList",
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                HideSelection = false,
                ShowLines = false,
                ShowRootLines = false,
                ShowPlusMinus = false,   // 单列列表：不要展开箭头
                FullRowSelect = true,
                ItemHeight = Dip(24),
                BackColor = UiStyle.Surface,
                ForeColor = UiStyle.Text,
                Font = new Font("Microsoft YaHei UI", 9F),
                Visible = false
            };
            _botList.AfterSelect += (_, e) => ShowBotTurn(e.Node);
            Controls.Add(_botList);
            // 停靠按 z-order 反向处理：列表要「先占上面那条」，所以放到处理顺序的最前（索引最大）
            Controls.SetChildIndex(_botList, Controls.Count - 1);
        }

        /// <summary>重建列表：按启动时间倒序（最近的在最上）。</summary>
        internal void RefreshBotList()
        {
            if (_botList == null || _spec?.BotSessions != true || IsDisposed || _botListLoading) return;

            string root = ChatHistory.BotRoot(_spec.Path);
            _botListLoading = true;
            _botList.BeginUpdate();
            try
            {
                string selected = _botList.SelectedNode?.Tag as string;
                _botList.Nodes.Clear();
                if (root == null)
                {
                    _botList.Nodes.Add(new TreeNode(Localization.T("拿不到工作区")) { ForeColor = UiStyle.Muted });
                    return;
                }

                var entries = ChatHistory.Index(root).OrderByDescending(e => e.UpdatedAt).ToList();
                if (entries.Count == 0)
                {
                    _botList.Nodes.Add(new TreeNode(Localization.T("还没有 Bot 会话历史"))
                    {
                        ForeColor = UiStyle.Muted
                    });
                    return;
                }

                foreach (var entry in entries)
                {
                    string title = string.IsNullOrWhiteSpace(entry.Title) ? entry.Id : entry.Title;
                    string text = entry.UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm")
                                  + "  ·  " + entry.Steps + " " + Localization.T("步")
                                  + "  ·  " + Clip(title, 60);
                    var node = new TreeNode(text) { Tag = entry.Id };
                    // 前缀图标用 Bot 形：这是第三种会话类型（Worker 状态点 / Loop 同心圆 / Bot 机器人）
                    node.ImageKey = node.SelectedImageKey = "bot";
                    _botList.Nodes.Add(node);
                    if (string.Equals(entry.Id, selected, StringComparison.Ordinal)) _botList.SelectedNode = node;
                }
                if (_botList.SelectedNode == null && _botList.Nodes.Count > 0)
                    _botList.SelectedNode = _botList.Nodes[0];
            }
            finally
            {
                _botList.EndUpdate();
                _botListLoading = false;
            }
            _lblTitle.Text = _spec.Title;
        }

        /// <summary>选中一条：把该会话的轮次渲染成只读文本（走正文区，不另开窗口）。</summary>
        private void ShowBotTurn(TreeNode node)
        {
            if (node?.Tag is not string id || string.IsNullOrWhiteSpace(id)) return;

            var turns = ChatHistory.Read(_spec.Path, id, ChatHistory.BotRoot(_spec.Path));
            if (turns.Count == 0)
            {
                SetBuffer(Localization.T("（这一条读不出内容：文件可能已被清理）") + " " + id);
                ApplyView();
                return;
            }

            var sb = new System.Text.StringBuilder();
            sb.Append(Localization.T("会话")).Append(' ').Append(id).Append(" · ")
              .Append(turns.Count).Append(' ').Append(Localization.T("轮")).AppendLine().AppendLine();
            for (int i = 0; i < turns.Count; i++)
            {
                var turn = turns[i];
                sb.Append("── ").Append(i + 1).Append(" ──").AppendLine();
                if (!string.IsNullOrWhiteSpace(turn.User))
                    sb.Append(Localization.T("用户")).Append("：").AppendLine(turn.User).AppendLine();
                if (!string.IsNullOrWhiteSpace(turn.ToolLines))
                    sb.Append(Localization.T("工具")).Append("：").AppendLine(turn.ToolLines).AppendLine();
                if (!string.IsNullOrWhiteSpace(turn.Assistant))
                    sb.Append(Localization.T("回复")).Append("：").AppendLine(turn.Assistant).AppendLine();
            }

            SetBuffer(sb.ToString());
            ApplyView();
        }

        private static string Clip(string text, int max)
            => string.IsNullOrEmpty(text) ? "" : text.Length <= max ? text : text[..(max - 1)] + "…";
    }
}
