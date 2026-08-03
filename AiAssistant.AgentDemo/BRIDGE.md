# AiAssistant WebView Bridge 接入协议

前端构建产物负责：

- assistant-ui 界面
- Markdown 与代码高亮
- DeepSeek API 请求
- SSE 流式解析
- 对话状态
- Agent Loop
- Tool 定义和调度
- 普通 UI Command

宿主 IDE 只负责提供本地能力，不需要理解 assistant-ui 或 DeepSeek 协议。

Handler 与测试窗体分离：`AgentBridgeHandler.cs` 提供通用工具，`IEditorHostAdapter` 只保留不同 IDE 的编辑器差异。`Main.cs` 只是 Demo，接入其他 IDE 不需要复制它。

## 分发内容

接入另一个 WinForms IDE 时，至少需要：

```text
WidgetWebView.cs
WebViewBridge.cs
AgentBridgeHandler.cs
AgentConfig.cs
Web/
├─ index.html
└─ assets/
   ├─ index-*.js
   └─ index-*.css
```

项目需要引用：

```xml
<PackageReference Include="Microsoft.Web.WebView2" Version="1.0.2210.55" />
<PackageReference Include="Newtonsoft.Json" Version="13.0.1" />
<PackageReference Include="DockPanelSuite" Version="3.1.1" />
<PackageReference Include="DockPanelSuite.ThemeVS2015" Version="3.1.1" />
<PackageReference Include="Microsoft.NETFramework.ReferenceAssemblies.net45" Version="1.0.3">
  <PrivateAssets>all</PrivateAssets>
  <IncludeAssets>runtime; build; native; contentfiles; analyzers</IncludeAssets>
</PackageReference>
```

## C# 接口

宿主可以直接使用 `AgentBridgeHandler`，只实现编辑器适配器：

```csharp
var handler = new AgentBridgeHandler(
    AgentConfig.Load(),
    new MyEditorAdapter(editor),
    workspaceRoot);

var chat = new WidgetWebView { Dock = DockStyle.Fill, BridgeHandler = handler };
```

如果编辑器控件必须在 UI 线程操作，传入一个 UI dispatcher；通用文件和命令工具不会占用 UI 线程。

### `RunOnUiThreadAsync`

WebView2 收到 JavaScript Bridge 请求时，回调线程不一定是 WinForms UI 线程。凡是访问编辑器控件的适配器方法，都必须切换到 UI 线程；否则会触发 WinForms 的跨线程异常。

标准 WinForms 实现如下：

```csharp
private Task<object?> RunOnUiThreadAsync(Func<Task<object?>> operation)
{
    if (InvokeRequired)
    {
        var completion = new TaskCompletionSource<object?>();
        BeginInvoke(async () =>
        {
            try
            {
                completion.SetResult(await operation());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task;
    }

    return operation();
}
```

传入 Handler：

```csharp
var handler = new AgentBridgeHandler(
    config,
    new MyEditorAdapter(editor),
    workspaceRoot,
    RunOnUiThreadAsync);
```

如果 IDE 的 `EditorAdapter` 已经自行保证 UI 线程调用，可以省略最后一个参数。此时 Handler 会直接调用适配器；通用的文件、搜索和命令工具仍然可以正常执行。

底层接口仍然是 `IWebViewBridgeHandler`：

```csharp
public interface IWebViewBridgeHandler
{
    Task<object?> HandleAsync(BridgeRequest request);
}
```

然后交给控件：

```csharp
var chat = new WidgetWebView
{
    Dock = DockStyle.Fill,
    BridgeHandler = new MyIdeBridge(editor)
};
```

## 最小实现

```csharp
public sealed class MyIdeBridge : IWebViewBridgeHandler
{
    private readonly MyEditor _editor;

    public MyIdeBridge(MyEditor editor)
    {
        _editor = editor;
    }

    public Task<object?> HandleAsync(BridgeRequest request)
    {
        object? result = request.Method switch
        {
            "get_config" => new
            {
                apiKey = LoadApiKey(),
                baseUrl = "https://api.deepseek.com",
                model = "deepseek-v4-flash"
            },

            "get_editor_context" => new
            {
                language = _editor.Language,
                fileName = _editor.FileName,
                cursor = _editor.CursorPosition,
                selectionLength = _editor.SelectionLength
            },

            "read_selection" => new
            {
                text = _editor.SelectedText
            },

            "read_document" => new
            {
                text = _editor.Text,
                fileName = _editor.FileName
            },

            "insert_at_cursor" =>
                InsertAtCursor(GetString(request.Params, "code")),

            "replace_selection" =>
                ReplaceSelection(GetString(request.Params, "code")),

            "focus_editor" => FocusEditor(),

            _ => throw new InvalidOperationException(
                $"未知 Bridge 方法：{request.Method}")
        };

        return Task.FromResult(result);
    }
}
```

