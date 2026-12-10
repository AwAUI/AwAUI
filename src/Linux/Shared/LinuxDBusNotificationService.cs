using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Linux.Shared;

/// <summary>
/// Linux 共享系统通知实现：通过纯 C# D-Bus 调用 <c>org.freedesktop.Notifications</c>
/// （X11 / Wayland / GTK 共用；支持自定义图标 <c>image-data</c>、操作按钮、原位更新、撤回与点击/关闭信号回调）。
/// </summary>
internal sealed class LinuxDBusNotificationService : NotificationService, IDisposable
{
    public const string ServiceName = "org.freedesktop.Notifications";
    public const string ObjectPath = "/org/freedesktop/Notifications";
    public const string InterfaceName = "org.freedesktop.Notifications";
    const string MatchRule = "type='signal',interface='org.freedesktop.Notifications'";

    readonly IDispatcher? _dispatcher;
    readonly string _appName;
    readonly bool _connectToBus;
    readonly object _gate = new();
    readonly Dictionary<string, uint> _idToServer = new(StringComparer.Ordinal);
    readonly Dictionary<uint, NotificationEntry> _serverToEntry = new();
    LinuxDBusClient? _bus;
    bool _disposed;

    sealed class NotificationEntry
    {
        public NotificationEntry(string id, string? payload)
        {
            Id = id;
            Payload = payload;
        }

        public string Id { get; }
        public string? Payload { get; }
    }

    public LinuxDBusNotificationService(IDispatcher? dispatcher, string? appName = null, bool connectToBus = true)
    {
        _dispatcher = dispatcher;
        _appName = string.IsNullOrWhiteSpace(appName) ? ResolveDefaultAppName() : appName!;
        _connectToBus = connectToBus;
    }

    public override NotificationCapabilities Capabilities =>
        NotificationCapabilities.Actions |
        NotificationCapabilities.Icon |
        NotificationCapabilities.Silent |
        NotificationCapabilities.UpdateById |
        NotificationCapabilities.CloseById;

    public override Task<NotificationPermission> GetPermissionAsync()
    {
        if (!_connectToBus) return Task.FromResult(NotificationPermission.Granted);
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return Task.FromResult(NotificationPermission.Unsupported);
        var bus = EnsureConnected();
        return Task.FromResult(bus is not null ? NotificationPermission.Granted : NotificationPermission.Unsupported);
    }

    public override Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return Task.FromResult<string?>(null);

        var bus = EnsureConnected();
        if (bus is null) return Task.FromResult<string?>(null);

        uint replacesId = 0;
        if (!string.IsNullOrWhiteSpace(request.Id))
        {
            lock (_gate)
                _idToServer.TryGetValue(request.Id!, out replacesId);
        }

