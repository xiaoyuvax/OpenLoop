using System.Text;

namespace OpenLoop.Core.Agent
{
    /// <summary>聊天区的分段方式（设置项「流式输出样式」）。</summary>
    public enum PhaseStyle
    {
        /// <summary>按轮：正文出现即分段，工具行与思维混在同一折叠区（旧行为）。</summary>
        Round,

        /// <summary>按步：一次模型请求一段，工具行进折叠区。</summary>
        Step,

        /// <summary>按步：一次模型请求一段，工具行按发生顺序进正文。</summary>
        StepTools,
    }

    /// <summary>
    /// 一次运行里「思维片段 → 工具调用 → 正文」的先后顺序。旧数据只存了 ReasoningText / ToolLines
    /// 两段文本，时序在采集时就丢了；这里在回调发生的当下按块记下来，供聊天窗口交替展示。
    /// </summary>
    public sealed class RunTimeline
    {
        /// <summary>顺序块：思维（默认）、工具行、正文（作为分段边界）、步边界标记（Step &gt; 0）。</summary>
        private sealed class Block
        {
            public bool Tool;
            public bool Answer;
            /// <summary>步边界标记（一次模型请求开始）：不承载文本，只用来切段。</summary>
            public int Step;
            public readonly StringBuilder Text = new();
        }

        private readonly List<Block> _blocks = [];
        private int _step;

        /// <summary>Render() 的缓存：内容没变（<see cref="Version"/> 没动）就复用上次拼好的文本。</summary>
        private readonly object _renderGate = new();
        private int _renderVersion = -1;
        private string _renderCache;

        /// <summary>内容变更计数：宿主据此判断分段要不要重建（SyncPhases 的脏标记）。</summary>
        public int Version { get; private set; }

        public bool IsEmpty => _blocks.Count == 0;
        /// <summary>已开始的模型请求数（= 步数）。</summary>
        public int StepCount => _step;

        /// <summary>记一步开始（一次模型请求）。分段按它切；不产生文本。</summary>
        public void Step()
        {
            Version++;
            _blocks.Add(new Block { Step = ++_step });
        }

        /// <summary>追加思维流片段；与上一块连续时并入同一块，正文之后的思维另起一块。</summary>
        public void Thinking(string piece)
        {
            if (string.IsNullOrEmpty(piece)) return;
            if (_blocks.Count == 0 || _blocks[^1].Tool || _blocks[^1].Answer || _blocks[^1].Step > 0)
                _blocks.Add(new Block());
            Version++;
            _blocks[^1].Text.Append(piece);
        }

        /// <summary>追加正文片段；正文之前的思维/工具到此收尾，之后再出现思维就落到新的一段。</summary>
        public void Answer(string piece)
        {
            if (string.IsNullOrEmpty(piece)) return;
            if (_blocks.Count == 0 || !_blocks[^1].Answer)
                _blocks.Add(new Block { Answer = true });
            Version++;
            _blocks[^1].Text.Append(piece);
        }

        /// <summary>记一次已完成的工具调用（一行）。</summary>
        public void Tool(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            var block = new Block { Tool = true };
            block.Text.Append(line);
            Version++;
            _blocks.Add(block);
        }

        /// <summary>流式重发前丢弃已生成的思维片段，避免重发后重复。</summary>
        public void DropThinking()
        {
            if (_blocks.Count > 0 && !_blocks[^1].Tool && _blocks[^1].Step == 0) _blocks.RemoveAt(_blocks.Count - 1);
        }

        /// <summary>按发生顺序拼成文本（只含思维与工具，正文另走分段渲染）；工具块用空行隔开。</summary>
        public string Render()
        {
            // 会话快照每 250ms 投影一次全部历史轮：内容没变就别重复拼接（长会话里这是实打实的 GC 压力）
            lock (_renderGate)
            {
                if (_renderVersion == Version && _renderCache != null) return _renderCache;
                var sb = new StringBuilder();
                foreach (var block in _blocks)
                {
                    if (block.Answer || block.Step > 0) continue;
                    if (sb.Length > 0) sb.Append("\n\n");
                    sb.Append(block.Text.ToString().TrimEnd());
                }
                _renderCache = sb.ToString();
                _renderVersion = Version;
                return _renderCache;
            }
        }

