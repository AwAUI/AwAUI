using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS 系统通知服务：经 <see cref="OhosHostBridge"/> → C++ NAPI → ArkTS <c>@ohos.notificationManager</c>。
/// <para>
/// 字符串通知 ID 映射为稳定的数值 <c>NotificationRequest.id</c>（相同字符串 ID 原地更新）；
/// 用户点击 / 操作按钮 / 删除事件由宿主经 <c>awaui_ohos_notification_activated</c> /
/// <c>awaui_ohos_notification_dismissed</c> 导出函数回传，在主线程触发事件。
/// </para>
/// </summary>
public sealed class OhosNotificationService : NotificationService, IDisposable
{
    /// <summary>ArkTS <c>actionButtons</c> 上限。</summary>
    public const int MaxActions = 3;

    readonly OhosHostBridge _hostBridge;
    readonly OhosDispatcher _dispatcher;
    readonly object _gate = new();
    readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<int, string> _byNativeId = new();
    int _nextNativeId;
    int _nextGeneratedId;
    bool _disposed;

    internal OhosNotificationService(OhosHostBridge hostBridge, OhosDispatcher dispatcher)
    {
        _hostBridge = hostBridge ?? throw new ArgumentNullException(nameof(hostBridge));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override NotificationCapabilities Capabilities =>
        NotificationCapabilities.Actions
        | NotificationCapabilities.Icon
        | NotificationCapabilities.Subtitle
        | NotificationCapabilities.Silent
        | NotificationCapabilities.UpdateById
        | NotificationCapabilities.CloseById
        | NotificationCapabilities.PermissionRequest;

    public override Task<NotificationPermission> GetPermissionAsync() => _hostBridge.GetNotificationPermissionAsync();

    public override Task<NotificationPermission> RequestPermissionAsync() => _hostBridge.RequestNotificationPermissionAsync();

    public override async Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return null;
        if (await _hostBridge.GetNotificationPermissionAsync().ConfigureAwait(false) != NotificationPermission.Granted)
            return null;

        string id;
        int nativeId;
        lock (_gate)
        {
            id = string.IsNullOrEmpty(request.Id)
                ? "awaui-" + (++_nextGeneratedId).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : request.Id!;
            if (_byId.TryGetValue(id, out var existing))
            {
                nativeId = existing.NativeId;
            }
            else
            {
                nativeId = AllocateNativeId();
                _byNativeId[nativeId] = id;
            }
            _byId[id] = new Entry(nativeId, request.Payload);
        }

        var actions = new List<NotificationAction>(Math.Min(request.Actions.Count, MaxActions));
        for (int i = 0; i < request.Actions.Count && i < MaxActions; i++)
            actions.Add(request.Actions[i]);

        var payload = new OhosNotificationPayload(nativeId, id)
        {
            Title = request.Title ?? string.Empty,
            Subtitle = request.Subtitle,
            Body = request.Body ?? string.Empty,
            Urgency = request.Urgency,
            Silent = request.Silent,
            AutoDeleteMilliseconds = request.Expiration is { } e && e > TimeSpan.Zero ? (long)e.TotalMilliseconds : 0,
            LargeIcon = OhosImagePayload.FromBitmap(request.Icon),
            Payload = request.Payload,
            Actions = actions,
        };

        bool ok;
        try
        {
            ok = _hostBridge.PublishNotification(payload);
        }
        catch (Exception)
        {
            ok = false;
        }
        if (!ok)
        {
            lock (_gate) Forget(id);
            return null;
        }
        return id;
    }

    int AllocateNativeId()
    {
        // 正整数循环分配，跳过仍在使用的 ID。
        while (true)
        {
            _nextNativeId = _nextNativeId == int.MaxValue ? 1 : _nextNativeId + 1;
            if (!_byNativeId.ContainsKey(_nextNativeId)) return _nextNativeId;
        }
    }

