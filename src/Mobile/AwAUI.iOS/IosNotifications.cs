using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using CoreGraphics;
using Foundation;
using UIKit;
using UserNotifications;
using AwBitmap = AwAUI.Graphics.Bitmap;

namespace AwAUI.iOS;

/// <summary>
/// iOS 系统通知服务：<see cref="UNUserNotificationCenter"/>。
/// <list type="bullet">
/// <item>授权：<see cref="RequestPermissionAsync"/> 调用 <c>requestAuthorizationWithOptions:</c>（Alert | Sound | Badge）；</item>
/// <item>操作按钮：按通知动态注册 <see cref="UNNotificationCategory"/>；</item>
/// <item>前台展示：共享 <see cref="UNUserNotificationCenterDelegate"/> 在应用位于前台时仍展示横幅；</item>
/// <item>图标：编码为临时 PNG 作为 <see cref="UNNotificationAttachment"/> 附加。</item>
/// </list>
/// 进程内只有一个通知中心代理：最近创建的服务实例接收回调（多 Scene 时共享）。
/// </summary>
public sealed class IosNotificationService : NotificationService, IDisposable
{
    const string PayloadKey = "awaui.payload";
    const string CategoryPrefix = "awaui.category.";

    static readonly object s_delegateGate = new();
    static SharedDelegate? s_delegate;

    readonly IosDispatcher _dispatcher;
    readonly object _gate = new();
    readonly Dictionary<string, UNNotificationCategory> _categories = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _iconFiles = new(StringComparer.Ordinal);
    readonly HashSet<string> _active = new(StringComparer.Ordinal);
    int _nextId;
    bool _disposed;

    public IosNotificationService(IosDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        lock (s_delegateGate)
        {
            s_delegate ??= new SharedDelegate();
            s_delegate.Owner = new WeakReference<IosNotificationService>(this);
            // 必须在 FinishedLaunching / WillConnect 返回前设置，才能收到冷启动点击回调。
            UNUserNotificationCenter.Current.Delegate = s_delegate;
        }
    }

    public override NotificationCapabilities Capabilities =>
        NotificationCapabilities.Actions
        | NotificationCapabilities.Icon
        | NotificationCapabilities.Subtitle
        | NotificationCapabilities.Silent
        | NotificationCapabilities.UpdateById
        | NotificationCapabilities.CloseById
        | NotificationCapabilities.PermissionRequest;

    public override async Task<NotificationPermission> GetPermissionAsync()
    {
        var settings = await UNUserNotificationCenter.Current.GetNotificationSettingsAsync().ConfigureAwait(false);
        return settings.AuthorizationStatus switch
        {
            UNAuthorizationStatus.NotDetermined => NotificationPermission.NotDetermined,
            UNAuthorizationStatus.Denied => NotificationPermission.Denied,
            _ => NotificationPermission.Granted, // Authorized / Provisional / Ephemeral
        };
    }

    public override async Task<NotificationPermission> RequestPermissionAsync()
    {
        var current = await GetPermissionAsync().ConfigureAwait(false);
        if (current != NotificationPermission.NotDetermined) return current;
        try
        {
            var result = await UNUserNotificationCenter.Current
                .RequestAuthorizationAsync(UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound | UNAuthorizationOptions.Badge)
                .ConfigureAwait(false);
            return result.Item1 ? NotificationPermission.Granted : NotificationPermission.Denied;
        }
        catch (Exception)
        {
            return await GetPermissionAsync().ConfigureAwait(false);
        }
    }

    public override async Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return null;
        if (await GetPermissionAsync().ConfigureAwait(false) != NotificationPermission.Granted) return null;

        string id = string.IsNullOrEmpty(request.Id)
            ? "awaui-" + Interlocked.Increment(ref _nextId).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : request.Id!;

