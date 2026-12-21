using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Tools;

namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// Agent 的便捷驱动：把任务交给状态机管线，直到模型给出最终答案或预算耗尽。
    /// 管线本身见 <see cref="AgentStateMachine"/> 与 <see cref="AgentPipeline"/>；
    /// 宿主也可以直接用 CreateMachine + StepAsync/Apply 逐步驱动。
    /// 不认识工作目录、模型、账本；这些都由构造方注入。
    /// </summary>
    public sealed class AgentLoop
    {
        private readonly ToolRegistry _tools;
        private readonly IReasoner _reasoner;
        private readonly AgentPolicy _policy;
        private readonly Action<AgentStepRecord> _onStep;
        private readonly Action<string, Dictionary<string, object>> _onToolStart;
        private readonly Func<string, bool> _confirmContinue;
        private readonly IReadOnlyList<SkillInfo> _skills;
        private readonly IReadOnlyList<IToolHook> _hooks;

        public AgentLoop(
            ToolRegistry tools,
            IReasoner reasoner,
            AgentPolicy policy = null,
            Action<AgentStepRecord> onStep = null,
            Action<string, Dictionary<string, object>> onToolStart = null,
            Func<string, bool> confirmContinue = null,
            IReadOnlyList<SkillInfo> skills = null,
            IReadOnlyList<IToolHook> hooks = null)
        {
            _tools = tools ?? throw new ArgumentNullException(nameof(tools));
            _reasoner = reasoner ?? throw new ArgumentNullException(nameof(reasoner));
            _policy = policy ?? new AgentPolicy();
            _onStep = onStep;
            _onToolStart = onToolStart;
            _confirmContinue = confirmContinue;
            _skills = skills;
            _hooks = hooks ?? [];
        }

        /// <param name="appendix">宿主追加的固定分节（如 Loop 的布局与路径）：模板改不掉，拼在提示词末尾。</param>
        public string BuildSystemPrompt(string role = null, IReadOnlyList<string> rules = null, string instructions = null, string workspace = null, string access = null, string template = null, string appendix = null)
        {
            string prompt = SystemPromptBuilder.Build(
                _tools.Tools, _policy.MaxSteps, role, rules, instructions, _skills, workspace, access,
                template ?? Store.PromptCatalog.ActiveTemplate(workspace),
                nativeTools: UsesNativeTools, policy: _policy);
            return string.IsNullOrWhiteSpace(appendix)
                ? prompt
                : prompt.TrimEnd() + "\n\n" + appendix.Trim() + "\n";
        }

        /// <summary>直连通道（OpenAI 兼容 JSON）走原生工具调用；其余通道（opencode、dsh、外部进程）仍是文本协议。</summary>
        internal bool UsesNativeTools => _reasoner is OpenAiCompatibleReasoner;

        /// <summary>
        /// 宿主收尾用：本轮实际消息的副本（成功、被停止、抛异常都一样）。
        /// 与 <see cref="LastMessages"/> 同一份来源，拷贝是因为宿主会改写它（压缩、整理历史）。
        /// </summary>
        public List<LlmMessage> MessageSnapshot()
            => LastMessages?.Select(m => new LlmMessage(m.Role, m.Content)).ToList();

        public AgentStateMachine CreateMachine() => new(AgentPipeline.Create());

        /// <summary>
        /// 最近一次 <see cref="RunAsync"/> 带过的完整消息列表（成功、被停止、抛异常都一样）。
        /// 被停/失败的轮次拿不到 <see cref="AgentRunResult"/>，宿主收尾时用它兜底 transcript：
        /// 不兜底的话下一轮只剩用户原话，前面查过什么全丢——换模型后新模型会把整件事重新调查一遍
        /// （2026-12-14 实测，Worker 与 Loop 各缺一次，现在只在这里做一份）。
        /// </summary>
        public IReadOnlyList<LlmMessage> LastMessages { get; private set; }

        public AgentState CreateState(IReadOnlyList<LlmMessage> history, string userMessage)
            => new(history, userMessage) { MaxSteps = _policy.MaxSteps };

        public AgentRunContext CreateContext(
            int contextLimit = 0,
            Func<bool> shouldStop = null,
            Action<string> onDelta = null,
            Action<string> onReasoning = null,
            Action onRestart = null,
            Action<IReadOnlyList<LlmMessage>, int> onRequest = null,
            Func<IReadOnlyList<LlmMessage>> inbox = null)
        {
            // 直连通道能声明工具表就走原生调用；网关不认 tools 时它会自己退回文本协议。
            // 放在这里而不是构造函数：同一个 reasoner 可能被不同 scope 的 loop 复用。
            if (_reasoner is OpenAiCompatibleReasoner direct) direct.Tools = _tools.Tools;
            return new()
            {
                Tools = _tools,
                Reasoner = _reasoner,
                Policy = _policy,
                ContextLimit = contextLimit,
                OutputTokenBudget = _policy.OutputTokenBudgetFor(contextLimit),
                ShouldStop = shouldStop,
                OnDelta = onDelta,
                OnReasoning = onReasoning,
                OnRestart = onRestart,
                OnStep = _onStep,
                OnToolStart = _onToolStart,
                Hooks = _hooks,
                OnRequest = onRequest,
                ConfirmContinue = _confirmContinue,
                Inbox = inbox,
                PromptByteLimit = _reasoner is OpenLoop.Core.OpenCode.OpenCodeReasoner { FreeTier: true }
                    ? OpenLoop.Core.OpenCode.OpenCodeFree.PromptByteLimit
                    : 0
            };
        }

        /// <summary>
        /// 执行一次完整任务。history 为既有对话（不含本次用户消息），userMessage 为本次请求。
        /// contextLimit &gt; 0 时，每轮补全前估算占用，超阈值即压缩较早消息（system 不动）。
        /// shouldStop = 软停止：只在下一轮模型调用前检查，进行中的工具调用不被打断。
        /// </summary>
        /// <param name="onDelta">正文流式增量（null 时不走流式通道）。</param>
        /// <param name="onReasoning">推理通道流式增量，供宿主实时显示思考内容。</param>
        /// <param name="onRestart">流式断流整轮重发前调用，供宿主清掉半截输出。</param>
        /// <param name="inbox">运行中由宿主插入的消息（后台回调等）：每个 step 边界取一次，非空就追加给模型继续本轮。</param>
        public async Task<AgentRunResult> RunAsync(
            IReadOnlyList<LlmMessage> history, string userMessage,
            CancellationToken ct = default, int contextLimit = 0, Func<bool> shouldStop = null,
            Action<string> onDelta = null, Action<string> onReasoning = null, Action onRestart = null,
            Action<IReadOnlyList<LlmMessage>, int> onRequest = null,
            Func<IReadOnlyList<LlmMessage>> inbox = null)
        {
            var state = CreateState(history, userMessage);
            var context = CreateContext(contextLimit, shouldStop, onDelta, onReasoning, onRestart, onRequest, inbox);
            try
            {
                var result = await CreateMachine().RunAsync(state, context, ct);
                result.Transcript = state.Messages;
                return result;
            }
            finally
            {
                // 停止/异常时 result.Transcript 根本拿不到（异常在状态机里抛出），
                // 但 state.Messages 里已经攒着这一轮真正发出去与收回来的全部内容：
                // 交给宿主兜底，别让下一轮把整件事当新对话重来一遍。
                LastMessages = state.Messages;
            }
        }

        internal static string BudgetText(AgentState state)
            => $"已达单次任务步数上限（{state.MaxSteps} 步"
               + (state.BudgetExtensions > 0 ? $"，已自动追加 {state.BudgetExtensions} 次" : "")
               + "）。已执行的步骤：\n"
               + string.Join("\n", state.Result.Steps.Select(s =>
                   $"{s.Index}. {s.Tool}({s.ArgsSummary}) → {(s.Ok ? "成功" : "失败")}"));

        /// <summary>承诺话术只扫结尾这一段：正文里的「当前正在运行的…」这类描述性用词不算承诺。</summary>
        /// <summary>输出 token 预算耗尽：把已跑的进度交回宿主，用户看得见发生了什么。</summary>
        internal static string OutputBudgetText(AgentState state, int budget)
            => $"已达单次任务输出 token 预算（{budget} 输出 token）。已执行的步骤：\n"
               + string.Join("\n", state.Result.Steps.Select(s =>
                   $"{s.Index}. {s.Tool}({s.ArgsSummary}) → {(s.Ok ? "成功" : "失败")}"));

        private const int ActionPromiseWindow = 300;

        private static readonly string[] ActionPromiseSignals =
        [
            "请稍候", "稍等", "马上", "即将", "稍后",
            "收到", "我将", "我会", "我来", "接下来", "下面我", "现在我",
            "开始处理", "继续编辑", "重改", "重出",
            "先查", "查一下", "查查",
            "我继续", "我接着", "然后我", "下一步我", "让我继续",
            "继续检查", "继续查看", "继续读取", "继续分析", "继续了解", "继续处理",
            "再看看", "再看一下", "进一步"
        ];

        /// <summary>
        /// 「要做但还没做」的意图：意图词 + 动作动词（允许中间夹「再/继续/进一步」等）。
        /// 固定词表容易漏（例如「让我继续检查其他文件」），所以补一条句式规则。
        /// 英文动词表要够宽：只有 continue/check/read 时，「Let me get…」「let me re-read…」会漏网，
        /// 模型随后就被当成最终答案收尾。收尾动作类动词（reply/give/summarize 等）也常见：
        /// 「Let me reply.」是 I-510490b7 实测的漏网案例，模型写完这句就停、用户看到静默停止。
        /// </summary>
        private static readonly Regex ActionPromiseRegex = new(
            @"(?:(?:让我|我先|我将|我会|我来|我继续|我接着|然后我|接下来我?|下一步我?|现在我|下面我)\s*(?:再|继续|进一步|去|先|马上)?\s*(?:检查|查看|读取|读|浏览|分析|阅读|搜索|查找|查|运行|执行|跑|修改|编辑|更新|改|生成|整理|确认|核对|了解|处理|进入|开始|着手|同步|构建|编译|测试|验证|提交|写入)|(?:现在|接下来|下一步)\s*(?:再|继续|进一步|去|先|马上)?\s*(?:检查|查看|读取|读|浏览|分析|阅读|搜索|查找|运行|执行|跑|修改|编辑|更新|改|生成|整理|确认|核对|了解|处理|进入|开始|着手|同步|构建|编译|测试|验证|提交|写入)(?!(?:已|都|均|基本|全部|也)*\s*(?:通过|完成|结束|正常|成功|失败))|(?:let me|i'?ll|i will|i'?m going to)\s+(?:continue|check|look|read|re-?read|examine|review|inspect|analyze|search|run|execute|update|modify|edit|get|fetch|retrieve|open|verify|write|apply|fix|patch|reply|answer|report|give|provide|summarize|conclude|finish|wrap))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static bool LooksLikeActionPromise(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return false;
            string tail = content.TrimEnd();
            if (tail.Length > ActionPromiseWindow) tail = tail[^ActionPromiseWindow..];
            if (ActionPromiseRegex.IsMatch(tail)) return true;
            foreach (string signal in ActionPromiseSignals)
                if (tail.Contains(signal, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (char c in new[] { '，', ':', '：', ',', '、', '；' })
                if (tail.EndsWith(c)) return true;
            return false;
        }

        /// <summary>最终回答的结束标记：模型显式声明已收尾，判定不再依赖正文措辞。</summary>
        internal const string FinalMarker = "[final]";

        /// <summary>单独一行的收尾标记（模型会把它放在开头、末尾或两处都放）。</summary>
        internal static readonly System.Text.RegularExpressions.Regex FinalMarkerLineRegex =
            new(@"^[ \t]*\[final\][ \t]*\r?\n?", System.Text.RegularExpressions.RegexOptions.Compiled
                | System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.Multiline);

        internal static bool HasFinalMarker(string content)
            => !string.IsNullOrEmpty(content)
               && (content.TrimStart().StartsWith(FinalMarker, StringComparison.OrdinalIgnoreCase)
                   || content.TrimEnd().EndsWith(FinalMarker, StringComparison.OrdinalIgnoreCase)
                   || FinalMarkerLineRegex.IsMatch(content));

        /// <summary>去掉收尾标记：紧贴正文开头、单独一行、以及末尾的写法都算协议。</summary>
        internal static string StripFinalMarker(string content)
        {
            if (string.IsNullOrEmpty(content)) return content;
            string text = content.TrimStart();
            if (text.StartsWith(FinalMarker, StringComparison.OrdinalIgnoreCase))
                text = text[FinalMarker.Length..].TrimStart();
            text = FinalMarkerLineRegex.Replace(text, "");
            string trimmed = text.TrimEnd();
            if (trimmed.EndsWith(FinalMarker, StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^FinalMarker.Length];
            return trimmed.Trim();
        }

        /// <summary>模型把收尾标记写成自造变体（如 [failed]/[done]）：结尾是单个方括号词但不是 [final]。</summary>
        internal static readonly System.Text.RegularExpressions.Regex FinalMarkerImpostorRegex =
            new(@"\[(?<tag>[A-Za-z][A-Za-z_\-]{0,15})\]\s*$",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        internal static bool HasFinalMarkerImpostor(string content)
            => !HasFinalMarker(content) && FinalMarkerImpostorRegex.IsMatch(content?.TrimEnd() ?? "");

        /// <summary>输出被上限截断（OpenAI 用 length，Anthropic 用 max_tokens）：这类坏 JSON 是缺尾巴，不是写坏。</summary>
        internal static bool IsLengthFinish(string finishReason)
            => string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase)
               || string.Equals(finishReason, "max_tokens", StringComparison.OrdinalIgnoreCase);

        private static readonly string[] CompletionClaimSignals =
        [
            "已生成", "已保存", "已打开", "已创建", "已删除", "已移动", "已重命名", "已提交", "已写入", "已修改",
            "生成成功", "保存成功", "打开成功", "已重新生成", "已重新打开",
            "successfully generated", "successfully saved", "successfully created", "has been saved", "has been generated"
        ];

        internal static bool LooksLikeCompletionClaim(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return false;
            foreach (string signal in CompletionClaimSignals)
                if (content.Contains(signal, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static string SummarizeArgs(Dictionary<string, object> args)
        {
            if (args == null || args.Count == 0) return "";
            // 每个参数名与 "=" 都保留；只压缩过长/多行的值——值里带换行会把「(…)」撑成多行，括号看着就断了
            return string.Join(", ", args.Select(kv =>
                $"{kv.Key}={OneLine(Elide(kv.Value?.ToString() ?? "null", 40))}"));
        }

        /// <summary>把参数值压成一行（连续空白折成一个空格）：工具行是一行文本，换行/制表符会破坏括号外形。</summary>
        private static string OneLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            bool gap = false;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c)) { gap = true; continue; }
                if (gap && sb.Length > 0) sb.Append(' ');
                gap = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        internal static string SignatureOf(string tool, Dictionary<string, object> args)
        {
            if (args == null || args.Count == 0) return tool;
            var sb = new StringBuilder(tool);
            sb.Append('\u0001');
            foreach (var kv in args.OrderBy(k => k.Key, StringComparer.Ordinal))
                sb.Append(kv.Key).Append('=').Append(kv.Value?.ToString() ?? "null").Append('\u0002');
            return sb.ToString();
        }

        internal static string FormatArgsDetailed(Dictionary<string, object> args)
        {
            if (args == null || args.Count == 0) return "";
            var parts = new List<string>();
            foreach (var kv in args)
            {
                string v = kv.Value switch
                {
                    null => "null",
                    JsonElement je => je.ValueKind == JsonValueKind.Object
                        ? MapKeys(je.EnumerateObject().Select(p => p.Name), je.EnumerateObject().Count())
                        : Elide(je.ToString(), 400),
                    System.Collections.IDictionary d => MapKeys(d.Keys.Cast<object>().Select(k => k?.ToString() ?? ""), d.Count),
                    string s => Elide(s, 400),
                    _ => Elide(kv.Value.ToString(), 400)
                };
                parts.Add($"{kv.Key}={v}");
            }
            return string.Join(", ", parts);
        }

        /// <summary>浮层查看用的完整参数文本上限（单步）：写文件正文这类超长入参不值得留在内存与对话文件里。</summary>
        public const int DetailMaxChars = 4000;

        /// <summary>
        /// 完整参数文本（点开 gutter 图标看原文用）：值不省略、换行原样保留，一条入参一行。
        /// 与 <see cref="FormatArgsDetailed"/>（摘要，值压到 400 字符）分工不同，别互相替代。
        /// </summary>
        internal static string FormatArgsFull(Dictionary<string, object> args)
        {
            if (args == null || args.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var kv in args)
            {
                if (sb.Length > 0) sb.Append('\n');
                string value = kv.Value switch
                {
                    null => "null",
                    JsonElement je => je.ValueKind switch
                    {
                        JsonValueKind.String => je.GetString() ?? "",
                        JsonValueKind.Object or JsonValueKind.Array => je.GetRawText(),
                        _ => je.ToString()
                    },
                    string s => s,
                    System.Collections.IDictionary d => string.Join(", ",
                        d.Keys.Cast<object>().Select(k => k?.ToString() ?? "")),
                    _ => kv.Value.ToString()
                };
                sb.Append(kv.Key).Append(": ").Append(value);
            }
            return Truncate(sb.ToString(), DetailMaxChars);
        }

        private static string MapKeys(IEnumerable<string> keys, int total)
        {
            var names = keys.Where(k => !string.IsNullOrEmpty(k)).Take(5).ToList();
            if (names.Count == 0) return $"{{共 {total} 项}}";
            string s = string.Join(", ", names);
            return total > names.Count ? $"{{{s}, …共 {total} 项}}" : $"{{{s}}}";
        }

        private static readonly string[] NonParameterErrors =
        [
            "401", "403", "unauthorized", "forbidden", "api key", "apikey", "密钥",
            "quota", "rate limit", "429", "insufficient", "余额", "额度",
            "timeout", "timed out", "超时", "network", "connection", "网络", "dns"
        ];

        internal static readonly JsonSerializerOptions ToolResultJson = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static readonly string[] ParameterErrorSignals =
        [
            "400", "422", "bad request", "unprocessable", "invalid", "_errors",
            "expected ", "received null", "unknown parameter", "unexpected parameter",
            "missing", "required", "参数", "非法", "不合法", "字段"
        ];

        internal static bool IsParameterError(string error)
        {
            if (string.IsNullOrWhiteSpace(error)) return false;
            string e = error.ToLowerInvariant();
            foreach (string noise in NonParameterErrors)
                if (e.Contains(noise, StringComparison.Ordinal)) return false;
            foreach (string signal in ParameterErrorSignals)
                if (e.Contains(signal, StringComparison.Ordinal)) return true;
            return false;
        }

        internal static bool TryRepairArgs(
            Dictionary<string, object> args, string error,
            out Dictionary<string, object> repaired, out string note)
        {
            repaired = null;
            note = null;
            if (args == null || args.Count == 0) return false;

            var next = new Dictionary<string, object>(args);
            var fixes = new List<string>();

            foreach (string key in args.Where(kv => IsEmptyArg(kv.Value)).Select(kv => kv.Key).ToList())
                if (next.Remove(key)) fixes.Add($"移除空参数 {key}");

            string expected = ExpectedType(error);
            if (expected != null)
            {
                foreach (string key in args.Keys.Where(k => error?.Contains($"\"{k}\"", StringComparison.Ordinal) == true).ToList())
                {
                    if (!next.TryGetValue(key, out var value) || value == null || MatchesType(value, expected)) continue;
                    object coerced = CoerceTo(value, expected);
                    if (coerced == null) continue;
                    next[key] = coerced;
                    fixes.Add($"{key} 按 {expected} 修正");
                }
            }

            if (fixes.Count == 0) return false;
            repaired = next;
            note = string.Join("；", fixes);
            return true;
        }

        private static bool IsEmptyArg(object value) => value switch
        {
            null => true,
            string s => string.IsNullOrWhiteSpace(s),
            JsonElement je => je.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                || (je.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(je.GetString())),
            _ => false
        };

        internal static string ExpectedType(string error)
        {
            if (string.IsNullOrWhiteSpace(error)) return null;
            var m = Regex.Match(error, @"Expected\s+(string|number|integer|boolean|bool|array|object)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string t = m.Groups[1].Value.ToLowerInvariant();
            return t == "bool" ? "boolean" : t;
        }

        private static bool MatchesType(object value, string expected) => expected switch
        {
            "string" => value is string || value is JsonElement { ValueKind: JsonValueKind.String },
            "number" or "integer" => value is long or int or double or float or decimal
                || value is JsonElement { ValueKind: JsonValueKind.Number },
            "boolean" => value is bool
                || value is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False },
            _ => true
        };

        private static object CoerceTo(object value, string expected)
        {
            string raw = value switch
            {
                string s => s,
                bool b => b ? "true" : "false",
                JsonElement je => je.ValueKind == JsonValueKind.String ? je.GetString() : je.GetRawText(),
                _ => value?.ToString()
            };
            if (raw == null) return null;
            switch (expected)
            {
                case "string": return raw;
                case "number": return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
                case "integer": return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l) ? l : null;
                case "boolean":
                    if (bool.TryParse(raw, out bool b2)) return b2;
                    if (raw == "1") return true;
                    if (raw == "0") return false;
                    return null;
                default: return null;
            }
        }

        internal static string ParameterHint(ToolRegistry tools, string toolName)
        {
            var tool = tools?.Find(toolName);
            return string.IsNullOrWhiteSpace(tool?.ParamsSchema)
                ? "\n（参数不被接受：请按工具说明修正参数后重试，不要原样重复调用。）"
                : $"\n（参数不被接受：请按该工具的参数说明修正后重试，不要原样重复调用——{Truncate(tool.ParamsSchema, 600)}）";
        }

        internal static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length <= max ? text : text[..max] + $"…（截断，共 {text.Length} 字符）";
        }

        /// <summary>
        /// 参数预览用：超长时省略中段、保留尾部（尾部常是文件名这类可识别信息），末尾只标总字符数。
        /// 不能拿去截工具结果正文——那种场景要保留开头，走 <see cref="Truncate"/>。
        /// </summary>
        internal static string Elide(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= max) return text;
            int tail = max / 2;
            return $"{text[..(max - tail)]}…{text[^tail..]}（共 {text.Length} 字符）";
        }
    }
}
