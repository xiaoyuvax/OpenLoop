using OpenLoop.Core.OpenCode;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;

namespace OpenLoop.Service.Models
{
    /// <summary>本机 OpenCode v2 服务的单例门面：探活、模型目录、按需客户端。</summary>
    public static class OpenCodeHub
    {
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly ProviderConfig UiProviderConfig = new() { Name = "OpenCode", Kind = "opencode" };
        private static OpenCodeEndpoint _endpoint;
        private static IReadOnlyList<ModelInfo> _models = [];
        private static Dictionary<string, OpenCodeModelRef> _byId = new(StringComparer.OrdinalIgnoreCase);

        public static OpenCodeStatus Status => _endpoint?.Status ?? OpenCodeStatus.Absent;
        public static string Url => _endpoint?.Url ?? "";
        public static string Detail => _endpoint?.Detail ?? "";

        /// <summary>实际端点来源（手动配置或 service.json 路径）；还没探测过时给默认 service.json。</summary>
        public static string Source => string.IsNullOrWhiteSpace(_endpoint?.Source) ? OpenCodeEndpoint.ServiceFile : _endpoint.Source;

        public static IReadOnlyList<ModelInfo> Models => _models;

        /// <summary>就绪后出现在提供商下拉里的虚拟提供商；未就绪时为 null。</summary>
        public static ProviderConfig UiProvider => _endpoint is { IsReady: true } ? UiProviderConfig : null;

        public static IEnumerable<ProviderConfig> Providers => UiProvider is null ? [] : [UiProvider];

        public static event Action Changed;

        public static bool IsModel(string model)
            => !string.IsNullOrWhiteSpace(model) && _byId.ContainsKey(model.Trim());

        /// <summary>免费模型走 OpenCode Zen 的门禁更严，调用方据此保留原生工具表。</summary>
        public static bool IsFree(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            string id = model.Trim();
            var known = _models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            bool byName = IsFreeByName(id);
            // 目录命中但标非免费也回落按名兜底：目录可能过期/服务刚换清单，
            // 只信目录会让额度耗尽时 IsFree 静默 false、自愈什么都不做也不留痕（F-d783fb61）。
            bool result = known is { IsFree: true } ? true : byName;
            AppLog.Info($"OpenCode 免费判定：id={id} 目录命中={known != null} "
                        + $"known.IsFree={(known == null ? "(无)" : known.IsFree.ToString())} 按名兜底={byName} 最终={result}");
            return result;
        }

        /// <summary>
        /// 目录里查不到这个模型时（目录没加载好、opencode 刚重启、模型新加）按 id 兜底：
        /// modelID 里写 free 才算免费，与 <c>PricedFree</c> 的命名兜底同一口径。
        /// 少了这条，额度耗尽时 IsFree 落空，自愈什么都不做也不留痕（2026-12-06：会话全程没日志）。
        /// </summary>
        public static bool IsFreeByName(string model)
        {
            string id = (model ?? "").Trim();
            if (!id.StartsWith(OpenCodeModelId.Prefix, StringComparison.OrdinalIgnoreCase)) return false;
            id = id[OpenCodeModelId.Prefix.Length..];
            int at = id.LastIndexOf('@');
            if (at > 0) id = id[..at];
            return id.Contains("free", StringComparison.OrdinalIgnoreCase);
        }

        public static OpenCodeModelRef? Resolve(string model)
            => !string.IsNullOrWhiteSpace(model) && _byId.TryGetValue(model.Trim(), out var reference)
                ? reference
                : null;

        public static OpenCodeClient TryClient()
            => _endpoint is { IsReady: true } endpoint ? endpoint.CreateClient() : null;

        private static DateTimeOffset _nextRetry = DateTimeOffset.MinValue;

        /// <summary>
        /// A/I 是无人刷新模型目录的进程（只有壳会定时刷新）：解析 opencode/* 之前按需触发一次后台刷新，
        /// 不阻塞调用线程（此前的同步等待在服务半死时会拖住调用方几十秒）。
        /// 失败后 30 秒内不再重试；刷新完成走 <see cref="Changed"/> 事件，调用方下次进来即命中就绪缓存。
        /// </summary>
        public static void EnsureFresh()
        {
            if (_endpoint is { IsReady: true }) return;
            if (DateTimeOffset.Now < _nextRetry) return;
            _nextRetry = DateTimeOffset.Now.AddSeconds(30);
            _ = Task.Run(async () => await RefreshAsync());
        }

