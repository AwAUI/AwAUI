using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.HotReload.Agent;
using AwAUI.LanguageServer.HotReload;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using AwAUI.UI.HotReload;
using Microsoft.CodeAnalysis;
using Xunit;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("AwAUI.HotPatch")]

namespace AwAUI.LanguageServer.UnitTests;

internal sealed class FriendCounter : Component
{
    public enum Mode { Active }
    private int Count { get; set; } = 4;
    public int Value => Count;
    protected override Node Build() => new Div();
}

/// <summary>
/// Simulated component compiled with <c>EmitHotReloadHooks = true</c> (as generated in Debug builds).
/// </summary>
public sealed class HotReloadSampleCounter : Component
{
    private const string __StyleScope = "aw-orig1234";
    private const string SecretCodeBehindConst = "CB_CONST";
    private readonly State<int> _count = new(42);
    public string Title { get; set; } = "Original";
    protected override string? ScopedStyleSheet => ".orig { color: red; }";
    protected override string? GlobalStyleSheet => ".global-keep { display: flex; }";

    public int CurrentCount => _count.Value;

    protected override Node Build()
    {
        if (HotReloadFeature.IsEnabled && HotReloadRegistry.TryGetBuildOverride(this, out var patch))
            return patch!(this);

        return new Div
        {
            Children = new NodeList
            {
                new global::AwAUI.UI.Text { Content = $"{Title}: {_count.Value}" },
            },
        };
    }
}

/// <summary>
/// Pure C# code-first component (no <c>.awaui</c> markup and no generated <c>EmitHotReloadHooks</c> inside <c>Build()</c>).
/// Verifies issue #300: <see cref="Component.InvokeBuild"/> hooks all C# components transparently.
/// </summary>
public sealed class PureCSharpHotReloadCounter : Component
{
    private readonly State<int> _count = new(77);
    public string Label { get; set; } = "PureCS";
    public int CurrentCount => _count.Value;

    protected override void OnMount() => base.OnMount();

    protected override Node Build() => new Div
    {
        Children = new NodeList
        {
            new global::AwAUI.UI.Text { Content = $"{Label}: {_count.Value}" },
        },
    };
}

public class HotReloadEndToEndTests : IDisposable
{
    public HotReloadEndToEndTests()
    {
        AppContext.SetSwitch(HotReloadFeature.SwitchName, true);
        HotReloadRegistry.ClearOverrides();
    }

    public void Dispose()
    {
        HotReloadRegistry.ClearOverrides();
        AppContext.SetSwitch(HotReloadFeature.SwitchName, false);
    }

