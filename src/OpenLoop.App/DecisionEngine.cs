using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Media;
using OpenLoop.Service.Models;

namespace OpenLoop.App
{
    /// <summary>
    /// 决策引擎（System One 契约）：发现 + 调用。
    /// 发现分三步：/models 清单声明的输出模态（免费、权威）→ 名称像决策模型的先探测 →
    /// 清单不报类型且模型很少的提供商逐个打 /systemone 确认；大目录的其余模型靠手动类型。
    /// 探测结果写进 settings.DecisionModels 与 ModelProps.Type，已明确类型的模型不再重复探测。
    /// 调用走 POST {base}/systemone：一个 state、多个 typed questions、一次往返，
    /// 返回带校准概率的 choice；没有这个端点的提供商不参与决策分诊。
    /// state 按规范可以是字符串 / 对象 / 数组，各家实现只落其中一部分：统一发对象，必要时回落字符串。
    /// </summary>
    internal static class DecisionEngine
    {
        // 外部提供商走系统代理（VPN 开着时 mihomo 就是唯一出口）；环回地址不在这里请求。
        // 共享 HttpClient 不设全局超时：每次调用自己带 CTS（清单 12 秒、探测与决策 30 秒），
        // 用全局上限会让慢的决策调用被探测用的短超时先砍掉。
        private static readonly HttpClient Http = new()
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };

        /// <summary>单次决策调用（/systemone）的默认超时：超过就当这条无响应，记失败继续下一条。</summary>
        public static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// 探测超时与决策调用同一个上限：推理型决策模型对探测请求也要想一想，
        /// 超时是不落记录的（既不算 decision 也不算 chat），候选就一直缺这一条。
        /// </summary>
        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>清单不报类型时，只有模型很少的提供商才逐个探测未知模型；大目录靠名称疑似 + 手动类型。</summary>
        private const int ProbeLimit = 16;

        private static readonly object Sync = new();
        private static Task _inflight = Task.CompletedTask;
        private static DateTime _lastRun = DateTime.MinValue;

        /// <summary>壳形态开关：Bot 壳探测不写全局设置（§4.5）。</summary>
        internal static Func<bool> AllowPersist;

        /// <summary>
        /// 探测决策模型（只发 GET /models 与 /systemone 的小请求，不跑 chat）。
        /// 打开记忆账本、在设置页选中模型都会触发；30 秒内的重复触发直接复用上一次结果，
        /// 正在探测时返回同一个任务——调用方等它完成再刷新下拉，不会拿到「已跳过」的空结果。
        /// </summary>
        public static Task DetectAsync(AppSettings settings, bool force = false)
        {
            if (settings == null) return Task.CompletedTask;
            lock (Sync)
            {
                if (!force && DateTime.UtcNow - _lastRun < TimeSpan.FromSeconds(30)) return _inflight;
                if (!_inflight.IsCompleted)
                {
                    // force 且正在探测：等这一轮结束再用新设置（保存设置后 settings 实例会被替换）
                    if (!force) return _inflight;
                    _inflight = RunAfterAsync(_inflight, settings);
                    return _inflight;
                }
                _lastRun = DateTime.UtcNow;
                _inflight = RunAsync(settings);
                return _inflight;
            }
        }

        private static async Task RunAfterAsync(Task previous, AppSettings settings)
        {
            try { await previous.ConfigureAwait(false); } catch { }
            await RunAsync(settings).ConfigureAwait(false);
        }

        private static async Task RunAsync(AppSettings settings)
        {
            try
            {
                await DetectCoreAsync(settings);
            }
            catch
            {
                // 探测是尽力而为：网络/格式问题都不该影响界面
            }
        }

