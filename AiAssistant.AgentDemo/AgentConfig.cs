using Newtonsoft.Json;
using System;
using System.IO;

namespace AiAssistant.AgentDemo
{

public sealed class AgentConfig
{
    public string Provider { get; set; } = "openai-compatible";
    public string ApiKey { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-v4-flash";

    public static AgentConfig Load(string path = null)
    {
        var configPath = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json")
            : Path.GetFullPath(path);

        if (!File.Exists(configPath))
            return new AgentConfig();

        return JsonConvert.DeserializeObject<AgentConfig>(File.ReadAllText(configPath))
               ?? new AgentConfig();
    }
}
}
