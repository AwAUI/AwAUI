using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Transport;

/// <summary>
/// 支持多客户端并发连接的 WebSocket DevTools 服务端（基于同一个 <see cref="TcpListener"/> 与 <see cref="DevToolsAgent"/>）。
/// <para>
/// 每条通过握手的客户端连接拥有独立的 <see cref="DevToolsTransport"/> 与 <see cref="DevToolsSession"/>，彼此的配对状态、
/// 启用域与树镜像完全隔离，使远程热重载客户端（LSP）、远程 DevTools 面板与 <c>awaui debug mcp --remote</c>
/// 可以同时连接到同一个 <c>UseRemoteDevTools()</c> 端口而不互相 503 阻塞。
/// </para>
/// </summary>
public sealed class WebSocketDevToolsServer : IDisposable
{
    readonly DevToolsAgent _agent;
    readonly WebSocketServerOptions _options;
    readonly int _maxConnections;
    readonly object _gate = new();
    readonly List<PeerSlot> _peers = new();
    TcpListener? _listener;
    int _pendingHandshakes;
    int _reservedSlots;
    bool _stopped;

    sealed class PeerSlot
    {
        public PeerSlot(WebSocketConnection connection, PeerTransport transport, DevToolsSession session)
        {
            Connection = connection;
            Transport = transport;
            Session = session;
        }
        public readonly WebSocketConnection Connection;
        public readonly PeerTransport Transport;
        public readonly DevToolsSession Session;
    }

    sealed class PeerTransport : DevToolsTransport
    {
        readonly WebSocketConnection _connection;
        readonly bool _acceptsRemote;
        int _connected = 1;

        public PeerTransport(WebSocketConnection connection, bool acceptsRemote)
        {
            _connection = connection;
            _acceptsRemote = acceptsRemote;
        }

        public override bool IsConnected => Volatile.Read(ref _connected) != 0;
        public override bool SupportsBlobs => true;
        public override bool AcceptsRemoteConnections => _acceptsRemote;

        internal void DeliverText(byte[] data) => OnReceived(data);
        internal void DeliverBinary(byte[] data) => OnBlobReceived(data);

        internal void MarkDisconnected()
        {
            if (Interlocked.Exchange(ref _connected, 0) != 0)
                OnDisconnected();
        }

        public override Task SendAsync(ReadOnlyMemory<byte> message) =>
            IsConnected ? _connection.EnqueueAsync(WebSocketConnection.OpText, message) : Task.CompletedTask;

        public override Task SendBlobAsync(ReadOnlyMemory<byte> data) =>
            IsConnected ? _connection.EnqueueAsync(WebSocketConnection.OpBinary, data) : Task.CompletedTask;

        public override Task SendWithBlobsAsync(ReadOnlyMemory<byte> message, IReadOnlyList<ReadOnlyMemory<byte>> blobs)
        {
            if (blobs is null) throw new ArgumentNullException(nameof(blobs));
            return IsConnected ? _connection.EnqueueAsync(WebSocketConnection.OpText, message, blobs) : Task.CompletedTask;
        }

        public override Task DisconnectAsync(string reason) =>
            _connection.CloseAsync(1008, reason);

        protected override void Dispose(bool disposing)
        {
            if (!disposing) return;
            MarkDisconnected();
            _connection.Abort();
        }
    }

    public WebSocketDevToolsServer(DevToolsAgent agent, WebSocketServerOptions? options = null, int maxConnections = 8)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _options = options ?? new WebSocketServerOptions();
        if (_options.MaxMessageSize <= 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxMessageSize must be positive.");
        if (_options.MaxHandshakeSize <= 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxHandshakeSize must be positive.");
        if (_options.MaxSendQueueBytes <= 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxSendQueueBytes must be positive.");
        if (maxConnections <= 0) throw new ArgumentOutOfRangeException(nameof(maxConnections), "MaxConnections must be positive.");
        if (!IPAddress.IsLoopback(_options.Address) && _agent.Options.PairingToken is null)
            throw new InvalidOperationException("A transport that accepts remote connections requires DevToolsAgentOptions.PairingToken to be set.");
        _maxConnections = maxConnections;
    }

    public WebSocketServerOptions Options => _options;

    /// <summary>实际监听的终结点（<see cref="Start"/> 之后可用）。</summary>
    public IPEndPoint? LocalEndPoint { get; private set; }

    /// <summary>当前已连接的客户端数量。</summary>
    public int ConnectionCount { get { lock (_gate) return _peers.Count; } }

    /// <summary>开始监听。立即返回；接受连接在后台异步进行。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_stopped) throw new ObjectDisposedException(nameof(WebSocketDevToolsServer));
            if (_listener != null) throw new InvalidOperationException("The server is already started.");
            var listener = new TcpListener(_options.Address, _options.Port);
            listener.Start();
            _listener = listener;
            LocalEndPoint = (IPEndPoint)listener.LocalEndpoint;
        }
        _ = AcceptLoopAsync();
    }

