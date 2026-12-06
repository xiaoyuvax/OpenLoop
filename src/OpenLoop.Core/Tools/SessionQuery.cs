using System.Text;
using System.Text.RegularExpressions;

namespace OpenLoop.Core.Tools
{
    /// <summary>一轮会话的文本投影：宿主把内存快照或落盘条目映射成这个形状，检索与渲染只走一份。</summary>
    public sealed class SessionTurnText
    {
        public string User { get; init; } = "";
        public string Tools { get; init; } = "";
        public string Assistant { get; init; } = "";
    }

    /// <summary>
    /// 会话查阅工具（ReadSession）的渲染：按轮取窗口、按步数裁剪工具行、全文检索。
    /// Worker（A）、Loop（I / 壳）与壳内会话共用这一份判据，别各写一套。
    /// </summary>
    public static class SessionQuery
    {
        public const int DefaultCount = 6;
        public const int MaxCount = 50;
        public const int DefaultSteps = 10;
        public const int MaxSteps = 200;

        /// <param name="offset">1 起；&lt;=0 表示「最近 count 轮」；有 query 时按命中条目计。</param>
        /// <param name="step">每轮从第几条工具步骤开始，1 起；&lt;=0 用 1。</param>
        /// <param name="count">&lt;=0 用 <see cref="DefaultCount"/>。</param>
        /// <param name="steps">每轮最多几条工具步骤；&lt;0 全部，0 用 <see cref="DefaultSteps"/>。</param>
        public static string Render(string title, string state,
            IReadOnlyList<SessionTurnText> turns, int offset, int step, int count, int steps, string query)
        {
            turns ??= [];
            title = string.IsNullOrWhiteSpace(title) ? "?" : title;
            if (turns.Count == 0) return $"会话「{title}」（{state}）还没有轮次。";

            count = count <= 0 ? DefaultCount : Math.Clamp(count, 1, MaxCount);
            int stepLimit = steps < 0 ? int.MaxValue : Math.Clamp(steps <= 0 ? DefaultSteps : steps, 1, MaxSteps);
            int firstStep = step <= 0 ? 1 : step;

            if (!string.IsNullOrWhiteSpace(query))
                return Search(title, state, turns, offset, count, firstStep, stepLimit, query.Trim());

            if (offset > turns.Count)
                return $"会话「{title}」（{state}）共 {turns.Count} 轮，offset={offset} 超出范围。";
            int start = offset > 0 ? offset : Math.Max(1, turns.Count - count + 1);
            int end = Math.Min(turns.Count + 1, start + count);

            var sb = new StringBuilder();
            sb.AppendLine($"会话「{title}」第 {start}-{end - 1} 轮（共 {turns.Count} 轮，{state}）：");
            for (int i = start; i < end; i++) Append(sb, i, turns[i - 1], firstStep, stepLimit);
            if (end <= turns.Count)
                sb.Append("（还有 ").Append(turns.Count - end + 1).Append(" 轮，继续读请设 offset=").Append(end).Append('）');
            return sb.ToString().TrimEnd();
        }

        private const string RegexPrefix = "re:";

        private static string Search(string title, string state, IReadOnlyList<SessionTurnText> turns,
            int offset, int count, int firstStep, int stepLimit, string query)
        {
            Regex regex = null;
            if (query.StartsWith(RegexPrefix, StringComparison.Ordinal))
            {
                string pattern = query[RegexPrefix.Length..];
                try
                {
                    regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException ex)
                {
                    return $"会话「{title}」全文检索正则「{pattern}」无效：{ex.Message}";
                }
            }

            // 模型给的正则可能 catastrophic backtracking：超时按 0 命中处理，不把整轮 ReadSession 卡死。
            int Occurrences(SessionTurnText turn)
            {
                if (regex == null)
                    return Count(turn.User, query) + Count(turn.Tools, query) + Count(turn.Assistant, query);
                try
                {
                    return regex.Matches(turn.User ?? "").Count
                         + regex.Matches(turn.Tools ?? "").Count
                         + regex.Matches(turn.Assistant ?? "").Count;
                }
                catch (RegexMatchTimeoutException)
                {
                    return 0;
                }
            }

            var hits = new List<int>();
            for (int i = 0; i < turns.Count; i++)
                if (Occurrences(turns[i]) > 0) hits.Add(i);

            if (hits.Count == 0)
                return $"会话「{title}」（{state}，共 {turns.Count} 轮）全文检索「{query}」：0 轮命中。";

            int from = offset > 0 ? offset : 1;
            if (from > hits.Count)
                return $"会话「{title}」全文检索「{query}」共命中 {hits.Count} 轮，offset={from} 超出范围。";
            int take = Math.Min(count, hits.Count - from + 1);
            int occurrences = hits.Sum(i => Occurrences(turns[i]));

            var sb = new StringBuilder();
            sb.AppendLine($"会话「{title}」全文检索「{query}」：命中 {hits.Count} 轮 / {occurrences} 处，显示第 {from}-{from + take - 1} 条（共 {turns.Count} 轮，{state}）：");
            for (int k = from - 1; k < from - 1 + take; k++)
                Append(sb, hits[k] + 1, turns[hits[k]], firstStep, stepLimit);
            if (from - 1 + take < hits.Count)
                sb.Append("（还有 ").Append(hits.Count - (from - 1 + take))
                  .Append(" 条命中，继续读请设 offset=").Append(from + take).Append('）');
            return sb.ToString().TrimEnd();
        }

        private static void Append(StringBuilder sb, int number, SessionTurnText turn, int firstStep, int stepLimit)
        {
            sb.Append(number).Append(". 用户：").AppendLine(Cut(turn.User, 300));
            if (!string.IsNullOrWhiteSpace(turn.Tools))
            {
                var lines = turn.Tools.Replace("\r\n", "\n").Split('\n')
                    .Where(line => line.Length > 0).ToList();
                int from = Math.Min(firstStep, lines.Count + 1);
                int take = Math.Min(lines.Count - (from - 1), stepLimit);
                for (int i = 0; i < take; i++)
                    sb.Append(i == 0 ? "   工具：" : "        ")
                      .Append('[').Append(from + i).Append("] ").AppendLine(Cut(lines[from - 1 + i], 600));
                int before = from - 1, after = lines.Count - (from - 1) - take;
                if (before > 0 || after > 0)
                {
                    sb.Append("       …（共 ").Append(lines.Count).Append(" 步");
                    if (before > 0) sb.Append("，已省略前 ").Append(before).Append(" 步");
                    if (after > 0) sb.Append("，已省略后 ").Append(after)
                        .Append(" 步；继续读请设 step=").Append(from + take);
                    sb.Append('）').AppendLine();
                }
            }
            sb.Append("   回复：").AppendLine(Cut(turn.Assistant, 500));
        }

        private static int Count(string text, string query)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) return 0;
            int count = 0, index = 0;
            while ((index = text.IndexOf(query, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                count++;
                index += query.Length;
            }
            return count;
        }

        private static string Cut(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
    }
}
