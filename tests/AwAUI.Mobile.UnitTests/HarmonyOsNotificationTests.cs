using System.Text.Json;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

/// <summary>鸿蒙系统通知服务与托盘图标像素透传：经模拟宿主桥验证发布 JSON、原地更新、撤回、回调与权限。</summary>
public class HarmonyOsNotificationTests
{
    sealed class NotificationMockHostBridge : OhosHostBridge
    {
        public NotificationPermission Permission { get; set; } = NotificationPermission.Granted;
        public NotificationPermission RequestResult { get; set; } = NotificationPermission.Granted;
        public bool PublishResult { get; set; } = true;
        public List<OhosNotificationPayload> Published { get; } = new();
        public List<int> Cancelled { get; } = new();
        public int CancelAllCount { get; private set; }
        public List<(int TrayId, OhosImagePayload? Image)> TrayImages { get; } = new();

        public override Task<NotificationPermission> GetNotificationPermissionAsync() => Task.FromResult(Permission);

        public override Task<NotificationPermission> RequestNotificationPermissionAsync()
        {
            Permission = RequestResult;
            return Task.FromResult(Permission);
        }

        public override bool PublishNotification(OhosNotificationPayload payload)
        {
            Published.Add(payload);
            return PublishResult;
        }

        public override void CancelNotification(int nativeId) => Cancelled.Add(nativeId);

        public override void CancelAllNotifications() => CancelAllCount++;

        public override void SetTrayIconImage(int trayId, OhosImagePayload? image) => TrayImages.Add((trayId, image));
    }

    [Fact]
    public async Task Default_bridge_reports_notifications_unsupported()
    {
        using var platform = new OhosPlatform(new DefaultOhosHostBridge(), 1080, 2340, 3.0);
        Assert.Same(platform.NotificationService, platform.Notifications);
        Assert.Same(platform.NotificationService, platform.GetService<NotificationService>());
        Assert.Equal(NotificationPermission.Unsupported, await platform.NotificationService.GetPermissionAsync());
        Assert.Null(await platform.NotificationService.ShowAsync(new NotificationRequest { Title = "x" }));
    }

    [Fact]
    public async Task Show_serializes_payload_json_and_update_reuses_native_id()
    {
        var bridge = new NotificationMockHostBridge();
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        var service = platform.NotificationService;

        var request = new NotificationRequest
        {
            Id = "build",
            Title = "Build \"done\"",
            Subtitle = "CI",
            Body = "line1\nline2",
            Urgency = NotificationUrgency.Critical,
            Silent = true,
            Expiration = TimeSpan.FromSeconds(5),
            Payload = "{\"k\":1}",
        };
        request.Actions.Add(new NotificationAction("open", "Open"));
        request.Actions.Add(new NotificationAction("delete", "Delete") { IsDestructive = true });
        request.Actions.Add(new NotificationAction("a3", "A3"));
        request.Actions.Add(new NotificationAction("a4", "A4")); // 超过 ArkTS 上限，被截断

        string? id = await service.ShowAsync(request);
        Assert.Equal("build", id);
        var first = Assert.Single(bridge.Published);
        Assert.True(first.NativeId > 0);
        Assert.Equal(OhosNotificationService.MaxActions, first.Actions.Count);

        using (var doc = JsonDocument.Parse(first.ToJson()))
        {
            var root = doc.RootElement;
            Assert.Equal(first.NativeId, root.GetProperty("nativeId").GetInt32());
            Assert.Equal("build", root.GetProperty("notificationId").GetString());
            Assert.Equal("Build \"done\"", root.GetProperty("title").GetString());
            Assert.Equal("CI", root.GetProperty("subtitle").GetString());
            Assert.Equal("line1\nline2", root.GetProperty("body").GetString());
            Assert.Equal((int)NotificationUrgency.Critical, root.GetProperty("urgency").GetInt32());
            Assert.True(root.GetProperty("silent").GetBoolean());
            Assert.Equal(5000, root.GetProperty("autoDeletedTime").GetInt64());
            Assert.Equal("{\"k\":1}", root.GetProperty("payload").GetString());
            var actions = root.GetProperty("actions");
            Assert.Equal(3, actions.GetArrayLength());
            Assert.Equal("delete", actions[1].GetProperty("id").GetString());
            Assert.True(actions[1].GetProperty("destructive").GetBoolean());
        }

        // 相同字符串 ID：原地更新，复用数值 ID
        await service.ShowAsync(new NotificationRequest { Id = "build", Title = "again" });
        Assert.Equal(2, bridge.Published.Count);
        Assert.Equal(first.NativeId, bridge.Published[1].NativeId);

        // 新 ID 获得新的数值 ID；自动生成 ID 唯一
        string? auto1 = await service.ShowAsync(new NotificationRequest { Title = "a" });
        string? auto2 = await service.ShowAsync(new NotificationRequest { Title = "b" });
        Assert.NotNull(auto1);
        Assert.NotEqual(auto1, auto2);
        Assert.NotEqual(first.NativeId, bridge.Published[2].NativeId);
        Assert.NotEqual(bridge.Published[2].NativeId, bridge.Published[3].NativeId);
    }

    [Fact]
    public async Task Show_returns_null_without_permission_or_when_publish_fails()
    {
        var bridge = new NotificationMockHostBridge { Permission = NotificationPermission.Denied };
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        var service = platform.NotificationService;

        Assert.Null(await service.ShowAsync(new NotificationRequest { Title = "x" }));
        Assert.Empty(bridge.Published);

        bridge.Permission = NotificationPermission.Granted;
        bridge.PublishResult = false;
        Assert.Null(await service.ShowAsync(new NotificationRequest { Id = "fail", Title = "x" }));

        // 失败的通知不留簿记：关闭不会撤回也不会触发事件
        int dismissed = 0;
        service.Dismissed += _ => dismissed++;
        await service.CloseAsync("fail");
        Assert.Empty(bridge.Cancelled);
        Assert.Equal(0, dismissed);
    }

