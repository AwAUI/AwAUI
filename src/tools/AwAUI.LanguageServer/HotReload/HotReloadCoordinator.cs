using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler.Styles;

namespace AwAUI.LanguageServer.HotReload;

/// <summary>
/// Unified Debug Hot Reload Coordinator mounted as a custom handler on <see cref="LanguageServer"/>.
/// Exposes <c>awaui/hotReload/*</c> LSP requests to VS Code and JetBrains Rider and broadcasts
/// Style Patches (Channel 1) and Collectible Hot-Swap Patch Assemblies (Channel 2) over
/// <see cref="LoopbackWebSocketHub"/> (desktop F5) and <see cref="RemoteDevToolsHotReloadClient"/>
/// (Android / mobile / remote <c>UseRemoteDevTools()</c> targets).
/// </summary>
public sealed class HotReloadCoordinator : CustomLspHandler, IDisposable
{
    readonly AwAuiLanguageService _languageService;
    readonly LoopbackWebSocketHub _hub = new();
    readonly ConcurrentDictionary<string, RemoteDevToolsHotReloadClient> _remoteClients = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pendingAcks = new(StringComparer.Ordinal);
    long _patchCount;

    public HotReloadCoordinator(AwAuiLanguageService languageService)
    {
        _languageService = languageService ?? throw new ArgumentNullException(nameof(languageService));
        _hub.TextMessageReceived += OnClientMessage;
    }

    public LoopbackWebSocketHub Hub => _hub;
    public long PatchCount => Interlocked.Read(ref _patchCount);
    public int RemoteClientCount => _remoteClients.Count;
    public int TotalConnectedClients => _hub.ClientCount + CountConnectedRemotes();

    int CountConnectedRemotes()
    {
        int count = 0;
        foreach (var kv in _remoteClients)
            if (kv.Value.IsConnected) count++;
        return count;
    }

