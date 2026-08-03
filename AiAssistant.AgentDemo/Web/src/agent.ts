import type { ChatModelAdapter } from "@assistant-ui/react";
import { editorCommands } from "./bridge";
import { refreshBridgeTools, toolRegistry } from "./toolRegistry";
import { ensureConfiguredRemoteMcpServersLoaded } from "./remoteMcp";
import { ensureConfiguredLocalMcpServersLoaded } from "./localMcp";
import { t } from "./i18n";
import { listSkills, loadSkill, type LoadedSkill } from "./skills";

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

function textOf(content: string | ApiContentPart[]): string {
  return typeof content === "string"
    ? content
    : content
        .filter((part): part is Extract<ApiContentPart, { type: "text" }> => part.type === "text")
        .map((part) => part.text)
        .join("\n");
}

function withCommandTask(content: string | ApiContentPart[], task: string): string | ApiContentPart[] {
  if (typeof content === "string") return task;
  return [
    { type: "text", text: task },
    ...content.filter((part) => part.type === "image_url")
  ];
}

function parseCommand(message: string): { name: string; args: string } | undefined {
  const match = message.trim().match(/^\/(\S+)(?:\s+([\s\S]*))?$/);
  if (!match) return undefined;
  return { name: match[1].toLowerCase(), args: (match[2] ?? "").trim() };
}

function createToolCall(name: string, args: Record<string, unknown>): ToolCall {
  return {
    id: crypto.randomUUID(),
    type: "function",
    function: { name, arguments: JSON.stringify(args) }
  };
}

function formatSkills(skills: Awaited<ReturnType<typeof listSkills>>): string {
  if (skills.length === 0) return t("noSkills");
  return `${t("skillsTitle")}:\n\n${skills
    .map((skill) => `- \`/${skill.name}\` — ${skill.description}`)
    .join("\n")}`;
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

    let latestUserIndex = -1;
    for (let index = messages.length - 1; index >= 0; index--) {
      if (messages[index].role === "user") {
        latestUserIndex = index;
        break;
      }
    }

    const latestUserContent = latestUserIndex >= 0 ? contentOf(messages[latestUserIndex]) : "";
    const command = parseCommand(textOf(latestUserContent));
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

    if (command && decidedCalls.length === 0) {
      let skill: LoadedSkill | undefined;
      let skillTask = "";

      if (command.name === "help") {
        yield { content: [{ type: "text", text: t("commandHelp") }] };
        return;
      }

      if (command.name === "skills") {
        yield { content: [{ type: "text", text: formatSkills(await listSkills()) }] };
        return;
      }

      if (command.name === "mcp") {
        const mcpTools = toolRegistry.list().filter((tool) => tool.source !== "bridge");
        const text = mcpTools.length === 0
          ? t("noMcpTools")
          : `${t("mcpToolsTitle")}:\n\n${mcpTools
              .map((tool) => `- \`${tool.modelName}\` — ${tool.description}`)
              .join("\n")}`;
        yield { content: [{ type: "text", text }] };
        return;
      }

      if (command.name === "run") {
        if (!command.args) {
          yield { content: [{ type: "text", text: t("runUsage") }] };
          return;
        }
        const call = createToolCall("ide__run_command", { command: command.args });
        yield {
          content: [toToolPart(call)],
          status: { type: "requires-action", reason: "tool-calls" }
        };
        return;
      }

      if (command.name === "build" || command.name === "test") {
        const call = createToolCall(
          command.name === "build" ? "ide__run_build" : "ide__run_tests",
          command.args ? { workingDirectory: command.args } : {}
        );
        yield {
          content: [toToolPart(call)],
          status: { type: "requires-action", reason: "tool-calls" }
        };
        return;
      }

      if (command.name === "skill") {
        const separator = command.args.search(/\s/);
        const skillName = separator < 0 ? command.args : command.args.slice(0, separator);
        skillTask = separator < 0 ? "" : command.args.slice(separator).trim();
        if (!skillName || !skillTask) {
          yield { content: [{ type: "text", text: t("skillUsage") }] };
          return;
        }
        skill = await loadSkill(skillName);
        if (!skill) {
          yield { content: [{ type: "text", text: t("skillNotFound", { name: skillName }) }] };
          return;
        }
      } else {
        skill = await loadSkill(command.name);
        skillTask = command.args;
      }

      if (!skill) {
        yield { content: [{ type: "text", text: t("skillNotFound", { name: command.name }) }] };
        return;
      }
      if (!skillTask) {
        yield { content: [{ type: "text", text: t("skillUsage") }] };
        return;
      }

      apiMessages[latestUserIndex + 1].content = withCommandTask(latestUserContent, skillTask);
      apiMessages.splice(1, 0, {
        role: "system",
        content: t("skillSystemPrompt", {
          name: skill.name,
          instructions: skill.instructions
        })
      });
    }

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
