import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StreamableHTTPClientTransport } from "@modelcontextprotocol/sdk/client/streamableHttp.js";
import type { RiskLevel } from "./toolRegistry";
import { registerRemoteMcpTools, unregisterRemoteMcpServer } from "./toolRegistry";

type RemoteServerConfig = {
  enabled?: boolean;
  transport: "http";
  url: string;
  headers?: Record<string, string>;
  toolPolicies?: Record<string, RiskLevel>;
};

type McpConfig = {
  mcpServers?: Record<string, RemoteServerConfig | { transport: string; enabled?: boolean }>;
};

type ConnectedRemoteServer = {
  client: Client;
  config: RemoteServerConfig;
};

const clients = new Map<string, ConnectedRemoteServer>();
let loading: Promise<void> | undefined;

async function registerServerTools(serverId: string, connected: ConnectedRemoteServer) {
  const result = await connected.client.listTools();
  const policies = connected.config.toolPolicies ?? {};

  registerRemoteMcpTools(
    serverId,
    result.tools.map((tool) => ({
      name: tool.name,
      description: tool.description ?? tool.name,
      parameters: tool.inputSchema as Record<string, unknown>,
      riskLevel: policies[tool.name] ?? "external"
    })),
    async (id, name, args) => {
      const active = clients.get(id);
      if (!active) throw new Error(`远程 MCP 未连接：${id}`);
      return active.client.callTool({ name, arguments: args });
    }
  );
}

export async function connectRemoteMcpServer(serverId: string, config: RemoteServerConfig) {
  await disconnectRemoteMcpServer(serverId);

  const client = new Client(
    { name: "aiassistant-webview", version: "1.0.0" },
    { capabilities: {} }
  );
  const transport = new StreamableHTTPClientTransport(new URL(config.url), {
    requestInit: { headers: config.headers }
  });

  await client.connect(transport);
  const connected = { client, config };
  clients.set(serverId, connected);
  await registerServerTools(serverId, connected);
}

export async function disconnectRemoteMcpServer(serverId: string) {
  unregisterRemoteMcpServer(serverId);
  const connected = clients.get(serverId);
  clients.delete(serverId);
  if (connected) await connected.client.close();
}

export async function loadConfiguredRemoteMcpServers() {
  let response: Response;
  try {
    response = await fetch("./mcp.json", { cache: "no-store" });
  } catch {
    return;
  }
  if (!response.ok) return;

  const config = await response.json() as McpConfig;
  for (const [serverId, value] of Object.entries(config.mcpServers ?? {})) {
    if (value.enabled === false || value.transport !== "http") continue;
    try {
      await connectRemoteMcpServer(serverId, value as RemoteServerConfig);
    } catch (error) {
      console.error(`远程 MCP 连接失败：${serverId}`, error);
    }
  }
}

export function ensureConfiguredRemoteMcpServersLoaded() {
  if (!loading) loading = loadConfiguredRemoteMcpServers();
  return loading;
}

export async function disconnectAllRemoteMcpServers() {
  await Promise.all([...clients.keys()].map(disconnectRemoteMcpServer));
  loading = undefined;
}
