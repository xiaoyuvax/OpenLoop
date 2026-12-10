using System.Text;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// @ 引用同工作区另一个会话：识别输入框末尾的 @token、列候选，
    /// 发送时只给一句「用 ReadSession 查」的指引（不复制会话内容，模型按需精确查）。
    /// Worker 与 Loop 共用同一套判据，浮层复用命令联想（CommandPopup）。
    /// </summary>
    internal static class MentionPicker
    {
        /// <summary>末尾正在输入的 @token；不在 @ 输入状态返回 null。</summary>
        internal static (int Start, string Query)? Detect(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            int at = text.LastIndexOf('@');
            if (at < 0) return null;
            string query = text[(at + 1)..];
            return query.Any(char.IsWhiteSpace) ? null : (at, query);
        }

        /// <summary>候选：标题或 id 命中 query（不区分大小写）；同标题只留一条。</summary>
        internal static List<(string Command, string Description)> Items(
            IEnumerable<MentionTarget> targets, string query)
        {
            var items = new List<(string, string)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets ?? [])
            {
                if (string.IsNullOrWhiteSpace(target?.Title) || !seen.Add(target.Title)) continue;
                if (query.Length > 0
                    && target.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && !(target.Id ?? "").StartsWith(query, StringComparison.OrdinalIgnoreCase)) continue;
                items.Add(("@" + target.Title,
                    string.Format(Localization.T("MentionRow"), target.Turns, LoopCollabHost.StateText(target.State))));
            }
            return items;
        }

        /// <summary>
        /// 把文本里命中的 @标题 展开成「用 ReadSession 按需查」的指引；没有引用返回空串。
        /// 只给会话标识与查法，不复制轮次内容——查什么、查几轮由模型按任务决定。
        /// </summary>
        internal static string Context(string text, IEnumerable<MentionTarget> targets, int turns)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int count = Math.Clamp(turns <= 0 ? SessionQuery.DefaultCount : turns, 1, SessionQuery.MaxCount);
            var sb = new StringBuilder();
            foreach (var target in targets ?? [])
            {
                if (string.IsNullOrWhiteSpace(target?.Title) || !HasToken(text, "@" + target.Title)) continue;
                sb.AppendLine().Append("- 「").Append(target.Title).Append("」 · ").Append(target.Id)
                  .Append(" · ").Append(LoopCollabHost.StateText(target.State))
                  .Append(" · ").Append(target.Turns).Append(Localization.T(" 轮"))
                  .Append(" · 对话文件：").Append(ChatHistory.PathFor(target.Workspace, target.Id));
            }
            if (sb.Length == 0) return "";
            return Localization.T("参考：用户 @ 引用了同工作区会话（内容没有复制进来，需要时用 ReadSession 工具按轮查阅）：")
                   + sb.ToString()
                   + Localization.T("调用示例：ReadSession(session=\"<标题或 id>\", count=")
                   + count
                   + Localization.T(")；还可设 offset（从第几轮起）、step（从每轮第几步起）、steps（每轮工具步骤数，-1=全部）、query（全文检索用户/工具/回复，返回命中轮数与处数；以 re: 开头按 .NET 正则匹配）。");
        }

        /// <summary>token 要独立成词：后面是行尾、空白或标点，避免「@A」误命中「@AB」。</summary>
        private static bool HasToken(string text, string token)
        {
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = index + token.Length;
                if (end == text.Length || char.IsWhiteSpace(text[end]) || char.IsPunctuation(text[end]))
                    return true;
                index = end;
            }
            return false;
        }
    }

    /// <summary>可被 @ 引用的会话：标题用于插入与命中，轮数/状态用于提示里的概览。</summary>
    internal sealed class MentionTarget
    {
        public string Title { get; init; }
        public string Id { get; init; }
        public string Workspace { get; init; }
        public int Turns { get; init; }
        public SessionState State { get; init; }
    }
}