        /// <summary>
        /// opencode/* 在目录还没加载好时（A/I 刚起、opencode 刚重启）用它等就绪：异步轮询探活，不占线程、
        /// 不判失败。端点就绪但模型不在缓存里时先强刷目录再判——opencode 服务重启会换模型清单，
        /// Ready 状态下 EnsureFresh 不会刷新（见上），只有这里能追上。刷新几次仍没有才报错。
        /// </summary>
        public static async Task<(OpenCodeClient Client, OpenCodeModelRef Model)> WaitModelAsync(
            string model, CancellationToken ct = default)
        {
            string id = (model ?? "").Trim();
            int missedRefreshes = 0;
            while (true)
            {
                EnsureFresh();
                if (_endpoint is { IsReady: true })
                {
                    if (_byId.TryGetValue(id, out var reference)) return (_endpoint.CreateClient(), reference);
                    if (missedRefreshes++ < 3)
                    {
                        await RefreshAsync(ct);
                        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                        continue;
                    }
                    throw new InvalidOperationException($"OpenCode 没有提供这个模型：{id}");
                }
                if (_endpoint is { Status: OpenCodeStatus.Absent })
                    throw new InvalidOperationException("OpenCode 服务没在运行（没有 service.json，或设置里的「OpenCode 兼容端点」没配对），先启动 opencode"
                        + (string.IsNullOrWhiteSpace(_endpoint.Detail) ? "" : $"：{_endpoint.Detail}"));
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }

        public static OpenCodeClient RequireClient()
        {
            var client = TryClient();
            if (client != null) return client;

            string detail = _endpoint?.Detail;
            throw new InvalidOperationException(
                $"OpenCode 服务未就绪：{Status}" + (string.IsNullOrWhiteSpace(detail) ? "" : $"（{detail}）"));
        }

        public static async Task RefreshAsync(CancellationToken ct = default)
        {
            if (!await Gate.WaitAsync(0, ct)) return;
            try
            {
                var previous = _endpoint;
                var settings = AppSettings.Load();
                var discovery = new OpenCodeDiscovery
                {
                    Url = settings.OpenCodeUrl ?? "",
                    Password = AppSettings.Unprotect(settings.OpenCodePasswordProtected),
                    FilePath = settings.OpenCodeDiscoveryFile ?? ""
                };
                var endpoint = await OpenCodeEndpoint.DiscoverAsync(discovery, ct);

                if (endpoint.IsReady)
                {
                    try
                    {
                        var catalogue = await LoadCatalogueAsync(endpoint, ct);
                        // 目录为空视为「服务还在初始化/半死」：不更新为 Ready，保留旧状态，
                        // 让 EnsureFresh 还能重试；否则 opencode 刚重启时 /api/model 空 data
                        // 会把 Ready + 空目录的假就绪写死，之后再也不重刷，模型下拉永远空。
                        if (catalogue.Models.Count == 0)
                        {
                            AppLog.Warn("OpenCode 模型目录为空（服务可能仍在启动），保持未就绪");
                        }
                        else
                        {
                            _models = catalogue.Models;
                            _byId = catalogue.ById;
                            UiProviderConfig.BaseUrl = endpoint.Url;
                            UiProviderConfig.Models = catalogue.Models.Select(m => m.Id).ToList();
                            _endpoint = endpoint;
                            if (previous?.Status != endpoint.Status)
                                AppLog.Info($"OpenCode 服务：{endpoint.Status} {endpoint.Url}");
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("OpenCode 模型目录刷新失败：" + ex.Message);
                    }
                }
                else
                {
                    _models = [];
                    _byId = new Dictionary<string, OpenCodeModelRef>(StringComparer.OrdinalIgnoreCase);
                    UiProviderConfig.Models = [];
                    _endpoint = endpoint;
                    if (previous?.Status != endpoint.Status)
                        AppLog.Info($"OpenCode 服务：{endpoint.Status} {endpoint.Url}");
                }

                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                AppLog.Warn("OpenCode 探活失败：" + ex.Message);
            }
            finally
            {
                Gate.Release();
            }
        }

        private static async Task<(IReadOnlyList<ModelInfo> Models, Dictionary<string, OpenCodeModelRef> ById)>
            LoadCatalogueAsync(OpenCodeEndpoint endpoint, CancellationToken ct)
        {
            using var client = endpoint.CreateClient();
            // 共享 HttpClient 超时是 30 分钟（单次调用没有总时限）：目录刷新只是本机接口，卡住 20 秒就
            // 放掉刷新闸门，下轮 EnsureFresh 还能重试，不会因为一次半死的服务长期占着不刷新。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var models = await client.ListModelsAsync(timeout.Token);
            var byId = new Dictionary<string, OpenCodeModelRef>(StringComparer.OrdinalIgnoreCase);
            var infos = new List<ModelInfo>();
            foreach (var model in models)
            {
                string id = OpenCodeModelId.Format(model.Ref);
                if (!byId.TryAdd(id, model.Ref)) continue;
                infos.Add(new ModelInfo
                {
                    Id = id,
                    Name = $"{model.Name} ({model.Ref.ProviderID})",
                    ContextLength = model.Context > int.MaxValue ? int.MaxValue : (int)model.Context,
                    IsFree = model.IsFree,
                    SupportsTools = model.SupportsTools
                });
            }
            return (infos, byId);
        }
    }
}
