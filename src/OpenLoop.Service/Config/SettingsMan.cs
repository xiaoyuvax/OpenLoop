using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenLoop.Service.Storage;
using static OpenLoop.Service.Config.SettingsPatch;

namespace OpenLoop.Service.Config
{
    public enum SettingsScopeKind
    {
        Global,
        Workspace
    }

    /// <summary>
    /// 设置作用域：全局 <c>%APPDATA%\OpenLoop\settings.json</c>，
    /// 或某工作区的覆盖层 <c>&lt;workspace&gt;\.openloop\settings.json</c>。
    /// 工作区路径在构造时规范化（Windows 大小写不敏感统一），锁名与路径都以它为准。
    /// </summary>
    public readonly record struct SettingsScope(SettingsScopeKind Kind, string Workspace = "")
    {
        public static SettingsScope Global => new(SettingsScopeKind.Global);

        public static SettingsScope ForWorkspace(string workspace)
            => new(SettingsScopeKind.Workspace, Normalize(workspace));

        internal static string Normalize(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return "";
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace.Trim()));
            return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
        }
    }

    public enum SettingsErrorKind
    {
        None,
        Corrupt,
        Busy,
        Conflict,
        Invalid,
        IoError
    }

    public sealed class SettingsResult<T>
    {
        private SettingsResult() { }

        public bool Ok { get; private init; }
        public T Value { get; private init; }
        public SettingsErrorKind ErrorKind { get; private init; }
        public string Error { get; private init; }

        /// <summary>Corrupt 时：状态存档里是否有可解析的已提交版本（只读检查，未写盘）。</summary>
        public bool Recoverable { get; private init; }

        public static SettingsResult<T> Success(T value) => new() { Ok = true, Value = value };

        public static SettingsResult<T> Fail(SettingsErrorKind kind, string message, bool recoverable = false)
            => new() { Ok = false, ErrorKind = kind, Error = message, Recoverable = recoverable };
    }

    public sealed class SettingsSnapshot
    {
        /// <summary>有效值（Workspace 已叠加覆盖层）。</summary>
        public AppSettings Values { get; init; }

        /// <summary>全局底；Workspace 读全局损坏时为 null。</summary>
        public AppSettings Global { get; init; }

        /// <summary>Workspace 时为原始覆盖层（不存在为 null）。</summary>
        public WorkspaceSettings Overlay { get; init; }

        /// <summary>该作用域文件当前内容的 SHA-256（文件不存在为 ""）。</summary>
        public string Revision { get; init; } = "";

        public SettingsScope Scope { get; init; }
    }

    /// <summary>
    /// 声明式设置补丁：只描述「改哪些字段」，不携带整对象、不带回调。
    /// 锁内只做数据合并，不执行外部代码、不 await。
    /// </summary>
    public sealed class SettingsPatch
    {
        internal abstract record Op;
        internal sealed record ScalarOp(string Field, object Value) : Op;
        internal sealed record ClearScalarOp(string Field) : Op;
        internal sealed record KeyedOp(string Map, string Key, ModelProps Value) : Op;
        internal sealed record RemoveKeyedOp(string Map, string Key) : Op;
        internal sealed record RecentOp(string Model) : Op;
        internal sealed record ReplaceOp(string Field, object Value, string BaseRevision) : Op;
        internal sealed record UpsertProviderOp(ProviderConfig Provider) : Op;
        internal sealed record RemoveProviderOp(string Name) : Op;

        internal readonly List<Op> Ops = [];

        public bool IsEmpty => Ops.Count == 0;

        /// <summary>改一个标量字段；value 为 null 表示不改（清回 null 用 ClearScalar）。</summary>
        public SettingsPatch SetScalar(string field, object value)
        {
            Ops.Add(new ScalarOp(field, value));
            return this;
        }

        /// <summary>把可空标量字段清回 null（SetScalar 的 null 表示「不改」，清空必须有独立操作）。</summary>
        public SettingsPatch ClearScalar(string field)
        {
            Ops.Add(new ClearScalarOp(field));
            return this;
        }

        /// <summary>改键表里一个键（目前只有 ModelProps）。</summary>
        public SettingsPatch SetKeyed(string map, string key, ModelProps value)
        {
            Ops.Add(new KeyedOp(map, key, value));
            return this;
        }

        public SettingsPatch RemoveKeyed(string map, string key)
        {
            Ops.Add(new RemoveKeyedOp(map, key));
            return this;
        }

        /// <summary>记一次模型使用（去重、置顶、截断由实现负责）。</summary>
        public SettingsPatch RecordRecent(string model)
        {
            Ops.Add(new RecentOp(model));
            return this;
        }

        /// <summary>整表替换集合字段；带读时 revision，锁内不一致返回 Conflict。</summary>
        public SettingsPatch ReplaceCollection(string field, object items, string baseRevision = null)
        {
            Ops.Add(new ReplaceOp(field, items, baseRevision));
            return this;
        }

        public SettingsPatch UpsertProvider(ProviderConfig provider)
        {
            Ops.Add(new UpsertProviderOp(provider));
            return this;
        }

        public SettingsPatch RemoveProvider(string name)
        {
            Ops.Add(new RemoveProviderOp(name));
            return this;
        }
    }

    /// <summary>
    /// 全局设置与工作区覆盖层的唯一写入口（docs/DESIGN-SETTINGS.md S1）。
    /// 写语义：进程内门锁 + 跨进程命名 mutex → 锁内严格重读最新文件 → 声明式补丁 → 唯一临时名原子替换。
    /// 文件存在但损坏：先从状态存档取回最近可解析版本（备份损坏文件后写回），无存档则返回 Corrupt 且不动原文件。
    /// </summary>
    public static class SettingsMan
    {
        /// <summary>测试可重定向的全局设置目录（默认 %APPDATA%\OpenLoop）。</summary>
        public static string GlobalRootOverride { get; set; }

        /// <summary>成功写入后触发（进程内；订阅者异常不影响已完成的写入）。</summary>
        public static event Action<SettingsScope> Changed;

        private static string GlobalRoot => GlobalRootOverride ?? AppSettings.GlobalDir;

        private static readonly object Gate = new();

        private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

        /// <summary>工作区覆盖层可写字段（与 WorkspaceSettings 的可覆盖参数一致）。</summary>
        private static readonly HashSet<string> WorkspaceFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "Model", "ReasoningEffort", "OnlyFreeModels", "FullAccess", "AllowOutsideWorkspace",
            "AllowSensitiveActions", "SecurityReview", "WebFetchMode", "ImageProfile",
            "ReadFileBoost", "ToolOutputCompress", "UseAgentsMd", "ModelProps"
        };

        /// <summary>该字段能否写进工作区覆盖层（Bot / 工作区作用域写前过滤用）。</summary>
        public static bool CanWriteWorkspace(string field)
            => !string.IsNullOrWhiteSpace(field) && WorkspaceFields.Contains(field.Trim());

        public static SettingsResult<SettingsSnapshot> Read(SettingsScope scope)
        {
            try
            {
                string path = PathFor(scope);
                if (path == null) return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Invalid, "工作区不能为空");

                if (scope.Kind == SettingsScopeKind.Global)
                {
                    var read = ReadApp(path);
                    if (!read.Ok)
                        return SettingsResult<SettingsSnapshot>.Fail(read.Kind, read.Error,
                            read.Kind == SettingsErrorKind.Corrupt && HasArchive(scope, false));
                    var value = read.Value ?? new AppSettings();
                    return SettingsResult<SettingsSnapshot>.Success(new SettingsSnapshot
                    {
                        Values = value, Global = value, Overlay = null, Revision = read.Revision, Scope = scope
                    });
                }

                var global = ReadApp(Path.Combine(GlobalRoot, "settings.json"));
                if (!global.Ok)
                    return SettingsResult<SettingsSnapshot>.Fail(global.Kind, global.Error,
                        global.Kind == SettingsErrorKind.Corrupt && HasArchive(SettingsScope.Global, false));
                var overlay = ReadOverlay(path);
                if (!overlay.Ok)
                    return SettingsResult<SettingsSnapshot>.Fail(overlay.Kind, overlay.Error,
                        overlay.Kind == SettingsErrorKind.Corrupt && HasArchive(scope, true));

                var globalValue = global.Value ?? new AppSettings();
                var overlayValue = overlay.Value;
                return SettingsResult<SettingsSnapshot>.Success(new SettingsSnapshot
                {
                    Values = overlayValue == null ? globalValue : overlayValue.Apply(globalValue),
                    Global = globalValue,
                    Overlay = overlayValue,
                    Revision = overlay.Revision,
                    Scope = scope
                });
            }
            catch (Exception ex)
            {
                return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.IoError, ex.Message);
            }
        }

        public static SettingsResult<SettingsSnapshot> Update(SettingsScope scope, SettingsPatch patch)
        {
            patch ??= new SettingsPatch();
            try
            {
                string path = PathFor(scope);
                if (path == null) return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Invalid, "工作区不能为空");

                bool overlay = scope.Kind == SettingsScopeKind.Workspace;
                string invalid = Validate(scope, patch, overlay);
                if (invalid != null) return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Invalid, invalid);

                return UpdateLocked(scope, path, patch, overlay);
            }
            catch (Exception ex)
            {
                return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.IoError, ex.Message);
            }
        }

        private static SettingsResult<SettingsSnapshot> UpdateLocked(SettingsScope scope, string path,
            SettingsPatch patch, bool overlay)
        {
            SettingsResult<SettingsSnapshot> result;
            lock (Gate)
            {
                Mutex mutex = EnterMutex(MutexName(scope), out string lockError);
                if (mutex == null) return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Busy, lockError);
                try
                {
                    result = UpdateInLock(scope, path, patch, overlay);
                }
                finally
                {
                    ExitMutex(mutex);
                }
            }
            if (result.Ok)
            {
                try { Changed?.Invoke(scope); } catch { }
            }
            return result;
        }

        private static SettingsResult<SettingsSnapshot> UpdateInLock(SettingsScope scope, string path,
            SettingsPatch patch, bool overlay)
        {
            bool exists = File.Exists(path);
            string text = "";
            if (exists)
            {
                try { text = File.ReadAllText(path, Encoding.UTF8); }
                catch (Exception ex)
                {
                    return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.IoError,
                        $"读取设置失败：{path}（{ex.Message}）");
                }
            }

            object target = null;
            bool corrupt = false;
            if (exists)
            {
                target = TryDeserialize(text, overlay);
                if (target == null)
                {
                    corrupt = true;
                    string recovered = TryRecover(scope, overlay, out _);
                    if (recovered == null)
                        return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Corrupt,
                            $"设置文件损坏，状态存档无可用版本：{path}");
                    target = TryDeserialize(recovered, overlay);
                    if (target == null)
                        return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Corrupt,
                            $"状态存档版本无法解析：{path}");
                }
            }
            else
            {
                target = overlay ? new WorkspaceSettings() : new AppSettings();
            }

            string currentRevision = exists ? Hash(text) : "";
            foreach (var op in patch.Ops)
            {
                if (op is ReplaceOp replace && !string.IsNullOrEmpty(replace.BaseRevision)
                    && !string.Equals(replace.BaseRevision, currentRevision, StringComparison.OrdinalIgnoreCase))
                    return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Conflict,
                        "集合字段在你读取之后已被修改，请重新读取后再保存");
            }

            string applyError = overlay
                ? ApplyOverlay(patch, (WorkspaceSettings)target)
                : ApplyGlobal(patch, (AppSettings)target);
            if (applyError != null)
                return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.Invalid, applyError);

            string serialized = overlay
                ? JsonSerializer.Serialize((WorkspaceSettings)target, WorkspaceSettings.JsonOptions)
                : JsonSerializer.Serialize((AppSettings)target, WriteOptions);

            string backupPath = null;
            if (corrupt && !TryBackup(path, out backupPath, out string backupError))
                return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.IoError, backupError);

            if (!TryWriteAtomic(path, serialized, out string writeError))
            {
                if (backupPath != null) { try { File.Move(backupPath, path, true); } catch { } }
                return SettingsResult<SettingsSnapshot>.Fail(SettingsErrorKind.IoError, writeError);
            }

            AppSettings.InvalidateCache();
            if (overlay) StateHistory.Notify(StateScope.Workspace, scope.Workspace, "settings");
            else StateHistory.Notify(StateScope.Global, null, "settings");
            return BuildSnapshotAfterWrite(scope, path, overlay);
        }

        private static SettingsResult<SettingsSnapshot> BuildSnapshotAfterWrite(SettingsScope scope, string path, bool overlay)
        {
            if (!overlay)
            {
                var read = ReadApp(path);
                if (!read.Ok) return SettingsResult<SettingsSnapshot>.Fail(read.Kind, read.Error);
                var value = read.Value ?? new AppSettings();
                return SettingsResult<SettingsSnapshot>.Success(new SettingsSnapshot
                {
                    Values = value, Global = value, Overlay = null, Revision = read.Revision, Scope = scope
                });
            }

            var overlayRead = ReadOverlay(path);
            if (!overlayRead.Ok) return SettingsResult<SettingsSnapshot>.Fail(overlayRead.Kind, overlayRead.Error);
            var overlayValue = overlayRead.Value ?? new WorkspaceSettings();
            var globalRead = ReadApp(Path.Combine(GlobalRoot, "settings.json"));
            // 全局损坏时写覆盖层仍然合法：快照只含覆盖层，Read(Workspace) 会明确报 Corrupt。
            var globalValue = globalRead.Ok ? globalRead.Value ?? new AppSettings() : new AppSettings();
            return SettingsResult<SettingsSnapshot>.Success(new SettingsSnapshot
            {
                Values = overlayValue.Apply(globalValue),
                Global = globalRead.Ok ? globalValue : null,
                Overlay = overlayValue,
                Revision = overlayRead.Revision,
                Scope = scope
            });
        }

        // ---- 校验：锁内改动前把非法补丁整体拒掉（含类型可转换性），避免半途失败 ----

        private static string Validate(SettingsScope scope, SettingsPatch patch, bool overlay)
        {
            Type targetType = overlay ? typeof(WorkspaceSettings) : typeof(AppSettings);
            foreach (var op in patch.Ops)
            {
                switch (op)
                {
                    case ScalarOp scalar:
                    {
                        string field = scalar.Field?.Trim();
                        if (string.IsNullOrEmpty(field)) return "字段名不能为空";
                        if (overlay && !WorkspaceFields.Contains(field)) return $"工作区不能覆盖字段：{field}";
                        var property = FindScalar(targetType, field);
                        if (property == null) return $"未知或不可写字段：{field}";
                        if (scalar.Value != null && !CanConvert(scalar.Value, property.PropertyType))
                            return $"字段类型不匹配：{field}";
                        break;
                    }
                    case ClearScalarOp clear:
                    {
                        string field = clear.Field?.Trim();
                        if (string.IsNullOrEmpty(field)) return "字段名不能为空";
                        if (overlay && !WorkspaceFields.Contains(field)) return $"工作区不能覆盖字段：{field}";
                        var property = FindScalar(targetType, field);
                        if (property == null) return $"未知或不可写字段：{field}";
                        if (property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) == null)
                            return $"字段不可清空：{field}";
                        break;
                    }
                    case KeyedOp keyed:
                        if (!IsModelProps(keyed.Map)) return $"不支持的键表：{keyed.Map}";
                        if (string.IsNullOrWhiteSpace(keyed.Key)) return "ModelProps 键不能为空";
                        if (keyed.Value == null) return "ModelProps 值不能为空（删除请用 RemoveKeyed）";
                        break;
                    case RemoveKeyedOp remove:
                        if (!IsModelProps(remove.Map)) return $"不支持的键表：{remove.Map}";
                        if (string.IsNullOrWhiteSpace(remove.Key)) return "ModelProps 键不能为空";
                        break;
                    case RecentOp:
                        if (overlay) return "工作区不记录最近模型";
                        break;
                    case ReplaceOp replace:
                    {
                        string field = replace.Field?.Trim();
                        if (string.IsNullOrEmpty(field)) return "字段名不能为空";
                        if (overlay && !string.Equals(field, "ModelProps", StringComparison.OrdinalIgnoreCase))
                            return $"工作区不允许整表替换字段：{field}";
                        var property = targetType.GetProperty(field,
                            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                        if (property == null || !property.CanWrite) return $"未知或不可写字段：{field}";
                        if (!IsCollection(property.PropertyType)) return $"字段不是集合：{field}";
                        if (replace.Value == null || !property.PropertyType.IsInstanceOfType(replace.Value))
                            return $"集合类型不匹配：{field}";
                        break;
                    }
                    case UpsertProviderOp upsert:
                        if (overlay) return "工作区不允许修改提供商";
                        if (upsert.Provider == null || string.IsNullOrWhiteSpace(upsert.Provider.Name))
                            return "提供商名称不能为空";
                        break;
                    case RemoveProviderOp remove:
                        if (overlay) return "工作区不允许修改提供商";
                        if (string.IsNullOrWhiteSpace(remove.Name)) return "提供商名称不能为空";
                        break;
                }
            }
            return null;
        }

        // ---- 补丁应用（只改补丁列出的字段） ----

        private static string ApplyGlobal(SettingsPatch patch, AppSettings target)
        {
            target.Providers ??= [];
            target.ModelProps ??= [];
            target.RecentModels ??= [];
            foreach (var op in patch.Ops)
            {
                switch (op)
                {
                    case ScalarOp scalar:
                    {
                        if (scalar.Value == null) continue;
                        string error = SetScalarValue(target, scalar.Field, scalar.Value);
                        if (error != null) return error;
                        break;
                    }
                    case ClearScalarOp clear:
                        FindScalar(target.GetType(), clear.Field)?.SetValue(target, null);
                        break;
                    case KeyedOp keyed:
                        target.ModelProps[keyed.Key.Trim()] = keyed.Value ?? new ModelProps();
                        break;
                    case RemoveKeyedOp remove:
                        target.ModelProps.Remove(remove.Key.Trim());
                        break;
                    case RecentOp recent:
                        target.RecordRecentModel(recent.Model);
                        break;
                    case ReplaceOp replace:
                        target.GetType()
                            .GetProperty(replace.Field.Trim(), BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
                            .SetValue(target, replace.Value);
                        break;
                    case UpsertProviderOp upsert:
                    {
                        int index = target.Providers.FindIndex(p =>
                            string.Equals(p?.Name, upsert.Provider.Name, StringComparison.OrdinalIgnoreCase));
                        if (index >= 0) target.Providers[index] = upsert.Provider;
                        else target.Providers.Add(upsert.Provider);
                        break;
                    }
                    case RemoveProviderOp remove:
                        target.Providers.RemoveAll(p =>
                            string.Equals(p?.Name, remove.Name, StringComparison.OrdinalIgnoreCase));
                        break;
                }
            }
            return null;
        }

        private static string ApplyOverlay(SettingsPatch patch, WorkspaceSettings target)
        {
            target.ModelProps ??= [];
            foreach (var op in patch.Ops)
            {
                switch (op)
                {
                    case ScalarOp scalar:
                    {
                        if (scalar.Value == null) continue;
                        string error = SetScalarValue(target, scalar.Field, scalar.Value);
                        if (error != null) return error;
                        break;
                    }
                    case ClearScalarOp clear:
                        FindScalar(target.GetType(), clear.Field)?.SetValue(target, null);
                        break;
                    case KeyedOp keyed:
                        target.ModelProps[keyed.Key.Trim()] = keyed.Value ?? new ModelProps();
                        break;
                    case RemoveKeyedOp remove:
                        target.ModelProps.Remove(remove.Key.Trim());
                        break;
                    case ReplaceOp replace:
                        target.ModelProps = (Dictionary<string, ModelProps>)replace.Value;
                        break;
                }
            }
            return null;
        }

        private static string SetScalarValue(object target, string field, object value)
        {
            var property = FindScalar(target.GetType(), field?.Trim());
            if (property == null) return "未知或不可写字段：" + field;
            Type underlying = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object converted;
            try
            {
                converted = underlying == typeof(string)
                    ? value as string ?? value.ToString()
                    : Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
            }
            catch
            {
                return "字段类型不匹配：" + field;
            }
            property.SetValue(target, converted);
            return null;
        }

        private static PropertyInfo FindScalar(Type type, string field)
        {
            if (string.IsNullOrWhiteSpace(field)) return null;
            var property = type.GetProperty(field.Trim(),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property == null || !property.CanWrite) return null;
            return IsCollection(property.PropertyType) ? null : property;
        }

        private static bool IsCollection(Type type)
            => type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

        private static bool IsModelProps(string map)
            => string.Equals(map?.Trim(), "ModelProps", StringComparison.OrdinalIgnoreCase);

        private static bool CanConvert(object value, Type type)
        {
            Type underlying = Nullable.GetUnderlyingType(type) ?? type;
            if (underlying == typeof(string)) return true;
            try
            {
                _ = Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ---- 严格读取与损坏恢复 ----

        private sealed class FileRead<T>
        {
            public T Value;
            public string Text = "";
            public string Revision = "";
            public SettingsErrorKind Kind;
            public string Error;
            public bool Ok => Kind == SettingsErrorKind.None;
        }

        private static FileRead<AppSettings> ReadApp(string path)
        {
            var result = new FileRead<AppSettings>();
            if (!File.Exists(path)) return result;
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception ex)
            {
                result.Kind = SettingsErrorKind.IoError;
                result.Error = $"读取设置失败：{path}（{ex.Message}）";
                return result;
            }
            result.Text = text;
            result.Revision = Hash(text);
            result.Value = (AppSettings)TryDeserialize(text, false);
            if (result.Value == null)
            {
                result.Kind = SettingsErrorKind.Corrupt;
                result.Error = $"设置文件损坏：{path}";
            }
            return result;
        }

        private static FileRead<WorkspaceSettings> ReadOverlay(string path)
        {
            var result = new FileRead<WorkspaceSettings>();
            if (!File.Exists(path)) return result;
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception ex)
            {
                result.Kind = SettingsErrorKind.IoError;
                result.Error = $"读取工作区设置失败：{path}（{ex.Message}）";
                return result;
            }
            result.Text = text;
            result.Revision = Hash(text);
            result.Value = (WorkspaceSettings)TryDeserialize(text, true);
            if (result.Value == null)
            {
                result.Kind = SettingsErrorKind.Corrupt;
                result.Error = $"工作区设置文件损坏：{path}";
            }
            return result;
        }

        private static object TryDeserialize(string text, bool overlay)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                if (overlay)
                    return JsonSerializer.Deserialize<WorkspaceSettings>(text, WorkspaceSettings.JsonOptions);
                var settings = JsonSerializer.Deserialize<AppSettings>(text, ReadOptions);
                if (settings == null) return null;
                settings.Providers ??= [];
                settings.ModelProps ??= [];
                settings.RecentModels ??= [];
                settings.Projects ??= [];
                settings.PinnedTabs ??= [];
                settings.OpenTabs ??= [];
                settings.DisabledModels ??= [];
                return settings;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool HasArchive(SettingsScope scope, bool overlay)
            => TryRecover(scope, overlay, out _) != null;

        /// <summary>
        /// 只读查询状态存档里该 scope 最近可解析的已提交版本。
        /// 全局以 StateHistory 当前 worktree 为准；工作区仅在 &lt;ws&gt;\.openloop 有 .git 指针/目录时查。
        /// </summary>
        private static string TryRecover(SettingsScope scope, bool overlay, out string revision)
        {
            revision = null;
            string root;
            if (overlay)
            {
                root = Path.Combine(SettingsScope.Normalize(scope.Workspace), ".openloop");
                string pointer = Path.Combine(root, ".git");
                if (!File.Exists(pointer) && !Directory.Exists(pointer)) return null;
            }
            else
            {
                root = StateHistory.WorktreeRoot;
            }

            return StateHistory.TryReadLatestValid(root, "settings.json",
                text => TryDeserialize(text, overlay) != null, out string content, out revision)
                ? content
                : null;
        }

        private static bool TryBackup(string path, out string backupPath, out string error)
        {
            backupPath = null;
            error = null;
            try
            {
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string candidate = $"{path}.corrupt-{stamp}.bak";
                int n = 1;
                while (File.Exists(candidate)) candidate = $"{path}.corrupt-{stamp}-{n++}.bak";
                File.Move(path, candidate);
                backupPath = candidate;
                return true;
            }
            catch (Exception ex)
            {
                error = $"备份损坏设置失败：{path}（{ex.Message}）";
                return false;
            }
        }

        private static bool TryWriteAtomic(string path, string text, out string error)
        {
            error = null;
            string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
                // shortcut: Unix 无 DPAPI，密钥退化为 0600 设置文件；等接入系统 keyring 再换。
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"写入设置失败：{path}（{ex.Message}）";
                return false;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        // ---- 路径、锁、修订 ----

        private static string PathFor(SettingsScope scope)
        {
            if (scope.Kind == SettingsScopeKind.Global) return Path.Combine(GlobalRoot, "settings.json");
            string workspace = SettingsScope.Normalize(scope.Workspace);
            return string.IsNullOrEmpty(workspace) ? null : WorkspaceSettings.PathFor(workspace);
        }

        private static string MutexName(SettingsScope scope)
            => scope.Kind == SettingsScopeKind.Global
                ? "OpenLoop.settings"
                : "OpenLoop.settings.ws." + Hash(SettingsScope.Normalize(scope.Workspace))[..32];

        /// <summary>拿不到跨进程锁就失败（Busy），不退回仅进程锁。</summary>
        private static Mutex EnterMutex(string name, out string error)
        {
            error = null;
            Mutex mutex;
            try { mutex = new Mutex(false, name); }
            catch (Exception ex)
            {
                error = $"无法创建跨进程锁：{name}（{ex.Message}）";
                return null;
            }
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    mutex.Dispose();
                    error = $"设置正被其他进程写入，5 秒内未获得锁：{name}";
                    return null;
                }
                return mutex;
            }
            catch (AbandonedMutexException)
            {
                return mutex;
            }
            catch (Exception ex)
            {
                mutex.Dispose();
                error = $"无法获取跨进程锁：{name}（{ex.Message}）";
                return null;
            }
        }

        private static void ExitMutex(Mutex mutex)
        {
            if (mutex == null) return;
            try { mutex.ReleaseMutex(); } catch { }
            try { mutex.Dispose(); } catch { }
        }

        private static string Hash(string text)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? ""))).ToLowerInvariant();
    }
}