        /// <summary>设置项文本 → 分段方式；认不出就按轮（旧行为）。</summary>
        public static PhaseStyle StyleOf(string text) => (text ?? "").Trim().ToLowerInvariant() switch
        {
            "step" => PhaseStyle.Step,
            "step-tools" => PhaseStyle.StepTools,
            _ => PhaseStyle.Round
        };

        /// <summary>
        /// 按分段方式切分：（起始步号、跨了几步、本段的思维与工具、本段的正文）。
        /// 步号 0 = 不分步（按轮），界面据此不标「第 N 步」。始终至少一段。
        /// <paramref name="splitAtSteps"/> = 必须切段的步号（带步锚点的宿主消息：压缩摘要、后台回调等）：
        /// 命中这些步就在步边界强制分段，提示才能插在思维链中间，后面的思维另起折叠区。
        /// </summary>
        public List<(int Step, int StepSpan, string Thinking, string Answer)> RenderPhases(
            PhaseStyle style = PhaseStyle.Round, IReadOnlyCollection<int> splitAtSteps = null)
            => style == PhaseStyle.Round ? RenderRoundPhases(splitAtSteps) : RenderStepPhases(style, splitAtSteps);

        /// <summary>
        /// 按轮（旧行为）：正文之后又出现思维/工具就另起一段。
        /// 正文停在句子中间时不分段：模型常在答案写到一半时插一次工具调用，断在这里会把一句话劈到两个折叠区之间。
        /// 每段携带本段内容开始时已发起的模型请求数作为锚点（宿主消息按 Step 落到对应段后），
        /// 但 StepSpan 保持 0 = 按轮：界面据此不显示「第 N 步」，观感与旧行为一致。
        /// </summary>
        private List<(int Step, int StepSpan, string Thinking, string Answer)> RenderRoundPhases(
            IReadOnlyCollection<int> splitAtSteps)
        {
            var phases = new List<(int Step, int StepSpan, string Thinking, string Answer)>();
            var thinking = new StringBuilder();
            var answer = new StringBuilder();
            int step = 0, phaseStep = 0;
            bool started = false;
            foreach (var block in _blocks)
            {
                if (block.Step > 0)
                {
                    // 宿主消息锚在这一步之后：即使正文停在半句也切，否则它只能落到整轮末尾（用户反馈）
                    if (splitAtSteps != null && splitAtSteps.Contains(block.Step)
                        && (thinking.Length > 0 || answer.Length > 0))
                    {
                        phases.Add((phaseStep, 0, thinking.ToString().TrimEnd(), answer.ToString()));
                        thinking.Clear();
                        answer.Clear();
                        started = false;
                    }
                    step = block.Step;
                    continue;
                }
                if (!started) { phaseStep = step; started = true; }
                if (block.Answer)
                {
                    answer.Append(block.Text);
                    continue;
                }
                if (answer.Length > 0 && EndsAtBreak(answer))
                {
                    phases.Add((phaseStep, 0, thinking.ToString().TrimEnd(), answer.ToString()));
                    thinking.Clear();
                    answer.Clear();
                    phaseStep = step; started = true;   // 当前非正文块开启下一段
                }
                if (thinking.Length > 0) thinking.Append("\n\n");
                thinking.Append(block.Text.ToString().TrimEnd());
            }
            // 强制分段正好落在最后一步、后面没有内容时不留空段（提示仍排在这一段之后）
            if (thinking.Length > 0 || answer.Length > 0 || phases.Count == 0)
                phases.Add((phaseStep, 0, thinking.ToString().TrimEnd(), answer.ToString()));
            return phases;
        }