        var args = BuildNotifyArguments(_appName, replacesId, request);
        try
        {
            var reply = bus.Call(ServiceName, ObjectPath, InterfaceName, "Notify", args);
            if (reply.Type != LinuxDBusMessageType.MethodReturn || reply.Body.Count == 0)
                return Task.FromResult<string?>(null);

            uint serverId = reply.Body[0].AsUInt32();
            if (serverId == 0) return Task.FromResult<string?>(null);

            string logicalId = string.IsNullOrWhiteSpace(request.Id)
                ? serverId.ToString(CultureInfo.InvariantCulture)
                : request.Id!;

            lock (_gate)
            {
                if (_idToServer.TryGetValue(logicalId, out uint prevServer) && prevServer != serverId)
                    _serverToEntry.Remove(prevServer);
                _idToServer[logicalId] = serverId;
                _serverToEntry[serverId] = new NotificationEntry(logicalId, request.Payload);
            }

            return Task.FromResult<string?>(logicalId);
        }
        catch
        {
            return Task.FromResult<string?>(null);
        }
    }

    public override Task CloseAsync(string notificationId)
    {
        if (_disposed || string.IsNullOrEmpty(notificationId)) return Task.CompletedTask;
        uint serverId;
        lock (_gate)
        {
            if (!_idToServer.TryGetValue(notificationId, out serverId))
                return Task.CompletedTask;
        }

        var bus = _bus;
        if (bus is not null && !bus.IsClosed)
        {
            try
            {
                bus.SendCallNoReply(ServiceName, ObjectPath, InterfaceName, "CloseNotification",
                    LinuxDBusValue.UInt32(serverId));
            }
            catch
            {
            }
        }
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        if (_disposed) return Task.CompletedTask;
        uint[] ids;
        lock (_gate)
        {
            if (_serverToEntry.Count == 0) return Task.CompletedTask;
            ids = new uint[_serverToEntry.Count];
            int idx = 0;
            foreach (uint k in _serverToEntry.Keys) ids[idx++] = k;
        }

        var bus = _bus;
        if (bus is not null && !bus.IsClosed)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                try
                {
                    bus.SendCallNoReply(ServiceName, ObjectPath, InterfaceName, "CloseNotification",
                        LinuxDBusValue.UInt32(ids[i]));
                }
                catch
                {
                }
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>纯逻辑构造 <c>org.freedesktop.Notifications.Notify</c> 的 8 个 D-Bus 参数。</summary>
    internal static LinuxDBusValue[] BuildNotifyArguments(string appName, uint replacesId, NotificationRequest request)
    {
        string body = string.IsNullOrWhiteSpace(request.Subtitle)
            ? (request.Body ?? "")
            : (string.IsNullOrEmpty(request.Body) ? request.Subtitle! : request.Subtitle + "\n" + request.Body);

        // actions: 成对 [key, label]；加入 "default" 使点击通知主体也触发 ActionInvoked
        var actionValues = new List<LinuxDBusValue>(2 + request.Actions.Count * 2)
        {
            LinuxDBusValue.String("default"),
            LinuxDBusValue.String("Open"),
        };
        for (int i = 0; i < request.Actions.Count; i++)
        {
            var act = request.Actions[i];
            actionValues.Add(LinuxDBusValue.String(act.Id));
            actionValues.Add(LinuxDBusValue.String(act.Title));
        }

        var hints = new List<LinuxDBusValue>
        {
            LinuxDBusValue.DictEntry(
                LinuxDBusValue.String("urgency"),
                LinuxDBusValue.Variant(LinuxDBusValue.Byte(MapUrgency(request.Urgency)))),
        };

        if (request.Silent)
        {
            hints.Add(LinuxDBusValue.DictEntry(
                LinuxDBusValue.String("suppress-sound"),
                LinuxDBusValue.Variant(LinuxDBusValue.Boolean(true))));
        }

        if (request.Icon is { IsDisposed: false, Width: > 0, Height: > 0 } bmp)
        {
            hints.Add(LinuxDBusValue.DictEntry(
                LinuxDBusValue.String("image-data"),
                LinuxDBusValue.Variant(BuildImageDataHint(bmp))));
        }

        int expireMs = request.Expiration.HasValue
            ? Math.Max(0, (int)Math.Min(int.MaxValue, request.Expiration.Value.TotalMilliseconds))
            : -1;

        return new[]
        {
            LinuxDBusValue.String(appName),
            LinuxDBusValue.UInt32(replacesId),
            LinuxDBusValue.String(""),
            LinuxDBusValue.String(request.Title ?? ""),
            LinuxDBusValue.String(body),
            LinuxDBusValue.Array("s", actionValues),
            LinuxDBusValue.Array("{sv}", hints),
            LinuxDBusValue.Int32(expireMs),
        };
    }

    /// <summary>按 freedesktop 规范把位图编码为 <c>(iiibiiay)</c> image-data 结构（非预乘 RGBA）。</summary>
    internal static LinuxDBusValue BuildImageDataHint(Bitmap bitmap)
    {
        byte[] rgba = bitmap.ToRgbaUnpremultiplied();
        return LinuxDBusValue.Struct(
            LinuxDBusValue.Int32(bitmap.Width),
            LinuxDBusValue.Int32(bitmap.Height),
            LinuxDBusValue.Int32(bitmap.Width * 4),
            LinuxDBusValue.Boolean(true),
            LinuxDBusValue.Int32(8),
            LinuxDBusValue.Int32(4),
            LinuxDBusValue.ByteArray(rgba));
    }

    internal static byte MapUrgency(NotificationUrgency urgency) => urgency switch
    {
        NotificationUrgency.Low => 0,
        NotificationUrgency.Critical => 2,
        _ => 1,
    };

    internal static NotificationDismissReason MapDismissReason(uint reason) => reason switch
    {
        1 => NotificationDismissReason.Expired,
        2 => NotificationDismissReason.User,
        3 => NotificationDismissReason.Programmatic,
        _ => NotificationDismissReason.Unknown,
    };

    internal void RegisterTrackedForTest(string logicalId, uint serverId, string? payload = null)
    {
        lock (_gate)
        {
            _idToServer[logicalId] = serverId;
            _serverToEntry[serverId] = new NotificationEntry(logicalId, payload);
        }
    }

    /// <summary>处理来自会话总线的 <c>ActionInvoked</c> 与 <c>NotificationClosed</c> 信号（可离线单测）。</summary>
    internal bool HandleSignal(LinuxDBusMessage signal)
    {
        if (_disposed || signal.Type != LinuxDBusMessageType.Signal) return false;
        if (!string.Equals(signal.Interface, InterfaceName, StringComparison.Ordinal)) return false;

        if (string.Equals(signal.Member, "ActionInvoked", StringComparison.Ordinal) && signal.Body.Count >= 2)
        {
            uint serverId = signal.Body[0].AsUInt32();
            string actionKey = signal.Body[1].AsString();
            NotificationEntry? entry;
            lock (_gate)
                _serverToEntry.TryGetValue(serverId, out entry);
            if (entry is null) return false;

            string? actionId = string.Equals(actionKey, "default", StringComparison.Ordinal) ? null : actionKey;
            var args = new NotificationActivatedEventArgs(entry.Id, actionId, entry.Payload);
            PostToUi(() => OnActivated(args));
            return true;
        }

        if (string.Equals(signal.Member, "NotificationClosed", StringComparison.Ordinal) && signal.Body.Count >= 2)
        {
            uint serverId = signal.Body[0].AsUInt32();
            uint reason = signal.Body[1].AsUInt32();
            NotificationEntry? entry;
            lock (_gate)
            {
                if (_serverToEntry.TryGetValue(serverId, out entry))
                {
                    _serverToEntry.Remove(serverId);
                    if (_idToServer.TryGetValue(entry.Id, out uint mapped) && mapped == serverId)
                        _idToServer.Remove(entry.Id);
                }
            }
            if (entry is null) return false;

            var args = new NotificationDismissedEventArgs(entry.Id, MapDismissReason(reason));
            PostToUi(() => OnDismissed(args));
            return true;
        }

        return false;
    }

    LinuxDBusClient? EnsureConnected()
    {
        if (!_connectToBus || _disposed || !RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return null;

        lock (_gate)
        {
            if (_bus is not null && !_bus.IsClosed) return _bus;
            _bus?.Dispose();
            _bus = null;
        }

        var client = LinuxDBusTransport.TryConnectSessionBus();
        if (client is null) return null;
        try
        {
            client.StartReader(msg => HandleSignal(msg));
            client.AddMatch(MatchRule);
            lock (_gate)
            {
                if (_disposed) { client.Dispose(); return null; }
                _bus = client;
            }
            return client;
        }
        catch
        {
            client.Dispose();
            return null;
        }
    }

    void PostToUi(Action action)
    {
        if (_disposed) return;
        if (_dispatcher is null || _dispatcher.CheckAccess()) action();
        else _dispatcher.Post(() => { if (!_disposed) action(); });
    }

    static string ResolveDefaultAppName()
    {
        try
        {
            string? name = AppDomain.CurrentDomain.FriendlyName;
            return string.IsNullOrWhiteSpace(name) ? "AwAUI" : name;
        }
        catch
        {
            return "AwAUI";
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LinuxDBusClient? bus;
        lock (_gate)
        {
            bus = _bus;
            _bus = null;
            _idToServer.Clear();
            _serverToEntry.Clear();
        }
        try { bus?.Dispose(); } catch { }
    }
}
