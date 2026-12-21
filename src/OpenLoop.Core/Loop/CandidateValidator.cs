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

                switch (reference.Id)
                {
                    case FeatureCatalog.RepeatCall:
                        CheckNumber(problems, reference, feature, "max", 2, 20);
                        break;
                    case FeatureCatalog.Exploration:
                        CheckNumber(problems, reference, feature, "max", 2, 200);
                        break;
                    case FeatureCatalog.MalformedRetry:
                        CheckNumber(problems, reference, feature, "max", 0, 5);
                        break;
                    case FeatureCatalog.ConnectRetry:
                        CheckNumber(problems, reference, feature, "base", 1, 60);
                        CheckNumber(problems, reference, feature, "max", 5, 3600);
                        break;
                    case FeatureCatalog.Degenerate:
                        CheckNumber(problems, reference, feature, "max", 0, 5);
                        break;
                    case FeatureCatalog.Promise:
                        CheckNumber(problems, reference, feature, "max", 0, 10);
                        break;
                    case FeatureCatalog.MaxSteps:
                        CheckNumber(problems, reference, feature, "value", 0, 100);
                        break;
                    case FeatureCatalog.ToolResultLimit:
                        CheckNumber(problems, reference, feature, "value", 500, 200_000);
                        break;
                    case FeatureCatalog.PuppetResultLimit:
                        CheckNumber(problems, reference, feature, "value", 2000, 200_000);
                        break;
                    case FeatureCatalog.GlobalPlugins:
                        CheckNumber(problems, reference, feature, "value", 0, 1);
                        break;
                    case FeatureCatalog.CompressAt:
                        CheckNumber(problems, reference, feature, "value", 0.1, 0.95);
                        break;
                    case FeatureCatalog.OutputTokenRatio:
                        CheckNumber(problems, reference, feature, "value", 1, 64);
                        break;
                    case FeatureCatalog.MentionTurns:
                        CheckNumber(problems, reference, feature, "value", 0, 50);
                        break;
                    case FeatureCatalog.BrowserIdle:
                        CheckNumber(problems, reference, feature, "value", 1, 1440);
                        break;
                    case FeatureCatalog.SessionIdle:
                        CheckNumber(problems, reference, feature, "value", 0, 1440);
                        break;
                    case FeatureCatalog.FlashInterval:
                        CheckNumber(problems, reference, feature, "value", 300, 5000);
                        break;
                    case FeatureCatalog.StepsHint:
                        CheckNumber(problems, reference, feature, "value", 0, 500);
                        break;
                    case FeatureCatalog.StepsHintMinutes:
                        CheckNumber(problems, reference, feature, "value", 0, 600);
                        break;
                    case FeatureCatalog.CheckpointInterval:
                        CheckNumber(problems, reference, feature, "value", 5, 600);
                        break;
                    case FeatureCatalog.EvalSnapshotDays:
                        CheckNumber(problems, reference, feature, "value", 0, 90);
                        break;
                    case FeatureCatalog.WebFetches:
                        CheckNumber(problems, reference, feature, "value", 1, 100);
                        break;
                    case FeatureCatalog.SilenceSleep:
                        CheckNumber(problems, reference, feature, "value", 0, 3600);
                        break;
                    case FeatureCatalog.SilenceRecover:
                        CheckNumber(problems, reference, feature, "after", 60, 7200);
                        CheckNumber(problems, reference, feature, "max", 0, 10);
                        break;
                    case FeatureCatalog.StaleProbe:
                        CheckNumber(problems, reference, feature, "max", 2, 50);
                        break;
                    case FeatureCatalog.StepCheckpoint:
                        CheckNumber(problems, reference, feature, "warn", 0, 500);
                        CheckNumber(problems, reference, feature, "soft", 0, 500);
                        CheckNumber(problems, reference, feature, "hard", 0, 500);
                        break;
                    case FeatureCatalog.StepNote:
                        break;
                    case FeatureCatalog.RefocusOnFail:
                        CheckNumber(problems, reference, feature, "max", 0, 10);
                        break;
                    case FeatureCatalog.MaxParallel:
                        CheckNumber(problems, reference, feature, "value", 1, 32);
                        break;
                    case FeatureCatalog.Poll:
                        CheckNumber(problems, reference, feature, "max", 1, 100);
                        CheckNumber(problems, reference, feature, "total", 1, 500);
                        break;
                    case FeatureCatalog.BudgetExtend:
                        CheckNumber(problems, reference, feature, "steps", 1, 50);
                        CheckNumber(problems, reference, feature, "max", 0, 20);
                        break;
                    case FeatureCatalog.CompressKeep:
                        CheckNumber(problems, reference, feature, "messages", 1, 50);
                        CheckNumber(problems, reference, feature, "tokens", 256, 100_000);
                        break;
                    case FeatureCatalog.CompressRetry:
                        CheckNumber(problems, reference, feature, "max", 0, 5);
                        break;
                }
            }
            return problems;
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
