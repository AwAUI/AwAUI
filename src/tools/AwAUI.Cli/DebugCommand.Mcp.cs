using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;

namespace AwAUI.Cli;

internal static partial class DebugCommand
{
    const string McpProtocolVersion = "2024-11-05";

    const string McpUsage = """
        awaui debug mcp [options]

        Start an MCP (Model Context Protocol) JSON-RPC 2.0 server over stdio so AI agents can
        inspect, screenshot, interact with, and hot-reload-verify AwAUI apps in a closed loop.

        Options:
          --project PATH          Scope discovery or target project for --headless (default: cwd)
          --session ID            Pin to a specific window session id
          --headless              Launch the target project in headless + software-rendering mode
                                  (no X11/Wayland/Xvfb required; input enabled for this private run)
          --no-watch              With --headless, launch via dotnet run instead of dotnet watch
          --no-check              With --headless, skip pre-launch .awaui/CSS check
          -c, --configuration CFG Build configuration for --headless (default: Debug)
          -f, --framework TFM     Target framework for --headless (multi-TFM projects)
          --startup-timeout MS    Max wait for headless app startup (default: 60000 ms)
          --timeout MS            Per-tool call timeout (default: 15000 ms)
          --remote WS_URL         Bridge a remote UseRemoteDevTools() WebSocket endpoint
          -h, --help              Show this help

        Examples:
          awaui debug mcp --project ./MyApp --headless
          awaui debug mcp --project ./MyApp
          awaui debug mcp --remote ws://127.0.0.1:9230/devtools
        """;

    internal sealed class McpOptions
    {
        public string? Project { get; init; }
        public string? Session { get; init; }
        public bool Headless { get; init; }
        public bool NoWatch { get; init; }
        public bool NoCheck { get; init; }
        public string? Configuration { get; init; }
        public string? Framework { get; init; }
        public Uri? RemoteEndpoint { get; init; }
        public int StartupTimeoutMs { get; init; } = 60000;
        public int TimeoutMs { get; init; } = 15000;
    }

    static int RunMcp(List<string> args, TextWriter output, TextWriter error)
    {
        McpOptions options;
        try
        {
            options = ParseMcpOptions(args);
        }
        catch (ArgumentException ex)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        try
        {
            using var server = new McpServer(options, error);
            server.RunAsync(Console.In, output, CancellationToken.None).GetAwaiter().GetResult();
            return CliApplication.ExitSuccess;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }
    }

