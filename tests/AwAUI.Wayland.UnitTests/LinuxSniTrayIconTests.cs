using AwAUI.Graphics;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

/// <summary>
/// 共享 StatusNotifierItem 托盘（Wayland / GTK / X11 有 watcher 时）：像素编码、dbusmenu 树、方法 / 信号与生命周期。
/// </summary>
public class LinuxSniTrayIconTests
{
    [Fact]
    public void TrayPixmap_encodes_rgba_to_sni_network_order_argb32()
    {
        // Single pixel: R=0x11, G=0x22, B=0x33, A=0xEE -> ARGB32 big-endian [0xEE, 0x11, 0x22, 0x33]
        byte[] argb = LinuxSniTrayPixmap.EncodeRgbaToSniArgb32(new byte[] { 0x11, 0x22, 0x33, 0xEE }, 1, 1);
        Assert.Equal(new byte[] { 0xEE, 0x11, 0x22, 0x33 }, argb);

        using var bmp = new Bitmap(new PixelSize(2, 1), PixelFormat.Rgba8888);
        bmp.Clear(new Color(1f, 0f, 0f, 1f)); // solid red

        var dbusPixmap = LinuxSniTrayPixmap.ToDBusIconPixmap(bmp);
        Assert.Equal("a(iiay)", dbusPixmap.Signature);
        Assert.Single(dbusPixmap.Items);
        Assert.Equal(2, dbusPixmap.Items[0].Items[0].AsInt32());
        Assert.Equal(1, dbusPixmap.Items[0].Items[1].AsInt32());
        Assert.Equal(new byte[] { 255, 255, 0, 0, 255, 255, 0, 0 }, dbusPixmap.Items[0].Items[2].ByteArrayVal);

        // Null bitmap produces empty array
        var empty = LinuxSniTrayPixmap.ToDBusIconPixmap(null);
        Assert.Empty(empty.Items);
    }

    [Fact]
    public void DBusMenuTree_formats_labels_shortcuts_hierarchy_and_clicks()
    {
        Assert.Equal("_File", LinuxDBusMenuTree.FormatDBusMenuLabel("&File"));
        Assert.Equal("R&D _Tools", LinuxDBusMenuTree.FormatDBusMenuLabel("R&&D &Tools"));
        Assert.Equal("snake__case", LinuxDBusMenuTree.FormatDBusMenuLabel("snake_case"));
        Assert.Equal(new[] { "Control", "Shift", "Q" }, LinuxDBusMenuTree.ParseShortcut("Control+Shift+Q"));

        int openClicks = 0;
        int disabledClicks = 0;
        var menu = new NativeMenu();
        var openItem = new NativeMenuItem("&Open", () => openClicks++) { Gesture = "Control+O", IsChecked = true };
        var sep = NativeMenuItem.Separator();
        var disabledItem = new NativeMenuItem("Disabled", () => disabledClicks++) { IsEnabled = false };
        var subParent = new NativeMenuItem("More") { Submenu = new NativeMenu() };
        subParent.Submenu.Items.Add(new NativeMenuItem("Child"));

        menu.Items.Add(openItem);
        menu.Items.Add(sep);
        menu.Items.Add(disabledItem);
        menu.Items.Add(subParent);

        var tree = new LinuxDBusMenuTree();
        uint rev1 = tree.Rebuild(menu);
        Assert.Equal(5, tree.ItemCount);

        var layout = tree.BuildLayoutValue(0, -1);
        Assert.NotNull(layout);
        Assert.Equal(0, layout!.Items[0].AsInt32());
        Assert.Equal(4, layout.Items[2].Items.Count); // 4 top-level children

        // Inspect first item properties
        Assert.True(tree.TryBuildPropertyValue(1, "label", out var labelVal));
        Assert.Equal("_Open", labelVal!.AsString());
        Assert.True(tree.TryBuildPropertyValue(1, "toggle-type", out var toggleType));
        Assert.Equal("checkmark", toggleType!.AsString());
        Assert.True(tree.TryBuildPropertyValue(1, "toggle-state", out var toggleState));
        Assert.Equal(1, toggleState!.AsInt32());

        // Inspect separator
        Assert.True(tree.TryBuildPropertyValue(2, "type", out var sepType));
        Assert.Equal("separator", sepType!.AsString());

        // Clicking enabled item fires callback; clicking separator or disabled item does not
        Assert.True(tree.TryDispatchEvent(1, "clicked"));
        Assert.Equal(1, openClicks);
        Assert.True(tree.TryDispatchEvent(2, "clicked"));
        Assert.True(tree.TryDispatchEvent(3, "clicked"));
        Assert.Equal(0, disabledClicks);
        Assert.False(tree.TryDispatchEvent(1, "hovered"));

        uint rev2 = tree.Rebuild(menu);
        Assert.True(rev2 > rev1);
    }

