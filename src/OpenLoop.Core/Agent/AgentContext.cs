using System.Text;
using OpenLoop.Core.Messages;

namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 上下文统计与压缩（纯逻辑，无网络）。
    /// token 估算用字符启发式（CJK≈1/字，其余≈1/4 字），只求量级正确以触发压缩阈值。
    /// </summary>
    public static class AgentContext
    {
        /// <summary>
        /// 查不到上下文窗口时的默认值（1M）。早先取 32K 是为了「保守不超限」，代价是长上下文模型被
        /// 莫名其妙压到 32K（100MillionSeek 的 deepseek-v4.1-flash-free 就这么被砍了 30 倍）。
        /// 真实窗口事先查不到时按大值起跑，撞上限由错误文案学回来（<see cref="LearnedContextLimit"/>）。
        /// </summary>
        public const int DefaultContextLimit = 1_000_000;
        public const int KeepRecentMessages = 6;

        /// <summary>
        /// 尾部最多保留的估算 token。只按条数保留时，几条长消息就能吃掉整个窗口，
        /// 压缩换掉中间也降不下来（实测 20 轮 ctx 涨到 59k）；按 token 留尾巴才有得压。
        /// </summary>
        public const int KeepRecentTokens = 8000;

        /// <summary>上下文窗口对应的尾部预算：窗口小就少留点，至少 256；keepTokens 是账本给的上限。</summary>
        public static int TailTokenBudget(int contextLimit, int keepTokens = KeepRecentTokens)
            => contextLimit <= 0
                ? keepTokens
                : Math.Min(keepTokens, Math.Max(256, contextLimit / 4));

        public const string SummaryPrefix = "【此前对话摘要（系统自动压缩）】\n";

        /// <summary>服务端「上下文超限」错误的识别：各网关措辞不同，命中即触发压缩重试。</summary>
        private static readonly string[] ContextOverflowSignals =
        [
            "context length", "context_length", "context window", "context size", "context limit",
            "maximum context", "max context", "context overflow", "context exceeds",
            "too many tokens", "token limit exceeded", "exceeds the maximum number of tokens",
            "prompt is too long", "input is too long", "prompt too long",
            "reduce the length of the messages", "reduce your prompt", "reduce the input",
            "exceeds the available context", "maximum prompt length", "max seq len",
            "request too large", "payload too large",
            "上下文长度", "上下文窗口", "上下文超出", "上下文超限", "最大上下文",
            "输入过长", "提示词过长", "文本过长", "token 数量超过", "tokens 超过", "token 数超过"
        ];

        /// <summary>限流/额度类错误即便带 token 字样也不是上下文超限。</summary>
        private static readonly string[] NotOverflowSignals =
        [
            "rate limit", "too many requests", "quota", "429", "余额", "额度"
        ];

        public static bool IsContextOverflow(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            string lower = message.ToLowerInvariant();
            foreach (string noise in NotOverflowSignals)
                if (lower.Contains(noise, StringComparison.Ordinal)) return false;
            foreach (string signal in ContextOverflowSignals)
                if (lower.Contains(signal, StringComparison.Ordinal)) return true;
            return false;
        }

        public const string SummaryInstruction =
            "请把以下 agent 与用户的对话压缩为简洁中文摘要，保留：用户最初的目标用一句话原样保留" +
            "（中途改过要求就保留最新那一版）、已完成的工具操作及其结果" +
            "（尤其是操作过的文件路径、关键参数与数字）、未决事项与后续步骤。不要遗漏文件路径与数字。" +
            "只输出摘要正文，不要客套话。\n\n";

        public static int EstimateTokens(IEnumerable<LlmMessage> messages)
        {
            if (messages == null) return 0;
            int total = 0;
            foreach (var m in messages)
            {
                total += 4;
                total += EstimateTokens(m?.Content);
            }
            return total;
        }

        public static int EstimateTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            double t = 0;
            foreach (char c in text) t += IsCjk(c) ? 1.0 : 0.25;
            return (int)Math.Ceiling(t);
        }

        private static bool IsCjk(char c) =>
            (c >= 0x2E80 && c <= 0x9FFF)
            || (c >= 0xAC00 && c <= 0xD7AF)
            || (c >= 0xF900 && c <= 0xFAFF)
            || (c >= 0xFF00 && c <= 0xFFEF);

        /// <summary>
        /// 把消息序列切分为 头部(system)/中部(可压缩)/尾部(最近保留)。
        /// 尾部起点不落在 tool-result 消息上，避免拆散 assistant(tool-call)+user(tool-result) 对。
        /// </summary>
        public static (List<LlmMessage> head, List<LlmMessage> middle, List<LlmMessage> tail) SplitForCompression(
            IReadOnlyList<LlmMessage> messages, int keepRecent, int keepTokens = 0)
        {
            var head = new List<LlmMessage>();
            int i = 0;
            while (i < messages.Count && string.Equals(messages[i].Role, "system", StringComparison.OrdinalIgnoreCase))
                head.Add(messages[i++]);
            var rest = messages.Skip(i).ToList();
            int keep = Math.Max(1, keepRecent);
            if (rest.Count <= keep) return (head, new List<LlmMessage>(), rest);

            // 从末尾往前留：先按条数，再按 token 预算；最后一条无论多大都留下（否则没有上下文）
            int start = rest.Count;
            int tokens = 0;
            while (start > 0 && rest.Count - start < keep)
            {
                int next = EstimateTokens(rest[start - 1].Content) + 4;
                if (rest.Count - start > 0 && keepTokens > 0 && tokens + next > keepTokens) break;
                tokens += next;
                start--;
            }

            // 预算超支回溯：已装下的尾部可能仍超预算（最近几条全是巨型 tool-result 时，
            // 实测 33k 的尾巴把窗口占满，压缩换掉中间也降不下来，每轮空转打一次模型摘要）。
            // 超出部分放回 middle 交给摘要，让尾部真正受 token 预算约束；至少留 1 条（否则没有上下文）。
            if (keepTokens > 0)
            {
                while (start > 0 && rest.Count - start > 1 && tokens > keepTokens)
                {
                    tokens -= EstimateTokens(rest[start].Content) + 4;
                    start++;
                }
            }

            if (start == rest.Count) start = rest.Count - 1;
            while (start > 0 && IsToolResult(rest[start])) start--;
            var tail = rest.Skip(start).ToList();
            var middle = rest.Take(start).ToList();
            return (head, middle, tail);
        }

        public static bool IsToolResult(LlmMessage m)
            => m?.Content != null && m.Content.StartsWith("tool-result:", StringComparison.Ordinal);

        public const string OmittedPrefix = "【较早的对话已省略：上游卡在压缩超长上下文，重试时只保留最近的内容】\n";
        public const string CompactionPrefix = "【较早的对话已由上游压缩，摘要如下】\n";

        /// <summary>
        /// 用上游压好的摘要替换中间段：system 头 + 摘要（user）+ 最近尾部。
        /// 比整段丢弃多留信息，也不必再调一次模型写摘要（那次调用同样可能卡住）。
        /// 没有摘要或没有可压缩的中间段返回 null。
        /// </summary>
        public static List<LlmMessage> FromCompaction(
            IReadOnlyList<LlmMessage> messages, string summary, int keepRecent, int keepTokens = 0)
        {
            if (string.IsNullOrWhiteSpace(summary)) return null;
            var (head, middle, tail) = SplitForCompression(messages, keepRecent, keepTokens);
            if (middle.Count == 0) return null;
            var rebuilt = new List<LlmMessage>(head) { new("user", CompactionPrefix + summary.Trim()) };
            rebuilt.AddRange(tail);
            return rebuilt;
        }

        /// <summary>
        /// 不调模型的确定性压缩：system 头 + 最近保留的尾部，中间整段丢掉（并留一行说明）。
        /// 用于「上游卡在压超长上下文、写摘要也多半会卡」的场合；没有可丢的中间段返回 null。
        /// </summary>
        public static List<LlmMessage> DropMiddle(
            IReadOnlyList<LlmMessage> messages, int keepRecent, int keepTokens = 0)
        {
            var (head, middle, tail) = SplitForCompression(messages, keepRecent, keepTokens);
            if (middle.Count == 0) return null;
            var rebuilt = new List<LlmMessage>(head) { new("user", OmittedPrefix) };
            rebuilt.AddRange(tail);
            return rebuilt;
        }

        /// <summary>
        /// 压缩后历史里的摘要正文（去掉前缀）；确定性丢弃中间段（没有摘要）时返回空。
        /// 宿主用它在折叠区里展示「模型现在还记得什么」。
        /// </summary>
        public static string SummaryOf(IReadOnlyList<LlmMessage> compacted)
        {
            if (compacted == null) return "";
            foreach (var message in compacted)
            {
                string text = message?.Content;
                if (string.IsNullOrEmpty(text)) continue;
                if (text.StartsWith(SummaryPrefix, StringComparison.Ordinal)) return text[SummaryPrefix.Length..].Trim();
                if (text.StartsWith(CompactionPrefix, StringComparison.Ordinal)) return text[CompactionPrefix.Length..].Trim();
            }
            return "";
        }

        public static string RenderForSummary(IEnumerable<LlmMessage> messages)
        {
            var sb = new StringBuilder();
            foreach (var m in messages)
            {
                sb.Append('[').Append(m.Role).Append("] ");
                sb.AppendLine(m.Content);
            }
            return sb.ToString();
        }
    }
}
