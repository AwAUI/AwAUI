using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Browser.Interop;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>Browser Web Notification 权限与负载编解码纯逻辑（跨平台可单测）。</summary>
internal static class BrowserNotificationCodec
{
    public static NotificationPermission ParsePermission(string? state) => state switch
    {
        "granted" => NotificationPermission.Granted,
        "denied" => NotificationPermission.Denied,
        "default" => NotificationPermission.NotDetermined,
        _ => NotificationPermission.Unsupported,
    };

    public static string NormalizeId(string? requestedId, ref int sequence) =>
        string.IsNullOrWhiteSpace(requestedId)
            ? "awaui-web-notif-" + Interlocked.Increment(ref sequence).ToString(CultureInfo.InvariantCulture)
            : requestedId!;

    public static string FormatBody(NotificationRequest request) =>
        string.IsNullOrWhiteSpace(request.Subtitle)
            ? (request.Body ?? string.Empty)
            : (string.IsNullOrEmpty(request.Body) ? request.Subtitle! : request.Subtitle + "\n" + request.Body);
}

/// <summary>
/// 浏览器端系统通知服务：封装 Web <c>Notification</c> API（需要安全上下文 HTTPS 与用户手势授权）。
/// 支持标题、正文、静默、按 tag 原位更新、关闭、图标（离屏 Canvas Data URL）以及点击/关闭回调。
/// </summary>
public sealed class BrowserNotificationService : NotificationService
{
    readonly Dictionary<string, string?> _payloads = new(StringComparer.Ordinal);
    int _nextId;

    public override NotificationCapabilities Capabilities =>
        NotificationCapabilities.Icon |
        NotificationCapabilities.Silent |
        NotificationCapabilities.UpdateById |
        NotificationCapabilities.CloseById |
        NotificationCapabilities.PermissionRequest;

    public override Task<NotificationPermission> GetPermissionAsync()
    {
        string? raw = BrowserInterop.NotificationGetPermission();
        return Task.FromResult(BrowserNotificationCodec.ParsePermission(raw));
    }

    public override async Task<NotificationPermission> RequestPermissionAsync()
    {
        string? raw = await BrowserInterop.NotificationRequestPermission().ConfigureAwait(true);
        return BrowserNotificationCodec.ParsePermission(raw);
    }

    public override unsafe Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();

        string id = BrowserNotificationCodec.NormalizeId(request.Id, ref _nextId);
        string body = BrowserNotificationCodec.FormatBody(request);

        int iconWidth = 0, iconHeight = 0, iconAddress = 0, iconLength = 0;
        byte[]? rgba = null;
        if (request.Icon is { IsDisposed: false, Width: > 0, Height: > 0 } bmp)
        {
            rgba = bmp.ToRgbaUnpremultiplied();
            iconWidth = bmp.Width;
            iconHeight = bmp.Height;
            iconLength = rgba.Length;
        }

        bool shown;
        if (rgba is not null)
        {
            fixed (byte* p = rgba)
            {
                iconAddress = (int)(nint)p;
                shown = BrowserInterop.NotificationShow(id, request.Title ?? string.Empty, body, request.Silent,
                    iconWidth, iconHeight, iconAddress, iconLength);
            }
        }
        else
        {
            shown = BrowserInterop.NotificationShow(id, request.Title ?? string.Empty, body, request.Silent,
                0, 0, 0, 0);
        }

        if (!shown) return Task.FromResult<string?>(null);
        _payloads[id] = request.Payload;
        return Task.FromResult<string?>(id);
    }

    public override Task CloseAsync(string notificationId)
    {
        if (string.IsNullOrEmpty(notificationId)) return Task.CompletedTask;
        _payloads.Remove(notificationId);
        BrowserInterop.NotificationClose(notificationId);
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        _payloads.Clear();
        BrowserInterop.NotificationClearAll();
        return Task.CompletedTask;
    }

    internal void HandleActivated(string notificationId)
    {
        _payloads.TryGetValue(notificationId, out string? payload);
        OnActivated(new NotificationActivatedEventArgs(notificationId, null, payload));
    }

    internal void HandleClosed(string notificationId)
    {
        _payloads.Remove(notificationId);
        OnDismissed(new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.User));
    }
}