    [Fact]
    public async Task DebugHotReload_CompilesPatchWithUnsafeAccessorAndNewSlot_PreservesStateOverWebSocket()
    {
        // Run HeadlessPlatform on a dedicated UI thread (just like a real app's UI thread)
        var uiQueue = new System.Collections.Concurrent.BlockingCollection<Action>();
        var uiReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        HeadlessPlatform? platform = null;
        UIHost? host = null;
        HotReloadSampleCounter? counter = null;

        Task<T> OnUiThreadAsync<T>(Func<T> fn)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            uiQueue.Add(() =>
            {
                try { tcs.SetResult(fn()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        string? lastError = null;
        var uiThread = new System.Threading.Thread(() =>
        {
            platform = new HeadlessPlatform();
            using var window = platform.CreateWindow(new WindowOptions { Size = new Size(400, 200) });
            var renderer = new SoftwareRenderBackend();
            var textEngine = new TestTextEngine();
            using var h = new UIHost(window, renderer, textEngine, platform.Dispatcher);
            h.Root.UnhandledError += e => lastError = e.Exception.ToString();
            host = h;
            counter = new HotReloadSampleCounter { Title = "Live" };
            h.Mount(counter);
            window.Show();
            platform.RunFrame();
            uiReady.SetResult(true);

            foreach (Action work in uiQueue.GetConsumingEnumerable())
                work();
        }) { IsBackground = true };
        uiThread.Start();

        try
        {
            await uiReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            string? initialText = await OnUiThreadAsync(() => FindFirstTextContent(host!.Root.RootElement));
            Assert.Equal("Live: 42", initialText);

            // 2. Start LoopbackWebSocketHub + connect HotReloadAgentClient (exactly like F5 StartupHook)
            using var hub = new LoopbackWebSocketHub();
            hub.Start();
            var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ackTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            hub.ClientConnected += _ => connectedTcs.TrySetResult(true);
            hub.TextMessageReceived += (_, msg) =>
            {
                if (msg.Contains("\"patchAck\"", StringComparison.Ordinal))
                    ackTcs.TrySetResult(msg);
            };

            using var agent = new HotReloadAgentClient(new Uri(hub.EndpointUrl));
            agent.StartBackground();
            await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 3. Compile an edited .awaui version that:
            //    - Reads existing private field `_count` via [UnsafeAccessor]
            //    - Calls an edited @code helper method `FormatLabel()` AND typed event handler `OnTap(PointerEvent e)`
            //    - Adds a BRAND NEW `State<string> _badge` AND mutable value-type `int _bonus = 5` (via HotReloadBox<T>!)
            //    - Adds an edited computed property `Banner`
            //    - Adds a brand new `<style>` block!
            string editedAwaui = """
                @code {
                    private readonly State<int> _count = new(0);
                    private readonly State<string> _badge = new("HOT!");
                    private int _bonus = 5;
                    public string Title { get; set; } = "Original";

                    private string Banner => $"{Title} [{_badge.Value}] = {_count.Value + _bonus}";
                    private void OnTap(PointerEvent e) { _bonus += 1; _count.Value += 1; }
                    private string FormatLabel() => Banner;
                }

                <div class="hot-box" @onclick="OnTap">
                    <text>@FormatLabel()</text>
                </div>

                <style>
                    .hot-box { padding: 12px; }
                </style>
                """;

            var extraRefs = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location) && File.Exists(a.Location))
                .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
                .ToList();

            HotPatchCompileResult compiled = HotPatchCompiler.CompileAwauiPatch(
                editedAwaui,
                Path.Combine(Path.GetTempPath(), "HotReloadSampleCounter.awaui"),
                project: null,
                extraReferences: extraRefs,
                explicitNamespace: typeof(HotReloadSampleCounter).Namespace,
                explicitClassName: nameof(HotReloadSampleCounter));

            Assert.True(compiled.Ok, $"Patch compile failed: {compiled.Error}\nSource:\n{compiled.GeneratedPatchSource}");
            Assert.NotNull(compiled.DllBytes);
            Assert.NotNull(compiled.PdbBytes);
            Assert.True(compiled.PdbBytes!.Length > 0); // Portable PDB emitted for F5 breakpoints!

            // 4. Push patch over WebSocket to connected agent
            string payload = JsonSerializer.Serialize(new
            {
                type = "componentPatch",
                patchId = compiled.PatchId,
                targetTypeName = compiled.TargetTypeName,
                dllBase64 = Convert.ToBase64String(compiled.DllBytes!),
                pdbBase64 = Convert.ToBase64String(compiled.PdbBytes!),
                scopedCss = compiled.ScopedCss,
                globalCss = compiled.GlobalCss,
                overrideStyles = compiled.OverrideStyles,
            });

            int sent = await hub.BroadcastTextAsync(payload);
            Assert.Equal(1, sent);

            string ackJson = await ackTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using JsonDocument ackDoc = JsonDocument.Parse(ackJson);
            Assert.True(ackDoc.RootElement.GetProperty("ok").GetBoolean(), ackJson);

            // 5. Pump one headless frame on the UI thread and assert:
            //    - New markup rendered
            //    - Existing private State<int> `_count` is STILL 42 (not reset to 0!)
            //    - New State<string> `_badge` slot initialized to "HOT!"
            //    - Component scoped stylesheet applied!
            var (afterText, countVal, hasHotBoxStyle) = await OnUiThreadAsync(() =>
            {
                platform!.RunFrame();
                return (
                    FindFirstTextContent(host!.Root.RootElement),
                    counter!.CurrentCount,
                    host.Root.ComponentStyleSheets.Any(s => s.Text.Contains(".hot-box", StringComparison.Ordinal)));
            });

            Assert.True(lastError is null, $"UnhandledError: {lastError}\nPatch:\n{compiled.GeneratedPatchSource}");
            Assert.Equal("Live [HOT!] = 47", afterText);
            Assert.Equal(42, countVal);
            Assert.True(hasHotBoxStyle);
        }
        finally
        {
            uiQueue.CompleteAdding();
            uiThread.Join(TimeSpan.FromSeconds(2));
        }
    }

    static string? FindFirstTextContent(Element el)
    {
        if (el is TextElement te && !string.IsNullOrEmpty(te.Content)) return te.Content;
        if (el is TextNodeElement tne && !string.IsNullOrEmpty(tne.Text)) return tne.Text;
        foreach (Element child in el.Children)
        {
            string? found = FindFirstTextContent(child);
            if (found is not null) return found;
        }
        return null;
    }

    [Fact]
    public async Task JsonRpcTransport_ReadMessageAsync_SurvivesAggressiveArrayPoolReuse()
    {
        const string body = "{\"jsonrpc\":\"2.0\",\"id\":12345,\"method\":\"awaui/preview/command\",\"params\":{\"cmd\":\"inspect\",\"x\":80,\"y\":40}}";
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        byte[] frame = Encoding.ASCII.GetBytes($"Content-Length: {bodyBytes.Length}\r\n\r\n").Concat(bodyBytes).ToArray();

        using var input = new MemoryStream(frame);
        using var output = new MemoryStream();
        using var transport = new JsonRpcTransport(input, output);

        using JsonDocument? doc = await transport.ReadMessageAsync();
        Assert.NotNull(doc);

        // Aggressively rent & zero ArrayPool buffers of matching sizes (would corrupt doc if transport pooled the backing buffer!)
        var rented = new List<byte[]>();
        for (int i = 0; i < 32; i++)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(bodyBytes.Length);
            Array.Clear(buf, 0, buf.Length);
            rented.Add(buf);
        }
        foreach (byte[] buf in rented) ArrayPool<byte>.Shared.Return(buf);

        Assert.Equal(12345, doc!.RootElement.GetProperty("id").GetInt64());
        Assert.Equal("inspect", doc.RootElement.GetProperty("params").GetProperty("cmd").GetString());
    }

    [Fact]
    public void LoopbackWebSocketHub_CanStopAndRestartCleanly()
    {
        using var hub = new LoopbackWebSocketHub();
        hub.Start();
        int port1 = hub.Port;
        Assert.True(hub.IsRunning && port1 > 0);

        hub.Stop();
        Assert.False(hub.IsRunning);

        hub.Start();
        Assert.True(hub.IsRunning && hub.Port > 0);
    }

    [Fact]
    public void Friend_patches_resolve_nested_enums_and_preserve_private_property_update_values()
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && File.Exists(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location)).ToList();
        var patch = HotPatchCompiler.CompileCSharpPatch("""
            using AwAUI.UI;
            namespace AwAUI.LanguageServer.UnitTests;
            internal sealed class FriendCounter : Component
            {
                protected override Node Build() => new Div { Class = $"{Mode.Active}:{Count++}:{++this.Count}" };
            }
            """, "FriendCounter.cs", project: null, extraReferences: refs);
        Assert.True(patch.Ok, patch.Error + patch.GeneratedPatchSource);
        var markup = HotPatchCompiler.CompileAwauiPatch("<div><text>@(Mode.Active)</text></div>",
            "FriendCounter.awaui", project: null, extraReferences: refs,
            explicitNamespace: typeof(FriendCounter).Namespace, explicitClassName: nameof(FriendCounter));
        Assert.True(markup.Ok, markup.Error + markup.GeneratedPatchSource);
        var context = new System.Runtime.Loader.AssemblyLoadContext(null, isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(patch.DllBytes!));
            var build = assembly.GetType("AwAuiHotPatch_" + patch.PatchId)!.GetMethod("Build")!;
            var counter = new FriendCounter();
            var div = Assert.IsType<Div>(build.Invoke(null, [counter]));
            Assert.Equal("Active:4:6", div.Class);
            Assert.Equal(6, counter.Value);
        }
        finally { context.Unload(); }
    }

    [Fact]
    public void HotPatchCompiler_SkipsConstStyleScopeAndInlinesCodeBehindConst()
    {
        string editedAwaui = """
            <div class="styled">
                <text>@SecretCodeBehindConst</text>
            </div>
            <style>
                .styled { padding: 8px; }
            </style>
            """;

        var extraRefs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location) && File.Exists(a.Location))
            .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
            .ToList();

        HotPatchCompileResult compiled = HotPatchCompiler.CompileAwauiPatch(
            editedAwaui,
            Path.Combine(Path.GetTempPath(), "HotReloadSampleCounter.awaui"),
            project: null,
            extraReferences: extraRefs,
            explicitNamespace: typeof(HotReloadSampleCounter).Namespace,
            explicitClassName: nameof(HotReloadSampleCounter));

        Assert.True(compiled.Ok, $"Compile failed: {compiled.Error}\n{compiled.GeneratedPatchSource}");
        Assert.DoesNotContain("Name = \"__StyleScope\"", compiled.GeneratedPatchSource);
        Assert.DoesNotContain("Name = \"SecretCodeBehindConst\"", compiled.GeneratedPatchSource);
        Assert.Contains("\"CB_CONST\"", compiled.GeneratedPatchSource);
    }

    [Fact]
    public void HotReloadRegistry_PartialStyleOverride_PreservesOppositeStyleChannel()
    {
        var comp = new HotReloadSampleCounter();
        HotReloadRegistry.RegisterStyleOverride(typeof(HotReloadSampleCounter), scopedCss: ".patched-scoped { color: blue; }", globalCss: null);

        Assert.True(HotReloadRegistry.TryGetStyleOverride(typeof(HotReloadSampleCounter), out string? hrScoped, out _));
        Assert.Equal(".patched-scoped { color: blue; }", hrScoped);

        // Mount into UIHost to verify GlobalStyleSheet (.global-keep) is preserved when only scoped sidecar is patched!
        var platform = new HeadlessPlatform();
        using var window = platform.CreateWindow(new WindowOptions { Size = new Size(300, 150) });
        using var renderer = new SoftwareRenderBackend();
        using var host = new UIHost(window, renderer, new TestTextEngine(), platform.Dispatcher);
        host.Mount(comp);
        platform.RunFrame();

        Assert.Contains(host.Root.ComponentStyleSheets, s => s.Text.Contains(".patched-scoped"));
        Assert.Contains(host.Root.ComponentStyleSheets, s => s.Text.Contains(".global-keep"));
    }

    [Fact]
    public async Task PureCSharpComponent_HotReload_PreservesStateAndAppliesPatchOverWebSocket()
    {
        var uiQueue = new System.Collections.Concurrent.BlockingCollection<Action>();
        var uiReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        HeadlessPlatform? platform = null;
        UIHost? host = null;
        PureCSharpHotReloadCounter? counter = null;

        Task<T> OnUiThreadAsync<T>(Func<T> fn)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            uiQueue.Add(() =>
            {
                try { tcs.SetResult(fn()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        string? lastError = null;
        var uiThread = new System.Threading.Thread(() =>
        {
            platform = new HeadlessPlatform();
            using var window = platform.CreateWindow(new WindowOptions { Size = new Size(400, 200) });
            var renderer = new SoftwareRenderBackend();
            var textEngine = new TestTextEngine();
            using var h = new UIHost(window, renderer, textEngine, platform.Dispatcher);
            h.Root.UnhandledError += e => lastError = e.Exception.ToString();
            host = h;
            counter = new PureCSharpHotReloadCounter { Label = "PureCS" };
            h.Mount(counter);
            window.Show();
            platform.RunFrame();
            uiReady.SetResult(true);

            foreach (Action work in uiQueue.GetConsumingEnumerable())
                work();
        }) { IsBackground = true };
        uiThread.Start();

        try
        {
            await uiReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            string? initialText = await OnUiThreadAsync(() => FindFirstTextContent(host!.Root.RootElement));
            Assert.Equal("PureCS: 77", initialText);

            using var hub = new LoopbackWebSocketHub();
            hub.Start();
            var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ackTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            hub.ClientConnected += _ => connectedTcs.TrySetResult(true);
            hub.TextMessageReceived += (_, msg) =>
            {
                if (msg.Contains("\"patchAck\"", StringComparison.Ordinal))
                    ackTcs.TrySetResult(msg);
            };

            using var agent = new HotReloadAgentClient(new Uri(hub.EndpointUrl));
            agent.StartBackground();
            await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            string editedCs = """
                using AwAUI.UI;

                namespace AwAUI.LanguageServer.UnitTests;

                public sealed class PureCSharpHotReloadCounter : Component
                {
                    private readonly State<int> _count = new(0);
                    private readonly State<string> _tag = new("NEW");
                    private int _bonus = 3;
                    public string Label { get; set; } = "PureCS";
                    protected override string? ScopedStyleSheet => ".pure-cs-hot { padding: 6px; }";

                    protected override void OnMount() => base.OnMount();

                    private string Format() => $"{Label} [{_tag.Value}] = {this._count.Value + _bonus}";

                    protected override Node Build() => new Div
                    {
                        Class = "pure-cs-hot",
                        Children = new NodeList
                        {
                            new global::AwAUI.UI.Text { Content = Format() },
                        },
                    };
                }
                """;

            var extraRefs = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location) && File.Exists(a.Location))
                .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
                .ToList();

            Assert.True(HotPatchCompiler.HasComponentBuildMethod(editedCs));

            HotPatchCompileResult compiled = HotPatchCompiler.CompileCSharpPatch(
                editedCs,
                Path.Combine(Path.GetTempPath(), "PureCSharpHotReloadCounter.cs"),
                project: null,
                extraReferences: extraRefs);

            Assert.True(compiled.Ok, $"Pure C# patch compile failed: {compiled.Error}\nSource:\n{compiled.GeneratedPatchSource}");
            Assert.NotNull(compiled.DllBytes);
            Assert.NotNull(compiled.PdbBytes);
            Assert.True(compiled.PdbBytes!.Length > 0);
            Assert.Contains("#line ", compiled.GeneratedPatchSource);

            string payload = JsonSerializer.Serialize(new
            {
                type = "componentPatch",
                patchId = compiled.PatchId,
                targetTypeName = compiled.TargetTypeName,
                dllBase64 = Convert.ToBase64String(compiled.DllBytes!),
                pdbBase64 = Convert.ToBase64String(compiled.PdbBytes!),
                scopedCss = compiled.ScopedCss,
                globalCss = compiled.GlobalCss,
                overrideStyles = compiled.OverrideStyles,
            });

            int sent = await hub.BroadcastTextAsync(payload);
            Assert.Equal(1, sent);

            string ackJson = await ackTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using JsonDocument ackDoc = JsonDocument.Parse(ackJson);
            Assert.True(ackDoc.RootElement.GetProperty("ok").GetBoolean(), ackJson);

            var (afterText, countVal, hasStyle) = await OnUiThreadAsync(() =>
            {
                platform!.RunFrame();
                return (
                    FindFirstTextContent(host!.Root.RootElement),
                    counter!.CurrentCount,
                    host.Root.ComponentStyleSheets.Any(s => s.Text.Contains(".pure-cs-hot", StringComparison.Ordinal)));
            });

            Assert.True(lastError is null, $"UnhandledError: {lastError}\nPatch:\n{compiled.GeneratedPatchSource}");
            Assert.Equal("PureCS [NEW] = 80", afterText);
            Assert.Equal(77, countVal);
            Assert.True(hasStyle);
        }
        finally
        {
            uiQueue.CompleteAdding();
            uiThread.Join(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public void CompileCSharpPatch_NonComponentClassWithBuildMethod_ReturnsIsNotComponent()
    {
        const string nonComponentCs = """
            namespace Demo;
            public sealed class QueryBuilder
            {
                public string Build() => "SELECT 1";
            }
            """;

        Assert.True(HotPatchCompiler.HasComponentBuildMethod(nonComponentCs));
        HotPatchCompileResult result = HotPatchCompiler.CompileCSharpPatch(
            nonComponentCs,
            Path.Combine(Path.GetTempPath(), "QueryBuilder.cs"),
            project: null);

        Assert.False(result.Ok);
        Assert.True(result.IsNotComponent);
    }

    [Fact]
    public async Task RemoteDevToolsHotReload_ConnectsOverWebSocket_AppliesStyleAndComponentPatchesAndPreservesState()
    {
        // Simulate an Android CoreCLR Debug process where DOTNET_MODIFIABLE_ASSEMBLIES / DOTNET_STARTUP_HOOKS
        // are NOT set: EnableDevTools(EnableHotReload = true) activates HotReloadFeature automatically.
        AppContext.SetSwitch(HotReloadFeature.SwitchName, false);

        var uiQueue = new System.Collections.Concurrent.BlockingCollection<Action>();
        var uiReady = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        HeadlessPlatform? platform = null;
        UIHost? host = null;
        UIDevTools? devTools = null;
        PureCSharpHotReloadCounter? counter = null;
        string? lastError = null;

        Task<T> OnUiThreadAsync<T>(Func<T> fn)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            uiQueue.Add(() =>
            {
                try { tcs.SetResult(fn()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        var uiThread = new System.Threading.Thread(() =>
        {
            platform = new HeadlessPlatform();
            using var window = platform.CreateWindow(new WindowOptions { Size = new Size(400, 200) });
            var renderer = new SoftwareRenderBackend();
            var textEngine = new TestTextEngine();
            using var h = new UIHost(window, renderer, textEngine, platform.Dispatcher);
            h.Root.UnhandledError += e => lastError = e.Exception.ToString();
            host = h;
            counter = new PureCSharpHotReloadCounter { Label = "Android" };
            h.Mount(counter);
            devTools = h.EnableDevTools(new UIDevToolsOptions
            {
                ListenWebSocket = true,
                Port = 0,
                EnableHotReload = true,
                PairingToken = "android-token",
                AppName = "AndroidDemo",
            });
            window.Show();
            platform.RunFrame();
            uiReady.SetResult(devTools.WebSocketEndpoint!);

            // Pump platform.RunFrame() continuously (just like a real app / Android Looper) so
            // DevTools requests dispatched onto platform.Dispatcher execute promptly.
            while (!uiQueue.IsCompleted)
            {
                if (uiQueue.TryTake(out Action? work, millisecondsTimeout: 10))
                    work();
                platform.RunFrame();
            }

            devTools.Dispose();
        }) { IsBackground = true };
        uiThread.Start();

        try
        {
            Uri endpoint = await uiReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            string? initialText = await OnUiThreadAsync(() => FindFirstTextContent(host!.Root.RootElement));
            Assert.Equal("Android: 77", initialText);

            var service = new AwAuiLanguageService();
            using var coordinator = new HotReloadCoordinator(service);

            // Wrong pairing token must fail cleanly.
            RemoteHotReloadStatus badAuth = await coordinator.ConnectRemoteAsync(endpoint.AbsoluteUri, "wrong-token");
            Assert.False(badAuth.Connected);
            Assert.NotNull(badAuth.Error);

            // Correct pairing token connects and reports HotReload capability.
            RemoteHotReloadStatus connected = await coordinator.ConnectRemoteAsync(endpoint.AbsoluteUri, "android-token");
            Assert.True(connected.Connected, connected.Error);
            Assert.True(connected.Enabled);
            Assert.True(connected.DynamicCodeSupported);
            Assert.Equal("AndroidDemo", connected.AppName);
            Assert.True(connected.ActiveRoots >= 1);
            Assert.Equal(1, coordinator.RemoteClientCount);
            Assert.Equal(1, coordinator.TotalConnectedClients);

            // 1. Style patch through HotReloadCoordinator -> remote DevTools WebSocket.
            string tempCss = Path.Combine(Path.GetTempPath(), $"remote_hr_{Guid.NewGuid():N}.css");
            try
            {
                string cssContent = ".remote-mobile-style { color: #22c55e; }";
                File.WriteAllText(tempCss, cssContent);
                var cssDispatch = await coordinator.ApplyFileAsync(new Uri(tempCss).AbsoluteUri, cssContent);
                Assert.True(cssDispatch.Ok, cssDispatch.Error);
                Assert.Equal("style-patch", cssDispatch.Channel);
                Assert.Equal(1, cssDispatch.ClientsNotified);
            }
            finally
            {
                if (File.Exists(tempCss)) File.Delete(tempCss);
            }

            // 2. Component IL patch over RemoteDevToolsHotReloadClient directly (same RPC as Coordinator).
            string editedCs = """
                using AwAUI.UI;

                namespace AwAUI.LanguageServer.UnitTests;

                public sealed class PureCSharpHotReloadCounter : Component
                {
                    private readonly State<int> _count = new(0);
                    private readonly State<string> _tag = new("REMOTE");
                    public string Label { get; set; } = "PureCS";
                    protected override string? ScopedStyleSheet => ".remote-cs-hot { padding: 8px; }";

                    protected override Node Build() => new Div
                    {
                        Children = new NodeList
                        {
                            new global::AwAUI.UI.Text { Content = $"{Label} [{_tag.Value}] = {_count.Value + 10}" },
                        },
                    };
                }
                """;

            var extraRefs = new List<MetadataReference>
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.UnsafeAccessorAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Component).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(PureCSharpHotReloadCounter).Assembly.Location),
            };
            string? runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
            if (!string.IsNullOrEmpty(runtimeDir))
            {
                foreach (string name in new[] { "System.Runtime.dll", "System.Collections.dll", "netstandard.dll" })
                {
                    string p = Path.Combine(runtimeDir, name);
                    if (File.Exists(p)) extraRefs.Add(MetadataReference.CreateFromFile(p));
                }
            }

            HotPatchCompileResult compiled = HotPatchCompiler.CompileCSharpPatch(
                editedCs,
                Path.Combine(Path.GetTempPath(), "PureCSharpHotReloadCounter.cs"),
                project: null,
                extraReferences: extraRefs);
            Assert.True(compiled.Ok, compiled.Error);

            // Disconnect coordinator first since WebSocketServerTransport hosts one active peer at a time.
            Assert.Equal(1, coordinator.DisconnectRemote(endpoint.AbsoluteUri));
            Assert.Equal(0, coordinator.RemoteClientCount);

            using var remoteClient = new RemoteDevToolsHotReloadClient(endpoint, "android-token");
            RemoteHotReloadStatus clientStatus = await remoteClient.ConnectAsync();
            Assert.True(clientStatus.Connected, clientStatus.Error);

            RemoteHotReloadPatchReply patchReply = await remoteClient.ApplyComponentPatchAsync(
                compiled.TargetTypeName!,
                compiled.PatchId,
                Convert.ToBase64String(compiled.DllBytes!),
                compiled.PdbBytes is { Length: > 0 } ? Convert.ToBase64String(compiled.PdbBytes) : null,
                compiled.ScopedCss,
                compiled.GlobalCss,
                compiled.OverrideStyles);
            Assert.True(patchReply.Ok, patchReply.Error);

            var (afterText, countVal, hasScopedStyle) = await OnUiThreadAsync(() =>
            {
                platform!.RunFrame();
                return (
                    FindFirstTextContent(host!.Root.RootElement),
                    counter!.CurrentCount,
                    host.Root.ComponentStyleSheets.Any(s => s.Text.Contains(".remote-cs-hot", StringComparison.Ordinal)));
            });

            Assert.True(lastError is null, $"UnhandledError: {lastError}");
            Assert.Equal("Android [REMOTE] = 87", afterText);
            Assert.Equal(77, countVal);
            Assert.True(hasScopedStyle);
        }
        finally
        {
            uiQueue.CompleteAdding();
            uiThread.Join(TimeSpan.FromSeconds(2));
        }
    }
}
