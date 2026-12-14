using OpenLoop.Core.Agent;
using OpenLoop.Service.Plugins;

namespace OpenLoop.App
{
    /// <summary>
    /// 把提供商里登记的模型与 OpenRouter 目录合并成下拉项。
    /// 免费判定：目录里有的按 pricing；目录里没有的，id 带 free 才算免费，其余默认收费。
    /// </summary>
    internal static class ModelChoices
    {
        public static List<ModelInfo> Build(AppSettings settings, bool onlyFree)
        {
            // OpenCode 目录还没加载好（opencode 刚重启、壳刚起）时按需触发一次后台刷新：下拉重建
            // 会再进来命中新目录，不用用户手动重启壳/重开页面。30 秒节流，刷新完成走 Changed 事件。
            if (OpenCodeHub.Models.Count == 0) OpenCodeHub.EnsureFresh();

            var catalog = ModelCatalog.All;
            var result = new List<ModelInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var providers = settings?.Providers ?? [];
            bool hasOpenRouter = providers.Any(p =>
                string.Equals(p.Kind, "openrouter", StringComparison.OrdinalIgnoreCase));

            // 同一模型登记在多个提供商（同一个模型名的另一个账号/中转）：下拉里一律带 @提供商，
            // 否则选中项与「第一个登记的提供商」绑死，切换提供商等于没切。
            var ownerCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var provider in providers)
                foreach (string raw in provider.Models ?? [])
                    if (!string.IsNullOrWhiteSpace(raw))
                        ownerCount[raw.Trim()] = ownerCount.GetValueOrDefault(raw.Trim()) + 1;

            foreach (var provider in providers)
            {
                foreach (string raw in provider.Models ?? [])
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string bare = raw.Trim();
                    string id = ownerCount[bare] > 1 ? bare + "@" + provider.Name : bare;
                    if (!seen.Add(id)) continue;
                    var known = catalog.FirstOrDefault(m => string.Equals(m.Id, bare, StringComparison.OrdinalIgnoreCase));
                    if (known != null)
                    {
                        if (!onlyFree || known.IsFree)
                            result.Add(string.Equals(known.Id, id, StringComparison.Ordinal) ? known : WithId(known, id));
                    }
                    else
                    {
                        // 目录里没有定价信息：只有名称/id 明确带 free 才算免费，其余默认收费。
                        bool free = LooksFree(bare);
                        if (!onlyFree || free)
                            result.Add(new ModelInfo { Id = id, Name = id, SupportsTools = true, IsFree = free });
                    }
                }
            }

            foreach (var model in OpenCodeHub.Models)
            {
                if (onlyFree && !model.IsFree) continue;
                if (seen.Add(model.Id)) result.Add(model);
            }

            if (settings != null)
            {
                foreach (string id in DshAcpHub.CachedModels(settings))
                {
                    if (onlyFree && !LooksFree(id)) continue;
                    if (seen.Add(id))
                        result.Add(new ModelInfo { Id = id, Name = id, SupportsTools = true, IsFree = LooksFree(id) });
                }
            }

            // shortcut: provider 贡献不声明价格，这里一律按免费列出来；要区分收费通道再加字段
            using (var plugins = PluginCatalog.Load(settings?.Workspace ?? ""))
            {
                foreach (string id in plugins.Models())
                    if (seen.Add(id))
                        result.Add(new ModelInfo { Id = id, Name = id, SupportsTools = true, IsFree = true });
            }

            if (hasOpenRouter || result.Count == 0)
            {
                foreach (var model in catalog)
                {
                    if (onlyFree && !model.IsFree) continue;
                    if (seen.Add(model.Id)) result.Add(model);
                }
            }