        private static async Task DetectCoreAsync(AppSettings settings)
        {
            // 清单里声明的输出模态：decision = 决策模型，chat = 已明确不是，未声明的留给探测
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var provider in settings.Providers ?? [])
            {
                string baseUrl = provider.BaseUrl?.Trim()?.TrimEnd('/');
                if (string.IsNullOrWhiteSpace(baseUrl)) continue;
                var listed = await ListAsync(baseUrl, AppSettings.ResolveKey(provider));
                if (listed == null) continue;
                foreach (var (id, kind) in listed) known[id] = kind;
            }

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var registered = new HashSet<string>(settings.DecisionModels ?? [], StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            string propsBefore = JsonSerializer.Serialize(settings.ModelProps ?? []);
            var decisionBefore = new List<string>(settings.DecisionModels ?? []);

            foreach (var provider in settings.Providers ?? [])
            {
                var suspects = new List<string>();
                var others = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in provider.Models ?? [])
                {
                    string id = raw?.Trim();
                    if (string.IsNullOrEmpty(id) || !seen.Add(id) || settings.ModelDisabled(id)) continue;
                    if (MediaModels.IsImageModel(id)) continue;

                    if (registered.Contains(id)) { found.Add(id); continue; }
                    string type = (settings.PropsFor(settings.PropsKey(id, provider.Name))?.Type ?? "").Trim();
                    if (type.Equals("decision", StringComparison.OrdinalIgnoreCase)) { found.Add(id); continue; }
                    if (type.Equals("chat", StringComparison.OrdinalIgnoreCase)) continue;
                    // 清单已声明 decision 的直接采信；声明 chat 但名字像决策模型（路由器清单可能标错）仍先探
                    if (known.TryGetValue(id, out string kind) && kind == "decision") { found.Add(id); continue; }
                    if (ModelKinds.IsDecisionName(id)) { suspects.Add(id); continue; }
                    if (known.ContainsKey(id)) continue;   // 清单已声明 chat，不用探测
                    others.Add(id);
                }

                // 名字疑似的最先探；其余未知模型只在模型很少的提供商逐个探，避免一次几十上百个付费请求。
                // shortcut: 大目录里的非疑似决策模型靠手动类型标记，等 /models 报类型再自动识别。
                var candidates = suspects;
                if (others.Count <= ProbeLimit) candidates.AddRange(others);
                foreach (string id in candidates.OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
                {
                    if (found.Contains(id)) continue;
                    switch (await ProbeAsync(provider, id))
                    {
                        case ProbeKind.Decision:
                            found.Add(id);
                            SetType(settings, id, provider.Name, "decision");
                            changed = true;
                            break;
                        case ProbeKind.Chat:
                            SetType(settings, id, provider.Name, "chat");
                            changed = true;
                            break;
                        case ProbeKind.NoEndpoint:
                            AppLog.Warn($"决策模型探测：{provider.Name} 没有 /systemone 端点，跳过该提供商的其余模型（{id}）");
                            goto nextProvider;
                    }
                }
            nextProvider:;
            }

            settings.DecisionModels ??= [];
            foreach (string id in found)
                if (!settings.DecisionModels.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    settings.DecisionModels.Add(id);
                    changed = true;
                }

            // 已登记的条目若已不在任何提供商/目录里（改过提供商配置、模型下架），从候选里剪掉：
            // 死条目会让下拉看起来「有登记却选不到」。只剪这份 id 清单，用户的 ModelProps 覆盖保留
            // （模型重新加回来时还能用）。拿不到任何可用模型（配置刚清空）时不剪，免得清光。
            var available = ModelChoices.Build(settings, onlyFree: false)
                .Select(m => DecisionModels.BareId(m.Id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (available.Count > 0)
            {
                int pruned = settings.DecisionModels.RemoveAll(id =>
                    !available.Contains(DecisionModels.BareId((id ?? "").Trim())));
                if (pruned > 0)
                {
                    AppLog.Warn($"决策模型清单剪掉 {pruned} 条已不可用的登记");
                    changed = true;
                }
            }
            if (changed && AllowPersist?.Invoke() != false) Persist(settings, propsBefore, decisionBefore);
        }

        /// <summary>探测结果只写成 ModelProps 键级 / DecisionModels 集合补丁，不整对象保存。</summary>
        private static void Persist(AppSettings settings, string propsBefore, List<string> decisionBefore)
        {
            try
            {
                var patch = new SettingsPatch();
                var current = settings.ModelProps ?? [];
                var before = new Dictionary<string, ModelProps>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, ModelProps>>(propsBefore) ?? [])
                    before[pair.Key] = pair.Value;
                foreach (var pair in current)
                    if (!before.TryGetValue(pair.Key, out var old)
                        || JsonSerializer.Serialize(old) != JsonSerializer.Serialize(pair.Value))
                        patch.SetKeyed("ModelProps", pair.Key, pair.Value ?? new ModelProps());
                foreach (string key in before.Keys)
                    if (!current.ContainsKey(key)) patch.RemoveKeyed("ModelProps", key);
                if (!decisionBefore.SequenceEqual(settings.DecisionModels ?? [], StringComparer.OrdinalIgnoreCase))
                    patch.ReplaceCollection("DecisionModels", settings.DecisionModels ?? []);
                if (patch.IsEmpty) return;
                var result = SettingsMan.Update(SettingsScope.Global, patch);
                if (!result.Ok) AppLog.Warn("保存决策模型探测结果失败：" + result.Error);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存决策模型探测结果失败：" + ex.Message);
            }
        }

        private static void SetType(AppSettings settings, string id, string providerName, string type)
        {
            settings.ModelProps ??= new Dictionary<string, ModelProps>(StringComparer.OrdinalIgnoreCase);
            string key = settings.PropsKey(id, providerName);
            var props = settings.PropsFor(key);
            if (props == null)
            {
                props = new ModelProps();
                settings.ModelProps[key] = props;
            }
            props.Type = type;
        }

        /// <summary>清单接口：返回 (id, 输出模态推出的类型)；拿不到清单返回 null。</summary>
        private static async Task<List<(string Id, string Kind)>> ListAsync(string baseUrl, string key)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/models");
                if (!string.IsNullOrWhiteSpace(key))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var cts = new CancellationTokenSource(ProbeTimeout);
                using var response = await Http.SendAsync(request, cts.Token);
                if (!response.IsSuccessStatusCode) return null;
                string body = await response.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    return null;

                var models = new List<(string, string)>();
                foreach (var item in data.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : null;
                    string kind = string.IsNullOrWhiteSpace(id) ? null : ModelKinds.Read(item);
                    if (kind != null) models.Add((id.Trim(), kind));
                }
                return models;
            }
            catch
            {
                return null;
            }
        }

        private enum ProbeKind { Decision, Chat, Inconclusive, NoEndpoint }

        /// <summary>
        /// 打一次最小的 /systemone choice 请求判断模型是不是决策模型。
        /// 200 且有 answers.*.choice = 是；404/405 = 提供商没有这个端点；
        /// 400/422 = 该模型不接受 System One 请求；其余（鉴权、限流、超时）不下结论。
        /// </summary>
        private static async Task<ProbeKind> ProbeAsync(ProviderConfig provider, string model)
        {
            string baseUrl = provider.BaseUrl?.Trim()?.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(baseUrl)) return ProbeKind.Inconclusive;

            var questions = new Dictionary<string, object>
            {
                ["probe"] = new
                {
                    type = "choice",
                    instructions = "这条 state 是否在描述一次连通性探测？",
                    criteria = new Dictionary<string, string> { ["yes"] = "是", ["no"] = "否" }
                }
            };

            try
            {
                using var cts = new CancellationTokenSource(ProbeTimeout);
                var reply = await PostAsync(baseUrl + "/systemone", AppSettings.ResolveKey(provider), model,
                    questions, "OpenLoop 决策引擎连通性探测。", cts.Token);

                if (reply.Ok)
                {
                    using var doc = JsonDocument.Parse(reply.Body);
                    if (doc.RootElement.TryGetProperty("answers", out var answers) && answers.ValueKind == JsonValueKind.Object)
                        foreach (var item in answers.EnumerateObject())
                            if (item.Value.ValueKind == JsonValueKind.Object
                                && item.Value.TryGetProperty("choice", out var choice)
                                && choice.ValueKind == JsonValueKind.String)
                                return ProbeKind.Decision;
                    return ProbeKind.Inconclusive;
                }

                int code = reply.Code;
                if (code is 404 or 405) return ProbeKind.NoEndpoint;
                // 400/422 = 该模型不接受 System One 请求（有的提供商返回空 body），明确不是决策模型
                if (code is 400 or 422) return ProbeKind.Chat;
                return ProbeKind.Inconclusive;
            }
            catch
            {
                return ProbeKind.Inconclusive;
            }
        }

        /// <summary>一次决策调用的结果。</summary>
        public sealed record DecisionAnswer(string Choice, double? Confidence, IReadOnlyDictionary<string, double> Probabilities);

        /// <summary>
        /// System One 的 choice 选项名不能为空（远端对空 option name 直接 400「option names must be non-empty」）：
        /// 调用前先在本机拦下并给出可定位的错误，免得每条都打一遍注定失败的请求。
        /// 选项名都非空时原样返回。
        /// </summary>
        internal static IReadOnlyDictionary<string, string> ValidateCriteria(IReadOnlyDictionary<string, string> criteria)
        {
            if (criteria == null) return null;
            foreach (string name in criteria.Keys)
                if (string.IsNullOrWhiteSpace(name))
                    throw new InvalidOperationException("决策问题的选项名不能为空（System One 要求非空 option name）");
            return criteria;
        }

        /// <summary>
        /// 决策分诊：把一条 finding 当一个 state，问它该归哪一类（默认 choice：harness / source / unknown）。
        /// criteria 可换一套可选值（回归核验分类用 manual / puppet）。
        /// 返回 null = 该模型/端点不支持决策调用（调用方回落文本模型）。
        /// </summary>
        public static async Task<DecisionAnswer> AskAsync(AppSettings settings, string model, string state,
            string instructions, CancellationToken ct = default,
            IReadOnlyDictionary<string, string> criteria = null,
            TimeSpan? timeout = null)
        {
            criteria = ValidateCriteria(criteria);
            TimeSpan limit = timeout ?? AskTimeout;
            var (baseUrl, key) = settings.EndpointFor(model);
            string endpoint = baseUrl?.Trim()?.TrimEnd('/') + "/systemone";
            // 同一模型登记在多个提供商时模型 id 带 @提供商（如 d3@AMD），上游端点只认裸 id，发出前剥掉
            string payloadModel = settings.BareModel(model);
            var questions = new Dictionary<string, object>
            {
                ["triage"] = new
                {
                    type = "choice",
                    instructions,
                    criteria = criteria ?? new Dictionary<string, string>
                    {
                        ["harness"] = "问题出在工作区可演进参数（提示词/技能/规则/限制/护栏），改配置能修",
                        ["source"] = "问题出在源码（Core/Service/A/I/壳/组件）的缺陷或设计，要改代码",
                        ["unknown"] = "现有信息不足以判断"
                    }
                }
            };

            try
            {
                // 决策调用自带超时（推理模型可能慢，但不该无限等）：与调用方的取消令牌合并，
                // 超时/取消都抛 OperationCanceledException，由调用方按「这条无响应」记账。
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(limit);
                var reply = await PostAsync(endpoint, key, payloadModel, questions, state, cts.Token);
                if (!reply.Ok)
                    throw new InvalidOperationException($"决策接口返回 {reply.Code}：{Trim(reply.Body)}");

                using var doc = JsonDocument.Parse(reply.Body);
                if (!doc.RootElement.TryGetProperty("answers", out var answers)
                    || !answers.TryGetProperty("triage", out var triage))
                    throw new InvalidOperationException("决策接口响应缺少 answers.triage：" + Trim(reply.Body));

                string choice = triage.TryGetProperty("choice", out var choiceEl) ? choiceEl.GetString() : null;
                double? confidence = triage.TryGetProperty("confidence", out var confEl)
                    && confEl.ValueKind == JsonValueKind.Number && confEl.TryGetDouble(out double c) ? c : null;
                var probabilities = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (triage.TryGetProperty("probabilities", out var probs) && probs.ValueKind == JsonValueKind.Object)
                    foreach (var pair in probs.EnumerateObject())
                        if (pair.Value.ValueKind == JsonValueKind.Number && pair.Value.TryGetDouble(out double p))
                            probabilities[pair.Name] = p;

                if (string.IsNullOrWhiteSpace(choice))
                    throw new InvalidOperationException("决策接口没有返回 choice：" + Trim(reply.Body));
                return new DecisionAnswer(choice.Trim(), confidence, probabilities);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"决策模型 {limit.TotalSeconds:0} 秒无响应");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                throw;   // 调用方接住后回落文本模型并写明原因
            }
        }

        /// <summary>
        /// System One 的 state 按规范可以是字符串或 JSON，但各家实现只落其中一部分：
        /// Jev 原生与 Dcision 部署都接受对象，Dcision 的 object 状态还要求必须是对象
        /// （100MillionSeek 的网关对字符串直接 400「state must be an object」），部分老实现反过来只认字符串。
        /// 先按上次学到的形态发，被明确按形态拒掉就换另一种重发一次并记住能过的形态——
        /// 一次筛选连打上百条，不记住会每条都先打一次失败请求（免费网关还有每分钟请求数上限）。
        /// </summary>
        private static async Task<Reply> PostAsync(string endpoint, string key, string model,
            Dictionary<string, object> questions, string state, CancellationToken ct)
        {
            string shapeKey = endpoint + "|" + model;
            bool asObject = !StateShapes.TryGetValue(shapeKey, out bool learnedObject) || learnedObject;
            var first = await PostOnceAsync(endpoint, key, model, questions,
                asObject ? new { text = state } : state, ct);
            if (!OtherShapeMightWork(first.Code, first.Body, asObject)) return ShapeTagged(first, asObject);

            var second = await PostOnceAsync(endpoint, key, model, questions,
                asObject ? state : new { text = state }, ct);
            if (second.Ok) StateShapes[shapeKey] = !asObject;
            return ShapeTagged(second, !asObject);
        }

        /// <summary>端点已确认接受的 state 形态（true = 发 {"text": ...} 对象）；没记录就按对象发。</summary>
        private static readonly ConcurrentDictionary<string, bool> StateShapes = new();

        /// <summary>
        /// 400/422 且错误指到 state 形态（点名另一种形态，或空 body 语义不明）才换形态重发；
        /// 与 state 无关的 400（字段校验、问题形态）不重试。
        /// </summary>
        internal static bool OtherShapeMightWork(int code, string body, bool sentObject)
            => code is 400 or 422
               && (string.IsNullOrEmpty(body)
                   || (body.Contains("state", StringComparison.OrdinalIgnoreCase)
                       && body.Contains(sentObject ? "string" : "object", StringComparison.OrdinalIgnoreCase)));

        /// <summary>失败信息标出发的是哪种形态：同样的 400 看起来矛盾的往往是形态问题。</summary>
        private static Reply ShapeTagged(Reply reply, bool asObject)
            => reply.Ok ? reply : reply with { Body = $"[state={(asObject ? "object" : "text")}] {reply.Body}" };

        private static async Task<Reply> PostOnceAsync(string endpoint, string key, string model,
            Dictionary<string, object> questions, object state, CancellationToken ct)
        {
            var payload = new { model, state, questions };
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(key))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await Http.SendAsync(request, ct);
            return new Reply((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }

        /// <summary>一次 System One 往返：响应体已读完，响应已释放。</summary>
        private sealed record Reply(int Code, string Body)
        {
            public bool Ok => Code is >= 200 and < 300;
        }

        private static string Trim(string text)
            => string.IsNullOrEmpty(text) ? "" : (text.Length <= 200 ? text : text[..200] + "…");
    }
}