    async Task AcceptLoopAsync()
    {
        while (true)
        {
            TcpListener? listener;
            lock (_gate) listener = _stopped ? null : _listener;
            if (listener is null) return;
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { return; }
            catch (InvalidOperationException) { return; }
            catch (SocketException)
            {
                lock (_gate) if (_stopped) return;
                continue;
            }
            _ = HandleClientAsync(client);
        }
    }

    async Task HandleClientAsync(TcpClient client)
    {
        int maxPending = Math.Max(1, _options.MaxPendingHandshakes);
        if (Interlocked.Increment(ref _pendingHandshakes) > maxPending)
        {
            Interlocked.Decrement(ref _pendingHandshakes);
            try { client.Close(); }
            catch (Exception) { }
            return;
        }

        WebSocketConnection conn;
        try
        {
            client.NoDelay = true;
            conn = new WebSocketConnection(client, _options);
        }
        catch (Exception)
        {
            Interlocked.Decrement(ref _pendingHandshakes);
            client.Close();
            return;
        }

        bool reserved = false;
        bool accepted = false;
        try
        {
            accepted = await conn.HandshakeAsync(result =>
            {
                if (result is not WebSocketHandshake.AcceptedResult) return result;
                lock (_gate)
                {
                    if (_stopped) return new WebSocketHandshake.RejectedResult(503, "Server is stopping");
                    if (_peers.Count + _reservedSlots >= _maxConnections)
                        return new WebSocketHandshake.RejectedResult(503, "Too many DevTools clients connected");
                    _reservedSlots++;
                    reserved = true;
                }
                return result;
            }).ConfigureAwait(false);
        }
        catch (Exception) { }
        finally
        {
            Interlocked.Decrement(ref _pendingHandshakes);
        }

        if (!accepted)
        {
            if (reserved) lock (_gate) _reservedSlots--;
            conn.Abort();
            return;
        }

        var transport = new PeerTransport(conn, !IPAddress.IsLoopback(_options.Address));
        conn.TextReceived = transport.DeliverText;
        conn.BinaryReceived = transport.DeliverBinary;

        DevToolsSession? session = null;
        PeerSlot? slot = null;
        try
        {
            session = _agent.Attach(transport);
            slot = new PeerSlot(conn, transport, session);
            lock (_gate)
            {
                if (reserved)
                {
                    _reservedSlots--;
                    reserved = false;
                }
                if (_stopped)
                {
                    _agent.Detach(session);
                    conn.Abort();
                    return;
                }
                _peers.Add(slot);
            }
            await conn.RunAsync().ConfigureAwait(false);
        }
        catch (Exception) { }
        finally
        {
            if (reserved) lock (_gate) _reservedSlots--;
            if (slot is not null) lock (_gate) _peers.Remove(slot);
            transport.MarkDisconnected();
            if (session is not null)
            {
                try { _agent.Detach(session); }
                catch (Exception) { }
            }
            conn.Abort();
        }
    }

    /// <summary>停止监听并以 1001（Going Away）关闭所有活跃连接。</summary>
    public async Task StopAsync()
    {
        TcpListener? listener;
        PeerSlot[] peers;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            listener = _listener;
            peers = _peers.ToArray();
        }
        try { listener?.Stop(); }
        catch (Exception) { }
        if (peers.Length > 0)
        {
            var tasks = new Task[peers.Length];
            for (int i = 0; i < peers.Length; i++)
                tasks[i] = ClosePeerAsync(peers[i]);
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
    }

    static async Task ClosePeerAsync(PeerSlot peer)
    {
        try
        {
            await peer.Connection.CloseAsync(1001, "Server stopping").ConfigureAwait(false);
            await peer.Connection.Finished.ConfigureAwait(false);
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        TcpListener? listener;
        PeerSlot[] peers;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            listener = _listener;
            peers = _peers.ToArray();
            _peers.Clear();
        }
        try { listener?.Stop(); }
        catch (Exception) { }
        foreach (var peer in peers)
        {
            peer.Transport.MarkDisconnected();
            try { _agent.Detach(peer.Session); }
            catch (Exception) { }
            peer.Connection.Abort();
        }
    }
}
