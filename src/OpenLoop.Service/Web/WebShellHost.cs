using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Puppet.Core.Web;
using WebRequest = Puppet.Core.Web.WebRequest;
using OpenLoop.Core.Store;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;

namespace OpenLoop.Service.Web
{
    public enum WebShellMode
    {
        Formal,
        Bot
    }

    public sealed class WebShellOptions
    {
        public WebShellMode Mode { get; set; } = WebShellMode.Formal;
        public string BotWorkspace { get; set; } = "";
        public string BotName { get; set; } = "";
        public string Key { get; set; }
        public string WwwRoot { get; set; }
        public string EndpointFile { get; set; }
        public int[] Ports { get; set; }
        public Func<string> WorkerEndpoint { get; set; }
        public Func<string> LoopEndpoint { get; set; }
        public Func<bool> WorkerAlive { get; set; }
        public Func<bool> LoopAlive { get; set; }
        public Func<string> Workspace { get; set; }
        public Func<string, int> BrowserIdle { get; set; }
    }

    /// <summary>
    /// 壳进程的 Web 宿主（WinForms 正式壳 / WinForms Bot 壳 / 控制台壳共用，无 WinForms 依赖）：
    /// 静态 wwwroot、/api/capabilities、/api/puppet/*，其余 /api/loop/* 代理到 I、其余 /api/* 代理到 A。
    /// 独立 loopback 端口（从 9190 起的端口池），端点写 runtime/web.endpoint，退出只清自己的。
    /// </summary>
    public sealed class WebShellHost : IDisposable
    {
        private const int WebPortStart = 9190;
        private const int WebPortCount = 100;

        private readonly WebShellOptions _options;
        private readonly string _key;
        private readonly WebUiHandler _ui;
        private readonly WebPuppet _puppet;
        private readonly SettingsApiHandler _settings;
        private readonly TargetApiHandler _target;
        private readonly LedgerApiHandler _ledger;
        private readonly ApiProxyHandler _loopProxy;
        private readonly ApiProxyHandler _workerProxy;
        private readonly Func<string> _loopTarget;
        private readonly Func<string> _workerTarget;
        private readonly Func<bool> _workerAlive;
        private readonly Func<bool> _loopAlive;
        private readonly Func<string> _workspace;
        private readonly Func<string, int> _browserIdle;
        private readonly string _endpointFile;
        private readonly object _gate = new();
        private PuppetWebServer _server;
        private string _endpoint;
        private string _previousRole;

        public WebShellHost(WebShellOptions options = null)
        {
            _options = options ?? new WebShellOptions();
            _key = _options.Key ?? KeyFile.ReadOrCreate(AppPaths.BusKeyPath);
            string root = string.IsNullOrWhiteSpace(_options.WwwRoot) ? AppPaths.WwwRoot : _options.WwwRoot;
            _ui = new WebUiHandler(_key, root);
            _puppet = new WebPuppet(_key);
            _settings = new SettingsApiHandler(_key, () => _options.Mode == WebShellMode.Bot
                ? SettingsScope.ForWorkspace(_options.BotWorkspace ?? "")
                : SettingsScope.Global);
            _target = new TargetApiHandler(_key);
            _ledger = new LedgerApiHandler(_key);
            _loopTarget = _options.LoopEndpoint ?? LoopApiClient.Discover;
            _workerTarget = _options.WorkerEndpoint ?? WorkerApiClient.Discover;
            _loopProxy = new ApiProxyHandler(_key, "/api/loop", _loopTarget, "Loop");
            _workerProxy = new ApiProxyHandler(_key, "/api", _workerTarget, "Worker");
            _workerAlive = _options.WorkerAlive ?? (() => Alive(BusRoles.A));
            _loopAlive = _options.LoopAlive ?? (() => Alive(BusRoles.I));
            _workspace = _options.Workspace ?? DefaultWorkspace;
            _browserIdle = _options.BrowserIdle ?? LoopAppLayout.IdleMinutes;
            _endpointFile = string.IsNullOrWhiteSpace(_options.EndpointFile)
                ? AppPaths.WebEndpointPath
                : _options.EndpointFile;
        }

        public string Endpoint => Volatile.Read(ref _endpoint);
        public string Key => _key;

