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
    object Edit(string code, int start, int length, string section);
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
    private readonly Func<string> _workspaceRootProvider;
    private readonly Func<Func<Task<object>>, Task<object>> _uiDispatcher;
    private readonly McpStdioClientManager _mcpManager;
    public AgentToolRegistry Tools { get; private set; }

    public AgentBridgeHandler(
        AgentConfig config,
        IEditorHostAdapter editor,
        string workspaceRoot,
        Func<Func<Task<object>>, Task<object>> uiDispatcher = null,
        IToolAdapter toolAdapter = null)
        : this(config, editor, () => workspaceRoot, uiDispatcher, toolAdapter)
    {
    }

    public AgentBridgeHandler(
        AgentConfig config,
        IEditorHostAdapter editor,
        Func<string> workspaceRootProvider,
        Func<Func<Task<object>>, Task<object>> uiDispatcher = null,
        IToolAdapter toolAdapter = null)
    {
        _config = config;
        _workspaceRootProvider = workspaceRootProvider ?? throw new ArgumentNullException("workspaceRootProvider");
        _uiDispatcher = uiDispatcher;
        _mcpManager = new McpStdioClientManager(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Web", "mcp.json"));
        Tools = new AgentToolRegistry();
        RegisterDefaultTools();
        if (toolAdapter != null)
            toolAdapter.RegisterTools(Tools);
    }

    public AgentBridgeHandler(
        AgentConfig config,
        Func<string> workspaceRootProvider,
        Func<Func<Task<object>>, Task<object>> uiDispatcher = null,
        params IToolAdapter[] toolAdapters)
        : this(config, (IEditorHostAdapter)null, workspaceRootProvider, uiDispatcher, null)
    {
        if (toolAdapters == null) return;
        foreach (var adapter in toolAdapters)
            if (adapter != null) adapter.RegisterTools(Tools);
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
        // IDE-specific tools are registered by IToolAdapter implementations.
        // The generic bridge exposes the current workspace context and command.
        Register("get_workspace_context", "获取当前工作区目录", EmptySchema(), "read", p => FromValue(GetWorkspaceContext()));
        Register("run_command", "在工作区目录运行命令", Schema(new JProperty("command", StringProperty()), new JProperty("workingDirectory", StringProperty()), new JProperty("timeoutMs", IntegerProperty()), "command"), "execute", p => RunCommandAsync(p));
    }

    private object GetWorkspaceContext()
    {
        var root = GetWorkspaceRoot();
        return new
        {
            workspace = root,
            exists = Directory.Exists(root),
            name = new DirectoryInfo(root).Name
        };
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
    private static JObject SectionProperty() { return new JObject { ["type"] = "string", ["enum"] = new JArray("variables", "code") }; }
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
        var relative = GetRelativePath(GetWorkspaceRoot(), path);
        return !relative.StartsWith("..", StringComparison.Ordinal) &&
            !relative.Split(Path.DirectorySeparatorChar).Any(part =>
                part.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("node_modules", StringComparison.OrdinalIgnoreCase));
    }

    private string GetWorkspacePath(string path)
    {
        var workspaceRoot = GetWorkspaceRoot();
        var fullPath = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(workspaceRoot, path));
        if (!IsAllowedPath(fullPath) && !string.Equals(fullPath, workspaceRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("路径必须位于配置的工作区目录内。");
        return fullPath;
    }

    private string ToWorkspacePath(string path) => GetRelativePath(GetWorkspaceRoot(), path);

    private string GetWorkspaceRoot()
    {
        var value = _workspaceRootProvider();
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("当前没有打开的工程工作区。");
        return Path.GetFullPath(value);
    }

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

    private static int GetInt(JObject element, string property) =>
        element[property]?.Value<int?>() ?? throw new ArgumentException($"缺少参数：{property}");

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
