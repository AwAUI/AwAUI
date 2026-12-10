using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AwAUI.Platform;
using AndroidBitmap = Android.Graphics.Bitmap;
using AwBitmap = AwAUI.Graphics.Bitmap;
using AndroidUri = Android.Net.Uri;

namespace AwAUI.Android;

/// <summary>
/// Android 系统通知服务：<see cref="NotificationManager"/> + <see cref="Notification.Builder"/>。
/// <list type="bullet">
/// <item>API 26+ 自动创建默认 / 高优先级 / 静默三条内置渠道，并支持 <see cref="RegisterChannelAsync"/> 自定义渠道；</item>
/// <item>API 33+ 通过 <c>POST_NOTIFICATIONS</c> 运行时权限授权（应用清单需声明该权限），
///   结果经 <see cref="AwAUIAndroidActivity"/> 的 <c>OnRequestPermissionsResult</c> 回传；</item>
/// <item>主体与操作按钮点击通过指向宿主 Activity 的 <see cref="PendingIntent"/> 回传（<c>OnNewIntent</c> / 冷启动 Intent），
///   用户划掉通知通过进程内动态注册的广播接收器回传 <see cref="NotificationService.Dismissed"/>。</item>
/// </list>
/// </summary>
public sealed class AndroidNotificationService : NotificationService, IDisposable
{
    internal const string ActivateAction = "com.awaui.notification.ACTIVATE";
    internal const string DismissAction = "com.awaui.notification.DISMISS";
    internal const string ExtraNotificationId = "awaui.notification.id";
    internal const string ExtraActionId = "awaui.notification.action";
    internal const string ExtraPayload = "awaui.notification.payload";
    internal const string PostNotificationsPermission = "android.permission.POST_NOTIFICATIONS";

    const string DefaultChannelId = "awaui_default";
    const string HighChannelId = "awaui_high";
    const string SilentChannelId = "awaui_silent";
    const int NotificationNumericId = 0x4157;
    const int PermissionRequestCode = 0x5B01;
    const string PrefsName = "awaui.notifications";
    const string PrefsPermissionRequested = "post_notifications_requested";

    readonly Activity _activity;
    readonly AndroidDispatcher _dispatcher;
    readonly object _gate = new();
    readonly HashSet<string> _createdChannels = new(StringComparer.Ordinal);
    readonly HashSet<string> _active = new(StringComparer.Ordinal);
    DismissReceiver? _dismissReceiver;
    TaskCompletionSource<NotificationPermission>? _pendingPermission;
    int _nextId;
    bool _disposed;