## 消息格式

前端请求：

```json
{
  "kind": "request",
  "id": "唯一请求 ID",
  "method": "read_selection",
  "params": {}
}
```

成功响应：

```json
{
  "kind": "response",
  "id": "对应请求 ID",
  "ok": true,
  "result": {
    "text": "当前选中的代码"
  },
  "error": null
}
```

失败响应：

```json
{
  "kind": "response",
  "id": "对应请求 ID",
  "ok": false,
  "result": null,
  "error": "错误说明"
}
```

JavaScript Bridge 会根据 `id` 将响应还原成对应 Promise。

## 标准方法

### `get_config`

返回模型配置：

```json
{
  "apiKey": "...",
  "baseUrl": "https://api.deepseek.com",
  "model": "deepseek-v4-flash"
}
```

### `get_editor_context`

返回当前编辑器上下文：

```json
{
  "language": "csharp",
  "fileName": "Program.cs",
  "cursor": 120,
  "selectionLength": 35
}
```

### `read_selection`

返回当前选区：

```json
{
  "text": "return price * count;",
  "start": 100,
  "length": 21
}
```

### `read_document`

返回完整文档：

```json
{
  "text": "...",
  "fileName": "Program.cs"
}
```

### `insert_at_cursor`

参数：

```json
{
  "code": "要插入的代码"
}
```

### `replace_selection`

参数：

```json
{
  "code": "替换后的代码"
}
```

### `focus_editor`

聚焦宿主编辑器，无参数。

### 通用工作区工具

以下工具由 `AgentBridgeHandler` 统一提供，路径只能位于 `workspaceRoot` 内：

- `read_file(path)`
- `write_file(path, content)`
- `search_files(query, path?, maxResults?)`
- `list_files(path?, recursive?)`
- `run_command(command, workingDirectory?, timeoutMs?)`
- `run_build(workingDirectory?)`
- `run_tests(workingDirectory?)`

MCP 工具不需要逐个加入 `AgentBridgeHandler`。本地 stdio MCP 只通过通用的 `mcp/list_tools`、`mcp/call_tool` Bridge 方法转发；远程 HTTP MCP 由前端直接连接。完整接入方法见 [MCP.md](MCP.md)。

### 编辑器适配器工具

以下工具由 `IEditorHostAdapter` 实现：

- `get_diagnostics`
- `open_file(path)`
- `save_document`

## UI Command 与 Agent Tool

普通代码块按钮和 Agent Tool 共用同一个 Bridge 方法：

```text
用户点击代码块按钮 ─┐
                    ├─ insert_at_cursor → IDE
模型调用 Tool ──────┘
```

区别仅在发起者：

- UI Command 由用户点击发起。
- Agent Tool 由模型决定调用，并可在前端要求用户确认。

## 扩展方法

其他 IDE 可以继续增加：

- `get_diagnostics`
- `get_open_documents`
- `open_file`
- `apply_workspace_edit`
- `format_document`
- `save_document`
- `run_build`
- `run_tests`

新增 IDE 工具时只需注册到 `AgentToolRegistry`，前端会通过 `tools/list` 自动发现，不再修改前端固定工具定义。第三方通用能力优先通过 MCP 接入，参见 [MCP.md](MCP.md)。

## 安全边界

当前 WebView2 是插件专用实例，并关闭了浏览器 CORS：

```text
--disable-web-security --disable-features=OutOfBlinkCors
```

因此应遵守：

- 前端资源必须本地打包。
- 不从 CDN 加载 JavaScript。
- 不允许导航到 `agent-ui.local` 以外的页面。
- 禁止新窗口。
- 不渲染不受信任的原始 HTML。
- 写入、替换、保存、执行命令等操作应在前端要求用户确认。
