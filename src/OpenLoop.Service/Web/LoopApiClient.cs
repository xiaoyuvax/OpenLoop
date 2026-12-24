using System.Net;
using OpenLoop.Core.Store;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 访问 I 的 /api/loop/*。地址优先取 runtime/i.json，其次默认 19181；
    /// I 换端口（重启后顺延）时自动重新发现一次。
    /// </summary>
    public sealed class LoopApiClient : IDisposable
    {
        private readonly string _key;
        private readonly TimeSpan _timeout;
        private HttpClient _http;
        private HttpClient _long;
        private readonly object _clientLock = new();

        public LoopApiClient(string endpoint = null, string key = null, TimeSpan? timeout = null)
        {
            _key = key ?? KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            _timeout = timeout ?? TimeSpan.FromSeconds(30);
            Endpoint = string.IsNullOrWhiteSpace(endpoint) ? Discover() : endpoint;
            _http = NewClient(Endpoint);
            // 压缩要等一次模型摘要（服务端 120 秒上限 + 传输余量）：复用同一份长超时客户端
            _long = NewClient(Endpoint, TimeSpan.FromMinutes(5));
        }
        public string Endpoint { get; private set; }

        public static string Discover()
        {
            var info = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(BusRoles.I));
            return info is { IsAlive: true } && !string.IsNullOrWhiteSpace(info.Bus)
                ? info.Bus
                : "127.0.0.1:19181";
        }

        public async Task<LoopEvolveState> EvolveAsync(string workspace, string model, string effort,
            CancellationToken ct = default)
            => await PostAsync<LoopEvolveState>("/api/loop/evolve", new { workspace, model, effort }, ct)
                .ConfigureAwait(false);

        public async Task<LoopEvolveState> EvolveStateAsync(string workspace, CancellationToken ct = default)
            => await SendAsync<LoopEvolveState>(HttpMethod.Get,
                "/api/loop/evolve?workspace=" + Uri.EscapeDataString(workspace ?? ""), null, ct).ConfigureAwait(false);

        public async Task<bool> StopEvolveAsync(string workspace, CancellationToken ct = default)
            => (await PostAsync<StopResult>("/api/loop/evolve/stop", new { workspace }, ct).ConfigureAwait(false))?.Stopped == true;

        /// <summary>候选包状态：元数据 + 两侧评测进度（记忆账本窗口轮询）。</summary>
        public async Task<CandidateView> CandidateAsync(string workspace, CancellationToken ct = default)
            => await SendAsync<CandidateView>(HttpMethod.Get,
                "/api/loop/candidate?workspace=" + Uri.EscapeDataString(workspace ?? ""), null, ct).ConfigureAwait(false);

        /// <summary>让 I 后台生成候选（Loop 提议），立即返回占位的元数据。</summary>
        public async Task<CandidateMeta> PrepareCandidateAsync(
            string workspace, string model, string effort, IEnumerable<string> findings,
            CancellationToken ct = default)
            => await PostAsync<CandidateMeta>("/api/loop/candidate/prepare",
                new { workspace, model, effort, findings = findings?.ToList() ?? [] }, ct).ConfigureAwait(false);

        /// <summary>为可见候选会话建占位 meta（目标号 / parent / findings），不启动后台生成。</summary>
        public async Task<CandidateMeta> BeginCandidateAsync(
            string workspace, string model, string effort, IEnumerable<string> findings,
            CancellationToken ct = default)
            => await PostAsync<CandidateMeta>("/api/loop/candidate/begin",
                new { workspace, model, effort, findings = findings?.ToList() ?? [] }, ct).ConfigureAwait(false);

        /// <summary>采纳候选（撞号由 I 标 stale 并返回错误）。返回新激活版本号 v&lt;major&gt;.&lt;minor&gt;。</summary>
        public async Task<string> AdoptCandidateAsync(string workspace, string candidateId, CancellationToken ct = default)
            => (await PostAsync<VersionResult>("/api/loop/candidate/adopt",
                new { workspace, candidateId }, ct).ConfigureAwait(false))?.Version;

        public async Task<string> RollbackAsync(string workspace, string version = null, CancellationToken ct = default)
            => (await PostAsync<VersionResult>("/api/loop/rollback", new { workspace, version }, ct).ConfigureAwait(false))?.Version;

        /// <summary>显式删旧版本（§4.3）：返回删除后的活跃版本号；接口失败抛。</summary>
        public async Task<string> DeleteVersionAsync(string workspace, string version, CancellationToken ct = default)
            => (await PostAsync<VersionResult>("/api/loop/version/delete", new { workspace, version }, ct).ConfigureAwait(false))?.Version;

        public async Task<string> AddRuleAsync(string workspace, string name, string text, CancellationToken ct = default)
            => (await PostAsync<RuleResult>("/api/loop/rule", new { workspace, name, text }, ct).ConfigureAwait(false))?.Id;

        /// <summary>工具/权限策略与技能要用的账本投影；A 每轮运行前拉一次。</summary>
        public async Task<ActivationPayload> GetActivationAsync(string workspace, CancellationToken ct = default)
            => await SendAsync<ActivationPayload>(HttpMethod.Get,
                "/api/loop/activation?workspace=" + Uri.EscapeDataString(workspace ?? ""), null, ct).ConfigureAwait(false);

        public async Task SetSkillAsync(string workspace, string name, bool enabled, CancellationToken ct = default)
            => await PostAsync<OkResult>("/api/loop/skills", new { workspace, name, enabled }, ct).ConfigureAwait(false);

        /// <summary>自动采纳检查（§7.3）：同线候选达标时自动采纳并返回候选 id；没有则返回空串。</summary>
        public async Task<string> AutoAdoptAsync(string workspace, CancellationToken ct = default)
            => (await PostAsync<AutoAdoptResult>("/api/loop/candidate/autoadopt",
                new { workspace }, ct).ConfigureAwait(false))?.Adopted ?? "";

        private sealed class AutoAdoptResult
        {
            public string Adopted { get; set; }
        }

        /// <summary>把 A 投在 spool 里的运行记录并进账本。</summary>
        public async Task<int> DrainSpoolAsync(string workspace, CancellationToken ct = default)
            => (await PostAsync<DrainResult>("/api/loop/spool/drain", new { workspace }, ct).ConfigureAwait(false))?.Drained ?? 0;

        /// <summary>Worker 页「转给 Loop」：在 I 里把勾选的轮次落成新 Loop 会话的历史，返回新会话 id。</summary>
        public async Task<string> TransferToLoopAsync(
            string workspace, string model, string effort, string sourceId,
            IReadOnlyList<ChatEntry> turns, CancellationToken ct = default)
            => (await PostAsync<TransferResult>("/api/loop/transfer",
                new { workspace, model, effort, sourceId, turns }, ct).ConfigureAwait(false))?.Id;

        private sealed class TransferResult
        {
            public string Id { get; set; }
        }

        /// <summary>托管仓库的改动预览：每个仓库一份文件清单与 token，提交时原样带回。</summary>
        public async Task<GitStatusResult> GitStatusAsync(CancellationToken ct = default)
            => await SendAsync<GitStatusResult>(HttpMethod.Get, "/api/loop/git/status", null, ct).ConfigureAwait(false);

        /// <summary>哪些仓库有「本地已提交、远端没收到」的提交（补推送按钮的启用依据）。</summary>
        public async Task<GitUnpushedResult> GitUnpushedAsync(CancellationToken ct = default)
            => await SendAsync<GitUnpushedResult>(HttpMethod.Get, "/api/loop/git/unpushed", null, ct).ConfigureAwait(false);

        /// <summary>补推送：只推已提交的仓库，不提交新改动。</summary>
        public async Task<GitCommitResult> GitPushOnlyAsync(
            IEnumerable<string> repos, CancellationToken ct = default)
            => await PostAsync<GitCommitResult>("/api/loop/git/push", new
            {
                repos = repos?.ToList() ?? []
            }, ct).ConfigureAwait(false);

        public async Task<GitCommitResult> GitCommitAsync(
            IEnumerable<string> repos, string message, bool push,
            IReadOnlyDictionary<string, string> tokens, bool force = false, CancellationToken ct = default)
            => await PostAsync<GitCommitResult>("/api/loop/git/commit", new
            {
                repos = repos?.ToList() ?? [],
                message,
                push,
                tokens,
                force
            }, ct).ConfigureAwait(false);

        /// <summary>
        /// 一个仓库一个请求，逐个提交（可选推送），每个回来就回调一次：组件多时界面能逐条显示结果，
        /// 不必等全部推完才看到第一行。单个仓库失败不挡后面的仓库。
        /// 这里不 ConfigureAwait(false)：从界面线程调用时回调也在界面线程，调用方可直接刷控件。
        /// </summary>
        public async Task<GitCommitResult> GitCommitEachAsync(
            IEnumerable<string> repos, string message, bool push,
            IReadOnlyDictionary<string, string> tokens,
            Action<string> onStart = null, Action<GitRepoResult> onDone = null,
            bool force = false, CancellationToken ct = default)
        {
            var all = new GitCommitResult();
            foreach (string id in repos ?? [])
            {
                onStart?.Invoke(id);
                GitRepoResult one;
                try
                {
                    var oneTokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (tokens != null && tokens.TryGetValue(id, out var token)) oneTokens[id] = token;
                    var result = await GitCommitAsync([id], message, push, oneTokens, force, ct);
                    one = result?.Repos?.FirstOrDefault()
                        ?? new GitRepoResult { Id = id, Ok = false, Error = "没有返回结果" };
                }
                catch (Exception ex)
                {
                    one = new GitRepoResult { Id = id, Ok = false, Error = ex.Message };
                }
                all.Repos.Add(one);
                onDone?.Invoke(one);
            }
            return all;
        }

        /// <summary>迭代由 I 主控：先要计划（会写版本号），确认后再启动。计划里串了 git 探测，用长超时客户端。</summary>
        public async Task<IterationPlanResult> IterationPlanAsync(string workspace, CancellationToken ct = default)
            => await SendAsync<IterationPlanResult>(HttpMethod.Get,
                "/api/loop/iteration/plan?workspace=" + Uri.EscapeDataString(workspace ?? ""), null, ct, useLong: true).ConfigureAwait(false);

        public async Task<IterationState> StartIterationAsync(
            string workspace, bool shell = true, string publishMode = null, CancellationToken ct = default,
            bool shellOnly = false)
            => await PostAsync<IterationState>("/api/loop/iteration",
                new { workspace, shell, publishMode, shellOnly }, ct).ConfigureAwait(false);

        public async Task<IterationState> IterationStateAsync(string workspace, CancellationToken ct = default)
            => await SendAsync<IterationState>(HttpMethod.Get,
                "/api/loop/iteration?workspace=" + Uri.EscapeDataString(workspace ?? ""), null, ct).ConfigureAwait(false);

        public async Task<bool> StopIterationAsync(CancellationToken ct = default)
            => (await PostAsync<StopResult>("/api/loop/iteration/stop", new { }, ct).ConfigureAwait(false))?.Stopped == true;

        /// <summary>
        /// 等到迭代结束，把新出现的步骤逐条回调。换 I 时请求会连不上，重连后接着轮询；
        /// 壳只负责显示与最后的自重启。
        /// </summary>
        public async Task<IterationState> WaitIterationAsync(
            string workspace, Action<string> onStep, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(15));
            var state = new IterationState { Workspace = workspace };
            int shown = 0;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    state = await IterationStateAsync(workspace, ct).ConfigureAwait(false) ?? state;
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);   // I 正在被换掉
                    continue;
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    continue;
                }

                foreach (string step in state.Steps.Skip(shown)) onStep?.Invoke(step);
                shown = state.Steps.Count;
                if (state.State is "done" or "error") return state;
                await Task.Delay(700, ct).ConfigureAwait(false);
            }

            return state.State is "done" or "error"
                ? state
                : new IterationState { Workspace = workspace, State = "error", Error = "等迭代结果超时" };
        }

        /// <summary>给界面里那些同步调用的地方用（设置页、loop 面板）。</summary>
        public ActivationPayload GetActivation(string workspace)
            => GetActivationAsync(workspace).GetAwaiter().GetResult();

        /// <summary>工作区 Harness 配置页：列某一类对象（skill / rule / limit / guard）。</summary>
        public async Task<List<HarnessItem>> ListObjectsAsync(string workspace, string kind, CancellationToken ct = default)
            => (await SendAsync<ObjectListResult>(HttpMethod.Get,
                "/api/loop/objects?workspace=" + Uri.EscapeDataString(workspace ?? "") +
                "&kind=" + Uri.EscapeDataString(kind ?? ""), null, ct).ConfigureAwait(false))?.Items ?? [];

        /// <summary>改一件对象（enable / disable / params / default），或整类恢复默认（reset）。返回新激活版本号 v&lt;major&gt;.&lt;minor&gt;。</summary>
        public async Task<string> SetObjectAsync(string workspace, string kind, string id, string action,
            string parameters = null, CancellationToken ct = default)
            => (await PostAsync<VersionResult>("/api/loop/objects",
                new { workspace, kind, id, action, @params = parameters }, ct).ConfigureAwait(false))?.Version ?? "";

        private sealed class ObjectListResult
        {
            public List<HarnessItem> Items { get; set; } = [];
        }

        private sealed class VersionResult
        {
            public string Version { get; set; }
        }

        public void SetSkill(string workspace, string name, bool enabled)
            => SetSkillAsync(workspace, name, enabled).GetAwaiter().GetResult();

        public List<HarnessItem> ListObjects(string workspace, string kind)
            => ListObjectsAsync(workspace, kind).GetAwaiter().GetResult();

        public string SetObject(string workspace, string kind, string id, string action, string parameters = null)
            => SetObjectAsync(workspace, kind, id, action, parameters).GetAwaiter().GetResult();

        private Task<T> PostAsync<T>(string path, object body, CancellationToken ct) where T : class
            => SendAsync<T>(HttpMethod.Post, path, body, ct);

        private async Task<T> SendAsync<T>(HttpMethod method, string path, object body, CancellationToken ct,
            bool useLong = false)
            where T : class
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(method, path);
                    if (body != null) request.Content = JsonContent.Create(body, options: BusProtocol.Json);
                    using var response = await (useLong ? _long : _http).SendAsync(request, ct).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        string detail = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        string message = ErrorMessage(detail);
                        throw new InvalidOperationException(
                            message.Length > 0 && message != "not found"
                                ? message
                                : $"Loop 请求失败（{(int)response.StatusCode}）");
                    }
                    return await response.Content.ReadFromJsonAsync<T>(BusProtocol.Json, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException) when (attempt == 0 && Rediscover())
                {
                    // I 重启后可能换了端口：换到新地址再试一次
                }
                catch (TaskCanceledException) when (attempt == 0 && !ct.IsCancellationRequested && Rediscover())
                {
                    // 连接超时（I 正在被换掉/端口变了）：换到新地址再试一次（F-b746bbf2）
                }
            }
        }

        /// <summary>错误体是 {"ok":false,"error":"…"} 时取反转义后的 error 文本，别把 JSON 原文甩到界面日志里。</summary>
        private static string ErrorMessage(string detail)
        {
            string text = (detail ?? "").Trim();
            if (text.Length == 0 || text[0] != '{') return text;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("error", out var error)
                    && error.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    string message = error.GetString();
                    if (!string.IsNullOrWhiteSpace(message)) return message;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // 不是 JSON：原样返回
            }
            return text;
        }

        /// <summary>I 重启后可能换了端口：重读 runtime/i.json，端点变了就重建 HttpClient，返回是否真的换了。</summary>
        private bool Rediscover()
        {
            string next = Discover();
            lock (_clientLock)
            {
                if (string.Equals(next, Endpoint, StringComparison.OrdinalIgnoreCase)) return false;
                Endpoint = next;
                var old = _http;
                var oldLong = _long;
                _http = NewClient(next);
                _long = NewClient(next, TimeSpan.FromMinutes(5));
                old.Dispose();
                oldLong.Dispose();
                return true;
            }
        }

        private HttpClient NewClient(string endpoint, TimeSpan? timeout = null)
        {
            // loopback：系统代理就是 VPN 自己，走代理会把本地请求发到隧道外
            var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new Uri("http://" + endpoint),
                Timeout = timeout ?? _timeout
            };
            if (!string.IsNullOrEmpty(_key))
                http.DefaultRequestHeaders.TryAddWithoutValidation(BusProtocol.KeyHeader, _key);
            return http;
        }

        public void Dispose()
        {
            _http.Dispose();
            _long.Dispose();
        }

        // ===== Loop 会话 API（/api/loop/sessions/*，与 WorkerApiClient 同形，壳剥离后的视图通道）=====

        private static string SessionPath(string id) => "/api/loop/sessions/" + Uri.EscapeDataString(id ?? "");

        /// <summary>I 的会话 API 是否可达（壳决定走远端还是回落本地运行时）。短超时专用客户端：I 挂起时不拖住发送。</summary>
        public async Task<bool> SessionPingAsync(CancellationToken ct = default)
        {
            try
            {
                using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
                {
                    BaseAddress = new Uri("http://" + Endpoint),
                    Timeout = TimeSpan.FromSeconds(2)
                };
                if (!string.IsNullOrEmpty(_key))
                    http.DefaultRequestHeaders.TryAddWithoutValidation(BusProtocol.KeyHeader, _key);
                using var response = await http.GetAsync("/api/loop/sessions?summary=1", ct);
                return response.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        public async Task<List<LoopSessionSnapshot>> SessionListAsync(bool summary = false,
            CancellationToken ct = default)
            => await _http.GetFromJsonAsync<List<LoopSessionSnapshot>>(
                   summary ? "/api/loop/sessions?summary=1" : "/api/loop/sessions", BusProtocol.Json, ct)
               ?? [];

        public async Task<LoopSessionSnapshot> SessionGetAsync(string id, CancellationToken ct = default)
        {
            using var response = await _http.GetAsync(SessionPath(id), ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<LoopSessionSnapshot>(BusProtocol.Json, ct);
        }

        /// <summary>带版本号轮询：I 侧版本没变回 304（Changed=false）；404 按「会话没了」返回 Changed=true + null。</summary>
        public async Task<(bool Changed, LoopSessionSnapshot Snapshot)> SessionGetIfChangedAsync(
            string id, long since, CancellationToken ct = default)
        {
            using var response = await _http.GetAsync(SessionPath(id) + "?since=" + since, ct);
            if (response.StatusCode == HttpStatusCode.NotModified) return (false, null);
            if (response.StatusCode == HttpStatusCode.NotFound) return (true, null);
            response.EnsureSuccessStatusCode();
            return (true, await response.Content.ReadFromJsonAsync<LoopSessionSnapshot>(BusProtocol.Json, ct));
        }

        public async Task<LoopSessionSnapshot> SessionCreateAsync(string id, string workspace, string model,
            string effort, CancellationToken ct = default)
            => await SessionPostAsync("/api/loop/sessions", new { id, workspace, model, effort }, ct);

        public async Task<LoopSessionSnapshot> SessionSendAsync(string id, string tag, string text,
            CancellationToken ct = default, bool immediate = false, string imageModel = null,
            IReadOnlyList<string> paths = null, string context = null, string noticeKind = null)
            => await SessionPostAsync(SessionPath(id) + "/messages",
                new { tag, text, context, immediate, imageModel, paths = paths ?? [], noticeKind }, ct);

        /// <summary>以「协作提示」身份给会话插一条消息（空闲直接开跑，运行中插队首先发）。</summary>
        public async Task<LoopSessionSnapshot> SessionNoticeAsync(string id, string text, string tag = "puppet",
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/notice", new { text, tag }, ct);

        /// <summary>滞后宿主提示：只落进 I 的会话历史，不触发模型轮（用户首条消息时一并提交）。</summary>
        public async Task<LoopSessionSnapshot> SessionDeferNoticeAsync(string id, string text, string tag = "host",
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/defer", new { text, tag }, ct);

        /// <summary>操作排队项：action=send（立即发这一条）/ now（插到队首）/ toggle（切模式）/ edit（改正文）/ hold/release（编辑冻结）/ 其它（移除）。</summary>
        public async Task<LoopSessionSnapshot> SessionPendingAsync(string id, int index, string action = "remove",
            string text = null, string expected = null, CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/pending", new { index, action, text, expected }, ct);

        public async Task<LoopSessionSnapshot> SessionStopAsync(string id, CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/stop", new { }, ct);

        /// <summary>强制结束一条后台命令（侧栏「后台」页右键菜单）：杀进程树 + 宿主消息告知会话。</summary>
        public async Task<LoopSessionSnapshot> SessionKillBackgroundAsync(string id, long startedAtMs,
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/background-kill", new { startedAtMs }, ct);

        public async Task<LoopSessionSnapshot> SessionInterruptAsync(string id, bool on = true,
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/interrupt", new { on }, ct);

        public async Task<LoopSessionSnapshot> SessionTruncateAsync(string id, int keep,
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/truncate", new { keep }, ct);

        /// <summary>手动压缩上下文（/compact）：压缩在 I 侧做，返回压缩前后的 token 与摘要。</summary>
        public async Task<WorkerCompactResult> SessionCompactAsync(string id, CancellationToken ct = default)
        {
            using var response = await _long.PostAsJsonAsync(SessionPath(id) + "/compact", new { },
                BusProtocol.Json, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<WorkerCompactResult>(BusProtocol.Json, ct)
                .ConfigureAwait(false);
        }

        public async Task<LoopSessionSnapshot> SessionResumeAsync(string id, CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/resume", new { }, ct);

        public async Task<LoopSessionSnapshot> SessionSetModelAsync(string id, string model, string effort,
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/model", new { model, effort }, ct);

        /// <summary>跳过本地限流 N 分钟（限流中标签的下拉）。</summary>
        public async Task<LoopSessionSnapshot> SessionSkipThrottleAsync(string id, int minutes,
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/throttle", new { minutes }, ct);

        /// <summary>0 = 拒绝，1 = 允许一次，2 = 同类后续都允许。</summary>
        public async Task<LoopSessionSnapshot> SessionApproveAsync(string id, string promptId, int decision,
            CancellationToken ct = default)
            => await SessionPostAsync(SessionPath(id) + "/approval", new { id = promptId, decision }, ct);

        /// <summary>/report 落账：只入 findings，不碰会话。</summary>
        public async Task<(bool Ok, string Message)> SessionReportAsync(string id, string text,
            CancellationToken ct = default)
        {
            using var response = await _http.PostAsJsonAsync(SessionPath(id) + "/report", new { text },
                BusProtocol.Json, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<ReportResult>(BusProtocol.Json, ct);
            return (result?.Ok ?? false, result?.Message ?? "");
        }

        public async Task SessionDeleteAsync(string id, CancellationToken ct = default)
        {
            using var response = await _http.DeleteAsync(SessionPath(id), ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return;
            response.EnsureSuccessStatusCode();
        }

        private async Task<LoopSessionSnapshot> SessionPostAsync(string path, object body, CancellationToken ct)
        {
            using var response = await _http.PostAsJsonAsync(path, body, BusProtocol.Json, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // 会话在 I 上不存在（空会话 / 已被删除）：调用点多半不判空，静默失败会让用户以为点了没反应
                OpenLoop.Service.Logging.AppLog.Warn("Loop API 会话不存在：" + path);
                return null;
            }
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<LoopSessionSnapshot>(BusProtocol.Json, ct);
        }

        private sealed class ReportResult
        {
            public bool Ok { get; set; }
            public string Message { get; set; }
        }

        private sealed class StopResult
        {
            public bool Stopped { get; set; }
        }

        private sealed class RuleResult
        {
            public string Id { get; set; }
        }

        private sealed class OkResult
        {
        }

        private sealed class DrainResult
        {
            public int Drained { get; set; }
        }
    }
}
