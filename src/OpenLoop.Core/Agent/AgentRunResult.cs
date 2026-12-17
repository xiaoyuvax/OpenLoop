namespace OpenLoop.Core.Agent
{
    /// <summary>Agent 循环执行结果。</summary>
    public sealed class AgentRunResult
    {
        public string FinalAnswer { get; set; }

        /// <summary>本轮结束时的完整消息列表（含工具调用与结果），宿主用它落盘做重放。</summary>
        public List<Messages.LlmMessage> Transcript { get; set; }

        /// <summary>上游结束原因（content_filter/refusal 等），用于区分『被拦截』与『空返回』。</summary>
        public string FinishReason { get; set; }
        public List<AgentStepRecord> Steps { get; } = [];
        public bool BudgetExhausted { get; set; }
        public decimal? ChatCost { get; set; }
        public bool Compressed => Guards.Compressions > 0;

        /// <summary>本轮最后一次补全前实测的输入占用（上游 usage.prompt_tokens；通道不报时退回本地估算），供界面算占比。</summary>
        public int? ContextTokens { get; set; }

        /// <summary>用户请求停止后，在下一轮开始前终止。</summary>
        public bool StoppedByUser { get; set; }

        /// <summary>护栏判定无进展/格式持续错误而主动停机（不是用户停止，也不是预算耗尽）。</summary>
        public bool StoppedByGuard { get; set; }

        /// <summary>本轮护栏/恢复机制命中计数，用于评估参数调整（只观测，不参与决策）。</summary>
        public AgentGuardStats Guards { get; } = new();

        /// <summary>本轮最后一次压缩（自动压缩）：宿主按宿主消息展示摘要，不进模型上下文。</summary>
        public AgentCompaction Compaction { get; set; }

        /// <summary>本轮护栏注入的「（系统提示）…」消息与到达时的步号：宿主按步锚点摆在思维链中间，不堆到轮末。</summary>
        public List<AgentSystemHint> SystemHints { get; } = [];
    }

    public sealed class AgentSystemHint
    {
        public int Step { get; init; }
        public string Text { get; init; }
    }

    public sealed class AgentGuardStats
    {
        public int RepeatCallStops { get; set; }
        public int RepeatNudges { get; set; }
        public int RepeatBans { get; set; }
        public int ExplorationStops { get; set; }
        public int ExplorationContinues { get; set; }
        public int ExplorationNudges { get; set; }
        public int ClaimNudges { get; set; }
        public int PromiseNudges { get; set; }
        public int MarkerNudges { get; set; }

        /// <summary>文本协议通道最终回答漏写 [final]、被宿主追问一次的次数。</summary>
        public int FinalMarkerNudges { get; set; }
        public int EmptyRetries { get; set; }
        public int MalformedRetries { get; set; }

        /// <summary>坏 JSON 在本地修复成功、直接执行掉的次数。</summary>
        public int MalformedRepairs { get; set; }

        /// <summary>轮询声明放行的次数（被封顶削减的声明也计入）。</summary>
        public int PollExemptions { get; set; }

        /// <summary>步数上限自动追加的次数。</summary>
        public int BudgetExtensions { get; set; }
        public int ArgRepairAttempts { get; set; }
        public int ArgRepairSuccesses { get; set; }
        public int Compressions { get; set; }

        /// <summary>输出退化/思维链发散重试用尽后，按柔性收尾结束的次数（不是失败）。</summary>
        public int DegenerateStops { get; set; }

        /// <summary>上游网关持续回流式错误、重发用尽后按柔性收尾结束的次数（不是失败）。</summary>
        public int UpstreamFailures { get; set; }

        /// <summary>Output token budget exhausted (per-task cap); budget-style stop, not a failure.</summary>
        /// <summary>输出 token 预算耗尽（单任务上限）：预算型停机，不算失败。</summary>
        public int OutputBudgetStops { get; set; }

        /// <summary>结果无新信息（换参数读到同样的内容）：提醒与停机次数。</summary>
        public int StaleNudges { get; set; }
        public int StaleStops { get; set; }

        /// <summary>总步数检查点命中次数：软提示 / 收紧提示 / 硬档拒收。</summary>
        public int CheckpointWarns { get; set; }
        public int CheckpointSofts { get; set; }
        public int CheckpointHardStops { get; set; }

        /// <summary>工具失败后要求复述目标的次数。</summary>
        public int RefocusNudges { get; set; }
    }
}