        public bool Start()
        {
            lock (_gate)
            {
                if (_server != null) return true;

                int[] ports = _options.Ports is { Length: > 0 } ? _options.Ports : DefaultPorts();
                PuppetWebServer server = null;
                foreach (int port in ports)
                {
                    if (port <= 0 || !IsFree(port)) continue;
                    var candidate = new PuppetWebServer().UseHandler(Handle);
                    try
                    {
                        if (!candidate.Start("127.0.0.1:" + port)) continue;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn($"Web 宿主端口 {port} 启动失败：" + ex.Message);
                        try { candidate.Stop(); } catch { }
                        continue;
                    }
                    server = candidate;
                    break;
                }
                if (server == null)
                {
                    AppLog.Warn($"Web 宿主未启动：{ports[0]}-{ports[^1]} 均被占用");
                    return false;
                }

                _puppet.Start();
                _previousRole = PuppetBridge.SelfRole;
                PuppetBridge.SelfRole = "shell";
                _server = server;
                Volatile.Write(ref _endpoint, server.Endpoint);
                WriteEndpointFile(server.Endpoint);
                AppLog.Info($"Web 宿主已启动：{server.Endpoint}（{(_options.Mode == WebShellMode.Bot ? "Bot" : "正式")}壳）");
                return true;
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                if (_server == null) return;
                string mine = _endpoint;
                try { _server.Stop(); }
                catch (Exception ex) { AppLog.Warn("Web 宿主停止异常：" + ex.Message); }
                _server = null;
                Volatile.Write(ref _endpoint, null);
                try { _puppet.Dispose(); }
                catch (Exception ex) { AppLog.Warn("Web Puppet 停止异常：" + ex.Message); }
                if (PuppetBridge.SelfRole == "shell") PuppetBridge.SelfRole = _previousRole;
                _previousRole = null;
                ClearEndpointFile(mine);
                AppLog.Info("Web 宿主已停止");
            }
        }

        public void Dispose() => Stop();

