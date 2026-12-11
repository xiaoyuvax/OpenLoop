using System.Text.Json;

namespace OpenLoop.Service.Models
{
    /// <summary>
    /// /models 清单里声明的输出模态 → 模型类型（"decision" / "chat"）；清单没声明输出模态时返回 null（未知）。
    /// 各家形状不一：OpenRouter 用 architecture.output_modalities，AMD 用顶层 output，也可能只给 modality 字符串。
    /// </summary>
    public static class ModelKinds
    {
        public static string Read(JsonElement model)
        {
            var outputs = Outputs(model);
            if (outputs.Count == 0) return null;
            return outputs.Any(o => string.Equals(o, "decision", StringComparison.OrdinalIgnoreCase))
                ? "decision"
                : "chat";
        }

        /// <summary>已知决策模型家族的 id 叶子段（清单不报类型时按名字先探测）。</summary>
        private static readonly string[] DecisionFamilies =
            ["jev", "clef", "laya", "d3", "systemone", "system-one", "decider", "decisions", "clairic"];

        /// <summary>id 的叶子段等于已知决策模型家族，或以「家族-」「家族.」开头。</summary>
        public static bool IsDecisionName(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            string leaf = id[(id.LastIndexOf('/') + 1)..].Trim().ToLowerInvariant();
            return DecisionFamilies.Any(family => leaf == family
                || leaf.StartsWith(family + "-", StringComparison.Ordinal)
                || leaf.StartsWith(family + ".", StringComparison.Ordinal));
        }

        /// <summary>
        /// 自动探测拿不到结论时的候选判据：名字属已知决策家族，且没被显式标成 chat（那是确认过的结论）。
        /// 决策模型下拉用它兜底——清单不报类型、探测超时/鉴权失败时，宁可让用户看见再手动排除，也不要静默藏起来。
        /// </summary>
        public static bool IsDecisionCandidate(string id, string type)
            => IsDecisionName(id)
               && !string.Equals((type ?? "").Trim(), "chat", StringComparison.OrdinalIgnoreCase);

        private static List<string> Outputs(JsonElement model)
        {
            var result = new List<string>();
            if (model.TryGetProperty("architecture", out var arch) && arch.ValueKind == JsonValueKind.Object)
            {
                AddArray(arch, "output_modalities", result);
                AddArray(arch, "output", result);
                AddModality(arch, "modality", result);
            }
            AddArray(model, "output_modalities", result);
            AddArray(model, "output", result);
            AddModality(model, "modality", result);
            return result;
        }

        private static void AddArray(JsonElement owner, string name, List<string> result)
        {
            if (!owner.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return;
            foreach (var item in value.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String) result.Add(item.GetString());
        }

        /// <summary>modality 形如 "text+image->text"：只取箭头右侧的输出模态。</summary>
        private static void AddModality(JsonElement owner, string name, List<string> result)
        {
            if (!owner.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return;
            string text = value.GetString() ?? "";
            int arrow = text.IndexOf("->", StringComparison.Ordinal);
            if (arrow >= 0) text = text[(arrow + 2)..];
            foreach (string part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                result.Add(part);
        }
    }
}
