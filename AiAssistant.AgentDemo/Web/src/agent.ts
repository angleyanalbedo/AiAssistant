import type { ChatModelAdapter } from "@assistant-ui/react";
import { editorCommands } from "./bridge";
import { refreshBridgeTools, toolRegistry } from "./toolRegistry";
import { ensureConfiguredRemoteMcpServersLoaded } from "./remoteMcp";
import { ensureConfiguredLocalMcpServersLoaded } from "./localMcp";

type ApiMessage = {
  role: string;
  content: string | ApiContentPart[] | null;
  tool_calls?: ToolCall[];
  tool_call_id?: string;
};

type ApiContentPart =
  | { type: "text"; text: string }
  | { type: "image_url"; image_url: { url: string } };

type ToolCall = {
  id: string;
  type: "function";
  function: { name: string; arguments: string };
};

function contentOf(message: any): string | ApiContentPart[] {
  const parts = [
    ...(Array.isArray(message.content) ? message.content : []),
    ...(Array.isArray(message.attachments)
      ? message.attachments.flatMap((attachment: any) => attachment.content ?? [])
      : [])
  ];

  if (parts.length === 0)
    return typeof message.content === "string" ? message.content : "";

  const result: ApiContentPart[] = [];
  for (const part of parts) {
    if (part.type === "text" && part.text)
      result.push({ type: "text", text: part.text });
    else if (part.type === "image" && part.image)
      result.push({ type: "image_url", image_url: { url: part.image } });
  }

  if (result.every((part) => part.type === "text"))
    return result.map((part) => part.type === "text" ? part.text : "").join("\n");

  return result;
}

async function executeTool(call: ToolCall) {
  const tool = toolRegistry.get(call.function.name);
  if (!tool) throw new Error(`工具未注册：${call.function.name}`);
  const args = JSON.parse(call.function.arguments || "{}");
  return tool.execute(args);
}

function requiresApproval(toolName: string) {
  if (window.localStorage.getItem("aiassistant.ide:full-access") === "true")
    return false;

  const risk = toolRegistry.get(toolName)?.riskLevel ?? "write";
  return !["safe", "read"].includes(risk);
}

function toToolPart(call: ToolCall) {
  let args: any = {};
  try { args = JSON.parse(call.function.arguments || "{}"); } catch { /* shown as empty args */ }

  return {
    type: "tool-call" as const,
    toolCallId: call.id,
    toolName: call.function.name,
    args,
    argsText: call.function.arguments || "{}",
    approval: { id: call.id }
  };
}

async function* streamCompletion(
  apiMessages: ApiMessage[],
  signal: AbortSignal
): AsyncGenerator<string, { text: string; toolCalls: ToolCall[] }, void> {
  const config = await editorCommands.getConfig();
  await refreshBridgeTools();
  if (!config.apiKey) throw new Error("请在 AiAssistant.AgentDemo/config.json 中填写 DeepSeek ApiKey。");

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
        messages: apiMessages,
        tools: toolRegistry.toModelTools(),
        tool_choice: "auto",
        stream: true
      })
    }
  );

  if (!response.ok || !response.body) {
    throw new Error(`DeepSeek 请求失败 (${response.status})：${await response.text()}`);
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  const calls = new Map<number, ToolCall>();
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

  return {
    text,
    toolCalls: [...calls.values()]
  };
}

export const deepSeekAdapter: ChatModelAdapter = {
  async *run({ messages, abortSignal, unstable_getMessage }) {
    await ensureConfiguredRemoteMcpServersLoaded();
    await ensureConfiguredLocalMcpServersLoaded();
    await refreshBridgeTools();

    const apiMessages: ApiMessage[] = [
      {
        role: "system",
        content:
          "你是嵌入 WinForms 编辑器的编程 Agent。需要编辑器内容时必须调用工具，不要猜测。写操作前工具会请求用户确认。"
      },
      ...messages.map((message: any) => ({
        role: message.role,
        content: contentOf(message)
      }))
    ];

    const activeMessage: any = unstable_getMessage();
    const decidedCalls = (activeMessage?.content ?? []).filter(
      (part: any) => part.type === "tool-call" && part.approval?.approved !== undefined
    );

    if (decidedCalls.length > 0) {
      apiMessages.push({
        role: "assistant",
        content: null,
        tool_calls: decidedCalls.map((part: any) => ({
          id: part.toolCallId,
          type: "function" as const,
          function: { name: part.toolName, arguments: part.argsText || JSON.stringify(part.args ?? {}) }
        }))
      });

      for (const part of decidedCalls) {
        let result: unknown;
        if (part.approval.approved) {
          try {
            result = await executeTool({
              id: part.toolCallId,
              type: "function",
              function: { name: part.toolName, arguments: part.argsText || JSON.stringify(part.args ?? {}) }
            });
          } catch (error) {
            result = { error: error instanceof Error ? error.message : String(error) };
          }
        } else {
          result = { error: part.approval.reason || "用户拒绝执行工具" };
        }

        apiMessages.push({
          role: "tool",
          tool_call_id: part.toolCallId,
          content: JSON.stringify(result)
        });
      }
    }

    let visibleText = "";

    try {
      for (let step = 0; step < 8; step++) {
        const stream = streamCompletion(apiMessages, abortSignal);
        let completion: { text: string; toolCalls: ToolCall[] };

        while (true) {
          const chunk = await stream.next();
          if (chunk.done) {
            completion = chunk.value;
            break;
          }

          visibleText = chunk.value;
          yield {
            content: [{ type: "text", text: visibleText }]
          };
        }

        if (completion.toolCalls.length === 0) return;

        const approvalCalls = completion.toolCalls.filter((call) => requiresApproval(call.function.name));
        if (approvalCalls.length > 0) {
          yield {
            content: [
              ...(completion.text ? [{ type: "text" as const, text: completion.text }] : []),
              ...approvalCalls.map(toToolPart)
            ],
            status: { type: "requires-action", reason: "tool-calls" }
          };
          return;
        }

        apiMessages.push({
          role: "assistant",
          content: completion.text || null,
          tool_calls: completion.toolCalls
        });

        for (const call of completion.toolCalls) {
          visibleText += `\n\n> 正在执行工具：\`${call.function.name}\`…`;
          yield { content: [{ type: "text", text: visibleText }] };

          let result: unknown;
          try {
            result = await executeTool(call);
          } catch (error) {
            result = { error: error instanceof Error ? error.message : String(error) };
          }

          apiMessages.push({
            role: "tool",
            tool_call_id: call.id,
            content: JSON.stringify(result)
          });
        }
      }

      throw new Error("Agent 已达到最大工具执行步数（8）。");
    } catch (error) {
      if (error instanceof DOMException && error.name === "AbortError") return;
      const message = error instanceof Error ? error.message : String(error);
      yield {
        content: [{
          type: "text",
          text: `请求失败：${message}`
        }]
      };
    }
  }
};
