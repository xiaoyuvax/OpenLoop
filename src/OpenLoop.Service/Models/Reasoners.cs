using OpenLoop.Core.Acp;
using OpenLoop.Core.OpenCode;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Config;
using OpenLoop.Service.Plugins;

namespace OpenLoop.Service.Models
{
    /// <summary>按模型 id 选择通道：插件贡献 → opencode/* → 其余 OpenAI 兼容接口。</summary>
    public static class Reasoners
    {
        /// <param name="keepTools">null = 默认（免费模型保留工具表过上游门禁）；false = 一次性短问答（标题等）不保留。</param>
        public static IReasoner Create(AppSettings settings, string model, string effort, string workspace = null,
            ApprovalHandler approve = null, bool? keepTools = null)
        {
            if (DshAcpHub.IsAcp(settings, model))
                return DshAcpHub.Reasoner(settings, model, workspace);

            if (model != null && model.StartsWith(OpenCodeModelId.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                OpenCodeHub.EnsureFresh();
                string scope = string.IsNullOrWhiteSpace(workspace) ? settings.Workspace : workspace;
                int perMinute = settings.CallsPerMinuteFor(model);
                // 「禁用原生Shell」关掉时连原生工具表一起保留（否则 shell 工具根本不进模型），
                // 但一次性短问答（keepTools=false，标题之类）仍不保留。
                bool allowShell = !settings.DisableNativeShell;
                bool freeModel = OpenCodeHub.IsFree(model);
                if (OpenCodeHub.Resolve(model) is { } reference)
                    return new OpenCodeReasoner(OpenCodeHub.RequireClient(), reference, scope, approve,
                        keepTools: keepTools ?? (freeModel || allowShell),
                        allowNativeShell: allowShell, free: freeModel)
                    {
                        CallsPerMinute = perMinute,
                        ContextLimit = ModelCatalog.ContextLimit(model, settings)
                    };

                // 目录还没加载好：首轮等就绪再调用，别把 opencode/* 的请求发到别的端点去换一个「模型不存在」。
                string pendingId = model.Trim();
                return new OpenCodeReasoner(ct => OpenCodeHub.WaitModelAsync(pendingId, ct), pendingId, scope,
                    approve, () => keepTools ?? (OpenCodeHub.IsFree(pendingId) || allowShell),
                    allowNativeShell: allowShell, free: freeModel, isFreeNow: () => OpenCodeHub.IsFree(pendingId))
                {
                    CallsPerMinute = perMinute,
                    ContextLimit = ModelCatalog.ContextLimit(model, settings)
                };
            }

            string pluginWorkspace = string.IsNullOrWhiteSpace(workspace) ? settings.Workspace : workspace;
            int callsPerMinute = settings.CallsPerMinuteFor(model);

            // 先走静态归属（前缀 / 清单声明 / 已缓存目录）：不发 HTTP、不起服务。
            // 无前缀、只能靠 modelsUrl 发现的插件模型才退回同步发现；已登记在设置里的模型
            // 直接归提供商，不去探插件目录（否则每次建 reasoner 都会等一遍连不上的 modelsUrl，F-e605270c）。
            bool resolved = PluginCatalog.TryDeclaredProvider(pluginWorkspace, model, out var provider,
                resolveEndpoint: true);
            if (string.IsNullOrWhiteSpace(provider?.BaseUrl))
            {
                // 地址还空着（服务型插件 auto 端点、后台预热没起好）或没命中：已登记在设置/OpenCode 的模型
                // 直接走它们，不再探插件目录；只有真正没归属的才允许同步发现（会等 modelsUrl / 起服务）。
                bool registered = settings.ProviderFor(model) != null || OpenCodeHub.IsModel(model);
                resolved = !registered && PluginCatalog.TryProvider(pluginWorkspace, model, out provider);
            }

            if (resolved)
                return new OpenAiCompatibleReasoner(
                    provider.BaseUrl, provider.WireModel(model), provider.ResolveKey(), effort)
                {
                    CallsPerMinute = callsPerMinute,
                    RateKey = model
                };

            var (baseUrl, apiKey) = settings.EndpointFor(model);
            return new OpenAiCompatibleReasoner(baseUrl, settings.BareModel(model), apiKey, effort)
            {
                CallsPerMinute = callsPerMinute,
                // 限流按「模型 + 提供商」分桶：同一模型换到另一个账号/中转时不该继续吃前一个的配额
                RateKey = model
            };
        }

    }
}