            return result
                .Where(m => settings == null || !settings.ModelDisabled(m.Id))
                .Where(m => !OpenLoop.Service.Media.MediaModels.IsImageModel(m.Id))
                .Select(m => Rename(m, settings))
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>只换 id，其余字段照抄目录项（ModelInfo 是 init-only，只能新建）。</summary>
        private static ModelInfo WithId(ModelInfo model, string id) => new()
        {
            Id = id,
            Name = model.Name,
            ContextLength = model.ContextLength,
            IsFree = model.IsFree,
            SupportsTools = model.SupportsTools
        };

        /// <summary>设置里配了显示名称就用它；否则沿用模型名。显示名必须带上 @提供商 后缀（如果有）。</summary>
        private static ModelInfo Rename(ModelInfo model, AppSettings settings)
        {
            string name = settings?.PropsFor(model.Id)?.Name;
            if (string.IsNullOrWhiteSpace(name)) name = model.Name ?? model.Id;
            string display = name.Trim();
            // 同一模型登记在多个提供商时 id 带 @提供商（见 Build）：显示名必须带上后缀，
            // 否则 AMD/AMD2/AMD3 几家同名模型在下拉里显示成同一个裸名、分不清端点
            // （即使显示名来自「这家自己的覆盖项」也要补，用户正是靠后缀区分三家）。
            // 只对「后缀是登记提供商名」的 id 补：opencode/x@opencode 的 @opencode 是完整 id 的一部分，
            // BareModel 不会剥它，补了反而给所有 opencode 模型都挂一个 @opencode。
            int at = model.Id.LastIndexOf('@');
            if (at > 0 && display.IndexOf('@') < 0
                && settings != null
                && !string.Equals(settings.BareModel(model.Id), model.Id, StringComparison.Ordinal))
                display += model.Id[at..];
            return new ModelInfo
            {
                Id = model.Id,
                Name = display,
                ContextLength = model.ContextLength,
                IsFree = model.IsFree,
                SupportsTools = model.SupportsTools
            };
        }

        /// <summary>每个提供商在下拉顶部最多列几个最近用过的模型。</summary>
        private const int RecentPerProvider = 3;

        private static readonly object Divider = new();

        /// <summary>最近用过的置顶（每个提供商最多 3 个）、隔一条线，下面才是全量列表。</summary>
        public static void Fill(AntdUI.Select select, IEnumerable<ModelInfo> models, AppSettings settings,
            ProviderConfig currentProvider)
        {
            var all = models as IList<ModelInfo> ?? models.ToList();
            var recent = Recent(all, settings);
            var recentIds = recent.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            select.DrawItem -= DrawDivider;
            select.DrawItem += DrawDivider;
            select.Items.Clear();
            foreach (var model in recent) select.Items.Add(Item(model, settings, currentProvider));
            if (recent.Count > 0 && recent.Count < all.Count)
                select.Items.Add(new AntdUI.SelectItem("") { Tag = Divider, Enable = false });
            foreach (var model in all.Where(m => !recentIds.Contains(m.Id)))
                select.Items.Add(Item(model, settings, currentProvider));
        }

        private static AntdUI.SelectItem Item(ModelInfo model, AppSettings settings, ProviderConfig currentProvider)
            => new(DisplayName(model, settings, currentProvider))
            {
                Tag = model.Id,
                IconSvg = model.IsFree ? UiIcons.Dot(UiStyle.Success) : null,
                SubText = model.IsFree ? Localization.T("免费") : null
            };

