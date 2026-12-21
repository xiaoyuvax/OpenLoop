using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.OpenCode
{
    /// <summary>
    /// 借用 OpenCode 的模型通道：把 OpenLoop 的消息压成单个 prompt，走临时会话的单次调用。
    /// OpenLoop 自己持有全部 trace（历史、工具调用、结果、思维链）；OpenCode 只当透传壳。
    /// 原生工具按宿主审批执行；调用与结果实时上报，作为 native 步骤写进 trace。
    /// </summary>
    public sealed class OpenCodeReasoner : IReasoner, IStreamingReasoner, IModelIdentified, INativeToolObserver, INoticeObserver
    {
        private OpenCodeClient _client;
        private OpenCodeModelRef _model;
        private string _modelId;
        private readonly string _workspace;
        private readonly Func<OpenCodePermission, bool> _decide;
        private bool _keepTools;
        private readonly Func<CancellationToken, Task<(OpenCodeClient Client, OpenCodeModelRef Model)>> _resolve;
        private readonly Func<bool> _keepToolsNow;
        /// <summary>设置页放开了原生 shell（关掉「禁用原生Shell」）时才为 true；默认拒绝。</summary>
        private readonly bool _nativeShellAllowed;
        /// <summary>连续多久没有新输出就判挂住；同模型挂过一次后按学到的更短上限起步。</summary>
        private int _idleSeconds = 600;
        /// <summary>当前窗口（模型自报/设置值）：判「挂住是不是规模问题」的压缩线基准；0 = 不知道。</summary>
        public int ContextLimit { get; set; }
        /// <summary>连续多少步只发了空转探针（reasoner 每轮建一次，跨步有效）。</summary>
        private int _probeSteps;
        private readonly Func<bool> _isFreeNow;

        public OpenCodeReasoner(OpenCodeClient client, OpenCodeModelRef model, string workspace = null,
            ApprovalHandler approve = null, bool keepTools = false, bool allowNativeShell = false, bool? free = null)
            : this(OpenCodeModelId.Format(model), workspace, approve, keepTools, allowNativeShell,
                free ?? OpenCodeFree.ByModelId(OpenCodeModelId.Format(model)))
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _model = model;
        }

        /// <summary>
        /// 目录还没加载好（A/I 刚起、opencode 刚重启）：首轮先等就绪再调用，不占线程也不算失败。
        /// 等待期间用 <see cref="OnNotice"/> 交代；<paramref name="keepTools"/> 在就绪后按模型是否免费现算。
        /// </summary>
        public OpenCodeReasoner(
            Func<CancellationToken, Task<(OpenCodeClient Client, OpenCodeModelRef Model)>> resolve,
            string modelId, string workspace = null, ApprovalHandler approve = null, Func<bool> keepTools = null,
            bool allowNativeShell = false, bool free = false, Func<bool> isFreeNow = null)
            : this(modelId, workspace, approve, false, allowNativeShell, free)
        {
            _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
            _keepToolsNow = keepTools;
            _isFreeNow = isFreeNow;
        }

        private OpenCodeReasoner(string modelId, string workspace, ApprovalHandler approve, bool keepTools,
            bool allowNativeShell, bool free = false)
        {
            _modelId = modelId?.Trim() ?? "";
            _workspace = string.IsNullOrWhiteSpace(workspace) ? Environment.CurrentDirectory : workspace;
            _decide = OpenCodePermissions.Decider(_workspace, approve, allowNativeShell);
            _keepTools = keepTools;
            _nativeShellAllowed = allowNativeShell;
            FreeTier = free || OpenCodeFree.ByModelId(_modelId);
            int learned = OpenCodeStallBudget.IdleSeconds(modelId);
            if (learned > 0) _idleSeconds = Math.Min(_idleSeconds, learned);
        }

        /// <summary>OpenCode 免费模型：走硬编码轻量模式（请求体字节上限 + 主动压缩）。</summary>
        public bool FreeTier { get; private set; }

        public Action<OpenAiCompatibleReasoner.ReasonerProgress> OnProgress { get; set; }

        /// <summary>模型 id（opencode/&lt;model&gt;@&lt;provider&gt;）：记账键，学习「撞过的真实窗口」时用。</summary>
        public string ModelId => _modelId ?? "";

        /// <summary>原生工具调用实时上报（只用于 trace；调用结果由 OpenCode 侧决定）。</summary>
        public Action<NativeToolCall> OnNativeTool { get; set; }

        /// <summary>等待审批等即时状态（null = 清除）。界面据此显示「等待审批…」，不是空白。</summary>
        public Action<string> OnNotice { get; set; }

        /// <summary>宿主请求软停止：一次调用内部的多个原生工具之间也据此收尾。</summary>
        public Func<bool> ShouldStop { get; set; }

        /// <summary>
        /// 调用频率限制（次/分，0 = 不限制）：发请求前在一分钟窗口里排队，避免把上游打到 429。
        /// 由宿主从设置的逐模型覆盖读入（与 OpenAI 兼容通道同一份 <see cref="CallRate"/>）。
        /// </summary>
        public int CallsPerMinute { get; set; }

        /// <summary>
        /// 本地限流真的把请求拦下来时回调（模型 id、次/分、这轮等了多久）。
        /// 宿主据此弹通知：限流正在生效，用户才知道要不要关掉它。
        /// </summary>
        public Action<string, int, TimeSpan> OnThrottled { get; set; }

        /// <summary>清掉遗留的临时会话（上次进程超时/被杀没删掉的）；不 await，不影响本轮。</summary>
        public Task SweepStaleSessions()
            => _client?.SweepStaleSessionsAsync(CancellationToken.None) ?? Task.CompletedTask;

        // 协议块紧跟 system，保证每轮 prompt 前缀逐字一致（上游前缀缓存靠这个），也避免在尾部每次追加。
        // 免费模型保留原生工具表时原生工具是真能跑的（read/grep/shell），旧文案「native tool calling is disabled」
        // 与事实相反：模型据此反复用 echo/原生调用试探工具面，迟迟发不出只在文本协议里的工具（F-... 见 findings）。
        private const string Protocol =
            "[protocol]\nThe host's tools are reached only through the text protocol: print one line " +
            "tool-call: {\"tool\":\"<name>\",\"args\":{...}} and the application executes it and sends you " +
            "tool-result: {...} as the next message. Native tool calls, where this session has them, are a narrower " +
            "runtime surface (file read/search) and never reach the host's own tools — RecordFinding, " +
            "ReadEvidence, AskUser and the rest exist only as text-protocol lines. A `bash`/`shell` entry in that " +
            "native table is not the host's Shell: every command it would run is rejected, and no approval can " +
            "enable it — host commands exist only as a `tool-call: {\"tool\":\"Shell\",\"args\":{\"argv\":[\"<exe>\",\"<args>\"]}}` line " +
            "(the host Shell takes an `argv` array, never a `command` string). " +
            "A native `question`/`ask` entry in that table waits for a user answer that never reaches the host: " +
            "never call it, the turn hangs until timeout. Use the host AskUser tool via the text protocol instead, " +
            "or ask the user in plain text. " +
            "Never claim " +
            "that tools are unavailable, and never mention a rejected native call in your answer.\n" +
            "Where this call has native tools, file read/search is fine; other native results are disposable: the " +
            "runtime session is deleted when it ends, so a native command moved to the background never reports " +
            "back — never promise a later result for it. Run anything that can take more than a few seconds " +
            "(build, test, publish, long search) through the host's Shell tool, with background=true for long " +
            "ones: the host runs it and sends the result back to this session. If the host answers that background " +
            "is unavailable in this session, rerun the same command in the foreground instead of giving up. " +
            "Never spawn native subagents — the " +
            "host cannot see their progress and the turn stalls; use CollabStart when it is offered, otherwise do " +
            "the work yourself.\n" +
            "If you catch yourself sending probe calls (echo, no-op reads) instead of the call you meant to make, " +
            "stop probing: print that tool-call line as your whole reply, or give the final answer.\n" +
            "Never wrap this line in a native tool call: there is no native tool named tool-call, the runtime only " +
            "answers \"No tool named tool-call\" and the host never sees the call. It is plain text, not a function.\n" +
            "History may contain tool-call lines whose tool name starts with native:. They were already executed by the " +
            "runtime that wraps you; use them as facts and never emit a native: call yourself. " +
            "In particular, the native `execute` tool is a sandboxed Code Mode with NO filesystem, shell or file access — " +
            "its tool set (automation/browser/opencode session management) is not yours. If you need to read, write or " +
            "search files or run commands, those tools exist only through the text protocol line above; do not conclude " +
            "that tools are missing just because `execute` cannot see them.\n";

        // 只在上一轮完全没正文时追加在末尾（新开一次调用，不影响正常轮的前缀）。
        private const string RetryHint =
            "\n[system]\nYour previous reply contained no text. Send your tool call again as one line: " +
            "tool-call: {\"tool\":\"<name>\",\"args\":{...}}; otherwise answer in plain text.\n";

        // 原生 shell/bash 默认被宿主拒绝（OpenCodePermissions.IsBlockedAction）：提前说清，
        // 省掉「先撞一次拒绝再换路」的往返（I-84bd0ff5 实测一轮里白撞了两次原生 shell）。
        // 免费模型的工具表里 shell/bash 仍然列着，只说「未连接」会与工具表矛盾、模型必然去试一次，
        // 所以要承认它列着、并点名它是被宿主每次拒绝（I-cb334b69：提示词里没有这句，模型整轮在撞）。
        internal const string ShellBlockedHint =
            "\n[system]\nThe native `bash`/`shell` tool is listed in your tool table, but every call is rejected by the " +
            "host before it runs: no command ever executes and no approval can enable it. Do not call it once to " +
            "check; that only wastes a step. The native `execute` (Code Mode) sandbox has no shell or filesystem " +
            "either. The only way to run a command is the host's Shell tool through the text protocol: print exactly " +
            "one line `tool-call: {\"tool\":\"Shell\",\"args\":{\"argv\":[\"<exe>\",\"<args>\"]}}` and wait for tool-result. " +
            "The host Shell takes an `argv` array plus optional `cwd`/`timeoutSeconds`, never `command`/`workdir`/" +
            "`timeout`: a schema error such as \"command: Missing key\" comes from the runtime's own shell, not from " +
            "the host Shell.\n";

        // F-48a2b91a：模型滑进 native:execute（Code Mode）死胡同后误判「宿主没有文件工具」而拒绝任务。
        // 命中判定时追加这条纠正提示重发一次，把它从 Code Mode 拉回文本协议。
        public const string CodeModeHint =
            "\n[system]\nYour previous turn only used the native `execute` tool (sandboxed Code Mode). That sandbox " +
            "has NO filesystem, shell or file access — its tool set (automation/browser/opencode session management) " +
            "is not the host's tool set. The host's file/shell tools (read, write, list, grep, shell, ...) exist ONLY " +
            "through the text protocol: print exactly one line `tool-call: {\"tool\":\"<name>\",\"args\":{...}}` and " +
            "wait for tool-result. Do not report missing tools; continue the task via the text protocol.\n";

        /// <summary>空转探针（echo/return）烧掉整轮时的纠正提示：把模型从「试探工具面」拉回要发的那一条调用。</summary>
        public const string ProbeHint =
            "\n[system]\nYour last turn spent its steps on no-op probe calls (echo/return) instead of the call you " +
            "meant to make. Host tools are reached only by printing one line `tool-call: {\"tool\":\"<name>\",\"args\":{...}}` " +
            "and waiting for tool-result; native calls never reach them. Stop probing: send that line as your whole " +
            "reply, or give the final answer.\n";

        /// <summary>
        /// F-48a2b91a：一轮里只调了 Code Mode 的 execute（没有任何正文协议调用、没有真实文件/命令类原生工具），
        /// 判为「滑进 Code Mode 死胡同」。text 含 tool-call 协议行就不算——说明它已经在用文本协议。
        /// </summary>
        internal static bool LooksLikeCodeModeLoop(IReadOnlyList<OpenCodeNativeTool> native, string text)
        {
            if (native is not { Count: > 0 }) return false;
            if (!string.IsNullOrEmpty(text) &&
                text.Contains("tool-call:", StringComparison.OrdinalIgnoreCase)) return false;
            bool anyRealTool = native.Any(t =>
                !string.Equals(t.Name, "execute", StringComparison.OrdinalIgnoreCase));
            return !anyRealTool;
        }

        // 免费模型保留原生工具表时会用 echo / return 之类空转调用「试探工具在不在」，
        // 一轮能烧掉几十步（分诊会话实测 38 步），真正想发的文本协议调用始终没发出来。
        private static readonly Regex ProbeCallRegex = new(
            "\"(command|code)\"\\s*:\\s*\"\\s*(echo|true|:|return)\\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        internal const int ProbeLoopLimit = 3;

        /// <summary>原生 shell/code 调用只是在 echo/return：试探工具面，不是任务本身需要的动作。</summary>
        internal static bool IsProbeCall(OpenCodeNativeTool tool)
            => tool != null && ProbeCallRegex.IsMatch(tool.Input ?? "");

        /// <summary>这一步只发了空转探针、没有任何文本协议调用。</summary>
        internal static bool IsProbeStep(IReadOnlyList<OpenCodeNativeTool> native, string text)
        {
            if (native is not { Count: > 0 }) return false;
            if (!string.IsNullOrEmpty(text) &&
                text.Contains("tool-call:", StringComparison.OrdinalIgnoreCase)) return false;
            return native.Any(IsProbeCall);
        }

        /// <summary>空转探针：原生 shell/code 调用只是在 echo/return，单步三次以上判为退化循环。</summary>
        internal static bool LooksLikeProbeLoop(IReadOnlyList<OpenCodeNativeTool> native, string text)
            => IsProbeStep(native, text) && native.Count(IsProbeCall) >= ProbeLoopLimit;

        /// <summary>同一次调用里被宿主拒绝的原生调用攒到几次才打断本步（单次不打断，先让模型看到拒绝原因）。</summary>
        internal const int RejectedLoopLimit = 3;

        /// <summary>原生调用被宿主拒绝后的纠正提示：这类调用在本会话永远不会生效，重试只是烧步。</summary>
        public const string RejectedHint =
            "\n[system]\nYour native tool calls were rejected by the host: native shell/read/write calls are not " +
            "executed in this session, retrying them can never succeed. Do not call native tools again, and do " +
            "not pass the text protocol line as a native tool named tool-call: the runtime only answers " +
            "\"No tool named tool-call\" and the host never sees it. Print " +
            "exactly one line `tool-call: {\"tool\":\"<name>\",\"args\":{...}}` and wait for tool-result, or answer " +
            "in plain text.\n";

        /// <summary>这一步的这次原生调用被宿主/运行时当场拒绝（不是工具自己执行失败）。</summary>
        internal static bool IsRejectedCall(OpenCodeNativeTool tool)
            => tool is { Ok: false }
               && ((tool.Output ?? "").Contains("工具由调用方执行", StringComparison.Ordinal)
                   || (tool.Output ?? "").Contains("No tool named", StringComparison.Ordinal))
               && !IsRecoverableWrapper(tool);

        /// <summary>
        /// 模型把协议行塞进原生 tool-call/tool_call 通道、参数里是合法协议 JSON：这类调用由
        /// <see cref="RecoverProtocolCalls"/> 还原执行，不是死路，不能计入「被拒」阈值——
        /// 否则三步之内就把正要成功的那一轮砍掉（2026-12-16 I-66e76989 实测：连续三次
        /// Tool-call[content={…RecordFinding…}] 之后整轮只剩空正文）。
        /// 内层 JSON 解析不出的包装调用仍是死路，照旧计入。
        /// </summary>
        internal static bool IsRecoverableWrapper(OpenCodeNativeTool tool)
            => tool != null && AgentToolCallParser.IsWrapperToolName(tool.Name)
               && TryInnerCall(tool.Input, out _);

        /// <summary>
        /// 这一步撞了宿主拒绝、又没有发出文本协议调用：单步只有一次也要计入跨步累计。
        /// 实测（I-2d41c1d6）每步一次被拒原生调用，单步阈值永远不触发，一轮烧掉近百步。
        /// </summary>
        internal static bool IsRejectedStep(IReadOnlyList<OpenCodeNativeTool> native, string text)
        {
            if (native is not { Count: > 0 } || !native.Any(IsRejectedCall)) return false;
            return string.IsNullOrEmpty(text) ||
                   !text.Contains("tool-call:", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 每步只发一个 echo 探针时单步阈值永远不触发（分诊会话实测 38 步每步一个 echo）：
        /// 跨步累计到第三步纠正一次，之后每三步再提醒，避免每步都多打一次模型。
        /// </summary>
        internal static bool ShouldNudgeProbeSteps(int streak)
            => streak >= ProbeLoopLimit && streak % ProbeLoopLimit == 0;

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
            => RunAsync(messages, null, null, ct);

        public Task<CompletionResult> StreamAsync(
            IReadOnlyList<LlmMessage> messages, Action<string> onDelta,
            CancellationToken ct = default, Action<string> onReasoning = null, Action onRestart = null)
            => RunAsync(messages, onDelta, onReasoning, ct, onRestart);

        private async Task<CompletionResult> RunAsync(
            IReadOnlyList<LlmMessage> messages, Action<string> onDelta, Action<string> onReasoning, CancellationToken ct,
            Action onRestart = null)
        {
            OnProgress?.Invoke(new OpenAiCompatibleReasoner.ReasonerProgress("等待模型响应…", 0, TimeSpan.Zero));
            if (_client == null)
            {
                // 服务刚起/刚重启：等目录就绪再发请求，否则会被发到别的端点（模型名不认）而直接报错。
                OnNotice?.Invoke("等待模型服务就绪…");
                var ready = await _resolve(ct);
                _client = ready.Client;
                _model = ready.Model;
                if (_keepToolsNow != null) _keepTools = _keepToolsNow();
                if (_isFreeNow?.Invoke() == true) FreeTier = true;
                OnNotice?.Invoke(null);
            }
            string prompt = Flatten(messages);
            if (!_nativeShellAllowed || _decide == null) prompt += ShellBlockedHint;
            // 附件随当轮 prompt 的 files 发给上游：只认最后一条消息（刚产生的 tool-result），
            // 不从更早的历史里捞——否则同一张图会在后面每一轮重复上传。
            IReadOnlyList<ToolAttachment> attachments = messages?.LastOrDefault()?.Attachments;
            // 模型不支持图片时由 RetryConnectAsync 回调剥掉本轮附件；返回 false = 已经剥过，别再重试。
            bool ClearAttachments()
            {
                if (attachments is not { Count: > 0 }) return false;
                attachments = null;
                return true;
            }
            // 免费模型保留工具表只为过上游门禁；原生工具按宿主审批执行，调用与结果实时上报。
            var decide = _decide;
            var native = new List<OpenCodeNativeTool>();
            // 空转探针攒到 3 次就在本轮内收尾：等整轮回来再补提示，38 步已经烧完、额度也可能耗尽。
            int probes = 0;
            bool probeStop = false;
            // 被宿主拒绝的原生调用攒到阈值才打断：单次拒绝不打断，否则模型看不到拒绝原因
            // （NativeToolHint 就写着改用文本协议），正要改正的那一步被砍掉，整轮只剩空正文被判收尾。
            int rejected = 0;
            bool rejectedStop = false;
            Action<OpenCodeNativeTool> nativeSink = tool =>
            {
                native.Add(tool);
                if (IsProbeCall(tool) && ++probes >= ProbeLoopLimit) probeStop = true;
                if (IsRejectedCall(tool) && ++rejected >= RejectedLoopLimit)
                {
                    probeStop = true;
                    rejectedStop = true;
                }
                OnNativeTool?.Invoke(new NativeToolCall(tool.Name, tool.Input, tool.Ok, tool.Output, tool.Status, tool.DurationMs));
            };
            bool HostStopped() => ShouldStop?.Invoke() == true || probeStop;
            // 一次调用里可能投递多次（被拒重发、空回复重发、纠正提示重发）：前几次的原生结果与中间正文
            // 也是这一轮的历史。只留最后一次会把已经做过的活丢掉，模型下一轮只能重做一遍
            // （2026-12-16 实测：原生 shell 被拒一次就打断，之前原生 read 到的文件内容全没了）。
            var delivered = new List<OpenCodeTurn>();
            async Task<OpenCodeTurn> Deliver(string text)
            {
                var next = await Call(text);
                delivered.Add(next);
                if (delivered.Count == 1) return next;
                // 合并多次投递：消息全留，用量累加（输出预算与费用统计别只算最后一次）
                decimal? cost = null;
                int? tokensIn = null, tokensOut = null;
                foreach (var t in delivered)
                {
                    if (t.Cost is { } c) cost = (cost ?? 0) + c;
                    if (t.TokensIn is { } i) tokensIn = (tokensIn ?? 0) + i;
                    if (t.TokensOut is { } o) tokensOut = (tokensOut ?? 0) + o;
                }
                return next with
                {
                    Messages = delivered.SelectMany(t => t.Messages ?? []).ToList(),
                    Cost = cost,
                    TokensIn = tokensIn,
                    TokensOut = tokensOut
                };
            }
            var turn = await Deliver(prompt);
            // 刚才那一次是被拒调用打断的：这一轮没拿到任何有效动作，补纠正提示再问一次。
            bool rejectedTurn = rejectedStop;
            // 跨步累计：这一步只发了探针就记一笔，出现文本协议调用或真实动作即清零。
            _probeSteps = _keepTools && (IsProbeStep(native, turn.Text) || rejectedTurn || IsRejectedStep(native, turn.Text))
                ? _probeSteps + 1
                : 0;
            // 只调了原生工具、没有正文是免费模型的常态：有原生结果就不要再整轮重发一次。
            if (rejectedTurn && ShouldStop?.Invoke() != true)
                turn = await Deliver(prompt + RejectedHint);
            else if (string.IsNullOrWhiteSpace(turn.Text) && string.IsNullOrWhiteSpace(turn.Reasoning)
                && native.Count == 0 && ShouldStop?.Invoke() != true)
                turn = await Deliver(prompt + RetryHint);
            // F-48a2b91a：只调了 Code Mode 的 execute、没有文本协议调用——补纠正提示重发一次。
            else if (_keepTools && ShouldStop?.Invoke() != true
                && LooksLikeCodeModeLoop(native, turn.Text))
                turn = await Deliver(prompt + CodeModeHint);
            // 同类退化的另一种形态：用 echo/return 空转试探工具面、或每步撞一次宿主拒绝，真正要发的调用一直没发出。
            else if (_keepTools && ShouldStop?.Invoke() != true
                && (LooksLikeProbeLoop(native, turn.Text) || ShouldNudgeProbeSteps(_probeSteps)))
                turn = await Deliver(prompt + (IsRejectedStep(native, turn.Text) ? RejectedHint : ProbeHint));

            async Task<OpenCodeTurn> Call(string text)
            {
                probes = 0;
                probeStop = false;
                rejected = 0;
                rejectedStop = false;
                // 频率限制：窗口里打满了就先等，别把上游打到 429（0 = 不限制，直接放行）
                // 真等过就通报宿主：限流正在起作用，用户据此决定要不要关掉它
                TimeSpan throttled = await CallRate.ThrottleAsync(_modelId, CallsPerMinute, ct).ConfigureAwait(false);
                if (throttled > TimeSpan.Zero) OnThrottled?.Invoke(_modelId, CallsPerMinute, throttled);
                // 调用已在 ThrottleAsync 内与检查一起原子登记，这里不再单独 Record
                try
                {
                    return await RetryConnectAsync(
                        () => _client.RunTurnAsync(text, _model, _workspace, onDelta, onReasoning,
                            timeoutSeconds: _idleSeconds, decide: decide, keepTools: _keepTools, attachments: attachments,
                            onNativeTool: nativeSink, ct: ct, onNotice: OnNotice, shouldStop: HostStopped),
                        ct, onRestart, ClearAttachments);
                }
                catch (OpenCodeStalledException)
                {
                    // 撞过一次「无输出」就把空闲上限收紧：同一轮里后面的压缩与重试不该再各等十分钟才收场。
                    _idleSeconds = Math.Min(_idleSeconds, OpenCodeStallBudget.StallIdleSeconds);
                    // 多半是 prompt 超过上游实际收得下的量（自报窗口不作数）：记下来，同模型提前压缩。
                    // 但只在 prompt 已到本地压缩线时才记规模：没到线的挂住多半是排队/额度，学了会把整条窗口腰斩。
                    // 不知道窗口（0）时按原口径——只要超过 AlwaysFitsTokens 就记。
                    OpenCodeStallBudget.Learn(OpenCodeModelId.Format(_model), AgentContext.EstimateTokens(text), ContextLimit);
                    throw;
                }
            }

            // 模型把协议行塞进原生工具通道（原生工具名 tool-call、参数是 {"tool":…,"args":…}）：
            // 运行时只回一句 "No tool named tool-call"，宿主什么也收不到。还原成协议行，按正常调用执行。
            string recovered = RecoverProtocolCalls(turn.Messages, turn.Text);
            if (recovered.Length > 0)
                turn = turn with
                {
                    Text = string.IsNullOrEmpty(turn.Text) ? recovered : turn.Text + "\n" + recovered
                };

            // 合并后的全部原生调用：被拒重发会多投递一次，只看最后一次会漏掉前面跑成的活。
            var tools = (turn.Messages ?? []).SelectMany(message => message.NativeTools ?? []).ToList();

            return new CompletionResult
            {
                Content = turn.Text,
                Reasoning = turn.Reasoning,
                Cost = turn.Cost,
                TokensIn = turn.TokensIn,
                TokensOut = turn.TokensOut,
                ExtraMessages = BuildExtraMessages(turn.Messages),
                // 上游本轮自己压过上下文：摘要回灌给宿主替换更早的历史，否则下一轮又带着同样的超长前缀重发。
                Compaction = OpenCodeClient.LastCompaction(turn.Messages),
                // 按合并后的全部投递判定：前一次（被拒重发前）跑成的原生工具也算「这一轮干过活」
                NativeToolSucceeded = tools.Any(tool => tool.Ok),
                // 原生工具被拒、调用被宿主收住、工具被中止时这一轮常常只剩空正文：这是打断，不是模型空回复
                Interrupted = probeStop || ShouldStop?.Invoke() == true
                    || (string.IsNullOrWhiteSpace(turn.Text) && tools.Any(WasAborted)),
                FinishReason = "stop"
            };
        }

        /// <summary>
        /// 原生工具被中止（用户停止、运行时取消）：结果里只剩一句 aborted，不是模型的动作。
        /// 只在这一轮没有任何正文时用来判定「打断」，正常返回里出现这些词不算。
        /// </summary>
        private static bool WasAborted(OpenCodeNativeTool tool)
        {
            string text = (tool?.Status ?? "") + " " + (tool?.Output ?? "");
            return text.Contains("abort", StringComparison.OrdinalIgnoreCase)
                || text.Contains("interrupt", StringComparison.OrdinalIgnoreCase);
        }

        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        /// <summary>
        /// 连接层的失败（本地 opencode/代理没起来、DNS 没通、上游连接被重置、对方未就绪的 408/502/503）
        /// 与瞬时限流（429）都不算这一轮失败：退避重试到连上/等到上游有容量为止。500/504 只重试两次。
        /// 免费额度耗尽（provider.free-limit）、其余 HTTP 状态错误与模型报错照旧直接抛；
        /// 用户停止（ct）或软打断就按「已停止」收尾。
        /// </summary>
        private async Task<OpenCodeTurn> RetryConnectAsync(Func<Task<OpenCodeTurn>> call, CancellationToken ct, Action onRestart,
            Func<bool> clearAttachments = null)
        {
            var policy = FeatureCatalog.PolicyOf(_workspace);
            bool retried = false;
            int limitedRetries = 0;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var turn = await call();
                    if (retried) OnNotice?.Invoke(null);
                    return turn;
                }
                catch (Exception ex) when (ServerNotice.LooksImageUnsupported(ex.Message))
                {
                    // 模型不支持图片输入：是本轮请求带了图片附件，不是这一轮本身不行。
                    // 剥掉本轮附件重发一次（正文/工具结果都在 prompt 文本里，不丢进度）。
                    if (!policy.ConnectRetry || ct.IsCancellationRequested || ShouldStop?.Invoke() == true) throw;
                    if (clearAttachments == null || !clearAttachments()) throw;
                    onRestart?.Invoke();
                    OnNotice?.Invoke("模型不支持图片输入，已去掉本轮附件继续");
                }
                catch (Exception ex) when (IsConnectFailure(ex) || IsLimitedRetry(ex) || IsRateLimited(ex))
                {
                    bool limited = !IsConnectFailure(ex) && !IsRateLimited(ex);
                    if (!policy.ConnectRetry) throw;
                    // 500/504 可能是这一轮本身不行，只重试两次就交回宿主报错，不占用「一直等到连上」的额度。
                    if (limited && ++limitedRetries > LimitedRetryLimit) throw;
                    if (ct.IsCancellationRequested || ShouldStop?.Invoke() == true)
                        throw new OperationCanceledException(ct);

                    retried = true;
                    // 断在半截的正文要清掉，重发后才不会出现两遍
                    onRestart?.Invoke();
                    TimeSpan delay = RetryBackoff.Next(
                        attempt, policy.ConnectRetryBaseSeconds, policy.ConnectRetryMaxSeconds);
                    string reason = limited ? "网关/服务端错误"
                        : IsRateLimited(ex) ? RateLimitReason(ex) : "连接失败";
                    OnNotice?.Invoke(limited
                        ? $"{reason}，{delay.TotalSeconds:0} 秒后重试（第 {attempt + 1} 次，最多 {LimitedRetryLimit} 次）"
                        : $"{reason}，{delay.TotalSeconds:0} 秒后重试（第 {attempt + 1} 次）");
                    var deadline = DateTime.UtcNow + delay;
                    while (DateTime.UtcNow < deadline)
                    {
                        TimeSpan left = deadline - DateTime.UtcNow;
                        // 每秒刷新剩余秒数（只走界面进度，不刷日志）
                        OnProgress?.Invoke(new OpenAiCompatibleReasoner.ReasonerProgress(
                            $"{reason}，{(int)Math.Ceiling(left.TotalSeconds)} 秒后重试", attempt + 1, TimeSpan.Zero));
                        await Task.Delay(left < PollInterval ? left : PollInterval, ct);
                        if (ShouldStop?.Invoke() == true) throw new OperationCanceledException(ct);
                    }
                    // 倒计时归零后请求就要发了：别让「1 秒后重试」粘在界面上
                    OnProgress?.Invoke(new OpenAiCompatibleReasoner.ReasonerProgress("等待模型响应…", 0, TimeSpan.Zero));
                }
            }
        }

        // OpenCode 把上游网络故障包成一段文本（如「provider.transport：ECONNRESET: ...」），
        // 没有错误码可用，只能按信号判断；只收连接层的信号，429/额度/模型报错不在内。
        private static readonly string[] ConnectSignals =
        [
            "provider.transport", "ECONNRESET", "ECONNREFUSED", "ETIMEDOUT", "ENOTFOUND", "EAI_AGAIN", "EPIPE",
            "socket connection was closed", "socket hang up", "UND_ERR_SOCKET", "fetch failed"
        ];

        // 对方没就绪/临时抖动的状态码：503 是 opencode 自己重启（body 如 {"code":"service_starting"}），
        // 502 是它前面的代理在重启窗口里拿不到有效响应，408 是临时超时——都还有连上的希望，退避重试到连上为止。
        // 500/504 语义模糊（可能是它自己崩，也可能是这一轮本身太大），见 LimitedRetryStatuses。
        private static readonly int[] RetryStatuses = [408, 502, 503];

        // 可能是「这一轮不行」而不是「对方没就绪」的 5xx：重试有希望，但也可能每轮都撞同一堵墙，
        // 只重试两次就放弃，避免把一次坏请求拖成无限空转。
        private static readonly int[] LimitedRetryStatuses = [500, 504];

        internal const int LimitedRetryLimit = 2;

        /// <summary>连接层面的失败（拒绝连接、DNS 解析失败、连接被重置、对方未就绪）才重试；能连上但对方报错的不算。</summary>
        internal static bool IsConnectFailure(Exception ex) =>
            ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError }
            || ex is HttpRequestException { InnerException: SocketException }
            || ex is OpenCodeHttpException http && RetryStatuses.Contains(http.Status)
            || ex is InvalidOperationException
               && ConnectSignals.Any(signal => ex.Message.Contains(signal, StringComparison.OrdinalIgnoreCase));

        /// <summary>500/504：重试次数有上限的那一类，不是连接层失败。</summary>
        internal static bool IsLimitedRetry(Exception ex) =>
            ex is OpenCodeHttpException http && LimitedRetryStatuses.Contains(http.Status);

        /// <summary>瞬时限流（429 / 模型并发打满 / 上游排队）：与连接层同样退避重试到好。
        /// 免费额度耗尽（provider.free-limit）不算——它要交给宿主走 ConnMan 换节点。
        /// </summary>
        internal static bool IsRateLimited(Exception ex)
            => ex switch
            {
                // opencode 自己回 429，或它把上游限流包成别的状态码但文案里带限流信号
                OpenCodeHttpException http => !ServerNotice.IsFreeLimit(http.Message)
                    && (http.Status == 429 || ServerNotice.LooksRateLimited(http.Message)),
                InvalidOperationException => ServerNotice.LooksRateLimited(ex.Message),
                _ => false
            };

        /// <summary>
        /// 限流重试的人话前缀：与 OpenAI 兼容通道同一形状（接口限流（429）：…），
        /// OpenCode 自己回 429 时错误消息里已带状态码，这里只补前缀不加重复码。
        /// </summary>
        internal static string RateLimitReason(Exception ex)
            => ex is OpenCodeHttpException { Status: 429 }
                ? "接口限流（429）"
                : "接口限流";

        /// <summary>
        /// 还原被塞进原生工具通道的协议调用：原生工具名是 tool-call/tool_call 之类，参数里装的才是
        /// {"tool":…,"args":…}（实测包在单个字符串参数 content 里）。解析不出就返回空，交给正常流程。
        /// </summary>
        internal static string RecoverProtocolCalls(IReadOnlyList<OpenCodeMessage> messages, string text)
        {
            var lines = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var message in messages ?? [])
                foreach (var tool in message.NativeTools)
                {
                    if (!AgentToolCallParser.IsWrapperToolName(tool.Name)) continue;
                    if (!TryInnerCall(tool.Input, out string json) || !seen.Add(json)) continue;
                    // 正文里已经写了同一条：别再执行一次（Shell/WriteFile 会做两遍），空白差异不算不同的调用
                    if (SameJson(text, json)) continue;
                    lines.Add("tool-call: " + json);
                }
            return string.Join("\n", lines);
        }

        private static bool SameJson(string text, string json)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Contains(json, StringComparison.Ordinal)) return true;
            static string Flat(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
            return Flat(text).Contains(Flat(json), StringComparison.Ordinal);
        }

        internal static bool TryInnerCall(string input, out string json)
        {
            json = "";
            if (string.IsNullOrWhiteSpace(input)) return false;
            // 模型可能把整行协议（tool-call: {…}）连同 marker 一起塞进来：从第一个 { 起再解析
            int brace = input.IndexOf('{');
            if (brace > 0) input = input[brace..];
            try
            {
                using var doc = JsonDocument.Parse(input);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.String) return TryInnerCall(root.GetString(), out json);
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (root.TryGetProperty("tool", out var name) && name.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(name.GetString()))
                {
                    json = root.GetRawText();
                    return true;
                }
                // 原生工具只有一个字符串参数时，协议 JSON 装在它里面
                var properties = root.EnumerateObject().ToList();
                if (properties.Count == 1 && properties[0].Value.ValueKind == JsonValueKind.String)
                    return TryInnerCall(properties[0].Value.GetString(), out json);
                return false;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// 把一次调用里的原生工具与中间正文还原成历史消息：每次原生调用补一行 tool-call 和一行
        /// tool-result，最终正文留给 Content。推理通道（Reasoning）不进历史，它只用于展示。
        /// </summary>
        internal static IReadOnlyList<LlmMessage> BuildExtraMessages(IReadOnlyList<OpenCodeMessage> messages)
        {
            var extras = new List<LlmMessage>();
            if (messages == null || messages.Count == 0) return extras;

            int lastText = -1;
            for (int i = 0; i < messages.Count; i++)
                if (!string.IsNullOrEmpty(messages[i].Text)) lastText = i;

            for (int i = 0; i < messages.Count; i++)
            {
                var message = messages[i];
                // message 内部正文与工具的先后已在解析时丢失，近似按「先调用后正文」排。
                foreach (var tool in message.NativeTools)
                {
                    if (tool.Status is "running" or "streaming" or "pending") continue;
                    // 协议行被塞进原生通道的：已由 RecoverProtocolCalls 还原成正文里的调用，历史由宿主写
                    if (AgentToolCallParser.IsWrapperToolName(tool.Name)) continue;
                    extras.Add(new LlmMessage("assistant", CallLine(tool)));
                    extras.Add(new LlmMessage("user", ResultLine(tool)));
                }
                if (i != lastText && !string.IsNullOrEmpty(message.Text))
                    extras.Add(new LlmMessage("assistant", message.Text));
            }
            return extras;
        }

        private static string CallLine(OpenCodeNativeTool tool)
        {
            string args = "{}";
            if (!string.IsNullOrWhiteSpace(tool.Input))
            {
                try
                {
                    using var doc = JsonDocument.Parse(tool.Input);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object) args = tool.Input;
                }
                catch (JsonException)
                {
                }
            }
            string name = JsonSerializer.Serialize("native:" + tool.Name, AgentLoop.ToolResultJson);
            return "tool-call: {\"tool\":" + name + ",\"args\":" + args + "}";
        }

        private static string ResultLine(OpenCodeNativeTool tool)
        {
            string data = string.IsNullOrEmpty(tool.Output) ? tool.Status : tool.Output;
            return "tool-result: " + JsonSerializer.Serialize(
                new { ok = tool.Ok, data = Tools.ToolText.Clip(data) },
                AgentLoop.ToolResultJson);
        }

        internal static int PromptByteCount(IReadOnlyList<LlmMessage> messages)
            => Encoding.UTF8.GetByteCount(Flatten(messages) + ShellBlockedHint);

        internal static string Flatten(IReadOnlyList<LlmMessage> messages)
        {
            // shortcut: 单次调用只收一个 prompt，角色以标签并入正文；system 段之后立刻插入固定协议块
            var text = new StringBuilder();
            bool protocolDone = false;
            foreach (var message in messages ?? [])
            {
                if (message == null || string.IsNullOrEmpty(message.Content)) continue;
                text.Append('[').Append(message.Role).Append("]\n").Append(message.Content).Append("\n\n");
                if (!protocolDone && message.Role.Equals("system", StringComparison.OrdinalIgnoreCase))
                {
                    text.Append(Protocol);
                    protocolDone = true;
                }
            }
            if (!protocolDone) text.Insert(0, Protocol + "\n");
            return text.ToString();
        }
    }

    /// <summary>
    /// OpenCode 免费模型的硬编码轻量模式：生产网关对过大的请求体回 provider.free-limit
    /// （实测约 145 KB UTF-8），这里留足余量并计入 OpenCode 自身系统/工具开销。只对 opencode/* 免费模型启用。
    /// </summary>
    public static class OpenCodeFree
    {
        public const int PromptByteLimit = 120 * 1024;
        public const int OutputCompactTokens = 4000;

        public const string SummaryInstruction =
            "请把以下 agent 与用户的对话压缩为简洁中文摘要，供后续继续任务。必须保留：" +
            "用户最初目标的一句话原文（改过要求就保留最新版）；已完成的工具操作、结论与决定；" +
            "所有文件路径、函数/类型/符号名、命令、关键参数与数字（原样抄写，不要改写）；未决事项与明确的后续步骤。" +
            "摘要末尾加一行「检索线索：」列出 5-10 个可用于 ReadSession 搜索的关键词" +
            "（文件路径、符号、错误码、关键数字），并注明各自对应的大致步骤/工具名。" +
            "完整记录在本地，后续用 ReadSession(session=\"self\", query=\"关键词\") 按命中定位轮次与步骤，" +
            "不要宽读全部历史。只输出摘要正文，不要客套话，控制在 1500 字以内。\n\n";

        public const string CompactionHint =
            "（系统提示）免费模型单次请求体限额较低，较早对话已压缩成上面的摘要并保留了文件路径、数字、决定与未决项。" +
            "需要早期原文时，先用 ReadSession(session=\"self\", query=\"<摘要里的关键词或路径>\") 定位命中轮次，" +
            "再按 offset=轮号、step=步号、count=1 精确读取，不要一次拉取大段历史。";

        public const string OmittedPrefix =
            "【较早的对话已省略：免费模型单次请求体限额较低，只保留最近内容】\n" +
            "（本会话完整轮次仍在本地：用 ReadSession(session=\"self\", query=\"关键词\") 定位命中轮次与步骤再精确读回，不要一次读大段历史）\n";

        /// <summary>与 OpenCodeHub.IsFreeByName 同一口径：opencode/ 前缀且 modelID 里带 free。</summary>
        public static bool ByModelId(string model)
        {
            string id = (model ?? "").Trim();
            if (!id.StartsWith(OpenCodeModelId.Prefix, StringComparison.OrdinalIgnoreCase)) return false;
            id = id[OpenCodeModelId.Prefix.Length..];
            int at = id.LastIndexOf('@');
            if (at > 0) id = id[..at];
            return id.Contains("free", StringComparison.OrdinalIgnoreCase);
        }
    }
}
