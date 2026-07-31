# AiAssistant.AgentDemo

这是一个独立的 WinForms + WebView2 + assistant-ui 集成示例。

## 项目边界

- `Main.cs`：测试窗体和 `RichTextBox` 编辑器。
- `WidgetWebView.cs`：加载前端资源并连接消息桥。
- `WebViewBridge.cs`：定义 Promise/RPC 消息格式。
- `Web/`：assistant-ui、DeepSeek Agent Loop、Markdown 和编辑器命令前端。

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
