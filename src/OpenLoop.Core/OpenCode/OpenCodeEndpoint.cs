using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.OpenCode
{
    public enum OpenCodeStatus
    {
        Absent,
        Unreachable,
        Unauthorized,
        Incompatible,
        Ready
    }

    /// <summary>
    /// 发现参数（来自设置）：手动 url + 可选密码，或 discovery 文件路径；都空则走默认发现链。
    /// </summary>
    public sealed record OpenCodeDiscovery
    {
        public string Url { get; init; } = "";
        public string Password { get; init; } = "";
        public string FilePath { get; init; } = "";
    }

    /// <summary>
    /// OpenCode v2 后台服务及其兼容端点（同源 fork）的发现与探活。凭据只留在内存里，不写日志、不进设置。
    /// </summary>
    public sealed class OpenCodeEndpoint
    {
        private static readonly HttpClient ProbeHttp = new(new SocketsHttpHandler
        {
            UseProxy = false
        })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

        public string Url { get; init; } = "";
        public string Password { get; init; } = "";
        public int Pid { get; init; }
        public string Version { get; init; } = "";
        public OpenCodeStatus Status { get; init; } = OpenCodeStatus.Absent;
        public string Detail { get; init; } = "";

        /// <summary>端点来源（只读展示用）：service.json 路径或「手动配置：url」。</summary>
        public string Source { get; init; } = "";

        public bool IsReady => Status == OpenCodeStatus.Ready;

        /// <summary>默认 service.json（尊重 XDG_STATE_HOME，缺省 ~/.local/state/opencode/service.json）。</summary>
        public static string ServiceFile
        {
            get
            {
                string stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
                if (string.IsNullOrWhiteSpace(stateHome))
                    stateHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
                return Path.Combine(stateHome, "opencode", "service.json");
            }
        }

        /// <summary>自动发现链：默认 service.json 优先，再看其它已知位置（Windows 的 AppData 一并覆盖）。</summary>
        public static IReadOnlyList<string> KnownServiceFiles()
        {
            var list = new List<string>();
            void Add(string path)
            {
                if (!string.IsNullOrWhiteSpace(path) && !list.Contains(path, StringComparer.OrdinalIgnoreCase))
                    list.Add(path);
            }

            Add(ServiceFile);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Add(Path.Combine(home, ".local", "state", "opencode", "service.json"));
            Add(Path.Combine(home, ".config", "opencode", "service.json"));
            Add(Path.Combine(home, ".local", "share", "opencode", "service.json"));
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
                Add(Path.Combine(appData, "opencode", "service.json"));
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
                Add(Path.Combine(localAppData, "opencode", "service.json"));
            return list;
        }

        public OpenCodeEndpoint With(OpenCodeStatus status, string detail = null, string version = null, int pid = 0)
            => new()
            {
                Url = Url,
                Password = Password,
                Pid = pid == 0 ? Pid : pid,
                Version = version ?? Version,
                Status = status,
                Detail = detail ?? "",
                Source = Source
            };

        public static OpenCodeEndpoint FromFile(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return new() { Status = OpenCodeStatus.Absent, Detail = "没有 service.json", Source = path ?? "" };

                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                var endpoint = new OpenCodeEndpoint
                {
                    Url = Str(root, "url"),
                    Password = Str(root, "password"),
                    Pid = Int(root, "pid"),
                    Version = Str(root, "version"),
                    Source = path
                };
                return endpoint.Url.Length == 0
                    ? endpoint.With(OpenCodeStatus.Unreachable, "service.json 里没有 url")
                    : endpoint;
            }
            catch (Exception ex)
            {
                return new() { Status = OpenCodeStatus.Unreachable, Detail = ex.Message, Source = path ?? "" };
            }
        }

        public static Task<OpenCodeEndpoint> DiscoverAsync(string path = null, CancellationToken ct = default)
            => DiscoverAsync(new OpenCodeDiscovery { FilePath = path ?? "" }, ProbeHttp, ct);

        public static Task<OpenCodeEndpoint> DiscoverAsync(OpenCodeDiscovery discovery, CancellationToken ct = default)
            => DiscoverAsync(discovery, ProbeHttp, ct);

        internal static Task<OpenCodeEndpoint> DiscoverAsync(string path, HttpClient http, CancellationToken ct)
            => DiscoverAsync(new OpenCodeDiscovery { FilePath = path ?? "" }, http, ct);

        internal static async Task<OpenCodeEndpoint> DiscoverAsync(OpenCodeDiscovery discovery, HttpClient http, CancellationToken ct)
        {
            discovery ??= new OpenCodeDiscovery();

            // 1) 手动配置（url）优先于任何发现文件
            string manualUrl = (discovery.Url ?? "").Trim();
            if (manualUrl.Length > 0)
            {
                var manual = new OpenCodeEndpoint
                {
                    Url = manualUrl,
                    Password = discovery.Password ?? "",
                    Source = "手动配置：" + manualUrl
                };
                return await ProbeAsync(manual, http, ct);
            }

            // 2) 显式 discovery 文件；没给就按默认 service.json → 其它已知位置
            var candidates = new List<string>();
            bool explicitFile = !string.IsNullOrWhiteSpace(discovery.FilePath);
            if (explicitFile) candidates.Add(discovery.FilePath.Trim());
            else candidates.AddRange(KnownServiceFiles());

            OpenCodeEndpoint firstFailure = null;
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                var endpoint = FromFile(path);
                if (endpoint.Url.Length == 0)
                {
                    firstFailure ??= endpoint;
                    continue;
                }
                var probed = await ProbeAsync(endpoint, http, ct);
                if (probed.Status == OpenCodeStatus.Ready || probed.Status == OpenCodeStatus.Unauthorized)
                    return probed;
                firstFailure ??= probed;
            }

            if (firstFailure != null) return firstFailure;
            string missing = candidates.Count > 0 ? candidates[0] : ServiceFile;
            return new OpenCodeEndpoint { Status = OpenCodeStatus.Absent, Detail = "没有 service.json", Source = missing };
        }

        public static Task<OpenCodeEndpoint> ProbeAsync(OpenCodeEndpoint endpoint, CancellationToken ct = default)
            => ProbeAsync(endpoint, ProbeHttp, ct);

        internal static async Task<OpenCodeEndpoint> ProbeAsync(OpenCodeEndpoint endpoint, HttpClient http, CancellationToken ct)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint.Url.TrimEnd('/') + "/api/info");
                request.Headers.Authorization = BasicAuth(endpoint.Password);
                using var response = await http.SendAsync(request, ct);

                if ((int)response.StatusCode == 401) return endpoint.With(OpenCodeStatus.Unauthorized, "密钥不匹配");
                if ((int)response.StatusCode == 404) return await ProbeCompatAsync(endpoint, http, ct);
                if (!response.IsSuccessStatusCode) return endpoint.With(OpenCodeStatus.Unreachable, "HTTP " + (int)response.StatusCode);

                string body = await response.Content.ReadAsStringAsync(ct);
                JsonDocument doc;
                try { doc = JsonDocument.Parse(body); }
                catch (JsonException) { return await ProbeCompatAsync(endpoint, http, ct); }

                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return await ProbeCompatAsync(endpoint, http, ct);
                    string version = Str(root, "version");
                    int pid = Int(root, "pid");
                    // 有 JSON 但不是 /api/info 的形状（如 SPA 兜底返回 JSON）：按兼容端点回落
                    if (version.Length == 0) return await ProbeCompatAsync(endpoint, http, ct);
                    if (!version.StartsWith("2.", StringComparison.Ordinal))
                        return endpoint.With(OpenCodeStatus.Incompatible, "版本 " + version);
                    if (endpoint.Pid != 0 && pid != 0 && pid != endpoint.Pid)
                        return endpoint.With(OpenCodeStatus.Unreachable, "pid 不匹配（service.json 已过期）");
                    return endpoint.With(OpenCodeStatus.Ready, "", version, pid);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return endpoint.With(OpenCodeStatus.Unreachable, "探测超时");
            }
            catch (Exception ex)
            {
                return endpoint.With(OpenCodeStatus.Unreachable, ex.Message);
            }
        }

        /// <summary>
        /// /api/info 不可用（404、SPA HTML、非 JSON）时的兼容探活：/api/health + /api/model 都通就算就绪，
        /// 不要求版本号是 2.*（同源 fork 如 devEco code 不写 /api/info）。
        /// </summary>
        private static async Task<OpenCodeEndpoint> ProbeCompatAsync(OpenCodeEndpoint endpoint, HttpClient http, CancellationToken ct)
        {
            string baseUrl = endpoint.Url.TrimEnd('/');

            using (var health = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/health"))
            {
                health.Headers.Authorization = BasicAuth(endpoint.Password);
                using var response = await http.SendAsync(health, ct);
                if ((int)response.StatusCode == 401) return endpoint.With(OpenCodeStatus.Unauthorized, "密钥不匹配");
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return endpoint.With(OpenCodeStatus.Incompatible, "没有 /api/info 或 /api/health（不是兼容服务）");
                if (!response.IsSuccessStatusCode)
                    return endpoint.With(OpenCodeStatus.Unreachable, "HTTP " + (int)response.StatusCode);
            }

            using (var model = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/model"))
            {
                model.Headers.Authorization = BasicAuth(endpoint.Password);
                using var response = await http.SendAsync(model, ct);
                if ((int)response.StatusCode == 401) return endpoint.With(OpenCodeStatus.Unauthorized, "密钥不匹配");
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return endpoint.With(OpenCodeStatus.Incompatible, "没有 /api/model（不是兼容服务）");
                if (!response.IsSuccessStatusCode)
                    return endpoint.With(OpenCodeStatus.Unreachable, "HTTP " + (int)response.StatusCode);
                try
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                        !doc.RootElement.TryGetProperty("data", out var data) ||
                        data.ValueKind != JsonValueKind.Array)
                        return endpoint.With(OpenCodeStatus.Incompatible, "/api/model 响应不是 OpenCode 兼容形状");
                }
                catch (JsonException)
                {
                    return endpoint.With(OpenCodeStatus.Incompatible, "/api/model 响应不是 JSON");
                }
            }

            return endpoint.With(OpenCodeStatus.Ready, "兼容端点");
        }

        public OpenCodeClient CreateClient() => new(Url, Password);

        internal static AuthenticationHeaderValue BasicAuth(string password)
            => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + (password ?? ""))));

        public override string ToString() => $"OpenCode {Status} {Url} v{Version}";

        internal static string Str(JsonElement node, string name)
            => node.ValueKind == JsonValueKind.Object
               && node.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";

        internal static int Int(JsonElement node, string name)
            => node.ValueKind == JsonValueKind.Object
               && node.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.Number
               && value.TryGetInt32(out int parsed)
                ? parsed
                : 0;

        internal static long Num(JsonElement node, string name)
            => node.ValueKind == JsonValueKind.Object
               && node.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.Number
               && value.TryGetInt64(out long parsed)
                ? parsed
                : 0;
    }
}