        try
        {
            var content = new UNMutableNotificationContent
            {
                Title = request.Title ?? string.Empty,
                Body = request.Body ?? string.Empty,
            };
            if (!string.IsNullOrEmpty(request.Subtitle)) content.Subtitle = request.Subtitle!;
            if (!request.Silent) content.Sound = UNNotificationSound.Default;
            if (OperatingSystem.IsIOSVersionAtLeast(15))
            {
                content.InterruptionLevel = request.Urgency switch
                {
                    NotificationUrgency.Low => UNNotificationInterruptionLevel.Passive2,
                    NotificationUrgency.Critical => UNNotificationInterruptionLevel.TimeSensitive2,
                    _ => UNNotificationInterruptionLevel.Active2,
                };
            }
            if (request.Payload is not null)
            {
                content.UserInfo = NSDictionary.FromObjectAndKey(new NSString(request.Payload), new NSString(PayloadKey));
            }
            if (request.Actions.Count > 0)
                content.CategoryIdentifier = EnsureCategory(id, request.Actions);
            if (request.Icon is { IsDisposed: false, Width: > 0, Height: > 0 } icon
                && CreateIconAttachment(id, icon) is { } attachment)
            {
                content.Attachments = new[] { attachment };
            }

            var nativeRequest = UNNotificationRequest.FromIdentifier(id, content, trigger: null);
            await UNUserNotificationCenter.Current.AddNotificationRequestAsync(nativeRequest).ConfigureAwait(false);
            lock (_gate) _active.Add(id);
            return id;
        }
        catch (Exception)
        {
            return null;
        }
    }

    string EnsureCategory(string notificationId, IList<NotificationAction> actions)
    {
        string categoryId = CategoryPrefix + notificationId;
        var nativeActions = new UNNotificationAction[actions.Count];
        for (int i = 0; i < actions.Count; i++)
        {
            var options = UNNotificationActionOptions.Foreground;
            if (actions[i].IsDestructive) options |= UNNotificationActionOptions.Destructive;
            nativeActions[i] = UNNotificationAction.FromIdentifier(actions[i].Id, actions[i].Title, options);
        }
        var category = UNNotificationCategory.FromIdentifier(
            categoryId, nativeActions, Array.Empty<string>(), UNNotificationCategoryOptions.CustomDismissAction);

        UNNotificationCategory[] all;
        lock (_gate)
        {
            _categories[categoryId] = category;
            all = new UNNotificationCategory[_categories.Count];
            _categories.Values.CopyTo(all, 0);
        }
        // setNotificationCategories: 会整体替换，需要提交全部已知分类。
        UNUserNotificationCenter.Current.SetNotificationCategories(new NSSet<UNNotificationCategory>(all));
        return categoryId;
    }

    UNNotificationAttachment? CreateIconAttachment(string notificationId, AwBitmap bitmap)
    {
        try
        {
            byte[] rgba = bitmap.ToRgbaUnpremultiplied();
            using var colorSpace = CGColorSpace.CreateDeviceRGB();
            using var provider = new CGDataProvider(rgba, 0, rgba.Length);
            using var cgImage = new CGImage(
                bitmap.Width, bitmap.Height, 8, 32, bitmap.Width * 4, colorSpace,
                CGBitmapFlags.Last | CGBitmapFlags.ByteOrderDefault, provider,
                decode: null, shouldInterpolate: true, CGColorRenderingIntent.Default);
            using var image = new UIImage(cgImage);
            using var png = image.AsPNG();
            if (png is null) return null;

            string directory = Path.Combine(Path.GetTempPath(), "awaui-notifications");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".png");
            if (!png.Save(NSUrl.FromFilename(path), atomically: true)) return null;

            // UNNotificationAttachment 会把文件移动进通知中心存储；这里仅记录路径以便失败时清理。
            lock (_gate)
            {
                if (_iconFiles.TryGetValue(notificationId, out var old)) TryDelete(old);
                _iconFiles[notificationId] = path;
            }
            return UNNotificationAttachment.FromIdentifier(
                "awaui.icon", NSUrl.FromFilename(path), new UNNotificationAttachmentOptions(), out _);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public override Task CloseAsync(string notificationId)
    {
        if (string.IsNullOrEmpty(notificationId)) return Task.CompletedTask;
        var center = UNUserNotificationCenter.Current;
        center.RemoveDeliveredNotifications(new[] { notificationId });
        center.RemovePendingNotificationRequests(new[] { notificationId });
        if (ForgetNotification(notificationId))
            RaiseOnMain(() => OnDismissed(new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.Programmatic)));
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        var center = UNUserNotificationCenter.Current;
        center.RemoveAllDeliveredNotifications();
        center.RemoveAllPendingNotificationRequests();
        string[] ids;
        lock (_gate)
        {
            ids = new string[_active.Count];
            _active.CopyTo(ids);
        }
        foreach (var id in ids) ForgetNotification(id);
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

    /// <summary>移除通知的本地簿记（分类与临时图标）；该通知此前处于活动状态时返回 true。</summary>
    bool ForgetNotification(string id)
    {
        bool removedCategory;
        bool wasActive;
        lock (_gate)
        {
            wasActive = _active.Remove(id);
            removedCategory = _categories.Remove(CategoryPrefix + id);
            if (_iconFiles.Remove(id, out var path)) TryDelete(path);
        }
        if (removedCategory)
        {
            UNNotificationCategory[] all;
            lock (_gate)
            {
                all = new UNNotificationCategory[_categories.Count];
                _categories.Values.CopyTo(all, 0);
            }
            UNUserNotificationCenter.Current.SetNotificationCategories(new NSSet<UNNotificationCategory>(all));
        }
        return wasActive;
    }

    internal void HandleResponse(UNNotificationResponse response)
    {
        var request = response.Notification.Request;
        string id = request.Identifier;
        string? payload = null;
        if (request.Content.UserInfo?.ObjectForKey(new NSString(PayloadKey)) is NSString ns)
            payload = ns.ToString();

        if (response.IsDismissAction)
        {
            ForgetNotification(id);
            RaiseOnMain(() => OnDismissed(new NotificationDismissedEventArgs(id, NotificationDismissReason.User)));
            return;
        }

        string? actionId = response.IsDefaultAction ? null : response.ActionIdentifier;
        ForgetNotification(id);
        RaiseOnMain(() => OnActivated(new NotificationActivatedEventArgs(id, actionId, payload)));
    }

    void RaiseOnMain(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var path in _iconFiles.Values) TryDelete(path);
            _iconFiles.Clear();
        }
        lock (s_delegateGate)
        {
            if (s_delegate?.Owner is { } owner && owner.TryGetTarget(out var current) && ReferenceEquals(current, this))
                s_delegate.Owner = null;
        }
    }

    sealed class SharedDelegate : UNUserNotificationCenterDelegate
    {
        public WeakReference<IosNotificationService>? Owner;

        public override void WillPresentNotification(
            UNUserNotificationCenter center,
            UNNotification notification,
            Action<UNNotificationPresentationOptions> completionHandler)
        {
            var options = OperatingSystem.IsIOSVersionAtLeast(14)
                ? UNNotificationPresentationOptions.Banner | UNNotificationPresentationOptions.List
                : UNNotificationPresentationOptions.Alert;
            if (notification.Request.Content.Sound is not null)
                options |= UNNotificationPresentationOptions.Sound;
            completionHandler(options);
        }

        public override void DidReceiveNotificationResponse(
            UNUserNotificationCenter center,
            UNNotificationResponse response,
            Action completionHandler)
        {
            try
            {
                if (Owner is { } owner && owner.TryGetTarget(out var service))
                    service.HandleResponse(response);
            }
            finally
            {
                completionHandler();
            }
        }
    }
}
