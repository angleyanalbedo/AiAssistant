using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiAssistant.AgentDemo;

/// <summary>
/// 宿主 IDE 需要实现的唯一 Bridge 接口。
/// 前端通过 method + params 调用宿主能力，返回值会自动响应给 JavaScript Promise。
/// </summary>
public interface IWebViewBridgeHandler
{
    Task<object?> HandleAsync(BridgeRequest request);
}

public sealed class BridgeRequest
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("method")]
    public string Method { get; set; } = "";

    [JsonPropertyName("params")]
    public JsonElement Params { get; set; }
}

public sealed class BridgeResponse
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "response";

    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("result")]
    public object? Result { get; init; }

    [JsonPropertyName("error")]
    public string? Error { get; init; }
}
