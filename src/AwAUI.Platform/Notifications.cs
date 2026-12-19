using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;

namespace AwAUI.Platform;

/// <summary>系统通知授权状态。</summary>
public enum NotificationPermission
{
    /// <summary>当前平台或运行环境不支持系统通知（例如缺少宿主环境或无权限 API）。</summary>
    Unsupported,

    /// <summary>用户尚未做出授权决定。</summary>
    NotDetermined,

    /// <summary>用户已拒绝通知权限。</summary>
    Denied,

    /// <summary>已获得通知发送权限。</summary>
    Granted,
}

/// <summary>通知重要级别 / 紧急程度。</summary>
public enum NotificationUrgency
{
    /// <summary>低优先级（静默或折叠显示）。</summary>
    Low,

    /// <summary>普通优先级（默认）。</summary>
    Normal,

    /// <summary>高优先级 / 紧急通知。</summary>
    Critical,
}

/// <summary>平台通知服务支持的能力标志位。</summary>
[Flags]
public enum NotificationCapabilities
{
    None = 0,
    /// <summary>支持附加操作按钮（<see cref="NotificationRequest.Actions"/>）。</summary>
    Actions = 1 << 0,
    /// <summary>支持自定义位图图标（<see cref="NotificationRequest.Icon"/>）。</summary>
    Icon = 1 << 1,
    /// <summary>支持副标题（<see cref="NotificationRequest.Subtitle"/>）。</summary>
    Subtitle = 1 << 2,
    /// <summary>支持静默通知（<see cref="NotificationRequest.Silent"/>）。</summary>
    Silent = 1 << 3,
    /// <summary>支持按相同 <see cref="NotificationRequest.Id"/> 原地更新已有通知。</summary>
    UpdateById = 1 << 4,
    /// <summary>支持按 ID 撤回/关闭已发送的通知。</summary>
    CloseById = 1 << 5,
    /// <summary>支持注册通知渠道（如 Android 8+ NotificationChannel）。</summary>
    Channels = 1 << 6,
    /// <summary>支持显式向用户请求通知权限。</summary>
    PermissionRequest = 1 << 7,
}

/// <summary>系统通知上的可交互操作按钮。</summary>
public sealed class NotificationAction
{
    public NotificationAction(string id, string title)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Action id must not be null or empty.", nameof(id));
        Id = id;
        Title = title ?? string.Empty;
    }

    /// <summary>按钮唯一标识，点击后在 <see cref="NotificationActivatedEventArgs.ActionId"/> 中回传。</summary>
    public string Id { get; }

    /// <summary>按钮显示文本。</summary>
    public string Title { get; }

    /// <summary>是否为破坏性操作（macOS / iOS 上可高亮提示）。</summary>
    public bool IsDestructive { get; set; }
}

/// <summary>通知渠道定义（Android 8+ 必需；其他平台可安全忽略或映射为分类）。</summary>
public sealed class NotificationChannel
{
    public NotificationChannel(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Channel id must not be null or empty.", nameof(id));
        Id = id;
        Name = name ?? string.Empty;
    }

    public string Id { get; }
    public string Name { get; }
    public string? Description { get; set; }
    public NotificationUrgency DefaultUrgency { get; set; } = NotificationUrgency.Normal;
    public bool SoundEnabled { get; set; } = true;
}

/// <summary>发送一条系统通知的请求参数。</summary>
public sealed class NotificationRequest
{
    /// <summary>可选稳定标识；相同 Id 在支持更新的平台上会替换旧通知，null 时由平台生成。</summary>
    public string? Id { get; set; }

    /// <summary>通知标题。</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>可选副标题（macOS / iOS 等平台原生显示，其余平台可忽略或拼入正文）。</summary>
    public string? Subtitle { get; set; }

    /// <summary>通知正文。</summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>可选自定义图标位图。</summary>
    public Bitmap? Icon { get; set; }

    /// <summary>可选通知渠道 ID（Android 8+ 使用，null 时使用默认渠道）。</summary>
    public string? ChannelId { get; set; }

    /// <summary>紧急程度 / 重要级别。</summary>
    public NotificationUrgency Urgency { get; set; } = NotificationUrgency.Normal;