    public AndroidNotificationService(Activity activity, AndroidDispatcher dispatcher)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        // 冷启动：用户点击通知拉起进程时，Intent 中携带通知 ID。
        // 延迟到 Looper 下一轮投递，确保应用已在 OnAttachPlatform 中订阅 Activated。
        if (TryParseActivation(activity.Intent) is { } initial)
            _dispatcher.Post(() => RaiseActivated(initial));
    }

    public override NotificationCapabilities Capabilities
    {
        get
        {
            var caps = NotificationCapabilities.Actions
                | NotificationCapabilities.Icon
                | NotificationCapabilities.Subtitle
                | NotificationCapabilities.Silent
                | NotificationCapabilities.UpdateById
                | NotificationCapabilities.CloseById;
            if (OperatingSystem.IsAndroidVersionAtLeast(26)) caps |= NotificationCapabilities.Channels;
            if (OperatingSystem.IsAndroidVersionAtLeast(33)) caps |= NotificationCapabilities.PermissionRequest;
            return caps;
        }
    }

    NotificationManager? Manager =>
        _activity.GetSystemService(Context.NotificationService) as NotificationManager;

    public override Task<NotificationPermission> GetPermissionAsync() => Task.FromResult(QueryPermission());

    NotificationPermission QueryPermission()
    {
        var manager = Manager;
        if (manager is null) return NotificationPermission.Unsupported;
        if (OperatingSystem.IsAndroidVersionAtLeast(33)
            && _activity.CheckSelfPermission(PostNotificationsPermission) != Permission.Granted)
        {
            return WasPermissionRequested() ? NotificationPermission.Denied : NotificationPermission.NotDetermined;
        }
        return manager.AreNotificationsEnabled() ? NotificationPermission.Granted : NotificationPermission.Denied;
    }

    public override Task<NotificationPermission> RequestPermissionAsync()
    {
        var current = QueryPermission();
        if (current != NotificationPermission.NotDetermined && current != NotificationPermission.Denied)
            return Task.FromResult(current);
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            return Task.FromResult(current);
        // 用户已明确拒绝且系统不再弹框时直接返回 Denied，避免挂起等待。
        if (current == NotificationPermission.Denied
            && !_activity.ShouldShowRequestPermissionRationale(PostNotificationsPermission))
        {
            return Task.FromResult(current);
        }

        TaskCompletionSource<NotificationPermission> tcs;
        lock (_gate)
        {
            if (_pendingPermission is not null) return _pendingPermission.Task;
            tcs = new TaskCompletionSource<NotificationPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingPermission = tcs;
        }

        void Request()
        {
            try
            {
                MarkPermissionRequested();
                _activity.RequestPermissions(new[] { PostNotificationsPermission }, PermissionRequestCode);
            }
            catch (Exception)
            {
                CompletePermission(QueryPermission());
            }
        }

        if (_dispatcher.CheckAccess()) Request();
        else _dispatcher.Post(Request);
        return tcs.Task;
    }

    /// <summary>处理宿主 Activity 的 <c>OnRequestPermissionsResult</c>；已消费返回 true。</summary>
    internal bool HandleRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        if (requestCode != PermissionRequestCode) return false;
        bool granted = false;
        for (int i = 0; i < permissions.Length && i < grantResults.Length; i++)
        {
            if (string.Equals(permissions[i], PostNotificationsPermission, StringComparison.Ordinal))
                granted = grantResults[i] == Permission.Granted;
        }
        CompletePermission(granted ? QueryPermission() : NotificationPermission.Denied);
        return true;
    }

    void CompletePermission(NotificationPermission result)
    {
        TaskCompletionSource<NotificationPermission>? tcs;
        lock (_gate)
        {
            tcs = _pendingPermission;
            _pendingPermission = null;
        }
        tcs?.TrySetResult(result);
    }

    bool WasPermissionRequested()
    {
        try
        {
            return _activity.GetSharedPreferences(PrefsName, FileCreationMode.Private)?
                .GetBoolean(PrefsPermissionRequested, false) ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    void MarkPermissionRequested()
    {
        try
        {
            _activity.GetSharedPreferences(PrefsName, FileCreationMode.Private)?
                .Edit()?
                .PutBoolean(PrefsPermissionRequested, true)?
                .Apply();
        }
        catch (Exception)
        {
        }
    }

    public override Task RegisterChannelAsync(AwAUI.Platform.NotificationChannel channel)
    {
        if (channel is null) throw new ArgumentNullException(nameof(channel));
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return Task.CompletedTask;
        var manager = Manager;
        if (manager is null) return Task.CompletedTask;

        var native = new global::Android.App.NotificationChannel(channel.Id, channel.Name, MapImportance(channel.DefaultUrgency));
        if (!string.IsNullOrEmpty(channel.Description)) native.Description = channel.Description;
        if (!channel.SoundEnabled)
        {
            native.SetSound(null, null);
            native.EnableVibration(false);
        }
        manager.CreateNotificationChannel(native);
        lock (_gate) _createdChannels.Add(channel.Id);
        return Task.CompletedTask;
    }

    public override Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return Task.FromResult<string?>(null);

        var manager = Manager;
        if (manager is null || QueryPermission() != NotificationPermission.Granted)
            return Task.FromResult<string?>(null);

        string id = string.IsNullOrEmpty(request.Id)
            ? "awaui-" + Interlocked.Increment(ref _nextId).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : request.Id!;

        try
        {
            EnsureDismissReceiver();
            var notification = BuildNotification(manager, request, id);
            manager.Notify(id, NotificationNumericId, notification);
            lock (_gate) _active.Add(id);
            return Task.FromResult<string?>(id);
        }
        catch (Exception)
        {
            return Task.FromResult<string?>(null);
        }
    }

    Notification BuildNotification(NotificationManager manager, NotificationRequest request, string id)
    {
        Notification.Builder builder;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            string channelId = ResolveChannel(manager, request);
            builder = new Notification.Builder(_activity, channelId);
            if (request.Expiration is { } expiration && expiration > TimeSpan.Zero)
                builder.SetTimeoutAfter((long)expiration.TotalMilliseconds);
        }
        else
        {
#pragma warning disable CA1422 // API < 26 无渠道构造器与优先级 API
            builder = new Notification.Builder(_activity);
            builder.SetPriority(request.Urgency switch
            {
                NotificationUrgency.Low => (int)NotificationPriority.Low,
                NotificationUrgency.Critical => (int)NotificationPriority.High,
                _ => (int)NotificationPriority.Default,
            });
            if (!request.Silent) builder.SetDefaults(NotificationDefaults.All);
#pragma warning restore CA1422
        }

        builder.SetSmallIcon(ResolveSmallIcon());
        builder.SetContentTitle(request.Title);
        builder.SetContentText(request.Body);
        if (!string.IsNullOrEmpty(request.Subtitle)) builder.SetSubText(request.Subtitle);
        if (!string.IsNullOrEmpty(request.Body))
            builder.SetStyle(new Notification.BigTextStyle().BigText(request.Body));
        builder.SetAutoCancel(true);
        builder.SetOnlyAlertOnce(request.Silent);
        builder.SetShowWhen(true);
        if (request.Urgency == NotificationUrgency.Critical)
            builder.SetCategory(Notification.CategoryAlarm);

        builder.SetContentIntent(CreateActivityIntent(id, actionId: null, request.Payload));
        builder.SetDeleteIntent(CreateDismissIntent(id));

        for (int i = 0; i < request.Actions.Count; i++)
        {
            var action = request.Actions[i];
            var pending = CreateActivityIntent(id, action.Id, request.Payload);
            var nativeAction = new Notification.Action.Builder(
                (global::Android.Graphics.Drawables.Icon?)null, action.Title, pending).Build();
            builder.AddAction(nativeAction);
        }

        if (request.Icon is { IsDisposed: false, Width: > 0, Height: > 0 } icon
            && CreateAndroidBitmap(icon) is { } largeIcon)
        {
            builder.SetLargeIcon(largeIcon);
        }

        return builder.Build();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android26.0")]
    string ResolveChannel(NotificationManager manager, NotificationRequest request)
    {
        if (!string.IsNullOrEmpty(request.ChannelId))
        {
            // 用户指定但未注册的渠道：按请求级别自动创建，避免 Notify 静默失败。
            if (manager.GetNotificationChannel(request.ChannelId) is null)
                EnsureBuiltInChannel(manager, request.ChannelId!, request.ChannelId!, request.Urgency, sound: !request.Silent);
            return request.ChannelId!;
        }

        if (request.Silent || request.Urgency == NotificationUrgency.Low)
            return EnsureBuiltInChannel(manager, SilentChannelId, "Silent", NotificationUrgency.Low, sound: false);
        if (request.Urgency == NotificationUrgency.Critical)
            return EnsureBuiltInChannel(manager, HighChannelId, "Important", NotificationUrgency.Critical, sound: true);
        return EnsureBuiltInChannel(manager, DefaultChannelId, "General", NotificationUrgency.Normal, sound: true);
    }

    string EnsureBuiltInChannel(NotificationManager manager, string id, string name, NotificationUrgency urgency, bool sound)
    {
        lock (_gate)
        {
            if (_createdChannels.Contains(id)) return id;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            var channel = new global::Android.App.NotificationChannel(id, name, MapImportance(urgency));
            if (!sound)
            {
                channel.SetSound(null, null);
                channel.EnableVibration(false);
            }
            manager.CreateNotificationChannel(channel);
        }
        lock (_gate) _createdChannels.Add(id);
        return id;
    }

    static NotificationImportance MapImportance(NotificationUrgency urgency) => urgency switch
    {
        NotificationUrgency.Low => NotificationImportance.Low,
        NotificationUrgency.Critical => NotificationImportance.High,
        _ => NotificationImportance.Default,
    };

    int ResolveSmallIcon()
    {
        int icon = _activity.ApplicationInfo?.Icon ?? 0;
        return icon != 0 ? icon : global::Android.Resource.Drawable.SymDefAppIcon;
    }

    PendingIntent CreateActivityIntent(string id, string? actionId, string? payload)
    {
        var intent = new Intent(_activity, _activity.Class);
        intent.SetAction(ActivateAction);
        // Data 参与 PendingIntent 等价判断：保证每个通知 / 按钮获得独立的 PendingIntent。
        intent.SetData(AndroidUri.Parse(
            "awaui-notification://activate/" + AndroidUri.Encode(id) + "/" + AndroidUri.Encode(actionId ?? string.Empty)));
        intent.PutExtra(ExtraNotificationId, id);
        if (actionId is not null) intent.PutExtra(ExtraActionId, actionId);
        if (payload is not null) intent.PutExtra(ExtraPayload, payload);
        intent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(_activity, 0, intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    PendingIntent CreateDismissIntent(string id)
    {
        var intent = new Intent(DismissAction);
        intent.SetPackage(_activity.PackageName);
        intent.SetData(AndroidUri.Parse("awaui-notification://dismiss/" + AndroidUri.Encode(id)));
        intent.PutExtra(ExtraNotificationId, id);
        return PendingIntent.GetBroadcast(_activity, 0, intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    static AndroidBitmap? CreateAndroidBitmap(AwBitmap bitmap)
    {
        try
        {
            byte[] rgba = bitmap.ToRgbaUnpremultiplied();
            int count = bitmap.Width * bitmap.Height;
            var argb = new int[count];
            for (int i = 0, p = 0; i < count; i++, p += 4)
                argb[i] = (rgba[p + 3] << 24) | (rgba[p] << 16) | (rgba[p + 1] << 8) | rgba[p + 2];
            return AndroidBitmap.CreateBitmap(argb, bitmap.Width, bitmap.Height, AndroidBitmap.Config.Argb8888!);
        }
        catch (Exception)
        {
            return null;
        }
    }

    void EnsureDismissReceiver()
    {
        lock (_gate)
        {
            if (_dismissReceiver is not null || _disposed) return;
            _dismissReceiver = new DismissReceiver(this);
        }

        var filter = new IntentFilter(DismissAction);
        filter.AddDataScheme("awaui-notification");
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            _activity.RegisterReceiver(_dismissReceiver, filter, ReceiverFlags.NotExported);
        else
            _activity.RegisterReceiver(_dismissReceiver, filter);
    }

    public override Task CloseAsync(string notificationId)
    {
        if (string.IsNullOrEmpty(notificationId)) return Task.CompletedTask;
        bool wasActive;
        lock (_gate) wasActive = _active.Remove(notificationId);
        Manager?.Cancel(notificationId, NotificationNumericId);
        if (wasActive)
            RaiseOnMain(() => OnDismissed(new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.Programmatic)));
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        string[] ids;
        lock (_gate)
        {
            ids = new string[_active.Count];
            _active.CopyTo(ids);
            _active.Clear();
        }
        Manager?.CancelAll();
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

    /// <summary>处理宿主 Activity 收到的 Intent；为通知激活 Intent 时触发 <see cref="NotificationService.Activated"/> 并返回 true。</summary>
    internal bool HandleIntent(Intent? intent)
    {
        if (TryParseActivation(intent) is not { } args) return false;
        RaiseActivated(args);
        return true;
    }

    void RaiseActivated(NotificationActivatedEventArgs args)
    {
        lock (_gate) _active.Remove(args.NotificationId);
        // 点击操作按钮不会自动收起通知（AutoCancel 只作用于主体），这里统一撤回。
        if (args.ActionId is not null)
            Manager?.Cancel(args.NotificationId, NotificationNumericId);
        OnActivated(args);
    }

    internal void HandleDismissBroadcast(Intent? intent)
    {
        string? id = intent?.GetStringExtra(ExtraNotificationId);
        if (string.IsNullOrEmpty(id)) return;
        lock (_gate) _active.Remove(id!);
        OnDismissed(new NotificationDismissedEventArgs(id!, NotificationDismissReason.User));
    }

    static NotificationActivatedEventArgs? TryParseActivation(Intent? intent)
    {
        if (intent is null || !string.Equals(intent.Action, ActivateAction, StringComparison.Ordinal)) return null;
        string? id = intent.GetStringExtra(ExtraNotificationId);
        if (string.IsNullOrEmpty(id)) return null;
        return new NotificationActivatedEventArgs(id!, intent.GetStringExtra(ExtraActionId), intent.GetStringExtra(ExtraPayload));
    }

    void RaiseOnMain(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }

    public void Dispose()
    {
        DismissReceiver? receiver;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            receiver = _dismissReceiver;
            _dismissReceiver = null;
        }
        CompletePermission(NotificationPermission.Unsupported);
        if (receiver is not null)
        {
            try
            {
                _activity.UnregisterReceiver(receiver);
            }
            catch (Exception)
            {
            }
            receiver.Dispose();
        }
    }

    sealed class DismissReceiver : BroadcastReceiver
    {
        readonly WeakReference<AndroidNotificationService> _owner;

        public DismissReceiver(AndroidNotificationService owner) =>
            _owner = new WeakReference<AndroidNotificationService>(owner);

        public override void OnReceive(Context? context, Intent? intent)
        {
            if (_owner.TryGetTarget(out var owner)) owner.HandleDismissBroadcast(intent);
        }
    }
}
