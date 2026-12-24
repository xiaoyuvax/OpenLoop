using System.Text.Json;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Loop
{
    /// <summary>
    /// 候选校验：只能引用账本里已有的具名特征，参数在允许范围内。
    /// 判据不在这里——判据由 User 提供，Loop 碰不到。
    /// </summary>
    public static class CandidateValidator
    {
        public static IReadOnlyList<string> Validate(
            ActivationRecord candidate, IReadOnlyDictionary<string, FeatureRecord> features)
        {
            var problems = new List<string>();
            if (candidate == null) { problems.Add("候选为空"); return problems; }
            if (candidate.Features is not { Count: > 0 })
            {
                problems.Add("候选没有启用任何特征");
                return problems;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var reference in candidate.Features)
            {
                if (reference?.Id == null) { problems.Add("候选里有空引用"); continue; }
                if (!seen.Add(reference.Id)) { problems.Add($"特征重复：{reference.Id}"); continue; }
                if (!features.TryGetValue(reference.Id, out var feature))
                {
                    problems.Add($"账本里没有特征：{reference.Id}（不得凭空命名）");
                    continue;
                }

                if (feature.Kind == "rule")
                {
                    if (reference.Params is { Count: > 0 })
                        problems.Add($"{reference.Id} 是规则，不接受参数");
                    if (feature.Payload.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(feature.Payload.GetString()))
                        problems.Add($"{reference.Id} 的规则文本为空");
                    continue;
                }

                if (feature.Kind == "skill")
                {
                    if (reference.Params is { Count: > 0 })
                        problems.Add($"{reference.Id} 是技能，不接受参数");
                    continue;
                }

                if (feature.Kind == "prompt")
                {
                    if (reference.Params is { Count: > 0 })
                        problems.Add($"{reference.Id} 是提示词模板，不接受参数");
                    continue;
                }

                var allowed = AllowedKeys(reference.Id);
                foreach (string key in reference.Params?.Keys ?? Enumerable.Empty<string>())
                    if (!allowed.Contains(key))
                        problems.Add($"{reference.Id} 不认识参数：{key}");

                if (reference.Params != null && reference.Params.TryGetValue("enabled", out var enabled)
                    && enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    problems.Add($"{reference.Id} 的 enabled 必须是布尔值");

                foreach (var range in RangesOf(reference.Id))
                    CheckNumber(problems, reference, feature, range.Name, range.Min, range.Max);
            }
            return problems;
        }

        /// <summary>每个 guard / limit 特征的数值参数与允许范围（校验与提示词共用同一份表）。</summary>
        public static (string Name, double Min, double Max)[] RangesOf(string id) => id switch
        {
            FeatureCatalog.RepeatCall => [("max", 2, 20)],
            FeatureCatalog.Exploration => [("max", 2, 200)],
            FeatureCatalog.MalformedRetry => [("max", 0, 5)],
            FeatureCatalog.ConnectRetry => [("base", 1, 60), ("max", 5, 3600)],
            FeatureCatalog.Degenerate => [("max", 0, 5)],
            FeatureCatalog.Promise => [("max", 0, 10)],
            FeatureCatalog.MaxSteps => [("value", 0, 100)],
            FeatureCatalog.ToolResultLimit => [("value", 500, 200_000)],
            FeatureCatalog.PuppetResultLimit => [("value", 2000, 200_000)],
            FeatureCatalog.GlobalPlugins => [("value", 0, 1)],
            FeatureCatalog.CompressAt => [("value", 0.1, 0.95)],
            FeatureCatalog.OutputTokenRatio => [("value", 1, 64)],
            FeatureCatalog.MentionTurns => [("value", 0, 50)],
            FeatureCatalog.BrowserIdle => [("value", 1, 1440)],
            FeatureCatalog.SessionIdle => [("value", 0, 1440)],
            FeatureCatalog.FlashInterval => [("value", 300, 5000)],
            FeatureCatalog.StepsHint => [("value", 0, 500)],
            FeatureCatalog.StepsHintMinutes => [("value", 0, 600)],
            FeatureCatalog.CheckpointInterval => [("value", 5, 600)],
            FeatureCatalog.EvalSnapshotDays => [("value", 0, 90)],
            FeatureCatalog.WebFetches => [("value", 1, 100)],
            FeatureCatalog.SilenceSleep => [("value", 0, 3600)],
            FeatureCatalog.SilenceRecover => [("after", 60, 7200), ("max", 0, 10)],
            FeatureCatalog.StaleProbe => [("max", 2, 50)],
            FeatureCatalog.StepCheckpoint => [("warn", 0, 500), ("soft", 0, 500), ("hard", 0, 500)],
            FeatureCatalog.StepNote => [],
            FeatureCatalog.RefocusOnFail => [("max", 0, 10)],
            FeatureCatalog.MaxParallel => [("value", 1, 32)],
            FeatureCatalog.Poll => [("max", 1, 100), ("total", 1, 500)],
            FeatureCatalog.BudgetExtend => [("steps", 1, 50), ("max", 0, 20)],
            FeatureCatalog.CompressKeep => [("messages", 1, 50), ("tokens", 256, 100_000)],
            FeatureCatalog.CompressRetry => [("max", 0, 5)],
            _ => []
        };

        /// <summary>给提示词用的一行参数说明：键、类型与允许范围（不认识的参数也一并提示）。</summary>
        public static string ParamsDescription(string id)
        {
            var allowed = AllowedKeys(id);
            var ranges = RangesOf(id);
            var parts = new List<string>();
            foreach (string key in allowed)
            {
                if (key == "enabled") { parts.Add("enabled（布尔）"); continue; }
                var range = ranges.FirstOrDefault(r => r.Name == key);
                if (range.Name == null) { parts.Add(key); continue; }
                parts.Add($"{range.Name} ∈ [{Format(range.Min)}, {Format(range.Max)}]");
            }
            return parts.Count == 0 ? "无参数" : string.Join("；", parts);
        }

        private static string Format(double value)
            => Math.Abs(value - Math.Round(value)) < 1e-9
                ? ((long)Math.Round(value)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// 模型给的引用归一：limit 特征不带 enabled 参数（写 true 当冗余去掉、false 等于不启用）；
        /// 规则不带 params。LoopAgent 与 SaveCandidate 工具共用这一份。
        /// </summary>
        public static FeatureRef NormalizeFeature(FeatureRef reference, IReadOnlyDictionary<string, FeatureRecord> features)
        {
            if (reference == null) return null;
            if (!features.TryGetValue(reference.Id ?? "", out var feature)) return reference;
            if (feature.Kind == "rule") return new FeatureRef { Id = reference.Id, Params = null };
            if (feature.Kind != "limit" || reference.Params is not { Count: > 0 }
                || !reference.Params.TryGetValue("enabled", out var enabled))
                return reference;
            if (enabled.ValueKind == JsonValueKind.False) return null;
            var rest = new Dictionary<string, JsonElement>(reference.Params, StringComparer.Ordinal);
            rest.Remove("enabled");
            return new FeatureRef { Id = reference.Id, Params = rest.Count == 0 ? null : rest };
        }

        internal static string[] AllowedKeys(string id) => id switch
        {
            FeatureCatalog.RepeatCall or FeatureCatalog.Exploration or FeatureCatalog.MalformedRetry
                or FeatureCatalog.Promise or FeatureCatalog.Degenerate
                => ["enabled", "max"],
            FeatureCatalog.ConnectRetry => ["enabled", "base", "max"],
            FeatureCatalog.SilenceRecover => ["enabled", "after", "max"],
            FeatureCatalog.StaleProbe => ["enabled", "max"],
            FeatureCatalog.StepCheckpoint => ["warn", "soft", "hard"],
            FeatureCatalog.RefocusOnFail => ["enabled", "max"],
            FeatureCatalog.Poll => ["max", "total"],
            FeatureCatalog.BudgetExtend => ["steps", "max"],
            FeatureCatalog.CompressKeep => ["messages", "tokens"],
            FeatureCatalog.CompressRetry => ["max"],
            FeatureCatalog.MaxSteps or FeatureCatalog.ToolResultLimit or FeatureCatalog.CompressAt
                or FeatureCatalog.PuppetResultLimit
                or FeatureCatalog.OutputTokenRatio or FeatureCatalog.MentionTurns
                or FeatureCatalog.FlashInterval or FeatureCatalog.BrowserIdle or FeatureCatalog.CheckpointInterval
                or FeatureCatalog.EvalSnapshotDays
                or FeatureCatalog.SessionIdle
                or FeatureCatalog.WebFetches or FeatureCatalog.MaxParallel or FeatureCatalog.SilenceSleep
                or FeatureCatalog.StepsHint or FeatureCatalog.StepsHintMinutes
                or FeatureCatalog.GlobalPlugins
                => ["value"],
            _ => ["enabled"]
        };

        private static void CheckNumber(
            List<string> problems, FeatureRef reference, FeatureRecord feature,
            string name, double min, double max)
        {
            // 参数可省：候选与账本都没写时由默认策略兜底（如 guard.promise 默认就没带 max）
            if (!Has(reference, feature, name)) return;
            if (!TryNumber(reference, feature, name, out double value))
            {
                problems.Add($"{reference.Id} 的 {name} 不是数字");
                return;
            }
            if (value < min || value > max)
                problems.Add($"{reference.Id} 的 {name}={value} 超出允许范围 [{min}, {max}]");
        }

        /// <summary>参数写没写：候选或账本任一给了就算（值为非数字时仍要报错）。</summary>
        private static bool Has(FeatureRef reference, FeatureRecord feature, string name)
            => reference.Params?.ContainsKey(name) == true
               || (feature.Payload.ValueKind == JsonValueKind.Object
                   && feature.Payload.TryGetProperty(name, out _));

        private static bool TryNumber(
            FeatureRef reference, FeatureRecord feature, string name, out double value)
        {
            // 候选写了就只认它：写错类型不能悄悄回落到账本里的旧值
            if (reference.Params != null && reference.Params.TryGetValue(name, out var own))
            {
                value = 0;
                return own.ValueKind == JsonValueKind.Number && own.TryGetDouble(out value);
            }
            if (feature.Payload.ValueKind == JsonValueKind.Object
                && feature.Payload.TryGetProperty(name, out var fallback)
                && fallback.ValueKind == JsonValueKind.Number && fallback.TryGetDouble(out value))
                return true;
            value = 0;
            return false;
        }
    }
}
