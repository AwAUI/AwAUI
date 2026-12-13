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

internal static class DebugCommand
{
    const string Usage = """
        awaui debug [status|snapshot|inspect|screenshot|verify|logs] [selector|eN]
          --project PATH    Select a project or project directory (default: current workspace)
          --session ID      Select a window by id from status
          --since ID:REV    Require a newer hot-reloaded frame in the same window (verify)
          --expect KEY=VALUE Check a unique verify target: text, width, height or a reported style
          --timeout MS      Wait up to 15000 ms by default
          --screenshot      Also capture a PNG (snapshot, inspect, verify)
          --json            Write one JSON object; nonzero exit means failure

        Start once: awaui dev --agent <project>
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
            if (json) output.WriteLine(JsonSerializer.Serialize(new { error = message }));
            else error.WriteLine("awaui: " + message);
            return CliApplication.ExitFailure;
        }
    }

    static async Task ExecuteAsync(List<string> args, TextWriter output, bool json)
    {
        string? project = null, session = null, token = null, command = null, target = null;
        int timeout = 15000;
        string? expectation = null;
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
                case "--expect": expectation = Value(); break;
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
        if (command is not ("status" or "snapshot" or "inspect" or "verify" or "screenshot" or "logs") ||
            (command == "inspect" && target == null) || (command is "status" or "logs" && (target != null || screenshot)) ||
            (token != null && command != "verify")) throw new ArgumentException(Usage);
        if (expectation != null && (command != "verify" || target == null || expectation.IndexOf('=') <= 0))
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
        if (windows.Count == 0) throw new InvalidOperationException(session == null
            ? "No active window. Run awaui dev --agent <project> once, or use --project PATH."
            : "Session closed or restarted. Take a fresh snapshot; the original edit is unverified.");
        if (windows.Count > 1)
        {
            string choices = string.Join("\n", windows.Select(w => $"{w.Project} (pid {w.Pid}) --session {w.Id}"));
            throw new InvalidOperationException("Multiple windows. Select one:\n" + choices);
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

        using var deadline = new CancellationTokenSource(timeout);
        var request = new AgentRequest(command, target, since, screenshot || command == "screenshot");
        AgentReply reply;
        do
        {
            reply = await QueryAsync(window, request, deadline.Token).ConfigureAwait(false);
            if (reply.Error != null) throw new InvalidOperationException(reply.Error);
            if (reply.Pending) await Task.Delay(120, deadline.Token).ConfigureAwait(false);
        } while (reply.Pending);

        string revision = window.Id + ":" + reply.Revision;
        if (expectation != null) CheckExpectation(reply, expectation);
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
                verified = command == "verify", nodes = reply.Nodes, styles = reply.Styles,
                truncated = reply.Truncated, screenshot = image,
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return;
        }
        output.WriteLine($"{Path.GetFileNameWithoutExtension(window.Project)} pid:{window.Pid} frame:{reply.Frame} revision:{revision}");
        if (command == "status") output.WriteLine("Hot reload session. Run awaui debug snapshot before editing.");
        if (command == "verify") output.WriteLine(expectation == null
            ? "Hot reload rendered in the same window. Check the result below."
            : "Hot reload rendered. Matched: " + expectation);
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
                using var process = Process.GetProcessById(window.Pid);
                if (process.HasExited) continue;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
                InvalidOperationException or JsonException) { continue; }
            yield return window;
        }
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
