using OpenLoop.Core.Messages;

namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 状态机在步骤之间共享的状态。消息是主状态；其余字段只保存跨步骤需要的
    /// 计数与待处理项。当前为进程内状态，宿主可自行把 Messages 与 Pending* 落盘。
    /// </summary>
    public sealed class AgentState
    {
        public AgentState(IEnumerable<LlmMessage> history, string userMessage)
        {
            Messages = new List<LlmMessage>(history ?? []);
            if (!string.IsNullOrEmpty(userMessage))
                Messages.Add(new LlmMessage("user", userMessage));
            SilentRound = OpenLoop.Core.Safety.SecurityReview.IsReviewPrompt(userMessage);
        }

        public List<LlmMessage> Messages { get; }

        /// <summary>
        /// 开轮时那条用户消息就是「允许空正文」的静默轮（安全回顾）：模型可以只写一句结论，
        /// 宿主收尾时若一个字都没有才补一句。构造时定一次——轮内插入的工具结果不该改变这一轮的语义。
        /// </summary>
        public bool SilentRound { get; init; }

        public AgentRunResult Result { get; } = new();

        /// <summary>当前是第几轮模型调用（从 0 开始，InferenceStep 进入时 +1）。</summary>
        public int Step { get; set; }

        /// <summary>下一次「已用 N 步」提示的步数：到点提醒一次后按间隔往后推。</summary>
        public int StepHintAt { get; set; }

        /// <summary>下一次「已跑 N 分钟」提示的墙钟时间（UTC）；到点提醒一次后按间隔往后推。</summary>
        public DateTime? StepHintElapsedAt { get; set; }

        /// <summary>本轮开始推理的时刻（UTC）：工具结果附注「已跑 M 分钟」以它为起点。</summary>
        public DateTime? RunStartedAt { get; set; }

        public int MaxSteps { get; set; } = new AgentPolicy().MaxSteps;

        /// <summary>MaxSteps ≤ 0 表示不设上限；到限判断只走这一处。</summary>
        public bool StepLimitReached => MaxSteps > 0 && Step >= MaxSteps;

        public string LastSignature { get; set; }

        /// <summary>上一批工具结果的内容签名：只有「同一调用 + 结果没变」才算空转（轮询不会被误判）。</summary>
        public string LastResultSignature { get; set; }

        public int RepeatStreak { get; set; }
        public int RepeatNudges { get; set; }

        /// <summary>已提醒过一次的重复调用签名：下一批同样的调用直接拒绝执行。</summary>
        public HashSet<string> BannedSignatures { get; } = new(StringComparer.Ordinal);

        /// <summary>轮询额度：按调用签名计（换 id 不增加额度）。</summary>
        public Dictionary<string, AgentPollGrant> PollGrants { get; } = new(StringComparer.Ordinal);

        /// <summary>上一批里是否有调用因重复被临时禁用（用于给模型一次改做法的机会）。</summary>
        public bool LastBatchBanned { get; set; }

        /// <summary>全任务已放行的轮询次数（所有签名合计）。</summary>
        public int PollTotal { get; set; }

        public int ExplorationStreak { get; set; }
        public int ExplorationNudges { get; set; }

        /// <summary>自上次有效进展以来的步数，只增不减；有效进展（写操作成功）才清零。</summary>
        public int StepsSinceProgress { get; set; }

        /// <summary>最近几批工具结果的指纹：同一批结果重复出现（换参数读到同样的内容）计为「没有新信息」。</summary>
        public HashSet<string> SeenResults { get; } = new(StringComparer.Ordinal);

        /// <summary>连续几批没有新信息；拿到新结果就清零。</summary>
        public int StaleStreak { get; set; }
        public int StaleNudges { get; set; }

        /// <summary>本步数检查点已提醒过的档位（warn / soft 各一次）。</summary>
        public bool CheckpointWarned { get; set; }
        public bool CheckpointSoftNudged { get; set; }

        /// <summary>工具失败后已要求复述目标的次数；每轮上限由策略给出。</summary>
        public int RefocusNudges { get; set; }
        public int MalformedRetries { get; set; }
        public int PromiseNudges { get; set; }
        public int ClaimNudges { get; set; }
        public int MarkerNudges { get; set; }

        /// <summary>文本协议通道漏写 [final] 时已追问的次数（每轮最多一次）。</summary>
        public int FinalMarkerNudges { get; set; }
        public bool AnyToolSucceeded { get; set; }

        /// <summary>
        /// 已受理、还没回结果的后台命令（label）：回调回来时由宿主经 <see cref="AgentRunContext.Inbox"/> 销账。
        /// 非空时模型不能把「命令还在跑」说成「已经完成」（见 ClaimGuard）。
        /// </summary>
        public HashSet<string> PendingBackground { get; } = new(StringComparer.Ordinal);
        public int EmptyRetries { get; set; }

        /// <summary>步数上限已自动追加的次数。</summary>
        public int BudgetExtensions { get; set; }

        /// <summary>Tokens spent on model output so far (sum of TokensOut). Drives OutputTokenBudget.</summary>
        public int SpentOutputTokens { get; set; }

        /// <summary>本轮自动修复了坏 JSON 后回给模型的一句说明（ToolDispatch 消费）。</summary>
        public string PendingRepairNote { get; set; }

        /// <summary>服务端上下文超限后已强制压缩的次数（压缩无效时防止无限重试）。</summary>
        public int ContextOverflows { get; set; }

        /// <summary>
        /// 本轮最后一次模型调用前实测的输入 token（上游 usage.prompt_tokens；通道不报时为本地估算）。
        /// 压缩判据与界面占比都用它，避免本地估算（代码/路径 0.25/字）与上游真实 token 严重脱节。
        /// </summary>
        public int? LastPromptTokens { get; set; }

        /// <summary>输出复读（退化）后重发同一请求的次数（重发无效时防止无限重试）。</summary>
        public int DegenerateRetries { get; set; }

        public string PendingContent { get; set; }
        public string PendingReasoning { get; set; }
        public string PendingFinishReason { get; set; }
        public List<AgentToolCall> PendingCalls { get; set; } = [];
        public bool PendingFinal { get; set; }

        /// <summary>这一次模型调用是被宿主侧收住的（用户停止、原生工具被拒/取消），不是模型自己没说话。</summary>
        public bool PendingInterrupted { get; set; }

        /// <summary>这一次模型调用里原生工具真的跑成功了（OpenCode 自己执行 read/grep 之类，结果经 ExtraMessages 回灌）。</summary>
        public bool PendingNativeSucceeded { get; set; }

        /// <summary>连续几步只发原生工具、既没正文也没文本协议调用；模型给出正文或协议调用就清零。</summary>
        public int NativeOnlyRetries { get; set; }

        public bool LastActionWasTools { get; set; }
        public bool ProgressChecked { get; set; }
        public string LastBatchTool { get; set; }
        public int LastBatchCount { get; set; }

        /// <summary>等待宿主确认的文本；非空时状态机停在 Yielded。</summary>
        public string PendingApproval { get; set; }

        /// <summary>宿主对 PendingApproval 的答复，由下一次 ProgressGuardStep 消费。</summary>
        public bool? ApprovalGranted { get; set; }

        public bool NeedsInference
            => Messages.Count > 0
               && string.Equals(Messages[^1].Role, "user", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>一次轮询声明在宿主侧的额度账。</summary>
    public sealed class AgentPollGrant
    {
        public string Id { get; set; }
        public int Allowed { get; set; }
        public int Used { get; set; }
    }
}
