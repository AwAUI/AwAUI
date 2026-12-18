using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.AgentDebug;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Transport;

namespace AwAUI.UI;

/// <summary>Read-only, per-window diagnostics. Never expose a debug listener on the network.</summary>
internal sealed partial class AgentSession : IDisposable
{
    readonly UIHost _host;
    readonly AgentCaptures _captures;
    readonly AgentWindow _window;
    WebSocketServerTransport? _devTools;
    readonly CancellationTokenSource _stop = new();
    readonly InspectableTree _tree;
    int _revision;
    bool _invalidated;
    long _presented;

    internal static AgentSession? TryAttach(UIHost host)
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ||
            OperatingSystem.IsTvOS() || OperatingSystem.IsMacCatalyst()) return null;
        if (Environment.GetEnvironmentVariable("AWAUI_AGENT") == "0") return null;
        string? run = Environment.GetEnvironmentVariable("AWAUI_AGENT_RUN");
        string? project = Environment.GetEnvironmentVariable("AWAUI_AGENT_PROJECT");
        if (run is null && IdeRun.TryGet(project) is { } ide) (run, project) = ide;
        if (!Guid.TryParseExact(run, "N", out _) || string.IsNullOrEmpty(project) ||
            !File.Exists(AgentWindow.LogPath(run))) return null;
        return new AgentSession(host, new AgentWindow(Guid.NewGuid().ToString("N"), run, Environment.ProcessId, project));
    }

    /// <summary>
    /// IDE 启动的调试会话（F5 热重载注入了 <c>AWAUI_HOTRELOAD_ENDPOINT</c>，但不经过 <c>awaui dev --agent</c>）：
    /// 进程自己登记一个运行（日志文件只写一行说明，控制台输出在 IDE 的调试控制台里），使 <c>awaui debug</c> 也能看到这些窗口。
    /// 项目路径取 <c>AWAUI_AGENT_PROJECT</c>，否则从输出目录向上查找与入口程序集同名的 .csproj。
    /// </summary>
    static class IdeRun
    {
        static readonly object s_gate = new();
        static (string Run, string Project)? s_run;
        static bool s_tried;

        internal static (string Run, string Project)? TryGet(string? project)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWAUI_HOTRELOAD_ENDPOINT"))) return null;
            lock (s_gate)
            {
                if (s_tried) return s_run;
                s_tried = true;
                project = !string.IsNullOrEmpty(project) && Path.IsPathFullyQualified(project) ? project : FindProject();
                if (project is null) return null;
                try
                {
                    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(AgentWindow.DirectoryPath);
                    else Directory.CreateDirectory(AgentWindow.DirectoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    SweepStaleLogs();
                    string run = Guid.NewGuid().ToString("N");
                    string log = AgentWindow.LogPath(run);
                    File.WriteAllText(log, Header + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + Environment.NewLine +
                        "[awaui] Launched from an IDE debug session; console output is in the IDE debug console." + Environment.NewLine);
                    AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                    {
                        try { File.Delete(log); }
                        catch (IOException) { }
                    };
                    s_run = (run, project);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return s_run;
            }
        }

        const string Header = "[awaui] ide-run pid=";

        /// <summary>删除进程已退出（被强制结束、没机会清理）的 IDE 运行日志。</summary>
        static void SweepStaleLogs()
        {
            foreach (string path in Directory.EnumerateFiles(AgentWindow.DirectoryPath, "*.log"))
            {
                try
                {
                    string? first;
                    using (var reader = new StreamReader(path)) first = reader.ReadLine();
                    if (first is null || !first.StartsWith(Header, StringComparison.Ordinal) ||
                        !int.TryParse(first.AsSpan(Header.Length), out int pid) || IsRunning(pid)) continue;
                    File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        static bool IsRunning(int pid)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        }

        static string? FindProject()
        {
            string? name = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
            if (string.IsNullOrEmpty(name)) return null;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, name + ".csproj");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }

    AgentSession(UIHost host, AgentWindow window)
    {
        _allowInput = Environment.GetEnvironmentVariable("AWAUI_AGENT_INPUT") == window.Run;
        _host = host;
        var tools = host.EnableDevTools();
        _tree = tools.Target.Tree!;
        _captures = new AgentCaptures(tools);
        _window = window with { DevTools = StartDevToolsEndpoint(tools) };
        host.Root.HotReloadApplied += Invalidate;
        host.FrameCompleted += Presented;
        // 进程被结束时宿主不一定有机会 Dispose：至少删掉标记，避免 awaui debug 看到失效窗口
        AppDomain.CurrentDomain.ProcessExit += DeleteMarker;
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
        _devTools?.Dispose();
        AppDomain.CurrentDomain.ProcessExit -= DeleteMarker;
    }

    void DeleteMarker(object? sender, EventArgs e)
    {
        try { File.Delete(_window.Marker); }
        catch (IOException) { }
    }

    /// <summary>
    /// 在回环地址上为本窗口开放完整的 DevTools 协议（与 DevTools 面板相同的 JSON-RPC 域），路径带每窗口随机密钥，
    /// 只写进用户私有目录中的标记文件（<c>awaui debug devtools</c> / <c>awaui debug call</c> 使用）。失败时返回 null，管道照常工作。
    /// </summary>
    string? StartDevToolsEndpoint(UIDevTools tools)
    {
        if (Environment.GetEnvironmentVariable("AWAUI_AGENT_DEVTOOLS") == "0") return null;
        try
        {
            string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var transport = new WebSocketServerTransport(new WebSocketServerOptions
            {
                Address = IPAddress.Loopback,
                Path = "/devtools/" + secret,
                // 只接受非浏览器客户端：网页即使猜到端口也不能连
                OriginValidator = origin => origin is null,
            });
            tools.Connect(transport);
            transport.Start();
            _devTools = transport;
            return transport.LocalEndPoint is { } ep
                ? "ws://127.0.0.1:" + ep.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/devtools/" + secret
                : null;
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            Console.Error.WriteLine("[awaui] DevTools endpoint unavailable: " + ex.Message);
            return null;
        }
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
                    if (request.Command is "trace.start" or "trace.stop" or "trace.show" or "memory.take" or "memory.list" or "memory.diff")
                    {
                        var capture = await _captures.QueryAsync(request, token).ConfigureAwait(false);
                        await JsonSerializer.SerializeAsync(pipe, capture, AgentJson.Default.AgentReply, token).ConfigureAwait(false);
                        await pipe.FlushAsync(token).ConfigureAwait(false);
                        continue;
                    }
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
            _captures.Dispose();
            try { File.Delete(_window.Marker); }
            catch (IOException) { }
        }
    }

    AgentReply Inspect(AgentRequest request)
    {
        if (_presented == 0 || _invalidated) _host.PresentDebugFrame();
        else if (request.Command == "status") AdvanceStalledInput();
        var reply = new AgentReply { Revision = _revision, Frame = _presented,
            Pending = _presented == 0 || _invalidated || request.Since >= _revision };
        reply.InputEnabled = _allowInput;
        reply.HostFrame = _host.LastFrame.Frame;
        if (reply.Pending || request.Command == "status") return reply;
        bool input = request.Command is "click" or "hover" or "scroll" or "type";
        if (input && (!_allowInput || string.IsNullOrWhiteSpace(request.Target)))
            return new() { ErrorCode = "input_disabled", Error = "Start a test project with dev --agent --allow-input and specify a target." };
        var target = _host.DevTools!.Target;
        if (request.Command == "metrics")
        {
            // Do not call CaptureFrame: that would inject an extra FPS sample and consume drop state.
            var frame = _host.LastFrame;
            var timings = frame.Pipeline;
            var memory = target.Resources?.GetMemory();
            reply.Metrics = new AgentMetrics(
                new AgentFrame(frame.Frame, frame.Rendered, frame.TotalMs, frame.BuildMs,
                    timings.StyleMs, timings.LayoutMs, timings.PaintMs, frame.RasterMs),
                _host.DroppedFrames,
                memory is null ? null : new AgentMemory(memory.ManagedBytes, memory.WorkingSetBytes,
                    memory.AllocatedBytes, memory.ElementCount, memory.ComponentCount,
                    memory.DisplayListBytes, memory.TextureBytes));
            return reply;
        }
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
        if (input) return ApplyInput(request, id, reply);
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
