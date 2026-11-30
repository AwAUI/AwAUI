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
/// 并驱动一个独立的 <see cref="DevToolsPanel"/>。
/// </summary>
public sealed class RemoteDevToolsSession : IDisposable
{
    bool _disposed;

    RemoteDevToolsSession(Uri endpoint, WebSocketClientTransport transport, DevToolsPanel panel)
    {
        Endpoint = endpoint;
        Transport = transport;
        Panel = panel;
    }

    /// <summary>连接的 WebSocket 端点。</summary>
    public Uri Endpoint { get; }

    /// <summary>底层 WebSocket 客户端传输。</summary>
    public WebSocketClientTransport Transport { get; }

    /// <summary>被驱动的 DevTools 面板。</summary>
    public DevToolsPanel Panel { get; }

    /// <summary>面板的协议客户端。</summary>
    public DevToolsClient Client => Panel.Client;

    /// <summary>面板窗口是否已打开。</summary>
    public bool IsOpen => Panel.IsOpen;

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
            var session = new RemoteDevToolsSession(endpoint, transport, panel);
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
        Panel.Dispose();
    }
}
