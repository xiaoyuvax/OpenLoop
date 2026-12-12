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

    /// <summary>命中的字段：用户消息 / 工具行（一行一步）/ 回复。</summary>
    public enum SessionHitField
    {
        User,
        Tool,
        Assistant
    }

    /// <summary>
    /// 一处命中的位置与上下文：哪一轮、哪一步、哪个字段，以及命中前后的原文与命中词本身。
    /// 界面把它渲染成「第 n 轮 m 步：…关键字…」的子行，ReadSession 用它统计轮数与处数。
    /// </summary>
    public sealed class SessionHit
    {
        /// <summary>第几轮（1 起）。</summary>
        public int Turn { get; init; }

        /// <summary>第几步（1 起，一轮里工具行按行计步）；0 = 用户消息或回复，不成步。</summary>
        public int Step { get; init; }

        public SessionHitField Field { get; init; }

        /// <summary>命中之前的上下文（过长会省略，末尾「…」）。</summary>
        public string Before { get; init; } = "";

        /// <summary>命中词本身（原文大小写）。</summary>
        public string Match { get; init; } = "";

        /// <summary>命中之后的上下文。</summary>
        public string After { get; init; } = "";
    }

    /// <summary>
    /// 会话查阅工具（ReadSession）的渲染：按轮取窗口、按步数裁剪工具行、全文检索。
    /// Worker（A）、Loop（I / 壳）与壳内会话共用这一份判据，别各写一套。
    /// 会话总览页与表格视图的搜索框也走这里的 <see cref="Hits"/>，命中判据只有一份。
    /// </summary>
    public static class SessionQuery
    {
        public const int DefaultCount = 6;
        public const int MaxCount = 50;
        public const int DefaultSteps = 10;
        public const int MaxSteps = 200;

        /// <summary>
        /// session 写 "self" / "本会话" 表示读会话自己：上下文被压缩丢掉（「较早的对话已省略」）后
        /// 模型未必记得自己的 id，用这个词兜底。三个宿主（A / I / 壳内 Loop）都按这一份判据。
        /// </summary>
        public static bool IsSelf(string session)
        {
            string s = session?.Trim();
            return s != null
                   && (s.Equals("self", StringComparison.OrdinalIgnoreCase)
                       || s.Equals("本会话", StringComparison.Ordinal));
        }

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
            for (int i = start; i < end; i++)
                Append(sb, i, turns[i - 1], firstStep, stepLimit, isLast: i == end - 1);
            if (end <= turns.Count)
                sb.Append("（还有 ").Append(turns.Count - end + 1).Append(" 轮，继续读请设 offset=").Append(end).Append('）');
            return sb.ToString().TrimEnd();
        }

        private const string RegexPrefix = "re:";

        /// <summary>
        /// 全文检索的匹配器：ReadSession 的 query 与「会话总览 / 表格视图」的全文搜索共用这一份判据
        /// （literal 子串不区分大小写；以 <c>re:</c> 开头按 .NET 正则，同样不区分大小写）。
        /// </summary>
        public static SessionMatcher Matcher(string query) => SessionMatcher.Create(query);

        /// <summary>一轮里所有命中（按轮内出现顺序，用户 → 工具行按步 → 回复）。</summary>
        public static List<SessionHit> Hits(SessionMatcher matcher, SessionTurnText turn, int number, int context = 40)
        {
            var hits = new List<SessionHit>();
            if (matcher == null || turn == null || matcher.Error != null) return hits;
            context = Math.Clamp(context, 8, 200);
            void Scan(string text, SessionHitField field, int step)
            {
                if (string.IsNullOrEmpty(text)) return;
                foreach (var (index, length) in matcher.Finds(text))
                    hits.Add(Row(text, index, length, number, step, field, context));
            }

            Scan(turn.User, SessionHitField.User, 0);
            if (!string.IsNullOrWhiteSpace(turn.Tools))
            {
                var lines = turn.Tools.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i++) Scan(lines[i], SessionHitField.Tool, i + 1);
            }
            Scan(turn.Assistant, SessionHitField.Assistant, 0);
            return hits;
        }

        /// <summary>把一处命中拍成「前后文 + 命中词」：换行折成空格，超出窗口的用省略号标出来。</summary>
        private static SessionHit Row(string text, int index, int length, int number, int step,
            SessionHitField field, int context)
        {
            int from = Math.Max(0, index - context);
            int to = Math.Min(text.Length, index + length + context);
            // 上下文贴着命中词的两端不留空白（换行折成空格后会留下多余空格）
            string before = Clip(text[from..index]).TrimEnd();
            string after = Clip(text[(index + length)..to]).TrimStart();
            return new SessionHit
            {
                Turn = number,
                Step = step,
                Field = field,
                Before = from > 0 ? "…" + before : before,
                Match = text.Substring(index, length),
                After = to < text.Length ? after + "…" : after
            };
        }

        private static string Clip(string text)
            => System.Text.RegularExpressions.Regex.Replace((text ?? "").Replace("\r", " ").Replace("\n", " ")
                .Replace("\t", " "), " {2,}", " ");


        private static string Search(string title, string state, IReadOnlyList<SessionTurnText> turns,
            int offset, int count, int firstStep, int stepLimit, string query)
        {
            var matcher = Matcher(query);
            if (matcher?.Error != null)
                return $"会话「{title}」全文检索正则「{matcher.Query[RegexPrefix.Length..]}」无效：{matcher.Error}";

            // 模型给的正则可能 catastrophic backtracking：超时按 0 命中处理，不把整轮 ReadSession 卡死。
            int Occurrences(SessionTurnText turn)
                => matcher.Count(turn.User) + matcher.Count(turn.Tools) + matcher.Count(turn.Assistant);

            var hits = new List<int>();
            for (int i = 0; i < turns.Count; i++)
                if (Occurrences(turns[i]) > 0) hits.Add(i);

            if (hits.Count == 0)
                return $"会话「{title}」（{state}，共 {turns.Count} 轮）全文检索「{query}」：0 轮命中。";

            int from = offset > 0 ? offset : 1;
            if (from > hits.Count)
                return $"会话「{title}」全文检索「{query}」共命中 {hits.Count} 轮，offset={from} 超出范围。" +
                    "（检索模式下 offset 是命中序号，不是轮号；要读第 N 轮请去掉 query 用 offset=N 定位）";
            int take = Math.Min(count, hits.Count - from + 1);
            int occurrences = hits.Sum(i => Occurrences(turns[i]));

            var sb = new StringBuilder();
            sb.AppendLine($"会话「{title}」全文检索「{query}」：命中 {hits.Count} 轮 / {occurrences} 处，显示第 {from}-{from + take - 1} 条（共 {turns.Count} 轮，{state}）：");
            for (int k = from - 1; k < from - 1 + take; k++)
                Append(sb, hits[k] + 1, turns[hits[k]], firstStep, stepLimit);
            if (from - 1 + take < hits.Count)
                sb.Append("（还有 ").Append(hits.Count - (from - 1 + take))
                  .Append(" 条命中，继续读请设 offset=").Append(from + take).Append('）');
            else
                sb.Append("（offset 在检索模式下是命中序号，不是轮号；要读第 N 轮请去掉 query 用 offset=N 定位）");
            return sb.ToString().TrimEnd();
        }

        private static void Append(StringBuilder sb, int number, SessionTurnText turn, int firstStep, int stepLimit,
            bool isLast = false)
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
            sb.Append("   回复：").AppendLine(AssistantText(turn, isLast));
        }

        /// <summary>回复正文：最后一轮给全文（判断结论正是用户常点名要的），其余轮次截断并带可续读提示。</summary>
        private static string AssistantText(SessionTurnText turn, bool isLast)
        {
            string text = turn.Assistant ?? "";
            if (isLast || text.Length <= 500) return text;
            return Cut(text, 500) + "…（回复未完，继续读：去掉 query、offset=该轮号、count=1 可得完整正文）";
        }

        private static string Cut(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
    }
}
