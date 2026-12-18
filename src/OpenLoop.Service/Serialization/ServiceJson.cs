using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace OpenLoop.Service.Serialization;

/// <summary>
/// A/I 两进程共用的 JSON 入口：已登记到 <see cref="ServiceJsonContext"/> 的类型走源生成元数据，
/// 未登记的类型退回反射重载（并用 <c>OnFallback</c> 留痕，供后续逐个登记，F-41dbc8aa）。
/// 命名策略与源生成上下文一致（CamelCase + 大小写不敏感），与原来的 BusProtocol.Json 输出逐字段相同。
/// </summary>
public static class ServiceJson
{
    /// <summary>与源生成上下文同口径的选项（CamelCase + 大小写不敏感）。</summary>
    public static readonly JsonSerializerOptions Options = new(ServiceJsonContext.Default.Options)
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>未登记走反射时留下的类型名（只记一次）：构建期/测试期据此把这些类型逐个登记到上下文里。</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, byte> Fallbacks = new();

    public static JsonTypeInfo TypeInfoOf(Type type)
    {
        JsonTypeInfo info = ServiceJsonContext.Default.GetTypeInfo(type);
        if (info != null) return info;
        return null;
    }

    /// <summary>读请求体：已登记走源生成；未登记退回反射（记入 <see cref="Fallbacks"/>）。</summary>
    public static T ReadBody<T>(string json) where T : class
    {
        if (TypeInfoOf(typeof(T)) != null) return JsonSerializer.Deserialize<T>(json, Options);
        Fallbacks.TryAdd(typeof(T), 0);
        return JsonSerializer.Deserialize<T>(json, Bus.Options());
    }

    public static byte[] SerializeToUtf8Bytes(object value)
    {
        if (value == null) return "null"u8.ToArray();
        Type type = value.GetType();
        if (TypeInfoOf(type) != null) return JsonSerializer.SerializeToUtf8Bytes(value, type, Options);
        Fallbacks.TryAdd(type, 0);
        return JsonSerializer.SerializeToUtf8Bytes(value, type, Bus.Options());
    }

    /// <summary>写进调用方给的 Utf8JsonWriter（池化缓冲路径用）。</summary>
    public static void Serialize(Utf8JsonWriter writer, object value)
    {
        if (value == null) { writer.WriteNullValue(); return; }
        Type type = value.GetType();
        if (TypeInfoOf(type) != null) { JsonSerializer.Serialize(writer, value, type, Options); return; }
        Fallbacks.TryAdd(type, 0);
        JsonSerializer.Serialize(writer, value, type, Bus.Options());
    }

    public static string Serialize(object value)
    {
        if (value == null) return "null";
        Type type = value.GetType();
        if (TypeInfoOf(type) != null) return JsonSerializer.Serialize(value, type, Options);
        Fallbacks.TryAdd(type, 0);
        return JsonSerializer.Serialize(value, type, Bus.Options());
    }
}

internal static class Bus
{
    /// <summary>原来的 BusProtocol.Json（反射选项）：只在类型尚未登记到源生成上下文时兜底。</summary>
    public static JsonSerializerOptions Options() => OpenLoop.Service.Bus.BusProtocol.Json;
}
