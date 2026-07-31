using System.Text.Json;

namespace AiAssistant.AgentDemo;

public sealed class AgentConfig
{
    public string ApiKey { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-v4-flash";

    public static AgentConfig Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "config.json");
        if (!File.Exists(path))
            return new AgentConfig();

        return JsonSerializer.Deserialize<AgentConfig>(
                   File.ReadAllText(path),
                   new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
               ?? new AgentConfig();
    }
}
