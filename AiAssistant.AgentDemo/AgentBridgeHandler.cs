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
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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

    private async Task<object> RunCommandAsync(JObject parameters, string? fixedCommand = null)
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

        using var process = new Process { StartInfo = startInfo };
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

    private static string? GetOptionalString(JObject element, string property) =>
        element[property]?.Value<string>();

    private static int? GetOptionalInt(JObject element, string property) =>
        element[property]?.Value<int?>();

    private static bool? GetOptionalBoolean(JObject element, string property) =>
        element[property]?.Value<bool?>();

    private static int Clamp(int value, int minimum, int maximum) =>
        value < minimum ? minimum : value > maximum ? maximum : value;
}
}
