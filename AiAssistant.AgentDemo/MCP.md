# MCP 接入指南

本文说明如何在当前 WinForms + WebView2 架构中增加 MCP Server。项目已经内置本地 stdio 和远程 Streamable HTTP 两种 Transport，增加服务器通常只需修改 `Web/mcp.json`。

## 当前架构

模型看到的工具名称带有来源命名空间：

```text
ide__read_selection                 WebView2 Bridge 工具
local_filesystem__read_file         本地 stdio MCP 工具
remote_github__search_repositories  远程 HTTP MCP 工具
```

前缀只保证模型工具名称唯一。执行时不会解析前缀，而是查询 `Web/src/toolRegistry.ts` 保存的 `source`、`serverId`、`originalName` 和执行函数。

```text
DeepSeek tool_calls
        ↓
前端 Tool Registry
        ↓ 审批策略
        ├─ bridge     → WebView2 Bridge → C# IDE API
        ├─ local-mcp  → WebView2 Bridge → C# MCP Client → stdio Server
        └─ remote-mcp → Web 前端 HTTP MCP Client → Remote Server
```

## 风险等级

每个工具都必须提供以下风险等级之一：

| 等级 | 默认行为 |
|---|---|
| `safe` | 直接执行 |
| `read` | 直接执行 |
| `write` | 审计模式下确认 |
| `execute` | 审计模式下确认 |
| `external` | 审计模式下确认 |
| `destructive` | 审计模式下确认 |

第三方 MCP 工具没有本地策略时应使用 `external`，不要根据 MCP Server 自己的描述直接认定为安全。

## 一、本地 stdio MCP

浏览器不能启动本地进程或访问 stdin/stdout。因此本地 MCP 由 C# 实现通用 Client，但具体工具仍由外部 MCP Server 实现。

### 1. 配置服务器

建议在程序目录增加 `mcp.json`：

```json
{
  "mcpServers": {
    "filesystem": {
      "transport": "stdio",
      "command": "npx",
      "args": [
        "-y",
        "@modelcontextprotocol/server-filesystem",
        "D:\\source\\repos"
      ],
      "toolPolicies": {
        "read_file": "read",
        "list_directory": "read",
        "write_file": "write"
      }
    }
  }
}
```

不要把密码或访问令牌提交到仓库。敏感值应从环境变量或 IDE 的安全配置读取。

### 2. C# 通用 MCP Manager

C# 层已经通过 `McpStdioClientManager.cs` 实现以下职责：

```csharp
public interface IMcpClientManager
{
    Task<object> ConnectAsync(string serverId);
    Task<object> ListToolsAsync(string serverId);
    Task<object> CallToolAsync(
        string serverId,
        string toolName,
        JObject arguments);
    Task<object> DisconnectAsync(string serverId);
}
```

它负责 MCP 的 `initialize`、`tools/list`、`tools/call` 和进程生命周期，不为 `read_file`、`github_search` 等具体工具编写 C# 方法。

`AgentBridgeHandler.HandleCoreAsync` 已提供通用 Bridge 路由：

```csharp
if (request.Method == "mcp/list_tools")
{
    return await _mcpManager.ListToolsAsync(
        GetString(request.Params, "serverId"));
}

if (request.Method == "mcp/call_tool")
{
    return await _mcpManager.CallToolAsync(
        GetString(request.Params, "serverId"),
        GetString(request.Params, "name"),
        request.Params["arguments"] as JObject ?? new JObject());
}
```

建议同时实现 `mcp/connect`、`mcp/disconnect` 和 `mcp/list_servers`，不要在本机监听 HTTP 端口。

### 3. 前端 Bridge 方法

`Web/src/bridge.ts` 已提供：

```ts
export const localMcpCommands = {
  listTools: (serverId: string) => invokeHost<{
    tools: Array<{
      name: string;
      description?: string;
      inputSchema: Record<string, unknown>;
    }>;
  }>("mcp/list_tools", { serverId }),

  callTool: (
    serverId: string,
    name: string,
    args: Record<string, unknown>
  ) => invokeHost("mcp/call_tool", {
    serverId,
    name,
    arguments: args
  })
};
```

### 4. 自动发现并注册全部工具

`Web/src/localMcp.ts` 会自动读取 C# 返回的 stdio Server，连接成功后调用 `tools/list`，不需要逐个硬编码。

