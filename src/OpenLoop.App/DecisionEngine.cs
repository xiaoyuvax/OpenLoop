using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenLoop.Service.Config;
using OpenLoop.Service.Models;

namespace OpenLoop.App
{
    /// <summary>
    /// 决策引擎（System One 契约）：发现 + 调用。
    /// 发现走 GET {base}/systemone/models（决策模型专用清单，免费只读），探测到就写进
    /// settings.DecisionModels——不再按名字猜（Jev/Clef/Laya 这些名字本身看不出是不是决策模型）。
    /// 调用走 POST {base}/systemone：一个 state、多个 typed questions、一次往返，
    /// 返回带校准概率的 choice；没有这个端点的提供商不参与决策分诊。
    /// </summary>
    internal static class DecisionEngine
    {
        private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>本次进程内已探测到的决策模型（provider 名 → id 集合）；探测失败/未探测为空。</summary>
        public static IReadOnlySet<string> Discovered => _discovered;
        private static HashSet<string> _discovered = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>探测过的提供商（避免每次打开账本都重新打列表接口）。</summary>
        private static readonly HashSet<string> _probed = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 对每个提供商探测决策模型专用清单：GET {base}/systemone/models（也试 {base}/v1/systemone/models）。
        /// 只发 GET、不调模型，不产生费用。发现的 id 合并进 settings.DecisionModels 并落盘。
        /// </summary>
        public static async Task ProbeAllAsync(AppSettings settings)
        {
            if (settings == null) return;
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var provider in settings.Providers ?? [])
            {
                string baseUrl = provider.BaseUrl?.Trim()?.TrimEnd('/');
                if (string.IsNullOrWhiteSpace(baseUrl) || !_probed.Add(provider.Name)) continue;

                string key = AppSettings.ResolveKey(provider);
                // BaseUrl 可能没有 /v1（也可能填错）：没有 /v1 才再试带 /v1 的清单
                bool hasV1 = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                    && uri.AbsolutePath.Contains("/v1", StringComparison.OrdinalIgnoreCase);
                foreach (string url in new[]
                {
                    baseUrl + "/systemone/models",
                    hasV1 ? null : baseUrl + "/v1/systemone/models"
                })
                {
                    if (url == null) continue;
                    var ids = await ListAsync(url, key);
                    if (ids == null) continue;
                    foreach (string id in ids) found.Add(id);
                    break;   // 该提供商认这个前缀，不再试别的
                }
            }

            if (found.Count == 0) return;
            _discovered = found;
            // 探测到的合并进登记清单（并集），下一次打开不用再等探测
            var merged = new List<string>(settings.DecisionModels ?? []);
            bool changed = false;
            foreach (string id in found)
                if (!merged.Contains(id, StringComparer.OrdinalIgnoreCase)) { merged.Add(id); changed = true; }
            if (changed)
            {
                settings.DecisionModels = merged;
                settings.Save();
            }
        }

        /// <summary>清单接口：返回模型 id 列表；端点不存在（404/405）或失败返回 null。</summary>
        private static async Task<List<string>> ListAsync(string url, string key)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(key))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await Http.SendAsync(request);
                if (!response.IsSuccessStatusCode) return null;
                string body = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    return null;
                var ids = new List<string>();
                foreach (var item in data.EnumerateArray())
                {
                    string id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : (item.ValueKind == JsonValueKind.String ? item.GetString() : null);
                    if (!string.IsNullOrWhiteSpace(id)) ids.Add(id.Trim());
                }
                return ids;
            }
            catch
            {
                return null;   // 没有这个端点 / 网络不通：该提供商不参与，静默
            }
        }

        /// <summary>一次决策调用的结果。</summary>
        public sealed record DecisionAnswer(string Choice, double? Confidence, IReadOnlyDictionary<string, double> Probabilities);

        /// <summary>
        /// 决策分诊：把一条 finding 当一个 state，问它该归哪一类（choice：harness / source / unknown）。
        /// 返回 null = 该模型/端点不支持决策调用（调用方回落文本模型）。
        /// </summary>
        public static async Task<DecisionAnswer> AskAsync(AppSettings settings, string model, string state,
            string instructions, CancellationToken ct = default)
        {
            var (baseUrl, key) = settings.EndpointFor(model);
            string endpoint = baseUrl?.Trim()?.TrimEnd('/') + "/systemone";
            var payload = new
            {
                model,
                state,
                questions = new Dictionary<string, object>
                {
                    ["triage"] = new
                    {
                        type = "choice",
                        instructions,
                        criteria = new Dictionary<string, string>
                        {
                            ["harness"] = "问题出在工作区可演进参数（提示词/技能/规则/限制/护栏），改配置能修",
                            ["source"] = "问题出在源码（Core/Service/A/I/壳/组件）的缺陷或设计，要改代码",
                            ["unknown"] = "现有信息不足以判断"
                        }
                    }
                }
            };

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(key))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await Http.SendAsync(request, ct);
                string body = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"决策接口返回 {(int)response.StatusCode}：{Trim(body)}");

                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("answers", out var answers)
                    || !answers.TryGetProperty("triage", out var triage))
                    throw new InvalidOperationException("决策接口响应缺少 answers.triage：" + Trim(body));

                string choice = triage.TryGetProperty("choice", out var choiceEl) ? choiceEl.GetString() : null;
                double? confidence = triage.TryGetProperty("confidence", out var confEl)
                    && confEl.ValueKind == JsonValueKind.Number && confEl.TryGetDouble(out double c) ? c : null;
                var probabilities = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (triage.TryGetProperty("probabilities", out var probs) && probs.ValueKind == JsonValueKind.Object)
                    foreach (var pair in probs.EnumerateObject())
                        if (pair.Value.ValueKind == JsonValueKind.Number && pair.Value.TryGetDouble(out double p))
                            probabilities[pair.Name] = p;

                if (string.IsNullOrWhiteSpace(choice))
                    throw new InvalidOperationException("决策接口没有返回 choice：" + Trim(body));
                return new DecisionAnswer(choice.Trim(), confidence, probabilities);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                throw;   // 调用方接住后回落文本模型并写明原因
            }
        }

        private static string Trim(string text)
            => string.IsNullOrEmpty(text) ? "" : (text.Length <= 200 ? text : text[..200] + "…");
    }
}