    public override Task CloseAsync(string notificationId)
    {
        if (string.IsNullOrEmpty(notificationId)) return Task.CompletedTask;
        int nativeId;
        lock (_gate)
        {
            if (!_byId.TryGetValue(notificationId, out var entry)) return Task.CompletedTask;
            nativeId = entry.NativeId;
            Forget(notificationId);
        }
        _hostBridge.CancelNotification(nativeId);
        RaiseOnMain(() => OnDismissed(new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.Programmatic)));
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        string[] ids;
        lock (_gate)
        {
            ids = new string[_byId.Count];
            _byId.Keys.CopyTo(ids, 0);
            _byId.Clear();
            _byNativeId.Clear();
        }
        _hostBridge.CancelAllNotifications();
        if (ids.Length > 0)
        {
            RaiseOnMain(() =>
            {
                foreach (var id in ids)
                    OnDismissed(new NotificationDismissedEventArgs(id, NotificationDismissReason.Programmatic));
            });
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// 由宿主在用户点击通知主体（<paramref name="actionId"/> 为 null）或操作按钮时调用。
    /// 支持冷启动：进程重建后本地映射丢失时，<paramref name="notificationId"/> 与 <paramref name="payload"/> 原样回传。
    /// </summary>
    public void HandleActivated(int nativeId, string? notificationId, string? actionId, string? payload)
    {
        string id;
        lock (_gate)
        {
            if (!_byNativeId.TryGetValue(nativeId, out var known))
                known = notificationId ?? nativeId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            id = known;
            if (_byId.TryGetValue(id, out var entry))
                payload ??= entry.Payload;
            Forget(id);
        }
        string? resolvedPayload = payload;
        string? resolvedAction = string.IsNullOrEmpty(actionId) ? null : actionId;
        RaiseOnMain(() => OnActivated(new NotificationActivatedEventArgs(id, resolvedAction, resolvedPayload)));
    }

    /// <summary>由宿主在通知被用户删除或过期时调用。</summary>
    public void HandleDismissed(int nativeId, NotificationDismissReason reason)
    {
        string? id;
        lock (_gate)
        {
            if (!_byNativeId.TryGetValue(nativeId, out id)) return;
            Forget(id);
        }
        RaiseOnMain(() => OnDismissed(new NotificationDismissedEventArgs(id!, reason)));
    }

    void Forget(string id)
    {
        if (_byId.TryGetValue(id, out var entry))
        {
            _byId.Remove(id);
            _byNativeId.Remove(entry.NativeId);
        }
    }

    void RaiseOnMain(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _byId.Clear();
            _byNativeId.Clear();
        }
    }

    readonly struct Entry
    {
        public Entry(int nativeId, string? payload)
        {
            NativeId = nativeId;
            Payload = payload;
        }

        public int NativeId { get; }
        public string? Payload { get; }
    }
}

/// <summary>
/// 通知权限异步请求的挂起表：应用的原生宿主桥在调用 ArkTS 授权前 <see cref="Begin"/> 获取请求 ID，
/// ArkTS 回调经 <c>awaui_ohos_notification_permission_result</c> 导出函数 <see cref="Complete"/> 结束等待。
/// </summary>
public static class OhosNotificationPermissionRequests
{
    static readonly object s_gate = new();
    static readonly Dictionary<int, TaskCompletionSource<NotificationPermission>> s_pending = new();
    static int s_nextId;

    /// <summary>登记一次挂起请求，返回请求 ID 与等待任务。</summary>
    public static (int RequestId, Task<NotificationPermission> Task) Begin()
    {
        var tcs = new TaskCompletionSource<NotificationPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (s_gate)
        {
            int id = ++s_nextId;
            s_pending[id] = tcs;
            return (id, tcs.Task);
        }
    }

    /// <summary>结束挂起请求；未知 ID 返回 false。</summary>
    public static bool Complete(int requestId, NotificationPermission permission)
    {
        TaskCompletionSource<NotificationPermission>? tcs;
        lock (s_gate)
        {
            if (!s_pending.Remove(requestId, out tcs)) return false;
        }
        return tcs.TrySetResult(permission);
    }
}
