using OpenLoop.Service.Config;
using OpenLoop.Service.Models;

namespace OpenLoop.App
{
    /// <summary>
    /// 决策模型识别：从全部可用模型里挑出「决策引擎」下拉的候选。
    /// 系统不掌握每家提供商哪些是决策模型（端点不报、目录里也没有这个字段），只能靠用户在
    /// settings.json 的 DecisionModels 里手工登记；登记的 id 才进下拉，没登记就没有候选（回落文本模型）。
    /// </summary>
    internal static class DecisionModels
    {
        /// <summary>设置里登记的决策模型 id 列表（不区分大小写去重）；逐模型类型优先：decision 补进来，chat 排除。</summary>
        public static List<string> Registered(AppSettings settings)
        {
            var ids = (settings?.DecisionModels ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .ToList();
            foreach (var pair in settings?.ModelProps ?? [])
            {
                string type = (pair.Value?.Type ?? "").Trim();
                if (type.Equals("decision", StringComparison.OrdinalIgnoreCase))
                {
                    if (!ids.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)) ids.Add(pair.Key.Trim());
                }
                else if (type.Equals("chat", StringComparison.OrdinalIgnoreCase))
                {
                    ids.RemoveAll(id => string.Equals(id, pair.Key, StringComparison.OrdinalIgnoreCase));
                }
            }
            return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>可用模型里被登记为决策模型的那些（沿用 ModelChoices 的来源与免费判定）。</summary>
        public static List<ModelInfo> All(AppSettings settings, bool onlyFree)
        {
            var ids = Registered(settings);
            // 同一模型登记在多个提供商时 ModelChoices.Build 会给 id 加 @提供商 后缀（如 d3@AMD），
            // 过滤必须按裸 id 比较，否则带 @ 的决策模型一条都列不出来（AMD/AMD2/AMD3 同登记 d3 即触发）
            var registered = ids.Select(BareId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return ModelChoices.Build(settings, onlyFree)
                .Where(m => registered.Contains(BareId(m.Id))
                    || ModelKinds.IsDecisionCandidate(BareId(m.Id), settings?.PropsFor(m.Id)?.Type))
                .ToList();
        }

        /// <summary>剥掉 ModelChoices 加的 @提供商 后缀；模型名本身不含 @（opencode/x@opencode 是完整 id，剥后仍与登记一致）。</summary>
        internal static string BareId(string id)
        {
            int at = id.LastIndexOf('@');
            return at > 0 ? id[..at] : id;
        }
    }

    /// <summary>
    /// 「提供商 / 模型 / 只看免费 / 推理强度」这一组控件的公共逻辑（Worker、Loop、新建会话、记忆账本共用）：
    /// 填提供商与模型列表、按提供商与免费开关过滤、程序性选中。
    /// 各页面只保留自己的布局，以及「选中之后做什么」（落设置、刷新上下文与生图模型等）。
    /// </summary>
    internal sealed class ModelPicker
    {
        private readonly AntdUI.Select _provider;
        private readonly AntdUI.Select _model;
        private readonly AntdUI.Switch _free;
        private readonly AntdUI.Select _effort;
        private readonly Func<AppSettings> _settings;
        private bool _filling;
        private string _providerSignature = "\0";

        /// <summary>决策模型是否被用户手动选过（选过才落 DecisionModel，程序默认的不落）。</summary>
        private bool _decisionManual;

        /// <summary>当前选中的决策模型；空 = 未选（分诊回落文本模型）。</summary>
        internal string DecisionModel => _decisionManual ? _decisionModel : _decisionAuto;

        private string _decisionModel = "";
        private string _decisionAuto = "";

        public ModelPicker(AntdUI.Select provider, AntdUI.Select model, AntdUI.Switch free,
            AntdUI.Select effort, Func<AppSettings> settings)
        {
            _provider = provider;
            _model = model;
            _free = free;
            _effort = effort;
            _settings = settings;
        }

        /// <summary>填表或程序性赋值期间为 true：页面的选中变化处理器据此忽略自己引起的变化。</summary>
        public bool Filling => _filling;

        public bool OnlyFree
        {
            get => _free.Checked;
            set => Guard(() => _free.Checked = value);
        }

        public string Effort => _effort.SelectedValue as string ?? "";

        public string SelectedModel => _model.SelectedValue as string ?? "";

        public void SelectEffort(string effort) => Guard(() => _effort.SelectedValue = effort ?? "");

        /// <summary>重填提供商列表，保持当前选中；列表没变就不重建下拉。</summary>
        public void FillProviders()
        {
            var providers = ProviderList.All(_settings?.Invoke()).ToList();
            string signature = string.Join("\u0001", providers.Select(p =>
                p.Name + "\u0002" + string.Join("\u0003", p.Tag?.Models ?? [])));
            if (signature == _providerSignature) return;

            string selected = (_provider.SelectedValue as ProviderConfig)?.Name;
            Guard(() =>
            {
                _providerSignature = signature;
                _provider.Items.Clear();
                _provider.Items.Add(new AntdUI.SelectItem(Localization.T("AllProviders")) { Tag = null });
                foreach (var (name, tag) in providers)
                    _provider.Items.Add(new AntdUI.SelectItem(name) { Tag = tag });

                int index = 0;
                for (int i = 1; i < _provider.Items.Count; i++)
                {
                    if (_provider.Items[i] is AntdUI.SelectItem item
                        && item.Tag is ProviderConfig provider
                        && string.Equals(provider.Name, selected, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
                _provider.SelectedIndex = index;
            });
        }

        /// <summary>按当前提供商与「只看免费」重填模型列表；返回实际选中的模型（原选择被筛掉时退到第一条）。</summary>
        public string FillModels(string model) => FillModels(model, keep: false);

        /// <summary>
        /// keep=true：程序性选中（/new、/fork 等复制来源会话参数）时原样保留该模型，
        /// 即使它被「只看免费」或提供商过滤掉也补一条显式项——复制过来的参数不该被悄悄换掉。
        /// </summary>
        private string FillModels(string model, bool keep)
        {
            string result = model;
            Guard(() =>
            {
                var settings = _settings?.Invoke();
                var provider = _provider.SelectedValue as ProviderConfig;
                var models = ModelChoices.FilterByProvider(ModelChoices.Build(settings, _free.Checked), provider);

                // 「只看免费」把该提供商的模型全滤掉时，放一条禁用提示，避免空下拉让人以为是坏了
                if (_free.Checked && provider != null && models.Count == 0
                    && ModelChoices.FilterByProvider(ModelChoices.Build(settings, false), provider).Count > 0)
                    models.Add(new ModelInfo { Id = "__notfree__", Name = Localization.T("ProviderModelsNotFree") });

                ModelChoices.Fill(_model, models, settings, provider);

                bool missing = !string.IsNullOrWhiteSpace(result) && models.All(m => m.Id != result);
                if ((provider == null || keep) && missing)
                {
                    var current = ModelCatalog.All.FirstOrDefault(m => m.Id == result);
                    string label = current == null
                        ? result
                        : ModelChoices.DisplayName(current, settings, provider);
                    _model.Items.Add(new AntdUI.SelectItem(label) { Tag = result });
                }

                // 该提供商没有可用模型时清空选中（保留旧 id 会变成 Items 里不存在的幽灵选中，下拉弹不出来）；
                // 全部提供商（provider == null）时不随便换掉用户显式选的模型。占位提示项不作为选中值。
                if (keep && missing) { }
                else if (provider != null && models.All(m => m.Id != result) && result != "__notfree__")
                    result = models.FirstOrDefault()?.Id is string first && first != "__notfree__" ? first : "";
                else if (string.IsNullOrWhiteSpace(result) && models.Count > 0 && models[0].Id != "__notfree__")
                    result = models[0].Id;

                _model.SelectedValue = result;
            });
            return result;
        }

        /// <summary>
        /// 程序性选中模型：先按模型反查它所属的提供商并选中，再按该提供商重填模型列表。
        /// /new、/fork、转交、/complain 复制来源会话参数时走这里，提供商也跟着复制（此前只复制模型，
        /// 提供商停在「全部提供商」）。
        /// </summary>
        public string Select(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return model;
            string result = model.Trim();
            SelectProviderFor(result);
            return FillModels(result, keep: true);
        }

        /// <summary>
        /// 用户手动在下拉里选了一个模型：反查并选中它所属的提供商（无匹配就留在「全部提供商」），
        /// 再按新提供商重填模型列表、保留所选模型。各页面的 OnModelChanged 改调这里，
        /// 此前手选模型后提供商下拉停在旧值，模型列表也是按旧提供商过滤的（F-ae6f2e93）。
        /// </summary>
        public void OnUserModelSelected(string id)
        {
            if (_filling) return;
            if (string.IsNullOrWhiteSpace(id)) return;
            string model = id.Trim();
            // 提供商没变时当前模型下拉已经按它填好，不必清空重建 900+ 项
            if (SelectProviderFor(model)) FillModels(model, keep: true);
        }

        /// <summary>
        /// 程序性设模型的通用入口：有值就按它反查提供商并原样保留（<see cref="Select"/>），
        /// 没有值就按当前提供商普通重填一次（下拉不会是空的）。
        /// 各页面「恢复/默认模型」一律走这里，别再自己决定该 FillModels 还是 Select。
        /// </summary>
        public string SelectOrFill(string model)
            => string.IsNullOrWhiteSpace(model) ? FillModels("") : Select(model);

        /// <summary>按模型反查提供商并选中（第一个包含它的，与 AppSettings.ProviderFor 同口径）；不属于任何提供商就留在「全部提供商」。返回选中是否变化。</summary>
        public bool SelectProviderFor(string model)
        {
            string name = null;
            if (!string.IsNullOrWhiteSpace(model))
            {
                string id = model.Trim();
                var items = ProviderItems();
                // 同一模型登记在多个提供商时，模型 id 带 @提供商 后缀：先按后缀精确选中那一家
                int at = id.LastIndexOf('@');
                if (at > 0 && at < id.Length - 1)
                {
                    string suffix = id[(at + 1)..];
                    foreach (var (providerName, _) in items)
                    {
                        if (!string.Equals(providerName, suffix, StringComparison.OrdinalIgnoreCase)) continue;
                        name = providerName;
                        break;
                    }
                }
                if (name == null)
                {
                    foreach (var (providerName, tag) in items)
                    {
                        if ((tag?.Models ?? []).Contains(id, StringComparer.OrdinalIgnoreCase))
                        {
                            name = providerName;
                            break;
                        }
                    }
                }
            }
            int before = _provider.SelectedIndex;
            SelectProviderByName(name);
            return _provider.SelectedIndex != before;
        }

        private IEnumerable<(string Name, ProviderConfig Tag)> ProviderItems()
        {
            foreach (var item in _provider.Items)
                if (item is AntdUI.SelectItem select && select.Tag is ProviderConfig provider)
                    yield return (provider.Name, provider);
        }

        /// <summary>按名称选中提供商；name 为空或列表里没有就选中「全部提供商」（第 0 项）。</summary>
        private void SelectProviderByName(string name) => SelectByName(_provider, name);

        /// <summary>在某个「提供商」下拉里按名称选中；name 为空或列表里没有就选中第 0 项（「全部提供商」）。</summary>
        private void SelectByName(AntdUI.Select select, string name)
        {
            if (select == null) return;
            Guard(() =>
            {
                int index = 0;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    for (int i = 1; i < select.Items.Count; i++)
                    {
                        if (select.Items[i] is AntdUI.SelectItem item
                            && item.Tag is ProviderConfig provider
                            && string.Equals(provider.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            index = i;
                            break;
                        }
                    }
                }
                select.SelectedIndex = index;
            });
        }

        /// <summary>
        /// 决策模型下拉：独立一组控件（提供商 / 模型 / 只看免费），按决策模型判据过滤。
        /// 默认从全部可用决策模型里选一个；用户手动选过的历史记在 Settings.DecisionModel。
        /// </summary>
        public string FillDecision(AntdUI.Select provider, AntdUI.Select model, AntdUI.Switch free,
            string saved)
        {
            BindDecision(provider, model, free);
            var settings = _settings?.Invoke();
            bool onlyFree = free?.Checked ?? false;
            var models = DecisionModels.All(settings, onlyFree);

            // 提供商下拉：全部 + 拥有决策模型的提供商（与文本侧同一套 ProviderList）
            Guard(() =>
            {
                provider.Items.Clear();
                provider.Items.Add(new AntdUI.SelectItem(Localization.T("AllProviders")) { Tag = null });
                foreach (var (name, tag) in ProviderList.All(settings))
                {
                    // 带 @提供商 的决策模型按裸 id 归它的提供商（AMD/AMD2/AMD3 同登记 d3 时三家的 d3@AMD 都要能列出）
                    if (DecisionModels.All(settings, onlyFree)
                        .Any(m => (tag?.Models ?? []).Contains(m.Id, StringComparer.OrdinalIgnoreCase)
                            || (tag?.Models ?? []).Contains(DecisionModels.BareId(m.Id), StringComparer.OrdinalIgnoreCase)))
                        provider.Items.Add(new AntdUI.SelectItem(name) { Tag = tag });
                }
                provider.SelectedIndex = 0;
            });

            // 恢复的历史决策模型（或默认挑的第一条）通常属于某个提供商：先按它反查选中提供商，
            // 再按该提供商重填一次，让「提供商」选框与「模型」选框一致（与文本侧 Select 同一口径）
            string result = FillDecisionModels(saved);
            if (!string.IsNullOrWhiteSpace(result))
            {
                SelectDecisionProviderFor(result);
                if (_decisionProvider?.SelectedValue is ProviderConfig) result = FillDecisionModels(result);
            }
            return result;
        }

        /// <summary>按决策模型反查决策提供商并选中（第一个包含它的）；不属于任何提供商就留在「全部提供商」。</summary>
        private void SelectDecisionProviderFor(string model)
        {
            string name = null;
            if (!string.IsNullOrWhiteSpace(model) && _decisionProvider != null)
            {
                string id = model.Trim();
                var settings = _settings?.Invoke();
                // 带 @提供商 的完整 id（如 d3@AMD2）先按后缀精确选中那一家，裸 id 才按清单反查
                int at = id.LastIndexOf('@');
                if (at > 0 && at < id.Length - 1)
                {
                    string suffix = id[(at + 1)..];
                    foreach (var (providerName, _) in ProviderList.All(settings))
                    {
                        if (!string.Equals(providerName, suffix, StringComparison.OrdinalIgnoreCase)) continue;
                        name = providerName;
                        break;
                    }
                }
                if (name == null)
                {
                    foreach (var (providerName, tag) in ProviderList.All(settings))
                    {
                        if ((tag?.Models ?? []).Contains(id, StringComparer.OrdinalIgnoreCase))
                        {
                            name = providerName;
                            break;
                        }
                    }
                }
            }
            SelectByName(_decisionProvider, name);
        }

        private AntdUI.Select _decisionProvider;
        private AntdUI.Select _decisionModelSelect;
        private AntdUI.Switch _decisionFree;

        /// <summary>
        /// 只登记决策侧三件控件、不填列表：调用方要在设 Switch.Checked（会触发 OnDecisionFreeToggleFill）
        /// 之前先把控件交过来，否则那次回填会打在一个还没登记的下拉上（F-0197ba63）。
        /// </summary>
        public void BindDecision(AntdUI.Select provider, AntdUI.Select model, AntdUI.Switch free)
        {
            _decisionProvider = provider;
            _decisionModelSelect = model;
            _decisionFree = free;
        }

        /// <summary>按当前决策提供商与免费开关重填决策模型列表；返回实际选中的 id。</summary>
        private string FillDecisionModels(string saved)
        {
            string result = _decisionManual ? _decisionModel : saved;
            Guard(() =>
            {
                var settings = _settings?.Invoke();
                bool onlyFree = _decisionFree?.Checked ?? false;
                var provider = _decisionProvider?.SelectedValue as ProviderConfig;
                var models = DecisionModels.All(settings, onlyFree);
                // 与文本侧同一份筛选取向：带 @提供商 的条目只归它自己的提供商（裸 id 命中会把
                // AMD2/AMD3 的同名 d3@AMD2/d3@AMD3 也留在选中 AMD 的下拉里）
                models = ModelChoices.FilterByProvider(models, provider);

                // 三字段由 FillDecision 赋值，而 FillDecision 之前就可能被开关事件（OnDecisionFreeToggleFill）
                // 或 DetectAsync 回调抢先调用：没有下拉可填就直接返回，别在这里 NRE 把整个窗口带崩（F-0197ba63）
                if (_decisionModelSelect == null) return;
                _decisionModelSelect.Items.Clear();
                foreach (var item in models)
                    _decisionModelSelect.Items.Add(new AntdUI.SelectItem(
                        ModelChoices.DisplayName(item, settings, provider)) { Tag = item.Id });

                if (_decisionManual && models.All(m => m.Id != result)) { result = ""; _decisionManual = false; }
                if (!_decisionManual)
                    result = string.IsNullOrWhiteSpace(saved) || models.All(m => m.Id != saved)
                        ? models.FirstOrDefault()?.Id ?? ""
                        : saved;

                _decisionModelSelect.SelectedValue = result;
                _decisionModel = result;
                if (!_decisionManual) _decisionAuto = result;
            });
            return result;
        }

        /// <summary>决策模型页面的选中变化处理器：手动选过就记进设置（由调用方 Save）。</summary>
        public void OnDecisionModelChanged()
        {
            if (_filling) return;
            if (_decisionModelSelect?.SelectedValue is string id && !string.IsNullOrWhiteSpace(id))
            {
                _decisionManual = true;
                _decisionModel = id;
            }
        }

        public void OnDecisionProviderChanged() { if (!_filling) FillDecisionModels(""); }

        /// <summary>决策提供商变化后的重填入口（表单调用）：返回实际选中的决策模型 id。</summary>
        public string OnDecisionProviderChangedFill()
        {
            if (_filling) return _decisionModel;
            FillDecisionModels("");
            return _decisionModel;
        }

        /// <summary>决策侧「只看免费」切换后的重填入口（表单调用）：返回实际选中的决策模型 id。</summary>
        public string OnDecisionFreeToggleFill()
        {
            if (_filling) return _decisionModel;
            FillDecisionModels("");
            return _decisionModel;
        }

        private void Guard(Action action)
        {
            bool guard = _filling;
            _filling = true;
            try { action(); }
            finally { _filling = guard; }
        }
    }
}
