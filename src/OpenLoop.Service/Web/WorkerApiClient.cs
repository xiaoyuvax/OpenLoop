using System.Net;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Worker;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 访问 A 的 /api/sessions。WinForms 与浏览器走同一组端点，界面不再自己跑 Agent。
    /// 与 A 共用 bus.key；地址优先取 runtime/a.json，其次默认 19180。
    /// </summary>
    public sealed class WorkerApiClient : IDisposable
    {
        private readonly string _key;
        private HttpClient _http;
        private HttpClient _long;
        private readonly object _clientLock = new();

        /// <summary>手动压缩要等一次模型摘要（服务端兜底 120 秒 + 传输余量），不能沿用轮询用的 30 秒超时。</summary>
        private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(5);

        public WorkerApiClient(string endpoint = null, string key = null)
        {
            _key = key ?? KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            Endpoint = string.IsNullOrWhiteSpace(endpoint) ? Discover() : endpoint;
            // loopback：系统代理就是 VPN 自己，走代理会把本地请求发到隧道外
            _http = Create(TimeSpan.FromSeconds(30));
            _long = Create(LongTimeout);
        }

        private HttpClient Create(TimeSpan timeout)
        {
            var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new Uri("http://" + Endpoint),
                Timeout = timeout
            };
            if (!string.IsNullOrEmpty(_key))
                http.DefaultRequestHeaders.TryAddWithoutValidation(BusProtocol.KeyHeader, _key);
            return http;
        }

        public string Endpoint { get; private set; }

        public static string Discover()
        {
            var info = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(BusRoles.A));
            return info is { IsAlive: true } && !string.IsNullOrWhiteSpace(info.Bus)
                ? info.Bus
                : "127.0.0.1:19180";
        }

        /// <summary>
        /// 连接层失败（<see cref="HttpRequestException"/> / 超时）时重读 runtime/a.json，端点变了就重建
        /// HttpClient 再试一次（F-b746bbf2）：壳重启后 A 可能换端口，只在构造时 Discover 一次会把结果
        /// 钉死到进程退出（连孤儿 19180 一整天的那个 bug）。
        /// </summary>
        private bool Rediscover()
        {
            string next = Discover();
            if (string.Equals(next, Endpoint, StringComparison.OrdinalIgnoreCase)) return false;

            lock (_clientLock)
            {
                if (string.Equals(next, Endpoint, StringComparison.OrdinalIgnoreCase)) return false;
                Endpoint = next;
                var old = _http;
                var oldLong = _long;
                _http = Create(TimeSpan.FromSeconds(30));
                _long = Create(LongTimeout);
                old.Dispose();
                oldLong.Dispose();
                return true;
            }
        }

        /// <summary>发一次请求，连接层失败且端点已变就换新客户端再试一次；端点没变就不吞异常。</summary>
        private async Task<T> OnceAsync<T>(Func<HttpClient, Task<T>> send, CancellationToken ct)
        {
            try
            {
                return await send(_http).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (Rediscover())
            {
                return await send(_http).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested && Rediscover())
            {
                return await send(_http).ConfigureAwait(false);
            }
        }

        public async Task<bool> PingAsync(CancellationToken ct = default)
        {
            try
            {
                using var response = await _http.GetAsync("/api/capabilities", ct);
                return response.IsSuccessStatusCode;
            }
            catch (HttpRequestException) when (Rediscover())
            {
                try
                {
                    using var response = await _http.GetAsync("/api/capabilities", ct);
                    return response.IsSuccessStatusCode;
                }
                catch
                {
                    return false;
                }
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested && Rediscover())
            {
                try
                {
                    using var response = await _http.GetAsync("/api/capabilities", ct);
                    return response.IsSuccessStatusCode;
                }
                catch
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        public async Task<List<WorkerSessionSnapshot>> ListAsync(bool summary = false, CancellationToken ct = default)
            => await OnceAsync(async client =>
                   await client.GetFromJsonAsync<List<WorkerSessionSnapshot>>(
                       summary ? "/api/sessions?summary=1" : "/api/sessions", BusProtocol.Json, ct)
                   ?? [], ct);

        /// <summary>没有这个会话时返回 null（A 用 404 表示）。传输层瞬断重试一次：
        /// 界面每 250ms 轮询一次，不该因为一条 reset 就把还在跑的轮次判成失败。</summary>
        public async Task<WorkerSessionSnapshot> GetAsync(string id, CancellationToken ct = default)
            => await OnceAsync(async client =>
            {
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        using var response = await client.GetAsync(Path(id), ct);
                        if (response.StatusCode == HttpStatusCode.NotFound) return null;
                        response.EnsureSuccessStatusCode();
                        return await response.Content.ReadFromJsonAsync<WorkerSessionSnapshot>(BusProtocol.Json, ct);
                    }
                    catch (HttpRequestException) when (attempt == 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                    }
                }
            }, ct);

        /// <summary>
        /// 带版本号的轮询：A 侧版本没变时回 304，这里返回 Changed=false，界面沿用上一帧，
        /// 省掉整份轮次正文的序列化与传输（F-df36eed4）。404 按「会话没了」返回 Changed=true + null。
        /// </summary>
        public async Task<(bool Changed, WorkerSessionSnapshot Snapshot)> GetIfChangedAsync(
            string id, long since, CancellationToken ct = default)
            => await OnceAsync(async client =>
            {
                using var response = await client.GetAsync(Path(id) + "?since=" + since, ct);
                if (response.StatusCode == HttpStatusCode.NotModified) return (false, null);
                if (response.StatusCode == HttpStatusCode.NotFound) return (true, null);
                response.EnsureSuccessStatusCode();
                return (true, await response.Content.ReadFromJsonAsync<WorkerSessionSnapshot>(BusProtocol.Json, ct));
            }, ct);

        public async Task<WorkerSessionSnapshot> CreateAsync(string id, string workspace, string model, string effort,
            CancellationToken ct = default, string mode = null)
            => await PostAsync("/api/sessions",
                new { id, workspace, model, effort, mode }, ct);

        /// <summary>
        /// ReadSession 的按轮窗口（F-419423b0）：A 侧渲染好这几轮的文本直接返回，
        /// 不再拉整份快照（全部轮次正文 + Timeline）再在内存里裁剪。没有这个会话返回 null。
        /// </summary>
        public async Task<string> ReadTurnsAsync(string id, int offset, int step, int count, int steps,
            string query, CancellationToken ct = default)
        {
            var parts = new List<string>
            {
                "offset=" + offset, "step=" + step, "count=" + count, "steps=" + steps
            };
            if (!string.IsNullOrWhiteSpace(query))
                parts.Add("query=" + Uri.EscapeDataString(query));
            string path = Path(id) + "/turns?" + string.Join("&", parts);

            return await OnceAsync(async client =>
            {
                using var response = await client.GetAsync(path, ct);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadFromJsonAsync<TurnsText>(BusProtocol.Json, ct);
                return body?.Text;
            }, ct);
        }

        private sealed class TurnsText
        {
            public bool Ok { get; set; }
            public string Id { get; set; }
            public string Text { get; set; }
        }

        public async Task<WorkerSessionSnapshot> SendAsync(string id, string tag, string text,
            CancellationToken ct = default, bool immediate = false, string imageModel = null,
            IReadOnlyList<Media.AttachmentPayload> attachments = null, IReadOnlyList<string> paths = null,
            string context = null, string noticeKind = null)
            => await PostAsync(Path(id) + "/messages",
                new { tag, text, context, immediate, imageModel, attachments = attachments ?? [], paths = paths ?? [], noticeKind }, ct);

        /// <summary>
        /// 以「协作提示」身份给会话插一条消息（agent 自动塞的仿用户消息）：空闲直接开跑，运行中插到队首、
        /// 当前轮在下一个 step 前收尾后先发它；界面折叠成一行、淡黄底，不冒充用户输入。
        /// </summary>
        public async Task<WorkerSessionSnapshot> NoticeAsync(string id, string text, string tag = "puppet",
            CancellationToken ct = default)
            => await PostAsync(Path(id) + "/notice", new { text, tag }, ct);

        /// <summary>操作 A 的排队项：action=send（立即发这一条）/ now（插到队首）/ toggle（切模式）/ edit（改正文）/ hold/release（编辑冻结）/ 其它（移除）。</summary>
        public async Task<WorkerSessionSnapshot> PendingAsync(string id, int index, string action = "remove",
            string text = null, string expected = null, CancellationToken ct = default)
            => await PostAsync(Path(id) + "/pending", new { index, action, text, expected }, ct);

        public async Task<WorkerSessionSnapshot> StopAsync(string id, CancellationToken ct = default)
            => await PostAsync(Path(id) + "/stop", new { }, ct);

        /// <summary>强制结束一条后台命令（侧栏「后台」页右键菜单）：杀进程树 + 宿主消息告知会话。</summary>
        public async Task<WorkerSessionSnapshot> KillBackgroundAsync(string id, long startedAtMs,
            CancellationToken ct = default)
            => await PostAsync(Path(id) + "/background-kill", new { startedAtMs }, ct);

        /// <summary>软停止：当前轮在下一个 step 前收尾，忙着的工具不打断；on=false 收回。</summary>
        public async Task<WorkerSessionSnapshot> InterruptAsync(string id, bool on = true, CancellationToken ct = default)
            => await PostAsync(Path(id) + "/interrupt", new { on }, ct);

        /// <summary>撤回对话：让 A 也删掉第 keep 轮之后的历史，否则下一次发送会把撤回的轮次带回来。</summary>
        public async Task<WorkerSessionSnapshot> TruncateAsync(string id, int keep, CancellationToken ct = default)
            => await PostAsync(Path(id) + "/truncate", new { keep }, ct);

        /// <summary>手动压缩上下文（/compact）：A 把较早的消息换成摘要，返回压缩后的历史供界面同步。</summary>
        public async Task<WorkerCompactResult> CompactAsync(string id, CancellationToken ct = default)
            => await OnceAsync(async client =>
            {
                using var response = await client.PostAsJsonAsync(Path(id) + "/compact", new { }, BusProtocol.Json, ct);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<WorkerCompactResult>(BusProtocol.Json, ct);
            }, ct);

        /// <summary>让 A 丢掉这个会话（正在跑的先停）；A 不认识它也算成功。</summary>
        public async Task DeleteAsync(string id, CancellationToken ct = default)
            => await OnceAsync(async client =>
            {
                using var response = await client.DeleteAsync(Path(id), ct);
                if (response.StatusCode == HttpStatusCode.NotFound) return true;
                response.EnsureSuccessStatusCode();
                return true;
            }, ct);

        /// <summary>真实任务评测（§6.4/§6.5）：从 A 轮快照建 case 并起 B 面沙箱会话。</summary>
        public async Task<(bool Ok, string CaseId, string BSessionId, string Error)> StartEvalAsync(
            string sourceSession, int turn, string candidateId, string model, string effort, CancellationToken ct = default)
        {
            using var response = await _http.PostAsJsonAsync("/api/eval/start",
                new { sourceSession, turn, candidateId, model, effort }, BusProtocol.Json, ct);
            EvalStartResult body = null;
            try { body = await response.Content.ReadFromJsonAsync<EvalStartResult>(BusProtocol.Json, ct); }
            catch (Exception ex) { return (false, null, null, ex.Message); }
            return body is { Ok: true }
                ? (true, body.CaseId, body.BSessionId, null)
                : (false, null, null, body?.Error ?? $"请求失败（{(int)response.StatusCode}）");
        }

        private sealed class EvalStartResult
        {
            public bool Ok { get; set; }
            public string CaseId { get; set; }
            public string BSessionId { get; set; }
            public string Error { get; set; }
        }

        public async Task<WorkerSessionSnapshot> ResumeAsync(string id, CancellationToken ct = default)
            => await PostAsync(Path(id) + "/resume", new { }, ct);

        public async Task<WorkerSessionSnapshot> SetModelAsync(string id, string model, string effort,
            CancellationToken ct = default)
            => await PostAsync(Path(id) + "/model", new { model, effort }, ct);

        /// <summary>0 = 拒绝，1 = 允许一次，2 = 同类后续都允许。</summary>
        public async Task<WorkerSessionSnapshot> ApproveAsync(string id, string promptId, int decision,
            CancellationToken ct = default)
            => await PostAsync(Path(id) + "/approval", new { id = promptId, decision }, ct);

        /// <summary>跳过本地限流 N 分钟（限流中标签的下拉）。</summary>
        public async Task<WorkerSessionSnapshot> SkipThrottleAsync(string id, int minutes,
            CancellationToken ct = default)
            => await PostAsync(Path(id) + "/throttle", new { minutes }, ct);

        private static string Path(string id) => "/api/sessions/" + Uri.EscapeDataString(id ?? "");

        private async Task<WorkerSessionSnapshot> PostAsync(string path, object body, CancellationToken ct)
            => await OnceAsync(async client =>
            {
                using var response = await client.PostAsJsonAsync(path, body, BusProtocol.Json, ct);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<WorkerSessionSnapshot>(BusProtocol.Json, ct);
            }, ct);

        public void Dispose()
        {
            _http.Dispose();
            _long.Dispose();
        }
    }
}
