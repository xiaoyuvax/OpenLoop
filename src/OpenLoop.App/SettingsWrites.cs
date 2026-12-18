using System.Reflection;
using System.Text.Json;

namespace OpenLoop.App
{
    /// <summary>
    /// 把「改后的设置对象」折算成字段级补丁（docs/DESIGN-SETTINGS.md §4.4）：
    /// 只发真正变化的字段，未改字段不进补丁，旧快照不会把别人改过的字段盖回去。
    /// </summary>
    internal static class SettingsWrites
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

        internal static AppSettings Clone(AppSettings source)
            => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(source ?? new AppSettings()), Json)
                ?? new AppSettings();

        internal static ProviderConfig CloneProvider(ProviderConfig source)
            => source == null
                ? new ProviderConfig()
                : JsonSerializer.Deserialize<ProviderConfig>(JsonSerializer.Serialize(source), Json)
                    ?? new ProviderConfig();

        /// <summary>读快照 → 在副本上改 → 折算补丁 → 写盘；返回写后的快照。</summary>
        internal static SettingsResult<SettingsSnapshot> Apply(SettingsScope scope, Func<AppSettings> snapshot,
            Action<AppSettings> change, Func<string, bool> allow = null, string revision = null)
        {
            var before = snapshot?.Invoke() ?? new AppSettings();
            var after = Clone(before);
            change?.Invoke(after);
            var patch = Diff(before, after, revision, allow);
            return patch.IsEmpty ? SettingsMan.Read(scope) : SettingsMan.Update(scope, patch);
        }

        /// <summary>
        /// 读快照 → 在副本上改 → 折算补丁 → 写盘 → 写成功则刷新只读快照；同时带「显式清空」：
        /// SetScalar 的 null 表示「不改」，可空字段（如 IdleRecycleMinutes）要清回 null 只能走 ClearScalar。
        /// </summary>
        internal static SettingsResult<SettingsSnapshot> Apply(SettingsScope scope, Func<AppSettings> snapshot,
            Action<AppSettings> change, Func<string, bool> allow, string revision, Action<AppSettings, Action<string>> clearChange)
        {
            var before = snapshot?.Invoke() ?? new AppSettings();
            var after = Clone(before);
            var cleared = new List<string>();
            change?.Invoke(after);
            clearChange?.Invoke(after, field => cleared.Add(field));
            var patch = Diff(before, after, revision, allow);
            foreach (string field in cleared)
                if (allow == null || allow(field)) patch.ClearScalar(field);
            return patch.IsEmpty ? SettingsMan.Read(scope) : SettingsMan.Update(scope, patch);
        }

        internal static SettingsPatch Diff(AppSettings before, AppSettings after, string revision = null,
            Func<string, bool> allow = null)
        {
            before ??= new AppSettings();
            after ??= new AppSettings();
            var patch = new SettingsPatch();
            foreach (var property in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead || !property.CanWrite) continue;
                if (allow != null && !allow(property.Name)) continue;
                object oldValue = property.GetValue(before);
                object newValue = property.GetValue(after);
                if (property.Name == "ModelProps")
                {
                    DiffModelProps(patch, oldValue as Dictionary<string, ModelProps>, newValue as Dictionary<string, ModelProps>);
                    continue;
                }
                if (property.Name == "Providers")
                {
                    DiffProviders(patch, oldValue as List<ProviderConfig>, newValue as List<ProviderConfig>);
                    continue;
                }
                if (property.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(property.PropertyType))
                {
                    if (SameJson(oldValue, newValue)) continue;
                    patch.ReplaceCollection(property.Name, newValue, revision);
                    continue;
                }
                if (Equals(oldValue, newValue)) continue;
                if (newValue == null) patch.ClearScalar(property.Name);
                else patch.SetScalar(property.Name, newValue);
            }
            return patch;
        }

        private static void DiffModelProps(SettingsPatch patch, Dictionary<string, ModelProps> before,
            Dictionary<string, ModelProps> after)
        {
            before ??= [];
            after ??= [];
            foreach (var pair in after)
                if (!before.TryGetValue(pair.Key, out var old) || !SameJson(old, pair.Value))
                    patch.SetKeyed("ModelProps", pair.Key, pair.Value ?? new ModelProps());
            foreach (string key in before.Keys)
                if (!after.ContainsKey(key)) patch.RemoveKeyed("ModelProps", key);
        }

        private static void DiffProviders(SettingsPatch patch, List<ProviderConfig> before, List<ProviderConfig> after)
        {
            before ??= [];
            after ??= [];
            var old = new Dictionary<string, ProviderConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (var provider in before)
                if (!string.IsNullOrWhiteSpace(provider?.Name)) old[provider.Name] = provider;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var provider in after)
            {
                if (string.IsNullOrWhiteSpace(provider?.Name)) continue;
                seen.Add(provider.Name);
                if (!old.TryGetValue(provider.Name, out var previous) || !SameJson(previous, provider))
                    patch.UpsertProvider(provider);
            }
            foreach (string name in old.Keys)
                if (!seen.Contains(name)) patch.RemoveProvider(name);
        }

        private static bool SameJson(object left, object right)
            => string.Equals(JsonSerializer.Serialize(left), JsonSerializer.Serialize(right), StringComparison.Ordinal);
    }
}