    public async Task<RemoteHotReloadStatus> ConnectRemoteAsync(string endpointUrl, string? pairingToken = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl)
            || !Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("ws" or "wss"))
        {
            return new RemoteHotReloadStatus(false, endpointUrl ?? string.Empty, false, false,
                Error: "Invalid remote DevTools WebSocket URL (expected ws://... or wss://...).");
        }

        var client = new RemoteDevToolsHotReloadClient(uri, pairingToken);
        RemoteHotReloadStatus status = await client.ConnectAsync(ct).ConfigureAwait(false);
        if (!status.Connected)
        {
            client.Dispose();
            return status;
        }

        if (_remoteClients.TryGetValue(client.EndpointKey, out RemoteDevToolsHotReloadClient? previous))
            previous.Dispose();
        _remoteClients[client.EndpointKey] = client;
        return status;
    }

    public int DisconnectRemote(string? endpointUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(endpointUrl))
        {
            string key = Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out Uri? uri)
                ? uri.AbsoluteUri
                : endpointUrl.Trim();
            if (_remoteClients.TryRemove(key, out RemoteDevToolsHotReloadClient? removed))
            {
                removed.Dispose();
                return 1;
            }
            return 0;
        }

        int count = 0;
        foreach (string key in _remoteClients.Keys)
        {
            if (_remoteClients.TryRemove(key, out RemoteDevToolsHotReloadClient? removed))
            {
                removed.Dispose();
                count++;
            }
        }
        return count;
    }

    public string EnsureStarted()
    {
        if (!_hub.IsRunning)
            _hub.Start();
        return _hub.EndpointUrl;
    }

    public string? ResolveStartupHookPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "AwAUI.HotReload.Agent.dll"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.HotReload.Agent", "bin", "Release", "net10.0", "AwAUI.HotReload.Agent.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.HotReload.Agent", "bin", "Debug", "net10.0", "AwAUI.HotReload.Agent.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.HotReload.Agent", "bin", "Release", "net11.0", "AwAUI.HotReload.Agent.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.HotReload.Agent", "bin", "Debug", "net11.0", "AwAUI.HotReload.Agent.dll")),
        };

        foreach (string c in candidates)
            if (File.Exists(c)) return c;

        return null;
    }

    public override bool CanHandle(string method) =>
        method.StartsWith("awaui/hotReload/", StringComparison.Ordinal);

    public override async Task HandleAsync(
        string method,
        bool hasId,
        JsonElement idElement,
        JsonElement @params,
        JsonRpcTransport transport,
        CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "awaui/hotReload/start":
            {
                string endpoint = EnsureStarted();
                string? hookPath = ResolveStartupHookPath();
                if (hasId)
                {
                    await WriteResultAsync(transport, idElement, w =>
                    {
                        w.WriteStartObject();
                        w.WriteBoolean("running", true);
                        w.WriteString("endpoint", endpoint);
                        w.WriteString("token", _hub.Token);
                        w.WriteNumber("port", _hub.Port);
                        if (!string.IsNullOrEmpty(hookPath))
                            w.WriteString("startupHookPath", hookPath);
                        w.WriteNumber("connectedClients", _hub.ClientCount);
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }

            case "awaui/hotReload/status":
            {
                if (hasId)
                {
                    await WriteResultAsync(transport, idElement, w =>
                    {
                        w.WriteStartObject();
                        w.WriteBoolean("running", _hub.IsRunning || !_remoteClients.IsEmpty);
                        w.WriteString("endpoint", _hub.IsRunning ? _hub.EndpointUrl : string.Empty);
                        w.WriteNumber("connectedClients", TotalConnectedClients);
                        w.WriteNumber("patchCount", PatchCount);
                        w.WritePropertyName("remoteEndpoints");
                        w.WriteStartArray();
                        foreach (var kv in _remoteClients)
                        {
                            w.WriteStartObject();
                            w.WriteString("endpoint", kv.Key);
                            w.WriteBoolean("connected", kv.Value.IsConnected);
                            w.WriteBoolean("dynamicCodeSupported", kv.Value.DynamicCodeSupported);
                            if (!string.IsNullOrEmpty(kv.Value.AppName))
                                w.WriteString("appName", kv.Value.AppName);
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }

            case "awaui/hotReload/connectRemote":
            {
                string endpoint = @params.ValueKind == JsonValueKind.Object
                    && @params.TryGetProperty("endpoint", out var ep) && ep.ValueKind == JsonValueKind.String
                    ? (ep.GetString() ?? string.Empty)
                    : "ws://127.0.0.1:9230/devtools";
                string? pairingToken = @params.ValueKind == JsonValueKind.Object
                    && @params.TryGetProperty("pairingToken", out var pt) && pt.ValueKind == JsonValueKind.String
                    ? pt.GetString()
                    : null;

                RemoteHotReloadStatus status = await ConnectRemoteAsync(endpoint, pairingToken, cancellationToken).ConfigureAwait(false);
                if (hasId)
                {
                    await WriteResultAsync(transport, idElement, w =>
                    {
                        w.WriteStartObject();
                        w.WriteBoolean("connected", status.Connected);
                        w.WriteString("endpoint", status.Endpoint);
                        w.WriteBoolean("enabled", status.Enabled);
                        w.WriteBoolean("dynamicCodeSupported", status.DynamicCodeSupported);
                        if (!string.IsNullOrEmpty(status.AppName))
                            w.WriteString("appName", status.AppName);
                        w.WriteNumber("patchCount", status.PatchCount);
                        w.WriteNumber("activeRoots", status.ActiveRoots);
                        w.WriteNumber("connectedClients", TotalConnectedClients);
                        if (!string.IsNullOrEmpty(status.Error))
                            w.WriteString("error", status.Error);
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }

            case "awaui/hotReload/disconnectRemote":
            {
                string? endpoint = @params.ValueKind == JsonValueKind.Object
                    && @params.TryGetProperty("endpoint", out var ep) && ep.ValueKind == JsonValueKind.String
                    ? ep.GetString()
                    : null;
                int disconnected = DisconnectRemote(endpoint);
                if (hasId)
                {
                    await WriteResultAsync(transport, idElement, w =>
                    {
                        w.WriteStartObject();
                        w.WriteNumber("disconnected", disconnected);
                        w.WriteNumber("connectedClients", TotalConnectedClients);
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }

            case "awaui/hotReload/applyFile":
            {
                string? uri = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                string? text = @params.ValueKind == JsonValueKind.Object && @params.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

                HotReloadDispatchResult res = await ApplyFileAsync(uri ?? string.Empty, text, cancellationToken).ConfigureAwait(false);
                if (hasId)
                {
                    await WriteResultAsync(transport, idElement, w =>
                    {
                        w.WriteStartObject();
                        w.WriteBoolean("ok", res.Ok);
                        w.WriteString("channel", res.Channel);
                        w.WriteNumber("elapsedMs", res.ElapsedMs);
                        w.WriteNumber("clientsNotified", res.ClientsNotified);
                        if (!string.IsNullOrEmpty(res.Error)) w.WriteString("error", res.Error);
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }

            case "awaui/hotReload/stop":
            {
                _hub.Stop();
                if (hasId)
                {
                    await WriteResultAsync(transport, idElement, w =>
                    {
                        w.WriteStartObject();
                        w.WriteBoolean("stopped", true);
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }

            default:
            {
                if (hasId)
                {
                    await transport.WriteMessageAsync(w =>
                    {
                        w.WriteStartObject();
                        w.WriteString("jsonrpc", "2.0");
                        w.WritePropertyName("id");
                        idElement.WriteTo(w);
                        w.WritePropertyName("error");
                        w.WriteStartObject();
                        w.WriteNumber("code", -32601);
                        w.WriteString("message", $"Unknown hotReload method: {method}");
                        w.WriteEndObject();
                        w.WriteEndObject();
                    }, cancellationToken).ConfigureAwait(false);
                }
                break;
            }
        }
    }

    public sealed record HotReloadDispatchResult(bool Ok, string Channel, long ElapsedMs, int ClientsNotified, string? Error = null);

    public async Task<HotReloadDispatchResult> ApplyFileAsync(string uri, string? textOverride, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string? filePath = AwAuiLanguageService.TryGetLocalPath(uri) ?? (File.Exists(uri) ? uri : null);
        if (string.IsNullOrEmpty(filePath))
            return new HotReloadDispatchResult(false, "none", sw.ElapsedMilliseconds, 0, "Invalid file URI or path.");

        string content = textOverride ?? (File.Exists(filePath!) ? await File.ReadAllTextAsync(filePath!, ct).ConfigureAwait(false) : string.Empty);
        EnsureStarted();

        // Channel 1: Pure CSS / sidecar `.awaui.css` / `.awaui.global.css` (< 10ms, zero compilation!)
        if (filePath!.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            return await DispatchCssEditAsync(filePath, content, sw, ct).ConfigureAwait(false);
        }

        // Channel 2: `.awaui` component hot-swap patch assembly + optional Tailwind delta
        if (filePath.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
        {
            return await DispatchAwauiEditAsync(filePath, content, sw, ct).ConfigureAwait(false);
        }

        // Channel 2b: Pure C# code-first component hot-swap (`.cs`, excluding generated `.awaui.cs` / `.g.cs`)
        if (filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            && !filePath.EndsWith(".awaui.cs", StringComparison.OrdinalIgnoreCase)
            && !filePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
            && HotPatchCompiler.HasComponentBuildMethod(content))
        {
            HotReloadDispatchResult? csResult = await TryDispatchCSharpComponentEditAsync(filePath, content, sw, ct).ConfigureAwait(false);
            if (csResult is not null)
                return csResult;
        }

        // Channel 3: `.cs` edits -> broadcast metadataUpdate fallback (IDE native EnC handles IL)
        int notified = await _hub.BroadcastTextAsync(
            JsonSerializer.Serialize(new { type = "metadataUpdate", patchId = Guid.NewGuid().ToString("N") }),
            ct).ConfigureAwait(false);
        string? remoteError = null;
        foreach (var remote in _remoteClients.Values)
        {
            RemoteHotReloadPatchReply reply = await remote.NotifyMetadataUpdateAsync(null, ct).ConfigureAwait(false);
            if (reply.Ok) notified++;
            else remoteError ??= reply.Error;
        }
        return new HotReloadDispatchResult(remoteError is null, "enc-notify", sw.ElapsedMilliseconds, notified, remoteError);
    }

    async Task<HotReloadDispatchResult> DispatchCssEditAsync(string filePath, string cssContent, Stopwatch sw, CancellationToken ct)
    {
        string patchId = Guid.NewGuid().ToString("N");

        // Sidecar component CSS: `Foo.awaui.css` or `Foo.awaui.global.css`
        bool isSidecarScoped = filePath.EndsWith(".awaui.css", StringComparison.OrdinalIgnoreCase);
        bool isSidecarGlobal = filePath.EndsWith(".awaui.global.css", StringComparison.OrdinalIgnoreCase);
        ProjectContext? project = (isSidecarScoped || isSidecarGlobal)
            ? _languageService.Workspace.GetOrLoadProjectForFile(filePath)
            : null;

        string key;
        string finalCss;
        string? componentTypeName = null;
        bool isGlobalComponentStyle = false;
        string payload;
        if ((isSidecarScoped || isSidecarGlobal) && project is not null)
        {
            string awauiPath = isSidecarScoped
                ? filePath.Substring(0, filePath.Length - 4)
                : filePath.Substring(0, filePath.Length - 11);
            string fullType = project.ResolveComponentFullTypeName(awauiPath);
            key = fullType;
            finalCss = isSidecarScoped
                ? ScopedCss.Rewrite(cssContent, ScopedCss.ScopeAttributeFor(fullType))
                : cssContent;
            componentTypeName = fullType;
            isGlobalComponentStyle = isSidecarGlobal;

            payload = JsonSerializer.Serialize(new
            {
                type = "stylePatch",
                patchId,
                key,
                css = finalCss,
                isAppStyleSheet = false,
                componentTypeName,
                isGlobalComponentStyle,
            });
        }
        else
        {
            key = $"hotreload:{Path.GetFileName(filePath)}";
            finalCss = cssContent;
            payload = JsonSerializer.Serialize(new
            {
                type = "stylePatch",
                patchId,
                key,
                css = finalCss,
                isAppStyleSheet = false,
            });
        }

        int count = await _hub.BroadcastTextAsync(payload, ct).ConfigureAwait(false);
        string? remoteError = null;
        foreach (var remote in _remoteClients.Values)
        {
            RemoteHotReloadPatchReply reply = await remote.ApplyStylePatchAsync(
                key,
                finalCss,
                isAppStyleSheet: false,
                componentTypeName: componentTypeName,
                isGlobalComponentStyle: isGlobalComponentStyle,
                ct: ct).ConfigureAwait(false);
            if (reply.Ok) count++;
            else remoteError ??= reply.Error;
        }
        Interlocked.Increment(ref _patchCount);
        return new HotReloadDispatchResult(remoteError is null, "style-patch", sw.ElapsedMilliseconds, count, remoteError);
    }

    async Task<HotReloadDispatchResult> DispatchAwauiEditAsync(string filePath, string awauiText, Stopwatch sw, CancellationToken ct)
    {
        ProjectContext? project = _languageService.Workspace.GetOrLoadProjectForFile(filePath);
        HotPatchCompileResult compiled = HotPatchCompiler.CompileAwauiPatch(awauiText, filePath, project);
        if (!compiled.Ok || compiled.DllBytes is null || compiled.TargetTypeName is null)
        {
            return new HotReloadDispatchResult(false, "component-patch", sw.ElapsedMilliseconds, 0, compiled.Error);
        }

        return await BroadcastComponentPatchAsync(compiled, sw, ct).ConfigureAwait(false);
    }

    async Task<HotReloadDispatchResult?> TryDispatchCSharpComponentEditAsync(string filePath, string csharpText, Stopwatch sw, CancellationToken ct)
    {
        ProjectContext? project = _languageService.Workspace.GetOrLoadProjectForFile(filePath);
        HotPatchCompileResult compiled = HotPatchCompiler.CompileCSharpPatch(csharpText, filePath, project);
        if (compiled.IsNotComponent)
            return null;

        if (!compiled.Ok || compiled.DllBytes is null || compiled.TargetTypeName is null)
        {
            return new HotReloadDispatchResult(false, "component-patch", sw.ElapsedMilliseconds, 0, compiled.Error);
        }

        return await BroadcastComponentPatchAsync(compiled, sw, ct).ConfigureAwait(false);
    }

    async Task<HotReloadDispatchResult> BroadcastComponentPatchAsync(HotPatchCompileResult compiled, Stopwatch sw, CancellationToken ct)
    {
        // Push Tailwind delta first if any new classes were introduced
        if (!string.IsNullOrEmpty(compiled.TailwindCss) && !string.IsNullOrEmpty(compiled.TailwindKey))
        {
            string twPayload = JsonSerializer.Serialize(new
            {
                type = "stylePatch",
                patchId = compiled.PatchId + "_tw",
                key = compiled.TailwindKey,
                css = compiled.TailwindCss,
                isAppStyleSheet = true,
            });
            await _hub.BroadcastTextAsync(twPayload, ct).ConfigureAwait(false);
            foreach (var remote in _remoteClients.Values)
            {
                await remote.ApplyStylePatchAsync(
                    compiled.TailwindKey!,
                    compiled.TailwindCss!,
                    isAppStyleSheet: true,
                    ct: ct).ConfigureAwait(false);
            }
        }

        // Push Component Hot-Swap Patch Assembly + Portable PDB
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingAcks[compiled.PatchId] = tcs;

        string dllBase64 = Convert.ToBase64String(compiled.DllBytes!);
        string? pdbBase64 = compiled.PdbBytes is { Length: > 0 } ? Convert.ToBase64String(compiled.PdbBytes) : null;
        string payload = JsonSerializer.Serialize(new
        {
            type = "componentPatch",
            patchId = compiled.PatchId,
            targetTypeName = compiled.TargetTypeName,
            dllBase64,
            pdbBase64,
            scopedCss = compiled.ScopedCss,
            globalCss = compiled.GlobalCss,
            overrideStyles = compiled.OverrideStyles,
        });

        int localCount = await _hub.BroadcastTextAsync(payload, ct).ConfigureAwait(false);
        int totalCount = localCount;
        Interlocked.Increment(ref _patchCount);

        string? clientError = null;
        if (localCount > 0)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(3000);
            try
            {
                JsonElement ack = await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                if (ack.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.False
                    && ack.TryGetProperty("error", out var errProp))
                {
                    clientError = errProp.GetString();
                }
            }
            catch { }
        }
        _pendingAcks.TryRemove(compiled.PatchId, out _);

        foreach (var remote in _remoteClients.Values)
        {
            RemoteHotReloadPatchReply reply = await remote.ApplyComponentPatchAsync(
                compiled.TargetTypeName!,
                compiled.PatchId,
                dllBase64,
                pdbBase64,
                compiled.ScopedCss,
                compiled.GlobalCss,
                compiled.OverrideStyles,
                ct).ConfigureAwait(false);
            if (reply.Ok) totalCount++;
            else clientError ??= reply.Error;
        }

        return new HotReloadDispatchResult(clientError is null, "component-patch", sw.ElapsedMilliseconds, totalCount, clientError);
    }

    void OnClientMessage(WebSocketClientSession session, string message)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(message);
            JsonElement root = doc.RootElement;
            string type = root.TryGetProperty("type", out var tp) ? (tp.GetString() ?? string.Empty) : string.Empty;
            if (type == "hello")
            {
                session.ClientInfo = root.TryGetProperty("assembly", out var a) ? a.GetString() : "AwAUI.App";
            }
            else if (type == "patchAck" && root.TryGetProperty("patchId", out var pid))
            {
                string id = pid.GetString() ?? string.Empty;
                if (_pendingAcks.TryRemove(id, out var tcs))
                    tcs.TrySetResult(root.Clone());
            }
        }
        catch { }
    }

    static Task WriteResultAsync(JsonRpcTransport transport, JsonElement idElement, Action<Utf8JsonWriter> writeResult, CancellationToken ct) =>
        transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            idElement.WriteTo(w);
            w.WritePropertyName("result");
            writeResult(w);
            w.WriteEndObject();
        }, ct);

    public void Dispose()
    {
        DisconnectRemote();
        _hub.Dispose();
    }
}
