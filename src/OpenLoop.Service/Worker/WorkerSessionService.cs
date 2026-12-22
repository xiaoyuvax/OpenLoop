using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.OpenCode;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Trace;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;
using OpenLoop.Service.Plugins;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 一次 Worker 运行所需的全部输入。界面相关的格式化通过回调交给调用方，
    /// 服务本身不引用 WinForms / ChatFlow。
    /// </summary>
    public sealed class WorkerRunRequest
    {
        public AppSettings Settings { get; set; }
        public string Workspace { get; set; }
        public string Model { get; set; }
        public string Effort { get; set; }
        public string Tag { get; set; } = "task";
        public string Text { get; set; }

        /// <summary>只给模型看的补充上下文（@ 引用的其他会话），不写进界面上的用户消息。</summary>
        public string Context { get; set; }

        /// <summary>用户选择的生图模型（工具栏）；为空时工具用可用清单里的第一个。</summary>
        public string ImageModel { get; set; }

        /// <summary>本轮消息的附件（已落盘的工作区路径）。</summary>
        public IReadOnlyList<string> Attachments { get; set; } = [];

        /// <summary>正文区图片行的落点（ImageRow 工具调用，宿主注入并负责加锁与通知）；null = 不挂该工具。</summary>
        public Action<ChatImageRowEntry> ImageRow { get; set; }

        /// <summary>
        /// 调查卡（AskUser）的锚点：会话 id 与当前轮下标。null = 不挂该工具（Bot、旁路等没有可插卡的去处）。
        /// </summary>
        public Func<(string Id, int Turn)> Survey { get; set; }

        /// <summary>会话 id：作为留言板身份（A-会话id）与跨会话协作的依据。</summary>
        public string SessionId { get; set; }

        /// <summary>不含 system；服务会在开头插入系统提示词。</summary>
        public List<LlmMessage> History { get; set; } = [];

        /// <summary>越界/风险操作的审批；完全许可时服务忽略它。</summary>
        public ApprovalHandler Approve { get; set; }

        /// <summary>探索护栏触发时询问是否继续。</summary>
        public Func<string, bool> ConfirmContinue { get; set; }

        /// <summary>软停止信号：true 时当前轮在下一个 step 前收尾（进行中的工具不打断）。</summary>
        public Func<bool> ShouldStop { get; set; }

        /// <summary>软停止的来源（interrupt / queue-immediate / notice-immediate）：只写进 trace，事后据此判断谁打断了这一轮。</summary>
        public Func<string> StopSource { get; set; }

        /// <summary>设置完成、开始调用模型前触发一次；拿 undo/checkpoint/trace 路径。</summary>
        public Action<WorkerRunContext> Started { get; set; }

        public Action<string> Delta { get; set; }
        public Action<string> Reasoning { get; set; }
        public Action ResetStream { get; set; }
        /// <summary>工具开始执行时的一行提示（与收尾后的工具行同形）：界面在正文为空时据此显示调用进度。</summary>
        public Action<string> ToolStarted { get; set; }

        /// <summary>
        /// 安全相关动作统计（工具名 + 参数）：宿主在工具开始与原生工具回调两处调用，
        /// 攒够一轮后由宿主收尾发一轮安全回顾。判类别与「发不发」都在宿主，模型不参与触发。
        /// </summary>
        public Action<string, object> ToolSecurity { get; set; }

        /// <summary>即时状态通报（例如「等待审批：shell …」），null = 清除。界面拿它填状态行，避免一片空白。</summary>
        public Action<string> Notice { get; set; }

        /// <summary>每次请求模型前的上下文 token 估算（本轮 prompt 大小），界面据此实时刷新占比。</summary>
        public Action<int> ContextTokens { get; set; }
        public Action<AgentStepRecord> Step { get; set; }
        public Action<OpenAiCompatibleReasoner.ReasonerProgress> ModelProgress { get; set; }

        /// <summary>
        /// 本地限流真把请求拦下来了（模型、次/分、等了多久）：宿主记进会话，界面据此弹通知，
        /// 让用户知道限流在生效、可以决定要不要关掉它。
        /// </summary>
        public Action<string, int, TimeSpan> Throttled { get; set; }

        /// <summary>空回复兜底文案由调用方决定（本地化留在界面层）。</summary>
        public Func<string, string, string> FormatAnswer { get; set; }

        /// <summary>I 给的账本投影；为空表示拿不到，本轮按全部关闭运行。</summary>
        public Loop.ActivationPayload Activation { get; set; }

        /// <summary>协作宿主：开了协作才非空，工具据此给本会话挂 CollabStart/CollabMonitor。</summary>
        public ICollabHost Collab { get; set; }

        /// <summary>会话查阅宿主：始终非空，@ 引用同工作区会话时模型用 ReadSession 按轮查（与协作开关无关）。</summary>
        public ICollabHost SessionReader { get; set; }

        /// <summary>Shell(background=true) 的落点：宿主盯着它，结束/超时后把结果送回会话。</summary>
        public Action<OpenLoop.Core.Tools.Builtin.BackgroundCommand> Background { get; set; }

        /// <summary>外部 agent 任务（OpenCodeTask / DshTask）的后台落点：宿主盯着它，跑完把结果送回会话；null = 不挂这两个工具。</summary>
        public OpenLoop.Core.Tools.Builtin.BackgroundAgentScheduler BackgroundAgent { get; set; }

        /// <summary>
        /// 运行中由宿主插入的消息（后台回调等）：每个 step 边界取一次，非空就追加给模型、本轮继续。
        /// 为 null 时宿主消息只能等这一轮收尾后另起一轮。
        /// </summary>
        public Func<IReadOnlyList<LlmMessage>> Inbox { get; set; }

        /// <summary>宿主探测到的环境缺口（缺 git、源码过旧、拉不下来、只能本地提交）：拼进系统提示词的「环境自足」分节。</summary>
        public Source.EnvironmentFacts Environment { get; set; }

        /// <summary>
        /// 会话类型（worker | bot）。Bot 会话在宿主侧已经把 Collab/SessionReader 传成 null，
        /// 这里只用来决定「提示词附录」与「MarkFinding 之类的演进设施工具要不要挂」。
        /// </summary>
        public string Mode { get; set; } = Sessions.SessionModes.Worker;
    }

    public sealed class WorkerRunContext
    {
        public FileUndoLog Undo { get; init; }
        public string Checkpoint { get; init; }
        public string TraceDirectory { get; init; }
        public OpenLoop.Core.Store.VersionNumber ActivationVersion { get; init; }

        /// <summary>激活集按七类对象的计数摘要（与 Harness 页同一口径，HarnessObjects.ObjectSummary）。</summary>
        public string ActivationSummary { get; init; }
    }

    public sealed class WorkerRunResult
    {
        public string Outcome { get; set; } = "error";
        public int Steps { get; set; }
        public decimal? Cost { get; set; }
        public string FinalAnswer { get; set; } = "";
        public IReadOnlyList<LlmMessage> Transcript { get; set; }
        public bool Compressed { get; set; }

        /// <summary>本轮最后一次上下文压缩（自动压缩）：宿主在轮次里记一条带步锚点的摘要宿主消息。</summary>
        public AgentCompaction Compaction { get; set; }

        /// <summary>本轮护栏注入的「（系统提示）…」与到达步号：宿主按步锚点把它们插进思维链。</summary>
        public IReadOnlyList<AgentSystemHint> SystemHints { get; set; }

        public int? ContextTokens { get; set; }
        public string TraceDirectory { get; set; }
        public string ErrorMessage { get; set; }

        /// <summary>模型结束原因（content_filter 等），界面据此解释空回复。</summary>
        public string FinishReason { get; set; }

        /// <summary>本轮把命令交给了运行时后台（会被会话清理杀掉、不会回调）：宿主据此提醒模型改用 background=true。</summary>
        public string NativeBackground { get; set; }
        public bool BudgetExhausted { get; set; }
        public bool StoppedByUser { get; set; }
        public bool StoppedByGuard { get; set; }

        /// <summary>本轮开始前的工作区 git 快照（Loop 会话撤回用）；Worker 侧经 Started 回调取，不填。</summary>
        public string Checkpoint { get; set; }
    }

    /// <summary>
    /// Worker 的运行管线：账本/策略 → 工具与审批 → trace → AgentLoop → 账本证据。
    /// 流式与工具行的显示由调用方通过回调决定。
    /// </summary>
    public sealed class WorkerSessionService
    {
        /// <summary>
        /// 设置阶段失败（账本、trace、配置）直接抛异常，此时还没有建立 turn；
        /// 运行阶段的失败进 <see cref="WorkerRunResult"/>，保证调用方仍能收尾这一轮。
        /// </summary>
        public async Task<WorkerRunResult> RunAsync(WorkerRunRequest request, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using var identity = string.IsNullOrWhiteSpace(request.SessionId)
                ? null
                : AgentIdentity.Begin(AgentIdentity.IdFor("A", request.SessionId), "self", request.Workspace);
            var settings = request.Settings ?? new AppSettings();
            string workspace = request.Workspace?.Trim() ?? "";
            bool fullAccess = settings.FullAccess;
            var approve = fullAccess
                ? (ApprovalHandler)(_ => ApprovalDecision.AllowOnce)
                : request.Approve ?? (_ => ApprovalDecision.Deny);

            var undo = new FileUndoLog();
            var scope = new WorkspaceScope(workspace, fullAccess ? [] : null, fullAccess, allowed: WorkerScopeRules.Allowed) { Undo = undo };
            var skillCatalog = SkillCatalog.Load(workspace, AppSettings.GlobalSkillsPath, AppSettings.AgentsSkillsPath);
            string checkpoint = Snapshots.Create(workspace, "worker");
            if (checkpoint != null) AppLog.Info("snapshot " + checkpoint);

            var reasoner = Reasoners.Create(settings, request.Model, request.Effort, workspace, approve);

            var payload = request.Activation;
            var activation = payload?.Activation;
            var features = payload?.Features ?? new Dictionary<string, FeatureRecord>();
            var policy = FeatureCatalog.PolicyFrom(activation, features);
            var rules = FeatureCatalog.RulesFrom(activation, features);
            // 插件与 Loop 同一份装配：工作区插件总在，全局插件看账本 limit.global_plugins
            using var plugins = PluginCatalog.For(workspace, policy);
            IReadOnlyList<SkillInfo> skills = [];
            IReadOnlyList<string> skillProblems = [];
            if (activation != null)
            {
                skills = SkillCatalog.Active(activation, features, skillCatalog, out skillProblems);
                // 引用在、解析全空：静默给一张空技能表只会让模型撞上「未知技能」（与 Loop 侧同口径）
                int referenced = activation.Features?
                    .Count(f => f?.Id != null && f.Id.StartsWith(SkillCatalog.FeaturePrefix, StringComparison.Ordinal)) ?? 0;
                if (skills.Count == 0 && referenced > 0)
                    skillProblems = [.. skillProblems, $"激活集登记了 {referenced} 个技能，本轮可用 0 个"];
            }
            else
                AppLog.Warn("拿不到 I 的激活集，本轮按全部关闭运行：" + workspace);
            // 每轮重算同伴：同工作区有新会话加入时，这一轮的技能清单就会带上协作入口
            var peers = OpenLoop.Service.Web.SessionBoard.Peers(workspace, AgentIdentity.Id, remote: true);
            skills = BuiltinSkills.Merge(skills, peers.Select(p => p.Summary()).ToList());

            if (skillProblems.Count > 0)
                AppLog.Warn("技能不可用：" + string.Join("；", skillProblems));

            // 挂钩与 MCP 是全局安装、按本工作区激活：激活集里没有的一个都不接（与技能同一口径）
            using var extensions = ExtensionCatalog.Load(
                workspace,
                ExtensionCatalog.ActiveIds(activation, HarnessObjects.Hook),
                ExtensionCatalog.ActiveIds(activation, HarnessObjects.Mcp));
            if (extensions.ActiveHooks.Count > 0 || extensions.McpServers.Count > 0)
                AppLog.Info($"扩展：挂钩 {extensions.ActiveHooks.Count} 个、MCP {extensions.McpServers.Count} 个");

            scope.Approve = approve;
            var tools = ToolRegistry.Workspace(
                scope, approve, skills, fullAccess,
                plugins.Tools()
                    .Concat(extensions.Tools())
                    .Concat(Models.ExternalAgentTasks.OpenCode(settings, workspace, request.BackgroundAgent, approve))
                    .Concat(Models.ExternalAgentTasks.Dsh(settings, workspace, request.BackgroundAgent, approve))
                    .Concat(OpenLoop.Service.Web.PuppetTools.For(
                        FeatureCatalog.PolicyOf(workspace).PuppetResultLimit))
                    .Concat(CollabTools.For(request.Collab, request.SessionId, includeReadSession: false))
                    .Concat(CollabTools.Read(request.SessionReader, request.SessionId))
                    .Concat(WorkerScopeRules.LoopApp(workspace, request.SessionId))
                    .Concat(Media.ImageTools.For(workspace, settings, request.ImageModel, request.Attachments,
                        settings.ImageProfile))
                    .Concat(Media.ImageRowTool.For(workspace, request.ImageRow))
                    // 调查卡：模型要用户拍板时插一张（锚在本会话当前轮之后）
                    .Concat(WorkerScopeRules.AskUser(workspace, request.Survey))
                    // 本工作区项目的问题记进本工作区账本；OpenLoop 自身的问题走 ReportHost。
                    // 「Agent 问题记账」关闭时整组工具不出现（与系统提示词里的原则一起消失）
                    .Concat(settings.EnableFindings
                        ? BotToolSubset(request.Mode, workspace, approve)
                        : []),
                settings.WebFetchMode, FeatureCatalog.WebFetchesOf(workspace), request.Background,
                settings.ReadFileBoost, settings.ToolOutputCompress, sessionId: request.SessionId);

            var trace = TraceWriter.Start(workspace, request.Tag, request.Text, request.Model);
            // 原生 shell 被移到后台时留个记号：那个进程随会话清理被终止，本轮收尾后由宿主提醒模型
            string nativeBackground = null;
            // 宿主接线（与 Loop/旁路共用 ReasonerWiring）：通报、原生工具、进度、软停止一次接全。
            ReasonerWiring.Attach(reasoner, new ReasonerWiring.Host
            {
                Notice = text => request.Notice?.Invoke(text),
                // 原生工具调用发生在推理通道内部：边发生边写 trace（停止/超时也留证据），同时进步骤流。
                NativeTool = tool =>
                {
                    trace.NativeTool(tool);
                    request.Step?.Invoke(ReasonerWiring.NativeStep(tool));
                    // 原生 shell 也是「执行了命令」：Classify 会剥掉 native: 前缀按同名工具判
                    request.ToolSecurity?.Invoke(tool.Tool, tool.Input);
                    nativeBackground ??= NativeBackground.Label(tool.Tool, tool.Output);
                },
                ModelProgress = request.ModelProgress,
                // 本地限流拦下请求：记进会话，界面轮询时据此弹通知（限流在生效，可决定要不要关掉）
                Throttled = (throttledModel, perMinute, waited) =>
                    request.Throttled?.Invoke(throttledModel, perMinute, waited),
                // 「立即」是一次调用内部的工具边界：整轮只在 RunAsync 外查停止太迟
                ShouldStop = request.ShouldStop
            });
            // 上一轮疑似超时/被杀留下的临时会话：顺手清掉，别一直挂在 OpenCode 上占模型
            if (reasoner is OpenCodeReasoner openCode) _ = openCode.SweepStaleSessions();
            var ctx = new WorkerRunContext
            {
                Undo = undo,
                Checkpoint = checkpoint,
                TraceDirectory = trace.DirectoryPath,
                ActivationVersion = activation?.Version ?? VersionNumber.None,
                ActivationSummary = activation == null ? "" : HarnessObjects.ObjectSummary(activation, features)
            };

            var loop = new AgentLoop(tools, reasoner, policy,
                onStep: step =>
                {
                    request.Step?.Invoke(step);
                    trace.Step(step);
                },
                onToolStart: (name, args) =>
                {
                    // 先统计安全动作，再转发界面进度行：并行只读批次也走这里，每条命令路都覆盖
                    request.ToolSecurity?.Invoke(name, args);
                    request.ToolStarted?.Invoke(AgentStepRecord.InFlightLine(name, args));
                },
                confirmContinue: request.ConfirmContinue,
                skills: skills,
                hooks: extensions.Hooks().Append(
                    new OpenLoop.Core.Tools.OutputCompressHook(
                        workspace, request.SessionId, settings.ToolOutputCompress)).ToList());

            // 环境自足：宿主没给就先探一次（结果带缓存），把缺口写进提示词，由 agent 请用户补齐
            request.Environment ??= await Source.EnvironmentGuide.ProbeAsync(ct);
            string systemPrompt = loop.BuildSystemPrompt(
                null, rules,
                settings.UseAgentsMd
                    ? AgentsInstructions.Load(workspace, AppSettings.GlobalAgentsPath)
                    : null,
                workspace,
                appendix: Appendices(request, workspace));
            request.History.Insert(0, new LlmMessage("system", systemPrompt));
            trace.SystemPrompt(systemPrompt);
            trace.SkillSet(skills, skillProblems);

            request.Started?.Invoke(ctx);
            trace.Message("user", $"[{request.Tag}] {request.Text}");
            string prompt = string.IsNullOrWhiteSpace(request.Context)
                ? request.Text
                : request.Text + "\n\n" + request.Context;

            var result = new WorkerRunResult { TraceDirectory = trace.DirectoryPath };
            string outcome = "error";
            try
            {
                int contextLimit = ModelCatalog.ContextLimit(request.Model, request.Settings);
                var run = await Task.Run(
                    () => loop.RunAsync(request.History, prompt, ct, contextLimit,
                        () => ct.IsCancellationRequested || (request.ShouldStop?.Invoke() ?? false),
                        request.Delta, request.Reasoning, request.ResetStream,
                        (messages, tokens) =>
                        {
                            request.ContextTokens?.Invoke(tokens);
                            trace.Request(messages, tokens);
                        },
                        request.Inbox),
                    ct);

                string answer = request.FormatAnswer?.Invoke(run.FinalAnswer, run.FinishReason)
                    ?? (run.FinalAnswer ?? "").Trim();

                outcome = run.BudgetExhausted ? "budget"
                    : run.StoppedByUser || run.StoppedByGuard ? "stopped"
                    : "ok";

                trace.Message("assistant", answer);
                trace.Finish(outcome, answer, run.ChatCost, run.Guards,
                    outcome == "stopped" ? StopSourceOf(request, run) : null);

                result.Outcome = outcome;
                result.Steps = run.Steps.Count;
                result.Cost = run.ChatCost;
                result.FinishReason = run.FinishReason;
                result.FinalAnswer = answer;
                result.Transcript = run.Transcript;
                result.Compressed = run.Compressed;
                result.Compaction = run.Compaction;
                result.SystemHints = run.SystemHints;
                result.ContextTokens = run.ContextTokens;
                result.BudgetExhausted = run.BudgetExhausted;
                result.StoppedByUser = run.StoppedByUser;
                result.StoppedByGuard = run.StoppedByGuard;
            }
            catch (OperationCanceledException)
            {
                result.Outcome = "stopped";
                result.FinalAnswer = ServerNotice.Stopped;
                result.StoppedByUser = true;
                trace.Message("assistant", result.FinalAnswer);
                AppLog.Info($"Worker 轮被停止：{request.SessionId} 来源=external-cancel");
                trace.Finish("stopped", result.FinalAnswer, stopSource: "external-cancel");
            }
            catch (Exception ex)
            {
                AppLog.Error("任务执行失败", ex);
                result.Outcome = "error";
                result.ErrorMessage = ex.Message;
                result.FinalAnswer = ex.Message;
                trace.Finish("error", ex.Message);
            }
            finally
            {
                result.NativeBackground ??= nativeBackground;
                // 失败/中断时 run.Transcript 拿不到：退回 AgentLoop 攒下的本轮消息，
                // 否则这一轮的上下文（含前面所有历史）全都丢了，下一轮只能当新对话。
                // 兜底只有一份，在 AgentLoop.MessageSnapshot 里（Loop 侧同一处）。
                result.Transcript ??= loop.MessageSnapshot();

                try
                {
                    var record = new RunRecord
                    {
                        Id = Ledger.NewId("R"),
                        ActivationVersion = activation?.Version ?? VersionNumber.None,
                        Task = request.Text.Length <= 200 ? request.Text : request.Text[..200],
                        Outcome = outcome,
                        Steps = result.Steps,
                        Cost = result.Cost,
                        TraceDir = trace.DirectoryPath,
                        At = DateTimeOffset.UtcNow.ToString("O")
                    };
                    // Bot 工作区没有 I 来收 spool：本地直接入账，否则 .openloop/spool 永久堆积、账本是空的。
                    // 写者是 A 自己，但这个工作区里本来就没有第二个写者，不违反「每工作区一个写者」。
                    if (Sessions.SessionModes.IsBot(request.Mode))
                    {
                        try { Ledger.Open(workspace).AppendRun(record); }
                        catch (Exception ex)
                        {
                            AppLog.Warn("Bot 运行记录本地入账失败（保留 spool 文件）：" + ex.Message);
                            RunSpool.Write(workspace, record);
                        }
                    }
                    else
                    {
                        RunSpool.Write(workspace, record);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Error("运行证据投递失败", ex);
                    result.ErrorMessage ??= "运行证据投递失败：" + ex.Message;
                }

                trace.Dispose();
                // 这一轮用完就清场：本进程残留的临时会话（收尾删除失败的）当场删掉
                if (reasoner is OpenCodeReasoner done) _ = done.SweepStaleSessions();
            }

            return result;
        }

        /// <summary>
        /// 系统提示词末尾的固定分节：环境缺口（所有会话）+ Bot 角色附录（仅 Bot 会话）。
        /// 拼在模板之后、模板改不掉——与 Loop 的布局与路径分节同一做法。
        /// </summary>
        private static string Appendices(WorkerRunRequest request, string workspace)
        {
            string text = Source.EnvironmentGuide.Text(request.Environment, workspace);
            // 协作与安全回顾按会话生效设置条件注入：关掉就不出现，避免废知识常驻
            var effective = request.Settings ?? new Config.AppSettings();
            text = ConditionalPrompts.Append(text, effective.EnableCollab, effective.SecurityReview, effective.EnableFindings);
            if (!Sessions.SessionModes.IsBot(request.Mode)) return text;

            string bot = BotRolePrompt.Text;
            return string.IsNullOrWhiteSpace(text) ? bot : text.TrimEnd() + "\n\n" + bot;
        }

        /// <summary>
        /// 记账与技能类工具：Bot 少给一个 <c>MarkFinding</c>（回写处置状态属于演进设施，
        /// Bot 只产出 findings、不处置它们）。
        /// 协作与会话互读不在这里裁——宿主把 Collab / SessionReader 传成 null，连工具名都不出现。
        /// </summary>
        private static IEnumerable<ITool> BotToolSubset(string mode, string workspace, ApprovalHandler approve)
        {
            yield return new OpenLoop.Core.Tools.Builtin.RecordFindingTool(
                workspace, source: "worker", projectScoped: true);
            // 改动后待回归核验的点（等本项目下一轮构建/换版后再验）
            yield return new OpenLoop.Core.Tools.Builtin.RecordRegressionTool(
                workspace, source: "worker", projectScoped: true);
            // 涉及 OpenLoop 自身的改进呈递给 OpenLoop 工作区（与用户渠道 /complain、/report host 平行）：
            // 宿主工作区不存在时改投共享投递箱，正式 OpenLoop 启动时并入；再不行才落本工作区
            yield return new OpenLoop.Core.Tools.Builtin.ReportHostTool(
                OpenLoop.Service.Source.LoopScope.SourceRoot,
                OpenLoop.Service.Runtime.AppPaths.HostInboxDir,
                workspace);
            // 技能目录是 harness 运行态，通用文件工具不写 .openloop；装/卸技能走专用工具（与设置页同一份实现）。
            // Worker 只操作本工作区技能库，全局技能库由 OpenLoop 自身会话（Loop）管理
            yield return new OpenLoop.Core.Tools.Builtin.ManageSkillTool(workspace, approve);

            // 记忆账本起的处理/分诊会话靠它回写状态（与 Loop 侧同一个工具、同一份账本）；Bot 不处置，不给
            if (!Sessions.SessionModes.IsBot(mode))
                yield return new OpenLoop.Core.Tools.Builtin.MarkFindingTool(workspace);
        }

        /// <summary>stopped 的来源：宿主给的软停止原因，其次守卫；都没有就记 soft-stop（避免事后只有 outcome=stopped）。</summary>
        private static string StopSourceOf(WorkerRunRequest request, AgentRunResult run)
            => request.StopSource?.Invoke() ?? (run.StoppedByGuard ? "guard" : "soft-stop");
    }
}