    internal static McpOptions ParseMcpOptions(List<string> args)
    {
        string? project = null, session = null, configuration = null, framework = null, remote = null;
        bool headless = false, noWatch = false, noCheck = false;
        int startupTimeout = 60000, timeout = 15000;

        for (int i = 0; i < args.Count; i++)
        {
            string opt = args[i];
            string Value() => ++i < args.Count && !args[i].StartsWith("--", StringComparison.Ordinal)
                ? args[i] : throw new ArgumentException("Missing value: " + opt);
            switch (opt)
            {
                case "--project": project = Value(); break;
                case "--session": session = Value(); break;
                case "--headless": headless = true; break;
                case "--no-watch": noWatch = true; break;
                case "--no-check": noCheck = true; break;
                case "-c":
                case "--configuration": configuration = Value(); break;
                case "-f":
                case "--framework": framework = Value(); break;
                case "--remote": remote = Value(); break;
                case "--startup-timeout":
                    if (!int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out startupTimeout) || startupTimeout is < 1000 or > 300000)
                        throw new ArgumentException("--startup-timeout must be 1000..300000 ms.");
                    break;
                case "--timeout":
                    if (!int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out timeout) || timeout is < 100 or > 120000)
                        throw new ArgumentException("--timeout must be 100..120000 ms.");
                    break;
                default:
                    throw new ArgumentException("Unknown mcp option: " + opt);
            }
        }

        Uri? remoteUri = null;
        if (remote != null)
        {
            if (!Uri.TryCreate(remote, UriKind.Absolute, out remoteUri) || remoteUri.Scheme is not ("ws" or "wss"))
                throw new ArgumentException("--remote must be a valid ws:// or wss:// DevTools URL.");
            if (headless)
                throw new ArgumentException("--remote and --headless cannot be used together.");
        }
        if ((noWatch || noCheck || configuration != null || framework != null) && !headless)
            throw new ArgumentException("--no-watch, --no-check, --configuration, and --framework require --headless.");

        return new McpOptions
        {
            Project = project,
            Session = session,
            Headless = headless,
            NoWatch = noWatch,
            NoCheck = noCheck,
            Configuration = configuration,
            Framework = framework,
            RemoteEndpoint = remoteUri,
            StartupTimeoutMs = startupTimeout,
            TimeoutMs = timeout,
        };
    }

    internal sealed class McpServer : IDisposable
    {
        static readonly JsonSerializerOptions s_camelJson = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };

        readonly McpOptions _options;
        readonly TextWriter _stderr;
        ManagedHeadlessRun? _managed;
        bool _disposed;

        public McpServer(McpOptions options, TextWriter stderr)
        {
            _options = options;
            _stderr = stderr;
            if (options.Headless)
                _managed = StartManagedHeadless(options, stderr);
        }

        public async Task RunAsync(TextReader input, TextWriter output, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                string? line = await input.ReadLineAsync(token).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                JsonNode? response = await HandleMessageAsync(line, token).ConfigureAwait(false);
                if (response is not null)
                {
                    await output.WriteLineAsync(response.ToJsonString()).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);
                }
            }
        }

        internal async Task<JsonNode?> HandleMessageAsync(string rawJson, CancellationToken token)
        {
            JsonObject? request;
            try
            {
                request = JsonNode.Parse(rawJson) as JsonObject;
            }
            catch (JsonException ex)
            {
                return ErrorResponse(null, -32700, "Parse error: " + ex.Message);
            }

            if (request is null)
                return ErrorResponse(null, -32600, "Invalid Request: expected JSON object.");

            JsonNode? id = request["id"]?.DeepClone();
            bool isNotification = !request.ContainsKey("id") || request["id"] is null;
            string? method = request["method"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(method))
                return isNotification ? null : ErrorResponse(id, -32600, "Invalid Request: missing method.");

            JsonObject? @params = request["params"] as JsonObject;

            try
            {
                switch (method)
                {
                    case "initialize":
                        return SuccessResponse(id, new JsonObject
                        {
                            ["protocolVersion"] = McpProtocolVersion,
                            ["capabilities"] = new JsonObject
                            {
                                ["tools"] = new JsonObject { ["listChanged"] = false },
                            },
                            ["serverInfo"] = new JsonObject
                            {
                                ["name"] = "awaui-debug",
                                ["version"] = CliApplication.PackageVersion,
                            },
                        });
                    case "notifications/initialized":
                    case "notifications/cancelled":
                    case "notifications/roots/list_changed":
                        return null;
                    case "ping":
                        return isNotification ? null : SuccessResponse(id, new JsonObject());
                    case "tools/list":
                        return SuccessResponse(id, new JsonObject { ["tools"] = BuildToolSchemas() });
                    case "tools/call":
                        if (@params is null)
                            return ErrorResponse(id, -32602, "Invalid params: tools/call requires an object.");
                        string? name = @params["name"]?.GetValue<string>();
                        if (string.IsNullOrWhiteSpace(name))
                            return ErrorResponse(id, -32602, "Invalid params: missing tool name.");
                        JsonObject arguments = @params["arguments"] as JsonObject ?? new JsonObject();
                        JsonObject toolResult = await CallToolAsync(name!, arguments, token).ConfigureAwait(false);
                        return isNotification ? null : SuccessResponse(id, toolResult);
                    default:
                        return isNotification ? null : ErrorResponse(id, -32601, "Method not found: " + method);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or JsonException)
            {
                return isNotification ? null : ErrorResponse(id, -32602, ex.Message);
            }
            catch (Exception ex)
            {
                return isNotification ? null : ErrorResponse(id, -32603, ex.Message);
            }
        }

        async Task<JsonObject> CallToolAsync(string name, JsonObject args, CancellationToken outerToken)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
            cts.CancelAfter(_options.TimeoutMs);
            var token = cts.Token;

            try
            {
                if (_options.RemoteEndpoint is { } remote)
                    return await CallRemoteToolAsync(remote, name, args, token).ConfigureAwait(false);

                string? sessionArg = OptionalString(args, "session") ?? _options.Session;
                if (name == "list_sessions")
                {
                    bool probe = OptionalBool(args, "probe") ?? false;
                    var windows = Discover(_options.Project).Where(w => sessionArg == null || w.Id == sessionArg).ToList();
                    var list = new JsonArray();
                    foreach (var w in windows.OrderBy(x => x.Id, StringComparer.Ordinal))
                    {
                        var item = new JsonObject
                        {
                            ["session"] = w.Id,
                            ["project"] = w.Project,
                            ["pid"] = w.Pid,
                            ["hasDevTools"] = w.DevTools is not null,
                        };
                        if (probe)
                        {
                            try
                            {
                                var r = await QueryAsync(w, new AgentRequest("snapshot"), token).ConfigureAwait(false);
                                if (r.Error == null && !r.Pending)
                                {
                                    item["revision"] = w.Id + ":" + r.Revision;
                                    item["component"] = r.Nodes?.FirstOrDefault(n => !string.IsNullOrEmpty(n.Component))?.Component;
                                    if (r.Width.HasValue) item["width"] = r.Width.Value;
                                    if (r.Height.HasValue) item["height"] = r.Height.Value;
                                    if (r.Scale.HasValue) item["scale"] = r.Scale.Value;
                                    if (r.Theme != null) item["theme"] = r.Theme;
                                }
                            }
                            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or JsonException or UnauthorizedAccessException) { }
                        }
                        list.Add(item);
                    }
                    return TextToolResult(new JsonObject { ["sessions"] = list }.ToJsonString());
                }

                AgentWindow window = await ResolveWindowAsync(sessionArg, outerToken).ConfigureAwait(false);

                switch (name)
                {
                    case "screenshot":
                    {
                        string? target = OptionalString(args, "target");
                        float scale = (float)(OptionalDouble(args, "scale") ?? 0);
                        string? savePath = OptionalString(args, "path");
                        var reply = await QueryReadyAsync(window, new AgentRequest("screenshot", target, Screenshot: true, ScreenshotScale: scale), token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, savePath);
                    }
                    case "get_tree":
                    {
                        string? target = OptionalString(args, "target");
                        var reply = await QueryReadyAsync(window, new AgentRequest("snapshot", target), token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "get_accessibility_tree":
                    {
                        var reply = await QueryReadyAsync(window, new AgentRequest("a11y"), token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "get_computed_style":
                    {
                        string target = RequiredString(args, "target");
                        var reply = await QueryReadyAsync(window, new AgentRequest("inspect", target), token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "click":
                    case "hover":
                    {
                        string? target = OptionalString(args, "target");
                        float? x = OptionalFloat(args, "x");
                        float? y = OptionalFloat(args, "y");
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        if (target == null && (!x.HasValue || !y.HasValue))
                            return ErrorToolResult($"'{name}' requires either 'target' or both 'x' and 'y'.");
                        var reply = await QueryReadyAsync(window, new AgentRequest(name, target, Screenshot: takeShot, X: x, Y: y), token).ConfigureAwait(false);
                        if (!takeShot) reply = await WaitForActionFrameAsync(window, reply, token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "type_text":
                    {
                        string text = RequiredString(args, "text");
                        string? target = OptionalString(args, "target");
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        var reply = await QueryReadyAsync(window, new AgentRequest("type", target, Screenshot: takeShot, Text: text), token).ConfigureAwait(false);
                        if (!takeShot) reply = await WaitForActionFrameAsync(window, reply, token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "press_key":
                    {
                        string key = RequiredString(args, "key");
                        string? target = OptionalString(args, "target");
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        var reply = await QueryReadyAsync(window, new AgentRequest("key", target, Screenshot: takeShot, Key: key), token).ConfigureAwait(false);
                        if (!takeShot) reply = await WaitForActionFrameAsync(window, reply, token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "scroll":
                    {
                        int deltaY = RequiredInt(args, "deltaY");
                        string? target = OptionalString(args, "target");
                        float? x = OptionalFloat(args, "x");
                        float? y = OptionalFloat(args, "y");
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        if (target == null && (!x.HasValue || !y.HasValue))
                            return ErrorToolResult("'scroll' requires either 'target' or both 'x' and 'y'.");
                        var reply = await QueryReadyAsync(window, new AgentRequest("scroll", target, Screenshot: takeShot, DeltaY: deltaY, X: x, Y: y), token).ConfigureAwait(false);
                        if (!takeShot) reply = await WaitForActionFrameAsync(window, reply, token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "resize":
                    {
                        int width = RequiredInt(args, "width");
                        int height = RequiredInt(args, "height");
                        double scale = OptionalDouble(args, "scale") ?? 0;
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        var reply = await QueryReadyAsync(window, new AgentRequest("resize", Screenshot: takeShot, Width: width, Height: height, Scale: scale), token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "set_theme":
                    {
                        string theme = RequiredString(args, "theme");
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        var reply = await QueryReadyAsync(window, new AgentRequest("theme", Screenshot: takeShot, Theme: theme), token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "wait_frames":
                    {
                        int frames = OptionalInt(args, "frames") ?? 1;
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        var reply = await QueryReadyAsync(window, new AgentRequest("wait-frames", Screenshot: takeShot, Frames: frames), token).ConfigureAwait(false);
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "verify_hot_reload":
                    {
                        string sinceToken = RequiredString(args, "since");
                        if (sinceToken.Split(':') is not [var key, var revText] || !Guid.TryParseExact(key, "N", out _) ||
                            !int.TryParse(revText, NumberStyles.None, CultureInfo.InvariantCulture, out int sinceRev))
                            return ErrorToolResult("'since' must be a revision token 'ID:REV' from get_tree/screenshot.");
                        if (key != window.Id)
                            return ErrorToolResult("Session restarted or does not match the revision token; take a fresh snapshot.");
                        string? target = OptionalString(args, "target");
                        bool takeShot = OptionalBool(args, "screenshot") ?? false;
                        var reply = await QueryReadyAsync(window, new AgentRequest("verify", target, sinceRev, Screenshot: takeShot), token).ConfigureAwait(false);
                        if (args["expect"] is JsonArray expectArray)
                        {
                            foreach (var item in expectArray)
                            {
                                string? exp = item?.GetValue<string>();
                                if (!string.IsNullOrEmpty(exp)) CheckExpectation(reply, exp);
                            }
                        }
                        return FormatReplyWithOptionalImage(window, reply, null);
                    }
                    case "get_console_logs":
                    {
                        int maxLines = Math.Clamp(OptionalInt(args, "lines") ?? 60, 1, 500);
                        string[] lines = ReadLogTail(window, maxLines);
                        return TextToolResult(JsonSerializer.Serialize(new { session = window.Id, lines }, s_camelJson));
                    }
                    case "invoke_console_command":
                    {
                        if (window.DevTools is null || !Uri.TryCreate(window.DevTools, UriKind.Absolute, out var uri))
                            return ErrorToolResult("DevTools endpoint unavailable for this window.");
                        string cmdName = RequiredString(args, "name");
                        var rpcParams = new JsonObject { ["name"] = cmdName };
                        if (args["args"] is JsonObject cmdArgs) rpcParams["args"] = cmdArgs.DeepClone();
                        var res = await InvokeDevToolsEndpointAsync(uri, "Console.invoke", rpcParams.ToJsonString(), null, token).ConfigureAwait(false);
                        return TextToolResult(res?.ToJsonString() ?? "null");
                    }
                    case "devtools_call":
                    {
                        if (window.DevTools is null || !Uri.TryCreate(window.DevTools, UriKind.Absolute, out var uri))
                            return ErrorToolResult("DevTools endpoint unavailable for this window.");
                        string rpcMethod = RequiredString(args, "method");
                        string? rpcParams = args["params"]?.ToJsonString();
                        string? rpcTarget = OptionalString(args, "target");
                        var (res, blobs) = await InvokeDevToolsWithBlobsAsync(uri, rpcMethod, rpcParams, rpcTarget, token).ConfigureAwait(false);
                        return FormatDevToolsResult(res, blobs, null);
                    }
                    default:
                        return ErrorToolResult("Unknown tool: " + name);
                }
            }
            catch (Exception ex) when (ex is DebugFailure or ArgumentException or IOException or InvalidOperationException or TimeoutException or OperationCanceledException or JsonException or UnauthorizedAccessException)
            {
                string msg = ex is TimeoutException or OperationCanceledException
                    ? "Operation timed out waiting for the AwAUI application."
                    : ex.Message;
                return ErrorToolResult(msg);
            }
        }

        async Task<JsonObject> CallRemoteToolAsync(Uri remote, string name, JsonObject args, CancellationToken token)
        {
            switch (name)
            {
                case "screenshot":
                {
                    var p = new JsonObject { ["format"] = "png" };
                    if (OptionalDouble(args, "scale") is { } s) p["scale"] = s;
                    if (OptionalString(args, "target") is { } target)
                    {
                        if (TryParseNodeId(target, out long nodeId)) p["nodeId"] = nodeId;
                        else return ErrorToolResult("In --remote mode, target must be a numeric nodeId or eN.");
                    }
                    var (res, blobs) = await InvokeDevToolsWithBlobsAsync(remote, "Render.captureScreenshot", p.ToJsonString(), null, token).ConfigureAwait(false);
                    return FormatDevToolsResult(res, blobs, OptionalString(args, "path"));
                }
                case "get_tree":
                {
                    var p = new JsonObject { ["depth"] = 16 };
                    var res = await InvokeDevToolsEndpointAsync(remote, "Tree.getDocument", p.ToJsonString(), null, token).ConfigureAwait(false);
                    return TextToolResult(res?.ToJsonString() ?? "null");
                }
                case "get_computed_style":
                {
                    string target = RequiredString(args, "target");
                    if (!TryParseNodeId(target, out long nodeId))
                        return ErrorToolResult("In --remote mode, target must be a numeric nodeId or eN.");
                    var p = new JsonObject { ["nodeId"] = nodeId };
                    var res = await InvokeDevToolsEndpointAsync(remote, "Css.getComputedStyle", p.ToJsonString(), null, token).ConfigureAwait(false);
                    return TextToolResult(res?.ToJsonString() ?? "null");
                }
                case "invoke_console_command":
                {
                    string cmdName = RequiredString(args, "name");
                    var p = new JsonObject { ["name"] = cmdName };
                    if (args["args"] is JsonObject cmdArgs) p["args"] = cmdArgs.DeepClone();
                    var res = await InvokeDevToolsEndpointAsync(remote, "Console.invoke", p.ToJsonString(), null, token).ConfigureAwait(false);
                    return TextToolResult(res?.ToJsonString() ?? "null");
                }
                case "devtools_call":
                {
                    string rpcMethod = RequiredString(args, "method");
                    string? rpcParams = args["params"]?.ToJsonString();
                    string? rpcTarget = OptionalString(args, "target");
                    var (res, blobs) = await InvokeDevToolsWithBlobsAsync(remote, rpcMethod, rpcParams, rpcTarget, token).ConfigureAwait(false);
                    return FormatDevToolsResult(res, blobs, null);
                }
                default:
                    return ErrorToolResult($"Tool '{name}' requires a local agent session (awaui dev --agent or --headless); --remote supports screenshot, get_tree, get_computed_style, invoke_console_command, and devtools_call.");
            }
        }

        async Task<AgentWindow> ResolveWindowAsync(string? sessionArg, CancellationToken token)
        {
            if (_managed is { } managed)
                return await managed.WaitForWindowAsync(sessionArg, _options.StartupTimeoutMs, token).ConfigureAwait(false);

            var windows = Discover(_options.Project).Where(w => sessionArg == null || w.Id == sessionArg).ToList();
            if (windows.Count == 0)
                throw new DebugFailure(sessionArg == null ? "no_window" : "session_closed",
                    sessionArg == null
                        ? "No active AwAUI window found. Start one with 'awaui dev --agent <project>' or launch MCP with '--headless --project <project>'."
                        : "Session closed or restarted.");
            if (windows.Count > 1)
                throw new DebugFailure("multiple_windows",
                    "Multiple windows active. Call list_sessions and pass 'session'. Active: " +
                    string.Join(", ", windows.Select(w => $"{Path.GetFileNameWithoutExtension(w.Project)}({w.Id})")));
            return windows[0];
        }

        static async Task<AgentReply> QueryReadyAsync(AgentWindow window, AgentRequest request, CancellationToken token)
        {
            AgentReply reply;
            do
            {
                reply = await QueryAsync(window, request, token).ConfigureAwait(false);
                if (reply.Error != null) throw new DebugFailure(reply.ErrorCode ?? "debug_error", reply.Error);
                if (reply.Pending) await Task.Delay(100, token).ConfigureAwait(false);
            } while (reply.Pending);
            return reply;
        }

        static JsonObject FormatReplyWithOptionalImage(AgentWindow window, AgentReply reply, string? savePath)
        {
            string? writtenPath = null;
            if (reply.Png is { Length: > 0 } && !string.IsNullOrWhiteSpace(savePath))
            {
                writtenPath = Path.GetFullPath(savePath);
                string? dir = Path.GetDirectoryName(writtenPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(writtenPath, reply.Png);
            }

            var payload = new
            {
                session = window.Id,
                project = window.Project,
                revision = window.Id + ":" + reply.Revision,
                frame = reply.Frame,
                inputEnabled = reply.InputEnabled,
                actionApplied = reply.ActionApplied ? (bool?)true : null,
                width = reply.Width,
                height = reply.Height,
                scale = reply.Scale,
                theme = reply.Theme,
                nodes = reply.Nodes,
                a11yNodes = reply.A11yNodes,
                styles = reply.Styles,
                truncated = reply.Truncated ? (bool?)true : null,
                savedPath = writtenPath,
            };

            var content = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = JsonSerializer.Serialize(payload, s_camelJson),
                },
            };

            if (reply.Png is { Length: > 0 } png)
            {
                content.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["data"] = Convert.ToBase64String(png),
                    ["mimeType"] = "image/png",
                });
            }

            return new JsonObject { ["content"] = content };
        }

        static JsonObject FormatDevToolsResult(JsonNode? result, List<byte[]> blobs, string? savePath)
        {
            var content = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = result?.ToJsonString() ?? "null",
                },
            };
            if (blobs.Count > 0 && blobs[0].Length > 0)
            {
                if (!string.IsNullOrWhiteSpace(savePath))
                {
                    string full = Path.GetFullPath(savePath);
                    string? dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(full, blobs[0]);
                }
                content.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["data"] = Convert.ToBase64String(blobs[0]),
                    ["mimeType"] = "image/png",
                });
            }
            return new JsonObject { ["content"] = content };
        }

        static ManagedHeadlessRun StartManagedHeadless(McpOptions options, TextWriter stderr)
        {
            string target = options.Project ?? Environment.CurrentDirectory;
            if (!DevCommand.TryResolveProject(target, out string projectPath, out string projectDir, out string? resolveError))
                throw new ArgumentException(resolveError);

            if (!options.NoCheck)
            {
                int checkExit = new BuildCommand().Execute(
                    new BuildOptions(projectPath, options.Configuration, noRestore: false, checkOnly: true),
                    stderr, stderr);
                if (checkExit != CliApplication.ExitSuccess)
                    throw new InvalidOperationException("AwAUI pre-check failed. Fix diagnostics or pass --no-check.");
            }

            var log = new AgentLog();
            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = projectDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            if (options.NoWatch)
            {
                startInfo.ArgumentList.Add("run");
                startInfo.ArgumentList.Add("--project");
                startInfo.ArgumentList.Add(projectPath);
            }
            else
            {
                startInfo.ArgumentList.Add("watch");
                startInfo.ArgumentList.Add("--project");
                startInfo.ArgumentList.Add(projectPath);
                startInfo.ArgumentList.Add("--non-interactive");
            }
            if (!string.IsNullOrWhiteSpace(options.Configuration))
            {
                startInfo.ArgumentList.Add("--configuration");
                startInfo.ArgumentList.Add(options.Configuration);
            }
            if (!string.IsNullOrWhiteSpace(options.Framework))
            {
                startInfo.ArgumentList.Add("--framework");
                startInfo.ArgumentList.Add(options.Framework);
            }

            startInfo.Environment["DOTNET_NOLOGO"] = "1";
            startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            startInfo.Environment["DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER"] = "1";
            startInfo.Environment["AWAUI_PLATFORM"] = "headless";
            startInfo.Environment["AWAUI_RENDERER"] = "software";
            startInfo.Environment["AWAUI_AGENT_RUN"] = log.Id;
            startInfo.Environment["AWAUI_AGENT_INPUT"] = log.Id;
            startInfo.Environment["AWAUI_AGENT_PROJECT"] = projectPath;
            startInfo.Environment["AwAUIDiagnostics"] = "true";
            foreach (string varName in DotnetBuildEnvironment.InheritedVariables)
                startInfo.Environment.Remove(varName);

            var process = new Process { StartInfo = startInfo };
            var gate = new object();
            void Forward(string? line)
            {
                if (line is null) return;
                lock (gate)
                {
                    log.Append(line);
                    stderr.WriteLine("[awaui-headless] " + line);
                }
            }
            process.OutputDataReceived += (_, e) => Forward(e.Data);
            process.ErrorDataReceived += (_, e) => Forward(e.Data);
            if (!process.Start())
            {
                log.Dispose();
                process.Dispose();
                throw new InvalidOperationException("Failed to start headless dotnet process.");
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            stderr.WriteLine($"[awaui-mcp] Started headless app for {projectPath} (pid {process.Id}).");
            return new ManagedHeadlessRun(projectPath, log, process);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _managed?.Dispose();
            _managed = null;
        }
    }

    sealed class ManagedHeadlessRun(string projectPath, AgentLog log, Process process) : IDisposable
    {
        bool _disposed;

        public async Task<AgentWindow> WaitForWindowAsync(string? sessionId, int timeoutMs, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeoutMs);
            while (!deadline.IsCancellationRequested)
            {
                var matches = Discover(projectPath)
                    .Where(w => w.Run == log.Id && (sessionId == null || w.Id == sessionId))
                    .ToList();
                if (matches.Count > 0) return matches[0];
                if (process.HasExited)
                {
                    string tail = ReadRecentLogTail();
                    throw new DebugFailure("headless_exited",
                        $"Headless application exited with code {process.ExitCode} before opening a window." +
                        (string.IsNullOrEmpty(tail) ? "" : "\n" + tail));
                }
                await Task.Delay(100, deadline.Token).ConfigureAwait(false);
            }
            throw new TimeoutException("Timed out waiting for headless application window to start.");
        }

        string ReadRecentLogTail()
        {
            try
            {
                using var reader = new StreamReader(new FileStream(AgentWindow.LogPath(log.Id), FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return string.Join("\n", reader.ReadToEnd().Split('\n').TakeLast(20));
            }
            catch (IOException) { return ""; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            finally
            {
                process.Dispose();
                log.Dispose();
            }
        }
    }

    static bool TryParseNodeId(string target, out long nodeId)
    {
        string s = target.StartsWith('e') || target.StartsWith('E') ? target[1..] : target;
        return long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out nodeId) && nodeId > 0;
    }

    static string? OptionalString(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    static string RequiredString(JsonObject obj, string name) =>
        OptionalString(obj, name) ?? throw new ArgumentException($"Missing required string parameter '{name}'.");

    static bool? OptionalBool(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    static int? OptionalInt(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    static int RequiredInt(JsonObject obj, string name) =>
        OptionalInt(obj, name) ?? throw new ArgumentException($"Missing required integer parameter '{name}'.");

    static double? OptionalDouble(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;

    static float? OptionalFloat(JsonObject obj, string name) =>
        OptionalDouble(obj, name) is { } d ? (float)d : null;

    static JsonObject SuccessResponse(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    static JsonObject ErrorResponse(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    static JsonObject TextToolResult(string text) => new()
    {
        ["content"] = new JsonArray
        {
            new JsonObject { ["type"] = "text", ["text"] = text },
        },
    };

    static JsonObject ErrorToolResult(string message) => new()
    {
        ["content"] = new JsonArray
        {
            new JsonObject { ["type"] = "text", ["text"] = message },
        },
        ["isError"] = true,
    };

    internal static JsonArray BuildToolSchemas() => new()
    {
        ToolSchema("list_sessions", "List active AwAUI debug window sessions.",
            new JsonObject
            {
                ["probe"] = Prop("boolean", "Probe each window for root component, viewport size, and revision."),
                ["session"] = Prop("string", "Optional session id filter."),
            }),
        ToolSchema("screenshot", "Capture a PNG screenshot of the window or a specific element.",
            new JsonObject
            {
                ["target"] = Prop("string", "Optional CSS selector or eN reference to crop to."),
                ["scale"] = Prop("number", "Optional render scale override (0.25..8)."),
                ["path"] = Prop("string", "Optional file path to also save the PNG."),
                ["session"] = Prop("string", "Optional window session id."),
            }),
        ToolSchema("get_tree", "Inspect the UI element tree with eN refs, text, component names, source locations, and bounding boxes (x, y, width, height).",
            new JsonObject
            {
                ["target"] = Prop("string", "Optional CSS selector or eN reference for a subtree."),
                ["session"] = Prop("string", "Optional window session id."),
            }),
        ToolSchema("get_accessibility_tree", "Inspect the semantic accessibility tree with eN refs, ARIA roles, names, states, and bounding boxes.",
            new JsonObject
            {
                ["session"] = Prop("string", "Optional window session id."),
            }),
        ToolSchema("get_computed_style", "Get computed CSS properties and layout dimensions for a single element.",
            new JsonObject
            {
                ["target"] = Prop("string", "CSS selector or eN reference from get_tree."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "target"),
        ToolSchema("click", "Simulate a left mouse click on an element (by selector/eN) or at (x, y) content coordinates.",
            new JsonObject
            {
                ["target"] = Prop("string", "CSS selector or eN reference."),
                ["x"] = Prop("number", "Content X coordinate (used with y when target is omitted)."),
                ["y"] = Prop("number", "Content Y coordinate (used with x when target is omitted)."),
                ["screenshot"] = Prop("boolean", "Also capture and return a post-click screenshot."),
                ["session"] = Prop("string", "Optional window session id."),
            }),
        ToolSchema("hover", "Move the pointer over an element or (x, y) coordinates.",
            new JsonObject
            {
                ["target"] = Prop("string", "CSS selector or eN reference."),
                ["x"] = Prop("number", "Content X coordinate."),
                ["y"] = Prop("number", "Content Y coordinate."),
                ["screenshot"] = Prop("boolean", "Also capture a screenshot after hovering."),
                ["session"] = Prop("string", "Optional window session id."),
            }),
        ToolSchema("type_text", "Type text into a focused editable input (or specify a focused target selector/eN).",
            new JsonObject
            {
                ["text"] = Prop("string", "Text to input (1..512 characters)."),
                ["target"] = Prop("string", "Optional CSS selector or eN reference of the focused input."),
                ["screenshot"] = Prop("boolean", "Also capture a screenshot after typing."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "text"),
        ToolSchema("press_key", "Send a keyboard key press or shortcut (e.g. Enter, Escape, Tab, ArrowDown, Ctrl+A).",
            new JsonObject
            {
                ["key"] = Prop("string", "Key specification, optionally prefixed with Ctrl+, Shift+, Alt+, Meta+."),
                ["target"] = Prop("string", "Optional CSS selector or eN to click/focus before pressing the key."),
                ["screenshot"] = Prop("boolean", "Also capture a screenshot after pressing the key."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "key"),
        ToolSchema("scroll", "Simulate mouse wheel scrolling over an element or (x, y) coordinates.",
            new JsonObject
            {
                ["deltaY"] = Prop("integer", "Scroll delta in pixels (-4000..4000, non-zero; positive scrolls up, negative scrolls down)."),
                ["target"] = Prop("string", "CSS selector or eN reference."),
                ["x"] = Prop("number", "Content X coordinate."),
                ["y"] = Prop("number", "Content Y coordinate."),
                ["screenshot"] = Prop("boolean", "Also capture a screenshot after scrolling."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "deltaY"),
        ToolSchema("resize", "Resize the window to logical width x height and optional DPI scale.",
            new JsonObject
            {
                ["width"] = Prop("integer", "Logical width in pixels (1..8192)."),
                ["height"] = Prop("integer", "Logical height in pixels (1..8192)."),
                ["scale"] = Prop("number", "Optional DPI render scale (0.25..8)."),
                ["screenshot"] = Prop("boolean", "Also capture a screenshot after resizing."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "width", "height"),
        ToolSchema("set_theme", "Switch the window color scheme between light, dark, or system.",
            new JsonObject
            {
                ["theme"] = Prop("string", "Color scheme: light, dark, or system."),
                ["screenshot"] = Prop("boolean", "Also capture a screenshot after switching theme."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "theme"),
        ToolSchema("wait_frames", "Advance 1..120 rendered frames (for animations or async layout).",
            new JsonObject
            {
                ["frames"] = Prop("integer", "Number of frames to advance (default 1, max 120)."),
                ["screenshot"] = Prop("boolean", "Also capture a screenshot after advancing frames."),
                ["session"] = Prop("string", "Optional window session id."),
            }),
        ToolSchema("verify_hot_reload", "Wait for a newer hot-reloaded frame since a revision token and optionally assert text/size/computed style.",
            new JsonObject
            {
                ["since"] = Prop("string", "Revision token 'ID:REV' from an earlier get_tree/screenshot."),
                ["target"] = Prop("string", "Optional selector or eN to inspect and assert against."),
                ["expect"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Assertions in 'key=value' form (text, width, height, or CSS property).",
                },
                ["screenshot"] = Prop("boolean", "Also capture a screenshot of the verified frame."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "since"),
        ToolSchema("get_console_logs", "Read recent application console output lines.",
            new JsonObject
            {
                ["lines"] = Prop("integer", "Maximum trailing lines to return (default 60, max 500)."),
                ["session"] = Prop("string", "Optional window session id."),
            }),
        ToolSchema("invoke_console_command", "Invoke a registered DevTools Console domain command.",
            new JsonObject
            {
                ["name"] = Prop("string", "Registered console command name."),
                ["args"] = new JsonObject { ["type"] = "object", ["description"] = "Command arguments object." },
                ["session"] = Prop("string", "Optional window session id."),
            }, "name"),
        ToolSchema("devtools_call", "Call any raw DevTools JSON-RPC method (e.g. Tree.getDocument, Css.getComputedStyle, Layout.getBoxModel, Perf.getMetrics).",
            new JsonObject
            {
                ["method"] = Prop("string", "DevTools protocol method name in Domain.method format."),
                ["params"] = new JsonObject { ["type"] = "object", ["description"] = "Optional JSON-RPC params object." },
                ["target"] = Prop("string", "Optional DevTools target id."),
                ["session"] = Prop("string", "Optional window session id."),
            }, "method"),
    };

    static JsonObject ToolSchema(string name, string description, JsonObject properties, params string[] required)
    {
        var inputSchema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required.Length > 0)
        {
            var req = new JsonArray();
            foreach (string r in required) req.Add(r);
            inputSchema["required"] = req;
        }
        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = inputSchema,
        };
    }

    static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description,
    };
}
