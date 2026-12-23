using System.Net.Http;
using System.Text;
using System.Text.Json;
using Puppet.Core;
using Puppet.Core.AppAgent;
using Puppet.Core.Web;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// Web 壳的 Puppet 挂钩（A/I 同一份）。
    /// /agent/*、/mcp 由 BusHost 里那只 PuppetWebServer 在同一个端口上提供，这里只补三件事：
    /// 全局 key、页面代理实例 WebUi、页面轮询用的 /api/puppet/*。
    /// 截图不是抓桌面：页面自己把 DOM 渲染成 PNG 回传，且需人工勾选开关（Puppet 不能自行开启）。
    /// </summary>
    public sealed class WebPuppet : IPuppet, IDisposable
    {
        public const string InstanceName = "WebUi";
        public const string KeyVariable = "OPENLOOP_PUPPET_KEY";
        private const int PageTimeoutMs = 15000;
        private const int PageAliveMs = 3000;

        private readonly string _busKey;
        private readonly object _gate = new();
        private long _seen;
        private long _active;
        private long _seq;
        private int _x, _y, _w, _h;
        private byte[] _png;
        private TaskCompletionSource _ready;
        private Func<object, IPuppetCapture> _previousResolver;
        private Func<object, IPuppetCapture> _resolver;
        private WebPageState _state = new();
        private Timer _keySync;
        private static readonly TimeSpan KeySyncInterval = TimeSpan.FromSeconds(5);

        public WebPuppet(string busKey) => _busKey = busKey;

        /// <summary>页面最近一次上报的视图状态（浏览器 POST /api/puppet/state）。</summary>
        public WebPageState Page => Volatile.Read(ref _state);

        public void Start()
        {
            PuppetKeyVault.SetKey(ResolveKey());
            // 共享文件是权威：壳换钥、或本进程被上一个壳用别的 key 拉起时，入站鉴权跟着换，
            // 否则出站（PuppetBridge.Key 每次现读）能通、入站一律 404，板上就看不到本进程的会话。
            _keySync = new Timer(_ => SyncKey(), null, KeySyncInterval, KeySyncInterval);
            var previous = PuppetUiActions.CaptureResolver;
            _previousResolver = previous;
            _resolver = instance => ReferenceEquals(instance, this)
                ? new PageCapture(this)
                : previous?.Invoke(instance);
            PuppetUiActions.CaptureResolver = _resolver;
            PuppetRegistry.Register(this);
            AppLog.Info($"Web Puppet 已挂载：实例 {InstanceName}（与 Web/API 同端口，页面勾选后可截屏）");
        }

        public void Dispose()
        {
            _keySync?.Dispose();
            _keySync = null;
            if (ReferenceEquals(PuppetUiActions.CaptureResolver, _resolver))
                PuppetUiActions.CaptureResolver = _previousResolver;
            _resolver = null;
            _previousResolver = null;
            PuppetRegistry.Unregister(InstanceName);
        }

        /// <summary>
        /// 入站鉴权 key 跟随共享文件：出站（PuppetBridge.Key）本来就每次现读它，
        /// 壳也每 2 秒把运行中的 key 写进去；两端不一致时入站会一律 404，板上就什么都读不到。
        /// </summary>
        private void SyncKey()
        {
            try
            {
                string path = AppPaths.PuppetKeyPath;
                if (!File.Exists(path)) return;
                string key = File.ReadAllText(path).Trim();
                if (key.Length == 0 || string.Equals(key, PuppetKeyVault.GlobalKey, StringComparison.Ordinal)) return;
                PuppetKeyVault.SetKey(key);
                AppLog.Info("Puppet 鉴权 key 已跟随共享文件更新");
            }
            catch (Exception ex)
            {
                AppLog.Warn("同步 Puppet key 失败：" + ex.Message);
            }
        }

        string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        Common.Logging.ILog IPuppet.AgentLog => AppLog.Log;
        string IPuppet.AgentInstanceName => InstanceName;

        /// <summary>浏览器端轮询端点。鉴权跟 /api/* 一致（Cookie 或 X-OpenLoop-Key）。</summary>
        public bool HandleApi(WebRequest req)
        {
            string path = req?.Path ?? "";
            if (!path.StartsWith("/api/puppet", StringComparison.OrdinalIgnoreCase)) return false;
            if (!BusAuth.IsAuthorized(req, _busKey, allowCookie: true)) return NotFound(req);

            string method = (req.Method ?? "GET").ToUpperInvariant();

            // 壳的 Puppet Action 清单（与 WinForms 侧栏「Puppet」页同源：壳的 /appagent/manifest）
            if (method == "GET" && path.Equals("/api/puppet/actions", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string manifest = ShellManifest();
                    req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
                    req.Response.Headers.Set("Cache-Control", "no-store");
                    req.Response.Buffer = Encoding.UTF8.GetBytes(manifest);
                    return true;
                }
                catch (Exception ex)
                {
                    return Json(req, new { ok = false, error = ex.Message }, 503);
                }
            }

            if (method == "POST" && path.Equals("/api/puppet/state", StringComparison.OrdinalIgnoreCase))
            {
                var state = ReadBody<WebPageState>(req);
                if (state == null) return Json(req, new { ok = false }, 400);
                state.UpdatedAt = DateTimeOffset.Now.ToString("O");
                Volatile.Write(ref _state, state);
                return Json(req, new { ok = true });
            }

            if (method == "GET" && path.Equals("/api/puppet/pending", StringComparison.OrdinalIgnoreCase))
            {
                lock (_gate)
                {
                    Interlocked.Exchange(ref _seen, Environment.TickCount64);
                    if (_ready == null) req.Response.StatusCode = 204;
                    else return Json(req, new { id = _active, x = _x, y = _y, width = _w, height = _h });
                }
                return true;
            }

            if (method == "POST" && path.Equals("/api/puppet/shot", StringComparison.OrdinalIgnoreCase))
            {
                var body = ReadBody<ShotRequest>(req);
                if (body == null) return Json(req, new { ok = false, error = "invalid body" }, 400);
                try
                {
                    Submit(body.Id, body.Png);
                    return Json(req, new { ok = true });
                }
                catch (ArgumentException ex)
                {
                    return Json(req, new { ok = false, error = ex.Message }, 400);
                }
            }

            // [Puppet] 聊天室列表：按工作区聚合，一个工作区 = 一个聊天室 = 一个 Tab
            if (method == "GET" && path.Equals("/api/puppet/rooms", StringComparison.OrdinalIgnoreCase))
                return Json(req, PuppetBoard.Rooms());

            // [Puppet] 会话列表：与 WinForms 的 PuppetBoard.Sessions() 同一数据源（每会话一条）
            if (method == "GET" && path.Equals("/api/puppet/sessions", StringComparison.OrdinalIgnoreCase))
                return Json(req, PuppetBoard.Sessions());

            if (method == "GET" && path.Equals("/api/puppet/chat", StringComparison.OrdinalIgnoreCase))
            {
                string host = Query(req, "host");
                string agent = Query(req, "agent");
                string workspace = Query(req, "workspace");
                if (!string.IsNullOrWhiteSpace(workspace))
                {
                    var room = PuppetBoard.Rooms().FirstOrDefault(r => string.Equals(r.Workspace, PuppetBoard.RoomKey(workspace), StringComparison.OrdinalIgnoreCase));
                    return Json(req, new
                    {
                        workspace,
                        title = room?.Title ?? workspace,
                        hosts = PuppetBoard.HostsText(),
                        messages = PuppetBoard.ChatRoom(workspace)
                    });
                }
                return Json(req, new
                {
                    host,
                    agent,
                    hosts = PuppetBoard.HostsText(),
                    messages = PuppetBoard.Chat(host, agent)
                });
            }

            if (method == "POST" && path.Equals("/api/puppet/say", StringComparison.OrdinalIgnoreCase))
            {
                var body = ReadBody<SayRequest>(req);
                if (body == null || string.IsNullOrWhiteSpace(body.Text))
                    return Json(req, new { ok = false, error = "text required" }, 400);
                return Json(req, new { ok = PuppetBoard.Say(body.Host, body.Text, body.To, body.Workspace) });
            }

            return NotFound(req);
        }

        internal PuppetArtifact CaptureScreen(int x, int y, int width, int height)
        {
            TaskCompletionSource ready;
            lock (_gate)
            {
                if (Environment.TickCount64 - Interlocked.Read(ref _seen) > PageAliveMs)
                    throw new InvalidOperationException("页面没有在轮询截图请求：请打开 Web 页面并勾选「允许 Puppet 截图」。");
                if (_ready != null)
                    throw new InvalidOperationException("已有一次截图在等页面回传。");

                _active = ++_seq;
                _x = x;
                _y = y;
                _w = width;
                _h = height;
                _png = null;
                _ready = ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            bool delivered = ready.Task.Wait(PageTimeoutMs);
            byte[] png;
            lock (_gate)
            {
                png = _png;
                _png = null;
                _ready = null;
                _active = 0;
            }

            if (!delivered || png == null)
                throw new InvalidOperationException("页面没有在 15 秒内回传截图。");
            return new PuppetArtifact("webpage.png", "image/png", png);
        }

        // 环回必须绕开系统代理（VPN 开着时系统代理就是 mihomo 自己）
        private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

        /// <summary>
        /// 壳的 B 面 Action 清单：桌面壳是独立进程，按 Puppet 写的发现文件
        /// （<c>%LOCALAPPDATA%\Puppet.AppAgents\OpenLoop.&lt;pid&gt;.json</c>）取端点与凭证，
        /// 再 GET 壳的 <c>/appagent/manifest</c>（A 面 key 在 B 面无效）。
        /// </summary>
        private static string ShellManifest()
        {
            if (string.Equals(PuppetBridge.SelfRole, "shell", StringComparison.OrdinalIgnoreCase))
            {
                var hub = PuppetBridge.LocalHub;
                if (hub == null) return EmptyManifest;
                string instance = string.IsNullOrWhiteSpace(PuppetBridge.LocalShellInstance)
                    ? PuppetBridge.ShellInstance
                    : PuppetBridge.LocalShellInstance;
                var hubResponse = hub.GetAsync("/appagent/manifest", new { name = instance }).GetAwaiter().GetResult();
                if (hubResponse.Status is >= 200 and < 300 && !string.IsNullOrEmpty(hubResponse.Body)) return hubResponse.Body;
                throw new InvalidOperationException($"HTTP {hubResponse.Status}：{Clip(hubResponse.Body)}");
            }

            var (endpoint, key) = ShellCredential();
            string url = (endpoint.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? endpoint : "http://" + endpoint)
                .TrimEnd('/') + "/appagent/manifest?name=" + Uri.EscapeDataString(PuppetBridge.ShellInstance);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            using var response = Http.Send(request);
            string text = new StreamReader(response.Content.ReadAsStream(), Encoding.UTF8).ReadToEnd();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode}：{Clip(text)}");
            return text;
        }

        private const string EmptyManifest = "{\"appagent\":\"appagent/1.0\",\"actions\":[],\"state\":[]}";

        private static (string Endpoint, string Key) ShellCredential()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Puppet.AppAgents");
            if (!Directory.Exists(dir))
                throw new InvalidOperationException("桌面壳未运行（没有 Puppet B 面发现文件）");

            // 多壳共存（正式壳 + Bot）时发现文件也是每个壳一份：先认自己父壳那个，
            // 「第一个活的」在多个壳同时在场时可能连到别人的壳上
            int parent = PuppetBridge.ParentShellPid;
            var found = new List<(int Pid, string Endpoint, string Key)>();
            foreach (string file in Directory.EnumerateFiles(dir, "OpenLoop.*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    int pid = root.TryGetProperty("pid", out var p) && p.TryGetInt32(out int value) ? value : 0;
                    if (pid <= 0 || !IsLive(pid)) continue;   // 退出的壳留下的旧文件：端点可能已归别人
                    string endpoint = Str(root, "endpoint");
                    string key = Str(root, "key");
                    if (endpoint.Length > 0 && key.Length > 0) found.Add((pid, endpoint, key));
                }
                catch (Exception)
                {
                    // 壳正在重写这个文件：换下一个
                }
            }

            var mine = found.FirstOrDefault(f => parent > 0 && f.Pid == parent);
            if (!string.IsNullOrEmpty(mine.Key)) return (mine.Endpoint, mine.Key);
            if (found.Count > 0) return (found[0].Endpoint, found[0].Key);
            throw new InvalidOperationException("桌面壳未运行（没有存活的 Puppet B 面发现文件）");
        }

        private static bool IsLive(int pid)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Str(JsonElement obj, string name)
            => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static string Clip(string text)
            => string.IsNullOrEmpty(text) ? "(空)" : text.Length <= 400 ? text : text[..400] + "…";

        private void Submit(long id, string png)
        {
            const string prefix = "data:image/png;base64,";
            if (png == null || !png.StartsWith(prefix, StringComparison.Ordinal))
                throw new ArgumentException("需要 data:image/png;base64 图像。");

            byte[] bytes;
            try { bytes = Convert.FromBase64String(png[prefix.Length..]); }
            catch (FormatException) { throw new ArgumentException("图像数据不是合法 base64。"); }
            if (bytes.Length is < 8 or > 1500000) throw new ArgumentException("图像大小超出范围。");
            if (bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47)
                throw new ArgumentException("图像不是 PNG。");

            TaskCompletionSource ready;
            lock (_gate)
            {
                if (id != _active || _ready == null) throw new ArgumentException("截图请求未知或已完成。");
                _png = bytes;
                ready = _ready;
            }
            ready.TrySetResult();
        }

        /// <summary>环境变量优先；否则共享 key 文件（与 WinForms 壳同一份）；都没有就生成并落盘。</summary>
        private static string ResolveKey()
        {
            string env = Environment.GetEnvironmentVariable(KeyVariable)?.Trim();
            if (!string.IsNullOrEmpty(env)) return env;

            string path = AppPaths.PuppetKeyPath;
            try
            {
                if (File.Exists(path))
                {
                    string saved = File.ReadAllText(path).Trim();
                    if (saved.Length > 0) return saved;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, Guid.NewGuid().ToString("N"), new UTF8Encoding(false));
                // 与壳并发首启时两边都可能写过：以落盘后的内容为准，保证读到同一把 key
                return File.ReadAllText(path).Trim();
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取 Puppet key 失败：" + ex.Message);
                return Guid.NewGuid().ToString("N");
            }
        }

        private static T ReadBody<T>(WebRequest req) where T : class
        {
            try
            {
                if (req.InputStream == null || !req.InputStream.CanRead) return null;
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8, false, 4096, leaveOpen: true);
                return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), BusProtocol.Json);
            }
            catch (Exception ex)
            {
                AppLog.Warn("请求体解析失败（" + typeof(T).Name + "）：" + ex.Message);
                return null;
            }
        }

        private static bool Json(WebRequest req, object value, int status = 0)
        {
            req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
            req.Response.Headers.Set("Cache-Control", "no-store");
            req.Response.Buffer = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), BusProtocol.Json);
            if (status != 0) req.Response.StatusCode = status;
            return true;
        }

        private static bool NotFound(WebRequest req)
        {
            req.Response.StatusCode = 404;
            req.Response.Buffer = Encoding.UTF8.GetBytes("not found");
            return true;
        }

        private static string Query(WebRequest req, string name) => req.Queries?[name] ?? "";

        private sealed class PageCapture(WebPuppet owner) : IPuppetCapture
        {
            public PuppetArtifact Capture(int x, int y, int width, int height) => owner.CaptureScreen(x, y, width, height);
        }

        private sealed class ShotRequest
        {
            public long Id { get; set; }
            public string Png { get; set; }
        }

        private sealed class SayRequest
        {
            public string Host { get; set; }
            public string Text { get; set; }
            public string To { get; set; }
            public string Workspace { get; set; }
        }
    }

    /// <summary>浏览器自己上报的页面视图（Puppet 用 /agent/state 读）。</summary>
    public sealed class WebPageState
    {
        public string Url { get; set; } = "";
        public string Tab { get; set; } = "";
        public string SessionId { get; set; } = "";
        public int SessionCount { get; set; }
        public string SessionState { get; set; } = "";
        public int Prompts { get; set; }
        public int Pending { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double Dpr { get; set; }
        public bool CaptureEnabled { get; set; }
        public string UpdatedAt { get; set; } = "";
    }
}
