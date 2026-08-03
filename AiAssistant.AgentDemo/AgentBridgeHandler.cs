using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AiAssistant.AgentDemo
{

/// <summary>
/// IDE-specific operations. Each host IDE implements this small adapter.
/// </summary>
public interface IEditorHostAdapter
{
    object GetEditorContext();
    object ReadSelection();
    object ReadDocument();
    object InsertAtCursor(string code);
    object ReplaceSelection(string code);
    object FocusEditor();
    object GetDiagnostics();
    object OpenFile(string path);
    object SaveDocument();
}

/// <summary>
/// Shared Bridge handler. It owns generic workspace tools and delegates editor
/// operations to IEditorHostAdapter, so it never depends on a demo Main form.
/// </summary>
public sealed class AgentBridgeHandler : IWebViewBridgeHandler
{
    private readonly AgentConfig _config;
    private readonly IEditorHostAdapter _editor;
    private readonly string _workspaceRoot;
    private readonly Func<Func<Task<object>>, Task<object>> _uiDispatcher;
    private readonly McpStdioClientManager _mcpManager;
    public AgentToolRegistry Tools { get; private set; }

    public AgentBridgeHandler(
        AgentConfig config,
        IEditorHostAdapter editor,
        string workspaceRoot,
        Func<Func<Task<object>>, Task<object>> uiDispatcher = null,
        IToolAdapter toolAdapter = null)
    {
        _config = config;
        _editor = editor;
        _workspaceRoot = Path.GetFullPath(workspaceRoot);
        _uiDispatcher = uiDispatcher;
        _mcpManager = new McpStdioClientManager(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Web", "mcp.json"));
        Tools = new AgentToolRegistry();
        RegisterDefaultTools();
        if (toolAdapter != null)
            toolAdapter.RegisterTools(Tools);
    }

    public Task<object> HandleAsync(BridgeRequest request)
    {
        return HandleCoreAsync(request);
    }

    private async Task<object> HandleCoreAsync(BridgeRequest request)
    {
        if (request.Method == "get_config")
            return new
            {
                provider = _config.Provider,
                apiKey = _config.ApiKey,
                baseUrl = _config.BaseUrl,
                model = _config.Model
            };
        if (request.Method == "tools/list")
            return Tools.GetDefinitions();
        if (request.Method == "mcp/list_servers")
            return _mcpManager.GetEnabledServerIds();
        if (request.Method == "mcp/list_tools")
            return await _mcpManager.ListToolsAsync(GetString(request.Params, "serverId"));
        if (request.Method == "mcp/call_tool")
            return await _mcpManager.CallToolAsync(
                GetString(request.Params, "serverId"),
                GetString(request.Params, "name"),
                request.Params["arguments"] as JObject ?? new JObject());

        var toolName = request.Method;
        var arguments = request.Params;
        if (request.Method == "tools/call")
        {
            toolName = GetString(request.Params, "name");
            arguments = request.Params["arguments"] as JObject ?? new JObject();
        }

        AgentToolRegistration tool;
        if (!Tools.TryGet(toolName, out tool))
            throw new InvalidOperationException("未知 Bridge 方法或工具：" + toolName);

        if (tool.RequiresUiThread && _uiDispatcher != null)
            return await _uiDispatcher(() => tool.Execute(arguments));
        return await tool.Execute(arguments);
    }

    private void RegisterDefaultTools()
    {
        Register("get_editor_context", "获取当前编辑器的文件名、语言、光标和选区信息", EmptySchema(), "read", p => FromValue(_editor.GetEditorContext()), true);
        Register("read_selection", "读取当前编辑器选中的代码", EmptySchema(), "read", p => FromValue(_editor.ReadSelection()), true);
        Register("read_document", "读取当前编辑器的完整文档", EmptySchema(), "read", p => FromValue(_editor.ReadDocument()), true);
        Register("insert_at_cursor", "在编辑器当前光标处插入代码", Schema(new JProperty("code", StringProperty()), "code"), "write", p => FromValue(_editor.InsertAtCursor(GetString(p, "code"))), true);
        Register("replace_selection", "替换编辑器当前选中的代码", Schema(new JProperty("code", StringProperty()), "code"), "write", p => FromValue(_editor.ReplaceSelection(GetString(p, "code"))), true);
        Register("focus_editor", "聚焦当前编辑器", EmptySchema(), "safe", p => FromValue(_editor.FocusEditor()), true);
        Register("get_diagnostics", "获取当前编辑器诊断信息", EmptySchema(), "read", p => FromValue(_editor.GetDiagnostics()), true);
        Register("open_file", "打开工作区内文件到编辑器", Schema(new JProperty("path", StringProperty()), "path"), "write", p => FromValue(_editor.OpenFile(GetWorkspacePath(GetString(p, "path")))), true);
        Register("save_document", "保存当前编辑器文档", EmptySchema(), "write", p => FromValue(_editor.SaveDocument()), true);
        Register("read_file", "读取工作区内文件", Schema(new JProperty("path", StringProperty()), "path"), "read", ReadFileAsync);
        Register("write_file", "写入工作区内文件", Schema(new JProperty("path", StringProperty()), new JProperty("content", StringProperty()), "path", "content"), "write", WriteFileAsync);
        Register("search_files", "在工作区文件中搜索文本", Schema(new JProperty("query", StringProperty()), new JProperty("path", StringProperty()), new JProperty("maxResults", IntegerProperty()), "query"), "read", p => FromValue(SearchFiles(p)));
        Register("list_files", "列出工作区文件", Schema(new JProperty("path", StringProperty()), new JProperty("recursive", BooleanProperty())), "read", p => FromValue(ListFiles(p)));
        Register("run_command", "在工作区目录运行命令", Schema(new JProperty("command", StringProperty()), new JProperty("workingDirectory", StringProperty()), new JProperty("timeoutMs", IntegerProperty()), "command"), "execute", p => RunCommandAsync(p));
        Register("run_build", "运行 dotnet build", Schema(new JProperty("workingDirectory", StringProperty())), "execute", p => RunCommandAsync(p, "dotnet build"));
        Register("run_tests", "运行 dotnet test", Schema(new JProperty("workingDirectory", StringProperty())), "execute", p => RunCommandAsync(p, "dotnet test"));
    }

    private void Register(string name, string description, JObject schema, string risk, Func<JObject, Task<object>> execute, bool ui = false)
    {
        Tools.Register(name, description, schema, risk, execute, ui);
    }

    private static Task<object> FromValue(object value) { return Task.FromResult(value); }
    private static JObject EmptySchema() { return Schema(); }
    private static JObject StringProperty() { return new JObject { ["type"] = "string" }; }
    private static JObject IntegerProperty() { return new JObject { ["type"] = "integer" }; }
    private static JObject BooleanProperty() { return new JObject { ["type"] = "boolean" }; }
    private static JObject Schema(params object[] items)
    {
        var properties = new JObject();
        var required = new JArray();
        foreach (var item in items)
        {
            var property = item as JProperty;
            if (property != null) properties.Add(property);
            else required.Add((string)item);
        }
        var schema = new JObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        if (required.Count > 0) schema["required"] = required;
        return schema;
    }

    private async Task<object> ReadFileAsync(JObject parameters)
    {
        var path = GetWorkspacePath(GetString(parameters, "path"));
        var info = new FileInfo(path);
        if (info.Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("文件超过 2 MB，拒绝直接读取。");

        return new { path = ToWorkspacePath(path), text = await Task.Run(() => File.ReadAllText(path)) };
    }

    private async Task<object> WriteFileAsync(JObject parameters)
    {
        var path = GetWorkspacePath(GetString(parameters, "path"));
        var content = GetString(parameters, "content");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        await Task.Run(() => File.WriteAllText(path, content));
        return new { path = ToWorkspacePath(path), written = true, length = content.Length };
    }

    private object ListFiles(JObject parameters)
    {
        var path = GetWorkspacePath(GetOptionalString(parameters, "path") ?? ".");
        var recursive = GetOptionalBoolean(parameters, "recursive") ?? false;
        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var files = Directory.EnumerateFiles(path, "*", searchOption)
            .Where(IsAllowedPath)
            .Take(500)
            .Select(ToWorkspacePath)
            .ToArray();
        return new { path = ToWorkspacePath(path), files };
    }

    private object SearchFiles(JObject parameters)
    {
        var query = GetString(parameters, "query");
        var root = GetWorkspacePath(GetOptionalString(parameters, "path") ?? ".");
        var maxResults = Clamp(GetOptionalInt(parameters, "maxResults") ?? 50, 1, 200);
        var results = new List<object>();

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(IsAllowedPath))
        {
            if (results.Count >= maxResults) break;
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch { continue; }

            for (var index = 0; index < lines.Length && results.Count < maxResults; index++)
            {
                if (lines[index].IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    results.Add(new { path = ToWorkspacePath(file), line = index + 1, text = lines[index].Trim() });
            }
        }

        return new { query, results };
    }

    private async Task<object> RunCommandAsync(JObject parameters, string fixedCommand = null)
    {
        var command = fixedCommand ?? GetString(parameters, "command");
        var workingDirectory = GetWorkspacePath(GetOptionalString(parameters, "workingDirectory") ?? ".");
        var timeoutMs = Clamp(GetOptionalInt(parameters, "timeoutMs") ?? 30_000, 1_000, 120_000);
        var startInfo = new ProcessStartInfo
        {
            FileName = IsWindows() ? "cmd.exe" : "/bin/sh",
            Arguments = IsWindows() ? $"/d /s /c \"{command}\"" : $"-lc \"{command.Replace("\"", "\\\"")}\"",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using (var process = new Process { StartInfo = startInfo })
        {
            process.Start();
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            var exited = await Task.Run(() => process.WaitForExit(timeoutMs));
            if (!exited)
            {
                try { process.Kill(); } catch { }
                return new { command, timedOut = true, exitCode = -1, stdout = await outputTask, stderr = await errorTask };
            }

            return new { command, timedOut = false, exitCode = process.ExitCode, stdout = await outputTask, stderr = await errorTask };
        }
    }

    private bool IsAllowedPath(string path)
    {
        var relative = GetRelativePath(_workspaceRoot, path);
        return !relative.StartsWith("..", StringComparison.Ordinal) &&
            !relative.Split(Path.DirectorySeparatorChar).Any(part =>
                part.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("node_modules", StringComparison.OrdinalIgnoreCase));
    }

    private string GetWorkspacePath(string path)
    {
        var fullPath = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(_workspaceRoot, path));
        if (!IsAllowedPath(fullPath) && !string.Equals(fullPath, _workspaceRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("路径必须位于配置的工作区目录内。");
        return fullPath;
    }

    private string ToWorkspacePath(string path) => GetRelativePath(_workspaceRoot, path);

    private static bool IsWindows() => Environment.OSVersion.Platform == PlatformID.Win32NT;

    private static string GetRelativePath(string root, string path)
    {
        var rootUri = new Uri(AppendDirectorySeparator(root));
        var pathUri = new Uri(path);
        return Uri.UnescapeDataString(rootUri.MakeRelativeUri(pathUri).ToString())
            .Replace('/', Path.DirectorySeparatorChar);
    }

    private static string AppendDirectorySeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static string GetString(JObject element, string property) =>
        element[property]?.Value<string>() ?? throw new ArgumentException($"缺少参数：{property}");

    private static string GetOptionalString(JObject element, string property) =>
        element[property]?.Value<string>();

    private static int? GetOptionalInt(JObject element, string property) =>
        element[property]?.Value<int?>();

    private static bool? GetOptionalBoolean(JObject element, string property) =>
        element[property]?.Value<bool?>();

    private static int Clamp(int value, int minimum, int maximum) =>
        value < minimum ? minimum : value > maximum ? maximum : value;
}
}
