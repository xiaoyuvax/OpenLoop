using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Store;
using OpenLoop.Core.Messages;
using OpenLoop.Core.OpenCode;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Tools;

namespace OpenLoop.Core.Agent
{
    internal sealed class StopStep : IAgentStep
    {
        public string Name => "stop";

        public Task<AgentStepResult> RunAsync(AgentState state, AgentRunContext context, CancellationToken ct)
        {
            if (context.ShouldStop?.Invoke() != true)
                return Task.FromResult(AgentStepResult.Pass);

            return Task.FromResult(AgentStepResult.Cancel(new SetStoppedByUserEffect()));
        }
    }

    /// <summary>
    /// 宿主在运行中插入的消息（后台命令结果等）：每个 step 边界取一次，追加给模型、本轮继续。
    /// 放在 StopStep 之后：用户点了停止，插入的消息不该把这一轮又拉起来。
    /// </summary>
    internal sealed class InboxStep : IAgentStep
    {
        public string Name => "inbox";

        public Task<AgentStepResult> RunAsync(AgentState state, AgentRunContext context, CancellationToken ct)
        {
            var messages = context.Inbox?.Invoke();
            if (messages == null || messages.Count == 0)
                return Task.FromResult(AgentStepResult.Pass);

            var effects = new List<IAgentEffect>(messages.Count);
            foreach (var message in messages)
            {
                if (message == null) continue;
                // 后台命令的结果回来了：销账，模型从此可以把这次命令当「已完成」来汇报
                if (message.BackgroundLabel is { Length: > 0 } label) state.PendingBackground.Remove(label);
                effects.Add(new AppendMessageEffect(message.Role, message.Content, message.Attachments));
            }
            return Task.FromResult(AgentStepResult.Continue(effects.ToArray()));
        }
    }

    public sealed class CompressionStep : IAgentStep
    {
        public string Name => "compression";

        public async Task<AgentStepResult> RunAsync(
            AgentState state, AgentRunContext context, CancellationToken ct)
        {
            if (!state.NeedsInference)
                return AgentStepResult.Pass;

            int freeLimit = FreePromptByteLimit(context);
            if (freeLimit > 0)
                return await RunFreeAsync(state, context, freeLimit, ct);

            if (context.ContextLimit <= 0)
                return AgentStepResult.Pass;

            // 判据优先用上一轮实测的输入 token（上游 usage.prompt_tokens，比本地估算准）：
            // 代码/英文场景本地按 CJK≈1、其余≈0.25/字估算会严重偏低，窗口已快满时本地值还没到阈值，
            // 压缩永远不触发、界面占比也显示过低（159k 不压缩即此例）。通道不报时退回本地估算。
            int before = PromptTokens(state);
            if (before < context.ContextLimit * context.Policy.CompressAt)
                return AgentStepResult.Pass;

            List<LlmMessage> compressed;
            try
            {
                // 阶段 2：先按内容类型抽提（JSON/日志/搜索/diff/配置），比模型摘要便宜（0 额外模型调用）。
                // 抽提后仍超阈值才走模型摘要。可逆：抽提前原文已收编（OutputCompressHook 做），模型可还原。
                compressed = TypeCompressStep(state.Messages);
                if (compressed == null)
                    compressed = await CompressAsync(state.Messages, context.Reasoner, ct,
                        AgentContext.TailTokenBudget(context.ContextLimit, context.Policy.CompressKeepTokens),
                        context.Policy.CompressKeepMessages);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // 自动压缩失败不拦路：按「压不动」处理，让推理拿原始上下文继续；
                // 真要溢出会在 InferenceStep 的溢出处理里把原始接口错误交给用户。
                compressed = null;
            }

            // 尾部（最近几条）自己就超过阈值时，压缩只会把中间换成「摘要的摘要」、长度不再下降；
            // 没有这道闸，RunAsync 会一直重入本步，每圈打一次模型，永不结束。
            // 比较基准必须与 before 同源：before 可能是上游实测值（usage.prompt_tokens），
            // 本地估算对代码/工具结果严重偏低，拿估算去比实测会把这道闸废掉
            // （实测 33.7k 的窗口空转压缩：估算压后 < 估算压前恒成立，每轮都重入打摘要）。
            // 压缩后没有上游实测可用，只能用本地估算——但同一批消息内估算与实测成比例，
            // 相对比较就能分辨「真压下来了」与「空转」。要求压后 < 压前 × 0.8（至少压掉 20%）
            // 才允许重入；空转（压后 ≈ 压前，如 33.7k→33.7k）直接 Pass。
            int estimatedBefore = AgentContext.EstimateTokens(state.Messages);
            if (compressed == null
                || AgentContext.EstimateTokens(compressed) >= estimatedBefore * 0.8)
                return AgentStepResult.Pass;

            state.Result.Guards.Compressions++;
            Record(state, before, compressed);
            return AgentStepResult.Continue(new ReplaceMessagesEffect(compressed));
        }

        /// <summary>
        /// 记下这次压缩的摘要与前后占用：宿主拿它做一条宿主消息（折叠区里是摘要全文）。
        /// 没有摘要（确定性丢中间段）也记，界面只显示压缩前后占用。
        /// <paramref name="before"/> 用调用方判阈值时的那个值（有上游实测就用实测，与界面占比同源）。
        /// </summary>
        internal static void Record(AgentState state, int before, IReadOnlyList<LlmMessage> compressed, int? step = null)
        {
            if (state?.Result == null || compressed == null) return;
            string summary = AgentContext.SummaryOf(compressed);
            state.Result.Compaction = new AgentCompaction
            {
                Summary = summary,
                // 没有摘要 = 确定性丢中间段（探针）：宿主界面与模型提示都按这一条走
                Omitted = summary.Length == 0,
                // 与 After 同源：before 也取本地估算兜底，避免被污染的实测小值（如 793）写出「压缩变大」
                Before = Math.Max(before, AgentContext.EstimateTokens(state.Messages)),
                After = AgentContext.EstimateTokens(compressed),
                // 压缩发生在两次请求之间：已完成的请求数就是摘要该落在的那一步
                Step = step ?? state.Step
            };
        }

        /// <summary>当前上下文的 prompt token：实测与本地估算取较大者，两者都不会低估真实规模。</summary>
        internal static int PromptTokens(AgentState state)
        {
            int estimated = AgentContext.EstimateTokens(state.Messages);
            return state.LastPromptTokens is { } last && last > estimated ? last : estimated;
        }

        internal static int FreePromptByteLimit(AgentRunContext context)
            => context.PromptByteLimit > 0
                ? context.PromptByteLimit
                : context.Reasoner is OpenCodeReasoner { FreeTier: true } ? OpenCodeFree.PromptByteLimit : 0;

        internal static bool FreeProactiveTrigger(IReadOnlyList<LlmMessage> messages)
        {
            if (messages == null) return false;
            for (int i = messages.Count - 1; i >= 0; i--)
            {
                var m = messages[i];
                if (m == null || !string.Equals(m.Role, "assistant", StringComparison.OrdinalIgnoreCase)) continue;
                return AgentContext.EstimateTokens(m.Content) >= OpenCodeFree.OutputCompactTokens;
            }
            return false;
        }

        /// <summary>
        /// 免费模型（硬编码轻量模式）：请求体超过字节上限、助手正文超过 token 阈值或常规上下文阈值时压缩。
        /// 摘要调用按字节切块，保证摘要请求本身也不撞网关限额；摘要失败退化为确定性丢弃，仍保证不超上限。
        /// </summary>
        private static async Task<AgentStepResult> RunFreeAsync(
            AgentState state, AgentRunContext context, int limit, CancellationToken ct)
        {
            int beforeBytes = OpenCodeReasoner.PromptByteCount(state.Messages);
            bool overCap = beforeBytes > limit;
            bool proactive = FreeProactiveTrigger(state.Messages);
            bool tokenOver = context.ContextLimit > 0
                && PromptTokens(state) >= context.ContextLimit * context.Policy.CompressAt;
            if (!overCap && !proactive && !tokenOver)
                return AgentStepResult.Pass;

            var compressed = await CompressFreeAsync(state.Messages, context, limit, proactive, ct);
            if (compressed == null) return AgentStepResult.Pass;
            if (OpenCodeReasoner.PromptByteCount(compressed) >= beforeBytes)
                return AgentStepResult.Pass;
            state.Result.Guards.Compressions++;
            Record(state, PromptTokens(state), compressed);
            return AgentStepResult.Continue(new ReplaceMessagesEffect(compressed));
        }

