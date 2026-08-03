using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AiAssistant.AgentDemo
{
    public sealed class McpStdioClientManager : IDisposable
    {
        private sealed class ServerConnection : IDisposable
        {
            private readonly Process _process;
            private readonly Dictionary<long, TaskCompletionSource<JToken>> _pending =
                new Dictionary<long, TaskCompletionSource<JToken>>();
            private readonly object _sync = new object();
            private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
            private long _nextId;

            public ServerConnection(Process process)
            {
                _process = process;
                Task.Run((Func<Task>)ReadLoopAsync);
                Task.Run((Func<Task>)ReadErrorLoopAsync);
            }

            public async Task InitializeAsync()
            {
                await RequestAsync("initialize", new JObject
                {
                    ["protocolVersion"] = "2025-06-18",
                    ["capabilities"] = new JObject(),
                    ["clientInfo"] = new JObject
                    {
                        ["name"] = "AiAssistant.WinForms",
                        ["version"] = "1.0.0"
                    }
                });
                await NotifyAsync("notifications/initialized", new JObject());
            }

            public Task<JToken> RequestAsync(string method, JObject parameters)
            {
                var id = Interlocked.Increment(ref _nextId);
                var completion = new TaskCompletionSource<JToken>();
                lock (_sync) _pending[id] = completion;

                var message = new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = method,
                    ["params"] = parameters ?? new JObject()
                };
                return SendAndWaitAsync(id, completion, message);
            }

            private async Task<JToken> SendAndWaitAsync(
                long id,
                TaskCompletionSource<JToken> completion,
                JObject message)
            {
                await WriteAsync(message);
                var timeout = Task.Delay(60000);
                if (await Task.WhenAny(completion.Task, timeout) != completion.Task)
                {
                    lock (_sync) _pending.Remove(id);
                    throw new TimeoutException("MCP 请求超时：" + message["method"]);
                }
                return await completion.Task;
            }

            private Task NotifyAsync(string method, JObject parameters)
            {
                return WriteAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = method,
                    ["params"] = parameters ?? new JObject()
                });
            }

            private async Task WriteAsync(JObject message)
            {
                await _writeLock.WaitAsync();
                try
                {
                    await _process.StandardInput.WriteLineAsync(message.ToString(Newtonsoft.Json.Formatting.None));
                    await _process.StandardInput.FlushAsync();
                }
                finally { _writeLock.Release(); }
            }

            private async Task ReadLoopAsync()
            {
                try
                {
                    string line;
                    while ((line = await _process.StandardOutput.ReadLineAsync()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        JObject message;
                        try { message = JObject.Parse(line); }
                        catch { continue; }

                        var idToken = message["id"];
                        if (idToken == null || idToken.Type != JTokenType.Integer) continue;
                        var id = idToken.Value<long>();
                        TaskCompletionSource<JToken> completion = null;
                        lock (_sync)
                        {
                            if (_pending.TryGetValue(id, out completion)) _pending.Remove(id);
                        }
                        if (completion == null) continue;

                        var error = message["error"] as JObject;
                        if (error != null)
                            completion.TrySetException(new InvalidOperationException("MCP 错误：" + error.ToString(Newtonsoft.Json.Formatting.None)));
                        else
                            completion.TrySetResult(message["result"] ?? JValue.CreateNull());
                    }
                }
                catch (Exception ex) { FailPending(ex); }
                FailPending(new EndOfStreamException("MCP Server 已关闭输出流。"));
            }

            private async Task ReadErrorLoopAsync()
            {
                while (await _process.StandardError.ReadLineAsync() != null) { }
            }

            private void FailPending(Exception error)
            {
                TaskCompletionSource<JToken>[] pending;
                lock (_sync)
                {
                    pending = new List<TaskCompletionSource<JToken>>(_pending.Values).ToArray();
                    _pending.Clear();
                }
                foreach (var completion in pending) completion.TrySetException(error);
            }

            public void Dispose()
            {
                FailPending(new ObjectDisposedException("MCP Server"));
                try { _process.StandardInput.Close(); } catch { }
                try { if (!_process.HasExited) _process.Kill(); } catch { }
                _process.Dispose();
                _writeLock.Dispose();
            }
        }

        private readonly JObject _servers;
        private readonly Dictionary<string, ServerConnection> _connections =
            new Dictionary<string, ServerConnection>(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new object();

        public McpStdioClientManager(string configPath)
        {
            if (!File.Exists(configPath)) { _servers = new JObject(); return; }
            var root = JObject.Parse(File.ReadAllText(configPath));
            _servers = root["mcpServers"] as JObject ?? new JObject();
        }

        public async Task<object> ListToolsAsync(string serverId)
        {
            var connection = await GetConnectionAsync(serverId);
            var result = await connection.RequestAsync("tools/list", new JObject()) as JObject ?? new JObject();
            var policies = GetServer(serverId)["toolPolicies"] as JObject;
            var tools = result["tools"] as JArray ?? new JArray();
            foreach (var token in tools)
            {
                var tool = token as JObject;
                if (tool == null) continue;
                var name = tool["name"] == null ? "" : tool["name"].Value<string>();
                tool["riskLevel"] = policies != null && policies[name] != null
                    ? policies[name].Value<string>()
                    : "external";
            }
            return new { tools = tools };
        }

        public async Task<object> CallToolAsync(string serverId, string name, JObject arguments)
        {
            var connection = await GetConnectionAsync(serverId);
            return await connection.RequestAsync("tools/call", new JObject
            {
                ["name"] = name,
                ["arguments"] = arguments ?? new JObject()
            });
        }

        private async Task<ServerConnection> GetConnectionAsync(string serverId)
        {
            ServerConnection existing;
            lock (_sync) if (_connections.TryGetValue(serverId, out existing)) return existing;

            var config = GetServer(serverId);
            if (!string.Equals(config["transport"] == null ? "stdio" : config["transport"].Value<string>(), "stdio", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("MCP Server 不是 stdio 类型：" + serverId);

            var command = ResolveCommand(RequiredString(config, "command"));
            var arguments = config["args"] as JArray ?? new JArray();
            var argumentText = JoinArguments(arguments);
            var isBatch = command.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                          command.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            var startInfo = new ProcessStartInfo
            {
                FileName = isBatch ? Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe" : command,
                Arguments = isBatch ? "/d /s /c \"\"" + command + "\" " + argumentText + "\"" : argumentText,
                WorkingDirectory = ResolveWorkingDirectory(config),
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var environment = config["env"] as JObject;
            if (environment != null)
                foreach (var item in environment) startInfo.EnvironmentVariables[item.Key] = item.Value.Value<string>();

            var process = new Process { StartInfo = startInfo };
            process.Start();
            var created = new ServerConnection(process);
            try { await created.InitializeAsync(); }
            catch { created.Dispose(); throw; }

            lock (_sync)
            {
                if (_connections.TryGetValue(serverId, out existing)) { created.Dispose(); return existing; }
                _connections[serverId] = created;
            }
            return created;
        }

        private JObject GetServer(string serverId)
        {
            var server = _servers[serverId] as JObject;
            if (server == null) throw new InvalidOperationException("未配置本地 MCP Server：" + serverId);
            if (server["enabled"] != null && !server["enabled"].Value<bool>())
                throw new InvalidOperationException("MCP Server 已禁用：" + serverId);
            return server;
        }

        public string[] GetEnabledServerIds()
        {
            var result = new List<string>();
            foreach (var item in _servers)
            {
                var config = item.Value as JObject;
                if (config == null) continue;
                var transport = config["transport"] == null ? "stdio" : config["transport"].Value<string>();
                var enabled = config["enabled"] == null || config["enabled"].Value<bool>();
                if (enabled && string.Equals(transport, "stdio", StringComparison.OrdinalIgnoreCase)) result.Add(item.Key);
            }
            return result.ToArray();
        }

        private static string ResolveWorkingDirectory(JObject config)
        {
            var value = config["workingDirectory"] == null ? null : config["workingDirectory"].Value<string>();
            return string.IsNullOrWhiteSpace(value) ? AppDomain.CurrentDomain.BaseDirectory : Path.GetFullPath(value);
        }

        private static string ResolveCommand(string command)
        {
            if (Path.IsPathRooted(command) || command.IndexOf(Path.DirectorySeparatorChar) >= 0)
                return Path.GetFullPath(command);
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            var extensions = Environment.OSVersion.Platform == PlatformID.Win32NT
                ? new[] { "", ".exe", ".cmd", ".bat" }
                : new[] { "" };
            foreach (var directory in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                foreach (var extension in extensions)
                {
                    var candidate = Path.Combine(directory.Trim(), command + extension);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return command;
        }

        private static string RequiredString(JObject value, string name)
        {
            var result = value[name] == null ? null : value[name].Value<string>();
            if (string.IsNullOrWhiteSpace(result)) throw new InvalidOperationException("MCP 配置缺少字段：" + name);
            return result;
        }

        private static string JoinArguments(JArray arguments)
        {
            var values = new List<string>();
            foreach (var token in arguments) values.Add(QuoteArgument(token.Value<string>()));
            return string.Join(" ", values.ToArray());
        }

        private static string QuoteArgument(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            if (value.IndexOfAny(new[] { ' ', '\t', '\"' }) < 0) return value;
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        public void Dispose()
        {
            ServerConnection[] connections;
            lock (_sync)
            {
                connections = new List<ServerConnection>(_connections.Values).ToArray();
                _connections.Clear();
            }
            foreach (var connection in connections) connection.Dispose();
        }
    }
}
