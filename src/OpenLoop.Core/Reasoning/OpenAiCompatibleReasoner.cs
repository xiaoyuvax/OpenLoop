using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Tools;

namespace OpenLoop.Core.Reasoning
{
    /// <summary>
    /// OpenAI 兼容的 chat/completions 通道。不流式（v0 取舍：一次补全等完整返回）。
    /// 代价：长任务期间界面只能靠工具状态提示，不能用逐 token 输出。
    /// OpenRouter 会自动请求 usage.include，以便把真实成本记进账本。
    /// </summary>
    public sealed class OpenAiCompatibleReasoner : IReasoner, IStreamingReasoner, IModelIdentified
    {
        private static readonly HttpClient Http = new(new SocketsHttpHandler())
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        /// <summary>流式首包超时：网关多久不回包就判超时；<=0 表示沿用 HttpClient.Timeout（10 分钟）。</summary>
        public TimeSpan FirstResponseTimeout { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>单次流式正文的静默上限：这么久没吐完就判这次尝试失败并重发；<=0 表示不限。</summary>
        public TimeSpan StreamTimeout { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// 两句数据之间的静默上限：网关回了头却一直不吐内容时，不必等满 <see cref="StreamTimeout"/>。
        /// 每读到一行就重新计时；&lt;=0 表示关闭。
        /// </summary>
        public TimeSpan StreamIdleTimeout { get; set; } = TimeSpan.FromSeconds(90);

        /// <summary>
        /// 连续多少次「上游把错误塞进 200 的 SSE 帧」就放弃这一轮（&lt;=0 表示一直重试）。
        /// 连接层故障（首包超时 / 正文停滞 / 断流截断）不算在里面：那属于节点级故障，
        /// 与 <see cref="SendWithRetryAsync"/> 的连接失败同一口径，按指数退避重试到取消为止
        /// （免费模型靠 ConnMan 换节点自愈，撞 3 次就停会等不到切换完成）。
        /// </summary>
        public int StreamStallLimit { get; set; } = 3;

        /// <summary>
        /// 5xx 的连续重试上限（&lt;=0 表示一直重试到取消）。连接层失败与 429 瞬时限流不计它的额度
        /// （那两类等一会儿就会回来）；网关持续 5xx 时无限退避会让界面永远停在「工作中」，
        /// 撞顶后抛 <see cref="UpstreamStreamFailureException"/> 交宿主按柔性收尾处理。
        /// </summary>
        public int TransientRetryLimit { get; set; } = 8;

        /// <summary>
        /// 连接/网关类重试退避的起步间隔（毫秒）：默认 2000（2s、4s、8s…按 <see cref="BackoffDelayMs(int)"/> 封顶 30s）。
        /// 网关换节点/重启后需要一点反应时间，起步太快只会反复撞同一堵墙（用户反馈 2026-12-18）。
        /// 只给计时用例调小用：并行全量跑时 3 秒窗口等不到第二次退避（F-f35c9c3a），别靠加长断言阈值掩盖。
        /// </summary>
        public int RetryBaseDelayMs { get; set; } = 2000;

        /// <summary>
        /// 模型把聊天模板标记泄进正文并退化成复读时的提示。这种输出是确定性的，重发只会再来一遍。
        /// </summary>
        internal const string DegenerateMessage =
            "模型输出退化：正文在反复输出同一段标记/片段（常见于网关把聊天模板标记泄进正文），已中止本轮。"
            + "换一个支持工具调用的文本模型再试。";


        /// <summary>进度回调（等待模型响应 / 第 N 次重试 / 放弃），供宿主给视觉反馈。</summary>
        public Action<ReasonerProgress> OnProgress { get; set; }

        /// <summary>一次进度通知：阶段（自然语言）、第几次尝试、已耗时。</summary>
        public sealed record ReasonerProgress(string Phase, int Attempt, TimeSpan Elapsed);

        private static readonly JsonSerializerOptions PayloadJson = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly string _endpoint;
        private readonly string _model;
        private readonly string _apiKey;
        private readonly bool _includeUsage;
        private readonly string _effort;

        /// <summary>可声明的工具表（由 AgentLoop 注入）。为空时只走文本协议。</summary>
        public IReadOnlyList<ITool> Tools { get; set; }

        /// <summary>该通道已明确拒绝工具表：此后不再带 tools，退回文本协议。</summary>
        private bool _toolsUnsupported;

        /// <summary>该通道已明确拒绝图片输入：此后剥掉消息里的附件重发，不判整轮失败。</summary>
        private bool _imagesUnsupported;

        private sealed class ImagesUnsupportedException : Exception;

        /// <summary>Request-level output token cap (max_tokens); &lt;=0 means unlimited. Set by host from the task budget.</summary>
        public int MaxOutputTokens { get; set; }

        /// <summary>请求里的模型名（学习「撞过的真实窗口」时按它记账）。</summary>
        public string ModelId => _model;

        /// <summary>
        /// 调用频率限制（次/分，0 = 不限制）：发请求前在一分钟窗口里排队，避免把上游打到 429。
        /// 由宿主从设置的逐模型覆盖读入（<see cref="CallRate"/>）。
        /// </summary>
        public int CallsPerMinute { get; set; }

        /// <summary>限流记账键（默认 = 请求里的模型名）：同一模型换到另一个提供商时由宿主传入带 @提供商 的完整 id。</summary>
        public string RateKey { get; set; }

        /// <summary>
        /// 本地限流真的把请求拦下来时回调（模型 id、次/分、这轮等了多久）。
        /// 宿主据此弹通知：限流正在生效，用户才知道要不要关掉它。
        /// </summary>
        public Action<string, int, TimeSpan> OnThrottled { get; set; }

        public OpenAiCompatibleReasoner(string baseUrl, string model, string apiKey, string effort = null)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("baseUrl 不能为空", nameof(baseUrl));
            _endpoint = ResolveEndpoint(baseUrl);
            _model = model ?? "";
            _apiKey = apiKey ?? "";
            _effort = string.IsNullOrWhiteSpace(effort) ? null : effort.Trim();
            _includeUsage = new Uri(_endpoint).Host.EndsWith("openrouter.ai", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveEndpoint(string baseUrl)
        {
            string trimmed = baseUrl.Trim().TrimEnd('/');
            return trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : trimmed + "/chat/completions";
        }

        public async Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            using var response = await SendPayloadAsync(
                withTools => JsonSerializer.Serialize(BuildPayload(messages, false, withTools), PayloadJson),
                WantsTools(messages), ct);
            string body = await response.Content.ReadAsStringAsync(ct);
            return Parse(body);
        }

        public async Task<CompletionResult> StreamAsync(
            IReadOnlyList<LlmMessage> messages, Action<string> onDelta, CancellationToken ct = default,
            Action<string> onReasoning = null, Action onRestart = null)
        {
            int attempt = 0;
            int stalls = 0;
            while (true)
            {
                string failure;
                try
                {
                    using var response = await SendPayloadAsync(
                        withTools => JsonSerializer.Serialize(BuildPayload(messages, true, withTools), PayloadJson),
                        WantsTools(messages), ct, HttpCompletionOption.ResponseHeadersRead);

                    await using var stream = await response.Content.ReadAsStreamAsync(ct);
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    // 单次尝试的静默上限：否则网关开始输出后卡住，界面会永远停在“运行中”。
                    using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (StreamTimeout > TimeSpan.Zero) bodyCts.CancelAfter(StreamTimeout);
                    return await ParseStreamAsync(reader, onDelta, bodyCts.Token, onReasoning, StreamIdleTimeout);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // 正文停滞是节点级故障（网关把连接攥着不吐字节）：与连接失败同一口径，
                    // 靠退避重试到取消，不计 StreamStallLimit（免费模型要等 ConnMan 换节点，
                    // 3 次就停会等不到切换完成，F-6bc5a0e8）。
                    failure = StreamIdleTimeout > TimeSpan.Zero
                        ? $"正文停滞：{StreamIdleTimeout.TotalSeconds:0} 秒没有新数据"
                        : $"正文 {StreamTimeout.TotalSeconds:0} 秒未吐完";
                }
                catch (StreamTruncatedException ex) when (!ct.IsCancellationRequested)
                {
                    // 网关在结束标记前掐断连接：半截正文必须整轮丢弃重发；属节点级故障，不计停滞额度。
                    failure = ex.Message;
                }
                catch (FirstResponseTimeoutException ex)
                {
                    // 网关接了连接却不回响应头：与连接层失败同一口径退避重发，不计停滞额度。
                    failure = ex.Message;
                }
                catch (StreamErrorFrameException ex) when (!ct.IsCancellationRequested)
                {
                    // 网关把上游错误塞进 200 的 SSE 帧（实测 AMD 中转回 "Trae 嵌套流式事件无效"）：
                    // 这类中转故障多是瞬时的，一次坏帧不该作废整轮（那一轮已跑了 195 步）。
                    // 免费额度耗尽重发没用，直接交出去让宿主走 ConnMan 换节点；
                    // 瞬时限流（429 / 模型并发打满）与中转故障一样重发，只是不占停滞额度。
                    if (ServerNotice.LooksQuota(ex.Message) && !ServerNotice.LooksRateLimited(ex.Message)) throw;
                    if (ServerNotice.LooksRateLimited(ex.Message))
                    {
                        stalls = 0;
                        failure = $"接口限流：{ex.Message}";
                    }
                    else
                    {
                        stalls++;
                        failure = ex.Message;
                        if (StreamStallLimit > 0 && stalls >= StreamStallLimit)
                            throw new UpstreamStreamFailureException(
                                $"上游网关连续 {stalls} 次返回流式错误（{failure}）。");
                    }
                }
                catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested)
                {
                    stalls = 0;
                    failure = TransientReason(ex);
                }

                // 正文已经开始输出也可能被网关掐断（ResponseEnded/连接被关）：整轮丢掉重发。
                // 重发前通知宿主清掉半截输出，所以不会出现正文重复。
                attempt++;
                onRestart?.Invoke();
                await RetryLaterAsync(attempt, failure, ct);
            }
        }

        /// <summary>
        /// 请求体：带工具表时走原生调用，否则只发文本历史。压缩摘要请求只有一条 user 消息，
        /// 不带工具表——它不是 agent 轮次，不该产生工具调用。
        /// </summary>
        private RequestPayload BuildPayload(IReadOnlyList<LlmMessage> messages, bool stream, bool withTools)
            => new()
            {
                Model = _model,
                Stream = stream,
                Messages = NativeToolWire.Messages(_imagesUnsupported ? WithoutAttachments(messages) : messages),
                Tools = withTools ? NativeToolWire.Declare(Tools) : null,
                Usage = _includeUsage ? new UsageOption() : null,
                StreamOptions = stream && _includeUsage ? new StreamOption { IncludeUsage = true } : null,
                Reasoning = _effort == null ? null : new ReasoningOption { Effort = _effort },
                IncludeReasoning = true,
                MaxTokens = MaxOutputTokens > 0 ? MaxOutputTokens : null
            };

        /// <summary>
        /// 模型不接受图片时重发用的浅拷贝：只清掉每条消息的附件，正文/工具调用原样保留。
        /// 附件走 content part 而不进正文，剥掉后 tool-result 的文本说明仍在。
        /// </summary>
        private static IReadOnlyList<LlmMessage> WithoutAttachments(IReadOnlyList<LlmMessage> messages)
        {
            if (messages == null) return messages;
            var copy = new List<LlmMessage>(messages.Count);
            foreach (var message in messages)
            {
                if (message == null || message.Attachments is not { Count: > 0 })
                {
                    copy.Add(message);
                    continue;
                }
                copy.Add(new LlmMessage(message.Role, message.Content) { BackgroundLabel = message.BackgroundLabel });
            }
            return copy;
        }

        private bool WantsTools(IReadOnlyList<LlmMessage> messages)
            => Tools is { Count: > 0 }
               && messages != null
               && messages.Any(m => string.Equals(m?.Role, "system", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 发一次请求。网关明确拒绝工具表（400/422 且报错指向 tools）时关掉工具表重发，
        /// 该通道此后走文本协议——不能让一个不认 tools 的 provider 直接判整轮失败。
        /// </summary>
        private async Task<HttpResponseMessage> SendPayloadAsync(
            Func<bool, string> json, bool wantsTools, CancellationToken ct,
            HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
        {
            while (true)
            {
                bool withTools = wantsTools && !_toolsUnsupported;
                string body = json(withTools);
                try
                {
                    return await SendWithRetryAsync(() => BuildRequest(body), withTools, ct, option);
                }
                catch (ToolsUnsupportedException)
                {
                    // 标记已在 SendWithRetryAsync 里置上；下一圈自动不带工具表
                }
                catch (ImagesUnsupportedException)
                {
                    // 标记已在 SendWithRetryAsync 里置上；下一圈用剥掉附件的 payload
                }
            }
        }

        private sealed class ToolsUnsupportedException : Exception;

        /// <summary>报错是否在拒绝工具表（而不是拒绝模型名、鉴权之类）。</summary>
        internal static bool LooksLikeToolRejection(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return false;
            string text = body.ToLowerInvariant();
            if (!text.Contains("tool")) return false;
            foreach (string signal in new[]
                     {
                         "unsupported", "not support", "not supported", "unknown", "unrecognized",
                         "invalid", "unexpected", "不支持", "未知", "非法"
                     })
                if (text.Contains(signal)) return true;
            return false;
        }

        private HttpRequestMessage BuildRequest(string json)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
            if (!string.IsNullOrWhiteSpace(_apiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return request;
        }

        /// <summary>
        /// 发送与失败重试策略：
        /// 429 瞬时限流、连接层失败（网络异常 / 拒绝连接 / 超时）→ 指数退避，不设上限，只有取消令牌能中断；
        /// 5xx → 指数退避（<see cref="RetryBaseDelayMs"/> 起步、封顶 30s）重试，连续 <see cref="TransientRetryLimit"/> 次仍失败则抛
        /// <see cref="UpstreamStreamFailureException"/> 交宿主柔性收尾（&lt;=0 表示不设上限）；
        /// 免费额度耗尽（provider.free-limit）与 401/402/403 鉴权/额度 → 立即失败，不重试（前者交给 ConnMan 换节点）；
        /// 其余 4xx（参数/请求构造类）→ 同一请求最多重试 1 次（循环里内容变了计数自然刷新）。
        /// 正文阶段的断流由 <see cref="StreamAsync"/> 自己整轮重发（含 onRestart 通知宿主清屏）。
        /// </summary>
        private async Task<HttpResponseMessage> SendWithRetryAsync(
            Func<HttpRequestMessage> factory, bool withTools, CancellationToken ct,
            HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
        {
            int transientAttempt = 0;
            int paramRetried = 0;
            // 429 瞬时限流的重试次数单独计数：它不设上限（见下面的 429 分支），只用于退避节奏
            int rateAttempt = 0;
            // 连接层失败的次数单独计数：它不设上限（见下面的 catch），只用于退避节奏与进度文案
            int connectAttempt = 0;
            Report("等待模型响应…", 0, TimeSpan.Zero);
            while (true)
            {
                HttpResponseMessage response;
                try
                {
                    // 频率限制：窗口里打满了就先等，别把上游打到 429（0 = 不限制，直接放行）
                    // 真等过就通报宿主：限流正在起作用，用户据此决定要不要关掉它
                    string rateKey = string.IsNullOrWhiteSpace(RateKey) ? _model : RateKey;
                    TimeSpan throttled = await CallRate.ThrottleAsync(rateKey, CallsPerMinute, ct).ConfigureAwait(false);
                    if (throttled > TimeSpan.Zero) OnThrottled?.Invoke(_model, CallsPerMinute, throttled);
                    // 调用已在 ThrottleAsync 内与检查一起原子登记，这里不再单独 Record
                    response = await SendOnceAsync(factory, option, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (IsTransient(ex))
                {
                    // 连接层失败（拒绝连接/DNS 没通/连接被重置/超时）不设上限：VPN 换节点、网关重启
                    // 这类「根本没连上」的故障等一会儿就会回来，按 TransientRetryLimit 放弃等于把一次
                    // 网络抖动变成停轮（2026-12-10 实测：ConnMan 在 0 点切回本地节点，teamorouter 有
                    // 两分多钟不可达，网关连续 8 次连接失败，整轮被判停）。与 OpenCode 通道的
                    // RetryConnectAsync 同一口径：只有取消令牌与用户「停止」能收尾。
                    // 有响应但报错的（5xx/429）仍按 TransientRetryLimit 撞顶——那才可能是「这一轮本身不行」。
                    connectAttempt++;
                    await RetryLaterAsync(connectAttempt, TransientReason(ex), ct);
                    continue;
                }

                if (response.IsSuccessStatusCode) return response;

                string body = await response.Content.ReadAsStringAsync(ct);
                int code = (int)response.StatusCode;
                string phrase = response.ReasonPhrase;
                response.Dispose();

                // 有的网关不接受 tools：关掉工具表重发，别把整轮判死（文本协议仍可用）
                if (withTools && code is 400 or 422 && LooksLikeToolRejection(body))
                {
                    _toolsUnsupported = true;
                    throw new ToolsUnsupportedException();
                }

                // 模型不支持图片输入：剥掉附件重发（文本正文与工具结果仍在）。
                // 只在还没剥过时处理；剥过仍 400 说明是别的问题，走下面的普通错误分类。
                if (!_imagesUnsupported && code is 400 or 422 && ServerNotice.LooksImageUnsupported(body))
                {
                    _imagesUnsupported = true;
                    throw new ImagesUnsupportedException();
                }

                switch (ClassifyStatus(code, body))
                {
                    case StatusClass.NoRetry:
                        throw ApiError(code, phrase, body);
                    case StatusClass.ParamRetry when paramRetried++ > 0:
                        throw ApiError(code, phrase, body);
                }
                if (code == 429)
                {
                    // 瞬时限流（模型并发打满 / 上游排队）：上游还活着，只是要我们等，与连接层同一口径不设上限，
                    // 只有取消令牌与用户「停止」能收尾（2026-12-10 实测：teamorouter 持续 429，撞
                    // TransientRetryLimit=8 后整轮判停，用户只看到「列一下当前目录」没做，回了句「已停止重试」）。
                    // 退避走 RetryBackoff（5s 起、封顶 5 分钟），别用 1s→30s 的短节奏反复打上游。
                    rateAttempt++;
                    await RetryLaterAsync(rateAttempt, $"接口限流（429）：{ErrorBriefWithType(body)}", ct,
                        RetryBackoff.Next(rateAttempt - 1));
                    continue;
                }
                transientAttempt++;
                if (TransientExhausted(transientAttempt))
                    throw new UpstreamStreamFailureException(
                        $"网关连续 {transientAttempt} 次返回 HTTP {code}，已停止重试。");
                await RetryLaterAsync(transientAttempt, $"HTTP {code}", ct);
            }
        }

        /// <summary>单次发送：流式加首包超时，避免网关不回包时干等 HttpClient.Timeout 的 10 分钟。</summary>
        private async Task<HttpResponseMessage> SendOnceAsync(
            Func<HttpRequestMessage> factory, HttpCompletionOption option, CancellationToken ct)
        {
            if (option == HttpCompletionOption.ResponseHeadersRead && FirstResponseTimeout > TimeSpan.Zero)
            {
                using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
                first.CancelAfter(FirstResponseTimeout);
                try
                {
                    return await Http.SendAsync(factory(), option, first.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new FirstResponseTimeoutException(
                        $"首包 {FirstResponseTimeout.TotalSeconds:0} 秒没有响应");
                }
            }
            return await Http.SendAsync(factory(), option, ct);
        }

        /// <summary>网关接了连接却一直不给响应头；不算瞬时错误，交给 StreamAsync 计停滞次数。</summary>
        private sealed class FirstResponseTimeoutException(string message) : Exception(message);

        /// <summary>连续瞬时失败是否撞顶：撞顶就交宿主柔性收尾，不再空转。</summary>
        private bool TransientExhausted(int attempt)
            => TransientRetryLimit > 0 && attempt >= TransientRetryLimit;

        /// <summary>重试前先报进度，再按指数退避等待；等待期间每秒刷新剩余秒数。只有取消令牌能中断。</summary>
        private async Task RetryLaterAsync(int attempt, string reason, CancellationToken ct, TimeSpan? delay = null)
        {
            var deadline = DateTime.UtcNow + (delay ?? TimeSpan.FromMilliseconds(BackoffDelayMs(attempt, RetryBaseDelayMs)));
            while (true)
            {
                TimeSpan left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                Report($"{reason}，{(int)Math.Ceiling(left.TotalSeconds)} 秒后重试", attempt, TimeSpan.Zero);
                await Task.Delay(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1), ct);
            }
            // 倒计时归零后请求就要发了：别让「1 秒后重试」粘在界面上
            Report("等待模型响应…", 0, TimeSpan.Zero);
        }

        /// <summary>瞬时错误的判定：网络异常、连接中断（含流被网关掐断的 ResponseEnded）、Socket 断开、超时（非用户取消）。</summary>
        internal static bool IsTransient(Exception ex)
            => ex is HttpRequestException || ex is IOException || ex is System.Net.Sockets.SocketException
                || ex is OperationCanceledException;

        /// <summary>把瞬时错误翻成人话，供进度回调与错误消息显示。</summary>
        internal static string TransientReason(Exception ex) => ex switch
        {
            OperationCanceledException => "超时无响应",
            System.Net.Sockets.SocketException => "网络中断",
            IOException => "连接中断",
            HttpRequestException => "网络/网关错误",
            _ => ex.GetType().Name
        };

        /// <summary>进度回调：反馈代码不允许影响主流程。</summary>
        private void Report(string phase, int attempt, TimeSpan elapsed)
        {
            try { OnProgress?.Invoke(new ReasonerProgress(phase, attempt, elapsed)); }
            catch { }
        }

        internal enum StatusClass { Transient, NoRetry, ParamRetry }

        /// <summary>
        /// 按状态码分类重试策略：5xx=瞬时（退避重试）；429=瞬时限流，同 5xx 退避重试到好
        /// （只有免费额度耗尽 provider.free-limit 例外，交给宿主走 ConnMan 换节点）；
        /// 401/402/403=鉴权/额度，不重试；其余 4xx=同请求重试 1 次。
        /// </summary>
        internal static StatusClass ClassifyStatus(int code, string body = null)
        {
            if (code >= 500) return StatusClass.Transient;
            if (code == 429) return ServerNotice.IsFreeLimit(body) ? StatusClass.NoRetry : StatusClass.Transient;
            if (code is 401 or 402 or 403) return StatusClass.NoRetry;
            return StatusClass.ParamRetry;
        }

        /// <summary>指数退避：1s、2s、4s…封顶 30s。</summary>
        internal static int BackoffDelayMs(int attempt, int baseMs = 1000)
        {
            int basis = Math.Max(1, baseMs);
            double delay = basis * Math.Pow(2, Math.Clamp(attempt - 1, 0, 5));
            return (int)Math.Min(Math.Min(30_000, basis * 32d), delay);
        }

        private static InvalidOperationException ApiError(int code, string phrase, string body)
            => new($"模型接口返回 {code} {phrase}：{ErrorBriefWithType(body)}");

        /// <summary>网关错误体优先取 error.message（人话），拿不到再退回截断的原文。</summary>
        internal static string ErrorBrief(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    // 常见两种形状：{"error":{"message":…}} 与 {"detail":{"error":{"message":…}}}（实测 AMD 中转用后者）
                    if (Message(doc.RootElement) is { Length: > 0 } text) return text;
                    if (doc.RootElement.TryGetProperty("detail", out var detail)
                        && detail.ValueKind == JsonValueKind.Object
                        && Message(detail) is { Length: > 0 } nested) return nested;
                }
            }
            catch (JsonException)
            {
            }
            return body.Length <= 500 ? body : body[..500] + "…";

            static string Message(JsonElement node)
                => node.TryGetProperty("error", out var error)
                   && error.ValueKind == JsonValueKind.Object
                   && error.TryGetProperty("message", out var message)
                   && message.ValueKind == JsonValueKind.String
                    ? message.GetString()
                    : null;
        }

        /// <summary>
        /// 错误体带类型号（error.type，如 provider.free-limit / rate_limit_error）时拼成「type：message」，
        /// 与 OpenCode 通道 DescribeFailure 同一形状——两个通道看到的限流/额度消息一致，
        /// 报障时也有同一个错误号可查（用户反馈 2026-12-06：429 消息要对齐 provider.free-limit）。
        /// message 已以 type 开头、或取不到 type 时退回 <see cref="ErrorBrief"/>。
        /// </summary>
        internal static string ErrorBriefWithType(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (Typed(doc.RootElement) is { Length: > 0 } text) return text;
                    if (doc.RootElement.TryGetProperty("detail", out var detail)
                        && detail.ValueKind == JsonValueKind.Object
                        && Typed(detail) is { Length: > 0 } nested) return nested;
                }
            }
            catch (JsonException)
            {
            }
            return ErrorBrief(body);

            static string Typed(JsonElement node)
            {
                if (!node.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object) return "";
                string type = error.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
                    ? t.GetString() : null;
                string message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString() : null;
                if (string.IsNullOrEmpty(message)) return string.IsNullOrEmpty(type) ? "" : type;
                if (string.IsNullOrEmpty(type)) return message;
                return message.StartsWith(type, StringComparison.Ordinal) ? message : type + "：" + message;
            }
        }

        /// <summary>
        /// 退化检测：正常行文里 6 字窗口几乎都不相同；模型退化成复读模板标记时，
        /// 最后 256 个字符里只剩十几种窗口，据此立刻判失败，不必等满超时。
        /// </summary>
        internal static bool LooksDegenerate(StringBuilder text)
        {
            const int window = 6;
            const int tail = 256;
            const int enough = 40;   // 窗口种数达到这个数就认为还在正常输出
            if (text == null || text.Length < tail) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = text.Length - tail; i + window <= text.Length; i++)
            {
                seen.Add(text.ToString(i, window));
                if (seen.Count >= enough) return false;
            }
            return true;
        }


        internal static async Task<CompletionResult> ParseStreamAsync(
            TextReader reader, Action<string> onDelta, CancellationToken ct = default,
            Action<string> onReasoning = null, TimeSpan idleTimeout = default)
        {
            var content = new StringBuilder();
            var reasoning = new StringBuilder();
            var toolCalls = new Dictionary<int, NativeToolWire.NativeCallDraft>();
            string finish = null;
            string error = null;
            decimal? cost = null;
            int? tokensIn = null;
            int? tokensOut = null;
            bool terminated = false;   // 正常收尾：读到 [DONE] 或网关给了 finish_reason

            using var idle = idleTimeout > TimeSpan.Zero
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : null;

            while (true)
            {
                idle?.CancelAfter(idleTimeout);
                if (await reader.ReadLineAsync(idle?.Token ?? ct) is not { } line) break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string data = line[5..].Trim();
                if (data.Length == 0) continue;
                if (data == "[DONE]") { terminated = true; break; }

                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;

                decimal? chunkCost = ReadCost(root);
                if (chunkCost.HasValue) cost = chunkCost;
                var usage = ReadUsage(root);
                if (usage.In.HasValue) tokensIn = usage.In;
                if (usage.Out.HasValue) tokensOut = usage.Out;

                // 有的网关把上游错误塞进 200 的 SSE 帧里（choices 为空 + error），不能当成「模型没说话」
                if (ReadStreamError(root) is { } chunkError) error = chunkError;

                if (!root.TryGetProperty("choices", out var choices)
                    || choices.ValueKind != JsonValueKind.Array
                    || choices.GetArrayLength() == 0)
                    continue;

                var choice = choices[0];
                if (choice.TryGetProperty("delta", out var delta))
                {
                    //推理模型把「思考」放在 reasoning（OpenRouter）或 reasoning_content（其他网关）里
                    foreach (string piece in ReadReasoningPieces(delta))
                    {
                        reasoning.Append(piece);
                        onReasoning?.Invoke(piece);
                    }
                    if (LooksDegenerate(reasoning)) throw new DegenerateOutputException(DegenerateMessage);
                }
                if (choice.TryGetProperty("delta", out delta)
                    && delta.TryGetProperty("content", out var pieceEl)
                    && pieceEl.ValueKind == JsonValueKind.String)
                {
                    string piece = pieceEl.GetString();
                    if (!string.IsNullOrEmpty(piece))
                    {
                        content.Append(piece);
                        onDelta?.Invoke(piece);
                        if (LooksDegenerate(content)) throw new DegenerateOutputException(DegenerateMessage);
                    }
                }
                if (choice.TryGetProperty("delta", out delta))
                    NativeToolWire.MergeDelta(delta, toolCalls);
                if (choice.TryGetProperty("finish_reason", out var f) && f.ValueKind == JsonValueKind.String)
                {
                    finish = f.GetString();
                    if (!string.IsNullOrEmpty(finish)) terminated = true;
                }
            }

            // 网关可能在正文吐到一半时用 error 帧掐断（finish_reason 不会再来）：同样算失败，
            // 不能把半截正文当成正常回答交出去。
            if (error != null && finish == null)
                throw new StreamErrorFrameException(error);

            // 流在读到此帧之前就断了（没有 [DONE]、也没有非空 finish_reason）：这是被掐断的半截回答。
            // 主流 OpenAI 兼容网关要么给 [DONE]、要么给 finish_reason，二者都没有就是异常收尾。
            // 当成正常结果返回会让用户看到半句话，调用方无从判断——抛给 StreamAsync 整轮重发。
            if (!terminated)
                throw new StreamTruncatedException("流式响应在收到结束标记前被中断");

            var calls = NativeToolWire.Complete(toolCalls);
            string text = PreferNativeCalls(content.ToString(), calls);

            return new CompletionResult
            {
                Content = text,
                Reasoning = reasoning.ToString(),
                Cost = cost,
                FinishReason = finish,
                TokensIn = tokensIn,
                TokensOut = tokensOut
            };
        }

        private static string ReadStreamError(JsonElement root)
            => root.TryGetProperty("error", out var error)
               && error.ValueKind == JsonValueKind.Object
               && error.TryGetProperty("message", out var message)
               && message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : null;

        /// <summary>
        /// 原生调用优先：正文里若还夹着文本协议就切掉，避免同一次调用被执行两遍；
        /// 原生调用本身翻成一行一条 tool-call，后续解析与执行链不必认识两套协议。
        /// </summary>
        private static string PreferNativeCalls(string content, IReadOnlyList<NativeToolWire.NativeCall> calls)
        {
            if (calls == null || calls.Count == 0) return content;
            string prose = AgentToolCallParser.CutToolCallText(content);
            return (prose.Length == 0 ? "" : prose + "\n") + NativeToolWire.RenderCalls(calls);
        }

        internal static CompletionResult Parse(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (!root.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                // 网关把错误放在 error 里而不是 choices（同一类故障的非流式形态）：
                // 报错文案要带上它的 message，否则用户只看到「没有 choices」。
                if (ReadStreamError(root) is { } error) throw new StreamErrorFrameException(error);
                throw new InvalidOperationException("模型接口返回中没有 choices");
            }

            var choice = choices[0];
            string content = "";
            string reasoning = "";
            if (choice.TryGetProperty("message", out var message))
            {
                if (message.TryGetProperty("content", out var contentEl)
                    && contentEl.ValueKind == JsonValueKind.String)
                {
                    content = contentEl.GetString() ?? "";
                }
                reasoning = string.Concat(ReadReasoningPieces(message));
                content = PreferNativeCalls(content, NativeToolWire.ReadCalls(message));
            }

            string finish = choice.TryGetProperty("finish_reason", out var f) && f.ValueKind == JsonValueKind.String
                ? f.GetString()
                : null;

            var parsedUsage = ReadUsage(root);
            return new CompletionResult
            {
                Content = content,
                Reasoning = reasoning,
                Cost = ReadCost(root),
                FinishReason = finish,
                TokensIn = parsedUsage.In,
                TokensOut = parsedUsage.Out
            };
        }

        /// <summary>取出一个 delta/message 里的推理片段：优先 reasoning/reasoning_content 字符串，
        /// 没有时再读 reasoning_details（Anthropic/Gemini/GLM 等在 OpenRouter 上的标准形态）。</summary>
        private static IEnumerable<string> ReadReasoningPieces(JsonElement node)
        {
            bool found = false;
            foreach (string name in (string[])["reasoning", "reasoning_content"])
            {
                if (node.TryGetProperty(name, out var el)
                    && el.ValueKind == JsonValueKind.String
                    && el.GetString() is { Length: > 0 } piece)
                {
                    found = true;
                    yield return piece;
                }
            }
            if (found) yield break;

            if (!node.TryGetProperty("reasoning_details", out var details)
                || details.ValueKind != JsonValueKind.Array)
                yield break;

            foreach (var item in details.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                foreach (string field in (string[])["text", "summary"])
                {
                    if (item.TryGetProperty(field, out var value)
                        && value.ValueKind == JsonValueKind.String
                        && value.GetString() is { Length: > 0 } piece)
                    {
                        yield return piece;
                        break;
                    }
                }
            }
        }

        private static (int? In, int? Out) ReadUsage(JsonElement root)
        {
            if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
                return (null, null);

            int? input = null;
            int? output = null;
            if (usage.TryGetProperty("prompt_tokens", out var inp)
                && inp.ValueKind == JsonValueKind.Number && inp.TryGetInt32(out int i))
                input = i;
            if (usage.TryGetProperty("completion_tokens", out var outp)
                && outp.ValueKind == JsonValueKind.Number && outp.TryGetInt32(out int o))
                output = o;
            return (input, output);
        }

        private static decimal? ReadCost(JsonElement root)
        {
            if (root.TryGetProperty("usage", out var usage)
                && usage.ValueKind == JsonValueKind.Object
                && usage.TryGetProperty("cost", out var cost)
                && cost.ValueKind == JsonValueKind.Number
                && cost.TryGetDecimal(out decimal value))
                return value;
            return null;
        }

        private sealed class RequestPayload
        {
            public string Model { get; init; }
            public bool Stream { get; init; }

            /// <summary>线上消息：可能是纯文本，也可能是带 tool_calls / role:tool 的结构。</summary>
            public List<object> Messages { get; init; }

            /// <summary>工具声明（JSON Schema）。为 null 时该通道走文本协议。</summary>
            public List<object> Tools { get; init; }

            public UsageOption Usage { get; init; }
            public StreamOption StreamOptions { get; init; }
            public ReasoningOption Reasoning { get; init; }

            /// <summary>OpenRouter 扩展：要求上游把推理过程一并返回（reasoning 增量）。</summary>
            [JsonPropertyName("include_reasoning")]
            public bool? IncludeReasoning { get; init; }

            /// <summary>Request-level output token cap; null means unlimited.</summary>
            [JsonPropertyName("max_tokens")]
            public int? MaxTokens { get; init; }
        }

        private sealed class UsageOption
        {
            public bool Include { get; init; } = true;
        }

        private sealed class StreamOption
        {
            public bool IncludeUsage { get; init; }
        }

        private sealed class ReasoningOption
        {
            public string Effort { get; init; }
        }
    }

    /// <summary>这一步的输出退化成复读：调用方可以丢掉这次输出重发一次，不必作废整轮。</summary>
    internal sealed class DegenerateOutputException : InvalidOperationException
    {
        public DegenerateOutputException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// 网关把上游错误塞进 200 的 SSE 帧（choices 为空 + error）。额度/鉴权类原样交给宿主；
    /// 其余由 <see cref="OpenAiCompatibleReasoner.StreamAsync"/> 重发，重试用尽才交出去。
    /// </summary>
    internal sealed class StreamErrorFrameException : InvalidOperationException
    {
        public StreamErrorFrameException(string message) : base($"模型返回错误：{message}")
        {
        }
    }

    /// <summary>
    /// 流式响应在收到结束标记（[DONE] / 非空 finish_reason）之前被网关掐断。
    /// 由 <see cref="OpenAiCompatibleReasoner.StreamAsync"/> 整轮重发并重发前通知宿主清屏，
    /// 避免把半截正文当成正常回答交出去。
    /// </summary>
    internal sealed class StreamTruncatedException : IOException
    {
        public StreamTruncatedException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// 上游网关持续回流式错误（中转故障），重发已用尽。与额度类失败区分开：
    /// 这条由 AgentLoop 按「柔性收尾」处理，把已跑进度交回用户，而不是整轮判失败。
    /// </summary>
    internal sealed class UpstreamStreamFailureException : InvalidOperationException
    {
        public UpstreamStreamFailureException(string message) : base(message)
        {
        }
    }
}
