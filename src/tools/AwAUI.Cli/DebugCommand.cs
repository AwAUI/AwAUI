using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;

namespace AwAUI.Cli;

internal static partial class DebugCommand
{
    sealed class DebugFailure(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
        public object? Evidence { get; init; }
    }

    const string Usage = """
        awaui debug [sessions|status|snapshot|a11y|inspect|metrics|screenshot|verify|logs] [selector|eN]
        awaui debug click <selector|eN> | --x X --y Y [--screenshot] [--json]
        awaui debug hover <selector|eN> | --x X --y Y [--screenshot] [--json]
        awaui debug type [selector|eN] --text TEXT [--screenshot] [--json]
        awaui debug key <KEY> [selector|eN] [--screenshot] [--json]
        awaui debug scroll [<selector|eN> | --x X --y Y] --delta-y N [--screenshot] [--json]
        awaui debug resize <WxH> | --width W --height H [--scale S] [--screenshot] [--json]
        awaui debug theme <light|dark|system> [--screenshot] [--json]
        awaui debug wait-frames [N] [--screenshot] [--json]
        awaui debug mcp [--project PATH] [--session ID] [--headless] [--no-watch] [--no-check] [--remote WS_URL]
          Run a stdio MCP (Model Context Protocol) server for AI agent closed-loop debugging.
        awaui debug replay PLAN.json --session ID [--compare REPORT.json] [--timeout MS] [--json]
          Start a test app with dev --agent --allow-input.
        awaui debug trace start|stop|show --session ID [--json]
        awaui debug memory take [--label NAME] --session ID [--json]
        awaui debug memory list --session ID [--json]
        awaui debug memory diff --baseline N --current N --session ID [--json]
        awaui debug devtools [--session ID] [--json]
          Print the window's DevTools protocol endpoint (loopback WebSocket, JSON-RPC 2.0).
        awaui debug call METHOD [--params JSON] [--target ID] [--session ID] [--json]
          Call any DevTools protocol method, e.g. Tree.getDocument, Css.getComputedStyle, Perf.getMetrics.
          Use --session ID for trace and memory. Stop a trace within 120 s.
          --project PATH    Select a project or project directory (default: current workspace)
          --session ID      Select a window by id from sessions
          --probe           Include first component hints via bounded snapshots (sessions)
          --since ID:REV    Require a newer hot-reloaded frame in the same window (verify)
          --expect KEY=VALUE Check text, width, height or a reported style (repeatable; all must match)
          --timeout MS      Wait up to 15000 ms by default
          --screenshot      Also capture a PNG (snapshot, a11y, inspect, verify, actions)
          --scale S         DPI/screenshot scale (screenshot, resize)
          --output PATH     Write screenshot PNG to a specific path (screenshot)
          --json            Write one JSON object; nonzero exit means failure

        Start once: awaui dev --agent <project> [--headless] [--allow-input]
        Multiple windows: awaui debug sessions --probe --json, then select --session ID.
        Sample latest frame and memory: awaui debug metrics --session ID --json
        Run awaui debug snapshot, edit source files, then awaui debug verify --since ID:REV.
        """;

    public static int Run(List<string> args, TextWriter output, TextWriter error)
    {
        bool json = args.Contains("--json");
        if (args.Count > 0 && args[0] == "mcp")
        {
            if (args.Contains("--help") || args.Contains("-h")) { output.WriteLine(McpUsage); return 0; }
            return RunMcp(args.GetRange(1, args.Count - 1), output, error);
        }
        if (args.Contains("--help") || args.Contains("-h")) { output.WriteLine(Usage); return 0; }
        try
        {
            ExecuteAsync(args, output, json).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
            InvalidOperationException or TimeoutException or OperationCanceledException or JsonException)
        {
            string message = ex is TimeoutException or OperationCanceledException
                ? "No confirmed frame before timeout. Check awaui debug logs and status; do not assume the edit was applied."
                : ex.Message;
            string code = ex switch
            {
                DebugFailure failure => failure.Code,
                ArgumentException => "invalid_arguments",
                TimeoutException or OperationCanceledException => "timeout",
                IOException or JsonException => "transport_error",
                _ => "debug_error",
            };
            if (json) output.WriteLine(JsonSerializer.Serialize(new { error = message, code, result = (ex as DebugFailure)?.Evidence }));
            else error.WriteLine("awaui: " + message);
            return CliApplication.ExitFailure;
        }
    }

