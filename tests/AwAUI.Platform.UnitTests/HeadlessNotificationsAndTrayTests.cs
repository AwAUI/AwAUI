using AwAUI.Headless;

namespace AwAUI.Platform.UnitTests;

/// <summary>无头平台的系统通知服务、托盘扩展属性与窗口隐藏契约。</summary>
public class HeadlessNotificationsAndTrayTests
{
    [Fact]
    public void Notification_service_is_exposed_through_platform_and_window()
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions());
        Assert.Same(platform.HeadlessNotifications, platform.Notifications);
        Assert.Same(platform.Notifications, platform.GetService<NotificationService>());
        Assert.Same(platform.Notifications, window.Notifications);
    }

    [Fact]
    public async Task Show_update_close_and_clear_track_active_notifications()
    {
        var platform = new HeadlessPlatform();
        var service = platform.HeadlessNotifications;
        var dismissed = new List<(string, NotificationDismissReason)>();
        service.Dismissed += e => dismissed.Add((e.NotificationId, e.Reason));

        var request = new NotificationRequest { Id = "dl", Title = "Downloading", Body = "10%", Payload = "file-1" };
        request.Actions.Add(new NotificationAction("cancel", "Cancel") { IsDestructive = true });
        Assert.Equal("dl", await service.ShowAsync(request));
        Assert.Equal("dl", await service.ShowAsync(new NotificationRequest { Id = "dl", Title = "Downloading", Body = "90%" }));

        Assert.Equal(2, service.History.Count);
        Assert.False(service.History[0].IsActive);
        Assert.Equal("cancel", Assert.Single(service.History[0].Actions).Id);
        var active = Assert.Single(service.ActiveNotifications);
        Assert.Equal("90%", active.Body);

        string? auto = await service.ShowAsync(new NotificationRequest { Title = "auto" });
        Assert.False(string.IsNullOrEmpty(auto));
        Assert.Equal(2, service.ActiveNotifications.Count);

        await service.CloseAsync("dl");
        Assert.Equal(("dl", NotificationDismissReason.Programmatic), Assert.Single(dismissed));
        await service.CloseAsync("dl"); // 重复关闭不再触发
        Assert.Single(dismissed);

        await service.ClearAllAsync();
        Assert.Empty(service.ActiveNotifications);
        Assert.Equal(2, dismissed.Count);
    }

    [Fact]
    public async Task Simulated_activation_and_dismissal_raise_events_with_payload()
    {
        var platform = new HeadlessPlatform();
        var service = platform.HeadlessNotifications;
        NotificationActivatedEventArgs? activated = null;
        NotificationDismissedEventArgs? dismissed = null;
        service.Activated += e => activated = e;
        service.Dismissed += e => dismissed = e;

        await service.ShowAsync(new NotificationRequest { Id = "m", Title = "Mail", Payload = "inbox/7" });
        Assert.True(service.SimulateActivate("m", "archive"));
        Assert.NotNull(activated);
        Assert.Equal("m", activated!.NotificationId);
        Assert.Equal("archive", activated.ActionId);
        Assert.Equal("inbox/7", activated.Payload);

        Assert.True(service.SimulateDismiss("m", NotificationDismissReason.Expired));
        Assert.Equal(NotificationDismissReason.Expired, dismissed!.Reason);
        Assert.False(service.SimulateDismiss("m"));
        Assert.False(service.SimulateActivate("missing"));
    }

    [Fact]
    public async Task Permission_states_gate_show_and_request_resolves_not_determined()
    {
        var platform = new HeadlessPlatform();
        var service = platform.HeadlessNotifications;
        service.Permission = NotificationPermission.NotDetermined;
        service.RequestedPermissionResult = NotificationPermission.Denied;

        Assert.Null(await service.ShowAsync(new NotificationRequest { Title = "x" }));
        Assert.Equal(NotificationPermission.Denied, await service.RequestPermissionAsync());
        Assert.Equal(NotificationPermission.Denied, await service.GetPermissionAsync());
        Assert.Empty(service.History);

        await service.RegisterChannelAsync(new NotificationChannel("alerts", "Alerts") { DefaultUrgency = NotificationUrgency.Critical });
        Assert.Equal(NotificationUrgency.Critical, service.Channels["alerts"].DefaultUrgency);
    }

    [Fact]
    public void Tray_icon_supports_title_template_click_behavior_and_double_click()
    {
        var platform = new HeadlessPlatform();
        var tray = (HeadlessTrayIcon)platform.TrayIcons.Create();
        tray.Title = "42°";
        tray.IsTemplateIcon = true;
        tray.ClickBehavior = TrayIconClickBehavior.ClickOpensActionRightClickOpensMenu;
        Assert.Equal("42°", tray.Title);
        Assert.True(tray.IsTemplateIcon);
        Assert.Equal(TrayIconClickBehavior.ClickOpensActionRightClickOpensMenu, tray.ClickBehavior);

        int doubleClicks = 0;
        tray.DoubleClicked += () => doubleClicks++;
        tray.RaiseDoubleClick();
        Assert.Equal(1, doubleClicks);
        Assert.Equal(1, tray.DoubleClickCount);

        tray.Dispose();
        tray.RaiseDoubleClick();
        Assert.Equal(1, doubleClicks);
    }

    [Fact]
    public void Tray_icon_raises_context_requested_only_without_a_menu()
    {
        var platform = new HeadlessPlatform();
        var tray = (HeadlessTrayIcon)platform.TrayIcons.Create();
        int requests = 0;
        void OnRequested() => requests++;

        tray.RaiseContextRequested(); // 没有订阅者
        tray.ContextRequested += OnRequested;
        tray.RaiseContextRequested();
        Assert.Equal(1, requests);

        tray.Menu = new NativeMenu();
        tray.RaiseContextRequested();
        Assert.Equal(1, requests);

        tray.Menu = null;
        tray.RaiseContextRequested();
        Assert.Equal(2, requests);

        tray.ContextRequested -= OnRequested;
        tray.RaiseContextRequested();
        Assert.Equal(2, requests);
        Assert.Equal(5, tray.ContextRequestCount);

        tray.ContextRequested += OnRequested;
        tray.Dispose();
        tray.RaiseContextRequested();
        Assert.Equal(2, requests);
        Assert.Equal(5, tray.ContextRequestCount);
    }

    [Fact]
    public void Window_hide_and_show_toggle_visibility_without_closing()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions());
        window.Show();
        Assert.True(window.IsVisible);
        window.Hide();
        Assert.False(window.IsVisible);
        Assert.False(window.IsClosed);
        window.Show();
        Assert.True(window.IsVisible);
        window.Close();
        Assert.False(window.IsVisible);
    }

    [Fact]
    public void Exit_on_last_window_close_defaults_to_true_and_can_be_disabled()
    {
        var platform = new HeadlessPlatform();
        Assert.True(platform.ExitOnLastWindowClose);
        platform.ExitOnLastWindowClose = false;
        Assert.False(platform.ExitOnLastWindowClose);
    }
}