    /// <summary>是否静默发送（不播放提示音）。</summary>
    public bool Silent { get; set; }

    /// <summary>可选自动过期时长；null 表示跟随系统默认。</summary>
    public TimeSpan? Expiration { get; set; }

    /// <summary>可选操作按钮列表；不支持操作按钮的平台安全忽略。</summary>
    public IList<NotificationAction> Actions { get; } = new List<NotificationAction>();

    /// <summary>可选自定义字符串载荷，在 <see cref="NotificationActivatedEventArgs.Payload"/> 中回传。</summary>
    public string? Payload { get; set; }
}

/// <summary>通知被关闭或移除的原因。</summary>
public enum NotificationDismissReason
{
    Unknown,
    User,
    Expired,
    Programmatic,
}

/// <summary>用户点击通知主体或操作按钮的事件参数。</summary>
public sealed class NotificationActivatedEventArgs
{
    public NotificationActivatedEventArgs(string notificationId, string? actionId = null, string? payload = null)
    {
        NotificationId = notificationId ?? string.Empty;
        ActionId = actionId;
        Payload = payload;
    }

    public string NotificationId { get; }

    /// <summary>点击的按钮 ID；为 null 表示用户点击了通知主体本身。</summary>
    public string? ActionId { get; }

    /// <summary>发送通知时附带的 <see cref="NotificationRequest.Payload"/>。</summary>
    public string? Payload { get; }
}

/// <summary>通知被关闭或过期的事件参数。</summary>
public sealed class NotificationDismissedEventArgs
{
    public NotificationDismissedEventArgs(string notificationId, NotificationDismissReason reason)
    {
        NotificationId = notificationId ?? string.Empty;
        Reason = reason;
    }

    public string NotificationId { get; }
    public NotificationDismissReason Reason { get; }
}

/// <summary>
/// 跨平台系统通知服务：经 <see cref="PlatformBackend.Notifications"/> 或
/// <c>PlatformBackend.GetService&lt;NotificationService&gt;()</c> 查询；平台不支持时为 null。
/// 所有回调事件均在平台主线程（UI 线程）触发。
/// </summary>
public abstract class NotificationService
{
    /// <summary>平台是否真正提供这项服务；<see cref="PlatformServices"/> 在平台缺失时返回的占位实现为 false。</summary>
    public virtual bool IsSupported => true;

    protected NotificationService() { }

    /// <summary>当前后端支持的通知能力集合。</summary>
    public virtual NotificationCapabilities Capabilities => NotificationCapabilities.None;

    /// <summary>查询当前通知权限状态，不弹出授权提示。</summary>
    public virtual Task<NotificationPermission> GetPermissionAsync() =>
        Task.FromResult(NotificationPermission.Granted);

    /// <summary>请求系统通知权限；不需要显式授权的平台直接返回当前状态。</summary>
    public virtual Task<NotificationPermission> RequestPermissionAsync() => GetPermissionAsync();

    /// <summary>注册通知渠道（Android 8+ 创建系统 Channel；其他平台默认空操作）。</summary>
    public virtual Task RegisterChannelAsync(NotificationChannel channel) => Task.CompletedTask;

    /// <summary>发送或更新系统通知；成功返回实际通知 ID，失败或无权限返回 null。</summary>
    public abstract Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default);

    /// <summary>按通知 ID 关闭/撤回已展示的通知。</summary>
    public virtual Task CloseAsync(string notificationId) => Task.CompletedTask;

    /// <summary>清空本应用在系统通知中心里的全部通知。</summary>
    public virtual Task ClearAllAsync() => Task.CompletedTask;

    /// <summary>用户点击通知主体或操作按钮时在 UI 线程触发。</summary>
    public event Action<NotificationActivatedEventArgs>? Activated;

    /// <summary>通知被用户关闭、超时过期或程序撤回时在 UI 线程触发。</summary>
    public event Action<NotificationDismissedEventArgs>? Dismissed;

    protected void OnActivated(NotificationActivatedEventArgs args) => Activated?.Invoke(args);

    protected void OnDismissed(NotificationDismissedEventArgs args) => Dismissed?.Invoke(args);
}
