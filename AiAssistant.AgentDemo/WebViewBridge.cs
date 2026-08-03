using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Threading.Tasks;

namespace AiAssistant.AgentDemo
{

    /// <summary>
    /// 宿主 IDE 需要实现的唯一 Bridge 接口。
    /// 前端通过 method + params 调用宿主能力，返回值会自动响应给 JavaScript Promise。
    /// </summary>
    public interface IWebViewBridgeHandler
    {
        Task<object> HandleAsync(BridgeRequest request);
    }
    public sealed class BridgeRequest
    {
    [JsonProperty("kind")]
    public string Kind { get; set; } = "";

    [JsonProperty("id")]
    public string Id { get; set; } = "";

    [JsonProperty("method")]
    public string Method { get; set; } = "";

    [JsonProperty("params")]
    public JObject Params { get; set; } = new JObject();
}

public sealed class BridgeResponse
{
    [JsonProperty("kind")]
    public string Kind { get; set; } = "response";

    [JsonProperty("id")]
    public string Id { get; set; } = "";

    [JsonProperty("ok")]
    public bool Ok { get; set; }

    [JsonProperty("result")]
    public object Result { get; set; }

    [JsonProperty("error")]
    public string Error { get; set; }
}
}