        public bool Handle(WebRequest req)
        {
            if (req == null) return false;
            string path = req.Path ?? "";
            if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)) return _ui.Handle(req);
            if (path.Equals("/api/capabilities", StringComparison.OrdinalIgnoreCase)) return HandleCapabilities(req);
            if (path.StartsWith("/api/puppet", StringComparison.OrdinalIgnoreCase)) return _puppet.HandleApi(req);
            if (_settings.Handle(req)) return true;
            if (_target.Handle(req)) return true;
            if (_ledger.Handle(req)) return true;
            if (HandleSettingsSideEffect(req)) return true;
            if (path.Equals("/api/file", StringComparison.OrdinalIgnoreCase)) return HandleFile(req);
            if (path.Equals("/api/finding", StringComparison.OrdinalIgnoreCase)) return HandleFinding(req);
            if (path.Equals("/api/workspace-permissions", StringComparison.OrdinalIgnoreCase)) return HandleWorkspacePermissions(req);
            if (path.Equals("/api/open-path", StringComparison.OrdinalIgnoreCase)) return HandleOpenPath(req);
            if (_loopProxy.Handle(req)) return true;
            return _workerProxy.Handle(req);
        }

        private SettingsScope WriteScope()
            => _options.Mode == WebShellMode.Bot
                ? SettingsScope.ForWorkspace(_options.BotWorkspace ?? "")
                : SettingsScope.Global;

        private bool HandleSettingsSideEffect(WebRequest req)
        {
            string path = req.Path ?? "";
            if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(req.Method ?? "", "POST", StringComparison.OrdinalIgnoreCase)) return false;
            string[] parts = path.Trim('/').Split('/');
            bool loop = parts.Length >= 2 && string.Equals(parts[1], "loop", StringComparison.OrdinalIgnoreCase);

            if (parts.Length == 2 && string.Equals(parts[1], "image-profile", StringComparison.OrdinalIgnoreCase))
            {
                if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return false;
                var body = ParseBody<ImageProfileRequest>(BufferBody(req));
                if (body == null) return Bad(req, "invalid body");
                var result = SettingsMan.Update(WriteScope(),
                    new SettingsPatch().SetScalar("ImageProfile", body.Profile ?? ""));
                return result.Ok ? false : SettingsApiHandler.SaveError(req, result.ErrorKind, result.Error);
            }

            if (loop && parts.Length == 3 && string.Equals(parts[2], "auto", StringComparison.OrdinalIgnoreCase))
            {
                if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return false;
                var body = ParseBody<AutoRequest>(BufferBody(req));
                if (body == null) return Bad(req, "invalid body");
                if (_options.Mode == WebShellMode.Bot) return false;
                var result = SettingsMan.Update(SettingsScope.Global,
                    new SettingsPatch().SetScalar("AutoEvolve", body.Enabled));
                return result.Ok ? false : SettingsApiHandler.SaveError(req, result.ErrorKind, result.Error);
            }

            if (parts.Length == 4 && string.Equals(parts[1], "sessions", StringComparison.OrdinalIgnoreCase))
                return HandleSessionSettings(req, false, parts[2], parts[3]);

            if (loop && parts.Length == 5
                && string.Equals(parts[2], "sessions", StringComparison.OrdinalIgnoreCase))
                return HandleSessionSettings(req, true, parts[3], parts[4]);

            return false;
        }

        private bool HandleSessionSettings(WebRequest req, bool loop, string id, string action)
        {
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return false;
            if (string.Equals(action, "context", StringComparison.OrdinalIgnoreCase))
            {
                var body = ParseBody<ContextRequest>(BufferBody(req));
                if (body == null) return Bad(req, "invalid body");
                string model = FetchSessionModel(loop, id);
                if (string.IsNullOrWhiteSpace(model)) return false;
                var result = WriteContextLimit(WriteScope(), model, body.Limit);
                return result.Ok ? false : SettingsApiHandler.SaveError(req, result.ErrorKind, result.Error);
            }

            if (string.Equals(action, "model", StringComparison.OrdinalIgnoreCase))
            {
                var body = ParseBody<ModelRequest>(BufferBody(req));
                if (body == null) return Bad(req, "invalid body");
                if (_options.Mode == WebShellMode.Bot || string.IsNullOrWhiteSpace(body.Model)) return false;
                var result = SettingsMan.Update(SettingsScope.Global,
                    new SettingsPatch().RecordRecent(body.Model));
                return result.Ok ? false : SettingsApiHandler.SaveError(req, result.ErrorKind, result.Error);
            }

            return false;
        }

        private static SettingsResult<SettingsSnapshot> WriteContextLimit(SettingsScope scope, string model, int limit)
        {
            var read = SettingsMan.Read(scope);
            if (!read.Ok) return read;
            var settings = read.Value.Values;
            var props = settings.PropsFor(model);
            string key = settings.PropsKey(model, settings.ProviderFor(model)?.Name);
            if (props == null)
            {
                if (limit <= 0) return SettingsResult<SettingsSnapshot>.Success(read.Value);
                props = new ModelProps { ContextLimit = limit };
            }
            else
            {
                props.ContextLimit = Math.Max(0, limit);
            }
            return SettingsMan.Update(scope, new SettingsPatch().SetKeyed("ModelProps", key, props));
        }

        private string FetchSessionModel(bool loop, string id)
        {
            string target;
            try { target = (loop ? _loopTarget() : _workerTarget())?.Trim(); }
            catch { return null; }
            if (string.IsNullOrWhiteSpace(target)) return null;
            try
            {
                string endpoint = (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? target
                        : "http://" + target)
                    .TrimEnd('/');
                string path = (loop ? "/api/loop/sessions/" : "/api/sessions/") + Uri.EscapeDataString(id);
                using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
                {
                    Timeout = TimeSpan.FromSeconds(10)
                };
                using var message = new HttpRequestMessage(HttpMethod.Get, endpoint + path);
                message.Headers.TryAddWithoutValidation(BusProtocol.KeyHeader, _key);
                using var response = http.Send(message);
                if (!response.IsSuccessStatusCode) return null;
                byte[] payload = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(payload);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                return doc.RootElement.TryGetProperty("model", out var model)
                       && model.ValueKind == JsonValueKind.String
                    ? model.GetString()
                    : null;
            }
            catch
            {
                return null;
            }
        }

        private static byte[] BufferBody(WebRequest req)
        {
            if (req.InputStream == null || !req.InputStream.CanRead) return [];
            using var buffer = new MemoryStream();
            req.InputStream.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();
            req.InputStream = new MemoryStream(bytes);
            return bytes;
        }

        private static T ParseBody<T>(byte[] body) where T : class
        {
            if (body == null || body.Length == 0) return null;
            try { return JsonSerializer.Deserialize<T>(body, BusProtocol.Json); }
            catch { return null; }
        }

        private static bool Bad(WebRequest req, string error)
        {
            req.Response.StatusCode = 400;
            return Json(req, new { ok = false, error });
        }

        private sealed class ImageProfileRequest
        {
            public string Profile { get; set; }
        }

        private sealed class ContextRequest
        {
            public int Limit { get; set; }
        }

        private sealed class ModelRequest
        {
            public string Model { get; set; }
            public string Effort { get; set; }
        }

        private sealed class AutoRequest
        {
            public string Workspace { get; set; }
            public bool Enabled { get; set; }
        }

        private sealed class WorkspacePermissionsRequest
        {
            public string Workspace { get; set; }
            public bool? Outside { get; set; }
            public bool? Sensitive { get; set; }
            public bool? SecurityReview { get; set; }
        }

        private sealed class OpenPathRequest
        {
            public string Path { get; set; }
        }

        /// <summary>资源管理器打开工作区/项目路径（仅本机壳可做，Web 浏览器点开路径按钮时调用）。</summary>
        private bool HandleOpenPath(WebRequest req)
        {
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);
            if (!string.Equals(req.Method ?? "GET", "POST", StringComparison.OrdinalIgnoreCase)) return NotFound(req);
            string raw = ((req.Queries?["path"] ?? "") + "").Trim();
            var body = ParseBody<OpenPathRequest>(BufferBody(req));
            if (body != null && !string.IsNullOrWhiteSpace(body.Path)) raw = body.Path.Trim();
            if (raw.Length == 0) return Bad(req, "path missing");
            string full;
            try { full = Path.GetFullPath(raw); } catch { return Bad(req, "invalid path"); }
            if (!Directory.Exists(full) && !File.Exists(full)) return NotFound(req);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + full + "\"",
                    UseShellExecute = true
                });
                return Json(req, new { ok = true, path = full });
            }
            catch (Exception ex)
            {
                return Bad(req, ex.Message);
            }
        }

        /// <summary>会话详情页的三个工作区级开关：审批豁免走 .openloop/permissions.json，安全回顾走工作区 settings.json 覆盖层。</summary>
        private bool HandleWorkspacePermissions(WebRequest req)
        {
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);
            string method = (req.Method ?? "GET").ToUpperInvariant();
            if (method == "GET")
            {
                string ws = (req.Queries?["workspace"] ?? "").Trim();
                if (ws.Length == 0) return Bad(req, "workspace missing");
                string full;
                try { full = Path.GetFullPath(ws); } catch { return Bad(req, "invalid workspace"); }
                return Json(req, PermissionsView(full));
            }
            if (method != "POST") return NotFound(req);
            var body = ParseBody<WorkspacePermissionsRequest>(BufferBody(req));
            if (body == null) return Bad(req, "invalid body");
            string workspace = (body.Workspace ?? "").Trim();
            if (workspace.Length == 0) return Bad(req, "workspace missing");
            string path;
            try { path = Path.GetFullPath(workspace); } catch { return Bad(req, "invalid workspace"); }
            if (!Directory.Exists(path)) return Bad(req, "workspace not found");
            try
            {
                if (body.Outside.HasValue || body.Sensitive.HasValue)
                {
                    var (outside, sensitive) = WorkspacePermissions.Get(path);
                    WorkspacePermissions.Set(path, body.Outside ?? outside, body.Sensitive ?? sensitive);
                }
                if (body.SecurityReview.HasValue)
                {
                    var result = SettingsMan.Update(SettingsScope.ForWorkspace(path),
                        new SettingsPatch().SetScalar("SecurityReview", body.SecurityReview.Value));
                    if (!result.Ok) return SettingsApiHandler.SaveError(req, result.ErrorKind, result.Error);
                }
            }
            catch (Exception ex)
            {
                return Bad(req, ex.Message);
            }
            return Json(req, PermissionsView(path));
        }

        private static object PermissionsView(string workspace)
        {
            var (outside, sensitive) = WorkspacePermissions.Get(workspace);
            var global = SettingsMan.Read(SettingsScope.Global);
            bool globalReview = global.Ok ? global.Value.Values.SecurityReview : AppSettings.Load().SecurityReview;
            bool review = WorkspaceSettings.Load(workspace)?.SecurityReview ?? globalReview;
            return new
            {
                ok = true,
                workspace,
                outside,
                sensitive,
                securityReview = review,
                globalSecurityReview = globalReview
            };
        }

        private bool HandleCapabilities(WebRequest req)
        {
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);
            if (!string.Equals(req.Method ?? "GET", "GET", StringComparison.OrdinalIgnoreCase)) return NotFound(req);

            bool bot = _options.Mode == WebShellMode.Bot;
            string workspace = _workspace() ?? "";
            bool worker;
            bool loop;
            try { worker = _workerAlive(); } catch { worker = false; }
            try { loop = !bot && _loopAlive(); } catch { loop = false; }
            int browserIdle;
            try { browserIdle = _browserIdle(workspace); } catch { browserIdle = 0; }

            return Json(req, new
            {
                worker,
                loop,
                workspace,
                bot,
                botWorkspace = bot ? (_options.BotWorkspace ?? "") : "",
                botName = bot ? (_options.BotName ?? "") : "",
                browserIdle
            });
        }

        private string DefaultWorkspace()
        {
            if (_options.Mode == WebShellMode.Bot) return _options.BotWorkspace ?? "";
            try { return AppSettings.Load()?.Workspace ?? ""; }
            catch { return ""; }
        }

        private static bool Alive(string role)
            => RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role)) is { IsAlive: true };

        private static int[] DefaultPorts()
        {
            var ports = new int[WebPortCount];
            for (int i = 0; i < ports.Length; i++) ports[i] = WebPortStart + i;
            return ports;
        }

        private static bool IsFree(int port)
        {
            try
            {
                var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                probe.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        private void WriteEndpointFile(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return;
            try
            {
                string dir = Path.GetDirectoryName(_endpointFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string temp = _endpointFile + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(temp, endpoint, new UTF8Encoding(false));
                File.Move(temp, _endpointFile, overwrite: true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("写 web.endpoint 失败：" + ex.Message);
            }
        }

        private void ClearEndpointFile(string mine)
        {
            if (string.IsNullOrWhiteSpace(mine)) return;
            try
            {
                if (!File.Exists(_endpointFile)) return;
                string current = File.ReadAllText(_endpointFile).Trim();
                if (!string.Equals(current, mine.Trim(), StringComparison.OrdinalIgnoreCase)) return;
                File.Delete(_endpointFile);
            }
            catch (Exception)
            {
                // 只清自己的：清理失败只留下一条过期端点
            }
        }

        private static bool Json(WebRequest req, object value)
        {
            req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
            req.Response.Headers.Set("Cache-Control", "no-store");
            req.Response.Buffer = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), BusProtocol.Json);
            return true;
        }

        private static bool NotFound(WebRequest req)
        {
            req.Response.StatusCode = 404;
            req.Response.Buffer = Encoding.UTF8.GetBytes("not found");
            return true;
        }

        /// <summary>正文里点本地路径：右侧「文件」页只读预览（同 WinForms 文件页）。文本一律 text/plain，避免同源脚本执行。</summary>
        private bool HandleFile(WebRequest req)
        {
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);
            if (!string.Equals(req.Method ?? "GET", "GET", StringComparison.OrdinalIgnoreCase)) return NotFound(req);
            string raw = (req.Queries?["path"] ?? "").Trim().Trim('"');
            if (raw.Length == 0) return Bad(req, "path missing");
            string full;
            try
            {
                if (Path.IsPathRooted(raw)) full = Path.GetFullPath(raw);
                else
                {
                    string ws = (req.Queries?["workspace"] ?? "").Trim();
                    if (ws.Length == 0) return Bad(req, "workspace missing");
                    full = Path.GetFullPath(Path.Combine(ws, raw));
                }
            }
            catch (Exception) { return Bad(req, "invalid path"); }
            if (!File.Exists(full)) return NotFound(req);
            long size;
            try { size = new FileInfo(full).Length; }
            catch (Exception) { return NotFound(req); }
            if (size > 32L * 1024 * 1024) return Bad(req, "file too large");
            req.Response.StatusCode = 200;
            req.Response.Headers.Set("Content-Type", ContentTypeOfFile(full));
            req.Response.Headers.Set("X-Content-Type-Options", "nosniff");
            req.Response.Headers.Set("Cache-Control", "no-cache");
            req.Response.Buffer = File.ReadAllBytes(full);
            return true;
        }

        /// <summary>正文里点账本编号（F-/V-/S-/M-）：返回条目详情文本（同 WinForms FindingTipById 的查找范围）。</summary>
        private bool HandleFinding(WebRequest req)
        {
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);
            if (!string.Equals(req.Method ?? "GET", "GET", StringComparison.OrdinalIgnoreCase)) return NotFound(req);
            string id = (req.Queries?["id"] ?? "").Trim();
            if (id.Length == 0) return Bad(req, "id missing");
            string workspace = req.Queries?["workspace"] ?? "";
            foreach (string ws in FindingWorkspaces(workspace))
            {
                try
                {
                    var entry = FindingTriage.Entries(ws)
                        .FirstOrDefault(e => string.Equals(e.Finding?.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (entry?.Finding == null) continue;
                    var f = entry.Finding;
                    string kind = f.Regression ? "回归核验"
                        : FindingTriage.IsSecurity(f) ? "安全审查"
                        : FindingTriage.IsMemory(f) ? "记忆"
                        : "finding";
                    var sb = new StringBuilder();
                    sb.Append(f.Id).Append(" · ").Append(kind).Append(" · ").Append(entry.Status ?? "open");
                    if (!string.IsNullOrWhiteSpace(f.Severity)) sb.Append(" · ").Append(f.Severity);
                    if (!string.IsNullOrWhiteSpace(f.Object)) sb.Append(" · ").Append(f.Object);
                    sb.AppendLine();
                    sb.AppendLine(f.Summary ?? "");
                    if (!string.IsNullOrWhiteSpace(f.Evidence)) sb.Append("证据：").AppendLine(f.Evidence.Trim());
                    if (!string.IsNullOrWhiteSpace(f.Suggestion)) sb.Append("建议：").AppendLine(f.Suggestion.Trim());
                    if (!string.IsNullOrWhiteSpace(entry.Note)) sb.Append("备注：").Append(entry.Note.Trim());
                    req.Response.StatusCode = 200;
                    return Json(req, new { ok = true, found = true, text = sb.ToString().TrimEnd() });
                }
                catch (Exception ex)
                {
                    AppLog.Warn("读取 findings 账本失败：" + ex.Message);
                }
            }
            req.Response.StatusCode = 200;
            return Json(req, new { ok = true, found = false });
        }

        private static IEnumerable<string> FindingWorkspaces(string workspace)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string ws)
            {
                if (string.IsNullOrWhiteSpace(ws)) return;
                try { seen.Add(Path.GetFullPath(ws).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)); }
                catch (Exception) { }
            }
            Add(workspace);
            try
            {
                foreach (string p in AppSettings.Load()?.Projects ?? [])
                    Add(p);
            }
            catch (Exception) { }
            Add(global::OpenLoop.Service.Source.LoopScope.SessionWorkspace);
            return seen.Where(Directory.Exists);
        }

        private static string ContentTypeOfFile(string file) => Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".ico" => "image/x-icon",
            ".pdf" => "application/pdf",
            ".md" or ".markdown" or ".txt" or ".log" or ".json" or ".jsonl" or ".xml" or ".yaml" or ".yml"
                or ".cs" or ".js" or ".ts" or ".tsx" or ".jsx" or ".css" or ".html" or ".htm" or ".ps1" or ".sh"
                or ".cmd" or ".bat" or ".py" or ".rs" or ".go" or ".java" or ".c" or ".cpp" or ".h" or ".hpp"
                or ".props" or ".targets" or ".csproj" or ".slnx" or ".toml" or ".ini" or ".cfg" or ".csv"
                => "text/plain; charset=utf-8",
            _ => "application/octet-stream"
        };
    }
}