        /// <summary>
        /// 按步：一次模型请求一段。步边界落在半句中间时并到下一段（模型常写完半句就去调工具，
        /// 回来接着写），所以段数可能少于步数，用 StepSpan 标出这一段的步范围。
        /// </summary>
        private List<(int Step, int StepSpan, string Thinking, string Answer)> RenderStepPhases(
            PhaseStyle style, IReadOnlyCollection<int> splitAtSteps)
        {
            var phases = new List<(int Step, int StepSpan, string Thinking, string Answer)>();
            var thinking = new StringBuilder();
            var answer = new StringBuilder();
            int step = 0, span = 0;
            bool open = false, toolTail = false;
            foreach (var block in _blocks)
            {
                if (block.Step > 0)
                {
                    // 有正文、且正文停在自然断点才切；工具行在正文档（StepTools）里本身就是一行的断点。
                    // 宿主消息锚在这一步之后时无论如何都切：它必须紧跟这一步的内容，不能压到整轮末尾（用户反馈）。
                    bool breakNow = (splitAtSteps != null && splitAtSteps.Contains(block.Step))
                        || answer.Length == 0 || EndsAtBreak(answer)
                        || (style == PhaseStyle.StepTools && toolTail);
                    bool hasContent = thinking.Length > 0 || answer.Length > 0;
                    if (open && hasContent && breakNow)
                    {
                        phases.Add((step, span, thinking.ToString().TrimEnd(), answer.ToString()));
                        thinking.Clear();
                        answer.Clear();
                        open = false;
                    }
                    if (!open) { step = block.Step; span = 1; open = true; }
                    else span = block.Step - step + 1;
                    continue;
                }
                if (block.Answer)
                {
                    // 正文直接接在工具行后面的话先换行（StepTools：工具行在正文档里自成一行）
                    if (toolTail && answer.Length > 0 && answer[^1] != '\n') answer.Append('\n');
                    answer.Append(block.Text);
                    open = true;
                    toolTail = false;
                    continue;
                }
                // 工具行：StepTools 进正文（与正文同序），其余进折叠区；只有工具行才让下一段正文另起一行
                if (block.Tool)
                {
                    if (style == PhaseStyle.StepTools)
                    {
                        if (answer.Length > 0 && answer[^1] != '\n') answer.Append('\n');
                        answer.Append(block.Text.ToString().TrimEnd());
                    }
                    else
                    {
                        if (thinking.Length > 0) thinking.Append("\n\n");
                        thinking.Append(block.Text.ToString().TrimEnd());
                    }
                    open = true;
                    toolTail = true;
                    continue;
                }
                // 思维块：任何样式都进折叠区；不会被当成工具尾巴往正文里塞换行
                if (thinking.Length > 0) thinking.Append("\n\n");
                thinking.Append(block.Text.ToString().TrimEnd());
                open = true;
            }
            // 强制分段正好落在最后一步、后面没有内容时不留空段（提示仍排在这一段之后）
            if (open && (thinking.Length > 0 || answer.Length > 0))
                phases.Add((step, span, thinking.ToString().TrimEnd(), answer.ToString()));
            if (phases.Count == 0) phases.Add((step, span, "", ""));
            return phases;
        }

        /// <summary>正文是否停在自然断点（换行、句末标点或代码块收尾）；停在词/半句中间就不让工具把正文切断。</summary>
        private static bool EndsAtBreak(StringBuilder text)
        {
            string raw = text.ToString();
            if (raw.EndsWith("\n", StringComparison.Ordinal)) return true;
            string trimmed = raw.TrimEnd();
            return trimmed.Length == 0
                || trimmed.EndsWith("```", StringComparison.Ordinal)
                || "。！？!?；;：:.…".Contains(trimmed[^1]);
        }

        /// <summary>
        /// 收尾补齐：流式节流窗口里最后一段正文没喂进时间线，按最终正文把尾巴补进最后一个正文块。
        /// 最终正文与已采集正文对不上（工具调用夹在中间、供应商清洗等）时不补，保持已采的样子。
        /// </summary>
        public void FeedAnswerTail(string finalAnswer)
        {
            if (string.IsNullOrEmpty(finalAnswer)) return;
            var concat = new StringBuilder();
            foreach (var block in _blocks)
                if (block.Answer) concat.Append(block.Text);
            string have = concat.ToString();
            if (finalAnswer.Length <= have.Length) return;
            if (!finalAnswer.StartsWith(have, StringComparison.Ordinal)) return;
            Answer(finalAnswer[have.Length..]);
        }
    }
}
