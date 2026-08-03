import { editorCommands } from "./bridge";

export type ToolSource = "bridge" | "local-mcp" | "remote-mcp";
export type RiskLevel = "safe" | "read" | "write" | "execute" | "external" | "destructive";

export type DiscoveredTool = {
  name: string;
  description: string;
  parameters: Record<string, unknown>;
  riskLevel?: RiskLevel;
};

export type RegisteredTool = DiscoveredTool & {
  modelName: string;
  originalName: string;
  source: ToolSource;
  serverId?: string;
  execute: (args: Record<string, unknown>) => Promise<unknown>;
};

function safeName(value: string) {
  return value.replace(/[^a-zA-Z0-9_-]/g, "_");
}

class RuntimeToolRegistry {
  private readonly tools = new Map<string, RegisteredTool>();

  register(tool: RegisteredTool) {
    const existing = this.tools.get(tool.modelName);
    if (existing && (existing.source !== tool.source || existing.serverId !== tool.serverId))
      throw new Error(`工具模型名称冲突：${tool.modelName}`);
    this.tools.set(tool.modelName, tool);
  }

  removeSource(source: ToolSource, serverId?: string) {
    for (const [name, tool] of this.tools) {
      if (tool.source === source && (serverId === undefined || tool.serverId === serverId))
        this.tools.delete(name);
    }
  }

  get(modelName: string) {
    return this.tools.get(modelName);
  }

  list() {
    return [...this.tools.values()];
  }

  toModelTools() {
    return [...this.tools.values()].map((tool) => ({
      type: "function",
      function: {
        name: tool.modelName,
        description: tool.description,
        parameters: tool.parameters
      }
    }));
  }
}

export const toolRegistry = new RuntimeToolRegistry();

export async function refreshBridgeTools() {
  const tools = await editorCommands.listTools();
  toolRegistry.removeSource("bridge");
  for (const tool of tools) {
    toolRegistry.register({
      ...tool,
      modelName: `ide__${safeName(tool.name)}`,
      originalName: tool.name,
      source: "bridge",
      execute: (args) => editorCommands.callTool(tool.name, args)
    });
  }
}

export function registerLocalMcpTools(
  serverId: string,
  tools: DiscoveredTool[],
  callTool: (serverId: string, name: string, args: Record<string, unknown>) => Promise<unknown>
) {
  toolRegistry.removeSource("local-mcp", serverId);
  for (const tool of tools) {
    toolRegistry.register({
      ...tool,
      riskLevel: tool.riskLevel ?? "external",
      modelName: `local_${safeName(serverId)}__${safeName(tool.name)}`,
      originalName: tool.name,
      serverId,
      source: "local-mcp",
      execute: (args) => callTool(serverId, tool.name, args)
    });
  }
}

export function registerRemoteMcpTools(
  serverId: string,
  tools: DiscoveredTool[],
  callTool: (serverId: string, name: string, args: Record<string, unknown>) => Promise<unknown>
) {
  toolRegistry.removeSource("remote-mcp", serverId);
  for (const tool of tools) {
    toolRegistry.register({
      ...tool,
      riskLevel: tool.riskLevel ?? "external",
      modelName: `remote_${safeName(serverId)}__${safeName(tool.name)}`,
      originalName: tool.name,
      serverId,
      source: "remote-mcp",
      execute: (args) => callTool(serverId, tool.name, args)
    });
  }
}

export function unregisterLocalMcpServer(serverId: string) {
  toolRegistry.removeSource("local-mcp", serverId);
}

export function unregisterRemoteMcpServer(serverId: string) {
  toolRegistry.removeSource("remote-mcp", serverId);
}