        private static async Task<List<LlmMessage>> CompressFreeAsync(
            IReadOnlyList<LlmMessage> messages, AgentRunContext context, int limit, bool proactive, CancellationToken ct)
        {
            var prepared = messages.ToList();
            var extraMiddle = new List<LlmMessage>();
            // 主动压缩时最后一条若是在调工具的长正文：只把正文摘要掉，保留 tool-call 行与紧随的 tool-result 配对
            if (proactive && prepared.Count >= 2
                && AgentContext.IsToolResult(prepared[^1])
                && string.Equals(prepared[^2].Role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                string content = prepared[^2].Content ?? "";
                if (content.Contains("tool-call:", StringComparison.OrdinalIgnoreCase))
                {
                    var lines = content.Replace("\r\n", "\n").Split('\n');
                    var calls = lines.Where(l => l.TrimStart()
                        .StartsWith("tool-call:", StringComparison.OrdinalIgnoreCase)).ToList();
                    string body = string.Join("\n", lines.Where(l => !l.TrimStart()
                        .StartsWith("tool-call:", StringComparison.OrdinalIgnoreCase))).Trim();
                    if (calls.Count > 0 && body.Length > 0)
                    {
                        extraMiddle.Add(new LlmMessage("assistant", body));
                        prepared[^2] = Clone(prepared[^2], string.Join("\n", calls));
                    }
                }
            }

            List<LlmMessage> head, middle, tail;
            if (proactive)
            {
                // 只留最后一组（当前 user 消息或 tool-call+tool-result 对），其余全部摘要
                (head, middle, tail) = AgentContext.SplitForCompression(prepared, 1, 0);
            }
            else
            {
                var leading = new List<LlmMessage>();
                foreach (var m in prepared)
                {
                    if (string.Equals(m?.Role, "system", StringComparison.OrdinalIgnoreCase)) leading.Add(m);
                    else break;
                }
                int headBytes = OpenCodeReasoner.PromptByteCount(leading);
                int room = Math.Max(1024, limit - headBytes);
                int tailTokens = Math.Max(256, room / 8);
                (head, middle, tail) = AgentContext.SplitForCompression(
                    prepared, Math.Max(1, context.Policy.CompressKeepMessages), tailTokens);
            }
            if (extraMiddle.Count > 0) middle = middle.Concat(extraMiddle).ToList();

            int headRoom = Math.Max(2048, limit - OpenCodeReasoner.PromptByteCount(head));
            int maxSummaryBytes = Math.Clamp(headRoom / 3, 1024, 24 * 1024);
            string summary = null;
            if (middle.Count > 0)
            {
                try
                {
                    summary = await SummarizeFreeAsync(middle, context.Reasoner, limit, maxSummaryBytes, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    summary = null; // 摘要失败：FitFreePrompt 退化为确定性省略，仍保证不超字节上限
                }
            }
            return FitFreePrompt(head, summary, tail, limit);
        }

        private static async Task<string> SummarizeFreeAsync(
            IReadOnlyList<LlmMessage> middle, IReasoner reasoner, int limit, int maxSummaryBytes, CancellationToken ct)
        {
            const string instruction = OpenCodeFree.SummaryInstruction;
            int baseline = OpenCodeReasoner.PromptByteCount([new LlmMessage("user", instruction)]);
            int callLimit = limit - Math.Min(8192, limit / 4);
            int inputBudget = Math.Max(256, callLimit - baseline);
            var chunks = ChunkSummaryInput(middle, inputBudget);
            var summaries = new List<string>();
            foreach (string chunk in chunks)
            {
                string text = await CompleteSummaryAsync(reasoner, instruction + chunk, ct);
                if (string.IsNullOrWhiteSpace(text)) return null;
                summaries.Add(text.Trim());
            }
            if (summaries.Count == 0) return null;

            int mergeCap = Math.Max(64, (inputBudget - 4) / 2);
            while (summaries.Count > 1)
            {
                var next = new List<string>();
                var batch = new StringBuilder();
                int bytes = 0;
                foreach (string raw in summaries)
                {
                    string s = ClipUtf8(raw, mergeCap, "…");
                    int cost = Encoding.UTF8.GetByteCount(s) + 2;
                    if (bytes > 0 && bytes + cost > inputBudget)
                    {
                        string merged = await CompleteSummaryAsync(reasoner, instruction + batch, ct);
                        if (string.IsNullOrWhiteSpace(merged)) return null;
                        next.Add(merged.Trim());
                        batch.Clear();
                        bytes = 0;
                    }
                    if (bytes > 0) batch.Append("\n\n");
                    batch.Append(s);
                    bytes += cost;
                }
                if (bytes > 0)
                {
                    string merged = await CompleteSummaryAsync(reasoner, instruction + batch, ct);
                    if (string.IsNullOrWhiteSpace(merged)) return null;
                    next.Add(merged.Trim());
                }
                summaries = next;
            }

            string final = summaries[0];
            return Encoding.UTF8.GetByteCount(final) > maxSummaryBytes
                ? ClipUtf8(final, maxSummaryBytes,
                    "\n…（摘要已截断；完整记录用 ReadSession(session=\"self\", query=\"关键词\") 回查）")
                : final;
        }

        private static async Task<string> CompleteSummaryAsync(IReasoner reasoner, string prompt, CancellationToken ct)
        {
            var completion = await reasoner.CompleteAsync([new LlmMessage("user", prompt)], ct);
            return completion?.Content?.Trim();
        }

        private static List<string> ChunkSummaryInput(IReadOnlyList<LlmMessage> messages, int inputBudget)
        {
            var chunks = new List<string>();
            var current = new StringBuilder();
            int currentBytes = 0;
            foreach (var m in messages)
            {
                string rendered = AgentContext.RenderForSummary([m]);
                foreach (string piece in SliceUtf8(rendered, inputBudget))
                {
                    int cost = Encoding.UTF8.GetByteCount(piece);
                    if (current.Length > 0 && currentBytes + cost > inputBudget)
                    {
                        chunks.Add(current.ToString());
                        current.Clear();
                        currentBytes = 0;
                    }
                    current.Append(piece);
                    currentBytes += cost;
                }
            }
            if (current.Length > 0) chunks.Add(current.ToString());
            return chunks;
        }

        private static List<LlmMessage> FitFreePrompt(
            List<LlmMessage> head, string summary, List<LlmMessage> tail, int limit)
        {
            if (OpenCodeReasoner.PromptByteCount(head) > limit) return null;
            string text = summary;
            bool omitted = text == null;
            var body = new List<LlmMessage>(tail);

            List<LlmMessage> Build()
            {
                var rebuilt = new List<LlmMessage>(head);
                if (!omitted && text != null)
                {
                    rebuilt.Add(new LlmMessage("user", AgentContext.SummaryPrefix + text));
                    rebuilt.Add(new LlmMessage("user", OpenCodeFree.CompactionHint));
                }
                else
                {
                    rebuilt.Add(new LlmMessage("user", OpenCodeFree.OmittedPrefix));
                }
                rebuilt.AddRange(body);
                return rebuilt;
            }

            for (int guard = 0; guard < 20000; guard++)
            {
                var rebuilt = Build();
                int excess = OpenCodeReasoner.PromptByteCount(rebuilt) - limit;
                if (excess <= 0) return rebuilt;

                int minTail = MinTailUnit(body);
                if (body.Count > minTail)
                {
                    if (body.Count >= 2
                        && string.Equals(body[0].Role, "assistant", StringComparison.OrdinalIgnoreCase)
                        && body[0].Content != null
                        && body[0].Content.StartsWith("tool-call:", StringComparison.Ordinal)
                        && AgentContext.IsToolResult(body[1])
                        && body.Count - 2 >= minTail)
                        body.RemoveRange(0, 2);
                    else
                        body.RemoveAt(0);
                    continue;
                }

                if (!omitted && text != null)
                {
                    int textBytes = Encoding.UTF8.GetByteCount(text);
                    int keep = textBytes - excess - 64;
                    if (keep > 128)
                    {
                        string clipped = ClipUtf8(text, keep,
                            "\n…（摘要已截断；完整记录用 ReadSession(session=\"self\", query=\"关键词\") 回查）");
                        if (clipped.Length < text.Length)
                        {
                            text = clipped;
                            continue;
                        }
                    }
                    omitted = true;
                    text = null;
                    continue;
                }

                bool clippedAny = false;
                foreach (var m in body.OrderByDescending(x => Encoding.UTF8.GetByteCount(x.Content ?? "")).ToList())
                {
                    int excessNow = OpenCodeReasoner.PromptByteCount(Build()) - limit;
                    if (excessNow <= 0) break;
                    string content = m.Content ?? "";
                    int contentBytes = Encoding.UTF8.GetByteCount(content);
                    if (contentBytes <= 128) continue;
                    int keep = contentBytes - excessNow - 64;
                    if (keep >= contentBytes) continue;
                    string clipped = keep > 64
                        ? ClipUtf8(content, keep,
                            "\n…（内容过长已截断，完整原文见本地会话 ReadSession(session=\"self\", query=\"关键词\")）")
                        : "";
                    int idx = body.IndexOf(m);
                    if (idx < 0) continue;
                    body[idx] = Clone(m, clipped);
                    clippedAny = true;
                }
                if (!clippedAny) break;
            }
            var final = Build();
            return OpenCodeReasoner.PromptByteCount(final) <= limit ? final : null;
        }

        private static int MinTailUnit(IReadOnlyList<LlmMessage> body)
        {
            if (body.Count >= 2 && AgentContext.IsToolResult(body[^1])
                && string.Equals(body[^2].Role, "assistant", StringComparison.OrdinalIgnoreCase))
                return 2;
            return 1;
        }

        private static LlmMessage Clone(LlmMessage message, string content)
            => new(message.Role, content)
            {
                Attachments = message.Attachments,
                BackgroundLabel = message.BackgroundLabel
            };

        private static string ClipUtf8(string text, int maxBytes, string suffix)
        {
            text ??= "";
            suffix ??= "";
            if (maxBytes <= 0) return "";
            if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
            int suffixBytes = Encoding.UTF8.GetByteCount(suffix);
            if (suffixBytes >= maxBytes) return ClipUtf8(suffix, maxBytes, "");
            int budget = maxBytes - suffixBytes;
            int bytes = 0, i = 0;
            while (i < text.Length)
            {
                int step = CharBytes(text, i, out int charLen);
                if (bytes + step > budget) break;
                bytes += step;
                i += charLen;
            }
            return text[..i] + suffix;
        }

        private static IEnumerable<string> SliceUtf8(string text, int maxBytes)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            if (maxBytes < 4) maxBytes = 4;
            int start = 0;
            while (start < text.Length)
            {
                int bytes = 0, i = start;
                while (i < text.Length)
                {
                    int step = CharBytes(text, i, out int charLen);
                    if (bytes + step > maxBytes && i > start) break;
                    bytes += step;
                    i += charLen;
                }
                yield return text[start..i];
                start = i;
            }
        }

        private static int CharBytes(string text, int index, out int charLength)
        {
            char c = text[index];
            if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                charLength = 2;
                return 4;
            }
            charLength = 1;
            if (c <= 0x7F) return 1;
            if (c <= 0x7FF) return 2;
            return 3;
        }

        /// <summary>
        /// 阶段 2：对中间段的 tool-result 消息按内容类型抽提（JSON/日志/搜索/diff/配置）。
        /// 只压 data 正文、保留 tool-result 信封与附件——整条消息换成裸文本会破坏模型看到的配对格式。
        /// 一条都没压下来就返回 null，交给模型摘要路径。
        /// </summary>
        private static List<LlmMessage> TypeCompressStep(IReadOnlyList<LlmMessage> messages)
        {
            if (messages == null || messages.Count == 0) return null;
            var rebuilt = new List<LlmMessage>(messages.Count);
            int changed = 0;
            foreach (var m in messages)
            {
                if (AgentContext.IsToolResult(m))
                {
                    if (TryCompressToolResult(m.Content, out string replaced)
                        || TryTrimToolResult(m.Content, out replaced))
                    {
                        rebuilt.Add(new LlmMessage(m.Role, replaced)
                        {
                            Attachments = m.Attachments,
                            BackgroundLabel = m.BackgroundLabel
                        });
                        changed++;
                        continue;
                    }
                }
                rebuilt.Add(m);
            }
            return changed == 0 ? null : rebuilt;
        }