    static async Task ExecuteAsync(List<string> args, TextWriter output, bool json)
    {
        string? project = null, session = null, token = null, command = null, target = null, extraArg = null;
        string? comparison = null;
        string? callParams = null, callTarget = null;
        string? snapshotLabel = null;
        string? textValue = null, keyValue = null, outputPath = null;
        float? coordX = null, coordY = null;
        int? deltaY = null, width = null, height = null;
        double? scaleValue = null;
        long? baseline = null, current = null;
        static long SnapshotId(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long n) && n > 0
            ? n : throw new ArgumentException("Snapshot ids must be positive integers from memory list in this session.");
        static float ParseFloat(string value, string option) => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n)
            ? n : throw new ArgumentException($"Invalid number for {option}: {value}");
        static int ParseInt(string value, string option) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
            ? n : throw new ArgumentException($"Invalid integer for {option}: {value}");
        static double ParseDouble(string value, string option) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n)
            ? n : throw new ArgumentException($"Invalid number for {option}: {value}");
        int timeout = 15000;
        var expectations = new List<string>();
        bool probe = false;
        bool screenshot = false;
        for (int i = 0; i < args.Count; i++)
        {
            string option = args[i];
            string Value() => ++i < args.Count && !args[i].StartsWith("--", StringComparison.Ordinal)
                ? args[i] : throw new ArgumentException("Missing value: " + option);
            switch (option)
            {
                case "--json": break;
                case "--project": project = Value(); break;
                case "--session": session = Value(); break;
                case "--since": token = Value(); break;
                case "--expect": expectations.Add(Value()); break;
                case "--compare": comparison = Value(); break;
                case "--label": snapshotLabel = Value(); break;
                case "--params": callParams = Value(); break;
                case "--target": callTarget = Value(); break;
                case "--baseline": baseline = SnapshotId(Value()); break;
                case "--current": current = SnapshotId(Value()); break;
                case "--x": coordX = ParseFloat(Value(), option); break;
                case "--y": coordY = ParseFloat(Value(), option); break;
                case "--delta-y": deltaY = ParseInt(Value(), option); break;
                case "--text": textValue = Value(); break;
                case "--key": keyValue = Value(); break;
                case "--width": width = ParseInt(Value(), option); break;
                case "--height": height = ParseInt(Value(), option); break;
                case "--scale": scaleValue = ParseDouble(Value(), option); break;
                case "-o":
                case "--output": outputPath = Value(); break;
                case "--probe": probe = true; break;
                case "--screenshot": screenshot = true; break;
                case "--timeout":
                    if (!int.TryParse(Value(), out timeout) || timeout is < 1 or > 120000)
                        throw new ArgumentException("--timeout must be 1..120000 ms");
                    break;
                default:
                    if (option.StartsWith('-') || extraArg != null) throw new ArgumentException("Unexpected argument: " + option);
                    if (command == null) command = option;
                    else if (target == null) target = option;
                    else extraArg = option;
                    break;
            }
        }
        command ??= "status";
        bool isKeyCommand = command == "key";
        if (extraArg != null && !isKeyCommand)
            throw new ArgumentException("Unexpected argument: " + extraArg);
        if (isKeyCommand)
        {
            if (keyValue == null)
            {
                if (target == null) throw new ArgumentException("Use debug key <KEY> [selector|eN] or --key KEY.");
                keyValue = target;
                target = extraArg;
            }
            else if (extraArg != null)
            {
                throw new ArgumentException("Unexpected argument: " + extraArg);
            }
        }
        if (command == "replay" && (target == null || !Guid.TryParseExact(session, "N", out _) || screenshot))
            throw new ArgumentException("Use debug replay PLAN.json --session ID [--json].");
        if (comparison != null && command != "replay") throw new ArgumentException("--compare needs replay.");
        bool capture = command is "trace" or "memory";
        string operation = command + "." + target;
        if (capture && (operation is not ("trace.start" or "trace.stop" or "trace.show" or "memory.take" or "memory.list" or "memory.diff") ||
            screenshot || !Guid.TryParseExact(session, "N", out _)))
            throw new ArgumentException("Choose a capture operation and --session ID from awaui debug sessions.\n" + Usage);
        if (snapshotLabel != null && (operation != "memory.take" || string.IsNullOrWhiteSpace(snapshotLabel) || snapshotLabel.Length > 80 || snapshotLabel.Any(char.IsControl)))
            throw new ArgumentException("Use --label with memory take only (1..80 printable characters).");
        if (operation == "memory.diff" ? baseline == null || current == null || baseline == current : baseline != null || current != null)
            throw new ArgumentException("Use memory diff --baseline N --current M with two different snapshot ids.");
        if (command is not ("replay" or "trace" or "memory" or "sessions" or "metrics" or "status" or "snapshot" or "a11y" or "inspect" or "verify" or "screenshot" or "logs" or "devtools" or "call" or "click" or "hover" or "scroll" or "type" or "key" or "resize" or "theme" or "wait-frames") ||
            (command is "inspect" or "call" && target == null) || (command is "sessions" or "metrics" or "status" or "logs" or "devtools" && (target != null || screenshot)) ||
            (command == "a11y" && target != null) ||
            (command == "call" && screenshot) || ((callParams != null || callTarget != null) && command != "call") ||
            (probe && command != "sessions") ||
            (token != null && command != "verify")) throw new ArgumentException(Usage);
        if (expectations.Count > 0 && (command != "verify" || target == null || expectations.Any(e => e.IndexOf('=') <= 0)))
            throw new ArgumentException("Use verify <selector|eN> --since ID:REV --expect KEY=VALUE.");
        if (coordX.HasValue != coordY.HasValue)
            throw new ArgumentException("Specify both --x and --y coordinates.");
        if (coordX.HasValue && command is not ("click" or "hover" or "scroll"))
            throw new ArgumentException("--x/--y are only valid with click, hover, or scroll.");
        if (coordX.HasValue && target != null)
            throw new ArgumentException("Specify either a selector/eN or --x/--y, not both.");
        if (command is "click" or "hover" && target == null && !coordX.HasValue)
            throw new ArgumentException($"Use debug {command} <selector|eN> or --x X --y Y.");
        if (command == "scroll")
        {
            if (deltaY is null or 0 or < -4000 or > 4000)
                throw new ArgumentException("Use debug scroll [<selector|eN> | --x X --y Y] --delta-y N (non-zero, -4000..4000).");
            if (target == null && !coordX.HasValue)
                throw new ArgumentException("Use debug scroll <selector|eN> --delta-y N or --x X --y Y --delta-y N.");
        }
        else if (deltaY != null) throw new ArgumentException("--delta-y is only valid with scroll.");
        if (command == "type")
        {
            if (string.IsNullOrEmpty(textValue) || textValue.Length > 512)
                throw new ArgumentException("Use debug type [selector|eN] --text TEXT (1..512 characters).");
        }
        else if (textValue != null) throw new ArgumentException("--text is only valid with type.");
        if (keyValue != null && !isKeyCommand) throw new ArgumentException("--key is only valid with key.");

        int frames = 0;
        if (command == "wait-frames")
        {
            frames = target == null ? 1 : ParseInt(target, "frames");
            if (frames is < 1 or > 120) throw new ArgumentException("wait-frames count must be 1..120.");
            target = null;
        }
        string? themeName = null;
        if (command == "theme")
        {
            if (target is null || target.ToLowerInvariant() is not ("light" or "dark" or "system"))
                throw new ArgumentException("Use debug theme <light|dark|system>.");
            themeName = target.ToLowerInvariant();
            target = null;
        }
        if (command == "resize")
        {
            if (target != null)
            {
                string[] dims = target.Split('x', 'X');
                if (dims.Length != 2 || width != null || height != null)
                    throw new ArgumentException("Use debug resize <WxH> or --width W --height H [--scale S].");
                width = ParseInt(dims[0], "width");
                height = ParseInt(dims[1], "height");
                target = null;
            }
            if (width is null or < 1 or > 8192 || height is null or < 1 or > 8192)
                throw new ArgumentException("Width and height must be 1..8192.");
            if (scaleValue is { } s && s is < 0.25 or > 8)
                throw new ArgumentException("--scale must be 0.25..8.");
        }
        else if (width != null || height != null)
        {
            throw new ArgumentException("--width/--height are only valid with resize.");
        }
        if (scaleValue != null && command is not ("resize" or "screenshot") && !screenshot)
            throw new ArgumentException("--scale is only valid with resize or screenshot.");
        if (scaleValue is { } sc && sc is < 0.25 or > 8)
            throw new ArgumentException("--scale must be 0.25..8.");
        if (outputPath != null && command != "screenshot" && !screenshot)
            throw new ArgumentException("--output is only valid with screenshot or --screenshot.");

        int since = -1;
        if (command == "verify")
        {
            if (token?.Split(':') is not [var key, var value] || !Guid.TryParseExact(key, "N", out _) ||
                !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out since) ||
                (session != null && key != session))
                throw new ArgumentException("verify requires --since ID:REV from awaui debug snapshot in the same session.");
            session = key;
        }
        var windows = Discover(project).Where(w => session == null || w.Id == session).ToList();
        if (command == "sessions")
        {
            await ListSessionsAsync(windows, probe, timeout, json, output).ConfigureAwait(false);
            return;
        }
        if (windows.Count == 0) throw new DebugFailure(session == null ? "no_window" : "session_closed", session == null
            ? "No active window. Run awaui dev --agent <project> once, or use --project PATH."
            : "Session closed or restarted. Take a fresh snapshot; the original edit is unverified.");
        if (windows.Count > 1)
        {
            string choices = string.Join("\n", windows.Select(w => $"{w.Project} (pid {w.Pid}) --session {w.Id}"));
            throw new DebugFailure("multiple_windows", "Multiple windows. Run awaui debug sessions --probe --json. Select one:\n" + choices);
        }
        var window = windows[0];
        if (command == "logs")
        {
            var tail = ReadLogTail(window, 60);
            output.WriteLine(json ? JsonSerializer.Serialize(new { session = window.Id, lines = tail }) : string.Join("\n", tail));
            return;
        }

        if (command == "devtools")
        {
            if (window.DevTools is null)
                throw new DebugFailure("devtools_unavailable", "This window does not expose a DevTools endpoint (older runtime or AWAUI_AGENT_DEVTOOLS=0).");
            output.WriteLine(json ? JsonSerializer.Serialize(new { session = window.Id, project = window.Project, endpoint = window.DevTools }) : window.DevTools);
            return;
        }

        using var deadline = new CancellationTokenSource(timeout);
        if (command == "call")
        {
            await CallDevToolsAsync(window, target!, callParams, callTarget, output, json, deadline.Token).ConfigureAwait(false);
            return;
        }
        if (command == "replay")
        {
            await ReplayAsync(window, target!, comparison, output, json, deadline.Token).ConfigureAwait(false);
            return;
        }
        if (capture)
        {
            var captureRequest = new AgentRequest(operation, Label: snapshotLabel, BaselineId: baseline ?? 0, CurrentId: current ?? 0);
            var response = await QueryAsync(window, captureRequest, deadline.Token).ConfigureAwait(false);
            if (response.Error != null) throw new DebugFailure(response.ErrorCode ?? "capture_failed", response.Error);
            if (response.Capture is not { } result)
                throw new DebugFailure("unsupported_capture", "The selected runtime does not support this capture operation.");
            if (json) output.WriteLine(JsonSerializer.Serialize(new { session = window.Id, project = window.Project, operation, result }));
            else if (operation == "trace.start") output.WriteLine($"Recording. Stop within 120 seconds: awaui debug trace stop --session {window.Id}");
            else if (command == "trace")
            {
                output.WriteLine($"Retained {result.GetProperty("frameCount")} of {result.GetProperty("observed")} frames. Use --json for the timeline.");
                output.WriteLine(result.GetProperty("summary"));
            }
            else output.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        bool capturePng = screenshot || command == "screenshot";
        var request = new AgentRequest(
            command,
            target,
            since,
            capturePng,
            DeltaY: deltaY ?? 0,
            Text: textValue,
            X: coordX,
            Y: coordY,
            Key: keyValue,
            Width: width ?? 0,
            Height: height ?? 0,
            Scale: command == "resize" ? scaleValue ?? 0 : 0,
            Theme: themeName,
            Frames: frames,
            ScreenshotScale: capturePng && scaleValue.HasValue ? (float)scaleValue.Value : 0);
        AgentReply reply;
        do
        {
            reply = await QueryAsync(window, request, deadline.Token).ConfigureAwait(false);
            if (reply.Error != null) throw new DebugFailure(reply.ErrorCode ?? "debug_error", reply.Error);
            if (reply.Pending) await Task.Delay(120, deadline.Token).ConfigureAwait(false);
        } while (reply.Pending);

        // Single-step input actions request a frame asynchronously unless screenshot already rendered it.
        if (command is "click" or "hover" or "scroll" or "type" or "key" && !capturePng)
            reply = await WaitForActionFrameAsync(window, reply, deadline.Token).ConfigureAwait(false);

        string revision = window.Id + ":" + reply.Revision;
        if (command == "metrics" && reply.Metrics == null)
            throw new DebugFailure("unsupported_metrics", "This app does not expose metrics. Use a runtime with debug metrics support.");
        try
        {
            foreach (string expectation in expectations) CheckExpectation(reply, expectation);
        }
        catch (InvalidOperationException ex)
        {
            throw new DebugFailure("expectation_failed", ex.Message);
        }
        string? image = null;
        if (reply.Png != null)
        {
            image = outputPath != null
                ? Path.GetFullPath(outputPath)
                : Path.Combine(AgentWindow.DirectoryPath, $"{window.Id}-{reply.Frame}-{Guid.NewGuid():N}.png");
            string? dir = Path.GetDirectoryName(image);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(image, reply.Png);
        }
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                session = window.Id, project = window.Project, pid = window.Pid, revision, frame = reply.Frame,
                verified = command == "verify", inputEnabled = reply.InputEnabled, actionApplied = reply.ActionApplied ? (bool?)true : null,
                width = reply.Width, height = reply.Height, scale = reply.Scale, theme = reply.Theme,
                nodes = reply.Nodes, a11yNodes = reply.A11yNodes, styles = reply.Styles,
                truncated = reply.Truncated, screenshot = image, metrics = reply.Metrics,
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
            return;
        }
        output.WriteLine($"{Path.GetFileNameWithoutExtension(window.Project)} pid:{window.Pid} frame:{reply.Frame} revision:{revision}");
        if (command == "status")
        {
            string info = reply.Width is { } w && reply.Height is { } h
                ? $" ({w:0.#}x{h:0.#} @{reply.Scale ?? 1:0.##}x, theme:{reply.Theme ?? "light"})"
                : "";
            output.WriteLine($"Hot reload session{info}. Run awaui debug snapshot before editing.");
        }
        if (command is "click" or "hover" or "scroll" or "type" or "key" or "resize" or "theme" or "wait-frames")
        {
            string details = command switch
            {
                "resize" => $"Resized to {reply.Width:0.#}x{reply.Height:0.#} @{reply.Scale ?? 1:0.##}x.",
                "theme" => $"Theme set to {reply.Theme}.",
                "wait-frames" => $"Advanced {frames} frame(s).",
                _ => $"Action '{command}' applied.",
            };
            output.WriteLine(details);
        }
        if (reply.Metrics is { } metrics)
        {
            var f = metrics.LastFrame;
            output.WriteLine(FormattableString.Invariant($"Latest tick #{f.FrameId} rendered:{f.Rendered} total:{f.TotalMs:0.##} ms  build:{f.BuildMs:0.##} style:{f.StyleMs:0.##} layout:{f.LayoutMs:0.##} paint:{f.PaintMs:0.##} raster:{f.RasterMs:0.##}  dropped (host):{metrics.DroppedFrames}"));
            if (metrics.Memory is { } mem)
                output.WriteLine($"Managed:{mem.ManagedBytes} B  working set (bytes):{mem.WorkingSetBytes?.ToString() ?? "n/a"}  elements:{mem.ElementCount?.ToString() ?? "n/a"}  components:{mem.ComponentCount?.ToString() ?? "n/a"}");
            else output.WriteLine("Memory unavailable.");
        }
        if (command == "verify") output.WriteLine(expectations.Count == 0
            ? "Hot reload rendered in the same window. Check the result below."
            : "Hot reload rendered. Matched: " + string.Join(", ", expectations));
        if (reply.Nodes != null)
        {
            foreach (var node in reply.Nodes)
            {
                var label = node.Tag ?? "text";
                if (node.Id != null) label += "#" + node.Id;
                if (node.Classes != null) label += "." + node.Classes.Replace(' ', '.');
                if (node.Text != null) label += " " + JsonSerializer.Serialize(node.Text);
                if (node.Width != null) label += node.X != null
                    ? $" ({node.X:0.#},{node.Y:0.#} {node.Width:0.#}x{node.Height:0.#})"
                    : $" {node.Width:0.#}x{node.Height:0.#}";
                if (node.Component != null) label += " " + node.Component;
                if (node.Source != null) label += " " + node.Source;
                output.WriteLine($"{new string(' ', node.Depth * 2)}[{node.Ref}] {label}");
            }
            if (reply.Truncated) output.WriteLine("Truncated. Use snapshot <selector|eN> for a subtree.");
        }
        if (reply.A11yNodes != null)
        {
            foreach (var node in reply.A11yNodes)
            {
                var label = node.Role;
                if (!string.IsNullOrEmpty(node.Name)) label += " " + JsonSerializer.Serialize(node.Name);
                if (!string.IsNullOrEmpty(node.States)) label += " [" + node.States + "]";
                label += $" ({node.X:0.#},{node.Y:0.#} {node.Width:0.#}x{node.Height:0.#})";
                output.WriteLine($"{new string(' ', node.Depth * 2)}[{node.Ref}] {label}");
            }
            if (reply.Truncated) output.WriteLine("Truncated accessibility tree.");
        }
        if (reply.Styles != null)
            foreach (var style in reply.Styles) output.WriteLine($"  {style.Key}: {style.Value}");
        if (image != null) output.WriteLine("Screenshot: " + image);
        if (command is "snapshot" or "status" or "inspect") output.WriteLine("Edit files, then: awaui debug verify --since " + revision);
    }

    internal static string[] ReadLogTail(AgentWindow window, int maxLines)
    {
        using var reader = new StreamReader(new FileStream(AgentWindow.LogPath(window.Run), FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd().Split('\n').TakeLast(maxLines).ToArray();
    }

    internal static async Task<AgentReply> WaitForActionFrameAsync(AgentWindow window, AgentReply applied, CancellationToken token)
    {
        while (true)
        {
            var next = await QueryAsync(window, new AgentRequest("status"), token).ConfigureAwait(false);
            if (next.Error != null) throw new DebugFailure(next.ErrorCode ?? "debug_error", next.Error);
            if (next.HostFrame > applied.HostFrame)
            {
                next.ActionApplied = true;
                return next;
            }
            await Task.Delay(15, token).ConfigureAwait(false);
        }
    }

    internal static void CheckExpectation(AgentReply reply, string expectation)
    {
        int separator = expectation.IndexOf('=');
        if (separator <= 0 || reply.Nodes is not { Count: > 0 }) throw new ArgumentException("Expected KEY=VALUE and one target.");
        var node = reply.Nodes[0];
        string key = expectation[..separator];
        string? actual = key switch
        {
            "text" => node.Text,
            "width" => node.Width?.ToString(CultureInfo.InvariantCulture),
            "height" => node.Height?.ToString(CultureInfo.InvariantCulture),
            _ => reply.Styles?.GetValueOrDefault(key),
        };
        if (actual == null || actual != expectation[(separator + 1)..])
            throw new InvalidOperationException($"Hot reload rendered, but expected {expectation}; got {actual ?? "<unavailable>"}.");
    }

    static async Task ListSessionsAsync(List<AgentWindow> windows, bool probe, int timeout, bool json, TextWriter output)
    {
        using var deadline = new CancellationTokenSource(timeout);
        var sessions = await Task.WhenAll(windows.OrderBy(w => w.Id, StringComparer.Ordinal).Select(async window =>
        {
            string? component = null;
            string? revision = null;
            if (probe)
            {
                try
                {
                    // Older runtimes already support bounded snapshots. Return a hint, never the tree or text.
                    var reply = await QueryAsync(window, new AgentRequest("snapshot"), deadline.Token).ConfigureAwait(false);
                    if (reply.Error == null && !reply.Pending)
                    {
                        component = reply.Nodes?.FirstOrDefault(n => !string.IsNullOrEmpty(n.Component))?.Component;
                        revision = window.Id + ":" + reply.Revision;
                    }
                }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or JsonException or UnauthorizedAccessException)
                {
                    // One unresponsive window must not hide other candidates.
                }
            }
            return new { session = window.Id, project = window.Project, pid = window.Pid, component, revision };
        })).ConfigureAwait(false);
        if (json) output.WriteLine(JsonSerializer.Serialize(new { sessions }));
        else if (sessions.Length == 0) output.WriteLine("No matching windows. Run awaui dev --agent <project>.");
        else foreach (var item in sessions)
        {
            string hint = !probe ? "" : item.revision == null ? " [unavailable]" : " [" + (item.component ?? "unknown") + "]";
            output.WriteLine($"{item.project} (pid {item.pid}){hint} --session {item.session}");
        }
    }

    static IEnumerable<AgentWindow> Discover(string? project)
    {
        if (!Directory.Exists(AgentWindow.DirectoryPath)) yield break;
        string scope = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project ?? Environment.CurrentDirectory));
        foreach (string path in Directory.EnumerateFiles(AgentWindow.DirectoryPath, "*.json"))
        {
            AgentWindow? window;
            try
            {
                window = JsonSerializer.Deserialize(File.ReadAllText(path), AgentJson.Default.AgentWindow);
                if (window == null || !Guid.TryParseExact(window.Id, "N", out _) || window.Marker != path ||
                    !Guid.TryParseExact(window.Run, "N", out _) || !File.Exists(AgentWindow.LogPath(window.Run)) ||
                    !Path.IsPathFullyQualified(window.Project)) continue;
                string folder = Path.GetDirectoryName(window.Project)!;
                if (scope != window.Project && scope != folder &&
                    (project != null || !(Under(folder, scope) || Under(scope, folder)))) continue;
                if (!IsAlive(window.Pid))
                {
                    // The process was killed before it could clean up: drop its marker so it never shows up again.
                    try { File.Delete(path); }
                    catch (IOException) { }
                    continue;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
                InvalidOperationException or JsonException) { continue; }
            yield return window;
        }
    }

    static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    static bool Under(string dir, string parent)
    {
        string rel = Path.GetRelativePath(parent, dir);
        return !Path.IsPathRooted(rel) && rel != ".." && !rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    static async Task<AgentReply> QueryAsync(AgentWindow window, AgentRequest request, CancellationToken token)
    {
        using var pipe = new NamedPipeClientStream(".", window.Pipe, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(2000, token).ConfigureAwait(false);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(request, AgentJson.Default.AgentRequest);
        if (bytes.Length > 8192) throw new ArgumentException("Selector too long.");
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length), token).ConfigureAwait(false);
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(pipe, AgentJson.Default.AgentReply, token).ConfigureAwait(false)
            ?? throw new IOException("Empty debug response.");
    }
}