        /// <summary>
        /// 模型下拉里的显示名：已选中某个提供商时隐藏 @提供商 后缀（提供商栏已标明归属），
        /// 「全部提供商」时保留后缀（同名模型靠它区分端点）。后缀是登记提供商名才剥，
        /// opencode/x@opencode 这类完整 id 不受影响。
        /// </summary>
        public static string DisplayName(ModelInfo model, AppSettings settings, ProviderConfig currentProvider)
        {
            string display = model.Name ?? model.Id ?? "";
            if (currentProvider == null) return display;
            string bare = settings?.BareModel(model.Id) ?? model.Id;
            if (string.Equals(bare, model.Id, StringComparison.Ordinal)) return display;
            string suffix = "@" + currentProvider.Name;
            if (display.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return display[..^suffix.Length];
            return display;
        }

        /// <summary>分隔条不用文本行渲染，改画一条细线，占位保持一行高。</summary>
        private static void DrawDivider(object sender, AntdUI.DrawItemEventArgs e)
        {
            if (!ReferenceEquals(e.Item?.Tag, Divider)) return;
            // 不设 Handled，AntdUI 随后还会画一遍条目本身（底色）把线盖掉，所以必须自己接管。
            e.Handled = true;
            int y = e.Rect.Y + e.Rect.Height / 2;
            e.Canvas.DrawLine(UiStyle.Border, 1, e.Rect.Left + 8, y, e.Rect.Right - 8, y);
        }

        private static List<ModelInfo> Recent(IEnumerable<ModelInfo> models, AppSettings settings)
        {
            var result = new List<ModelInfo>();
            var recent = settings?.RecentModels;
            if (recent == null || recent.Count == 0) return result;

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in recent)
            {
                var model = models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
                if (model == null) continue;

                string owner = settings.ProviderFor(id)?.Name
                    ?? (OpenCodeHub.IsModel(id) ? "opencode" : "");
                int used = counts.TryGetValue(owner, out int n) ? n : 0;
                if (used >= RecentPerProvider) continue;
                counts[owner] = used + 1;
                result.Add(model);
            }
            return result;
        }

        /// <summary>记一次模型使用：挪到最前、去重、超上限截掉最早的。</summary>
        public static void RecordUse(AppSettings settings, string modelId)
            => settings?.RecordRecentModel(modelId);

        private static bool LooksFree(string id)
            => !string.IsNullOrWhiteSpace(id)
                && id.Contains("free", StringComparison.OrdinalIgnoreCase);

        /// <summary>模型上下文上限：设置覆盖 → 目录/OpenCode → 内置表 → 保守默认。</summary>
        public static int ContextLimit(string model, AppSettings settings) => ModelCatalog.ContextLimit(model, settings);

        /// <summary>用户显式选的窗口（设置里的逐模型覆盖）；0 = 自动档。</summary>
        public static int OverriddenLimit(string model, AppSettings settings) => ModelCatalog.OverriddenLimit(model, settings);

        /// <summary>工具栏的「生图模型」下拉：只在存在生图模型时显示，「只看免费」同样生效。</summary>
        public static List<ModelInfo> Images(AppSettings settings, bool onlyFree, string workspace = null)
            => OpenLoop.Service.Media.MediaModels.ImageModels(
                    settings, string.IsNullOrWhiteSpace(workspace) ? settings?.Workspace : workspace)
                .Where(m => !onlyFree || m.IsFree).ToList();

        /// <summary>按提供商筛选模型；provider 为 null 表示全部。带 @提供商 的条目只归它自己的提供商。</summary>
        public static List<ModelInfo> FilterByProvider(List<ModelInfo> models, ProviderConfig provider)
        {
            if (provider == null) return models;
            var ids = new HashSet<string>(provider.Models ?? [], StringComparer.OrdinalIgnoreCase);
            return models.Where(m =>
            {
                int at = m.Id.LastIndexOf('@');
                if (at <= 0) return ids.Contains(m.Id);
                // 带 @提供商 的条目只归它自己的提供商；提供商的清单可能是完整 id（OpenCode 虚拟提供商存
                // opencode/xxx@opencode）也可能是裸名（设置里登记的模型），两种都认，否则 OpenCode 一
                // 个模型都列不出来（选中 OpenCode 提供商下拉为空）。
                return string.Equals(m.Id[(at + 1)..], provider.Name, StringComparison.OrdinalIgnoreCase)
                    && (ids.Contains(m.Id) || ids.Contains(m.Id[..at]));
            }).ToList();
        }
    }
}