    [Fact]
    public void TrayIconProvider_and_TrayIcon_handle_sni_dbus_calls_signals_and_lifecycle()
    {
        var signals = new List<LinuxDBusMessage>();
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false, signalSink: signals.Add);

        var icon = (LinuxSniTrayIcon)provider.Create();
        Assert.Equal(1, provider.ActiveIconCount);
        Assert.False(icon.IsRegisteredWithWatcher); // offline fallback mode

        // Setting properties emits expected SNI signals
        icon.ToolTip = "AwAUI Status";
        icon.IsVisible = false;
        icon.IsVisible = true;
        Assert.Contains(signals, s => s.Member == "NewToolTip");
        Assert.Contains(signals, s => s.Member == "NewTitle");
        Assert.Contains(signals, s => s.Member == "NewStatus" && s.Body[0].AsString() == "Passive");
        Assert.Contains(signals, s => s.Member == "NewStatus" && s.Body[0].AsString() == "Active");

        // SNI Properties.Get & Activate
        var titleReply = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.SniObjectPath, LinuxSniConstants.PropertiesInterface, "Get",
            LinuxDBusValue.String(LinuxSniConstants.SniInterface), LinuxDBusValue.String("Title")));
        Assert.Equal("AwAUI Status", titleReply.Body[0].Inner!.AsString());

        int clickedCount = 0;
        icon.Clicked += () => clickedCount++;
        var activateReply = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.SniObjectPath, LinuxSniConstants.SniInterface, "Activate",
            LinuxDBusValue.Int32(10), LinuxDBusValue.Int32(20)));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, activateReply.Type);
        Assert.Equal(1, clickedCount);

        // Attach menu, verify GetLayout + Event("clicked") + NotifyChanged -> LayoutUpdated
        int quitClicks = 0;
        var menu = new NativeMenu();
        menu.Items.Add(new NativeMenuItem("&Quit", () => quitClicks++));
        signals.Clear();
        icon.Menu = menu;
        Assert.Contains(signals, s => s.Interface == LinuxSniConstants.DBusMenuInterface && s.Member == "LayoutUpdated");

        var layoutReply = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.DBusMenuInterface, "GetLayout",
            LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(-1), LinuxDBusValue.EmptyArray("s")));
        Assert.Equal(2, layoutReply.Body.Count);
        uint revBefore = layoutReply.Body[0].AsUInt32();

        icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.DBusMenuInterface, "Event",
            LinuxDBusValue.Int32(1), LinuxDBusValue.String("clicked"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0)));
        Assert.Equal(1, quitClicks);

        menu.Items.Add(new NativeMenuItem("About"));
        menu.NotifyChanged();
        Assert.True(icon.MenuTree.Revision > revBefore);

        // Dispose removes icon from provider and rejects further D-Bus calls
        icon.Dispose();
        Assert.Equal(0, provider.ActiveIconCount);
        var disposedReply = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.SniObjectPath, LinuxSniConstants.PeerInterface, "Ping"));
        Assert.Equal(LinuxDBusMessageType.Error, disposedReply.Type);

        // Provider.Dispose cleans up all active icons
        var icon2 = (LinuxSniTrayIcon)provider.Create();
        Assert.Equal(1, provider.ActiveIconCount);
        provider.Dispose();
        Assert.True(icon2.IsDisposed);
        Assert.Equal(0, provider.ActiveIconCount);
        Assert.Throws<ObjectDisposedException>(() => provider.Create());
    }

    [Fact]
    public void Tray_replies_and_signals_survive_a_wire_round_trip()
    {
        var signals = new List<LinuxDBusMessage>();
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false, signalSink: signals.Add);
        var icon = (LinuxSniTrayIcon)provider.Create();
        using var bmp = new Bitmap(new PixelSize(2, 2), PixelFormat.Rgba8888);
        bmp.Clear(new Color(0f, 1f, 0f, 1f));
        icon.Icon = bmp;
        icon.ToolTip = "Tip";
        var menu = new NativeMenu();
        var sub = new NativeMenuItem("Sub") { Submenu = new NativeMenu() };
        sub.Submenu.Items.Add(new NativeMenuItem("Leaf") { Gesture = "Control+L", IsChecked = false });
        menu.Items.Add(sub);
        icon.Menu = menu;

        LinuxDBusMessage RoundTrip(LinuxDBusMessage m)
        {
            m.Serial = 1;
            return LinuxDBusWire.Decode(LinuxDBusWire.Encode(m));
        }

        var getAll = RoundTrip(icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.SniObjectPath, LinuxSniConstants.PropertiesInterface, "GetAll",
            LinuxDBusValue.String(LinuxSniConstants.SniInterface))));
        Assert.Equal("a{sv}", getAll.BodySignature);
        var pixmap = getAll.Body[0].Items.First(e => e.Items[0].AsString() == "IconPixmap").Items[1].Inner!;
        Assert.Equal("a(iiay)", pixmap.Signature);
        Assert.Equal(16, pixmap.Items[0].Items[2].ByteArrayVal!.Length);
        Assert.Equal(new byte[] { 255, 0, 255, 0 }, pixmap.Items[0].Items[2].ByteArrayVal!.Take(4).ToArray());

        var layout = RoundTrip(icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.DBusMenuInterface, "GetLayout",
            LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(-1), LinuxDBusValue.EmptyArray("s"))));
        Assert.Equal("u(ia{sv}av)", layout.BodySignature);
        var subNode = layout.Body[1].Items[2].Items[0].Inner!;
        Assert.Equal(1, subNode.Items[0].AsInt32());
        var leafNode = subNode.Items[2].Items[0].Inner!;
        var shortcut = leafNode.Items[1].Items.First(e => e.Items[0].AsString() == "shortcut").Items[1].Inner!;
        Assert.Equal("aas", shortcut.Signature);
        Assert.Equal(new[] { "Control", "L" }, shortcut.Items[0].Items.Select(v => v.AsString()).ToArray());

        var group = RoundTrip(icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.DBusMenuInterface, "GetGroupProperties",
            LinuxDBusValue.Array("i", new[] { LinuxDBusValue.Int32(2), LinuxDBusValue.Int32(99) }),
            LinuxDBusValue.Array("s", new[] { LinuxDBusValue.String("label") }))));
        Assert.Equal("a(ia{sv})", group.BodySignature);
        Assert.Single(group.Body[0].Items);
        Assert.Equal("Leaf", group.Body[0].Items[0].Items[1].Items[0].Items[1].Inner!.AsString());

        var unknown = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, "/Nope", LinuxSniConstants.PropertiesInterface, "GetAll", LinuxDBusValue.String("x")));
        Assert.Equal(LinuxDBusMessageType.Error, unknown.Type);
        Assert.Equal("org.freedesktop.DBus.Error.UnknownObject", unknown.ErrorName);

        foreach (var signal in signals)
            Assert.Equal(signal.Member, RoundTrip(signal).Member);
    }

    [Fact]
    public void Watcher_restart_triggers_re_registration()
    {
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false);
        var icon = (LinuxSniTrayIcon)provider.Create();
        int before = icon.RegisterCount;

        LinuxDBusMessage OwnerChanged(string name, string newOwner) => LinuxDBusMessage.Signal(
            "/org/freedesktop/DBus", LinuxSniConstants.DBusInterface, "NameOwnerChanged",
            LinuxDBusValue.String(name), LinuxDBusValue.String(""), LinuxDBusValue.String(newOwner));

        Assert.True(icon.HandleIncomingSignal(OwnerChanged(LinuxSniConstants.WatcherService, ":1.77")));
        Assert.Equal(before + 1, icon.RegisterCount);
        Assert.False(icon.HandleIncomingSignal(OwnerChanged(LinuxSniConstants.WatcherService, "")));
        Assert.False(icon.IsRegisteredWithWatcher);
        Assert.False(icon.HandleIncomingSignal(OwnerChanged("org.other.Service", ":1.78")));
        Assert.Equal(before + 1, icon.RegisterCount);
    }
}
