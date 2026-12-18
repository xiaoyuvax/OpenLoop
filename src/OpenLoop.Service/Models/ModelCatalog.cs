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
        /// → 服务商在 /models 报的窗口 → 目录/OpenCode 报的值 → 内置表 → 默认值（1M）。
        /// 都查不到时不再保守取 32K：按 1M 起跑，撞上限后由错误文案学回来（见 LearnedContextLimit）；
        /// 显式选了逐模型覆盖就以它为准，学到/挂住的猜测只在「自动」档位生效。
        ///
        /// 挂住学到的上限（StallBudget）只在「明显低于声明窗口」时才当窗口用：
        /// <see cref="Core.OpenCode.OpenCodeStallBudget.StallFloorRatio"/> 以下才认，避免一次额度/排队挂住
        /// （或旧版本进程写下的腰斩值）把整条模型窗口永久压到一半、之后每轮都触发压缩。
        /// </summary>
        public static int ContextLimit(string model, AppSettings settings = null)
        {
            string full = model?.Trim() ?? "";
            string id = settings?.BareModel(full)?.Trim() ?? full;
            if (string.IsNullOrEmpty(id)) return Core.Agent.AgentContext.DefaultContextLimit;

            // 用户在详情页显式选的窗口优先：错误文案学到的值只是猜测，
            // 不能悄悄改掉下拉里的档位（否则下拉会显示一个不在列表里的数，每轮还跟着变）。
            int overridden = OverriddenLimit(full, settings);
            int declared = Declared(id);
            int limit = overridden > 0 ? overridden : declared;
            // 上游实际压过/挂过（StallBudget）是事实，不是猜测：显式窗口只是所选档位，生效窗口仍被它收紧；
            // 报错文案学到的上限（LearnedContextLimit）只在「自动」档位生效。
            // 两条键都查：OpenCode 记的是完整 id，OpenAI 兼容通道记的是裸模型名
            int stalled = Core.OpenCode.OpenCodeStallBudget.Limit(full);
            if (!string.Equals(id, full, StringComparison.OrdinalIgnoreCase))
            {
                int bareStalled = Core.OpenCode.OpenCodeStallBudget.Limit(id);
                if (bareStalled > 0) stalled = stalled > 0 ? Math.Min(stalled, bareStalled) : bareStalled;
            }
            // 没到实际生效窗口（覆盖优先，否则清单声明）的明显下限：不当窗口用
            // （挂住多半不是规模问题，见 OpenCodeStallBudget.Learn）。相对生效窗口判断，
            // 否则一次显式选了小窗口的覆盖会被清单的大声明窗口误判成「远低于声明」而清掉。
            if (stalled > 0 && limit > 0
                && stalled < limit * Core.OpenCode.OpenCodeStallBudget.StallFloorRatio)
                stalled = 0;
            if (stalled > 0 && stalled < limit) limit = stalled;
            if (overridden > 0) return limit;

            int learned = Core.Agent.LearnedContextLimit.Limit(full);
            return learned > 0 && learned < limit ? learned : limit;
        }

        /// <summary>
        /// 设置里为这个模型显式选的窗口；没选（自动档）返回 0。
        /// 按「完整 id」查：同一模型登记在多个提供商时（AMD/AMD2/AMD3），
        /// 覆盖键是 裸名@提供商，会话模型 id 也带同后缀，两者对得上；剥掉后缀就串台了。
        /// 但用户手填的覆盖也常只差一个 -free：完整 id 查不到时按「同一个模型」再找一次，
        /// 免得多挂一个变体就得重配一遍（有歧义时仍然只认精确键）。
        /// </summary>
        public static int OverriddenLimit(string model, AppSettings settings)
        {
            string full = model?.Trim() ?? "";
            if (full.Length == 0 || settings == null) return 0;
            int overridden = settings.PropsFor(full)?.ContextLimit ?? 0;
            return overridden > 0 ? overridden : EquivalentOverride(full, settings);
        }

        private static int Declared(string id)
        {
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
        /// 逐模型覆盖的「同一模型」兜底：只差变体后缀（-free / :batch）的键算同一个模型。
        /// 只认同一个提供商后缀的条目（不带后缀的条目也认），不同提供商的窗口不互相借用；
        /// 命中多条时取最小窗口（宁可提前压，也不要拿着别家的大窗口去撞墙）。
        /// </summary>
        private static int EquivalentOverride(string fullId, AppSettings settings)
        {
            if (settings?.ModelProps is not { Count: > 0 } props) return 0;
            string suffix = ProviderSuffix(fullId);
            int found = 0;
            foreach (var pair in props)
            {
                int limit = pair.Value?.ContextLimit ?? 0;
                if (limit <= 0) continue;
                // 两边都带提供商时必须是同一家（不同家的同名模型窗口可能不一样，不互相借用）；
                // 目标是裸名时不认别家带后缀的条目（那是别家的独立配置），裸名键才算全局兜底。
                string owner = ProviderSuffix(pair.Key);
                if (owner.Length > 0 && (suffix.Length == 0
                        || !string.Equals(owner, suffix, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!ModelIdKey.Same(pair.Key, fullId)) continue;
                found = found == 0 ? limit : Math.Min(found, limit);
            }
            return found;
        }

        /// <summary>id 末尾的 @提供商（没有则为空串）。</summary>
        private static string ProviderSuffix(string id)
        {
            string key = (id ?? "").Trim();
            int at = key.LastIndexOf('@');
            return at > 0 && at < key.Length - 1 ? key[(at + 1)..] : "";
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
        /// 最后一段也只差变体后缀（-free / :batch）时按 <see cref="ModelIdKey"/> 再找一次：
        /// 各家报价的窗口一致才算数，不一致就不猜。
        /// </summary>
        private static ModelInfo Leaf(string id)
            => UniqueLeaf(Items, id) ?? UniqueLeaf(OpenCodeHub.Models, id)
               ?? CanonicalLeaf(Items, id) ?? CanonicalLeaf(OpenCodeHub.Models, id);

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

        /// <summary>
        /// 只差变体后缀的同名模型：所有命中的窗口一致才采用（多数变体只是同一模型的免费/批处理入口），
        /// 窗口不一致说明它们真的是不同规格，宁可留空回退默认值。
        /// </summary>
        private static ModelInfo CanonicalLeaf(IReadOnlyList<ModelInfo> models, string id)
        {
            string key = ModelIdKey.Canonical(id[(id.LastIndexOf('/') + 1)..]);
            if (key.Length == 0) return null;

            ModelInfo found = null;
            int context = 0;
            foreach (var model in models)
            {
                string candidate = model?.Id;
                if (string.IsNullOrEmpty(candidate)) continue;
                if (!string.Equals(ModelIdKey.Canonical(candidate[(candidate.LastIndexOf('/') + 1)..]), key,
                        StringComparison.Ordinal))
                    continue;
                if (model.ContextLength <= 0) continue;
                if (found != null && model.ContextLength != context) return null;
                found = model;
                context = model.ContextLength;
            }
            return found;
        }
    }
}
