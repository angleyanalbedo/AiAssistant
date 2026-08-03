import { localMcpCommands } from "./bridge";
import { registerLocalMcpTools } from "./toolRegistry";

let loading: Promise<void> | undefined;

export async function loadConfiguredLocalMcpServers() {
  const serverIds = await localMcpCommands.listServers();
  for (const serverId of serverIds) {
    try {
      const result = await localMcpCommands.listTools(serverId);
      registerLocalMcpTools(
        serverId,
        result.tools.map((tool) => ({
          name: tool.name,
          description: tool.description ?? tool.name,
          parameters: tool.inputSchema,
          riskLevel: tool.riskLevel ?? "external"
        })),
        (id, name, args) => localMcpCommands.callTool(id, name, args)
      );
    } catch (error) {
      console.error(`本地 MCP 连接失败：${serverId}`, error);
    }
  }
}

export function ensureConfiguredLocalMcpServersLoaded() {
  if (!loading) loading = loadConfiguredLocalMcpServers();
  return loading;
}
