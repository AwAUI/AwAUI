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
        awaui debug [sessions|status|snapshot|inspect|metrics|screenshot|verify|logs] [selector|eN]
        awaui debug replay PLAN.json --session ID [--compare REPORT.json] [--timeout MS] [--json]
          Start a test app with dev --agent --allow-input. See docs/devtools-and-hotreload.md.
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
          --screenshot      Also capture a PNG (snapshot, inspect, verify)
          --json            Write one JSON object; nonzero exit means failure

        Start once: awaui dev --agent <project>
        Multiple windows: awaui debug sessions --probe --json, then select --session ID.
        Sample latest frame and memory: awaui debug metrics --session ID --json
        Run awaui debug snapshot, edit source files, then awaui debug verify --since ID:REV.
        """;

    public static int Run(List<string> args, TextWriter output, TextWriter error)
    {
        bool json = args.Contains("--json");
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
        string? project = null, session = null, token = null, command = null, target = null;
        string? comparison = null;
        string? callParams = null, callTarget = null;
        string? snapshotLabel = null;
        long? baseline = null, current = null;
        static long SnapshotId(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long n) && n > 0
            ? n : throw new ArgumentException("Snapshot ids must be positive integers from memory list in this session.");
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
                case "--probe": probe = true; break;
                case "--screenshot": screenshot = true; break;
                case "--timeout":
                    if (!int.TryParse(Value(), out timeout) || timeout is < 1 or > 120000)
                        throw new ArgumentException("--timeout must be 1..120000 ms");
                    break;
                default:
                    if (option.StartsWith('-') || target != null) throw new ArgumentException("Unexpected argument: " + option);
                    if (command == null) command = option;
                    else target = option;
                    break;
            }
        }
        command ??= "status";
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
        if (command is not ("replay" or "trace" or "memory" or "sessions" or "metrics" or "status" or "snapshot" or "inspect" or "verify" or "screenshot" or "logs" or "devtools" or "call") ||
            (command is "inspect" or "call" && target == null) || (command is "sessions" or "metrics" or "status" or "logs" or "devtools" && (target != null || screenshot)) ||
            (command == "call" && screenshot) || ((callParams != null || callTarget != null) && command != "call") ||
            (probe && command != "sessions") ||
            (token != null && command != "verify")) throw new ArgumentException(Usage);
        if (expectations.Count > 0 && (command != "verify" || target == null || expectations.Any(e => e.IndexOf('=') <= 0)))
            throw new ArgumentException("Use verify <selector|eN> --since ID:REV --expect KEY=VALUE.");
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
            using var reader = new StreamReader(new FileStream(AgentWindow.LogPath(window.Run), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var tail = reader.ReadToEnd().Split('\n').TakeLast(60).ToArray();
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
        var request = new AgentRequest(command, target, since, screenshot || command == "screenshot");
        AgentReply reply;
        do
        {
            reply = await QueryAsync(window, request, deadline.Token).ConfigureAwait(false);
            if (reply.Error != null) throw new InvalidOperationException(reply.Error);
            if (reply.Pending) await Task.Delay(120, deadline.Token).ConfigureAwait(false);
        } while (reply.Pending);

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
            image = Path.Combine(AgentWindow.DirectoryPath, $"{window.Id}-{reply.Frame}-{Guid.NewGuid():N}.png");
            File.WriteAllBytes(image, reply.Png);
        }
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                session = window.Id, project = window.Project, pid = window.Pid, revision, frame = reply.Frame,
                verified = command == "verify", inputEnabled = reply.InputEnabled, nodes = reply.Nodes, styles = reply.Styles,
                truncated = reply.Truncated, screenshot = image, metrics = reply.Metrics,
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return;
        }
        output.WriteLine($"{Path.GetFileNameWithoutExtension(window.Project)} pid:{window.Pid} frame:{reply.Frame} revision:{revision}");
        if (command == "status") output.WriteLine("Hot reload session. Run awaui debug snapshot before editing.");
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
                if (node.Width != null) label += $" {node.Width:0.#}x{node.Height:0.#}";
                if (node.Component != null) label += " " + node.Component;
                if (node.Source != null) label += " " + node.Source;
                output.WriteLine($"{new string(' ', node.Depth * 2)}[{node.Ref}] {label}");
            }
            if (reply.Truncated) output.WriteLine("Truncated. Use snapshot <selector|eN> for a subtree.");
        }
        if (reply.Styles != null)
            foreach (var style in reply.Styles) output.WriteLine($"  {style.Key}: {style.Value}");
        if (image != null) output.WriteLine("Screenshot: " + image);
        if (command is "snapshot" or "status" or "inspect") output.WriteLine("Edit files, then: awaui debug verify --since " + revision);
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
