using System;
using System.Buffers;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.LanguageServer.HotReload;

/// <summary>Connection & capability snapshot for a remote <c>UseRemoteDevTools()</c> target.</summary>
public sealed record RemoteHotReloadStatus(
    bool Connected,
    string Endpoint,
    bool Enabled,
    bool DynamicCodeSupported,
    string? AppName = null,
    long PatchCount = 0,
    int ActiveRoots = 0,
    string? Error = null);

/// <summary>Result of pushing a single hot-reload patch over a remote DevTools WebSocket.</summary>
public sealed record RemoteHotReloadPatchReply(bool Ok, long ElapsedMs, string? Error = null);

/// <summary>
/// Persistent JSON-RPC 2.0 WebSocket client that connects to a remote AwAUI app exposing
/// <c>UseRemoteDevTools()</c> (e.g. Android CoreCLR Debug via <c>adb forward tcp:9230 tcp:9230</c>,
/// HarmonyOS via <c>hdc fport</c>, iOS via <c>iproxy</c>, or loopback/LAN desktop apps) and pushes
/// <c>HotReload.applyStylePatch</c>, <c>HotReload.applyComponentPatch</c>, and
/// <c>HotReload.notifyMetadataUpdate</c> without requiring <c>DOTNET_STARTUP_HOOKS</c>.
/// </summary>
public sealed class RemoteDevToolsHotReloadClient : IDisposable
{
    const int MaxReplyBytes = 16 * 1024 * 1024;
    static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    readonly Uri _endpoint;
    readonly string? _pairingToken;
    readonly SemaphoreSlim _gate = new(1, 1);
    ClientWebSocket? _socket;
    int _nextId;
    bool _disposed;

