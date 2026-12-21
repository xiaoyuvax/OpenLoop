namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 主循环的可调参数。每个开关对应账本里的一个具名特征（M2 起从账本加载）。
    /// 这里刻意不做接口：护栏之间不可互换，只需独立开关。
    /// </summary>
    public sealed class AgentPolicy
    {
        /// <summary>
        /// 本策略是否来自一份激活集（<see cref="Store.FeatureCatalog.PolicyFrom"/> 置 true）；
        /// 直接 new 的策略为 false。仅用来区分「激活集里没有这条 limit」与「激活集里有」：
        /// limit 类停用 = 不在激活集里，运行时按默认值（与 guard 类停用 = 关闭不同，见 docs/CONFORMANCE.md §2）。
        /// </summary>
        public bool HasActivation { get; set; }

        /// <summary>一轮最多的工具调用数（超了整批拒绝）。提示词与拒收报错共用，避免各写一份字面量；账本 limit.max_parallel 可调。</summary>
        public int MaxParallelCalls { get; set; } = 4;

        /// <summary>单次任务步数上限；0 或负数表示不设上限。</summary>
        public int MaxSteps { get; set; } = 0;
        public double CompressAt { get; set; } = 0.8;

        public bool RepeatCallGuard { get; set; } = true;

        /// <summary>连续完全相同调用的停止阈值：2 = 相同请求允许重试 1 次；改参数后计数自动刷新。</summary>
        public int MaxRepeatCalls { get; set; } = 2;

        public bool ExplorationGuard { get; set; } = true;
        public int MaxExplorationSteps { get; set; } = 30;

        /// <summary>结果指纹去重：连续几批工具调用都没拿到新结果就计为停滞（与写不写代码无关）。</summary>
        public bool StaleProbe { get; set; } = true;
        public int MaxStaleBatches { get; set; } = 6;

        /// <summary>按总步数的收尾检查点：软提示 / 二次收紧 / 只收写操作；0 = 关闭该档。</summary>
        public int StepCheckpointWarn { get; set; } = 30;
        public int StepCheckpointSoft { get; set; } = 60;
        public int StepCheckpointHard { get; set; } = 90;

        /// <summary>工具调用失败后让模型复述目标（「核验对象变了」这类跑偏就发生在失败之后）。</summary>
        public bool RefocusOnFail { get; set; } = true;
        public int MaxRefocusNudges { get; set; } = 3;

        public bool ClaimGuard { get; set; } = true;
        public bool PromiseGuard { get; set; } = true;

        /// <summary>「将要执行但未调用工具」的最大纠正次数（超过即按最终答案收尾）。</summary>
        public int MaxPromiseNudges { get; set; } = 2;

        /// <summary>
        /// 文本协议通道的最终回答漏写 [final] 时追问一次（每轮最多一次）。默认关闭，
        /// 真会话由 <see cref="Store.FeatureCatalog.PolicyOf"/> 打开：状态机单测直接 new 策略时不干扰既有脚本。
        /// </summary>
        public bool FinalMarkerGuard { get; set; }
        public bool ArgRepair { get; set; } = true;
        public bool MalformedRetry { get; set; } = true;
        public int MaxMalformedRetries { get; set; } = 3;

        /// <summary>单次轮询声明最多放行多少次（模型自报的 max 与此取小）。</summary>
        public int MaxPollRepeats { get; set; } = 10;

        /// <summary>全任务轮询放行总次数上限（所有签名合计）。</summary>
        public int MaxPollTotal { get; set; } = 20;

        /// <summary>步数上限到顶时每次自动追加的步数；&lt;=0 表示不追加。</summary>
        public int BudgetExtendSteps { get; set; } = 10;
        /// <summary>自动追加步数的最多次数；超出后按预算耗尽收尾。</summary>
        public int MaxBudgetExtensions { get; set; } = 3;

        /// <summary>
        /// 每跑到这么多步就提醒模型一次「已用 N 步」；壳里「让他收尾」按钮读的是账本
        /// limit.steps_hint（<see cref="Store.FeatureCatalog.StepsHintOf"/>），与这里是同一个账本值。
        /// 0 = 关闭。模型自己看不到步数，长任务里会一路只读侦察空转到用户催。
        /// </summary>
        public int StepHintEvery { get; set; } = 40;

        /// <summary>本轮跑满这么多分钟也提醒一次（与步数提醒同一步只提醒一次）；0 = 关闭。</summary>
        public int StepHintElapsedMinutes { get; set; } = 10;

        /// <summary>
        /// 每批工具结果末尾附一行「已用 N 步 · 已跑 M 分钟」：模型每步都能看见，不必等步数提示。
        /// 账本 guard.step_note 可关闭。
        /// </summary>
        public bool StepNote { get; set; } = true;

        /// <summary>回填给模型的单条工具结果上限（UTF-8 字节；行数上限固定 2000，对齐 OpenCode 的 tool_output）。</summary>
        public int ToolResultLimit { get; set; } = Tools.ToolText.ModelBytes;

        /// <summary>Puppet 单次响应上限（UTF-8 字节；默认与 ToolResultLimit 同源，账本 limit.puppet_result 可单独收紧）。</summary>
        public int PuppetResultLimit { get; set; } = Tools.ToolText.ModelBytes;

        /// <summary>
        /// 是否把全局安装的插件工具接进本轮（账本 limit.global_plugins，默认用；0 = 只用工作区插件）。
        /// Worker 与 Loop 同一口径。
        /// </summary>
        public bool GlobalPlugins { get; set; } = true;

        /// <summary>
        /// 单次任务的输出 token 总预算 = 上下文窗口 × 这个倍数（思维链 + 正文 + 工具片段合计）。
        /// 刻意给大：长思考不该被一个小上限砍掉，只防「一路吐到几十万字」这种失控。
        /// &lt;=0 表示不设输出预算。
        /// </summary>
        public double OutputTokenRatio { get; set; } = 8;

        /// <summary>压缩时保留最近的条数：留多少条原文给模型。</summary>
        public int CompressKeepMessages { get; set; } = AgentContext.KeepRecentMessages;

        /// <summary>压缩时尾部保留的估算 token 预算（还要按窗口大小钳制，见 TailTokenBudget）。</summary>
        public int CompressKeepTokens { get; set; } = AgentContext.KeepRecentTokens;

        /// <summary>服务端报上下文超限后「压缩再试」的次数；0 表示不重试。</summary>
        public int CompressRetries { get; set; } = 2;

        /// <summary>连接层失败时一直重试到连上（判据 IsConnectFailure）。</summary>
        public bool ConnectRetry { get; set; } = true;

        /// <summary>重试退避起点（秒）；前三次都用它。</summary>
        public int ConnectRetryBaseSeconds { get; set; } = 5;

        /// <summary>重试退避封顶（秒）。</summary>
        public int ConnectRetryMaxSeconds { get; set; } = 300;

        /// <summary>免费额度耗尽后交给 ConnMan 换节点自愈。</summary>
        public bool FreeLimitRecovery { get; set; } = true;

        /// <summary>退化输出（词沙拉/复读）整段丢弃后的重试次数；用尽按已跑进度收尾。</summary>
        public int MaxDegenerateRetries { get; set; } = 2;

        /// <summary>运行中多久没有思维链/工具输出就标成「睡眠」（秒）；0 表示不标。</summary>
        public int SilenceSleepSeconds { get; set; } = 300;

        /// <summary>静默多久断开当前请求并自动续跑：没有错误号的计时型自愈。</summary>
        public bool SilenceRecovery { get; set; } = true;

        public int SilenceRecoverSeconds { get; set; } = 900;

        /// <summary>同一条静默链上最多自动续跑几次；用户再发消息后重新计数。</summary>
        public int MaxSilenceRecoveries { get; set; } = 3;

        /// <summary>按上下文窗口算出单次任务的输出 token 预算；&lt;=0 表示不限。</summary>
        public int OutputTokenBudgetFor(int contextLimit)
        {
            if (OutputTokenRatio <= 0 || contextLimit <= 0) return 0;
            return (int)Math.Min(int.MaxValue, contextLimit * OutputTokenRatio);
        }
    }
}
