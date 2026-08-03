type PendingRequest = {
  resolve: (value: unknown) => void;
  reject: (reason: Error) => void;
  timer: number;
};

const pending = new Map<string, PendingRequest>();
const isWebView = Boolean(window.chrome?.webview);

window.chrome?.webview?.addEventListener("message", (event) => {
  const message = event.data;
  if (message?.kind !== "response") return;

  const request = pending.get(message.id);
  if (!request) return;

  clearTimeout(request.timer);
  pending.delete(message.id);

  if (message.ok) request.resolve(message.result);
  else request.reject(new Error(message.error || "WinForms Bridge 调用失败"));
});

function mockResult(method: string) {
  if (method === "get_config") {
    return {
      provider: "openai-compatible",
      apiKey: "",
      baseUrl: "https://api.deepseek.com",
      model: "deepseek-v4-flash"
    };
  }
  if (method === "get_editor_context") {
    return { language: "csharp", fileName: "Program.cs", cursor: 0, selectionLength: 0 };
  }
  if (method === "read_selection") {
    return { text: "return price * count;", start: 0, length: 21 };
  }
  if (method === "tools/list") return [];
  if (method === "mcp/list_servers") return [];
  if (method === "mcp/list_tools") return { tools: [] };
  return { mock: true };
}

export function invokeHost<T>(method: string, params: unknown = {}): Promise<T> {
  if (!isWebView) return Promise.resolve(mockResult(method) as T);

  const id = crypto.randomUUID();
  return new Promise<T>((resolve, reject) => {
    const timer = window.setTimeout(() => {
      pending.delete(id);
      reject(new Error(`Bridge 调用超时：${method}`));
    }, 30000);

    pending.set(id, {
      resolve: resolve as (value: unknown) => void,
      reject,
      timer
    });

    window.chrome!.webview!.postMessage({
      kind: "request",
      id,
      method,
      params
    });
  });
}

export const editorCommands = {
  getConfig: () => invokeHost<{
    provider: string;
    apiKey: string;
    baseUrl: string;
    model: string;
  }>("get_config"),
  getContext: () => invokeHost("get_editor_context"),
  readSelection: () => invokeHost<{ text: string }>("read_selection"),
  readDocument: () => invokeHost<{ text: string }>("read_document"),
  insertAtCursor: (code: string) => invokeHost("insert_at_cursor", { code }),
  replaceSelection: (code: string) => invokeHost("replace_selection", { code }),
  focusEditor: () => invokeHost("focus_editor"),
  getDiagnostics: () => invokeHost("get_diagnostics"),
  openFile: (path: string) => invokeHost("open_file", { path }),
  saveDocument: () => invokeHost("save_document"),
  readFile: (path: string) => invokeHost("read_file", { path }),
  writeFile: (path: string, content: string) => invokeHost("write_file", { path, content }),
  searchFiles: (query: string, path?: string, maxResults?: number) =>
    invokeHost("search_files", { query, path, maxResults }),
  listFiles: (path?: string, recursive?: boolean) =>
    invokeHost("list_files", { path, recursive }),
  runCommand: (command: string, workingDirectory?: string, timeoutMs?: number) =>
    invokeHost("run_command", { command, workingDirectory, timeoutMs }),
  runBuild: (workingDirectory?: string) => invokeHost("run_build", { workingDirectory }),
  runTests: (workingDirectory?: string) => invokeHost("run_tests", { workingDirectory }),
  listTools: () => invokeHost<Array<{
    name: string;
    description: string;
    parameters: Record<string, unknown>;
    riskLevel: "safe" | "read" | "write" | "execute" | "external" | "destructive";
  }>>("tools/list"),
  callTool: (name: string, args: Record<string, unknown>) =>
    invokeHost("tools/call", { name, arguments: args })
};

export const localMcpCommands = {
  listServers: () => invokeHost<string[]>("mcp/list_servers"),
  listTools: (serverId: string) => invokeHost<{
    tools: Array<{
      name: string;
      description?: string;
      inputSchema: Record<string, unknown>;
      riskLevel?: "safe" | "read" | "write" | "execute" | "external" | "destructive";
    }>;
  }>("mcp/list_tools", { serverId }),
  callTool: (serverId: string, name: string, args: Record<string, unknown>) =>
    invokeHost("mcp/call_tool", { serverId, name, arguments: args })
};
