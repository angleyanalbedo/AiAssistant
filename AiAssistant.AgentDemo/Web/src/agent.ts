import type { ChatModelAdapter } from "@assistant-ui/react";
import { editorCommands } from "./bridge";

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

const genericToolDefinitions = [
  ["read_file", "读取工作区内文件", { path: { type: "string" } }],
  ["write_file", "写入工作区内文件", { path: { type: "string" }, content: { type: "string" } }],
  ["search_files", "在工作区文件中搜索文本", { query: { type: "string" }, path: { type: "string" }, maxResults: { type: "integer" } }],
  ["list_files", "列出工作区文件", { path: { type: "string" }, recursive: { type: "boolean" } }],
  ["run_command", "在工作区目录运行命令", { command: { type: "string" }, workingDirectory: { type: "string" }, timeoutMs: { type: "integer" } }],
  ["run_build", "运行 dotnet build", { workingDirectory: { type: "string" } }],
  ["run_tests", "运行 dotnet test", { workingDirectory: { type: "string" } }],
  ["get_diagnostics", "获取当前编辑器诊断信息", {}],
  ["open_file", "打开工作区内文件到编辑器", { path: { type: "string" } }],
  ["save_document", "保存当前编辑器文档", {}],
  ["get_config", "读取当前模型配置", {}],
  ["focus_editor", "聚焦当前编辑器", {}]
].map(([name, description, properties]) => ({
  type: "function",
  function: {
    name,
    description,
    parameters: { type: "object", properties, additionalProperties: false }
  }
}));

const tools = [
  {
    type: "function",
    function: {
      name: "get_editor_context",
      description: "获取当前 WinForms 编辑器的文件名、语言、光标和选区信息",
      parameters: { type: "object", properties: {}, additionalProperties: false }
    }
  },
  {
    type: "function",
    function: {
      name: "read_selection",
      description: "读取当前编辑器选中的代码；分析或修改选区前应先调用",
      parameters: { type: "object", properties: {}, additionalProperties: false }
    }
  },
  {
    type: "function",
    function: {
      name: "read_document",
      description: "读取当前编辑器的完整文档",
      parameters: { type: "object", properties: {}, additionalProperties: false }
    }
  },
  {
    type: "function",
    function: {
      name: "insert_at_cursor",
      description: "在 WinForms 编辑器当前光标处插入代码",
      parameters: {
        type: "object",
        properties: { code: { type: "string", description: "要插入的代码" } },
        required: ["code"],
        additionalProperties: false
      }
    }
  },
  {
    type: "function",
    function: {
      name: "replace_selection",
      description: "替换 WinForms 编辑器当前选中的代码",
      parameters: {
        type: "object",
        properties: { code: { type: "string", description: "替换后的代码" } },
        required: ["code"],
        additionalProperties: false
      }
    }
  },
  ...genericToolDefinitions
];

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
  const args = JSON.parse(call.function.arguments || "{}");

  switch (call.function.name) {
    case "get_config":
      return editorCommands.getConfig();
    case "focus_editor":
      return editorCommands.focusEditor();
    case "get_diagnostics":
      return editorCommands.getDiagnostics();
    case "open_file":
      return editorCommands.openFile(args.path);
    case "save_document":
      return editorCommands.saveDocument();
    case "read_file":
      return editorCommands.readFile(args.path);
    case "write_file":
      return editorCommands.writeFile(args.path, args.content);
    case "search_files":
      return editorCommands.searchFiles(args.query, args.path, args.maxResults);
    case "list_files":
      return editorCommands.listFiles(args.path, args.recursive);
    case "run_command":
      return editorCommands.runCommand(args.command, args.workingDirectory, args.timeoutMs);
    case "run_build":
      return editorCommands.runBuild(args.workingDirectory);
    case "run_tests":
      return editorCommands.runTests(args.workingDirectory);
    case "get_editor_context":
      return editorCommands.getContext();
    case "read_selection":
      return editorCommands.readSelection();
    case "read_document":
      return editorCommands.readDocument();
    case "insert_at_cursor":
      return editorCommands.insertAtCursor(args.code);
    case "replace_selection":
      return editorCommands.replaceSelection(args.code);
    default:
      throw new Error(`未知工具：${call.function.name}`);
  }
}

function requiresApproval(toolName: string) {
  if (window.localStorage.getItem("aiassistant.ide:full-access") === "true")
    return false;

  return [
    "insert_at_cursor", "replace_selection", "write_file", "run_command",
    "run_build", "run_tests", "open_file", "save_document"
  ].includes(toolName);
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
        tools,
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
