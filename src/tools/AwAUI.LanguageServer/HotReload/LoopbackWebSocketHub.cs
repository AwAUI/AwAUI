using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.LanguageServer.HotReload;

/// <summary>Connected client session on <see cref="LoopbackWebSocketHub"/>.</summary>
public sealed class WebSocketClientSession : IDisposable
{
    readonly SemaphoreSlim _sendLock = new(1, 1);
    int _disposed;

    internal WebSocketClientSession(string id, WebSocket socket, TcpClient tcp)
    {
        Id = id;
        Socket = socket;
        Tcp = tcp;
    }

    public string Id { get; }
    public WebSocket Socket { get; }
    internal TcpClient Tcp { get; }
    public string? ClientInfo { get; set; }
    public bool IsOpen => Volatile.Read(ref _disposed) == 0 && Socket.State == WebSocketState.Open;

    public async Task SendTextAsync(string text, CancellationToken ct = default)
    {
        if (!IsOpen) return;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsOpen)
                await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task SendBinaryAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        if (!IsOpen) return;
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsOpen)
                await Socket.SendAsync(payload, WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { Socket.Dispose(); } catch { }
        try { Tcp.Dispose(); } catch { }
    }
}

/// <summary>
/// Loopback-only, token-authenticated multi-client RFC 6455 WebSocket server built purely on .NET BCL
/// (<see cref="TcpListener"/> + <see cref="WebSocket.CreateFromStream(Stream, bool, string?, TimeSpan)"/>).
/// Shared by Phase 2 Hot Reload Coordinator and Phase 3 Live Preview Orchestrator.
/// </summary>
public sealed class LoopbackWebSocketHub : IDisposable
{
    const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    readonly ConcurrentDictionary<string, WebSocketClientSession> _clients = new(StringComparer.Ordinal);
    readonly object _lifecycleLock = new();
    CancellationTokenSource? _cts;
    TcpListener? _listener;
    Task? _acceptLoop;

    public LoopbackWebSocketHub(string? token = null)
    {
        Token = string.IsNullOrEmpty(token) ? GenerateToken() : token!;
    }

    public string Token { get; }
    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;
    public string EndpointUrl => $"ws://127.0.0.1:{Port}/?token={Token}";
    public int ClientCount => _clients.Count;

