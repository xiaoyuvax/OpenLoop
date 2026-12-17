using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace OpenLoop.Core.Serialization
{
    /// <summary>
    /// <see cref="System.Text.Json.JsonSerializer"/> 的 AOT 安全门面。
    /// 托管模式逐个转发给 STJ（行为、性能与直接调用完全一致）；NativeAOT 下读/写方向都改走
    /// <see cref="AotJsonWriter"/>/<see cref="AotJsonReader"/>——STJ 的反射转换器靠运行期 MakeGenericType 生成，
    /// AOT 产物里没有原生代码，匿名类型与含 Nullable&lt;decimal&gt; 等成员的 DTO 会抛 NotSupportedException（实测）。
    /// 各项目用 global using 把 JsonSerializer 指到这里，调用点不必逐处改。
    /// </summary>
    public static class JsonShim
    {
        private static bool Aot => !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;

        private static readonly JsonSerializerOptions Default = new();

        public static string Serialize<TValue>(TValue value, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonWriter.Write(value, options ?? Default)
                : System.Text.Json.JsonSerializer.Serialize(value, options);

        public static string Serialize(object value, Type inputType, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonWriter.Write(value, options ?? Default)
                : System.Text.Json.JsonSerializer.Serialize(value, inputType, options);

        public static void Serialize<TValue>(Utf8JsonWriter writer, TValue value, JsonSerializerOptions options = null)
        {
            if (Aot) AotJsonWriter.WriteTo(writer, value, options ?? Default);
            else System.Text.Json.JsonSerializer.Serialize(writer, value, options);
        }

        public static void Serialize(Utf8JsonWriter writer, object value, Type inputType,
            JsonSerializerOptions options = null)
        {
            if (Aot) AotJsonWriter.WriteTo(writer, value, options ?? Default);
            else System.Text.Json.JsonSerializer.Serialize(writer, value, inputType, options);
        }

        public static byte[] SerializeToUtf8Bytes<TValue>(TValue value, JsonSerializerOptions options = null)
            => Aot
                ? Encoding.UTF8.GetBytes(AotJsonWriter.Write(value, options ?? Default))
                : System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, options);

        public static byte[] SerializeToUtf8Bytes(object value, Type inputType, JsonSerializerOptions options = null)
            => Aot
                ? Encoding.UTF8.GetBytes(AotJsonWriter.Write(value, options ?? Default))
                : System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, inputType, options);

        public static JsonNode SerializeToNode<TValue>(TValue value, JsonSerializerOptions options = null)
            => Aot
                ? JsonNode.Parse(AotJsonWriter.Write(value, options ?? Default))
                : System.Text.Json.JsonSerializer.SerializeToNode(value, options);

        public static JsonElement SerializeToElement<TValue>(TValue value, JsonSerializerOptions options = null)
            => Aot
                ? JsonDocument.Parse(AotJsonWriter.Write(value, options ?? Default)).RootElement.Clone()
                : System.Text.Json.JsonSerializer.SerializeToElement(value, options);

        public static TValue Deserialize<TValue>(string json, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.Read<TValue>(json, options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize<TValue>(json, options);

        public static TValue Deserialize<TValue>(byte[] utf8Json, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.Read<TValue>(Encoding.UTF8.GetString(utf8Json ?? []), options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize<TValue>(utf8Json, options);

        public static TValue Deserialize<TValue>(ReadOnlySpan<byte> utf8Json, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.Read<TValue>(Encoding.UTF8.GetString(utf8Json), options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize<TValue>(utf8Json, options);

        public static object Deserialize(byte[] utf8Json, Type returnType, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.ReadText(Encoding.UTF8.GetString(utf8Json ?? []), returnType, options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize(utf8Json, returnType, options);

        public static object Deserialize(ReadOnlySpan<byte> utf8Json, Type returnType, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.ReadText(Encoding.UTF8.GetString(utf8Json), returnType, options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize(utf8Json, returnType, options);

        public static TValue Deserialize<TValue>(JsonNode node, JsonSerializerOptions options = null)
            => Aot
                ? (node == null ? default : AotJsonReader.Read<TValue>(node.ToJsonString(), options ?? Default))
                : System.Text.Json.JsonSerializer.Deserialize<TValue>(node, options);

        public static TValue Deserialize<TValue>(JsonElement element, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.ReadElement<TValue>(element, options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize<TValue>(element, options);

        public static object Deserialize(string json, Type returnType, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.ReadText(json, returnType, options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize(json, returnType, options);

        public static object Deserialize(JsonNode node, Type returnType, JsonSerializerOptions options = null)
            => Aot
                ? (node == null ? null : AotJsonReader.ReadText(node.ToJsonString(), returnType, options ?? Default))
                : System.Text.Json.JsonSerializer.Deserialize(node, returnType, options);

        public static object Deserialize(JsonElement element, Type returnType, JsonSerializerOptions options = null)
            => Aot
                ? AotJsonReader.ReadElement(element, returnType, options ?? Default)
                : System.Text.Json.JsonSerializer.Deserialize(element, returnType, options);
    }

    /// <summary>
    /// AOT 读/写器对自定义 JSON 转换器的落地接口。
    /// STJ 的 <see cref="JsonConverter{T}"/> 读方法收 <c>ref Utf8JsonReader</c>（ref struct），反射无法调用，
    /// 所以有自定义转换器的类型在 AOT 下改由转换器自己按 <see cref="JsonElement"/> 读写。
    /// </summary>
    internal interface IAotJsonConverter
    {
        object ReadAot(JsonElement element, JsonSerializerOptions options);
        void WriteAot(Utf8JsonWriter writer, object value, JsonSerializerOptions options);
    }

    /// <summary>
    /// AOT 读/写器的转换器表：STJ 的 <see cref="JsonConverter{T}"/> 读方法收 <c>ref Utf8JsonReader</c>（ref struct），
    /// 反射调不了；带自定义转换器的类型登记在这里，AOT 下按 <see cref="JsonElement"/> 读写。
    /// 静态登记同时保证 NativeAOT 保留转换器实例化路径（不能靠反射造）。
    /// </summary>
    internal static class AotJsonConverters
    {
        private static readonly Dictionary<Type, IAotJsonConverter> Converters = new()
        {
            [typeof(OpenLoop.Core.Store.VersionNumber)] = OpenLoop.Core.Store.VersionNumberJson.Instance,
        };

        public static IAotJsonConverter For(Type type)
            => Converters.TryGetValue(type, out IAotJsonConverter converter) ? converter : null;
    }

    /// <summary>
    /// NativeAOT 下的 JSON 写出器：直接用 <see cref="Utf8JsonWriter"/> + 反射读公共属性，
    /// 不实例化任何 STJ 泛型转换器。
    /// 注：Puppet.Core 里有一份带过滤规则的同源实现——两个仓库互不引用（方向不允许），只能各留一份。
    /// </summary>
    internal static class AotJsonWriter
    {
        public static string Write(object value, JsonSerializerOptions options)
        {
            using var buffer = new MemoryStream();
            var writerOptions = new JsonWriterOptions
            {
                Indented = options.WriteIndented,
                Encoder = options.Encoder ?? JavaScriptEncoder.Create(UnicodeRanges.All),
            };
            using (var writer = new Utf8JsonWriter(buffer, writerOptions))
                WriteTo(writer, value, options);
            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        public static void WriteTo(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            => WriteValue(writer, value, options, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));

        private static void WriteValue(Utf8JsonWriter w, object value, JsonSerializerOptions options,
            int depth, HashSet<object> path)
        {
            if (value == null) { w.WriteNullValue(); return; }
            // STJ 里 MaxDepth=0 表示默认 64，不是 1：按 1 截断会把所有嵌套值写成 null。
            if (depth > (options.MaxDepth > 0 ? options.MaxDepth : 64)) { w.WriteNullValue(); return; }

            switch (value)
            {
                case string s: w.WriteStringValue(s); return;
                case char c: w.WriteStringValue(c.ToString()); return;
                case bool b: w.WriteBooleanValue(b); return;
                case byte v: w.WriteNumberValue(v); return;
                case sbyte v: w.WriteNumberValue(v); return;
                case short v: w.WriteNumberValue(v); return;
                case ushort v: w.WriteNumberValue(v); return;
                case int v: w.WriteNumberValue(v); return;
                case uint v: w.WriteNumberValue(v); return;
                case long v: w.WriteNumberValue(v); return;
                case ulong v: w.WriteNumberValue(v); return;
                case float v: w.WriteNumberValue(v); return;
                case double v: w.WriteNumberValue(v); return;
                case decimal v: w.WriteNumberValue(v); return;
                case DateTime v: w.WriteStringValue(v.ToString("O")); return;
                case DateTimeOffset v: w.WriteStringValue(v.ToString("O")); return;
                case TimeSpan v: w.WriteStringValue(v.ToString()); return;
                case Guid v: w.WriteStringValue(v.ToString()); return;
                case Uri v: w.WriteStringValue(v.OriginalString); return;
                case byte[] v: w.WriteBase64StringValue(v); return;
                case JsonNode node: node.WriteTo(w, options); return;
                case JsonElement el: el.WriteTo(w); return;
                case JsonDocument doc: doc.RootElement.WriteTo(w); return;
            }

            Type type = value.GetType();
            IAotJsonConverter converter = AotJsonConverters.For(type);
            if (converter != null) { converter.WriteAot(w, value, options); return; }
            if (type.IsEnum) { w.WriteNumberValue(Convert.ToInt64(value)); return; }

            if (!type.IsValueType && !path.Add(value)) { w.WriteNullValue(); return; }
            try
            {
                if (value is IDictionary dict)
                {
                    w.WriteStartObject();
                    foreach (DictionaryEntry entry in dict)
                    {
                        w.WritePropertyName(entry.Key?.ToString() ?? "");
                        WriteValue(w, entry.Value, options, depth + 1, path);
                    }
                    w.WriteEndObject();
                    return;
                }

                if (value is IEnumerable enumerable)
                {
                    w.WriteStartArray();
                    foreach (object item in enumerable)
                        WriteValue(w, item, options, depth + 1, path);
                    w.WriteEndArray();
                    return;
                }

                w.WriteStartObject();
                foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                    if (p.GetCustomAttribute<JsonIgnoreAttribute>() != null) continue;

                    string name = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                        ?? options.PropertyNamingPolicy?.ConvertName(p.Name)
                        ?? p.Name;

                    object propValue;
                    try { propValue = p.GetValue(value); }
                    catch { continue; }

                    if (propValue == null &&
                        options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingNull) continue;

                    w.WritePropertyName(name);
                    try
                    {
                        WriteValue(w, propValue, options, depth + 1, path);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"AOT JSON 写出失败：{type.FullName}.{p.Name}（{p.PropertyType.Name}）：{ex.Message}", ex);
                    }
                }
                w.WriteEndObject();
            }
            finally
            {
                if (!type.IsValueType) path.Remove(value);
            }
        }
    }

    /// <summary>
    /// NativeAOT 下的 JSON 读入器：JsonDocument + 反射，不实例化任何 STJ 转换器。
    /// 支持基元/Nullable/枚举/数组/List/Dictionary/JsonNode/JsonElement、带公共 setter 的类与位置 record（按参数名匹配）。
    /// 注：Puppet.Core 里有一份同源实现（两仓库互不引用）。
    /// shortcut: List/Dictionary 用 MakeGenericType 现造，靠的是这些实例在应用里已被静态引用（实测 Worker/Loop 快照可读）；出现只在此处用到的泛型实例会缺原生代码，届时改源生成。
    /// </summary>
    internal static class AotJsonReader
    {
        public static T Read<T>(string json, JsonSerializerOptions options)
            => (T)ReadText(json, typeof(T), options);

        public static T ReadElement<T>(JsonElement element, JsonSerializerOptions options)
            => (T)ReadElement(element, typeof(T), options);

        /// <summary>失败信息前缀：日志里一眼能认出是 AOT 读入失败，消息里带 DTO/成员/元素位置。</summary>
        internal const string FailurePrefix = "AOT JSON 读入失败：";

        public static object ReadText(string json, Type type, JsonSerializerOptions options)
        {
            if (string.IsNullOrWhiteSpace(json))
                return type.IsValueType ? Activator.CreateInstance(type) : null;
            using var doc = JsonDocument.Parse(json);
            try
            {
                return FromElement(doc.RootElement, type, options);
            }
            catch (Exception ex) when (!ex.Message.StartsWith(FailurePrefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(FailurePrefix + type.FullName + "：" + ex.Message, ex);
            }
        }

        public static object ReadElement(JsonElement element, Type type, JsonSerializerOptions options)
        {
            try
            {
                return FromElement(element, type, options);
            }
            catch (Exception ex) when (!ex.Message.StartsWith(FailurePrefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(FailurePrefix + type.FullName + "：" + ex.Message, ex);
            }
        }

        /// <summary>成员级失败：消息里带「DTO.成员（声明类型）」，据此直接定位是哪个 DTO/字段。</summary>
        private static InvalidOperationException MemberFailure(Type owner, string member, Type memberType, Exception ex)
            => new($"{FailurePrefix}{owner.FullName}.{member}（{memberType.Name}）：{ex.Message}", ex);

        private static object FromElement(JsonElement el, Type type, JsonSerializerOptions options)
        {
            if (el.ValueKind == JsonValueKind.Null || el.ValueKind == JsonValueKind.Undefined)
                return type.IsValueType ? Activator.CreateInstance(type) : null;

            Type nullable = Nullable.GetUnderlyingType(type);
            if (nullable != null) type = nullable;

            IAotJsonConverter converter = AotJsonConverters.For(type);
            if (converter != null) return converter.ReadAot(el, options);

            if (type == typeof(object) || type == typeof(JsonElement)) return el.Clone();
            if (type == typeof(JsonNode)) return JsonNode.Parse(el.GetRawText());
            if (type == typeof(JsonObject)) return JsonNode.Parse(el.GetRawText())?.AsObject();
            if (type == typeof(JsonArray)) return JsonNode.Parse(el.GetRawText())?.AsArray();

            if (type == typeof(string)) return el.ValueKind == JsonValueKind.String ? el.GetString() : el.GetRawText();
            if (type == typeof(char))
            {
                string s = el.GetString();
                return string.IsNullOrEmpty(s) ? '\0' : s[0];
            }
            if (type == typeof(bool))
            {
                if (el.ValueKind == JsonValueKind.True) return true;
                if (el.ValueKind == JsonValueKind.False) return false;
                return bool.TryParse(el.ToString(), out bool b) && b;
            }
            if (type == typeof(byte)) return el.ValueKind == JsonValueKind.Number ? el.GetByte() : byte.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(sbyte)) return el.ValueKind == JsonValueKind.Number ? el.GetSByte() : sbyte.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(short)) return el.ValueKind == JsonValueKind.Number ? el.GetInt16() : short.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(ushort)) return el.ValueKind == JsonValueKind.Number ? el.GetUInt16() : ushort.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(int)) return el.ValueKind == JsonValueKind.Number ? el.GetInt32() : int.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(uint)) return el.ValueKind == JsonValueKind.Number ? el.GetUInt32() : uint.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(long)) return el.ValueKind == JsonValueKind.Number ? el.GetInt64() : long.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(ulong)) return el.ValueKind == JsonValueKind.Number ? el.GetUInt64() : ulong.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(float)) return el.ValueKind == JsonValueKind.Number ? el.GetSingle() : float.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(double)) return el.ValueKind == JsonValueKind.Number ? el.GetDouble() : double.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(decimal)) return el.ValueKind == JsonValueKind.Number ? el.GetDecimal() : decimal.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(DateTime)) return el.GetDateTime();
            if (type == typeof(DateTimeOffset)) return el.GetDateTimeOffset();
            if (type == typeof(TimeSpan)) return TimeSpan.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(DateOnly)) return DateOnly.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(TimeOnly)) return TimeOnly.Parse(el.GetString(), CultureInfo.InvariantCulture);
            if (type == typeof(Guid)) return el.GetGuid();
            if (type == typeof(Uri)) return new Uri(el.GetString(), UriKind.RelativeOrAbsolute);
            if (type == typeof(byte[])) return el.GetBytesFromBase64();
            if (type.IsEnum)
            {
                if (el.ValueKind == JsonValueKind.String) return Enum.Parse(type, el.GetString(), ignoreCase: true);
                return Enum.ToObject(type, el.GetInt64());
            }

            if (el.ValueKind == JsonValueKind.Array)
            {
                Type elem = type.IsArray ? type.GetElementType()
                    : type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
                IList list;
                try
                {
                    list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elem));
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"{FailurePrefix}{type.FullName} 的元素类型 {elem.FullName} 缺原生代码：{ex.Message}", ex);
                }
                int index = 0;
                foreach (JsonElement item in el.EnumerateArray())
                {
                    try
                    {
                        list.Add(FromElement(item, elem, options));
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"{FailurePrefix}{type.FullName}[{index}]（{elem.Name}）：{ex.Message}", ex);
                    }
                    index++;
                }
                if (type.IsArray)
                {
                    var array = Array.CreateInstance(elem, list.Count);
                    list.CopyTo(array, 0);
                    return array;
                }
                return list;
            }

            if (el.ValueKind == JsonValueKind.Object)
            {
                if (IsDictionaryType(type))
                {
                    Type valType = type.IsGenericType ? type.GetGenericArguments()[1] : typeof(object);
                    IDictionary dict;
                    try
                    {
                        dict = (IDictionary)Activator.CreateInstance(
                            typeof(Dictionary<,>).MakeGenericType(typeof(string), valType));
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"{FailurePrefix}{type.FullName} 的值类型 {valType.FullName} 缺原生代码：{ex.Message}", ex);
                    }
                    foreach (JsonProperty p in el.EnumerateObject())
                    {
                        try
                        {
                            dict[p.Name] = FromElement(p.Value, valType, options);
                        }
                        catch (Exception ex)
                        {
                            throw new InvalidOperationException(
                                $"{FailurePrefix}{type.FullName}[\"{p.Name}\"]（{valType.Name}）：{ex.Message}", ex);
                        }
                    }
                    if (type.IsAssignableFrom(dict.GetType())) return dict;
                }
                return ReadObject(el, type, options);
            }

            return Convert.ChangeType(el.ToString(), type, CultureInfo.InvariantCulture);
        }

        private static bool IsDictionaryType(Type type)
            => typeof(IDictionary).IsAssignableFrom(type)
               || (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(IDictionary<,>)
                   || type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));

        private static object ReadObject(JsonElement el, Type type, JsonSerializerOptions options)
        {
            PropertyInfo[] props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod != null && p.SetMethod.IsPublic && p.GetIndexParameters().Length == 0
                            && p.GetCustomAttribute<JsonIgnoreAttribute>() == null)
                .ToArray();

            ConstructorInfo ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, Type.EmptyTypes, null);
            object instance;
            if (ctor != null)
            {
                instance = ctor.Invoke(null);
            }
            else
            {
                ConstructorInfo full = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
                if (full == null) return type.IsValueType ? Activator.CreateInstance(type) : null;
                ParameterInfo[] ps = full.GetParameters();
                var args = new object[ps.Length];
                PropertyInfo[] allProps = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                for (int i = 0; i < ps.Length; i++)
                {
                    string pname = ps[i].Name;
                    PropertyInfo prop = allProps.FirstOrDefault(p => string.Equals(p.Name, pname, StringComparison.OrdinalIgnoreCase));
                    string jsonName = prop != null ? JsonName(prop, options) : pname;
                    if (TryGet(el, jsonName, pname, options.PropertyNameCaseInsensitive, out JsonElement v))
                    {
                        try
                        {
                            args[i] = FromElement(v, ps[i].ParameterType, options);
                        }
                        catch (Exception ex)
                        {
                            throw MemberFailure(type, pname, ps[i].ParameterType, ex);
                        }
                    }
                    else
                        args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue
                            : ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null;
                }
                instance = full.Invoke(args);
            }

            if (instance == null) return null;
            foreach (PropertyInfo p in props)
            {
                string jsonName = JsonName(p, options);
                if (!TryGet(el, jsonName, p.Name, options.PropertyNameCaseInsensitive, out JsonElement v)) continue;
                try
                {
                    p.SetValue(instance, FromElement(v, p.PropertyType, options));
                }
                catch (Exception ex)
                {
                    throw MemberFailure(type, p.Name, p.PropertyType, ex);
                }
            }
            return instance;
        }

        private static string JsonName(PropertyInfo p, JsonSerializerOptions options)
            => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
               ?? options.PropertyNamingPolicy?.ConvertName(p.Name)
               ?? p.Name;

        private static bool TryGet(JsonElement obj, string jsonName, string clrName, bool insensitive,
            out JsonElement value)
        {
            if (obj.TryGetProperty(jsonName, out value)) return true;
            if (insensitive)
            {
                foreach (JsonProperty p in obj.EnumerateObject())
                {
                    if (string.Equals(p.Name, jsonName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(p.Name, clrName, StringComparison.OrdinalIgnoreCase))
                    {
                        value = p.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }
    }
}
