using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.HotReload.Agent;

/// <summary>
/// Result of applying a single Hot Reload patch inside the running application process.
/// </summary>
public sealed record PatchApplyResult(bool Ok, long ElapsedMs, string? Error = null);

/// <summary>
/// In-process Debug Hot Reload agent (Phase 2).
/// Zero direct reference to <c>AwAUI.UI</c>: resolves the user app's own loaded <c>AwAUI.UI</c>
/// assembly via <see cref="AppDomain.CurrentDomain"/> so a single bundled agent DLL works across
/// all AwAUI versions and target frameworks (<c>net10.0</c> / <c>net11.0</c>).
/// </summary>
public sealed class HotReloadAgentClient : IDisposable
{
    public const string EndpointEnvVar = "AWAUI_HOTRELOAD_ENDPOINT";

    static readonly ConcurrentDictionary<Type, CollectiblePatchContext> s_activePatches = new();
    static HotReloadAgentClient? s_defaultInstance;

    readonly Uri _endpoint;
    readonly CancellationTokenSource _cts = new();
    Task? _loopTask;

    public HotReloadAgentClient(Uri endpoint)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
    }

    public static void StartFromEnvironment()
    {
        string? raw = Environment.GetEnvironmentVariable(EndpointEnvVar);
        if (string.IsNullOrWhiteSpace(raw)) return;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out Uri? uri)) return;
        if (uri.Scheme is not ("ws" or "wss")) return;

        // Ensure HotReloadFeature is enabled in this debug session
        AppContext.SetSwitch("AwAUI.UI.HotReload.Enabled", true);

        var client = new HotReloadAgentClient(uri);
        if (Interlocked.CompareExchange(ref s_defaultInstance, client, null) is null)
        {
            client.StartBackground();
        }
    }

    public void StartBackground()
    {
        _loopTask = Task.Factory.StartNew(
            () => RunLoopAsync(_cts.Token),
            _cts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        _loopTask = Task.Run(async () =>
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, cancellationToken);
            await RunLoopAsync(linkedCts.Token).ConfigureAwait(false);
        }, cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Unloads and removes any collectible patch ALCs targeting types from <paramref name="assembly"/>,
    /// allowing collectible user assemblies (e.g. in PreviewWorker) to unload cleanly without leaks.
    /// </summary>
    public static void UnloadPatchesForAssembly(Assembly? assembly)
    {
        if (assembly is null) return;
        foreach (var kv in s_activePatches.ToArray())
        {
            if (kv.Key.Assembly == assembly && s_activePatches.TryRemove(kv.Key, out CollectiblePatchContext? ctx))
            {
                try { ctx.Unload(); } catch { }
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    async Task RunLoopAsync(CancellationToken ct)
    {
        int backoffMs = 200;
        while (!ct.IsCancellationRequested)
        {
            using var ws = new ClientWebSocket();
            try
            {
                await ws.ConnectAsync(_endpoint, ct).ConfigureAwait(false);
                backoffMs = 200;

                await SendHelloAsync(ws, ct).ConfigureAwait(false);
                await ReceiveLoopAsync(ws, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(backoffMs, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                backoffMs = Math.Min(backoffMs * 2, 3000);
            }
        }
    }

    static async Task SendHelloAsync(ClientWebSocket ws, CancellationToken ct)
    {
        string entryAsm = Assembly.GetEntryAssembly()?.GetName().Name ?? "AwAUI.App";
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "hello");
            w.WriteNumber("pid", Environment.ProcessId);
            w.WriteString("assembly", entryAsm);
            w.WriteString("framework", Environment.Version.ToString());
            w.WriteEndObject();
        }
        await ws.SendAsync(ms.ToArray(), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
    }

    static async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0)
                continue;

            ms.Position = 0;
            string patchId = string.Empty;
            PatchApplyResult applyResult;
            try
            {
                using JsonDocument doc = await JsonDocument.ParseAsync(ms, cancellationToken: ct).ConfigureAwait(false);
                JsonElement root = doc.RootElement;
                string type = root.TryGetProperty("type", out var tp) ? (tp.GetString() ?? string.Empty) : string.Empty;
                patchId = root.TryGetProperty("patchId", out var pid) ? (pid.GetString() ?? string.Empty) : string.Empty;

                applyResult = type switch
                {
                    "stylePatch" => ApplyStylePatchMessage(root),
                    "componentPatch" => ApplyComponentPatchMessage(root),
                    "metadataUpdate" => ApplyMetadataUpdateMessage(root),
                    _ => new PatchApplyResult(false, 0, $"Unknown message type '{type}'."),
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                applyResult = new PatchApplyResult(false, 0, ex.InnerException?.Message ?? ex.Message);
            }

            await SendAckAsync(ws, patchId, applyResult, ct).ConfigureAwait(false);
        }
    }

    static async Task SendAckAsync(ClientWebSocket ws, string patchId, PatchApplyResult result, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "patchAck");
            w.WriteString("patchId", patchId);
            w.WriteBoolean("ok", result.Ok);
            w.WriteNumber("elapsedMs", result.ElapsedMs);
            if (!string.IsNullOrEmpty(result.Error)) w.WriteString("error", result.Error);
            w.WriteEndObject();
        }
        await ws.SendAsync(ms.ToArray(), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // Public Patch Appliers (also directly testable without WebSockets)
    // ------------------------------------------------------------------

    public static PatchApplyResult ApplyStylePatch(
        string key,
        string css,
        bool isAppStyleSheet = false,
        string? componentTypeName = null,
        bool isGlobalComponentStyle = false)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            Assembly? uiAsm = FindAwAuiUiAssembly();
            if (uiAsm is null)
                return new PatchApplyResult(false, sw.ElapsedMilliseconds, "AwAUI.UI assembly is not loaded yet.");

            if (!string.IsNullOrWhiteSpace(componentTypeName))
            {
                Type? compType = ResolveLoadedType(componentTypeName!);
                if (compType is null)
                    return new PatchApplyResult(false, sw.ElapsedMilliseconds, $"Component type '{componentTypeName}' not found.");

                Type? registry = uiAsm.GetType("AwAUI.UI.HotReload.HotReloadRegistry");
                MethodInfo? regStyle = registry?.GetMethod("RegisterStyleOverride", BindingFlags.Public | BindingFlags.Static);
                if (regStyle is null)
                    return new PatchApplyResult(false, sw.ElapsedMilliseconds, "HotReloadRegistry.RegisterStyleOverride not found.");
                regStyle.Invoke(null, new object?[]
                {
                    compType,
                    isGlobalComponentStyle ? null : css,
                    isGlobalComponentStyle ? css : null,
                });
                NotifyMetadataUpdated(uiAsm, new[] { compType });
                return new PatchApplyResult(true, sw.ElapsedMilliseconds);
            }

            if (isAppStyleSheet)
            {
                Type? appSheets = uiAsm.GetType("AwAUI.UI.AppStyleSheets");
                MethodInfo? regOrUpdate = appSheets?.GetMethod("RegisterOrUpdate", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string), typeof(string) });
                if (regOrUpdate is null)
                    return new PatchApplyResult(false, sw.ElapsedMilliseconds, "AppStyleSheets.RegisterOrUpdate not found.");
                regOrUpdate.Invoke(null, new object[] { css, key });
                NotifyMetadataUpdated(uiAsm, null);
                return new PatchApplyResult(true, sw.ElapsedMilliseconds);
            }
            else
            {
                Type? manager = uiAsm.GetType("AwAUI.UI.HotReload.HotReloadManager");
                MethodInfo? applyStyle = manager?.GetMethod("ApplyStyleUpdate", BindingFlags.Public | BindingFlags.Static);
                if (applyStyle is null)
                    return new PatchApplyResult(false, sw.ElapsedMilliseconds, "HotReloadManager.ApplyStyleUpdate not found.");
                applyStyle.Invoke(null, new object[] { key, css });
                return new PatchApplyResult(true, sw.ElapsedMilliseconds);
            }
        }
        catch (Exception ex)
        {
            return new PatchApplyResult(false, sw.ElapsedMilliseconds, ex.InnerException?.Message ?? ex.Message);
        }
    }

    public static PatchApplyResult ApplyComponentPatch(
        string targetTypeName,
        string patchId,
        byte[] dllBytes,
        byte[]? pdbBytes,
        string? scopedCss,
        string? globalCss,
        bool overrideStyles,
        Type? explicitTargetType = null)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            Assembly? uiAsm = FindAwAuiUiAssembly();
            if (uiAsm is null)
                return new PatchApplyResult(false, sw.ElapsedMilliseconds, "AwAUI.UI assembly is not loaded yet.");

            Type? targetType = explicitTargetType ?? ResolveLoadedType(targetTypeName);
            if (targetType is null)
                return new PatchApplyResult(false, sw.ElapsedMilliseconds, $"Component type '{targetTypeName}' not found in loaded assemblies.");

            Type? componentType = uiAsm.GetType("AwAUI.UI.Component");
            Type? nodeType = uiAsm.GetType("AwAUI.UI.Node");
            Type? registryType = uiAsm.GetType("AwAUI.UI.HotReload.HotReloadRegistry");
            if (componentType is null || nodeType is null || registryType is null)
                return new PatchApplyResult(false, sw.ElapsedMilliseconds, "AwAUI.UI.HotReload.HotReloadRegistry not available.");

            AssemblyLoadContext? targetAlc = AssemblyLoadContext.GetLoadContext(targetType.Assembly);
            var alc = new CollectiblePatchContext($"AwAUI.HotPatch.{patchId}", targetAlc, targetType.Assembly);
            bool registered = false;
            try
            {
                using var dllStream = new MemoryStream(dllBytes, writable: false);
                using var pdbStream = pdbBytes is { Length: > 0 } ? new MemoryStream(pdbBytes, writable: false) : null;
                Assembly patchAsm = pdbStream is not null
                    ? alc.LoadFromStream(dllStream, pdbStream)
                    : alc.LoadFromStream(dllStream);

                // Locate the generated patch entry method: `public static Node Build(Component __self)`
                MethodInfo? buildMethod = null;
                foreach (Type t in patchAsm.GetTypes())
                {
                    MethodInfo? m = t.GetMethod("Build", BindingFlags.Public | BindingFlags.Static, new[] { componentType });
                    if (m is not null && nodeType.IsAssignableFrom(m.ReturnType))
                    {
                        buildMethod = m;
                        break;
                    }
                }

                if (buildMethod is null)
                {
                    return new PatchApplyResult(false, sw.ElapsedMilliseconds, "Patch assembly does not contain static Build(Component) entry point.");
                }

                Type funcType = typeof(Func<,>).MakeGenericType(componentType, nodeType);
                Delegate buildDelegate = buildMethod.CreateDelegate(funcType);

                MethodInfo? registerMethod = registryType.GetMethod("RegisterBuildOverride", BindingFlags.Public | BindingFlags.Static);
                if (registerMethod is null)
                {
                    return new PatchApplyResult(false, sw.ElapsedMilliseconds, "HotReloadRegistry.RegisterBuildOverride not found.");
                }

                registerMethod.Invoke(null, new object?[] { targetType, buildDelegate, scopedCss, globalCss, overrideStyles });

                // Atomically swap out & unload previous collectible ALC for this exact Type (safe across multi-tab ALCs)
                CollectiblePatchContext? previous = null;
                s_activePatches.AddOrUpdate(
                    targetType,
                    alc,
                    (_, old) => { previous = old; return alc; });
                registered = true;
                if (previous is not null && !ReferenceEquals(previous, alc))
                {
                    try { previous.Unload(); } catch { }
                }

                // Clear cached SVG documents and trigger UI rebuild on all live roots
                Type? svgCache = uiAsm.GetType("AwAUI.UI.HotReload.SvgDocumentCache");
                svgCache?.GetMethod("Clear", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);

                NotifyMetadataUpdated(uiAsm, new[] { targetType });
                return new PatchApplyResult(true, sw.ElapsedMilliseconds);
            }
            finally
            {
                if (!registered)
                {
                    try { alc.Unload(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            return new PatchApplyResult(false, sw.ElapsedMilliseconds, ex.InnerException?.Message ?? ex.Message);
        }
    }

    static PatchApplyResult ApplyStylePatchMessage(JsonElement root)
    {
        string key = root.TryGetProperty("key", out var k) ? (k.GetString() ?? "hotreload") : "hotreload";
        string css = root.TryGetProperty("css", out var c) ? (c.GetString() ?? string.Empty) : string.Empty;
        bool isApp = root.TryGetProperty("isAppStyleSheet", out var a) && a.ValueKind == JsonValueKind.True;
        string? compType = root.TryGetProperty("componentTypeName", out var ct) && ct.ValueKind == JsonValueKind.String ? ct.GetString() : null;
        bool isGlobal = root.TryGetProperty("isGlobalComponentStyle", out var g) && g.ValueKind == JsonValueKind.True;
        return ApplyStylePatch(key, css, isApp, compType, isGlobal);
    }

    static PatchApplyResult ApplyComponentPatchMessage(JsonElement root)
    {
        string targetType = root.TryGetProperty("targetTypeName", out var tt) ? (tt.GetString() ?? string.Empty) : string.Empty;
        string patchId = root.TryGetProperty("patchId", out var pid) ? (pid.GetString() ?? Guid.NewGuid().ToString("N")) : Guid.NewGuid().ToString("N");
        string dllB64 = root.TryGetProperty("dllBase64", out var d) ? (d.GetString() ?? string.Empty) : string.Empty;
        string? pdbB64 = root.TryGetProperty("pdbBase64", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        string? scopedCss = root.TryGetProperty("scopedCss", out var sc) && sc.ValueKind == JsonValueKind.String ? sc.GetString() : null;
        string? globalCss = root.TryGetProperty("globalCss", out var gc) && gc.ValueKind == JsonValueKind.String ? gc.GetString() : null;
        bool overrideStyles = root.TryGetProperty("overrideStyles", out var os) && os.ValueKind == JsonValueKind.True;

        if (string.IsNullOrEmpty(targetType) || string.IsNullOrEmpty(dllB64))
            return new PatchApplyResult(false, 0, "Missing targetTypeName or dllBase64.");

        byte[] dll = Convert.FromBase64String(dllB64);
        byte[]? pdb = string.IsNullOrEmpty(pdbB64) ? null : Convert.FromBase64String(pdbB64);
        return ApplyComponentPatch(targetType, patchId, dll, pdb, scopedCss, globalCss, overrideStyles);
    }

    static PatchApplyResult ApplyMetadataUpdateMessage(JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        Assembly? uiAsm = FindAwAuiUiAssembly();
        if (uiAsm is null)
            return new PatchApplyResult(false, sw.ElapsedMilliseconds, "AwAUI.UI assembly not loaded.");

        string? typeName = root.TryGetProperty("targetTypeName", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : null;
        Type[]? types = null;
        if (!string.IsNullOrEmpty(typeName))
        {
            Type? resolved = ResolveLoadedType(typeName!);
            if (resolved is not null) types = new[] { resolved };
        }
        NotifyMetadataUpdated(uiAsm, types);
        return new PatchApplyResult(true, sw.ElapsedMilliseconds);
    }

    static void NotifyMetadataUpdated(Assembly uiAsm, Type[]? updatedTypes)
    {
        Type? manager = uiAsm.GetType("AwAUI.UI.HotReload.HotReloadManager");
        MethodInfo? notify = manager?.GetMethod("NotifyMetadataUpdated", BindingFlags.Public | BindingFlags.Static);
        notify?.Invoke(null, new object?[] { updatedTypes });
    }

    static Assembly? FindAwAuiUiAssembly()
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(asm.GetName().Name, "AwAUI.UI", StringComparison.Ordinal))
                return asm;
        }
        return null;
    }

    static Type? ResolveLoadedType(string fullTypeName)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic) continue;
            Type? t = asm.GetType(fullTypeName, throwOnError: false);
            if (t is not null) return t;
        }
        return null;
    }

    sealed class CollectiblePatchContext(string name, AssemblyLoadContext? targetAlc, Assembly? targetAssembly)
        : AssemblyLoadContext(name, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // 1. Prefer the exact target assembly & its own ALC (crucial for Live Preview's collectible user ALC!)
            if (targetAssembly is not null
                && string.Equals(targetAssembly.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
            {
                return targetAssembly;
            }
            if (targetAlc is not null)
            {
                foreach (Assembly loaded in targetAlc.Assemblies)
                {
                    if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                        return loaded;
                }
                try
                {
                    return targetAlc.LoadFromAssemblyName(assemblyName);
                }
                catch { }
            }
            // 2. Fallback to already-loaded assemblies in the process
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            }
            return null;
        }
    }
}
