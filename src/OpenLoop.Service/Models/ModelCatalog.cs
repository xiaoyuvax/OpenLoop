using OpenLoop.Service.Config;

namespace OpenLoop.Service.Models
{
    /// <summary>进程内模型目录。启动时刷新一次，所有会话共享。</summary>
    public static class ModelCatalog
    {
        private static readonly List<ModelInfo> Items = new();

        public static event Action Changed;

        public static IReadOnlyList<ModelInfo> All => Items;

        public static void Set(IEnumerable<ModelInfo> models)
        {
            Items.Clear();
            Items.AddRange(models);
            Changed?.Invoke();
        }

        /// <summary>
        /// 上下文上限，优先级：设置里的逐模型覆盖 → 清单声明的窗口（想整家放宽时用）
        /// → 服务商在 /models 报的窗口 → 目录/OpenCode 报的值 → 内置表 → 保守默认值。
        /// </summary>
        public static int ContextLimit(string model, AppSettings settings = null)
        {
            string full = model?.Trim() ?? "";
            string id = settings?.BareModel(full)?.Trim() ?? full;
            if (string.IsNullOrEmpty(id)) return Core.Agent.AgentContext.DefaultContextLimit;

            int limit = Declared(full, id, settings);
            // 上游实际收得下的量只有挂过一次才知道（见 OpenCodeStallBudget）；学到的更小就按学到的压。
            int learned = Core.OpenCode.OpenCodeStallBudget.Limit(id);
            return learned > 0 && learned < limit ? learned : limit;
        }

        private static int Declared(string fullId, string id, AppSettings settings)
        {
            // 逐模型覆盖按「完整 id」查：同一模型登记在多个提供商时（AMD/AMD2/AMD3），
            // 覆盖键是 裸名@提供商，会话模型 id 也带同后缀，两者对得上；剥掉后缀就串台了。
            int overridden = settings?.PropsFor(fullId)?.ContextLimit ?? 0;
            if (overridden > 0) return overridden;

            int declared = ModelWindows.DeclaredLimit(id);
            if (declared > 0) return declared;

            int reported = ModelWindows.ReportedLimit(id);
            if (reported > 0) return reported;

            var known = Exact(id) ?? Leaf(id);
            if (known?.ContextLength > 0) return known.ContextLength;

            int builtin = KnownContext.Lookup(id);
            return builtin > 0 ? builtin : Core.Agent.AgentContext.DefaultContextLimit;
        }

        /// <summary>
        /// 新会话的默认模型：最近用过的第一条，其次设置里上次选的，最后才是列表第一条。
        /// available 非空时只在其中挑（界面已按免费/提供商过滤后的可见模型）。
        /// </summary>
        public static string DefaultModel(AppSettings settings, IEnumerable<string> available = null)
        {
            var ids = available?.Where(id => !string.IsNullOrWhiteSpace(id)).ToList();

            foreach (string recent in settings?.RecentModels ?? [])
            {
                string id = recent?.Trim();
                if (string.IsNullOrEmpty(id)) continue;
                if (ids == null) return id;
                if (ids.Contains(id, StringComparer.OrdinalIgnoreCase)) return id;
            }

            string saved = settings?.Model?.Trim();
            if (!string.IsNullOrEmpty(saved) && (ids == null || ids.Contains(saved, StringComparer.OrdinalIgnoreCase)))
                return saved;

            return ids is { Count: > 0 } ? ids[0] : "";
        }

        private static ModelInfo Exact(string id)
            => Items.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
               ?? OpenCodeHub.Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 服务商可能只给不带厂商前缀的 id（TeamRouter 的 glm-5.3-flash 在目录里是 z-ai/glm-5.3-flash），
        /// 精确匹配不到时按最后一段再找一次；名字下有多条不同来源就不猜，免得串台。
        /// </summary>
        private static ModelInfo Leaf(string id)
            => UniqueLeaf(Items, id) ?? UniqueLeaf(OpenCodeHub.Models, id);

        private static ModelInfo UniqueLeaf(IReadOnlyList<ModelInfo> models, string id)
        {
            string leaf = id[(id.LastIndexOf('/') + 1)..];
            if (leaf.Length == 0) return null;
            ModelInfo found = null;
            foreach (var model in models)
            {
                string candidate = model?.Id;
                if (string.IsNullOrEmpty(candidate)) continue;
                int slash = candidate.LastIndexOf('/');
                if (slash < 0
                    || !string.Equals(candidate[(slash + 1)..], leaf, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (found != null) return null;
                found = model;
            }
            return found;
        }
    }
}