```ts
import { localMcpCommands } from "./bridge";
import { registerLocalMcpTools } from "./toolRegistry";

export async function loadLocalMcpServer(serverId: string) {
  const result = await localMcpCommands.listTools(serverId);

  registerLocalMcpTools(
    serverId,
    result.tools.map((tool) => ({
      name: tool.name,
      description: tool.description ?? tool.name,
      parameters: tool.inputSchema,
      riskLevel: "external"
    })),
    (id, name, args) => localMcpCommands.callTool(id, name, args)
  );
}
```

如果配置中存在 `toolPolicies`，应使用配置值覆盖上例的 `external`。

## 二、远程 HTTP MCP

远程 MCP 可以直接放在 Web 前端，不依赖 C#，但服务器必须支持浏览器使用的 Streamable HTTP、HTTPS 和正确的 CORS。

### 1. 建立客户端连接

项目使用官方 `@modelcontextprotocol/sdk`，实现位于 `Web/src/remoteMcp.ts`。其客户端具备以下最小接口：

```ts
export type RemoteMcpClient = {
  listTools(): Promise<{
    tools: Array<{
      name: string;
      description?: string;
      inputSchema: Record<string, unknown>;
    }>;
  }>;

  callTool(request: {
    name: string;
    arguments: Record<string, unknown>;
  }): Promise<unknown>;

  close?(): Promise<void>;
};
```

客户端需要先完成 MCP `initialize`，然后才能调用 `tools/list`。

### 2. 注册远程工具

```ts
import { registerRemoteMcpTools } from "./toolRegistry";

const remoteClients = new Map<string, RemoteMcpClient>();

export async function loadRemoteMcpServer(
  serverId: string,
  client: RemoteMcpClient
) {
  remoteClients.set(serverId, client);
  const result = await client.listTools();

  registerRemoteMcpTools(
    serverId,
    result.tools.map((tool) => ({
      name: tool.name,
      description: tool.description ?? tool.name,
      parameters: tool.inputSchema,
      riskLevel: "external"
    })),
    async (id, name, args) => {
      const activeClient = remoteClients.get(id);
      if (!activeClient) throw new Error(`远程 MCP 未连接：${id}`);
      return activeClient.callTool({ name, arguments: args });
    }
  );
}
```

OAuth Token 不应放进 DeepSeek messages、工具参数或工具结果；只用于 MCP HTTP 请求头。

## 三、加载时机

推荐启动顺序：

```text
读取 MCP 配置
  → 连接服务器
  → initialize
  → tools/list
  → registerLocalMcpTools/registerRemoteMcpTools
  → 用户发送消息
```

可以在 React 根组件中加载：

```ts
useEffect(() => {
  void loadConfiguredMcpServers();
  return () => void disconnectAllMcpServers();
}, []);
```

如果服务器工具列表发生变化，重新调用相应的注册函数即可；注册函数会替换同一 `source + serverId` 下的旧工具。

## 四、卸载服务器

断开 MCP 时还要从模型工具目录移除。可在 `toolRegistry.ts` 中公开：

```ts
export function unregisterLocalMcpServer(serverId: string) {
  toolRegistry.removeSource("local-mcp", serverId);
}

export function unregisterRemoteMcpServer(serverId: string) {
  toolRegistry.removeSource("remote-mcp", serverId);
}
```

随后关闭 MCP Client 或终止由该 Client 启动的 stdio 子进程。

## 五、安全要求

- 本地 MCP 子进程使用参数数组启动，不拼接 shell 命令。
- 明确限制工作区路径和允许启动的 MCP Server。
- 第三方 MCP 工具默认标记为 `external`。
- 参数必须按照 `inputSchema` 校验后才能执行。
- 审批 UI 是交互层，C# 和 MCP Client 仍需实施硬权限边界。
- 完全模式可以跳过交互审批，但不应绕过路径、进程、网络和凭据限制。
- 日志至少记录 `source`、`serverId`、`originalName`、参数摘要、结果状态和耗时。

## 六、当前完成情况

| 能力 | 状态 |
|---|---|
| Bridge 动态 `tools/list`/`tools/call` | 已完成 |
| 前端统一 Tool Registry | 已完成 |
| `ide__*` 工具注册和执行 | 已完成 |
| 本地 MCP 注册入口 | 已完成 |
| 远程 MCP 注册入口 | 已完成 |
| C# stdio MCP Client | 已完成 |
| 前端 Streamable HTTP MCP Client | 已完成 |
| MCP 配置界面 | 尚未实现 |

本地 Server 在第一次发送消息前按需启动，远程 Server 同时在第一次发送消息前连接。修改配置后需要重新加载 WebView 或重启插件窗口。