    [Fact]
    public async Task Permission_request_goes_through_bridge()
    {
        var bridge = new NotificationMockHostBridge
        {
            Permission = NotificationPermission.NotDetermined,
            RequestResult = NotificationPermission.Granted,
        };
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        Assert.Equal(NotificationPermission.NotDetermined, await platform.NotificationService.GetPermissionAsync());
        Assert.Equal(NotificationPermission.Granted, await platform.NotificationService.RequestPermissionAsync());
        Assert.True((platform.NotificationService.Capabilities & NotificationCapabilities.PermissionRequest) != 0);
    }

    [Fact]
    public async Task Close_and_clear_cancel_native_notifications_and_raise_programmatic_dismissals()
    {
        var bridge = new NotificationMockHostBridge();
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        var service = platform.NotificationService;
        var dismissed = new List<(string Id, NotificationDismissReason Reason)>();
        service.Dismissed += e => dismissed.Add((e.NotificationId, e.Reason));

        await service.ShowAsync(new NotificationRequest { Id = "one", Title = "1" });
        await service.ShowAsync(new NotificationRequest { Id = "two", Title = "2" });
        await service.ShowAsync(new NotificationRequest { Id = "three", Title = "3" });

        await service.CloseAsync("one");
        Assert.Equal(new[] { bridge.Published[0].NativeId }, bridge.Cancelled);
        Assert.Equal(("one", NotificationDismissReason.Programmatic), Assert.Single(dismissed));

        await service.CloseAsync("unknown");
        Assert.Single(bridge.Cancelled);

        await service.ClearAllAsync();
        Assert.Equal(1, bridge.CancelAllCount);
        Assert.Equal(3, dismissed.Count);
        Assert.Contains(("two", NotificationDismissReason.Programmatic), dismissed);
        Assert.Contains(("three", NotificationDismissReason.Programmatic), dismissed);
    }

    [Fact]
    public async Task Host_callbacks_raise_activated_and_dismissed_with_payload()
    {
        var bridge = new NotificationMockHostBridge();
        using var platform = new OhosPlatform(bridge, 1080, 2340, 3.0);
        var service = platform.NotificationService;
        var activated = new List<NotificationActivatedEventArgs>();
        var dismissed = new List<NotificationDismissedEventArgs>();
        service.Activated += e => activated.Add(e);
        service.Dismissed += e => dismissed.Add(e);

        await service.ShowAsync(new NotificationRequest { Id = "msg", Title = "m", Payload = "chat:42" });
        int nativeId = bridge.Published[0].NativeId;

        // 宿主只回传数值 ID 与按钮：从本地映射还原字符串 ID 与载荷
        service.HandleActivated(nativeId, null, "reply", null);
        var a = Assert.Single(activated);
        Assert.Equal("msg", a.NotificationId);
        Assert.Equal("reply", a.ActionId);
        Assert.Equal("chat:42", a.Payload);

        // 激活后映射已清除，再次关闭回调被忽略
        service.HandleDismissed(nativeId, NotificationDismissReason.User);
        Assert.Empty(dismissed);

        await service.ShowAsync(new NotificationRequest { Id = "temp", Title = "t" });
        service.HandleDismissed(bridge.Published[1].NativeId, NotificationDismissReason.Expired);
        var d = Assert.Single(dismissed);
        Assert.Equal("temp", d.NotificationId);
        Assert.Equal(NotificationDismissReason.Expired, d.Reason);

        // 冷启动：进程重建后本地映射为空，使用宿主回传的字符串 ID 与载荷；空 actionId 视为点击主体
        service.HandleActivated(9999, "cold", "", "restored");
        Assert.Equal(2, activated.Count);
        Assert.Equal("cold", activated[1].NotificationId);
        Assert.Null(activated[1].ActionId);
        Assert.Equal("restored", activated[1].Payload);
    }

    [Fact]
    public async Task Permission_request_table_completes_pending_tasks()
    {
        var (requestId, task) = OhosNotificationPermissionRequests.Begin();
        Assert.False(task.IsCompleted);
        Assert.True(OhosNotificationPermissionRequests.Complete(requestId, NotificationPermission.Granted));
        Assert.Equal(NotificationPermission.Granted, await task);
        Assert.False(OhosNotificationPermissionRequests.Complete(requestId, NotificationPermission.Denied));
    }

    [Fact]
    public void Tray_icon_image_is_forwarded_as_rgba_pixels()
    {
        var bridge = new NotificationMockHostBridge();
        using var platform = new OhosPlatform(bridge, 2880, 1920, 2.0);
        var tray = Assert.IsType<OhosTrayIcon>(platform.TrayIconProvider.Create());

        using var bmp = new Bitmap(new PixelSize(2, 1), PixelFormat.Rgba8888);
        bmp.Clear(new Color(1f, 0f, 0f, 1f));
        tray.Icon = bmp;

        var (trayId, image) = Assert.Single(bridge.TrayImages);
        Assert.Equal(tray.TrayId, trayId);
        Assert.NotNull(image);
        Assert.Equal(2, image!.Width);
        Assert.Equal(1, image.Height);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, image.Rgba);

        tray.Icon = null;
        Assert.Equal(2, bridge.TrayImages.Count);
        Assert.Null(bridge.TrayImages[1].Image);
    }
}
