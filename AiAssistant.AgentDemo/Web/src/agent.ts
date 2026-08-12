import type { ChatModelAdapter } from "@assistant-ui/react";
import { editorCommands } from "./bridge";
import { refreshBridgeTools, toolRegistry } from "./toolRegistry";
import { ensureConfiguredRemoteMcpServersLoaded } from "./remoteMcp";
import { ensureConfiguredLocalMcpServersLoaded } from "./localMcp";
import { t } from "./i18n";
import { listSkills, loadSkill, type LoadedSkill } from "./skills";
import { loadAgentSystemPrompt } from "./agentConfig";
import {
  getModelProvider,
  type ModelCompletion,
  type ModelContent,
  type ModelContentPart,
  type ModelMessage,
  type ModelToolCall
} from "./providers";

function contentOf(message: any): Exclude<ModelContent, null> {
  const parts = [
    ...(Array.isArray(message.content) ? message.content : []),
    ...(Array.isArray(message.attachments)
      ? message.attachments.flatMap((attachment: any) => attachment.content ?? [])
      : [])
  ];

  if (parts.length === 0)
    return typeof message.content === "string" ? message.content : "";

  const result: ModelContentPart[] = [];
  for (const part of parts) {
    if (part.type === "text" && part.text)
      result.push({ type: "text", text: part.text });
    else if (part.type === "image" && part.image)
      result.push({ type: "image", data: part.image });
  }

  if (result.every((part) => part.type === "text"))
    return result.map((part) => part.type === "text" ? part.text : "").join("\n");

  return result;
}

function textOf(content: Exclude<ModelContent, null>): string {
  return typeof content === "string"
    ? content
    : content
        .filter((part): part is Extract<ModelContentPart, { type: "text" }> => part.type === "text")
        .map((part) => part.text)
        .join("\n");
}

function withCommandTask(
  content: Exclude<ModelContent, null>,
  task: string
): Exclude<ModelContent, null> {
  if (typeof content === "string") return task;
  return [
    { type: "text", text: task },
    ...content.filter((part) => part.type === "image")
  ];
}

function parseCommand(message: string): { name: string; args: string } | undefined {
  const match = message.trim().match(/^\/(\S+)(?:\s+([\s\S]*))?$/);
  if (!match) return undefined;
  return { name: match[1].toLowerCase(), args: (match[2] ?? "").trim() };
}

function createToolCall(name: string, args: Record<string, unknown>): ModelToolCall {
  return {
    id: crypto.randomUUID(),
    name,
    arguments: args
  };
}

function formatSkills(skills: Awaited<ReturnType<typeof listSkills>>): string {
  if (skills.length === 0) return t("noSkills");
  return `${t("skillsTitle")}:\n\n${skills
    .map((skill) => `- \`/${skill.name}\` — ${skill.description}`)
    .join("\n")}`;
}

async function executeTool(call: ModelToolCall) {
  const tool = toolRegistry.get(call.name);
  if (!tool) throw new Error(`工具未注册：${call.name}`);
  return tool.execute(call.arguments);
}

function requiresApproval(toolName: string) {
  if (window.localStorage.getItem("aiassistant.ide:full-access") === "true")
    return false;

  const risk = toolRegistry.get(toolName)?.riskLevel ?? "write";
  return !["safe", "read"].includes(risk);
}

function toToolPart(call: ModelToolCall) {
  return {
    type: "tool-call" as const,
    toolCallId: call.id,
    toolName: call.name,
    args: call.arguments as any,
    argsText: JSON.stringify(call.arguments),
    approval: { id: call.id }
  };
}

export const agentAdapter: ChatModelAdapter = {
  async *run({ messages, abortSignal, unstable_getMessage }) {
    await ensureConfiguredRemoteMcpServersLoaded();
    await ensureConfiguredLocalMcpServersLoaded();
    await refreshBridgeTools();
    const config = await editorCommands.getConfig();
    const provider = getModelProvider(config.provider);
    const systemPrompt = await loadAgentSystemPrompt();

    let latestUserIndex = -1;
    for (let index = messages.length - 1; index >= 0; index--) {
      if (messages[index].role === "user") {
        latestUserIndex = index;
        break;
      }
    }

    const latestUserContent = latestUserIndex >= 0 ? contentOf(messages[latestUserIndex]) : "";
    const command = parseCommand(textOf(latestUserContent));
    const modelMessages: ModelMessage[] = [
      {
        role: "system",
        content: systemPrompt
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

      modelMessages[latestUserIndex + 1].content = withCommandTask(latestUserContent, skillTask);
      modelMessages.splice(1, 0, {
        role: "system",
        content: t("skillSystemPrompt", {
          name: skill.name,
          instructions: skill.instructions
        })
      });
    }

    if (decidedCalls.length > 0) {
      modelMessages.push({
        role: "assistant",
        content: null,
        toolCalls: decidedCalls.map((part: any) => ({
          id: part.toolCallId,
          name: part.toolName,
          arguments: part.args ?? JSON.parse(part.argsText || "{}")
        }))
      });

      for (const part of decidedCalls) {
        let result: unknown;
        if (part.approval.approved) {
          try {
            result = await executeTool({
              id: part.toolCallId,
              name: part.toolName,
              arguments: part.args ?? JSON.parse(part.argsText || "{}")
            });
          } catch (error) {
            result = { error: error instanceof Error ? error.message : String(error) };
          }
        } else {
          result = { error: part.approval.reason || "用户拒绝执行工具" };
        }

        modelMessages.push({
          role: "tool",
          toolCallId: part.toolCallId,
          content: JSON.stringify(result)
        });
      }
    }

    let visibleText = "";

    try {
      for (let step = 0; step < 8; step++) {
        const stream = provider.stream({
          config,
          messages: modelMessages,
          tools: toolRegistry.toProviderTools(),
          signal: abortSignal
        });
        let completion: ModelCompletion;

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

        const approvalCalls = completion.toolCalls.filter((call) => requiresApproval(call.name));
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

        modelMessages.push({
          role: "assistant",
          content: completion.text || null,
          toolCalls: completion.toolCalls
        });

        for (const call of completion.toolCalls) {
          visibleText += `\n\n> 正在执行工具：\`${call.name}\`…`;
          yield { content: [{ type: "text", text: visibleText }] };

          let result: unknown;
          try {
            result = await executeTool(call);
          } catch (error) {
            result = { error: error instanceof Error ? error.message : String(error) };
          }

          modelMessages.push({
            role: "tool",
            toolCallId: call.id,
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
