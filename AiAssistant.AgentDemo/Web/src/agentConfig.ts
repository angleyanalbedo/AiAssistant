type AgentConfig = {
  systemPrompt?: string;
  additionalInstructions?: string[];
};

export async function loadAgentSystemPrompt(): Promise<string> {
  try {
    const response = await fetch("./agent.json", { cache: "no-store" });
    if (!response.ok) {
      console.error(`Agent 配置加载失败：agent.json (${response.status})`);
      return "";
    }

    const config = await response.json() as AgentConfig;
    return [
      typeof config.systemPrompt === "string" ? config.systemPrompt.trim() : "",
      ...(Array.isArray(config.additionalInstructions)
        ? config.additionalInstructions.filter((value): value is string => typeof value === "string")
        : [])
    ].filter(Boolean).join("\n\n");
  } catch (error) {
    console.error("Agent 配置加载失败：agent.json", error);
    return "";
  }
}
