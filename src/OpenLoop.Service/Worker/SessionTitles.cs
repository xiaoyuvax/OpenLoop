using System.Globalization;
using System.Text;
using OpenLoop.Core.Messages;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 会话标题的生成：提示词、输入拼装、清洗与一次模型调用只在这里一份，
    /// Worker 与 Loop、WinForms 与 Web 都调它，别在界面里再抄一套。
    /// </summary>
    public static class SessionTitles
    {
        /// <summary>
        /// 标题模型只吐标题本身：12 个汉字以内，不带引号与解释。
        /// 「继续」「进行中」「已定位」这类状态词不是标题（实测生成过「持续进行中」这种）：
        /// 要求说明具体主题，否则用户还是认不出这是哪个会话。
        /// </summary>
        public const string Prompt = "你给对话起标题。只输出标题本身：不超过 12 个汉字，不加引号、不加句号、不解释。" +
                                     "标题要说明这段对话在做什么具体的事；不要用「继续」「进行中」「已定位」「处理中」这类状态词。";

        /// <summary>参与总结的轮数上限与每段截断长度：够判断主题即可，别把整段历史送进去。</summary>
        public const int MaxTurns = 4;
        public const int MaxChars = 300;

        /// <summary>清洗后的标题长度上限（汉字）。</summary>
        public const int MaxLength = 20;

        /// <summary>
        /// 每个会话最多自动试几次：失败（免费额度耗尽、429、上游报错）是一次性的，
        /// 只在首轮试一次就放弃，会话就永远停在占位标题上；也不能每轮都打一次模型。
        /// </summary>
        public const int MaxAttempts = 3;

        /// <summary>
        /// 给标题模型的输入：首轮 + 最近几轮问答，正文截断。
        /// 首轮是整段会话的主题锚点：只取最近几轮时，补标题那次撞上中间一句短消息（「继续」「按钮宽度不够」），
        /// 标题就只概括那句话（实测「chatflow在resize」这类）。
        /// </summary>
        public static string Input(IReadOnlyList<(string User, string Assistant)> turns)
        {
            if (turns == null || turns.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var (user, assistant) in Pick(turns))
            {
                if (user == null) continue;
                sb.Append("用户：").AppendLine(Clip(user));
                sb.Append("助手：").AppendLine(Clip(assistant));
            }
            return sb.ToString();
        }

        /// <summary>首轮 + 末 MaxTurns-1 轮（不足 MaxTurns 时全部）；首轮已含在末段时不重复。</summary>
        private static IEnumerable<(string User, string Assistant)> Pick(IReadOnlyList<(string User, string Assistant)> turns)
        {
            if (turns.Count <= MaxTurns) return turns;
            var picked = new List<(string User, string Assistant)>(MaxTurns) { turns[0] };
            picked.AddRange(turns.Skip(turns.Count - (MaxTurns - 1)));
            return picked;
        }

        private static string Clip(string text)
            => string.IsNullOrEmpty(text) || text.Length <= MaxChars ? text ?? "" : text[..MaxChars] + "…";

        /// <summary>
        /// 截到标题长度上限：优先切在标点/空格后（半句也比半截标识符像标题），
        /// 但只在切掉的尾巴很短时才让位给标点（否则「对 Loop 表现不满：标题自动总结失效」
        /// 会被砍成「对 Loop 表现不满」）；再退到英文词边界。实测兜底标题落成
        /// 「用户在「记忆账本」里选择了这些源码类 f」。
        /// </summary>
        private static string ClipTitle(string line)
        {
            if (string.IsNullOrEmpty(line) || line.Length <= MaxLength) return line ?? "";
            for (int i = MaxLength - 1; i >= MaxLength - 6; i--)
                if (ClauseBreaks.Contains(line[i])) return Balance(line[..i].TrimEnd());
            int cut = MaxLength;
            while (cut > 0 && IsWordChar(line[cut - 1])) cut--;
            return Balance((cut > 0 ? line[..cut] : line[..MaxLength]).TrimEnd());
        }

        /// <summary>
        /// 截断后括号/引号未闭合（「对 Loop 表现不满（会话「对」）就退回最外层未闭合的开括号之前，
        /// 别把半截嵌套引号留在标题里（F-28514200）。
        /// </summary>
        private static string Balance(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var stack = new List<(char Open, int At)>();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (OpenOf(c)) stack.Add((c, i));
                else if (CloseOf(c, out char open))
                {
                    if (stack.Count > 0 && stack[^1].Open == open) stack.RemoveAt(stack.Count - 1);
                    else if (stack.Count > 0) return text[..stack[0].At].TrimEnd();
                }
            }
            if (stack.Count == 0) return text;
            string head = text[..stack[0].At].TrimEnd();
            return head.Length > 0 ? head : text;
        }

        private static bool OpenOf(char c) => c is '（' or '「' or '“' or '‘' or '(' or '[';

        private static bool CloseOf(char c, out char open)
        {
            open = c switch
            {
                '）' or ')' => c == '）' ? '（' : '(',
                '」' => '「',
                '”' => '“',
                '’' => '‘',
                ']' => '[',
                _ => '\0'
            };
            return open != '\0';
        }

        private const string ClauseBreaks = "，、；：,;:。 ";

        private static bool IsWordChar(char c)
            => c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-');

        /// <summary>
        /// 只认像正文的第一行：协议行（[system] 之类标签、tool-call 样板、原生调用的 JSON）不是标题候选。
        /// 实测有过标题落成 `{"tool":"Shell","arg…` 的会话。
        /// </summary>
        public static string Clean(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string line = raw.Replace("\r", "\n").Split('\n').Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0 && !LooksProtocol(l)) ?? "";
            line = line.Trim('"', '\'', '“', '”', '‘', '’', '「', '」', '#', '*', ' ');
            line = line.TrimEnd('。', '.', '：', ':');
            return ClipTitle(line);
        }

        /// <summary>状态词不是标题（实测生成过「持续进行中」「无法继续处理」这类）：判成没生成，走兜底。</summary>
        private static readonly string[] StatusWords =
        [
            "继续", "持续进行中", "进行中", "处理中", "无法继续处理", "继续请求已中止",
            "已定位", "已定位待改", "继续处理", "待处理", "已停止", "处理完成"
        ];

        /// <summary>这一行像不像可用的标题（状态词、空串都不算）。</summary>
        public static bool Usable(string title)
            => !string.IsNullOrWhiteSpace(title)
               && !StatusWords.Any(w => string.Equals(title.Trim(), w, StringComparison.Ordinal));

        /// <summary>协议行：方括号标签、tool-call 样板、原生工具调用的 JSON 片段。</summary>
        private static bool LooksProtocol(string line)
            => line.StartsWith("[") || line.StartsWith("tool-call:", StringComparison.OrdinalIgnoreCase)
               || line.StartsWith("tool-result:", StringComparison.OrdinalIgnoreCase)
               || line.StartsWith("{") || line.StartsWith("```");

        /// <summary>调一次标题模型：渠道与聊天一致（会话换模型时标题也能跟着换）；空串 = 这次没生成。</summary>
        public static async Task<string> AskAsync(AppSettings settings, string workspace, string model,
            IReadOnlyList<(string User, string Assistant)> turns, CancellationToken ct = default)
        {
            if (settings == null || string.IsNullOrWhiteSpace(model) || turns == null || turns.Count == 0) return "";
            string input = Input(turns);
            if (input.Length == 0) return "";
            var (baseUrl, _) = settings.EndpointFor(model);
            if (baseUrl?.Trim().Length == 0 && !DshAcpHub.IsAcp(settings, model)) return "";
            // 免费模型必须保留原生工具表才过得去 OpenCode Zen 的门禁（deny 会被判成 free-limit），
            // 标题却只要一行字：真去调工具会被拒、正文为空，补一句「别调工具」再试一次。
            // shortcut: 模型若坚持调工具，标题仍会拿空串；等上游放宽门禁再改回 keepTools: false。
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var messages = new List<LlmMessage>
                {
                    new("system", Prompt),
                    new("user", attempt == 0 ? input : input + "\n\n只输出标题，不要调用任何工具。")
                };
                var completion = await Reasoners.Create(settings, model, "", workspace)
                    .CompleteAsync(messages, ct);
                string title = Clean(completion?.Content);
                if (Usable(title)) return title;
            }
            return "";
        }

        /// <summary>
        /// 占位标题（建会话时写的「反馈 15:19」「转交 09:05」「分叉 11:20」）：自动总结可以覆盖它。
        /// 与壳的 LoopIndex.LooksSeeded 同一判据（短前缀 + 空格 + 时:分），别在两处各写一套。
        /// </summary>
        public static bool IsPlaceholder(string title)
            => !string.IsNullOrWhiteSpace(title) && title.Length > 6 && title[^6] == ' '
               && DateTime.TryParseExact(title[^5..], "HH:mm", CultureInfo.InvariantCulture,
                   DateTimeStyles.None, out _);

        /// <summary>
        /// 这个标题还要不要重新生成：空标题、建会话时的占位（「反馈 15:19」「转交 09:05」）、
        /// 以及状态词（「持续进行中」「无法继续处理」——旧提示词生成过这种，看着有标题其实认不出是哪个会话）。
        /// 调用方一律用它判「已有标题」，不要各自拼 <see cref="IsPlaceholder"/> + 空串判据：
        /// 状态词那类当初只在生成时被 <see cref="Usable"/> 挡掉，写进账本以后就再没有回头重试的口子。
        /// </summary>
        public static bool NeedsTitle(string title)
            => string.IsNullOrWhiteSpace(title) || IsPlaceholder(title) || !Usable(title);

        /// <summary>
        /// 模型没给出标题时的兜底：用第一条用户消息的第一行当标题。
        /// 单轮会话（/complain 的用户反馈、账本派单）没有下一轮可重试，没有兜底就永远停在「反馈 15:19」。
        /// </summary>
        public static string Fallback(IReadOnlyList<(string User, string Assistant)> turns)
        {
            if (turns == null) return "";
            foreach (var (user, _) in turns)
            {
                if (string.IsNullOrWhiteSpace(user)) continue;
                // 消息前面的宿主说明块（「[目标编辑面] 用户正看着左栏…」）不是用户的需求：
                // 有用户正文时只取正文，只有说明块时取它的抬头；落成「用户正看着左栏「README.」等于没标题
                string text = Topic(user);
                if (text.Length == 0) continue;
                foreach (string raw in text.Replace("\r", "\n").Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    // 宿主拼的首条消息常带一个方括号标签（「[用户反馈] …」「[system] …」）：
                    // 标签本身不是主题，去掉再看剩下的像不像正文
                    if (line.StartsWith("["))
                    {
                        int close = line.IndexOf(']');
                        if (close > 0) line = line[(close + 1)..].Trim();
                    }
                    if (line.Length == 0 || LooksProtocol(line)) continue;
                    line = line.Trim('"', '\'', '“', '”', '‘', '’', '「', '」', '#', '*', ' ');
                    line = line.TrimEnd('。', '.', '：', ':');
                    if (!Usable(line)) continue;   // 「继续」「已定位」这类状态词不是标题：看下一行
                    return ClipTitle(line);
                }
            }
            return "";
        }

        /// <summary>
        /// 一条用户消息的「主题文本」：去掉前面挂的宿主说明块（技能展开、TCF 提示）只留用户正文；
        /// 只有说明块时取抬头前的主题名（「改进此页（关于）」）。空串 = 这条不该拿去起标题
        /// （整条都是协议/宿主说明，没有可概括的内容）。
        /// </summary>
        public static string Topic(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var (host, body) = OpenLoop.Core.Agent.HostPrompt.Split(text);
            if (host.Length > 0) return body.Length > 0 ? body : OpenLoop.Core.Agent.HostPrompt.Headline(host);
            // 以说明块开头但没有空行分界（只有说明块）：取抬头，没有抬头就不算内容
            if (OpenLoop.Core.Agent.HostPrompt.IsHostLed(text))
                return OpenLoop.Core.Agent.HostPrompt.Headline(text);
            // 「改进此页（关于）：请定位…」这类宿主提示的抬头才是主题，后面整段说明不是
            return OpenLoop.Core.Agent.HostPrompt.Headline(text) is { Length: > 0 } head
                   && text.StartsWith("改进此页", StringComparison.Ordinal) ? head : text;
        }

        /// <summary>
        /// 参与总结的问答对。宿主提示轮（/complain 的用户反馈、账本派单、环境自足提示）也是这段对话的
        /// 内容：这类会话常常只有一轮提示、没有普通用户轮，按「只取普通轮」筛就永远没有可总结的输入。
        /// 有普通轮次时仍只取普通轮次，别让宿主提示把主题带偏。
        /// </summary>
        public static List<(string User, string Assistant)> Dialog(
            IEnumerable<(string User, string Assistant, bool Notice)> turns)
        {
            var all = (turns ?? []).Where(t => !string.IsNullOrWhiteSpace(t.User)).ToList();
            var real = all.Where(t => !t.Notice).ToList();
            var picked = (real.Count > 0 ? real : all)
                .Select(t => (User: Topic(t.User),
                    Assistant: ServerNotice.IsNotice(t.Assistant) ? "" : t.Assistant ?? ""))
                // 消息前面挂的宿主说明块（「[目标编辑面] 用户正看着左栏…」「使用技能「…」」）不是用户说的话：
                // 有用户正文就只取正文，只有说明块时取它的抬头（「改进此页（关于）」）；都没有就不算内容
                .Where(t => t.User.Length > 0)
                .ToList();
            // 有普通轮次时首轮的宿主提示（「改进此页（生图模型…）」这类）不进用户轮，
            // 但它交代了整段会话是从哪个页面起的：留着当主题背景，否则标题只跟着中间那句短话走
            if (real.Count > 0 && all[0].Notice && Topic(all[0].User) is { Length: > 0 } lead
                && lead.StartsWith("改进此页", StringComparison.Ordinal))
            {
                string head = lead;
                int colon = lead.IndexOf('：');
                if (colon < 0) colon = lead.IndexOf(':');
                if (colon > 0) head = lead[..colon].Trim();
                if (picked.All(t => !string.Equals(t.User, head, StringComparison.Ordinal)))
                    picked.Insert(0, (head, ""));
            }
            return picked;
        }

        /// <summary>
        /// 轮次收尾后自动起标题并写回：Web / Puppet 建的会话没有壳，标题只能在这里生成。
        /// 已有标题（含用户手动改的）不动。写回方式由调用方给（A 写 chats 索引、I 写 loops.json）。
        /// <paramref name="attemptsLeft"/> = 这次最多还能试几次（调用方按 <see cref="MaxAttempts"/> 记账）：
        /// 失败（429、免费额度耗尽）多是瞬时的，但单轮会话（/complain 的用户反馈、账本派单）
        /// 没有下一轮可重试——所以在这里按退避自己再试，用尽后用首条需求兜底，
        /// 不能把标题永远留在「反馈 15:19」上。返回 true = 真的发起了调用。
        /// </summary>
        public static bool TryAuto(AppSettings settings, string workspace, string model,
            IReadOnlyList<(string User, string Assistant)> turns, Func<bool> hasTitle, Action<string> apply,
            int attemptsLeft = 1, bool force = false)
        {
            if (turns == null || turns.Count == 0 || (!force && hasTitle())) return false;
            int budget = Math.Clamp(attemptsLeft, 1, MaxAttempts);
            _ = Task.Run(async () =>
            {
                for (int attempt = 0; attempt < budget; attempt++)
                {
                    if (!force && hasTitle()) return;   // 这期间用户手动改了标题：别再覆盖
                    if (attempt > 0)
                    {
                        try { await Task.Delay(RetryDelay(attempt)).ConfigureAwait(false); }
                        catch (Exception) { return; }
                    }
                    string title;
                    try
                    {
                        title = await AskAsync(settings, workspace, model, turns).ConfigureAwait(false);
                        if (title.Length == 0)
                            // 空返回也留痕：静默放弃只会让用户以为「自动总结没工作」又无从查起
                            AppLog.Warn($"自动生成标题：模型没有返回可用正文（第 {attempt + 1}/{budget} 次，模型 {model}）");
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn($"自动生成标题失败（第 {attempt + 1}/{budget} 次）：" + ex.Message);
                        title = "";
                    }
                    if (title.Length == 0) continue;
                    try { apply(title); }
                    catch (Exception ex) { AppLog.Warn("写入标题失败：" + ex.Message); }
                    return;
                }
                // 模型这条路上拿不到标题：用用户那句需求的第一行兜底，总比永远停在占位标题好
                string fallback = Fallback(turns);
                if (fallback.Length == 0 || (!force && hasTitle())) return;
                try { apply(fallback); }
                catch (Exception ex) { AppLog.Warn("写入兜底标题失败：" + ex.Message); }
            });
            return true;
        }

        /// <summary>重试间隔：限流/额度是分钟级的，等太短等于白打一次模型。</summary>
        private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromSeconds(attempt switch
        {
            1 => 20,
            2 => 60,
            _ => 180
        });
    }
}