    public RemoteDevToolsHotReloadClient(Uri endpoint, string? pairingToken = null)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        if (_endpoint.Scheme is not ("ws" or "wss"))
            throw new ArgumentException("Remote DevTools endpoint must use ws:// or wss:// scheme.", nameof(endpoint));
        _pairingToken = string.IsNullOrEmpty(pairingToken) ? null : pairingToken;
    }

    public Uri Endpoint => _endpoint;
    public string EndpointKey => _endpoint.AbsoluteUri;
    public bool IsConnected => _socket is { State: WebSocketState.Open };
    public bool DynamicCodeSupported { get; private set; }
    public string? AppName { get; private set; }

    public async Task<RemoteHotReloadStatus> ConnectAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed)
                return new RemoteHotReloadStatus(false, EndpointKey, false, false, Error: "Client disposed.");

            return await ConnectCoreAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await DisposeSocketCoreAsync().ConfigureAwait(false);
            string msg = ex is OperationCanceledException ? "Remote DevTools handshake timed out." : ex.Message;
            return new RemoteHotReloadStatus(false, EndpointKey, false, false, Error: msg);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<RemoteHotReloadPatchReply> ApplyStylePatchAsync(
        string key,
        string css,
        bool isAppStyleSheet = false,
        string? componentTypeName = null,
        bool isGlobalComponentStyle = false,
        CancellationToken ct = default) =>
        SendPatchCallAsync(
            "HotReload.applyStylePatch",
            w =>
            {
                w.WriteStartObject();
                w.WriteString("key", key);
                w.WriteString("css", css);
                w.WriteBoolean("isAppStyleSheet", isAppStyleSheet);
                if (!string.IsNullOrEmpty(componentTypeName))
                    w.WriteString("componentTypeName", componentTypeName);
                w.WriteBoolean("isGlobalComponentStyle", isGlobalComponentStyle);
                w.WriteEndObject();
            },
            ct);

    public Task<RemoteHotReloadPatchReply> ApplyComponentPatchAsync(
        string targetTypeName,
        string patchId,
        string dllBase64,
        string? pdbBase64,
        string? scopedCss,
        string? globalCss,
        bool overrideStyles,
        CancellationToken ct = default) =>
        SendPatchCallAsync(
            "HotReload.applyComponentPatch",
            w =>
            {
                w.WriteStartObject();
                w.WriteString("targetTypeName", targetTypeName);
                w.WriteString("patchId", patchId);
                w.WriteString("dllBase64", dllBase64);
                if (!string.IsNullOrEmpty(pdbBase64))
                    w.WriteString("pdbBase64", pdbBase64);
                if (scopedCss is not null)
                    w.WriteString("scopedCss", scopedCss);
                if (globalCss is not null)
                    w.WriteString("globalCss", globalCss);
                w.WriteBoolean("overrideStyles", overrideStyles);
                w.WriteEndObject();
            },
            ct);

    public Task<RemoteHotReloadPatchReply> NotifyMetadataUpdateAsync(string? targetTypeName = null, CancellationToken ct = default) =>
        SendPatchCallAsync(
            "HotReload.notifyMetadataUpdate",
            w =>
            {
                w.WriteStartObject();
                if (!string.IsNullOrEmpty(targetTypeName))
                    w.WriteString("targetTypeName", targetTypeName);
                w.WriteEndObject();
            },
            ct);

    async Task<RemoteHotReloadPatchReply> SendPatchCallAsync(
        string method,
        Action<Utf8JsonWriter> writeParams,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed)
                return new RemoteHotReloadPatchReply(false, 0, "Remote hot reload client disposed.");

            // Try once; if the existing WebSocket dropped (e.g. app restarted on device), reconnect once and retry.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (_socket is not { State: WebSocketState.Open })
                {
                    RemoteHotReloadStatus status = await ConnectCoreAsync(ct).ConfigureAwait(false);
                    if (!status.Connected)
                        return new RemoteHotReloadPatchReply(false, 0, status.Error ?? "Failed to connect to remote DevTools endpoint.");
                }

                try
                {
                    using JsonDocument reply = await CallRpcCoreAsync(method, writeParams, ct).ConfigureAwait(false);
                    JsonElement root = reply.RootElement;
                    if (root.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.Object)
                    {
                        string msg = errEl.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                            ? m.GetString()!
                            : "Remote DevTools returned an error.";
                        return new RemoteHotReloadPatchReply(false, 0, msg);
                    }

                    if (root.TryGetProperty("result", out JsonElement resEl) && resEl.ValueKind == JsonValueKind.Object)
                    {
                        bool ok = !resEl.TryGetProperty("ok", out var okProp) || okProp.ValueKind != JsonValueKind.False;
                        long elapsed = resEl.TryGetProperty("elapsedMs", out var msProp) && msProp.TryGetInt64(out long ms) ? ms : 0;
                        string? err = resEl.TryGetProperty("error", out var eProp) && eProp.ValueKind == JsonValueKind.String ? eProp.GetString() : null;
                        return new RemoteHotReloadPatchReply(ok, elapsed, err);
                    }

                    return new RemoteHotReloadPatchReply(true, 0);
                }
                catch (Exception ex) when (attempt == 0 && ex is WebSocketException or IOException)
                {
                    await DisposeSocketCoreAsync().ConfigureAwait(false);
                }
            }

            return new RemoteHotReloadPatchReply(false, 0, "Remote DevTools connection lost.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await DisposeSocketCoreAsync().ConfigureAwait(false);
            string msg = ex is OperationCanceledException ? "Remote DevTools request timed out." : ex.Message;
            return new RemoteHotReloadPatchReply(false, 0, msg);
        }
        finally
        {
            _gate.Release();
        }
    }

    async Task<RemoteHotReloadStatus> ConnectCoreAsync(CancellationToken ct)
    {
        DisposeSocketCore();

        // Connect with brief retry on transient HTTP 503 (WebSocketServerTransport allows one active peer
        // and may take a few milliseconds to observe a prior client's TCP close).
        ClientWebSocket? socket = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var candidate = new ClientWebSocket();
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(DefaultTimeout);
            try
            {
                await candidate.ConnectAsync(_endpoint, connectCts.Token).ConfigureAwait(false);
                socket = candidate;
                break;
            }
            catch (WebSocketException ex) when (attempt < 4 && ex.Message.Contains("503", StringComparison.Ordinal))
            {
                candidate.Dispose();
                await Task.Delay(40 * (attempt + 1), ct).ConfigureAwait(false);
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }
        _socket = socket ?? throw new IOException("Remote DevTools endpoint remained busy (HTTP 503).");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);

        // 1. Handshake with App.hello (also authorizes PairingToken if required).
        using JsonDocument hello = await CallRpcCoreAsync(
            "App.hello",
            w =>
            {
                w.WriteStartObject();
                w.WriteString("client", "AwAUI.HotReload");
                w.WriteString("protocolVersion", "1.0");
                if (_pairingToken is not null)
                    w.WriteString("token", _pairingToken);
                w.WriteEndObject();
            },
            timeoutCts.Token).ConfigureAwait(false);

        if (hello.RootElement.TryGetProperty("error", out JsonElement helloErr) && helloErr.ValueKind == JsonValueKind.Object)
        {
            string msg = helloErr.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()!
                : "DevTools App.hello handshake failed.";
            DisposeSocketCore();
            return new RemoteHotReloadStatus(false, EndpointKey, false, false, Error: msg);
        }

        string? appName = null;
        if (hello.RootElement.TryGetProperty("result", out JsonElement helloRes)
            && helloRes.ValueKind == JsonValueKind.Object
            && helloRes.TryGetProperty("app", out JsonElement appEl)
            && appEl.ValueKind == JsonValueKind.Object
            && appEl.TryGetProperty("name", out JsonElement nameEl)
            && nameEl.ValueKind == JsonValueKind.String)
        {
            appName = nameEl.GetString();
        }
        AppName = appName;

        // 2. Probe HotReload.getStatus to verify device support.
        using JsonDocument statusDoc = await CallRpcCoreAsync(
            "HotReload.getStatus",
            static w => { w.WriteStartObject(); w.WriteEndObject(); },
            timeoutCts.Token).ConfigureAwait(false);

        if (statusDoc.RootElement.TryGetProperty("error", out JsonElement statusErr) && statusErr.ValueKind == JsonValueKind.Object)
        {
            string msg = statusErr.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()!
                : "Target does not support HotReload domain (upgrade AwAUI runtime).";
            DisposeSocketCore();
            return new RemoteHotReloadStatus(false, EndpointKey, false, false, AppName: appName, Error: msg);
        }

        bool enabled = false;
        bool dynamicCode = false;
        long patchCount = 0;
        int activeRoots = 0;
        if (statusDoc.RootElement.TryGetProperty("result", out JsonElement res) && res.ValueKind == JsonValueKind.Object)
        {
            enabled = res.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
            dynamicCode = res.TryGetProperty("dynamicCodeSupported", out var d) && d.ValueKind == JsonValueKind.True;
            if (res.TryGetProperty("patchCount", out var p) && p.TryGetInt64(out long pv)) patchCount = pv;
            if (res.TryGetProperty("activeRoots", out var r) && r.TryGetInt32(out int rv)) activeRoots = rv;
        }

        DynamicCodeSupported = dynamicCode;
        return new RemoteHotReloadStatus(true, EndpointKey, enabled, dynamicCode, appName, patchCount, activeRoots);
    }

    async Task<JsonDocument> CallRpcCoreAsync(string method, Action<Utf8JsonWriter> writeParams, CancellationToken ct)
    {
        ClientWebSocket socket = _socket ?? throw new IOException("Remote DevTools socket is not connected.");
        int id = Interlocked.Increment(ref _nextId);

        using var sendMs = new MemoryStream();
        using (var w = new Utf8JsonWriter(sendMs))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", id);
            w.WriteString("method", method);
            w.WritePropertyName("params");
            writeParams(w);
            w.WriteEndObject();
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DefaultTimeout);
        await socket.SendAsync(sendMs.GetBuffer().AsMemory(0, (int)sendMs.Length), WebSocketMessageType.Text, endOfMessage: true, timeoutCts.Token).ConfigureAwait(false);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var recvMs = new MemoryStream();
            while (true)
            {
                recvMs.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, timeoutCts.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        throw new IOException("Remote DevTools endpoint closed the WebSocket connection.");
                    if (recvMs.Length + result.Count > MaxReplyBytes)
                        throw new IOException("Remote DevTools reply exceeded 16 MiB.");
                    recvMs.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text || recvMs.Length == 0)
                    continue;

                recvMs.Position = 0;
                JsonDocument doc = await JsonDocument.ParseAsync(recvMs, cancellationToken: timeoutCts.Token).ConfigureAwait(false);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("id", out JsonElement idEl)
                    && idEl.ValueKind == JsonValueKind.Number
                    && idEl.TryGetInt32(out int replyId)
                    && replyId == id)
                {
                    return doc;
                }

                // Ignore unsolicited notifications/events while waiting for our RPC reply.
                doc.Dispose();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    async Task DisposeSocketCoreAsync()
    {
        ClientWebSocket? s = _socket;
        _socket = null;
        if (s is not null)
        {
            try
            {
                if (s.State == WebSocketState.Open)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                    await s.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closing", closeCts.Token).ConfigureAwait(false);
                }
            }
            catch { }
            try { s.Dispose(); }
            catch { }
        }
    }

    void DisposeSocketCore()
    {
        ClientWebSocket? s = _socket;
        _socket = null;
        if (s is not null)
        {
            try { s.Abort(); }
            catch { }
            try { s.Dispose(); }
            catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeSocketCore();
        _gate.Dispose();
    }
}
