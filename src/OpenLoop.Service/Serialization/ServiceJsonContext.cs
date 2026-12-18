using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenLoop.Service.Serialization;

/// <summary>
/// A/I 两进程的 System.Text.Json 源生成上下文（NativeAOT 下反射序列化不可用，F-41dbc8aa）：
/// 请求体用 <see cref="ServiceJson.ReadBody{T}"/>，响应用 <see cref="ServiceJson.SerializeToUtf8Bytes(object)"/> /
/// <see cref="ServiceJson.Serialize(object)"/>；不要直接调 JsonSerializer 的反射重载。
/// 新增可序列化类型时给它补一行 [JsonSerializable]。
/// 只登记 public 类型：private 嵌套请求体先在所在处理器改成 internal，再在国家里登记。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(OpenLoop.Service.Runtime.RuntimeInfo))]
[JsonSerializable(typeof(OpenLoop.Service.Bus.BusStatus))]
[JsonSerializable(typeof(OpenLoop.Service.Shell.VersionEntry))]
[JsonSerializable(typeof(Dictionary<string, OpenLoop.Service.Shell.VersionEntry>))]
[JsonSerializable(typeof(OpenLoop.Service.Shell.UpdateRequest))]
[JsonSerializable(typeof(OpenLoop.Service.Shell.VersionManifest))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(OkResponse))]
[JsonSerializable(typeof(CapabilitiesResponse))]
[JsonSerializable(typeof(LoopAppListResponse))]
[JsonSerializable(typeof(LoopAppEntry))]
[JsonSerializable(typeof(StringListResponse))]
[JsonSerializable(typeof(VersionResponse))]
[JsonSerializable(typeof(OpenLoop.Service.Worker.WorkerSessionSnapshot))]
[JsonSerializable(typeof(OpenLoop.Service.Worker.WorkerTurn))]
[JsonSerializable(typeof(OpenLoop.Service.Worker.WorkerPhase))]
[JsonSerializable(typeof(OpenLoop.Service.Worker.WorkerPromptView))]
[JsonSerializable(typeof(OpenLoop.Service.Sessions.SessionTurn))]
[JsonSerializable(typeof(OpenLoop.Service.Sessions.SessionPhase))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.LoopSessionSnapshot))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.LoopTurn))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.LoopPhase))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.LoopPromptView))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.ActivationPayload))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.LoopEvolveState))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.IterationState))]
[JsonSerializable(typeof(OpenLoop.Service.Loop.CandidateView))]
[JsonSerializable(typeof(OpenLoop.Service.Source.GitStatusResult))]
[JsonSerializable(typeof(OpenLoop.Service.Source.GitUnpushedResult))]
[JsonSerializable(typeof(OpenLoop.Service.Storage.ChatEntry))]
internal sealed partial class ServiceJsonContext : JsonSerializerContext
{
}

/// <summary>各处理器 <c>Json(req, new { ok = false, error = … }, 状态码)</c> 的具名形态。</summary>
public sealed class ErrorResponse
{
    public bool Ok { get; set; }
    public string Error { get; set; }

    public static ErrorResponse Of(string error) => new() { Ok = false, Error = error };
}

/// <summary>各处理器 <c>Json(req, new { ok = true })</c> 的具名形态。</summary>
public sealed class OkResponse
{
    public bool Ok { get; set; }

    public static readonly OkResponse True = new() { Ok = true };
}

/// <summary><c>GET /api/capabilities</c>（A 侧）的响应体。</summary>
public sealed class CapabilitiesResponse
{
    public bool Worker { get; set; }
    public bool Loop { get; set; }
    public string Workspace { get; set; }
    public bool Bot { get; set; }
    public string BotWorkspace { get; set; }
    public string BotName { get; set; }
    public int BrowserIdle { get; set; }
}

/// <summary><c>GET /api/loopapps</c> 的响应体。</summary>
public sealed class LoopAppListResponse
{
    public bool Ok { get; set; }
    public List<LoopAppEntry> Apps { get; set; }
}

public sealed class LoopAppEntry
{
    public string Slug { get; set; }
    public string Title { get; set; }
}

/// <summary><c>GET /api/sessions/{id}/turns</c> 的响应体。</summary>
public sealed class StringListResponse
{
    public bool Ok { get; set; }
    public string Id { get; set; }
    public string Text { get; set; }
}

/// <summary>激活版本号响应（<c>version</c> 是显示形式、<c>versionNumber</c> 是机器形式）。</summary>
public sealed class VersionResponse
{
    public bool Ok { get; set; }
    public string Version { get; set; }
    public string VersionNumber { get; set; }
}
