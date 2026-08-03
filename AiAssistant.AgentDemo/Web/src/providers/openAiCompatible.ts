import type {
  ModelCompletion,
  ModelContent,
  ModelMessage,
  ModelProvider,
  ModelRequest,
  ModelToolCall
} from "./types";

type OpenAiContent =
  | string
  | Array<
      | { type: "text"; text: string }
      | { type: "image_url"; image_url: { url: string } }
    >
  | null;

type OpenAiToolCall = {
  id: string;
  type: "function";
  function: { name: string; arguments: string };
};

type OpenAiMessage = {
  role: string;
  content: OpenAiContent;
  tool_calls?: OpenAiToolCall[];
  tool_call_id?: string;
};

function serializeContent(content: ModelContent): OpenAiContent {
  if (!Array.isArray(content)) return content;
  return content.map((part) => part.type === "text"
    ? part
    : { type: "image_url", image_url: { url: part.data } });
}

function serializeMessage(message: ModelMessage): OpenAiMessage {
  return {
    role: message.role,
    content: serializeContent(message.content),
    ...(message.toolCalls && {
      tool_calls: message.toolCalls.map((call) => ({
        id: call.id,
        type: "function" as const,
        function: {
          name: call.name,
          arguments: JSON.stringify(call.arguments)
        }
      }))
    }),
    ...(message.toolCallId && { tool_call_id: message.toolCallId })
  };
}

function parseArguments(value: string, toolName: string): Record<string, unknown> {
  if (!value) return {};
  const parsed = JSON.parse(value) as unknown;
  if (!parsed || typeof parsed !== "object" || Array.isArray(parsed))
    throw new Error(`工具 ${toolName} 返回了无效的参数对象。`);
  return parsed as Record<string, unknown>;
}

export const openAiCompatibleProvider: ModelProvider = {
  id: "openai-compatible",

  async *stream({ config, messages, tools, signal }: ModelRequest) {
    if (!config.apiKey)
      throw new Error("请在 AiAssistant.AgentDemo/config.json 中填写 ApiKey。");

    const response = await fetch(
      `${config.baseUrl.replace(/\/$/, "")}/chat/completions`,
      {
        method: "POST",
        signal,
        headers: {
          "Content-Type": "application/json",
          Authorization: `Bearer ${config.apiKey}`
        },
        body: JSON.stringify({
          model: config.model,
          messages: messages.map(serializeMessage),
          tools: tools.map((tool) => ({
            type: "function",
            function: {
              name: tool.name,
              description: tool.description,
              parameters: tool.parameters
            }
          })),
          tool_choice: "auto",
          stream: true
        })
      }
    );

    if (!response.ok || !response.body) {
      throw new Error(
        `${config.provider} 请求失败 (${response.status})：${await response.text()}`
      );
    }

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    const calls = new Map<number, OpenAiToolCall>();
    let text = "";
    let buffer = "";

    while (true) {
      const { done, value } = await reader.read();
      if (done) break;

      buffer += decoder.decode(value, { stream: true });
      const lines = buffer.split("\n");
      buffer = lines.pop() ?? "";

      for (const rawLine of lines) {
        const line = rawLine.trim();
        if (!line.startsWith("data:")) continue;

        const data = line.slice(5).trim();
        if (!data || data === "[DONE]") continue;

        const delta = JSON.parse(data).choices?.[0]?.delta;
        if (!delta) continue;

        if (delta.content) {
          text += delta.content;
          yield text;
        }

        for (const part of delta.tool_calls ?? []) {
          const index = part.index ?? 0;
          const current = calls.get(index) ?? {
            id: "",
            type: "function" as const,
            function: { name: "", arguments: "" }
          };

          if (part.id) current.id = part.id;
          if (part.function?.name) current.function.name += part.function.name;
          if (part.function?.arguments)
            current.function.arguments += part.function.arguments;

          calls.set(index, current);
        }
      }
    }

    const toolCalls: ModelToolCall[] = [...calls.values()].map((call) => ({
      id: call.id,
      name: call.function.name,
      arguments: parseArguments(call.function.arguments, call.function.name)
    }));

    return { text, toolCalls } satisfies ModelCompletion;
  }
};