        /// <summary>超长 tool-result 正文的兜底截断上限（字符）：类型压不动时的最后防线。
        /// 对齐 OutputCompressHook 的收编阈值量级，截断后单条不再可能撑爆尾部预算。</summary>
        private const int MaxToolResultChars = 4096;

        /// <summary>拆出 data 正文交给 <see cref="TypeCompressor"/>；压不动返回 false。</summary>
        private static bool TryCompressToolResult(string content, out string replaced)
        {
            replaced = null;
            const string prefix = "tool-result:";
            if (content == null || !content.StartsWith(prefix, StringComparison.Ordinal)) return false;

            JsonElement root;
            try
            {
                using var doc = JsonDocument.Parse(content[prefix.Length..].Trim());
                root = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return false;
            }

            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) return false;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String) return false;

            string compressed = TypeCompressor.Compress(data.GetString());
            if (compressed == null) return false;

            replaced = prefix + " " + JsonSerializer.Serialize(
                new { ok = true, data = compressed }, AgentLoop.ToolResultJson);
            return true;
        }

        /// <summary>
        /// 兜底：类型压不动但正文超长的 tool-result，保留头尾 + 省略说明（信封格式不破）。
        /// 原文可逆性由工具输出压缩（OutputCompressHook）的收编缓存承担；这里只负责把
        /// 巨型正文压回预算量级，避免「压后 ≈ 压前」空转。
        /// </summary>
        private static bool TryTrimToolResult(string content, out string replaced)
        {
            replaced = null;
            const string prefix = "tool-result:";
            if (content == null || !content.StartsWith(prefix, StringComparison.Ordinal)) return false;

            JsonElement root;
            try
            {
                using var doc = JsonDocument.Parse(content[prefix.Length..].Trim());
                root = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return false;
            }

            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) return false;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String) return false;

            string text = data.GetString();
            if (string.IsNullOrEmpty(text) || text.Length <= MaxToolResultChars) return false;

            string trimmed = ToolText.HeadTail(text, MaxToolResultChars)
                + "\n（tool-result 正文过长已截断，保留头尾；完整内容见工具输出压缩的收编缓存，可用 ReadFile 按路径读回）";
            replaced = prefix + " " + JsonSerializer.Serialize(
                new { ok = true, data = trimmed }, AgentLoop.ToolResultJson);
            return true;
        }

        /// <summary>
        /// 把中间消息换成模型摘要（自动压缩与手动 /compact 共用）；没有可压缩的中间段返回 null。
        /// 摘要调用失败向上抛：手动 /compact 要把真实原因给用户（之前一律吞掉、被误报成「上下文太短」）；
        /// 自动压缩调用方各自兜底（压缩步失败按「压不动」跳过，溢出重试失败保留原始溢出错误）。
        /// </summary>
        public static async Task<List<LlmMessage>> CompressAsync(
            IReadOnlyList<LlmMessage> messages, IReasoner reasoner, CancellationToken ct,
            int tailTokens = 0, int keepMessages = 0)
        {
            var (head, middle, tail) = AgentContext.SplitForCompression(
                messages, keepMessages > 0 ? keepMessages : AgentContext.KeepRecentMessages,
                tailTokens > 0 ? tailTokens : AgentContext.KeepRecentTokens);
            if (middle.Count == 0) return null;

            var completion = await reasoner.CompleteAsync(
                [new LlmMessage("user", AgentContext.SummaryInstruction + AgentContext.RenderForSummary(middle))], ct);
            string summary = completion?.Content?.Trim();
            if (string.IsNullOrWhiteSpace(summary)) return null;

            var rebuilt = new List<LlmMessage>(head)
            {
                new("user", AgentContext.SummaryPrefix + summary)
            };
            rebuilt.AddRange(tail);
            return rebuilt;
        }
    }

    internal sealed class InferenceStep : IAgentStep
    {
        public string Name => "inference";

        public async Task<AgentStepResult> RunAsync(
            AgentState state, AgentRunContext context, CancellationToken ct)
        {
            if (!state.NeedsInference)
                return AgentStepResult.Pass;

            if (state.StepLimitReached)
            {
                if (ToolBudgetStep.TryExtendBudget(state, context, out string budgetNote))
                    return AgentStepResult.Continue(new AppendMessageEffect("user", budgetNote));
                return AgentStepResult.Complete(
                    new SetBudgetExhaustedEffect(),
                    new SetFinalAnswerEffect(AgentLoop.BudgetText(state)));
            }

            // Output token budget: stop before spending more, hand back what we have.
            int outputBudget = context.OutputTokenBudget;
            if (outputBudget > 0 && state.SpentOutputTokens >= outputBudget)
            {
                state.Result.Guards.OutputBudgetStops++;
                return AgentStepResult.Complete(
                    new SetBudgetExhaustedEffect(),
                    new SetFinalAnswerEffect(AgentLoop.OutputBudgetText(state, outputBudget)));
            }

            state.RunStartedAt ??= context.UtcNow();
            state.Step++;

            // 上下文占用优先用上一轮实测的输入 token（上游 usage.prompt_tokens，比本地估算准）：
            // 免费/代码场景本地按 CJK≈1、其余≈0.25/字估算会严重偏低，界面占比与压缩触发都跟着失真。
            // 通道不报 usage（OpenCode 的 snapshot 有时为空）时退回本地估算。
            int promptTokens = CompressionStep.PromptTokens(state);
            state.Result.ContextTokens = promptTokens;
            context.OnRequest?.Invoke(state.Messages, promptTokens);

            CompletionResult completion;
            try
            {
                completion = context.OnDelta != null && context.Reasoner is IStreamingReasoner streaming
                    ? await streaming.StreamAsync(state.Messages, context.OnDelta, ct, context.OnReasoning, context.OnRestart)
                    : await context.Reasoner.CompleteAsync(state.Messages, ct);
            }
            catch (Exception ex) when (state.ContextOverflows < context.Policy.CompressRetries
                                       && (AgentContext.IsContextOverflow(ex.Message)
                                           || ex is OpenLoop.Core.OpenCode.OpenCodeStalledException))
            {
                // 服务端真实上限可能低于配置值：按报错压缩一次再重试，不要直接判任务失败。
                // OpenCode 撞上限时不报错：它自己转去压上下文，然后长时间没有任何输出（见 OpenCodeStalledException），
                // 长时间无输出（OpenCodeStalledException）也走这里：上游压完的摘要直接回灌，不必重调模型。
                state.ContextOverflows++;
                context.OnRestart?.Invoke();
                // 错误文案里带了真实上限就学下来：本进程内同模型之后按这个值压缩与显示占用，
                // 不再一次次拿整段超长前缀去撞墙（自报窗口虚高的免费模型靠这条收敛）。
                LearnLimit(context, ex.Message);
                int tailTokens = AgentContext.TailTokenBudget(
                    context.ContextLimit, context.Policy.CompressKeepTokens);
                int before = CompressionStep.PromptTokens(state);
                List<LlmMessage> compressed = null;
                // 探针：走「无摘要、确定性丢中间段」这条路时置位（宿主界面与模型提示都按它走）
                bool droppedMiddle = false;
                // OpenCode 撞上限时自己会先压一次上下文（type=compaction 的消息里有摘要）。
                // 有摘要就用它重建历史：信息比整段丢弃多，也不必再调一次模型写摘要（同样可能卡）。
                // 没压完（压缩本身卡住）才退回确定性丢中间段。
                if (ex is OpenLoop.Core.OpenCode.OpenCodeStalledException stalled)
                {
                    bool fromSummary = false;
                    if (stalled.Summary.Length > 0)
                    {
                        compressed = AgentContext.FromCompaction(state.Messages, stalled.Summary,
                            context.Policy.CompressKeepMessages, tailTokens);
                        fromSummary = compressed != null;
                    }
                    // 只有 prompt 真到了本地压缩阈值，才把「长时间无输出」当成规模问题去丢中段：
                    // 额度排队/上游自己卡住同样表现为长时间无输出，按规模处理只会白丢历史（I-08d89289 实测 38k 上下文窗口 1M 也照丢）。
                    if (compressed == null && StallLikelyOversize(state, context))
                        compressed = AgentContext.DropMiddle(state.Messages,
                            context.Policy.CompressKeepMessages, tailTokens);
                    droppedMiddle = compressed != null && !fromSummary;
                    if (compressed != null
                        && AgentContext.EstimateTokens(compressed) >= AgentContext.EstimateTokens(state.Messages))
                    {
                        compressed = null;
                        droppedMiddle = false;
                    }
                }
                if (compressed == null)
                {
                    try
                    {
                        compressed = await CompressionStep.CompressAsync(state.Messages, context.Reasoner, ct,
                            tailTokens, context.Policy.CompressKeepMessages);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        compressed = null; // 摘要通道自身失败：把原始的上下文溢出错误交出去，别让它顶替根因
                    }
                }
                if (compressed == null) throw;
                state.Result.Guards.Compressions++;
                // 这次请求失败没产出内容：摘要锚在上一条有内容的那一步之后
                CompressionStep.Record(state, before, compressed, state.Step - 1);
                // 无摘要丢中段：宿主追加一条明确提示，让模型从本地会话历史读回任务
                if (droppedMiddle)
                    return AgentStepResult.Continue(
                        new ReplaceMessagesEffect(compressed),
                        new AppendMessageEffect("user", AgentContext.HistoryOmittedHint));
                return AgentStepResult.Continue(new ReplaceMessagesEffect(compressed));
            }
            catch (Exception ex) when (state.ContextOverflows >= context.Policy.CompressRetries
                                       && (AgentContext.IsContextOverflow(ex.Message)
                                           || ex is OpenLoop.Core.OpenCode.OpenCodeStalledException))
            {
                // 压缩重试已用尽：仍把错误文案里的真实上限学下来，下一轮/下次按它压缩再报错，
                // 别再拿同一个超长前缀撞同一堵墙。
                LearnLimit(context, ex.Message);
                throw;
            }
            catch (DegenerateOutputException ex)
            {
                // 退化输出整段丢弃：先清掉宿主界面上的思考与半截正文，收尾时也不会留着词沙拉。
                context.OnRestart?.Invoke();
                // 复读多是网关把模板标记泄进正文，换一次采样常常就正常了；
                // 整轮作废（几十步的进度全丢）代价远大于重发一次。
                if (state.DegenerateRetries < context.Policy.MaxDegenerateRetries)
                {
                    state.DegenerateRetries++;
                    return AgentStepResult.Continue(new AppendMessageEffect("user", GuardStopText.DegenerateRetry()));
                }

                // 重试用尽也不整轮判失败：把已跑的进度交回宿主当答复，用户看得见发生了什么，也接得下去。
                state.Result.Guards.DegenerateStops++;
                return AgentStepResult.Complete(
                    new SetFinalAnswerEffect(GuardStopText.Degenerate(ex.Message, state)),
                    new SetGuardedStopEffect());
            }
            catch (UpstreamStreamFailureException ex)
            {
                // 上游网关持续回流式错误（中转故障，重发已用尽）：同样按柔性收尾，
                // 把已跑进度交回用户，而不是把整轮判失败、连进度一起丢掉。
                context.OnRestart?.Invoke();
                state.Result.Guards.UpstreamFailures++;
                return AgentStepResult.Complete(
                    new SetFinalAnswerEffect(GuardStopText.Upstream(ex.Message, state)),
                    new SetGuardedStopEffect());
            }

            if (completion?.TokensOut is { } used && used > 0)
                state.SpentOutputTokens += used;

            // 记录本轮实测的输入 token（上游 usage.prompt_tokens，比本地估算准）：
            // 下一次 InferenceStep 用它做压缩判据与界面占比；通道不报时为 null，退回本地估算。
            // 上报值必须和本地估算同一量级才采信：OpenCode 的 session.tokens.input 实测会在同一轮里
            // 报出 793（消息 434 条 / 估算约 10 万 token），照单全收会让压缩记录变成「793 → 34,614 tokens」，
            // 还会让「长时间无输出是不是规模问题」的判定失真（2026-12-16 I-66e76989 第 17 轮）。
            if (completion?.TokensIn is { } tokensIn && tokensIn > 0
                && PlausiblePromptTokens(tokensIn, AgentContext.EstimateTokens(state.Messages)))
                state.LastPromptTokens = tokensIn;

            string content = completion?.Content;
            var calls = AgentToolCallParser.TryParseAll(content);
            if (calls.Count == 0 && string.IsNullOrWhiteSpace(content))
                calls = AgentToolCallParser.TryParseAll(completion?.Reasoning);

            // 解析不出调用但确实是在尝试调用：先本地修补（尾逗号/缺右括号/被吞掉开头），能还原就执行，
            // 不要把一次格式失误变成一次整轮浪费。
            if (calls.Count == 0 && AgentToolCallParser.LooksLikeToolCallAttempt(content))
            {
                var repaired = AgentToolCallParser.TryRepair(content);
                if (repaired.Count > 0)
                {
                    calls = repaired;
                    state.Result.Guards.MalformedRepairs++;
                    state.PendingRepairNote =
                        "（系统提示）你上一条工具调用 JSON 有格式错误，宿主已自动修复并执行。" +
                        "请严格按协议输出：tool-call: {\"tool\":\"工具名\",\"args\":{...}}（单行、双引号、不要代码围栏）。";
                }
            }

            state.PendingContent = content;
            state.PendingReasoning = completion?.Reasoning;
            state.PendingFinishReason = completion?.FinishReason;
            state.PendingInterrupted = completion?.Interrupted == true;
            state.PendingCalls = calls.ToList();
            state.PendingFinal = calls.Count == 0;

            // 原生工具这一轮真跑过就是「在干活」：空正文不能按「模型没说话」处理。
            // 模型一旦给出正文或文本协议调用，原生步数重新起算。
            state.PendingNativeSucceeded = completion?.NativeToolSucceeded == true;
            if (calls.Count > 0 || !string.IsNullOrWhiteSpace(content)) state.NativeOnlyRetries = 0;

            // 原生工具成功执行过，就不算「没调用工具就宣称完成」。
            if (completion?.NativeToolSucceeded == true) state.AnyToolSucceeded = true;

            var effects = new List<IAgentEffect>();
            // 上游本轮自己压过上下文（免费模型自报窗口虚高时常见）：用它的摘要换掉本地中段，
            // 下一轮就不会再带着同一段超长前缀重发。摘要已是压好的结论，不必再调模型写一次。
            if (completion?.Compaction is { Length: > 0 } compaction)
            {
                int before = CompressionStep.PromptTokens(state);
                int estimatedBefore = AgentContext.EstimateTokens(state.Messages);
                LearnUpstreamCompaction(context, before);
                var replaced = AgentContext.FromCompaction(state.Messages, compaction,
                    context.Policy.CompressKeepMessages,
                    AgentContext.TailTokenBudget(context.ContextLimit, context.Policy.CompressKeepTokens));
                if (replaced != null && AgentContext.EstimateTokens(replaced) < estimatedBefore)
                {
                    state.Result.Guards.Compressions++;
                    CompressionStep.Record(state, before, replaced);
                    effects.Add(new ReplaceMessagesEffect(replaced));
                }
            }
            // 推理通道内部发生的原生工具/中间正文：按时间顺序补在最终正文之前，下一轮才看得到。
            if (completion?.ExtraMessages is { Count: > 0 } extras)
                foreach (var extra in extras)
                    effects.Add(new AppendMessageEffect(extra.Role, extra.Content));
            effects.Add(new AppendMessageEffect("assistant", content));
            effects.Add(new RecordUsageEffect(completion?.Cost));
            return AgentStepResult.Continue(effects.ToArray());
        }

        /// <summary>
        /// 上游上报的输入 token 是否可信：与本地估算同一量级（0.25×~8×）。通道偶尔报出只算了
        /// 最后一次请求/摘要的小值（实测 793 对 10 万），比估算还小一个数量级时宁可不用。
        /// 本地估算为 0（空历史）时无从比对，按可信处理。
        /// </summary>
        internal static bool PlausiblePromptTokens(int reported, int estimated)
        {
            if (reported <= 0) return false;
            if (estimated <= 0) return true;
            return reported >= estimated * 0.25 && reported <= estimated * 8;
        }

        /// <summary>
        /// 「长时间无输出」是否是规模问题：prompt 已到本地压缩阈值才算。阈值内挂住多半是排队/额度，
        /// 丢中段既压不下来也不是原因。不知道窗口时保持原行为（按规模处理）。
        /// </summary>
        internal static bool StallLikelyOversize(AgentState state, AgentRunContext context)
        {
            if (context.ContextLimit <= 0) return true;
            return CompressionStep.PromptTokens(state) >= context.ContextLimit * context.Policy.CompressAt;
        }

        /// <summary>
        /// 上游自己压过上下文，就说明这次的 prompt 已超过它实际收得下的量：按「挂住」同一口径学下来
        /// （实测值 × LearnedRatio，只降不升），本轮立刻提前压缩，同模型跨轮也生效。
        /// </summary>
        private static void LearnUpstreamCompaction(AgentRunContext context, int tokens)
        {
            if (tokens <= OpenLoop.Core.OpenCode.OpenCodeStallBudget.AlwaysFitsTokens) return;
            if (context.Reasoner is not IModelIdentified identified) return;
            string model = identified.ModelId?.Trim();
            if (string.IsNullOrEmpty(model)) return;

            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Learn(model, tokens);
            int learned = (int)Math.Round(tokens * OpenLoop.Core.OpenCode.OpenCodeStallBudget.LearnedRatio);
            if (learned > 0 && (context.ContextLimit <= 0 || learned < context.ContextLimit))
                context.ContextLimit = learned;
        }

        /// <summary>
        /// 错误文案里带了真实上限就学下来（按通道报的模型 id 记账），并立刻把本轮的压缩阈值往下调：
        /// 同一个模型后面几步不必再拿同样的超长前缀去撞墙。通道报不出模型 id 时什么都做不了。
        /// </summary>
        private static void LearnLimit(AgentRunContext context, string message)
        {
            int parsed = LearnedContextLimit.Parse(message);
            if (parsed <= 0) return;
            if (context.Reasoner is not IModelIdentified identified) return;
            string model = identified.ModelId?.Trim();
            if (string.IsNullOrEmpty(model)) return;

            LearnedContextLimit.Learn(model, parsed);
            // 只收紧不放松：学到的值比当前配置更小时当场生效。
            if (parsed < context.ContextLimit || context.ContextLimit <= 0)
                context.ContextLimit = parsed;
        }
    }

    internal sealed class ToolDispatchStep : IAgentStep
    {
        public string Name => "tools";

        public async Task<AgentStepResult> RunAsync(
            AgentState state, AgentRunContext context, CancellationToken ct)
        {
            if (state.PendingCalls.Count == 0)
                return AgentStepResult.Pass;

            var calls = state.PendingCalls;
            state.PendingCalls = [];
            state.PendingFinal = false;
            state.PendingContent = null;
            state.PendingReasoning = null;
            state.PendingFinishReason = null;

            int maxParallel = context.Policy.MaxParallelCalls;
            // limit 类停用（激活集里没有 limit.max_parallel）时运行时的并行上限：
            // 不再是旧值 4 也不该是 1（「一次只能一个」会改变工具语义）：按「有用默认」给一个宽松上限。
            // 只有策略来自激活集（HasActivation）时才这么判，直接 new 的 AgentPolicy 仍用它的原名值（测试口径）。
            if (!context.Policy.HasActivation) maxParallel = FeatureCatalog.DefaultMaxParallelWhenDisabled;
            if (calls.Count > maxParallel)
            {
                state.LastActionWasTools = false;
                state.ProgressChecked = false;
                return AgentStepResult.Continue(new AppendMessageEffect("user",
                    $"tool-result: {{\"ok\":false,\"error\":\"一次最多并行 {maxParallel} 个工具调用（本轮 {calls.Count} 个）。请拆成 ≤{maxParallel} 个/轮，或改为多轮。\"}}"));
            }

            // 总步数到硬档：只收写操作或最终答复，只读侦察一律拒收（逐条回 tool-result，保持配对）。
            int hard = context.Policy.StepCheckpointHard;
            if (hard > 0 && state.Step >= hard
                && calls.All(c => context.Tools.Find(c.Tool)?.IsReadOnly == true))
            {
                state.LastActionWasTools = false;
                state.ProgressChecked = false;
                state.Result.Guards.CheckpointHardStops++;
                string refused = JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = $"已用 {state.Step} 步（硬上限 {hard}）。本轮不再接受只读侦察：直接给出结论，或只做一个写操作。"
                });
                return AgentStepResult.Continue(new AppendMessageEffect("user",
                    string.Join("\n", calls.Select(_ => "tool-result: " + refused))));
            }

            string batchSignature = string.Join("\u0003",
                calls.Select(c => AgentLoop.SignatureOf(c.Tool, c.Args)));

            var notes = new List<string>();
            if (state.PendingRepairNote != null)
            {
                notes.Add(state.PendingRepairNote);
                state.PendingRepairNote = null;
            }

            // 轮询声明只认单调用批次（轮询天然是一次一次发）；额度按调用签名计，换 id 不会多给额度。
            if (calls.Count == 1 && calls[0].Poll is { } poll)
            {
                int cap = Math.Max(1, context.Policy.MaxPollRepeats);
                int allowed = Math.Min(poll.Max, cap);
                if (!state.PollGrants.TryGetValue(batchSignature, out var grant))
                {
                    // 额度只在首次声明时确定；同签名再声明（换不换 id）都不追加，避免反复续期。
                    state.PollGrants[batchSignature] = grant = new AgentPollGrant
                    {
                        Id = poll.Id,
                        Allowed = allowed
                    };
                }
                if (poll.Max > cap)
                    notes.Add($"（系统提示）轮询 {poll.Id} 声明 {poll.Max} 次，已按上限 {cap} 次计。");
            }

            bool hadBanned = calls.Any(c => state.BannedSignatures.Contains(AgentLoop.SignatureOf(c.Tool, c.Args)));
            state.LastBatchBanned = hadBanned;
            bool parallel = calls.Count > 1 && !hadBanned
                && calls.All(c => context.Tools.Find(c.Tool)?.IsReadOnly == true)
                && context.ShouldStop?.Invoke() != true;

            var watch = Stopwatch.StartNew();
            var executed = new List<(AgentToolCall Call, AgentToolResult Result, string RepairNote)>();
            if (parallel)
            {
                var tasks = calls.Select(async c =>
                {
                    // 并行批次不走 ExecuteWithArgRepairAsync，这里也要报一次开始：
                    // 界面靠它清掉上一段流式正文（否则 tool-call 原文会留在正文里）
                    context.OnToolStart?.Invoke(c.Tool, c.Args);
                    return (c, await ExecuteWithHooksAsync(context, c.Tool, c.Args, ct), (string)null);
                });
                executed.AddRange(await Task.WhenAll(tasks));
            }
            else
            {
                foreach (var call in calls)
                {
                    // 「立即」的边界是工具调用：已经要求收尾，就不再开始后面的调用（结果照补，保持 tool-call 配对）。
                    if (context.ShouldStop?.Invoke() == true)
                    {
                        context.OnToolStart?.Invoke(call.Tool, call.Args);
                        executed.Add((call, AgentToolResult.Failure("用户已要求立即发送新消息，本次调用未执行。"), null));
                        continue;
                    }
                    if (state.BannedSignatures.Contains(AgentLoop.SignatureOf(call.Tool, call.Args)))
                    {
                        context.OnToolStart?.Invoke(call.Tool, call.Args);
                        executed.Add((call, AgentToolResult.Failure(
                            $"该调用（{call.Tool} + 完全相同的参数）因重复被临时禁用一轮，本轮不执行。" +
                            "请换工具、换参数，或直接给出结论。"), null));
                        continue;
                    }
                    var (result, repairNote) = await ExecuteWithArgRepairAsync(state, context, call, ct);
                    executed.Add((call, result, repairNote));
                }
            }
            watch.Stop();
            state.BannedSignatures.Clear();
            var effects = new List<IAgentEffect>();
            var payloads = new List<string>();

            foreach (var (call, toolResult, repairNote) in executed)
            {
                string dataOut = null;
                string errorOut = null;
                if (toolResult.Ok)
                {
                    // 只受理、未完成（后台命令）不算「工具成功执行过」：否则模型拿到 ACK 就宣称发布完成，
                    // ClaimGuard 也拦不住——它分不清「交付受理」和「命令成功」。
                    if (toolResult.Pending)
                        state.PendingBackground.Add(toolResult.PendingLabel ?? call.Tool);
                    else
                        state.AnyToolSucceeded = true;
                    dataOut = ToolText.Clip(toolResult.Data, context.Policy.ToolResultLimit);
                    if (repairNote != null) dataOut = repairNote + "\n" + dataOut;
                }
                else
                {
                    errorOut = repairNote != null ? repairNote + "\n" + toolResult.Error : toolResult.Error;
                    if (AgentLoop.IsParameterError(errorOut))
                        errorOut += AgentLoop.ParameterHint(context.Tools, call.Tool);
                }

                string payload = toolResult.Ok
                    ? JsonSerializer.Serialize(new { ok = true, data = dataOut }, AgentLoop.ToolResultJson)
                    : JsonSerializer.Serialize(new { ok = false, error = errorOut }, AgentLoop.ToolResultJson);
                payloads.Add($"tool-result: {payload}");

                effects.Add(new RecordStepEffect(new AgentStepRecord
                {
                    Index = state.Step,
                    Tool = call.Tool,
                    ArgsSummary = AgentLoop.SummarizeArgs(call.Args),
                    ArgsDetail = AgentLoop.FormatArgsFull(call.Args),
                    ArgsFull = AgentLoop.FormatArgsDetailed(call.Args),
                    Ok = toolResult.Ok,
                    Summary = AgentLoop.Truncate(toolResult.Ok ? dataOut : errorOut, 160),
                    FullResult = $"tool-result: {payload}",
                    ResultFull = AgentLoop.Truncate(toolResult.Ok ? dataOut : errorOut, 20000),
                    ArgsRepaired = repairNote != null,
                    DurationMs = watch.ElapsedMilliseconds
                }));
            }

            var resultSignature = new StringBuilder();
            foreach (var (_, result, _) in executed)
                resultSignature.Append(result.Ok ? "ok:" : "err:")
                    .Append(result.Ok ? result.Data : result.Error).Append('\u0003');

            // 工具失败是最容易被「换成别的事继续做」的时刻（实测：查会话报「没有找到」后，模型转去核验了另一个对象）
            if (context.Policy.RefocusOnFail && state.RefocusNudges < context.Policy.MaxRefocusNudges
                && executed.Any(e => !e.Result.Ok))
            {
                state.RefocusNudges++;
                state.Result.Guards.RefocusNudges++;
                notes.Add("（系统提示）上一步有工具调用失败。先用一句话写下你现在认为的目标、已确认了什么、还缺哪条信息，然后再继续；" +
                          "如果目标依赖的东西已经拿不到，就直说并给出结论，不要改去做别的事。");
            }

            bool isRepeat = batchSignature == state.LastSignature;
            bool sameResult = isRepeat && resultSignature.ToString() == state.LastResultSignature;

            bool exempt = false;
            if (isRepeat && (sameResult || hadBanned)
                && state.PollGrants.TryGetValue(batchSignature, out var active)
                && active.Used < active.Allowed
                && state.PollTotal < Math.Max(1, context.Policy.MaxPollTotal))
            {
                exempt = true;
                active.Used++;
                state.PollTotal++;
                state.Result.Guards.PollExemptions++;
                notes.Add($"（系统提示）轮询 {active.Id}：{active.Used}/{active.Allowed}，" +
                          $"剩余 {active.Allowed - active.Used} 次。");
            }

            state.RepeatStreak = !isRepeat ? 1 : exempt ? 0 : state.RepeatStreak + 1;
            if (state.RepeatStreak <= 1) state.RepeatNudges = 0;
            state.LastSignature = batchSignature;
            state.LastResultSignature = resultSignature.ToString();
            // 结果指纹去重：换 offset 重读同一文件、重列同一目录都会拿到同样的结果，
            // 这类「没有新信息」与 RepeatCallGuard 的「完全相同调用」是两回事（改个参数就绕过了）。
            if (context.Policy.StaleProbe)
            {
                string resultKey = Fingerprint(resultSignature.ToString());
                if (state.SeenResults.Add(resultKey))
                {
                    state.StaleStreak = 0;
                    state.StaleNudges = 0;
                }
                else state.StaleStreak++;
                // shortcut: 指纹集只保留最近一批（超限清空重建），整轮不封顶会一直长
                if (state.SeenResults.Count > 400) state.SeenResults.Clear();
            }
            state.ExplorationStreak = calls.All(c => context.Tools.Find(c.Tool)?.IsReadOnly == true)
                ? state.ExplorationStreak + 1
                : 0;
            if (state.ExplorationStreak == 0) state.ExplorationNudges = 0;
            // 有效进展 = 本批里有非只读调用且至少一个成功；只读/失败都不算进展。
            bool batchMadeProgress = calls.Any(c => context.Tools.Find(c.Tool)?.IsReadOnly != true)
                && executed.Any(e => e.Result.Ok && e.Result.Pending == false);
            state.StepsSinceProgress = batchMadeProgress ? 0 : state.StepsSinceProgress + 1;

            // 真干成了一批活：早先「没有正文 / 被原生工具打断 / 只发原生工具」的追问计数从这里重新起算，
            // 别让它们把还在推进的会话推到收尾（2026-12-16 实测：中间用文本协议跑过 ListDir/ReadFile，计数仍累到上限）。
            if (executed.Any(e => e.Result.Ok))
            {
                state.EmptyRetries = 0;
                state.NativeOnlyRetries = 0;
            }
            state.LastBatchTool = calls[0].Tool;
            state.LastBatchCount = calls.Count;
            state.LastActionWasTools = true;
            state.ProgressChecked = false;

            if (notes.Count > 0) payloads.AddRange(notes);
            // 每批结果附一行进度事实：模型不必等 40 步/10 分钟一次的提示就知道自己花了多少步、过了多久
            if (context.Policy.StepNote)
            {
                int minutes = state.RunStartedAt is { } started
                    ? Math.Max(0, (int)(context.UtcNow() - started).TotalMinutes)
                    : 0;
                payloads.Add($"（系统提示）已用 {state.Step} 步 · 已跑 {minutes} 分钟。");
            }
            // 图片走附件通道：不进正文, 不计截断
            var attachments = executed.SelectMany(e => e.Result.Attachments ?? []).ToList();
            effects.Add(new AppendMessageEffect("user", string.Join("\n", payloads), attachments));
            return AgentStepResult.Continue(effects.ToArray());
        }

        /// <summary>
        /// 一次真实执行（含插件挂钩）：Before 可拒（当失败结果回给模型）或换参数，
        /// After 可换回填给模型的文本。挂钩抛异常一律当放行——它是可选增强，不许拖垮会话。
        /// 换过的参数照样进工具自己的 <see cref="OpenLoop.Core.Safety.WorkspaceScope"/> 与审批，
        /// 换过的文本照样过 <see cref="OpenLoop.Core.Tools.ToolText.Clip"/>，所以挂钩只能收紧不能放宽。
        /// </summary>
        private static async Task<AgentToolResult> ExecuteWithHooksAsync(
            AgentRunContext context, string tool, Dictionary<string, object> args, CancellationToken ct)
        {
            var current = new OpenLoop.Core.Tools.ToolHookCall { Tool = tool, Args = args };
            foreach (var hook in context.Hooks)
            {
                OpenLoop.Core.Tools.ToolHookVerdict verdict;
                try
                {
                    verdict = await hook.BeforeAsync(current, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch { continue; }

                if (verdict == null) continue;
                if (!string.IsNullOrWhiteSpace(verdict.DenyReason))
                    return AgentToolResult.Failure(verdict.DenyReason);
                if (verdict.Args is { Count: > 0 })
                    current = new OpenLoop.Core.Tools.ToolHookCall { Tool = tool, Args = verdict.Args };
            }

            var result = await ExecuteToolSafeAsync(context.Tools,
                new AgentToolCall { Tool = tool, Args = current.Args }, ct);

            foreach (var hook in context.Hooks)
            {
                string replaced;
                try
                {
                    replaced = await hook.AfterAsync(current, result, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch { continue; }

                if (replaced == null) continue;
                // 只换文本：受理标记、挂起名与附件都原样保留，挂钩改不了「这算不算完成」。
                if (!result.Ok) continue;
                result = new AgentToolResult
                {
                    Ok = true,
                    Data = replaced,
                    Pending = result.Pending,
                    PendingLabel = result.PendingLabel,
                    Attachments = result.Attachments
                };
            }

            return result;
        }

        private static async Task<AgentToolResult> ExecuteToolSafeAsync(
            OpenLoop.Core.Tools.ToolRegistry tools, AgentToolCall call, CancellationToken ct)
        {
            try
            {
                return await tools.ExecuteAsync(call.Tool, call.Args, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return AgentToolResult.Failure($"工具执行异常：{ex.Message}");
            }
        }

        private static async Task<(AgentToolResult Result, string RepairNote)> ExecuteWithArgRepairAsync(
            AgentState state, AgentRunContext context, AgentToolCall call, CancellationToken ct)
        {
            context.OnToolStart?.Invoke(call.Tool, call.Args);
            var toolResult = await ExecuteWithHooksAsync(context, call.Tool, call.Args, ct);

            string repairNote = null;
            if (context.Policy.ArgRepair && !toolResult.Ok && !state.StepLimitReached
                && AgentLoop.IsParameterError(toolResult.Error)
                && AgentLoop.TryRepairArgs(call.Args, toolResult.Error, out var repairedArgs, out string fixedDesc))
            {
                state.Result.Guards.ArgRepairAttempts++;
                string firstError = toolResult.Error;
                context.OnToolStart?.Invoke(call.Tool, repairedArgs);
                toolResult = await ExecuteWithHooksAsync(context, call.Tool, repairedArgs, ct);

                if (toolResult.Ok) state.Result.Guards.ArgRepairSuccesses++;
                repairNote = toolResult.Ok
                    ? $"（参数自动修正后重试成功：{fixedDesc}）"
                    : $"（参数自动修正后重试仍失败：{fixedDesc}；原始错误：{AgentLoop.Truncate(firstError, 300)}）";
            }

            return (toolResult, repairNote);
        }

        /// <summary>结果指纹（FNV-1a 64）：只用来判断「这批结果是不是见过」，不要求抗碰撞。</summary>
        private static string Fingerprint(string text)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in text)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }
            return hash.ToString("x16");
        }
    }

    internal sealed class ProgressGuardStep : IAgentStep
    {
        public string Name => "progress";

        public Task<AgentStepResult> RunAsync(AgentState state, AgentRunContext context, CancellationToken ct)
        {
            if (!state.LastActionWasTools || state.ProgressChecked)
                return Task.FromResult(AgentStepResult.Pass);

            if (!string.IsNullOrEmpty(state.PendingApproval) && !state.ApprovalGranted.HasValue)
                return Task.FromResult(AgentStepResult.Yield());

            if (state.ApprovalGranted.HasValue)
            {
                bool granted = state.ApprovalGranted.Value;
                state.ApprovalGranted = null;
                state.ProgressChecked = true;

                if (!granted)
                {
                    state.Result.Guards.ExplorationStops++;
                    return Task.FromResult(AgentStepResult.Complete(
                        new SetFinalAnswerEffect(
                            $"连续 {state.ExplorationStreak} 步仅执行只读侦察、未产生任何写操作，宿主两次提醒后仍无改观，判定为在原地打转，已停止。" +
                            "请直接给出要执行的具体动作或更明确的目标（例如具体文件、目录）。\n\n" +
                            GuardStopText.Progress(state)),
                        new SetGuardedStopEffect()));
                }

                state.Result.Guards.ExplorationContinues++;
                state.ExplorationStreak = 0;
                state.ExplorationNudges = 0;
                return Task.FromResult(AgentStepResult.Continue());
            }

            if (context.Policy.RepeatCallGuard
                && state.RepeatStreak >= Math.Max(2, context.Policy.MaxRepeatCalls))
            {
                state.ProgressChecked = true;

                // 刚被"临时禁用"拒收过：让模型先看到拒绝结果再决定换做法，不直接判停。
                if (state.LastBatchBanned)
                    return Task.FromResult(AgentStepResult.Continue());

                if (state.RepeatNudges < 2)
                {
                    state.RepeatNudges++;
                    state.Result.Guards.RepeatNudges++;
                    bool ban = state.RepeatNudges >= 2 && state.LastBatchCount == 1
                        && !string.IsNullOrEmpty(state.LastSignature);
                    if (ban)
                    {
                        state.BannedSignatures.Add(state.LastSignature);
                        state.Result.Guards.RepeatBans++;
                    }
                    return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user", ban
                        ? $"（系统提示·强制）你已连续 {state.RepeatStreak} 次发出完全相同的调用（{state.LastBatchTool}），结果也没有变化。" +
                          "该调用已被临时禁用一轮：下一次相同调用会被直接拒绝。请换工具、换参数，或直接给出结论。"
                        : $"（系统提示·强制）你已经连续 {state.RepeatStreak} 次发出完全相同的调用（{state.LastBatchTool}），" +
                          "返回结果也没有变化。再重复一次会被临时禁用。请先想清楚缺哪条信息，换一个工具或参数，或直接给出结论。")));
                }

                state.Result.Guards.RepeatCallStops++;
                return Task.FromResult(AgentStepResult.Complete(
                    new SetFinalAnswerEffect(
                        $"检测到连续 {state.RepeatStreak} 次完全相同的工具调用（{state.LastBatchTool} 等 {state.LastBatchCount} 个），" +
                        "判定为无进展，已停止以免空转。若确实需要反复等待，请在调用里声明轮询：" +
                        "{\"tool\":\"…\",\"args\":{…},\"poll\":{\"id\":\"wait-1\",\"max\":5}}。\n\n" +
                        GuardStopText.Progress(state)),
                    new SetGuardedStopEffect()));
            }

            // 无新信息：与「只读连续」不同，写不写代码都算，只要结果反复一样就是空转
            if (context.Policy.StaleProbe
                && state.StaleStreak >= Math.Max(2, context.Policy.MaxStaleBatches))
            {
                state.ProgressChecked = true;
                if (state.StaleNudges < 1)
                {
                    state.StaleNudges++;
                    state.Result.Guards.StaleNudges++;
                    return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                        $"（系统提示）最近 {state.StaleStreak} 批工具调用都没有拿到新信息（同样的结果反复出现）。" +
                        "先停下来写清：已经确认了什么、还缺哪一条信息；缺的若不影响结论就直接收尾，否则换一个真能拿到它的做法。")));
                }

                if (state.StaleStreak < Math.Max(4, context.Policy.MaxStaleBatches * 2))
                    return Task.FromResult(AgentStepResult.Continue());

                state.Result.Guards.StaleStops++;
                return Task.FromResult(AgentStepResult.Complete(
                    new SetFinalAnswerEffect(
                        $"连续 {state.StaleStreak} 批工具调用没有拿到任何新信息，判定为原地空转，已停止。\n\n" +
                        GuardStopText.Progress(state)),
                    new SetGuardedStopEffect()));
            }

            if (context.Policy.ExplorationGuard
                && state.ExplorationStreak >= Math.Max(2, context.Policy.MaxExplorationSteps))
            {
                if (state.ExplorationNudges < 2)
                {
                    state.ProgressChecked = true;
                    state.ExplorationNudges++;
                    state.Result.Guards.ExplorationNudges++;
                    string nudge = state.ExplorationNudges == 1
                        ? $"（系统提示）你已连续 {state.ExplorationStreak} 步只读侦察、没有任何写操作，可能是在原地打转。" +
                          "先停下来总结：已经确认了什么、还缺哪条信息、初步结论是什么；" +
                          "若确实只差一步就能动手，就直接输出那一个写操作（确切工具 + 参数），否则先把初步结论给出来。"
                        : "（系统提示·强制）仍未产生任何写操作，宿主已提醒过一次。现在必须给出结论：" +
                          "直接输出最终答复（已完成的部分 + 初步判断 + 还缺什么），不要再发只读侦察。";
                    return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user", nudge)));
                }

                string guardText =
                    $"已连续 {state.ExplorationStreak} 步只读侦察、未产生任何写操作，宿主已两次提醒仍无改观，可能是在原地打转。\n\n" +
                    "选「继续」= 允许再执行（护栏计数清零）；选「停止」= 立即停止。";

                if (state.StepLimitReached || context.ConfirmContinue == null)
                {
                    state.ProgressChecked = true;
                    state.Result.Guards.ExplorationStops++;
                    return Task.FromResult(AgentStepResult.Complete(
                        new SetFinalAnswerEffect(
                            $"连续 {state.ExplorationStreak} 步仅执行只读侦察、未产生任何写操作，宿主两次提醒后仍无改观，判定为在原地打转，已停止。" +
                            "请直接给出要执行的具体动作或更明确的目标（例如具体文件、目录）。\n\n" +
                            GuardStopText.Progress(state)),
                        new SetGuardedStopEffect()));
                }

                state.PendingApproval = guardText;
                return Task.FromResult(AgentStepResult.Yield());
            }

            state.ProgressChecked = true;
            return Task.FromResult(AgentStepResult.Continue());
        }
    }

    /// <summary>
    /// 步数/耗时自省：每跑到 <see cref="AgentPolicy.StepHintEvery"/> 步、或跑满
    /// <see cref="AgentPolicy.StepHintElapsedMinutes"/> 分钟，各提醒一次「已用 N 步 / 已跑 N 分钟」。
    /// 模型看不到自己花了多少步、多少时间，长任务里会一路只读侦察、空转到用户催；
    /// 提醒带的是新信息，不是重复上下文。同一轮内步数与耗时提醒只取先到的一个，避免同一步刷两条。
    /// </summary>
    internal sealed class StepHintStep : IAgentStep
    {
        public string Name => "step-hint";

        public Task<AgentStepResult> RunAsync(AgentState state, AgentRunContext context, CancellationToken ct)
        {
            int every = context.Policy.StepHintEvery;
            bool stepDue = every > 0 && state.Step >= every && state.Step >= state.StepHintAt;

            int elapsedMinutes = context.Policy.StepHintElapsedMinutes;
            DateTime now = context.UtcNow();
            // 首次运行先初始化计时起点（本轮从此刻起算），不立即提醒；到点后再推下一次。
            if (elapsedMinutes > 0 && state.StepHintElapsedAt == null)
                state.StepHintElapsedAt = (state.RunStartedAt ?? now).AddMinutes(elapsedMinutes);
            bool elapsedDue = elapsedMinutes > 0 && now >= state.StepHintElapsedAt.Value;

            if (!stepDue && !elapsedDue)
                return Task.FromResult(AgentStepResult.Pass);

            if (stepDue)
            {
                state.StepHintAt = state.Step + every;
                string note = $"（系统提示）已用 {state.Step} 步。若现在已经能回答就直接收尾；" +
                              "若还差具体某条信息，说明是哪一条、为什么必须拿到。";
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user", note)));
            }

            // 耗时提醒优先于步数提醒（长工具卡住时步数可能没涨，先让模型知道过了多久）。
            state.StepHintElapsedAt = now.AddMinutes(elapsedMinutes);
            string elapsedNote = $"（系统提示）本轮已跑 {elapsedMinutes} 分钟。若现在已经能回答就直接收尾；" +
                                 "若还差具体某条信息，说明是哪一条、为什么必须拿到。";
            return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user", elapsedNote)));
        }
    }

    /// <summary>
    /// 总步数检查点：warn 档提醒一次「先说结论或说明缺什么」，soft 档再收紧一次。
    /// 硬档不在这里——硬档由 ToolDispatchStep 直接拒收只读调用，这里只负责提示。
    /// </summary>
    internal sealed class StepCheckpointStep : IAgentStep
    {
        public string Name => "checkpoint";

        public Task<AgentStepResult> RunAsync(AgentState state, AgentRunContext context, CancellationToken ct)
        {
            int warn = context.Policy.StepCheckpointWarn;
            if (warn > 0 && !state.CheckpointWarned && state.Step >= warn)
            {
                state.CheckpointWarned = true;
                state.Result.Guards.CheckpointWarns++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    $"（系统提示）已用 {state.Step} 步。先用一句话写下「现在能回答什么、还缺什么」；" +
                    "缺的不是必需信息就直接收尾。")));
            }

            int soft = context.Policy.StepCheckpointSoft;
            if (soft > 0 && !state.CheckpointSoftNudged && state.Step >= soft)
            {
                state.CheckpointSoftNudged = true;
                state.Result.Guards.CheckpointSofts++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    $"（系统提示·强制）已用 {state.Step} 步。剩下的只读侦察只在「缺的那条信息影响结论」时才允许；" +
                    "否则直接给出结论，并说明哪部分还没做完。")));
            }

            return Task.FromResult(AgentStepResult.Pass);
        }
    }

    internal sealed class ToolBudgetStep : IAgentStep
    {
        public string Name => "budget";

        public Task<AgentStepResult> RunAsync(AgentState state, AgentRunContext context, CancellationToken ct)
        {
            if (!state.LastActionWasTools || !state.ProgressChecked)
                return Task.FromResult(AgentStepResult.Pass);

            state.LastActionWasTools = false;
            state.ProgressChecked = false;

            if (state.StepLimitReached)
            {
                if (TryExtendBudget(state, context, out string note))
                    return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user", note)));
                return Task.FromResult(AgentStepResult.Complete(
                    new SetBudgetExhaustedEffect(),
                    new SetFinalAnswerEffect(AgentLoop.BudgetText(state))));
            }

            return Task.FromResult(AgentStepResult.Continue());
        }

        /// <summary>到上限时自动追加步数（次数有上限）；返回 false 表示追加额度已用完。</summary>
        internal static bool TryExtendBudget(AgentState state, AgentRunContext context, out string note)
        {
            note = null;
            int step = context.Policy.BudgetExtendSteps;
            if (step <= 0 || state.MaxSteps <= 0
                || state.BudgetExtensions >= Math.Max(1, context.Policy.MaxBudgetExtensions))
                return false;

            state.BudgetExtensions++;
            state.MaxSteps += step;
            state.Result.Guards.BudgetExtensions++;
            note = $"（系统提示）已到单次任务步数上限，宿主自动追加 {step} 步" +
                   $"（第 {state.BudgetExtensions} 次，当前上限 {state.MaxSteps} 步）。请优先收尾：给出结果，或只做必须的动作。";
            return true;
        }
    }

    internal sealed class ResponseGuardStep : IAgentStep
    {
        /// <summary>被原生工具打断的空正文追问几次再收尾（共用 <see cref="AgentState.EmptyRetries"/> 的步数预算）。</summary>
        private const int InterruptedRetries = 2;

        /// <summary>连续几步只发原生工具（模型自己执行 read/grep）、不写正文时，追问几次再收尾。</summary>
        private const int NativeOnlyLimit = 6;

        public string Name => "response";

        public Task<AgentStepResult> RunAsync(AgentState state, AgentRunContext context, CancellationToken ct)
        {
            if (!state.PendingFinal)
                return Task.FromResult(AgentStepResult.Pass);

            state.PendingFinal = false;
            string content = state.PendingContent;
            string finishReason = state.PendingFinishReason;
            bool interrupted = state.PendingInterrupted;
            bool nativeSucceeded = state.PendingNativeSucceeded;
            state.PendingContent = null;
            state.PendingReasoning = null;
            state.PendingFinishReason = null;
            state.PendingInterrupted = false;
            state.PendingNativeSucceeded = false;

            // 安全回顾轮：允许空正文（模型该写一句结论，宿主收尾才兜底补），
            // 也不许把「回顾结论」当承诺/完成声明再纠一次——这一轮只做复核。
            if (IsSilentRound(state))
            {
                string kept = AgentLoop.StripFinalMarker(content);
                bool quiet = LlmTextSanitizer.StripSafetyLines(kept ?? "").Trim().Length == 0;
                return Task.FromResult(AgentStepResult.Complete(
                    new SetFinalAnswerEffect(quiet ? "" : kept!.Trim(), finishReason)));
            }

            // 模型显式收尾：标记优先于措辞启发式，并从最终正文里去掉
            bool markedFinal = AgentLoop.HasFinalMarker(content);
            content = AgentLoop.StripFinalMarker(content);

            bool contentEmpty = LlmTextSanitizer.StripSafetyLines(content ?? "").Trim().Length == 0;

            // 用户点了停止、插队了「立即发送」时的空正文是打断的副产物，不是模型没说话：
            // 不再追「你上一轮没有返回正文」，交给后面的 StopStep 收尾（用户反馈 2026-12-16）。
            if (contentEmpty && context.ShouldStop?.Invoke() == true)
                return Task.FromResult(AgentStepResult.Pass);

            // 原生工具这一轮真跑过（OpenCode 自己执行 read/grep，结果已作为 native: 步骤回灌历史）：
            // 模型是在干活，不是「没有返回正文」。按空正文追问/收尾会把还在推进的会话掐掉
            // （2026-12-16 实测：靠原生 read 读了一串 csproj 的会话被判「没有返回正文」后收尾，
            // 用户看到的是「还没有执行任何工具」）。只提醒它宿主工具要走文本协议，另算一份预算。
            if (contentEmpty && nativeSucceeded)
            {
                if (state.NativeOnlyRetries < NativeOnlyLimit && !state.StepLimitReached)
                {
                    state.NativeOnlyRetries++;
                    return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                        "（系统提示）你这一步只用了原生工具，没有写出正文（原生结果已作为 native: 步骤在上面）。"
                        + "原生工具只覆盖读/搜索；宿主自己的工具（写文件、跑命令、会话与账本）只在文本协议里，"
                        + "要调用就输出一行 tool-call: {\"tool\":\"<名称>\",\"args\":{...}}；"
                        + "要接着做下一步就写正文说明。")));
                }

                return Task.FromResult(AgentStepResult.Complete(
                    new SetFinalAnswerEffect(GuardStopText.NativeOnly(state)), new SetGuardedStopEffect()));
            }

            // 原生工具被拒/调用被宿主收住（连接被打断一类）：不是模型空回复，但也不能一步就结束整轮。
            // 被拒的原生调用与其结果已作为 native: 的 tool-call/tool-result 回灌历史，模型看到拒绝原因
            // 通常就会改用文本协议接上；追问两次后仍只有空正文，才按「提前收尾」交回
            // （用户反馈 2026-12-16：opencode 会话只撞了一次原生 shell 就被判收尾，任务停在半路）。
            if (contentEmpty && interrupted)
            {
                if (state.EmptyRetries < InterruptedRetries && !state.StepLimitReached)
                {
                    state.EmptyRetries++;
                    state.Result.Guards.EmptyRetries++;
                    return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                        "（系统提示）你上一步只调用了宿主不执行的原生工具（拒绝结果已在上面），没有写出正文，这一轮还在继续。"
                        + "请改用文本协议接着做：需要读写文件/跑命令就输出一行 tool-call: {\"tool\":\"<名称>\",\"args\":{...}} 并等 tool-result；"
                        + "不需要工具就直接给出答案。")));
                }

                return Task.FromResult(AgentStepResult.Complete(
                    new SetFinalAnswerEffect(GuardStopText.Interrupted(state)), new SetGuardedStopEffect()));
            }

            if (AgentToolCallParser.LooksLikeToolCallAttempt(content))
            {
                // 被输出上限截断的坏调用不是「写坏」：重发同一条只会再截一次，
                // 该提示模型拆小调用，也别把它算成模型不会用协议。
                bool truncated = AgentLoop.IsLengthFinish(finishReason);
                if (context.Policy.MalformedRetry
                    && state.MalformedRetries < context.Policy.MaxMalformedRetries
                    && !state.StepLimitReached)
                {
                    state.MalformedRetries++;
                    state.Result.Guards.MalformedRetries++;
                    return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                        truncated
                            ? "tool-result: {\"ok\":false,\"error\":\"上一条输出在工具调用中途被截断（达到输出上限），参数不完整。请把这次调用拆小、只保留必要参数后重新输出，或先给出已完成部分的结论。\"}"
                            : "tool-result: {\"ok\":false,\"error\":\"工具调用格式无效，JSON 无法解析。若这是 PowerShell 单行 -Command 拼多层引号/转义导致，请改用 WriteFile 把脚本写到 .openloop/tmp/ 下（UTF-8 BOM）再 powershell -NoP -File 执行，读 chats/*.json 用 ReadSession/ReadFile 的缓存路径，不要用 shell 解析。请重新输出一行合法 JSON（可跨行），格式：tool-call: {\\\"tool\\\":\\\"工具名\\\",\\\"args\\\":{...}}。\"}")));
                }

                // 停机也要留证据：只回一句「请更换模型」，原文一丢就再也查不出模型到底写了什么
                return Task.FromResult(AgentStepResult.Complete(
                    new SetFinalAnswerEffect(
                        (truncated
                            ? $"⚠ 模型连续 {state.MalformedRetries + 1} 次在工具调用中途被截断（达到输出上限），已停止本次执行。请把任务拆小，或换一个输出上限更高的模型。"
                            : $"⚠ 模型连续 {state.MalformedRetries + 1} 次输出无法解析的工具调用（JSON 格式错误，或泄漏原生 tool_calls / DSML 标记），已停止本次执行。请重试或更换模型。")
                        + PsCommandHint(content)
                        + "\n\n最后一次原始输出（供排查）：\n" + AgentLoop.Truncate(content?.Trim(), 2000)),
                    new SetGuardedStopEffect()));
            }

            if (context.Policy.ClaimGuard && state.ClaimNudges < 2
                && !state.AnyToolSucceeded && state.PendingBackground.Count == 0
                && !state.StepLimitReached && AgentLoop.LooksLikeCompletionClaim(content))
            {
                state.ClaimNudges++;
                state.Result.Guards.ClaimNudges++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    state.ClaimNudges == 1
                        ? "（系统提示）你这条回复声称已经完成了某个操作，但本轮没有任何工具成功执行。不要谎报完成：需要执行就输出一行 tool-call: {\"tool\":\"工具名\",\"args\":{...}}；确实不需要工具（纯回答/说明）就重写答案，明确说明「未执行任何操作」，且不要再出现「已写入/已修改/已完成」这类说法。"
                        : "（系统提示·强制）你又一次声称完成了操作，但没有任何工具成功执行。这是最后一次纠正：要么本条只输出 tool-call 去真正执行，要么把答案里所有「已完成/已写入/已修改/已生成」改写成「未执行」，并说明原因。")));
            }

            // 后台命令只拿到了受理确认：命令还在跑，不能当成「已完成」。
            // 判据是 PendingBackground（受理时记、回调回来时由宿主经 Inbox 销账），与 AnyToolSucceeded 无关——
            // 后台命令本来就不置 AnyToolSucceeded（见 ToolDispatchStep）。
            if (context.Policy.ClaimGuard && state.ClaimNudges < 2
                && state.PendingBackground.Count > 0
                && !state.StepLimitReached && AgentLoop.LooksLikeCompletionClaim(content))
            {
                state.ClaimNudges++;
                state.Result.Guards.ClaimNudges++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    "（系统提示）这些后台命令还没有结果，你只是收到了「已受理」的确认："
                    + string.Join("、", state.PendingBackground.Take(3))
                    + "。不要在它们回来之前宣称已经完成。要么继续做别的、等宿主把结果送回来；"
                    + "要么先读它们的输出文件确认进度，再说明当前状态（把「已完成」改成「已提交、结果待回」）。")));
            }

            // 自造收尾标记（如 [failed]/[done]）不是协议：轻提示一次，防止残留正文显示给用户
            if (state.MarkerNudges < 1 && !state.StepLimitReached && AgentLoop.HasFinalMarkerImpostor(content))
            {
                state.MarkerNudges++;
                state.Result.Guards.MarkerNudges++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    context.Reasoner is OpenAiCompatibleReasoner
                        // 原生工具通道不要求收尾标记：别把 [final] 的写法从这里又塞回去。
                        ? "（系统提示）你在回答末尾输出了方括号标记（如 [failed]/[done]）。这条通道不要求收尾标记：请重写最终回答，末尾不要带任何方括号标记；本轮失败就直接在正文里说明原因。"
                        : "（系统提示）你在回答末尾输出了自造的方括号标记（如 [failed]/[done]）。收尾标记只有 [final]：它只表示「已收尾」，不表示成败；本轮失败就直接在正文里说明失败原因，不要发明标记。请重写最终回答，末尾单独一行输出 [final]。")));
            }

            if (context.Policy.PromiseGuard
                && !markedFinal
                && state.PromiseNudges < context.Policy.MaxPromiseNudges
                && !state.StepLimitReached
                && AgentLoop.LooksLikeActionPromise(content))
            {
                state.PromiseNudges++;
                state.Result.Guards.PromiseNudges++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    state.PromiseNudges == 1
                        ? "（系统提示）你上一条只是说明将要执行某事，但没有实际调用工具。若仍需执行操作，请立即输出一行 tool-call: {\"tool\":\"工具名\",\"args\":{...}}；若已全部完成，请直接给出最终结果，不要回复「请稍候」这类占位说明。"
                        : "（系统提示·强制）最后一次：本条回复必须要么是 tool-call，要么是完整答案，禁止再出现「稍候/我将/让我看看」这类占位话术。")));
            }

            // 文本协议通道靠 [final] 认收尾（原生通道靠上游 finish_reason）：漏写时以宿主消息追问一次。
            // 不追问的话模型写完一句进度话就停，用户看到的是「静默停止」（2026-12-17 I-5224e191 实测两轮）。
            if (context.Policy.FinalMarkerGuard && !markedFinal && !contentEmpty
                && state.FinalMarkerNudges < 1 && !state.StepLimitReached
                && context.Reasoner is not OpenAiCompatibleReasoner)
            {
                state.FinalMarkerNudges++;
                state.Result.Guards.FinalMarkerNudges++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    "（系统提示）这条回复末尾缺少收尾标记。任务还没做完就接着输出下一行 tool-call；"
                    + "确实做完了就重写最终回答，并在最后一行单独输出 [final]。")));
            }

            // 这一轮刚开跑就又空：上一轮已经追问过同一件事（额度/连接失败后宿主自动续跑就是这种形态），
            // 同一条宿主提示连着发只会继续干扰模型，不再追问（用户反馈 2026-12-16）。
            if (state.EmptyRetries < 3 && !state.StepLimitReached && contentEmpty
                && !(state.EmptyRetries == 0 && NudgedRecently(state)))
            {
                state.EmptyRetries++;
                state.Result.Guards.EmptyRetries++;
                return Task.FromResult(AgentStepResult.Continue(new AppendMessageEffect("user",
                    state.EmptyRetries == 1
                        ? "（系统提示）你上一轮没有返回正文（只有安全判定或空内容）。请直接重写完整答案，不要输出安全判定。"
                        : "（系统提示·强制）又一次空正文。请直接回答用户的问题，或用 tool-call 继续任务；不要再输出安全判定/空白。")));
            }

            // 正文为空也要给一句可操作的提示：留一条空白回复等于静默中断。
            return Task.FromResult(AgentStepResult.Complete(new SetFinalAnswerEffect(
                GuardStopText.Answer(content, finishReason, state), finishReason)));
        }

        /// <summary>
        /// 这一轮是不是「允许空正文」的静默轮：安全回顾的结论本该写在正文里，模型的正文被清空时
        /// 宿主收尾补一句、空正文也不补「模型这次没有返回正文」。判据是开轮时那条用户消息的固定首句
        /// （<see cref="AgentState.SilentRound"/>），不按措辞猜、也不被轮内插入的工具结果带偏。
        /// </summary>
        internal static bool IsSilentRound(AgentState state) => state?.SilentRound == true;

        /// <summary>
        /// 最近几条消息里已经追问过「空正文」：只看消息尾部（相当于「短时间、短步数内」），
        /// 隔了很久再空仍然照常提醒——去重不是永久关闭这条护栏。
        /// </summary>
        private static bool NudgedRecently(AgentState state)
        {
            int from = Math.Max(0, state.Messages.Count - 6);
            for (int i = state.Messages.Count - 1; i >= from; i--)
            {
                var message = state.Messages[i];
                if (message?.Role != "user" || message.Content == null) continue;
                if (message.Content.StartsWith("（系统提示）你上一轮没有返回正文", StringComparison.Ordinal)
                    || message.Content.StartsWith("（系统提示·强制）又一次空正文", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 坏 JSON 重试/停机消息的附加提示：模型在 PowerShell 单行 -Command 里拼多层引号最容易翻车。
        /// 命中就提示改走「WriteFile 写 .ps1 再 -File 执行」（AGENTS.md 约定），把用户可见的「静默中断」
        /// 在第一时间纠正掉，而不是等连续 3 次才停机。
        /// </summary>
        private static string PsCommandHint(string content)
        {
            if (string.IsNullOrEmpty(content)) return "";
            if (content.Contains("powershell", StringComparison.OrdinalIgnoreCase)
                && content.Contains("-Command", StringComparison.OrdinalIgnoreCase)
                && (content.Contains("\\\\\"") || content.Contains("\\\\'") || content.Contains("$env:")))
                return " 另外：这条坏调用是 PowerShell 单行 -Command 里多层引号/转义导致的。别再用 -Command 拼复杂命令，" +
                    "改用 WriteFile 把脚本写到 .openloop/tmp/ 下（UTF-8 BOM）再 powershell -NoP -File 执行；" +
                    "读 chats/*.json 用 ReadSession/ReadFile 的缓存路径，不要用 shell 解析。";
            return "";
        }
    }
}
