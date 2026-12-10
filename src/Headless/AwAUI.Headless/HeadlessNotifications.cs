using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>无头平台记录的一条已发送系统通知快照（供测试断言与模拟点击/关闭）。</summary>
public sealed class HeadlessNotificationRecord
{
    public HeadlessNotificationRecord(string id, NotificationRequest request)
    {
        Id = id;
        Title = request.Title;
        Subtitle = request.Subtitle;
        Body = request.Body;
        ChannelId = request.ChannelId;
        Urgency = request.Urgency;
        Silent = request.Silent;
        Expiration = request.Expiration;
        Payload = request.Payload;
        HasIcon = request.Icon is not null;
        var actions = new List<NotificationAction>(request.Actions.Count);
        for (int i = 0; i < request.Actions.Count; i++)
            actions.Add(request.Actions[i]);
        Actions = actions;
    }

    public string Id { get; }
    public string Title { get; }
    public string? Subtitle { get; }
    public string Body { get; }
    public string? ChannelId { get; }
    public NotificationUrgency Urgency { get; }
    public bool Silent { get; }
    public TimeSpan? Expiration { get; }
    public string? Payload { get; }
    public bool HasIcon { get; }
    public IReadOnlyList<NotificationAction> Actions { get; }
    public bool IsActive { get; internal set; } = true;
}

/// <summary>
/// 可脚本化的系统通知服务：记录所有通知与渠道，支持预设权限状态并模拟用户点击、按钮激活与关闭。
/// </summary>
public sealed class HeadlessNotificationService : NotificationService
{
    readonly List<HeadlessNotificationRecord> _history = new();
    readonly Dictionary<string, HeadlessNotificationRecord> _active = new(StringComparer.Ordinal);
    readonly Dictionary<string, NotificationChannel> _channels = new(StringComparer.Ordinal);
    int _nextId;

    public override NotificationCapabilities Capabilities =>
        NotificationCapabilities.Actions |
        NotificationCapabilities.Icon |
        NotificationCapabilities.Subtitle |
        NotificationCapabilities.Silent |
        NotificationCapabilities.UpdateById |
        NotificationCapabilities.CloseById |
        NotificationCapabilities.Channels |
        NotificationCapabilities.PermissionRequest;

    /// <summary>当前授权状态；测试可直接修改以验证拒绝/未决定分支。</summary>
    public NotificationPermission Permission { get; set; } = NotificationPermission.Granted;

    /// <summary>调用 <see cref="RequestPermissionAsync"/> 时自动切换到的结果；默认 Granted。</summary>
    public NotificationPermission RequestedPermissionResult { get; set; } = NotificationPermission.Granted;

    /// <summary>按发送顺序记录的全部通知历史（包含已关闭/更新的旧记录）。</summary>
    public IReadOnlyList<HeadlessNotificationRecord> History => _history;

    /// <summary>当前仍处于展示状态的通知。</summary>
    public IReadOnlyCollection<HeadlessNotificationRecord> ActiveNotifications => _active.Values;

    /// <summary>已注册的通知渠道。</summary>
    public IReadOnlyDictionary<string, NotificationChannel> Channels => _channels;

    public override Task<NotificationPermission> GetPermissionAsync() => Task.FromResult(Permission);

    public override Task<NotificationPermission> RequestPermissionAsync()
    {
        if (Permission == NotificationPermission.NotDetermined)
            Permission = RequestedPermissionResult;
        return Task.FromResult(Permission);
    }

    public override Task RegisterChannelAsync(NotificationChannel channel)
    {
        if (channel is null) throw new ArgumentNullException(nameof(channel));
        _channels[channel.Id] = channel;
        return Task.CompletedTask;
    }

    public override Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        if (Permission != NotificationPermission.Granted)
            return Task.FromResult<string?>(null);

        string id = string.IsNullOrWhiteSpace(request.Id)
            ? "headless-notif-" + Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture)
            : request.Id!;

        if (_active.TryGetValue(id, out var existing))
            existing.IsActive = false;

        var record = new HeadlessNotificationRecord(id, request);
        _history.Add(record);
        _active[id] = record;
        return Task.FromResult<string?>(id);
    }

    public override Task CloseAsync(string notificationId)
    {
        if (string.IsNullOrEmpty(notificationId)) return Task.CompletedTask;
        if (_active.Remove(notificationId, out var record))
        {
            record.IsActive = false;
            OnDismissed(new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.Programmatic));
        }
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        if (_active.Count == 0) return Task.CompletedTask;
        var ids = new List<string>(_active.Keys);
        foreach (var id in ids)
        {
            if (_active.Remove(id, out var record))
            {
                record.IsActive = false;
                OnDismissed(new NotificationDismissedEventArgs(id, NotificationDismissReason.Programmatic));
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>模拟用户点击通知主体或指定操作按钮。</summary>
    public bool SimulateActivate(string notificationId, string? actionId = null)
    {
        if (!_active.TryGetValue(notificationId, out var record)) return false;
        OnActivated(new NotificationActivatedEventArgs(notificationId, actionId, record.Payload));
        return true;
    }

    /// <summary>模拟用户关闭通知或系统超时消失。</summary>
    public bool SimulateDismiss(string notificationId, NotificationDismissReason reason = NotificationDismissReason.User)
    {
        if (!_active.Remove(notificationId, out var record)) return false;
        record.IsActive = false;
        OnDismissed(new NotificationDismissedEventArgs(notificationId, reason));
        return true;
    }
}
