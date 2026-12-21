using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// 种子特征与「激活记录 → 运行时形态」的映射。
    /// 映射表是代码，因为消费者是代码（规范 §5.3：表示形式由消费者决定）。
    /// </summary>
    public static class FeatureCatalog
    {
        public const string RepeatCall = "guard.repeat_call";
        public const string Exploration = "guard.exploration";
        public const string Claim = "guard.claim";
        public const string Promise = "guard.promise";
        public const string ArgRepair = "repair.args";
        public const string MalformedRetry = "retry.malformed";
        public const string ConnectRetry = "guard.connect_retry";
        public const string FreeLimit = "guard.free_limit";
        public const string Degenerate = "guard.degenerate";
        public const string MaxSteps = "limit.steps";
        public const string ToolResultLimit = "limit.tool_result";

        /// <summary>一轮最多并行工具调用数（超了整批拒绝；提示词与执行端共用同一个实例取值）。</summary>
        public const string MaxParallel = "limit.max_parallel";

        public const int DefaultMaxParallel = 4;

        /// <summary>
        /// limit 类停用（不在激活集里）时运行时的并行上限：不是旧值 4（停用 ≠ 静默回落默认值），
        /// 也不是 1（会让并行调用整批被拒），而是「停用即放宽」的宽松值。见 docs/CONFORMANCE.md §2「激活集」。
        /// </summary>
        public const int DefaultMaxParallelWhenDisabled = 8;

        /// <summary>Puppet 单次响应上限（字节）；会话板/日志/截图 base64 都可能很长，与普通工具结果分开调。</summary>
        public const string PuppetResultLimit = "limit.puppet_result";
        public const string CompressAt = "compress.at";
        public const string OutputTokenRatio = "limit.output_tokens";
        public const string MentionTurns = "limit.mention_turns";
        public const string Poll = "limit.poll";
        public const string BudgetExtend = "limit.budget_extend";
        public const string CompressKeep = "compress.keep";
        public const string CompressRetry = "compress.retry";

        /// <summary>收起来的「网页」页闲置多少分钟后销毁 WebView2 实例（分钟）。</summary>
        public const string BrowserIdle = "limit.browser_idle";

        /// <summary>工具闪现区节拍（毫秒）：没有正文、也没有工具行时，思维链尾部半行多久刷一次。</summary>
        public const string FlashInterval = "limit.flash_interval";

        /// <summary>步数提示间隔：每跑到这个步数就提醒模型一次「已用 N 步」，同时是壳里「让他收尾」按钮的出现阈值；0 = 关闭。</summary>
        public const string StepsHint = "limit.steps_hint";

        /// <summary>耗时提示间隔（分钟）：跑满这么多分钟提醒模型一次「本轮已跑 N 分钟」；0 = 关闭。</summary>
        public const string StepsHintMinutes = "limit.steps_hint_minutes";

        public const int DefaultMentionTurns = 6;
        public const int DefaultBrowserIdleMinutes = 30;

        /// <summary>
        /// 会话在 A/I 内存里空闲多少分钟后把轮次从内存释放（分钟）；0 = 关闭。
        /// 释放前先落盘，之后发消息/读轮次按对话文件重建（F-37d32f82）。
        /// </summary>
        public const string SessionIdle = "limit.session_idle";

        public const int DefaultSessionIdleMinutes = 30;
        public const int DefaultFlashInterval = 500;
        public const int DefaultStepsHint = 100;
        public const int DefaultStepsHintMinutes = 10;

        /// <summary>无新信息停滞：连续多少批工具结果与历史重复就算停滞（与写不写代码无关）。</summary>
        public const string StaleProbe = "guard.stale_probe";

        /// <summary>按总步数的收尾检查点：warn / soft 两档提示，hard 档只收写操作（0 = 关闭该档）。</summary>
        public const string StepCheckpoint = "guard.step_checkpoint";

        /// <summary>每批工具结果末尾附一行「已用 N 步 · 已跑 M 分钟」：模型每步都看得见，不必等步数提示。</summary>
        public const string StepNote = "guard.step_note";

        /// <summary>工具调用失败后让模型复述目标再继续（防止「核验对象被偷换」）。</summary>
        public const string RefocusOnFail = "guard.refocus_on_fail";

        public const int DefaultMaxStaleBatches = 6;
        public const int DefaultCheckpointWarn = 30;
        public const int DefaultCheckpointSoft = 60;
        public const int DefaultCheckpointHard = 90;
        public const int DefaultMaxRefocusNudges = 3;

        /// <summary>中途快照的节流间隔（秒）：整轮跑很久时按它落一次盘，崩溃最多丢这一段进度。</summary>
        public const string CheckpointInterval = "limit.checkpoint_interval";

        /// <summary>评测快照时间窗（天）：超过且不被 case 引用的 eval 快照 ref 清理（docs/DESIGN-HARNESS-EVOLUTION.md §6.2）。</summary>
        public const string EvalSnapshotDays = "limit.eval_snapshot_days";

        public const int DefaultEvalSnapshotDays = 7;

        public const int DefaultCheckpointSeconds = 60;

        /// <summary>一轮 WebFetch 的抓取次数上限：查外部资料密集的任务（库源码、文档比对）8 次很快用满。</summary>
        public const string WebFetches = "limit.web_fetches";

        /// <summary>是否接全局安装的插件（1 = 用，0 = 只用工作区插件）；Worker 与 Loop 同一口径。</summary>
        public const string GlobalPlugins = "limit.global_plugins";

        /// <summary>Puppet 端口池大小（从 9090 起）：正式壳 + 一批 Bot 同时在场时用得上。</summary>
        public const string PuppetPorts = "limit.puppet_ports";

        public const int DefaultWebFetches = 8;

        /// <summary>运行中多久没有思维链/工具输出就标成「睡眠」（秒）：用户据此发现可能卡住的会话。</summary>
        public const string SilenceSleep = "limit.silence_sleep";

        public const int DefaultSilenceSleepSeconds = 300;

        /// <summary>静默到多久就断开当前请求并自动续跑（秒）；靠计时而非错误号触发的自愈。</summary>
        public const string SilenceRecover = "guard.silence_recover";

        public const int DefaultSilenceRecoverSeconds = 900;
        public const int DefaultMaxSilenceRecoveries = 3;

        public static IReadOnlyList<FeatureRecord> SeedFeatures() =>
        [
            new FeatureRecord
            {
                Id = RepeatCall, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型连续用完全相同的参数调用同一工具，步数被白白烧掉。",
                Payload = J(new { enabled = true, max = 2 })
            },
            new FeatureRecord
            {
                Id = Exploration, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型连续只读侦察、迟迟不落笔，任务停在原地。",
                Payload = J(new { enabled = true, max = 30 })
            },
            new FeatureRecord
            {
                Id = Claim, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型没调用任何工具就声称已写入/已修改，结果不可信。",
                Payload = J(new { enabled = true })
            },
            new FeatureRecord
            {
                Id = Promise, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型只回「请稍候」这类占位话术，不真正执行。",
                Payload = J(new { enabled = true, max = 2 })
            },
            new FeatureRecord
            {
                Id = ArgRepair, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型把参数类型写错导致工具失败，本可自愈的一次错误却中断任务。",
                Payload = J(new { enabled = true })
            },
            new FeatureRecord
            {
                Id = MalformedRetry, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型输出半截 JSON，工具调用解析失败，整轮直接作废。",
                Payload = J(new { enabled = true, max = 2 })
            },
            new FeatureRecord
            {
                Id = ConnectRetry, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "连接层失败（拒绝连接、DNS、重置）直接判本轮失败，网络恢复后任务已经从零开始。",
                Payload = J(new { enabled = true, @base = 5, max = 300 })
            },
            new FeatureRecord
            {
                Id = FreeLimit, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "免费模型额度耗尽后会话停在错误上，用户得自己换节点再喊「继续」。",
                Payload = J(new { enabled = true })
            },
            new FeatureRecord
            {
                Id = Degenerate, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型吐词沙拉/复读时整轮作废，几十步进度全丢；无限重试又会一直烧钱。",
                Payload = J(new { enabled = true, max = 2 })
            },
            new FeatureRecord
            {
                Id = MaxSteps, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "任务无进展时限不住步数，成本失控。",
                Payload = J(new { value = 0 })
            },
            new FeatureRecord
            {
                Id = BudgetExtend, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "步数到顶就收尾，还在推进的长任务被砍断；无限续跑又会耗尽成本。",
                Payload = J(new { steps = 10, max = 3 })
            },
            new FeatureRecord
            {
                Id = ToolResultLimit, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "单个工具结果过长，挤占上下文、推高成本。",
                Payload = J(new { value = Tools.ToolText.ModelBytes })
            },
            new FeatureRecord
            {
                Id = PuppetResultLimit, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "Puppet 单次响应过长（会话板、日志、截图 base64），挤占上下文。",
                Payload = J(new { value = Tools.ToolText.ModelBytes })
            },
            new FeatureRecord
            {
                Id = OutputTokenRatio, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "模型单步思考一路发散、把几十万 token 的思考吐进上下文，成本与界面一起失控。",
                Payload = J(new { value = 8 })
            },
            new FeatureRecord
            {
                Id = CompressAt, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "上下文超过窗口后请求直接失败。",
                Payload = J(new { value = 0.8 })
            },
            new FeatureRecord
            {
                Id = CompressKeep, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "压缩保留太多等于没压；保留太少，模型忘了刚做过什么。",
                Payload = J(new { messages = AgentContext.KeepRecentMessages, tokens = AgentContext.KeepRecentTokens })
            },
            new FeatureRecord
            {
                Id = CompressRetry, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "服务端上下文上限比配置低时，压缩一次不够就整轮失败。",
                Payload = J(new { max = 2 })
            },
            new FeatureRecord
            {
                Id = Poll, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "声明轮询等结果时次数没有上限，一次任务把步数全耗在等待上。",
                Payload = J(new { max = 10, total = 20 })
            },
            new FeatureRecord
            {
                Id = MaxParallel, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "模型一轮并行工具调用过多时结果回填体积爆炸、挤爆上下文；写死在源码里没法按工作区配置与演化。",
                Payload = J(new { value = DefaultMaxParallel })
            },
            new FeatureRecord
            {
                Id = MentionTurns, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "@ 引用会话后，查阅工具（ReadSession）默认返回的轮数：少了看不懂，多了挤占本轮上下文。",
                Payload = J(new { value = DefaultMentionTurns })
            },
            new FeatureRecord
            {
                Id = BrowserIdle, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "「网页」页关掉后 WebView2 实例一直占着内存与浏览器进程，闲置久了也不回收。",
                Payload = J(new { value = DefaultBrowserIdleMinutes })
            },
            new FeatureRecord
            {
                Id = SessionIdle, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "A/I 内存里所有会话常驻全部轮次（几十个 idle 会话累积到 GB 级），闲置久了也不释放。",
                Payload = J(new { value = DefaultSessionIdleMinutes })
            },
            new FeatureRecord
            {
                Id = FlashInterval, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "工具闪现区的节拍：太快只是白刷界面，太慢用户就以为卡住了。",
                Payload = J(new { value = DefaultFlashInterval })
            },
            new FeatureRecord
            {
                Id = StepsHint, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "模型看不到自己已经跑了多少步，长任务里会一路只读侦察、空转上百步；用户也没有「让它收尾」的入口。",
                Payload = J(new { value = DefaultStepsHint })
            },
            new FeatureRecord
            {
                Id = StepsHintMinutes, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "长工具卡住时步数不涨，模型不知道已经过了多久，一路等下去。",
                Payload = J(new { value = DefaultStepsHintMinutes })
            },
            new FeatureRecord
            {
                Id = CheckpointInterval, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "一轮跑十几二十分钟却只在收尾落盘：进程崩了就整段丢失。快照太频繁又白写几十 MB 的对话文件。",
                Payload = J(new { value = DefaultCheckpointSeconds })
            },
            new FeatureRecord
            {
                Id = EvalSnapshotDays, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "真实任务评测的终点快照（refs/openloop/eval/*）过期该留多久：太久占 git 对象，太短没法从历史重提评测。",
                Payload = J(new { value = DefaultEvalSnapshotDays })
            },
            new FeatureRecord
            {
                Id = WebFetches, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "查外部资料密集的任务（查库源码、比对文档）一轮 8 次很快用满，被迫中断改道；写死在源码里也没法按工作区配置与演化。",
                Payload = J(new { value = DefaultWebFetches })
            },
            new FeatureRecord
            {
                Id = GlobalPlugins, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "全局安装的插件工具对所有工作区生效，但有的工作区（如只读检视、评测）不该带进来；写死在装配里没法按工作区启闭。",
                Payload = J(new { value = 1 })
            },
            new FeatureRecord
            {
                Id = SilenceSleep, Kind = "limit", Source = "user", CreatedAt = Now(),
                Problem = "会话运行中长时间没有思维链与工具输出，用户从标签页看不出它可能卡住了。",
                Payload = J(new { value = DefaultSilenceSleepSeconds })
            },
            new FeatureRecord
            {
                Id = SilenceRecover, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型连接挂住后既没有输出也没有错误号，整轮会一直静默下去，用户只能手动停止再喊继续。",
                Payload = J(new { enabled = true, after = DefaultSilenceRecoverSeconds, max = DefaultMaxSilenceRecoveries })
            },
            new FeatureRecord
            {
                Id = StaleProbe, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型反复读同一份没变的文件或目录，换个 offset 就绕过「完全相同调用」的判据，一路空转到上百步。",
                Payload = J(new { enabled = true, max = DefaultMaxStaleBatches })
            },
            new FeatureRecord
            {
                Id = StepCheckpoint, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "长任务跑到上百步仍不停：模型看不到总步数，旧判据只看「连续只读」，写一次就清零。",
                Payload = J(new
                {
                    warn = DefaultCheckpointWarn,
                    soft = DefaultCheckpointSoft,
                    hard = DefaultCheckpointHard
                })
            },
            new FeatureRecord
            {
                Id = StepNote, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "模型看不到自己花了多少步、过了多久，只靠 40 步/10 分钟一次的提示才知道；工具结果里带一行事实更及时。",
                Payload = J(new { enabled = true })
            },
            new FeatureRecord
            {
                Id = RefocusOnFail, Kind = "guard", Source = "user", CreatedAt = Now(),
                Problem = "工具调用失败（例如查会话没找到）后，模型不报告失败而是换一件事继续做，实际核验对象与目标不一致。",
                Payload = J(new { enabled = true, max = DefaultMaxRefocusNudges })
            },
            new FeatureRecord
            {
                Id = "rule.read_before_write", Kind = "rule", Source = "user", CreatedAt = Now(),
                Problem = "不先读现场就写，覆盖掉不知道的内容。",
                Payload = JsonSerializer.SerializeToElement("写文件前先用 ListDir / ReadFile 看清现场；不确定是否存在或内容时，先读再改。")
            },
            new FeatureRecord
            {
                Id = "rule.answer_first", Kind = "rule", Source = "user", CreatedAt = Now(),
                Problem = "回答绕圈子，用户要翻过三段铺垫才看到结论。",
                Payload = JsonSerializer.SerializeToElement("最终回答先给结论或结果，再给依据与后续建议。")
            },
            new FeatureRecord
            {
                Id = "rule.ask_when_unsure", Kind = "rule", Source = "user", CreatedAt = Now(),
                Problem = "参数拿不准时硬猜，产生删除或覆盖这类破坏性操作。",
                Payload = JsonSerializer.SerializeToElement("可能删除或覆盖内容、且参数拿不准时，先问一句再动手。")
            }
        ];

        public static ActivationRecord SeedActivation() => new()
        {
            Version = 1,
            At = Now(),
            By = "user",
            Note = "v0 默认集",
            Features =
            [
                Ref(RepeatCall, ("enabled", true), ("max", 2)),
                Ref(Exploration, ("enabled", true), ("max", 30)),
                Ref(Claim, ("enabled", true)),
                Ref(Promise, ("enabled", true), ("max", 2)),
                Ref(ArgRepair, ("enabled", true)),
                Ref(MalformedRetry, ("enabled", true), ("max", 2)),
                Ref(ConnectRetry, ("enabled", true), ("base", 5), ("max", 300)),
                Ref(FreeLimit, ("enabled", true)),
                Ref(Degenerate, ("enabled", true), ("max", 2)),
                Ref(MaxSteps, ("value", 0)),
                Ref(BudgetExtend, ("steps", 10), ("max", 3)),
                Ref(ToolResultLimit, ("value", Tools.ToolText.ModelBytes)),
                Ref(PuppetResultLimit, ("value", Tools.ToolText.ModelBytes)),
                Ref(OutputTokenRatio, ("value", 8)),
                Ref(CompressAt, ("value", 0.8)),
                Ref(CompressKeep, ("messages", AgentContext.KeepRecentMessages), ("tokens", AgentContext.KeepRecentTokens)),
                Ref(CompressRetry, ("max", 2)),
                Ref(Poll, ("max", 10), ("total", 20)),
                Ref(MaxParallel, ("value", DefaultMaxParallel)),
                Ref(MentionTurns, ("value", DefaultMentionTurns)),
                Ref(BrowserIdle, ("value", DefaultBrowserIdleMinutes)),
                Ref(SessionIdle, ("value", DefaultSessionIdleMinutes)),
                Ref(FlashInterval, ("value", DefaultFlashInterval)),
                Ref(StepsHint, ("value", DefaultStepsHint)),
                Ref(StepsHintMinutes, ("value", DefaultStepsHintMinutes)),
                Ref(CheckpointInterval, ("value", DefaultCheckpointSeconds)),
                Ref(EvalSnapshotDays, ("value", DefaultEvalSnapshotDays)),
                Ref(WebFetches, ("value", DefaultWebFetches)),
                Ref(GlobalPlugins, ("value", 1)),
                Ref(SilenceSleep, ("value", DefaultSilenceSleepSeconds)),
                Ref(SilenceRecover, ("enabled", true), ("after", DefaultSilenceRecoverSeconds), ("max", DefaultMaxSilenceRecoveries)),
                Ref(StaleProbe, ("enabled", true), ("max", DefaultMaxStaleBatches)),
                Ref(StepCheckpoint, ("warn", DefaultCheckpointWarn), ("soft", DefaultCheckpointSoft), ("hard", DefaultCheckpointHard)),
                Ref(StepNote, ("enabled", true)),
                Ref(RefocusOnFail, ("enabled", true), ("max", DefaultMaxRefocusNudges)),
                Ref("rule.read_before_write"),
                Ref("rule.answer_first"),
                Ref("rule.ask_when_unsure")
            ]
        };

        public static AgentPolicy PolicyFrom(
            ActivationRecord activation, IReadOnlyDictionary<string, FeatureRecord> features)
        {
            var policy = new AgentPolicy
            {
                HasActivation = activation != null,
                RepeatCallGuard = false,
                ExplorationGuard = false,
                ClaimGuard = false,
                PromiseGuard = false,
                ArgRepair = false,
                MalformedRetry = false,
                StaleProbe = false,
                StepNote = false,
                RefocusOnFail = false,
                StepCheckpointWarn = 0,
                StepCheckpointSoft = 0,
                StepCheckpointHard = 0,
                FinalMarkerGuard = true
            };
            if (activation == null) return policy;

            foreach (var reference in activation.Features)
            {
                if (reference?.Id == null || !features.TryGetValue(reference.Id, out var feature)) continue;
                switch (reference.Id)
                {
                    case RepeatCall:
                        policy.RepeatCallGuard = Flag(reference, feature, "enabled");
                        policy.MaxRepeatCalls = Number(reference, feature, "max", policy.MaxRepeatCalls);
                        break;
                    case Exploration:
                        policy.ExplorationGuard = Flag(reference, feature, "enabled");
                        policy.MaxExplorationSteps = Number(reference, feature, "max", policy.MaxExplorationSteps);
                        break;
                    case Claim:
                        policy.ClaimGuard = Flag(reference, feature, "enabled");
                        break;
                    case Promise:
                        policy.PromiseGuard = Flag(reference, feature, "enabled");
                        policy.MaxPromiseNudges = Number(reference, feature, "max", policy.MaxPromiseNudges);
                        break;
                    case ArgRepair:
                        policy.ArgRepair = Flag(reference, feature, "enabled");
                        break;
                    case MalformedRetry:
                        policy.MalformedRetry = Flag(reference, feature, "enabled");
                        policy.MaxMalformedRetries = Number(reference, feature, "max", policy.MaxMalformedRetries);
                        break;
                    case ConnectRetry:
                        policy.ConnectRetry = Flag(reference, feature, "enabled");
                        policy.ConnectRetryBaseSeconds = Number(reference, feature, "base", policy.ConnectRetryBaseSeconds);
                        policy.ConnectRetryMaxSeconds = Number(reference, feature, "max", policy.ConnectRetryMaxSeconds);
                        break;
                    case FreeLimit:
                        policy.FreeLimitRecovery = Flag(reference, feature, "enabled");
                        break;
                    case Degenerate:
                        policy.MaxDegenerateRetries = Flag(reference, feature, "enabled")
                            ? Number(reference, feature, "max", policy.MaxDegenerateRetries)
                            : 0;
                        break;
                    case SilenceSleep:
                        policy.SilenceSleepSeconds = Number(reference, feature, "value", policy.SilenceSleepSeconds);
                        break;
                    case SilenceRecover:
                        policy.SilenceRecovery = Flag(reference, feature, "enabled");
                        policy.SilenceRecoverSeconds = Number(reference, feature, "after", policy.SilenceRecoverSeconds);
                        policy.MaxSilenceRecoveries = Number(reference, feature, "max", policy.MaxSilenceRecoveries);
                        break;
                    case MaxSteps:
                        policy.MaxSteps = Number(reference, feature, "value", policy.MaxSteps);
                        break;
                    case StaleProbe:
                        policy.StaleProbe = Flag(reference, feature, "enabled");
                        policy.MaxStaleBatches = Number(reference, feature, "max", policy.MaxStaleBatches);
                        break;
                    case StepCheckpoint:
                        // 三项都按默认值兜底：激活集只写 warn 时不应把 soft/hard 一起归零
                        policy.StepCheckpointWarn = Number(reference, feature, "warn", DefaultCheckpointWarn);
                        policy.StepCheckpointSoft = Number(reference, feature, "soft", DefaultCheckpointSoft);
                        policy.StepCheckpointHard = Number(reference, feature, "hard", DefaultCheckpointHard);
                        break;
                    case StepNote:
                        policy.StepNote = Flag(reference, feature, "enabled");
                        break;
                    case RefocusOnFail:
                        policy.RefocusOnFail = Flag(reference, feature, "enabled");
                        policy.MaxRefocusNudges = Number(reference, feature, "max", policy.MaxRefocusNudges);
                        break;
                    case StepsHint:
                        policy.StepHintEvery = Number(reference, feature, "value", policy.StepHintEvery);
                        break;
                    case StepsHintMinutes:
                        policy.StepHintElapsedMinutes = Number(reference, feature, "value", policy.StepHintElapsedMinutes);
                        break;
                    case ToolResultLimit:
                        policy.ToolResultLimit = Number(reference, feature, "value", policy.ToolResultLimit);
                        break;
                    case PuppetResultLimit:
                        policy.PuppetResultLimit = Number(reference, feature, "value", policy.PuppetResultLimit);
                        break;
                    case GlobalPlugins:
                        policy.GlobalPlugins = Number(reference, feature, "value", policy.GlobalPlugins ? 1 : 0) != 0;
                        break;
                    case OutputTokenRatio:
                        policy.OutputTokenRatio = Real(reference, feature, "value", policy.OutputTokenRatio);
                        break;
                    case CompressAt:
                        policy.CompressAt = Real(reference, feature, "value", policy.CompressAt);
                        break;
                    case CompressKeep:
                        policy.CompressKeepMessages = Number(reference, feature, "messages", policy.CompressKeepMessages);
                        policy.CompressKeepTokens = Number(reference, feature, "tokens", policy.CompressKeepTokens);
                        break;
                    case CompressRetry:
                        policy.CompressRetries = Number(reference, feature, "max", policy.CompressRetries);
                        break;
                    case Poll:
                        policy.MaxPollRepeats = Number(reference, feature, "max", policy.MaxPollRepeats);
                        policy.MaxPollTotal = Number(reference, feature, "total", policy.MaxPollTotal);
                        break;
                    case MaxParallel:
                        policy.MaxParallelCalls = Math.Clamp(Number(reference, feature, "value", policy.MaxParallelCalls), 1, 16);
                        break;
                    case BudgetExtend:
                        policy.BudgetExtendSteps = Number(reference, feature, "steps", policy.BudgetExtendSteps);
                        policy.MaxBudgetExtensions = Number(reference, feature, "max", policy.MaxBudgetExtensions);
                        break;
                }
            }
            return policy;
        }

        /// <summary>按工作区账本取运行时策略；账本缺失或读失败用默认（只读，不建目录）。</summary>
        public static AgentPolicy PolicyOf(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return new AgentPolicy { FinalMarkerGuard = true };
            try
            {
                var ledger = Ledger.Open(workspace);
                return PolicyFrom(ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal));
            }
            catch
            {
                // 账本读不到：与「激活集空」同口径（全部护栏关闭），不能当成「种子默认值」——那会让关掉的护栏复活
                return PolicyFrom(null, null);
            }
        }

        /// <summary>步数提示间隔（0 = 关闭）：读工作区账本 limit.steps_hint，读不到用默认（只读，不建目录）。</summary>
        public static int StepsHintOf(string workspace)
        {
            int fallback = DefaultStepsHint;
            if (string.IsNullOrWhiteSpace(workspace)) return fallback;
            try
            {
                var ledger = Ledger.Open(workspace);
                return Math.Clamp(ValueOf(ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal),
                    StepsHint, fallback), 0, 500);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>评测快照时间窗（天）：读工作区账本 limit.eval_snapshot_days，读不到用默认 7（只读，不建目录）。</summary>
        public static int EvalSnapshotDaysOf(string workspace)
        {
            int fallback = DefaultEvalSnapshotDays;
            if (string.IsNullOrWhiteSpace(workspace)) return fallback;
            try
            {
                var ledger = Ledger.Open(workspace);
                return Math.Clamp(ValueOf(ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal),
                    EvalSnapshotDays, fallback), 0, 90);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>一轮 WebFetch 的抓取上限：读工作区账本 limit.web_fetches，读不到用默认（只读，不建目录）。</summary>
        public static int WebFetchesOf(string workspace)
        {
            int fallback = DefaultWebFetches;
            if (string.IsNullOrWhiteSpace(workspace)) return fallback;
            try
            {
                var ledger = Ledger.Open(workspace);
                return Math.Clamp(ValueOf(ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal),
                    WebFetches, fallback), 1, 100);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>会话查阅工具（ReadSession）默认返回的轮数：读工作区账本 limit.mention_turns，读不到用默认（只读，不建目录）。</summary>
        public static int SessionReadTurnsOf(string workspace)
        {
            int fallback = DefaultMentionTurns;
            if (string.IsNullOrWhiteSpace(workspace)) return fallback;
            try
            {
                var ledger = Ledger.Open(workspace);
                return Math.Clamp(ValueOf(ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal),
                    MentionTurns, fallback), 1, SessionQuery.MaxCount);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>
        /// 会话在 A/I 内存里空闲多少分钟后释放轮次：读工作区账本 limit.session_idle，读不到用默认 30 分钟。
        /// 0 = 关闭（不释放）；上限 1440 分钟（一天）。只读，不建目录。
        /// </summary>
        public static int SessionIdleMinutesOf(string workspace)
        {
            int fallback = DefaultSessionIdleMinutes;
            if (string.IsNullOrWhiteSpace(workspace)) return fallback;
            try
            {
                var ledger = Ledger.Open(workspace);
                return Math.Clamp(ValueOf(ledger.Current,
                    ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal),
                    SessionIdle, fallback), 0, 1440);
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>读激活集里某个 limit 特征的 value；读不到用 fallback（壳侧数值也走账本演进）。</summary>
        public static int ValueOf(
            ActivationRecord activation, IReadOnlyDictionary<string, FeatureRecord> features,
            string id, int fallback)
        {
            if (activation == null) return fallback;
            var reference = activation.Features.FirstOrDefault(r => r?.Id == id);
            if (reference?.Id == null || !features.TryGetValue(id, out var feature)) return fallback;
            return Number(reference, feature, "value", fallback);
        }

        /// <summary>按激活顺序取出规则文本（顺序即提示词顺序）。</summary>
        public static IReadOnlyList<string> RulesFrom(
            ActivationRecord activation, IReadOnlyDictionary<string, FeatureRecord> features)
        {
            var rules = new List<string>();
            if (activation == null) return rules;

            foreach (var reference in activation.Features)
            {
                if (reference?.Id == null || !features.TryGetValue(reference.Id, out var feature)) continue;
                if (feature.Kind != "rule" || feature.Payload.ValueKind != JsonValueKind.String) continue;
                string text = feature.Payload.GetString();
                if (!string.IsNullOrWhiteSpace(text)) rules.Add(text.Trim());
            }
            return rules;
        }

        private static FeatureRef Ref(string id, params (string Name, object Value)[] parameters) => new()
        {
            Id = id,
            Params = parameters.Length == 0
                ? null
                : parameters.ToDictionary(p => p.Name, p => J(p.Value))
        };

        private static JsonElement J(object value) => value switch
        {
            bool b => JsonSerializer.SerializeToElement(b),
            int i => JsonSerializer.SerializeToElement(i),
            double d => JsonSerializer.SerializeToElement(d),
            string s => JsonSerializer.SerializeToElement(s),
            _ => JsonSerializer.SerializeToElement(value)
        };

        private static bool Flag(FeatureRef reference, FeatureRecord feature, string name)
        {
            if (reference.Params != null && reference.Params.TryGetValue(name, out var own)
                && own.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return own.GetBoolean();
            return feature.Payload.ValueKind == JsonValueKind.Object
                && feature.Payload.TryGetProperty(name, out var fallback)
                && fallback.ValueKind is JsonValueKind.True or JsonValueKind.False
                && fallback.GetBoolean();
        }

        private static int Number(FeatureRef reference, FeatureRecord feature, string name, int fallback)
        {
            if (reference.Params != null && reference.Params.TryGetValue(name, out var own)
                && own.ValueKind == JsonValueKind.Number && own.TryGetInt32(out int value))
                return value;
            if (feature.Payload.ValueKind == JsonValueKind.Object
                && feature.Payload.TryGetProperty(name, out var def)
                && def.ValueKind == JsonValueKind.Number && def.TryGetInt32(out int fallbackValue))
                return fallbackValue;
            return fallback;
        }

        private static double Real(FeatureRef reference, FeatureRecord feature, string name, double fallback)
        {
            if (reference.Params != null && reference.Params.TryGetValue(name, out var own)
                && own.ValueKind == JsonValueKind.Number && own.TryGetDouble(out double value))
                return value;
            if (feature.Payload.ValueKind == JsonValueKind.Object
                && feature.Payload.TryGetProperty(name, out var def)
                && def.ValueKind == JsonValueKind.Number && def.TryGetDouble(out double fallbackValue))
                return fallbackValue;
            return fallback;
        }

        private static string Now() => DateTimeOffset.UtcNow.ToString("O");
    }
}
