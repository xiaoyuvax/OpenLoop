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

            // 从末尾往前按「配对单元」留：assistant(tool-call)+user(tool-result) 是一个整体，
            // 拆开会让模型看到只有调用没有结果（或反过来）的残对。一趟累加、超预算即停——
            // 预算回溯与配对对齐合并在同一趟里，不再互相打架（早先先按预算回溯、再把
            // 巨型 tool-result 的配对整体拉回窗口，尾部被重新撑到 33k、每轮空转打摘要）。
            // 至少保留 1 个单元（否则没有上下文）。
            int start = rest.Count;
            int tokens = 0;
            while (start > 0 && rest.Count - start < keep)
            {
                // 当前单元：从末尾往前数，若倒数第二条是 tool-call、末条是它的 tool-result，整体算一个单元；
                // 否则末条（assistant 普通回复 / 孤立的 tool-result / 普通 user）自己算一个单元。
                int unitStart = start - 1;
                if (unitStart > 0 && IsToolResult(rest[start - 1])
                    && rest[unitStart - 1]?.Content != null
                    && rest[unitStart - 1].Content.StartsWith("tool-call:", StringComparison.Ordinal))
                {
                    unitStart--;
                }

                int unitTokens = EstimateTokens(rest[unitStart].Content) + 4;
                for (int k = unitStart + 1; k < start; k++)
                    unitTokens += EstimateTokens(rest[k].Content) + 4;

                // 已装下 1 个单元后，再加就超预算 → 停在这里（把当前单元留作最后一个）；
                // 单条消息本身巨大也整体留下（不允许从中间劈开），预算只在单元边界上生效。
                if (rest.Count - start > 0 && keepTokens > 0 && tokens + unitTokens > keepTokens)
                    break;

                tokens += unitTokens;
                start = unitStart;
            }

            // 尾部起点永远落在「单元的头部」上（tool-call 或普通消息），不再可能指向 tool-result：
            // 配对在累加时已整体计入，这里不需要也不能再回退。
            var tail = rest.Skip(start).ToList();
            var middle = rest.Take(start).ToList();
            return (head, middle, tail);
        }

        public static bool IsToolResult(LlmMessage m)
            => m?.Content != null && m.Content.StartsWith("tool-result:", StringComparison.Ordinal);

        public const string OmittedPrefix =
            "【较早的对话已省略：上游卡在压缩超长上下文，重试时只保留最近的内容】\n" +
            "（本会话完整轮次仍在本地：用 ReadSession(session=\"self\") 读回原任务与已做的改动，不要用 git 历史猜任务）\n";
        // 摘要正文要原样进界面的折叠区，所以这里只放标记、不掺指引：指引在 PromptTemplate 的任务流程一节。
        public const string CompactionPrefix = "【较早的对话已由上游压缩，摘要如下】\n";

        /// <summary>
        /// 上游压缩没压完（没有摘要）、中段被确定性丢弃时宿主追加给模型的一条提示：
        /// 不然模型只剩一句「较早的对话已省略」，容易去翻 git 历史、串到别的任务上。
        /// </summary>
        public const string HistoryOmittedHint =
            "（系统提示）本轮上下文超过上游窗口，较早的对话已被丢弃，上游没有给出压缩摘要。" +
            "本会话的完整轮次仍保存在本地：先用 ReadSession(session=\"self\") 读回原任务、已做的改动与未完成事项，再继续。" +
            "不要用 git 历史或工作树里的改动去猜任务。";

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
