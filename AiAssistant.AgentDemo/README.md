# AiAssistant.AgentDemo

这是一个独立的 WinForms + WebView2 + assistant-ui 集成示例。

## 项目边界

- `Main.cs`：测试窗体和 `RichTextBox` 编辑器。
- `WidgetWebView.cs`：加载前端资源并连接消息桥。
- `WebViewBridge.cs`：定义 Promise/RPC 消息格式。
- `Web/`：assistant-ui、DeepSeek Agent Loop、Markdown 和编辑器命令前端。

前端 Thread 使用 assistant-ui 官方 primitives，包含文件拖放/选择、附件预览、浏览器语音输入、消息编辑、分支切换、重新生成、停止生成和滚动到底部。文本附件会作为上下文发送给模型；图片附件需要当前配置的 DeepSeek 模型具备图片输入能力。

语音输入基于 Web Speech API。`WidgetWebView` 只会为 `https://agent-ui.local` 自动允许麦克风权限；如果当前 WebView2 Runtime/Windows 环境不提供 Speech Recognition，assistant-ui 会自动隐藏语音按钮。

## 配置

在 `config.json` 中填写 DeepSeek API Key：

```json
{
  "ApiKey": "你的密钥",
  "BaseUrl": "https://api.deepseek.com",
  "Model": "deepseek-v4-flash"
}
```

如需使用 Pro 模型，将 `Model` 改为 `deepseek-v4-pro`。

## 构建

```powershell
cd AiAssistant.AgentDemo\Web
npm install
npm run build

cd ..\..
dotnet build AiAssistant.AgentDemo\AiAssistant.AgentDemo.csproj
```

安装过前端依赖后，MSBuild 会在编译 WinForms 项目前自动运行前端构建。

## Bridge 工具

- `get_editor_context`
- `read_selection`
- `read_document`
- `insert_at_cursor`
- `replace_selection`
- `focus_editor`

读取操作由 Agent 自动执行；插入和替换操作会先显示用户确认。

## MCP

项目已经提供 Bridge、本地 MCP 和远程 MCP 共用的前端工具注册表。具体的本地 stdio 与远程 HTTP 接入步骤见 [MCP.md](MCP.md)。
