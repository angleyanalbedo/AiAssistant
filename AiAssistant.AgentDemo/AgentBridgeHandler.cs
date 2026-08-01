using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AiAssistant.AgentDemo;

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
    private readonly Func<Func<Task<object?>>, Task<object?>>? _uiDispatcher;

    public AgentBridgeHandler(
        AgentConfig config,
        IEditorHostAdapter editor,
        string workspaceRoot,
        Func<Func<Task<object?>>, Task<object?>>? uiDispatcher = null)
    {
        _config = config;
        _editor = editor;
        _workspaceRoot = Path.GetFullPath(workspaceRoot);
        _uiDispatcher = uiDispatcher;
    }

    public Task<object?> HandleAsync(BridgeRequest request)
    {
        if (_uiDispatcher is not null && RequiresUiThread(request.Method))
            return _uiDispatcher(() => HandleCoreAsync(request));

        return HandleCoreAsync(request);
    }

    private static bool RequiresUiThread(string method) => method switch
    {
        "get_editor_context" or "read_selection" or "read_document" or
        "insert_at_cursor" or "replace_selection" or "focus_editor" or
        "get_diagnostics" or "open_file" or "save_document" => true,
        _ => false
    };

    private async Task<object?> HandleCoreAsync(BridgeRequest request)
    {
        var method = request.Method;
        return method switch
        {
            "get_config" => new
            {
                apiKey = _config.ApiKey,
                baseUrl = _config.BaseUrl,
                model = _config.Model
            },
            "get_editor_context" => _editor.GetEditorContext(),
            "read_selection" => _editor.ReadSelection(),
            "read_document" => _editor.ReadDocument(),
            "insert_at_cursor" => _editor.InsertAtCursor(GetString(request.Params, "code")),
            "replace_selection" => _editor.ReplaceSelection(GetString(request.Params, "code")),
            "focus_editor" => _editor.FocusEditor(),
            "get_diagnostics" => _editor.GetDiagnostics(),
            "open_file" => _editor.OpenFile(GetWorkspacePath(GetString(request.Params, "path"))),
            "save_document" => _editor.SaveDocument(),
            "read_file" => await ReadFileAsync(request.Params),
            "write_file" => await WriteFileAsync(request.Params),
            "search_files" => SearchFiles(request.Params),
            "list_files" => ListFiles(request.Params),
            "run_command" => await RunCommandAsync(request.Params),
            "run_build" => await RunCommandAsync(request.Params, "dotnet build"),
            "run_tests" => await RunCommandAsync(request.Params, "dotnet test"),
            _ => throw new InvalidOperationException($"未知 Bridge 方法：{method}")
        };
    }

    private async Task<object> ReadFileAsync(JsonElement parameters)
    {
        var path = GetWorkspacePath(GetString(parameters, "path"));
        var info = new FileInfo(path);
        if (info.Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("文件超过 2 MB，拒绝直接读取。");

        return new { path = ToWorkspacePath(path), text = await File.ReadAllTextAsync(path) };
    }

    private async Task<object> WriteFileAsync(JsonElement parameters)
    {
        var path = GetWorkspacePath(GetString(parameters, "path"));
        var content = GetString(parameters, "content");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
        return new { path = ToWorkspacePath(path), written = true, length = content.Length };
    }

    private object ListFiles(JsonElement parameters)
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

    private object SearchFiles(JsonElement parameters)
    {
        var query = GetString(parameters, "query");
        var root = GetWorkspacePath(GetOptionalString(parameters, "path") ?? ".");
        var maxResults = Math.Clamp(GetOptionalInt(parameters, "maxResults") ?? 50, 1, 200);
        var results = new List<object>();

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(IsAllowedPath))
        {
            if (results.Count >= maxResults) break;
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch { continue; }

            for (var index = 0; index < lines.Length && results.Count < maxResults; index++)
            {
                if (lines[index].Contains(query, StringComparison.OrdinalIgnoreCase))
                    results.Add(new { path = ToWorkspacePath(file), line = index + 1, text = lines[index].Trim() });
            }
        }

        return new { query, results };
    }

    private async Task<object> RunCommandAsync(JsonElement parameters, string? fixedCommand = null)
    {
        var command = fixedCommand ?? GetString(parameters, "command");
        var workingDirectory = GetWorkspacePath(GetOptionalString(parameters, "workingDirectory") ?? ".");
        var timeoutMs = Math.Clamp(GetOptionalInt(parameters, "timeoutMs") ?? 30_000, 1_000, 120_000);
        var startInfo = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            Arguments = OperatingSystem.IsWindows() ? $"/d /s /c \"{command}\"" : $"-lc \"{command.Replace("\"", "\\\"")}\"",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(timeoutMs);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return new { command, timedOut = true, exitCode = -1, stdout = await outputTask, stderr = await errorTask };
        }

        return new { command, timedOut = false, exitCode = process.ExitCode, stdout = await outputTask, stderr = await errorTask };
    }

    private bool IsAllowedPath(string path)
    {
        var relative = Path.GetRelativePath(_workspaceRoot, path);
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

    private string ToWorkspacePath(string path) => Path.GetRelativePath(_workspaceRoot, path);

    private static string GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.GetString() ?? throw new ArgumentException($"参数不能为空：{property}")
            : throw new ArgumentException($"缺少参数：{property}");

    private static string? GetOptionalString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.GetString()
            : null;

    private static int? GetOptionalInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.TryGetInt32(out var result)
            ? result
            : null;

    private static bool? GetOptionalBoolean(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}
