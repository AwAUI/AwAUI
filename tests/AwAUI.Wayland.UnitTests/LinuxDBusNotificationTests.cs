using AwAUI.Graphics;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

/// <summary>freedesktop <c>org.freedesktop.Notifications</c> 封装：Notify 参数编码与信号回传（离线，无会话总线）。</summary>
public class LinuxDBusNotificationTests
{
    static LinuxDBusValue? FindHint(LinuxDBusValue hints, string key)
    {
        foreach (var entry in hints.Items)
        {
            if (entry.Items[0].AsString() == key) return entry.Items[1].Inner;
        }
        return null;
    }

    [Fact]
    public void Notify_arguments_follow_freedesktop_signature()
    {
        var request = new NotificationRequest
        {
            Title = "Build",
            Subtitle = "CI",
            Body = "passed",
            Urgency = NotificationUrgency.Critical,
            Silent = true,
            Expiration = TimeSpan.FromSeconds(3),
        };
        request.Actions.Add(new NotificationAction("open-log", "Open log"));

        var args = LinuxDBusNotificationService.BuildNotifyArguments("demo", 7, request);
        Assert.Equal(8, args.Length);
        Assert.Equal("demo", args[0].AsString());
        Assert.Equal(7u, args[1].AsUInt32());
        Assert.Equal("Build", args[3].AsString());
        Assert.Equal("CI\npassed", args[4].AsString());

        Assert.Equal("as", args[5].Signature);
        Assert.Equal(new[] { "default", "Open", "open-log", "Open log" }, args[5].Items.Select(v => v.AsString()).ToArray());

        Assert.Equal("a{sv}", args[6].Signature);
        Assert.Equal((byte)2, FindHint(args[6], "urgency")!.ByteVal);
        Assert.True(FindHint(args[6], "suppress-sound")!.AsBoolean());
        Assert.Null(FindHint(args[6], "image-data"));

        Assert.Equal(3000, args[7].AsInt32());

        var plain = LinuxDBusNotificationService.BuildNotifyArguments("demo", 0, new NotificationRequest { Title = "t", Body = "b" });
        Assert.Equal("b", plain[4].AsString());
        Assert.Equal(-1, plain[7].AsInt32());
        Assert.Null(FindHint(plain[6], "suppress-sound"));
    }

    [Fact]
    public void Image_data_hint_encodes_unpremultiplied_rgba()
    {
        using var bmp = new Bitmap(new PixelSize(2, 1), PixelFormat.Rgba8888);
        bmp.Clear(new Color(0f, 0f, 1f, 1f));
        var hint = LinuxDBusNotificationService.BuildImageDataHint(bmp);
        Assert.Equal("(iiibiiay)", hint.Signature);
        Assert.Equal(2, hint.Items[0].AsInt32());
        Assert.Equal(1, hint.Items[1].AsInt32());
        Assert.Equal(8, hint.Items[2].AsInt32());
        Assert.True(hint.Items[3].AsBoolean());
        Assert.Equal(new byte[] { 0, 0, 255, 255, 0, 0, 255, 255 }, hint.Items[6].ByteArrayVal);
    }

    [Theory]
    [InlineData(NotificationUrgency.Low, 0)]
    [InlineData(NotificationUrgency.Normal, 1)]
    [InlineData(NotificationUrgency.Critical, 2)]
    public void Urgency_maps_to_spec_byte(NotificationUrgency urgency, byte expected) =>
        Assert.Equal(expected, LinuxDBusNotificationService.MapUrgency(urgency));

    [Theory]
    [InlineData(1u, NotificationDismissReason.Expired)]
    [InlineData(2u, NotificationDismissReason.User)]
    [InlineData(3u, NotificationDismissReason.Programmatic)]
    [InlineData(4u, NotificationDismissReason.Unknown)]
    public void Close_reason_maps_from_spec(uint reason, NotificationDismissReason expected) =>
        Assert.Equal(expected, LinuxDBusNotificationService.MapDismissReason(reason));

    [Fact]
    public void Signals_raise_activated_and_dismissed_for_tracked_notifications()
    {
        using var service = new LinuxDBusNotificationService(dispatcher: null, appName: "demo", connectToBus: false);
        service.RegisterTrackedForTest("mail", 11, "inbox/3");
        service.RegisterTrackedForTest("other", 12);

        var activated = new List<NotificationActivatedEventArgs>();
        var dismissed = new List<NotificationDismissedEventArgs>();
        service.Activated += e => activated.Add(e);
        service.Dismissed += e => dismissed.Add(e);

        const string path = LinuxDBusNotificationService.ObjectPath;
        const string iface = LinuxDBusNotificationService.InterfaceName;

        Assert.True(service.HandleSignal(LinuxDBusMessage.Signal(path, iface, "ActionInvoked",
            LinuxDBusValue.UInt32(11), LinuxDBusValue.String("default"))));
        Assert.True(service.HandleSignal(LinuxDBusMessage.Signal(path, iface, "ActionInvoked",
            LinuxDBusValue.UInt32(11), LinuxDBusValue.String("archive"))));
        Assert.Equal(2, activated.Count);
        Assert.Equal("mail", activated[0].NotificationId);
        Assert.Null(activated[0].ActionId);
        Assert.Equal("inbox/3", activated[0].Payload);
        Assert.Equal("archive", activated[1].ActionId);

        Assert.True(service.HandleSignal(LinuxDBusMessage.Signal(path, iface, "NotificationClosed",
            LinuxDBusValue.UInt32(12), LinuxDBusValue.UInt32(2))));
        var d = Assert.Single(dismissed);
        Assert.Equal("other", d.NotificationId);
        Assert.Equal(NotificationDismissReason.User, d.Reason);

        // 已关闭 / 未知 / 其它接口的信号被忽略
        Assert.False(service.HandleSignal(LinuxDBusMessage.Signal(path, iface, "NotificationClosed",
            LinuxDBusValue.UInt32(12), LinuxDBusValue.UInt32(2))));
        Assert.False(service.HandleSignal(LinuxDBusMessage.Signal(path, iface, "ActionInvoked",
            LinuxDBusValue.UInt32(99), LinuxDBusValue.String("default"))));
        Assert.False(service.HandleSignal(LinuxDBusMessage.Signal(path, "org.example.Other", "ActionInvoked",
            LinuxDBusValue.UInt32(11), LinuxDBusValue.String("default"))));
    }
}
