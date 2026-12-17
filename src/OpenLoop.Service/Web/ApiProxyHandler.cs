using System.Net.Http;
using System.Text;
using Puppet.Core.Web;
using OpenLoop.Service.Bus;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 通用 /api/* 反向代理：只加 <see cref="BusProtocol.KeyHeader"/>（不透传 Cookie），
    /// 方法 / query / 请求体 / Content-Type 整块缓冲后转发；目标未就绪返回 503 JSON。
    /// </summary>
    public sealed class ApiProxyHandler : IDisposable
    {
        private readonly string _key;
        private readonly string _prefix;
        private readonly Func<string> _target;
        private readonly string _label;
        private readonly HttpClient _http;

        public ApiProxyHandler(string key, string prefix, Func<string> target, string label)
        {
            _key = key ?? "";
            _prefix = (prefix ?? "").TrimEnd('/');
            _target = target ?? (() => null);
            _label = string.IsNullOrWhiteSpace(label) ? "目标" : label;
            _http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                Timeout = TimeSpan.FromSeconds(60)
            };
        }

        public bool Handle(WebRequest req)
        {
            string path = req?.Path ?? "";
            if (req == null || !Matches(path)) return false;

            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true))
            {
                req.Response.StatusCode = 404;
                req.Response.Buffer = Encoding.UTF8.GetBytes("not found");
                return true;
            }

            string target;
            try { target = _target()?.Trim(); }
            catch (Exception ex) { return NotReady(req, ex.Message); }
            if (string.IsNullOrWhiteSpace(target)) return NotReady(req, "未发现端点");

            try
            {
                string endpoint = (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? target
                        : "http://" + target)
                    .TrimEnd('/');
                string method = (req.Method ?? "GET").ToUpperInvariant();
                using var message = new HttpRequestMessage(new HttpMethod(method), endpoint + path + Query(req));
                message.Headers.TryAddWithoutValidation(BusProtocol.KeyHeader, _key);

                byte[] body = ReadBody(req);
                string contentType = req.Headers["Content-Type"];
                if (body.Length > 0 || !string.IsNullOrEmpty(contentType) || method is "POST" or "PUT" or "PATCH")
                {
                    var content = new ByteArrayContent(body);
                    if (!string.IsNullOrEmpty(contentType))
                        content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                    message.Content = content;
                }

                using var response = _http.SendAsync(message).GetAwaiter().GetResult();
                req.Response.StatusCode = (int)response.StatusCode;
                string responseType = response.Content.Headers.ContentType?.ToString();
                if (!string.IsNullOrEmpty(responseType)) req.Response.Headers.Set("Content-Type", responseType);
                req.Response.Buffer = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                return NotReady(req, ex.Message);
            }
            return true;
        }

        private bool Matches(string path)
        {
            if (string.IsNullOrEmpty(_prefix)) return false;
            return path.Equals(_prefix, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(_prefix + "/", StringComparison.OrdinalIgnoreCase);
        }

        private bool NotReady(WebRequest req, string message)
        {
            req.Response.StatusCode = 503;
            req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
            req.Response.Headers.Set("Cache-Control", "no-store");
            var body = new { ok = false, error = _label + " 未就绪：" + message };
            req.Response.Buffer = JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), BusProtocol.Json);
            return true;
        }

        private static byte[] ReadBody(WebRequest req)
        {
            if (req.InputStream == null || !req.InputStream.CanRead) return [];
            using var buffer = new MemoryStream();
            req.InputStream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private static string Query(WebRequest req)
        {
            var queries = req.Queries;
            if (queries == null || queries.Count == 0) return "";
            var pairs = new List<string>();
            foreach (string key in queries)
                pairs.Add(Uri.EscapeDataString(key) + "=" + Uri.EscapeDataString(queries[key] ?? ""));
            return "?" + string.Join("&", pairs);
        }

        public void Dispose() => _http.Dispose();
    }
}
