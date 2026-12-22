using OpenLoop.Core.Safety;
using OpenLoop.Core.Tools.Builtin;
using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Sessions
{
    /// <summary>
    /// Worker / Loop 共用的会话状态：两边原本各有一份逐字段相同的私有 <c>Session</c>，
    /// 增删字段时容易只改一边。角色差异只有轮次类型（<typeparamref name="TTurn"/>）与各自专有的运行期字段。
    /// </summary>
    internal class HostSession<TTurn> where TTurn : SessionTurn
    {
        public string Id { get; init; }
        /// <summary>
        /// 会话类型：worker（默认）| bot。Bot 会话每次启动新建、存工作区、工具与命令都裁过
        /// （见 docs/DESIGN-BOT-MODE.md §3）。写进快照与会话索引，供界面区分第三种会话类型。
        /// </summary>
        public string Mode { get; init; } = SessionModes.Worker;

        /// <summary>评测会话标记（docs/DESIGN-HARNESS-EVOLUTION.md §6.5）：B 面 Worker 会话带它，资格判定直接排除，不靠标题判断。</summary>
        public string EvalRole { get; set; }
        public string EvalCaseId { get; set; }
        public bool EvalVerdictRequested { get; set; }

        /// <summary>B 面会话的来源工作区（case / 报告 / findings 都写在真实工作区，沙箱里写不到）。</summary>
        public string EvalWorkspace { get; set; }
        public string Workspace { get; init; }
        public string Model { get; set; }
        public string Effort { get; set; }
        public string ImageModel { get; set; }

        /// <summary>会话标题（chats/index.json 或 loops.json 里那份）：首轮收尾自动生成后写回这里，
        /// 快照带上它，开着的标签页与 Web 才能跟着换标题。</summary>
        public string Title { get; set; }

        /// <summary>
        /// 这个会话已经自动试过几次标题：失败（免费额度耗尽、429、上游报错）是一次性的，
        /// 只在首轮试一次就放弃会让会话永远停在占位标题上；每轮都试又会白打模型。
        /// </summary>
        public int TitleAttempts { get; set; }

        /// <summary>
        /// 本会话**生效的**设置：调用方传的通常是「全局」那份，这里按会话工作区叠上工作区覆盖层
        /// （&lt;workspace&gt;/.openloop/settings.json）。Bot 换模型因此不会污染全局默认模型。
        /// </summary>
        public AppSettings EffectiveSettings()
        {
            var global = Settings?.Invoke();
            if (string.IsNullOrWhiteSpace(Workspace)) return global ?? new AppSettings();
            var overlay = Config.WorkspaceSettings.Load(Workspace);
            return overlay == null ? global ?? new AppSettings() : overlay.Apply(global);
        }

        public Func<AppSettings> Settings { get; init; }
        public DateTime CreatedAt { get; } = DateTime.UtcNow;

        /// <summary>会话开始时间（详情页「开始」）：建会话时取一次，Loop 侧优先用 loops.json 里首次登账的时刻。
        /// 存字段不每次读盘——快照每 250ms 投影一次。</summary>
        public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
        public List<TTurn> Turns { get; } = [];
        public List<PendingSend> Pending { get; } = [];
        public List<HostPrompt> Prompts { get; } = [];

        /// <summary>还没回调的后台命令（Shell background=true）：结束/超时后从列表里摘掉。</summary>
        public List<BackgroundCommand> Background { get; } = [];

        /// <summary>还没回调的外部 agent 任务（OpenCodeTask / DshTask）：后台跑完由宿主消息送回。</summary>
        public List<BackgroundAgentTask> AgentTasks { get; } = [];

        /// <summary>运行中到达的宿主消息（后台回调等）：下一个 step 边界插进当前轮；Label 用于销掉挂起项，
        /// Kind 决定界面按哪种宿主提示显示。</summary>
        public List<(string Text, string Label, string Kind)> Inbox { get; } = [];

        /// <summary>已交给当前轮、还没换来下一次模型请求的宿主消息：收尾时放回 <see cref="Inbox"/>。</summary>
        public List<(string Text, string Label, string Kind)> InboxHanded { get; } = [];

        /// <summary>已经提醒过「原生 shell 后台不会回来」：同一个会话只提醒一次，别把模型推进重试循环。</summary>
        public bool BackgroundWarned { get; set; }

        /// <summary>已经提示过的新同伴会话 id：同一个同伴只入队一次，免得每轮都刷提示。</summary>
        public HashSet<string> PeersAnnounced { get; } = new(StringComparer.Ordinal);

        /// <summary>已经提醒过的环境缺口（缺 git / 源码过旧等）：每个会话只提示一次。</summary>
        public bool EnvironmentNoticed { get; set; }

        public string State { get; set; } = "idle";
        public int Revision { get; set; }

        /// <summary>最近一次真正的模型输出（思维链/正文/工具开始或收尾）时间：界面「睡眠」标志与静默自愈都读它。</summary>
        public DateTime LastSignalAt { get; set; } = DateTime.UtcNow;

        /// <summary>最近一次状态通报（等待模型/重试）的时间与正文：控制在跑的 retry 循环不被静默自愈打断。</summary>
        public DateTime LastNoticeAt { get; set; } = DateTime.UtcNow;
        public string LastNoticeText { get; set; } = "";

        /// <summary>当前有工具在跑（开始 +1、任一步收尾归零）：工具执行期间不算静默。</summary>
        public int ToolsInFlight { get; set; }

        /// <summary>本会话最近一次静默自愈之后，连续自动续跑了几次；用户发消息后清零。</summary>
        public int SilenceRecoveries { get; set; }

        /// <summary>开轮时从账本读入（与 CheckpointEvery 同一口径），快照/看门狗只读字段。</summary>
        public int SleepAfterSeconds { get; set; } = 300;
        public int SilenceRecoverSeconds { get; set; } = 900;
        public int MaxSilenceRecoveries { get; set; } = 3;
        public bool SilenceRecoveryEnabled { get; set; } = true;

        /// <summary>
        /// 本轮统计到的安全相关动作（工作区外访问 / 写与配置改动 / shell / 对外网络访问）：
        /// 开轮时清空，收尾时取一份判断要不要发一轮安全回顾。由宿主按工具与实际参数统计，不问模型。
        /// </summary>
        public List<SecurityEvent> SecurityEvents { get; set; } = [];

        /// <summary>当前这一轮就是安全回顾/安全影响评估轮：它自己的写工具不再触发下一轮回顾（防无限循环）。</summary>
        public bool SecurityReviewPending { get; set; }

        /// <summary>已经处理过的安全审查项 id：只有本轮新增的高等级项才问用户，老条目不再重复弹。</summary>
        public HashSet<string> SecurityKnown { get; set; } = new(StringComparer.Ordinal);

        /// <summary>会话首次做安全统计时只登记存量（老问题不该让用户再拍一次板）。</summary>
        public bool SecuritySeeded { get; set; }

        /// <summary>
        /// 轮次已因空闲（limit.session_idle）从内存释放：Turns 为空是「在磁盘上」而不是「没有历史」。
        /// 释放前已先 Persist；期间 Persist 一律跳过，任何要用 Turns 的入口先走 Hydrate（F-37d32f82）。
        /// </summary>
        public bool HistoryReleased { get; set; }

        /// <summary>释放前内存里有几轮（列表/详情显示规模用）。</summary>
        public int ReleasedTurns { get; set; }

        /// <summary>释放前算出的累计步数（TotalSteps 用；释放后 Turns 为空算不出来）。</summary>
        public int ReleasedTotalSteps { get; set; }

        /// <summary>会话从什么时候起一直非运行（空闲释放计时用）；运行中或排队/等待时清空。</summary>
        public DateTime? IdleSinceUtc { get; set; }

        /// <summary>宿主安全通知的序号（每发一条 +1）：界面拿它判断有没有新通知要弹。</summary>
        public int SecurityNoticeSeq { get; set; }

        /// <summary>最近一条安全通知正文（「已存档 S-xxx…到账本安全审查栏处置」）；Seq 为 0 时无意义。</summary>
        public string SecurityNotice { get; set; }

        /// <summary>运行中已经多久没有真实输出（秒）；不在跑时为 0。</summary>
        public int SilentSeconds => State == "running"
            ? (int)Math.Max(0, (DateTime.UtcNow - LastSignalAt).TotalSeconds) : 0;

        /// <summary>运行中静默超过账本阈值：标签页/会话列表/平铺视图据此换「睡眠」标识。</summary>
        public bool Sleeping => State == "running" && SleepAfterSeconds > 0 && SilentSeconds >= SleepAfterSeconds;

        /// <summary>用户动过这个会话的次数；免费额度自愈靠它判断该不该继续重试。</summary>
        public int UserEpoch { get; set; }
        public bool Paused { get; set; }

        /// <summary>软停止：让当前轮在下一个 step 前收尾（进行中的工具不打断）。</summary>
        public bool Interrupt { get; set; }

        /// <summary>「立即发送」顶替当前轮：本轮停稳后只发这一条（不并队列其余项）。</summary>
        public PendingSend SendSingleAfterStop { get; set; }

        /// <summary>手动 /compact 进行中：防止并发触发；轮询/发送路径可据此提示。</summary>
        public bool Compacting { get; set; }
        public int Steps { get; set; }

        /// <summary>本轮开始的时刻：界面按它显示「已跑 N 分钟」，用户据此判断是不是空转。</summary>
        public DateTime RoundStartedAt { get; set; } = DateTime.UtcNow;

        /// <summary>本轮已跑的秒数（不在跑时 0）。</summary>
        public int RoundSeconds => State == "running"
            ? (int)Math.Max(0, (DateTime.UtcNow - RoundStartedAt).TotalSeconds) : 0;
        public string TraceDirectory { get; set; }
        public string Outcome { get; set; }
        public decimal? Cost { get; set; }
        public int? ContextTokens { get; set; }

        /// <summary>这份会话最后一次落盘的时间（从文件 mtime 取）；null = 新会话。</summary>
        public DateTime? LastSavedAt { get; set; }

        /// <summary>上一次中途快照的时间；与 <see cref="CheckpointEvery"/> 一起做节流。</summary>
        public DateTime LastCheckpointAt { get; set; }

        /// <summary>本地限流拦下请求的计数与最近一次详情（界面按 Seq 判断有没有新的要弹通知）。</summary>
        public int ThrottleSeq { get; set; }
        public string ThrottleModel { get; set; }
        public int ThrottlePerMinute { get; set; }
        public int ThrottleWaitedMs { get; set; }

        /// <summary>上次投影给客户端的等待状态：翻转时推一下 Revision，否则正文没变时客户端不会换帧。</summary>
        public bool ThrottleWaiting { get; set; }

        /// <summary>本轮是否被本地限流拦过：命中过就在这一轮内一直算「限流中」，
        /// 否则指示行只在等待的那几秒闪一下，用户根本看不到（F-4923475c）。</summary>
        public bool ThrottleHitThisTurn { get; set; }

        /// <summary>
        /// 上下文上限：建会话 / 换模型时算一次存下来。
        /// 快照每 250ms 投影一次，之前每次都要按模型去查设置（进而读 settings.json）与上限表，
        /// 那是在宿主全局锁里的同步磁盘 IO。设置改动在换模型与开轮路径刷新。
        /// </summary>
        public int ContextLimit { get; set; }

        /// <summary>
        /// 用户显式选过的窗口（设置里的逐模型覆盖）；0 = 自动档。
        /// 详情页下拉显示它而不是 <see cref="ContextLimit"/>：生效窗口可能是学到的/挂住推出来的猜测
        /// （198000 这种），每轮还会变，塞进下拉就成了一个不在选项里的数、看着像用户的选择被改掉了。
        /// </summary>
        public int ContextOverride { get; set; }

        /// <summary>中途快照的节流间隔：开轮时从账本读一次（limit.checkpoint_interval），别每步都读文件。</summary>
        public TimeSpan CheckpointEvery { get; set; } = ChatHistory.DefaultCheckpointInterval;

        /// <summary>历史是用别的模型写的（前缀缓存对不上）。</summary>
        public bool ModelChanged { get; set; }

        /// <summary>冷启动整理只做一次，之后本会话只追加、不再改写前缀。</summary>
        public bool HistoryPruned { get; set; }
        public OpenLoop.Core.Store.VersionNumber ActivationVersion { get; set; }

        /// <summary>激活集按七类对象的计数摘要（与 Harness 页同一口径，HarnessObjects.ObjectSummary）。</summary>
        public string ActivationSummary { get; set; } = "";

        /// <summary>本轮是否弹过审批/确认（§6.1「无交互」的判据之一）：开轮清零，Ask 置位。</summary>
        public bool PromptedThisTurn { get; set; }
        public string StopSource { get; set; }
        public CancellationTokenSource Cancel { get; set; }
    }

    /// <summary>排队等发送的一条消息（用户敲的、agent 自动插入的、宿主提示）。</summary>
    internal sealed class PendingSend
    {
        public string Text { get; init; }
        public string Tag { get; init; }
        public bool Immediate { get; set; }

        /// <summary>用户正在队列栏里编辑这一条：不被自动取走（轮后/步后都不发），保存或撤回后才解除。</summary>
        public bool Held { get; set; }

        /// <summary>只给模型看的补充上下文（@ 引用的其他会话），不写进界面上的用户消息。</summary>
        public string Context { get; init; }

        /// <summary>agent 自动插入（协作监测汇报等），不是用户敲的。</summary>
        public bool Auto { get; init; }

        /// <summary>宿主显式给的提示来源（如 host）：非空即按宿主提示显示，不是用户敲的。</summary>
        public string NoticeKind { get; init; }
        public string ImageModel { get; init; }
        public IReadOnlyList<string> Attachments { get; init; }

        /// <summary>回调轮标记：这条用户行界面隐藏（回调全文已回挂发起轮 Notes），模型照常收到。</summary>
        public bool SuppressUi { get; init; }
    }

    /// <summary>等待界面应答的审批/确认。</summary>
    internal sealed class HostPrompt
    {
        public string Id { get; init; }
        public string Kind { get; init; }
        public string Category { get; init; }
        public string Text { get; init; }
        public string Tool { get; init; }
        public string Detail { get; init; }
        public string Reason { get; init; }
        public TaskCompletionSource<int> Decision { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