    public event Action<WebSocketClientSession, string>? TextMessageReceived;
    public event Action<WebSocketClientSession, byte[]>? BinaryMessageReceived;
    public event Action<WebSocketClientSession>? ClientConnected;
    public event Action<WebSocketClientSession>? ClientDisconnected;

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_listener is not null) return;
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            CancellationToken token = _cts.Token;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(token));
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            if (_cts is not null)
            {
                try { _cts.Cancel(); } catch { }
                try { _cts.Dispose(); } catch { }
                _cts = null;
            }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            Port = 0;
            var snapshot = new List<WebSocketClientSession>(_clients.Values);
            _clients.Clear();
            foreach (WebSocketClientSession s in snapshot)
            {
                try { ClientDisconnected?.Invoke(s); } catch { }
                s.Dispose();
            }
        }
    }

    public async Task<int> BroadcastTextAsync(string text, CancellationToken ct = default)
    {
        int count = 0;
        foreach (WebSocketClientSession session in _clients.Values)
        {
            if (!session.IsOpen) continue;
            try
            {
                await session.SendTextAsync(text, ct).ConfigureAwait(false);
                count++;
            }
            catch
            {
                RemoveClient(session);
            }
        }
        return count;
    }

    public async Task<int> BroadcastBinaryAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        int count = 0;
        foreach (WebSocketClientSession session in _clients.Values)
        {
            if (!session.IsOpen) continue;
            try
            {
                await session.SendBinaryAsync(payload, ct).ConfigureAwait(false);
                count++;
            }
            catch
            {
                RemoveClient(session);
            }
        }
        return count;
    }

    async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient tcp;
            try
            {
                tcp = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch
            {
                try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; }
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(tcp, ct), ct);
        }
    }

    async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        WebSocketClientSession? session = null;
        try
        {
            NetworkStream stream = tcp.GetStream();
            string? requestHead = await ReadHttpRequestHeadersAsync(stream, ct).ConfigureAwait(false);
            if (requestHead is null || !ValidateUpgradeAndToken(requestHead, out string? secKey))
            {
                byte[] forbidden = Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(forbidden, ct).ConfigureAwait(false);
                tcp.Dispose();
                return;
            }

            string acceptKey = ComputeAcceptKey(secKey!);
            string response =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
            byte[] respBytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(respBytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            WebSocket ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));
            session = new WebSocketClientSession(Guid.NewGuid().ToString("N"), ws, tcp);
            _clients[session.Id] = session;
            ClientConnected?.Invoke(session);

            var buffer = new byte[64 * 1024];
            using var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                ms.SetLength(0);
                WebSocketReceiveResult res;
                do
                {
                    res = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct).ConfigureAwait(false); } catch { }
                        return;
                    }
                    ms.Write(buffer, 0, res.Count);
                }
                while (!res.EndOfMessage);

                if (res.MessageType == WebSocketMessageType.Text)
                {
                    string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    TextMessageReceived?.Invoke(session, text);
                }
                else if (res.MessageType == WebSocketMessageType.Binary)
                {
                    BinaryMessageReceived?.Invoke(session, ms.ToArray());
                }

                // Release multi-MB high-water buffer capacity after large frames so idle memory stays small.
                if (ms.Capacity > 1024 * 1024)
                {
                    ms.SetLength(0);
                    ms.Capacity = 64 * 1024;
                }
            }
        }
        catch
        {
            // Client disconnected or network error
        }
        finally
        {
            if (session is not null) RemoveClient(session);
            else try { tcp.Dispose(); } catch { }
        }
    }

    void RemoveClient(WebSocketClientSession session)
    {
        if (_clients.TryRemove(session.Id, out _))
        {
            ClientDisconnected?.Invoke(session);
            session.Dispose();
        }
    }

    bool ValidateUpgradeAndToken(string requestHead, out string? secKey)
    {
        secKey = null;
        string[] lines = requestHead.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return false;

        // Parse request line: GET /?token=... HTTP/1.1
        string[] parts = lines[0].Split(' ');
        if (parts.Length < 2 || !string.Equals(parts[0], "GET", StringComparison.OrdinalIgnoreCase)) return false;
        string pathAndQuery = parts[1];
        string? suppliedToken = ExtractQueryParam(pathAndQuery, "token");
        if (suppliedToken is null || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(suppliedToken),
            Encoding.UTF8.GetBytes(Token)))
        {
            return false;
        }

        bool hasUpgradeWebsocket = false;
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            string name = lines[i].Substring(0, colon).Trim();
            string value = lines[i].Substring(colon + 1).Trim();
            if (string.Equals(name, "Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
            {
                secKey = value;
            }
            else if (string.Equals(name, "Upgrade", StringComparison.OrdinalIgnoreCase)
                && string.Equals(value, "websocket", StringComparison.OrdinalIgnoreCase))
            {
                hasUpgradeWebsocket = true;
            }
        }

        return hasUpgradeWebsocket && !string.IsNullOrEmpty(secKey);
    }

    static async Task<string?> ReadHttpRequestHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        using var headerTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerTimeoutCts.CancelAfter(5000);
        var buffer = new byte[8192];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), headerTimeoutCts.Token).ConfigureAwait(false);
            if (read <= 0) return null;
            total += read;
            if (total >= 4)
            {
                string current = Encoding.ASCII.GetString(buffer, 0, total);
                int end = current.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end >= 0) return current.Substring(0, end);
            }
        }
        return null;
    }

    static string? ExtractQueryParam(string pathAndQuery, string key)
    {
        int q = pathAndQuery.IndexOf('?');
        if (q < 0) return null;
        string query = pathAndQuery.Substring(q + 1);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string k = pair.Substring(0, eq);
            if (string.Equals(k, key, StringComparison.Ordinal))
                return Uri.UnescapeDataString(pair.Substring(eq + 1));
        }
        return null;
    }

    static string ComputeAcceptKey(string secKey)
    {
        byte[] hash = SHA1.HashData(Encoding.ASCII.GetBytes(secKey + WsGuid));
        return Convert.ToBase64String(hash);
    }

    static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[24];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public void Dispose()
    {
        Stop();
    }
}
