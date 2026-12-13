using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;
using AwAUI.Diagnostics.Inspection;

namespace AwAUI.UI;

/// <summary>Read-only, per-window diagnostics. Never expose a debug listener on the network.</summary>
internal sealed class AgentSession : IDisposable
{
    readonly UIHost _host;
    readonly AgentWindow _window;
    readonly CancellationTokenSource _stop = new();
    readonly InspectableTree _tree;
    int _revision;
    bool _invalidated;
    long _presented;

    internal static AgentSession? TryAttach(UIHost host)
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ||
            OperatingSystem.IsTvOS() || OperatingSystem.IsMacCatalyst()) return null;
        string? run = Environment.GetEnvironmentVariable("AWAUI_AGENT_RUN");
        string? project = Environment.GetEnvironmentVariable("AWAUI_AGENT_PROJECT");
        if (!Guid.TryParseExact(run, "N", out _) || string.IsNullOrEmpty(project) ||
            !File.Exists(AgentWindow.LogPath(run))) return null;
        return new AgentSession(host, new AgentWindow(Guid.NewGuid().ToString("N"), run, Environment.ProcessId, project));
    }

    AgentSession(UIHost host, AgentWindow window)
    {
        _window = window;
        _host = host;
        _tree = host.EnableDevTools().Target.Tree!;
        host.Root.HotReloadApplied += Invalidate;
        host.FrameCompleted += Presented;
        _ = Task.Run(() => ListenAsync(_stop.Token));
    }

    void Invalidate() => _invalidated = true;

    void Presented(UIHost host)
    {
        if (!host.LastFrame.Rendered) return;
        _presented = host.LastFrame.Frame;
        if (!_invalidated) return;
        // Coalesce multiple metadata callbacks, but never count animations or a dropped frame.
        _invalidated = false;
        _revision++;
    }

    public void Dispose()
    {
        _host.Root.HotReloadApplied -= Invalidate;
        _host.FrameCompleted -= Presented;
        _stop.Cancel();
    }

    async Task ListenAsync(CancellationToken stop)
    {
        try
        {
            using var pipe = new NamedPipeServerStream(_window.Pipe, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await File.WriteAllTextAsync(_window.Marker, JsonSerializer.Serialize(_window, AgentJson.Default.AgentWindow), stop).ConfigureAwait(false);
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    var token = deadline.Token;
                    // Length-prefix requests to bound allocations before parsing untrusted input.
                    var length = new byte[4];
                    await pipe.ReadExactlyAsync(length, token).ConfigureAwait(false);
                    int count = BitConverter.ToInt32(length);
                    if (count is <= 0 or > 8192) continue;
                    var bytes = new byte[count];
                    await pipe.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    if (JsonSerializer.Deserialize(bytes, AgentJson.Default.AgentRequest) is not { } request) continue;
                    var done = new TaskCompletionSource<AgentReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _host.Dispatcher!.Post(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        try { done.TrySetResult(Inspect(request)); }
                        catch (Exception ex) { done.TrySetResult(new AgentReply { Error = ex.Message }); }
                    });
                    var result = await done.Task.WaitAsync(token).ConfigureAwait(false);
                    await JsonSerializer.SerializeAsync(pipe, result, AgentJson.Default.AgentReply, token).ConfigureAwait(false);
                    await pipe.FlushAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException) { }
                finally { pipe.Disconnect(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { Console.Error.WriteLine("[awaui] Debug session unavailable: " + ex.Message); }
        finally
        {
            try { File.Delete(_window.Marker); }
            catch (IOException) { }
        }
    }

    AgentReply Inspect(AgentRequest request)
    {
        if (_presented == 0 || _invalidated) _host.PresentDebugFrame();
        var reply = new AgentReply { Revision = _revision, Frame = _presented,
            Pending = _presented == 0 || _invalidated || request.Since >= _revision };
        if (reply.Pending || request.Command == "status") return reply;
        var target = _host.DevTools!.Target;
        long id = _tree.RootId;
        if (request.Target is { } selector)
        {
            if (selector.StartsWith('e') && long.TryParse(selector.AsSpan(1), out long number))
            {
                if (!_tree.ContainsNode(number)) return new() { Error = "Stale reference. Run awaui debug snapshot again." };
                id = number;
            }
            else
            {
                var matches = new List<long>();
                _tree.QuerySelectorAll(id, selector, matches);
                if (matches.Count != 1) return new() { Error = $"Expected one match, found {matches.Count}. Use an e-reference from snapshot." };
                id = matches[0];
            }
        }
        if (request.Command is "snapshot" or "verify" or "inspect")
        {
            reply.Nodes = new();
            Visit(id, 0, reply, request.Command == "inspect");
        }
        if ((request.Command == "inspect" || (request.Command == "verify" && request.Target != null)) &&
            target.Styles?.GetComputedStyle(id) is { } styles)
        {
            reply.Styles = new();
            foreach (var style in styles)
                if (style.Name is "display" or "width" or "height" or "overflow" or "color" or "background-color" or
                    "font-size" or "opacity" or "visibility" or "align-items" or "justify-content" ||
                    style.Name.StartsWith("padding-", StringComparison.Ordinal) || style.Name.StartsWith("margin-", StringComparison.Ordinal))
                    reply.Styles[style.Name] = style.Value;
        }
        if (request.Screenshot)
        {
            reply.Png = target.Render?.CaptureScreenshot(request.Target == null ? 0 : id, 1);
            if (reply.Png is not { Length: > 0 }) reply.Error = "No screenshot available for this target.";
        }
        return reply;
    }

    void Visit(long id, int depth, AgentReply reply, bool single)
    {
        if (reply.Nodes!.Count >= 256 || depth > 48) { reply.Truncated = true; return; }
        if (_tree.DescribeNode(id) is not { } n) return;
        var box = _tree.GetBoxModel(id);
        var children = new List<long>();
        _tree.GetChildren(id, children);
        string? text = n.Text;
        if (n.Tag is not ("input" or "textarea") && children.Count == 1 &&
            _tree.DescribeNode(children[0]) is { Kind: InspectableNodeKind.Text } child)
        {
            text = child.Text;
            children.Clear();
        }
        reply.Nodes.Add(new AgentNode("e" + id, n.ParentId == 0 ? null : "e" + n.ParentId, n.Tag, n.ElementId,
            n.Classes is { Count: > 0 } ? string.Join(" ", n.Classes) : null,
            text is { Length: > 160 } ? text[..160] + "..." : text, n.ComponentName, n.Source?.ToString(), box?.Width, box?.Height, depth));
        // Do not traverse editor internals or serialize input values, attributes or component state.
        if (single || n.Tag is "input" or "textarea") return;
        foreach (long childId in children)
        {
            Visit(childId, depth + 1, reply, false);
            if (reply.Nodes.Count >= 256) { reply.Truncated = true; break; }
        }
    }
}
