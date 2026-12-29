using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Diagnostics.Client;
using AwAUI.Diagnostics.Transport;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.DevTools;

/// <summary>
/// 远程独立 DevTools 会话入口（design/06 ④「远程」形态）：连接到目标应用的 WebSocket DevTools URL，
/// 并驱动一个独立的 <see cref="DevToolsPanel"/>。支持断线自动指数退避重连与手动 <see cref="ReconnectAsync"/>。
/// </summary>
public sealed class RemoteDevToolsSession : IDisposable
{
    readonly WebSocketClientTransportOptions? _transportOptions;
    readonly PlatformBackend _platform;
    readonly object _reconnectGate = new();
    volatile WebSocketClientTransport _transport;
    CancellationTokenSource? _reconnectCts;
    long _reconnectGeneration;
    bool _reconnecting;
    volatile bool _disposed;

    RemoteDevToolsSession(
        Uri endpoint,
        WebSocketClientTransport transport,
        WebSocketClientTransportOptions? transportOptions,
        PlatformBackend platform,
        DevToolsPanel panel)
    {
        Endpoint = endpoint;
        _transport = transport;
        _transportOptions = transportOptions;
        _platform = platform;
        Panel = panel;
        Panel.ReconnectRequested = () => _ = ReconnectAsync();
        Panel.Client.Disconnected += OnClientDisconnected;
        if (!transport.IsConnected) OnClientDisconnected();
    }

    /// <summary>连接的 WebSocket 端点。</summary>
    public Uri Endpoint { get; }

    /// <summary>底层 WebSocket 客户端传输（重连后自动更新为新连接）。</summary>
    public WebSocketClientTransport Transport => _transport;

    /// <summary>被驱动的 DevTools 面板。</summary>
    public DevToolsPanel Panel { get; }

    /// <summary>面板的协议客户端。</summary>
    public DevToolsClient Client => Panel.Client;

    /// <summary>面板窗口是否已打开。</summary>
    public bool IsOpen => Panel.IsOpen;

    /// <summary>断线后是否自动以指数退避尝试重连（默认开启）。</summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>自动重连的初始等待间隔（默认 500ms）。</summary>
    public TimeSpan InitialReconnectDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>自动重连的最大等待间隔（默认 5s）。</summary>
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>远程重连成功后触发（在 UI 线程上）。</summary>
    public event Action<RemoteDevToolsSession>? Reconnected;

    /// <summary>连接到 <paramref name="url"/>（如 <c>ws://127.0.0.1:9230/devtools</c>）并创建 <see cref="DevToolsPanel"/>。</summary>
    public static Task<RemoteDevToolsSession> ConnectAsync(
        string url,
        PlatformBackend platform,
        RenderBackend backend,
        TextEngine textEngine,
        DevToolsPanelOptions? panelOptions = null,
        WebSocketClientTransportOptions? transportOptions = null,
        bool openPanel = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("WebSocket URL cannot be empty.", nameof(url));
        return ConnectAsync(new Uri(url), platform, backend, textEngine, panelOptions, transportOptions, openPanel, cancellationToken);
    }

    /// <summary>连接到 <paramref name="endpoint"/> 并创建 <see cref="DevToolsPanel"/>。</summary>
    public static async Task<RemoteDevToolsSession> ConnectAsync(
        Uri endpoint,
        PlatformBackend platform,
        RenderBackend backend,
        TextEngine textEngine,
        DevToolsPanelOptions? panelOptions = null,
        WebSocketClientTransportOptions? transportOptions = null,
        bool openPanel = false,
        CancellationToken cancellationToken = default)
    {
        if (endpoint is null) throw new ArgumentNullException(nameof(endpoint));
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        if (backend is null) throw new ArgumentNullException(nameof(backend));
        if (textEngine is null) throw new ArgumentNullException(nameof(textEngine));

        var transport = await WebSocketClientTransport.ConnectAsync(endpoint, transportOptions, cancellationToken).ConfigureAwait(false);
        DevToolsPanel? panel = null;
        try
        {
            panel = DevToolsPanel.Connect(transport, platform, backend, textEngine, panelOptions);
            var session = new RemoteDevToolsSession(endpoint, transport, transportOptions, platform, panel);
            if (openPanel)
            {
                if (platform.Dispatcher.CheckAccess()) session.Open();
                else platform.Dispatcher.Post(session.Open);
            }
            return session;
        }
        catch
        {
            if (panel is not null) panel.Dispose();
            else transport.Dispose();
            throw;
        }
    }

    /// <summary>立即尝试重新连接到 <see cref="Endpoint"/>，成功后复用现有面板窗口并重新握手。</summary>
    public async Task<bool> ReconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return false;
        long gen;
        CancellationTokenSource linked;
        lock (_reconnectGate)
        {
            if (_disposed) return false;
            if (Client.IsConnected) return true;
            _reconnectCts?.Cancel();
            _reconnectCts?.Dispose();
            gen = ++_reconnectGeneration;
            _reconnecting = true;
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _reconnectCts = linked;
        }

        NotifyModelReconnecting(true, "Reconnecting…");
        try
        {
            var next = await WebSocketClientTransport.ConnectAsync(Endpoint, _transportOptions, linked.Token).ConfigureAwait(false);
            if (_disposed || linked.IsCancellationRequested || !TryInstallTransport(next, gen))
            {
                next.Dispose();
                return false;
            }
            _platform.Dispatcher.Post(() =>
            {
                if (!_disposed) Reconnected?.Invoke(this);
            });
            return true;
        }
        catch (Exception)
        {
            bool isLatest;
            lock (_reconnectGate)
            {
                isLatest = _reconnectGeneration == gen;
                if (isLatest) _reconnecting = false;
            }
            if (isLatest && !_disposed && !Client.IsConnected)
                NotifyModelReconnecting(false, "Disconnected");
            return false;
        }
    }

    bool TryInstallTransport(WebSocketClientTransport next, long gen)
    {
        lock (_reconnectGate)
        {
            if (_disposed || _reconnectGeneration != gen) return false;
            _reconnecting = false;
        }
        try
        {
            var old = Client.ReplaceTransport(next);
            _transport = next;
            old.Dispose();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    void OnClientDisconnected()
    {
        if (_disposed || !AutoReconnect) return;
        CancellationTokenSource cts;
        long gen;
        lock (_reconnectGate)
        {
            if (_disposed || _reconnecting) return;
            _reconnecting = true;
            gen = ++_reconnectGeneration;
            _reconnectCts?.Cancel();
            _reconnectCts?.Dispose();
            cts = new CancellationTokenSource();
            _reconnectCts = cts;
        }
        _ = RunAutoReconnectLoopAsync(cts.Token, gen);
    }

    async Task RunAutoReconnectLoopAsync(CancellationToken ct, long gen)
    {
        var delay = InitialReconnectDelay > TimeSpan.Zero ? InitialReconnectDelay : TimeSpan.FromMilliseconds(500);
        var maxDelay = MaxReconnectDelay >= delay ? MaxReconnectDelay : delay;
        try
        {
            while (!ct.IsCancellationRequested && !_disposed && AutoReconnect && !Client.IsConnected)
            {
                NotifyModelReconnecting(true, "Reconnecting…");
                await Task.Delay(delay, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _disposed || !AutoReconnect || Client.IsConnected) break;

                try
                {
                    var next = await WebSocketClientTransport.ConnectAsync(Endpoint, _transportOptions, ct).ConfigureAwait(false);
                    if (_disposed || ct.IsCancellationRequested || !TryInstallTransport(next, gen))
                    {
                        next.Dispose();
                        break;
                    }
                    _platform.Dispatcher.Post(() =>
                    {
                        if (!_disposed) Reconnected?.Invoke(this);
                    });
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception)
                {
                    var doubled = TimeSpan.FromMilliseconds(delay.TotalMilliseconds * 2);
                    delay = doubled <= maxDelay ? doubled : maxDelay;
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            bool isLatest;
            lock (_reconnectGate)
            {
                isLatest = _reconnectGeneration == gen;
                if (isLatest) _reconnecting = false;
            }
            if (isLatest && !_disposed && !Client.IsConnected)
                NotifyModelReconnecting(false, "Disconnected");
        }
    }

    void NotifyModelReconnecting(bool reconnecting, string status)
    {
        if (_disposed) return;
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed) Panel.Model?.SetReconnecting(reconnecting, status);
        });
    }

    void CancelAutoReconnectLoop()
    {
        lock (_reconnectGate)
        {
            _reconnectGeneration++;
            _reconnectCts?.Cancel();
            _reconnectCts?.Dispose();
            _reconnectCts = null;
            _reconnecting = false;
        }
    }

    /// <summary>打开 DevTools 面板窗口（必须在 UI 线程上调用）。</summary>
    public void Open()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(RemoteDevToolsSession));
        Panel.Open();
    }

    /// <summary>关闭 DevTools 面板窗口（保留 WebSocket 连接）。</summary>
    public void Close()
    {
        if (_disposed) return;
        Panel.Close();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelAutoReconnectLoop();
        Panel.Client.Disconnected -= OnClientDisconnected;
        Panel.Dispose();
    }
}
