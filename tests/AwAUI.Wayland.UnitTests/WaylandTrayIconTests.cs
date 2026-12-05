using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public class WaylandTrayIconTests
{
    [Fact]
    public void TrayPixmap_encodes_rgba_to_sni_network_order_argb32()
    {
        // Single pixel: R=0x11, G=0x22, B=0x33, A=0xEE -> ARGB32 big-endian [0xEE, 0x11, 0x22, 0x33]
        byte[] argb = WaylandTrayPixmap.EncodeRgbaToSniArgb32(new byte[] { 0x11, 0x22, 0x33, 0xEE }, 1, 1);
        Assert.Equal(new byte[] { 0xEE, 0x11, 0x22, 0x33 }, argb);

        using var bmp = new Bitmap(new PixelSize(2, 1), PixelFormat.Rgba8888);
        bmp.Clear(new Color(1f, 0f, 0f, 1f)); // solid red

        var dbusPixmap = WaylandTrayPixmap.ToDBusIconPixmap(bmp);
        Assert.Equal("a(iiay)", dbusPixmap.Signature);
        Assert.Single(dbusPixmap.Items);
        Assert.Equal(2, dbusPixmap.Items[0].Items[0].AsInt32());
        Assert.Equal(1, dbusPixmap.Items[0].Items[1].AsInt32());
        Assert.Equal(new byte[] { 255, 255, 0, 0, 255, 255, 0, 0 }, dbusPixmap.Items[0].Items[2].RawBytes);

        // Null bitmap produces empty array
        var empty = WaylandTrayPixmap.ToDBusIconPixmap(null);
        Assert.Empty(empty.Items);
    }

    [Fact]
    public void DBusMenuTree_formats_labels_shortcuts_hierarchy_and_clicks()
    {
        Assert.Equal("_File", WaylandDBusMenuTree.FormatDBusMenuLabel("&File"));
        Assert.Equal("R&D _Tools", WaylandDBusMenuTree.FormatDBusMenuLabel("R&&D &Tools"));
        Assert.Equal("snake__case", WaylandDBusMenuTree.FormatDBusMenuLabel("snake_case"));
        Assert.Equal(new[] { "Control", "Shift", "Q" }, WaylandDBusMenuTree.ParseShortcut("Control+Shift+Q"));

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

        var tree = new WaylandDBusMenuTree();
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
        var signals = new List<WaylandDBusMessage>();
        using var provider = new WaylandTrayIconProvider(dispatcher: null, connectToBus: false, signalSink: signals.Add);

        var icon = (WaylandTrayIcon)provider.Create();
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
        var titleReply = icon.HandleDBusCall(WaylandDBusMessage.MethodCall(
            icon.ServiceName, WaylandSniConstants.SniObjectPath, WaylandSniConstants.PropertiesInterface, "Get",
            WaylandDBusValue.String(WaylandSniConstants.SniInterface), WaylandDBusValue.String("Title")));
        Assert.Equal("AwAUI Status", titleReply.Body[0].VariantValue!.AsString());

        int clickedCount = 0;
        icon.Clicked += () => clickedCount++;
        var activateReply = icon.HandleDBusCall(WaylandDBusMessage.MethodCall(
            icon.ServiceName, WaylandSniConstants.SniObjectPath, WaylandSniConstants.SniInterface, "Activate",
            WaylandDBusValue.Int32(10), WaylandDBusValue.Int32(20)));
        Assert.Equal(WaylandDBusMessageType.MethodReturn, activateReply.Type);
        Assert.Equal(1, clickedCount);

        // Attach menu, verify GetLayout + Event("clicked") + NotifyChanged -> LayoutUpdated
        int quitClicks = 0;
        var menu = new NativeMenu();
        menu.Items.Add(new NativeMenuItem("&Quit", () => quitClicks++));
        signals.Clear();
        icon.Menu = menu;
        Assert.Contains(signals, s => s.Interface == WaylandSniConstants.DBusMenuInterface && s.Member == "LayoutUpdated");

        var layoutReply = icon.HandleDBusCall(WaylandDBusMessage.MethodCall(
            icon.ServiceName, WaylandSniConstants.MenuObjectPath, WaylandSniConstants.DBusMenuInterface, "GetLayout",
            WaylandDBusValue.Int32(0), WaylandDBusValue.Int32(-1), WaylandDBusValue.EmptyArray("s")));
        Assert.Equal(2, layoutReply.Body.Count);
        uint revBefore = layoutReply.Body[0].AsUInt32();

        icon.HandleDBusCall(WaylandDBusMessage.MethodCall(
            icon.ServiceName, WaylandSniConstants.MenuObjectPath, WaylandSniConstants.DBusMenuInterface, "Event",
            WaylandDBusValue.Int32(1), WaylandDBusValue.String("clicked"),
            WaylandDBusValue.Variant(WaylandDBusValue.Int32(0)), WaylandDBusValue.UInt32(0)));
        Assert.Equal(1, quitClicks);

        menu.Items.Add(new NativeMenuItem("About"));
        menu.NotifyChanged();
        Assert.True(icon.MenuTree.Revision > revBefore);

        // Dispose removes icon from provider and rejects further D-Bus calls
        icon.Dispose();
        Assert.Equal(0, provider.ActiveIconCount);
        var disposedReply = icon.HandleDBusCall(WaylandDBusMessage.MethodCall(
            icon.ServiceName, WaylandSniConstants.SniObjectPath, WaylandSniConstants.PeerInterface, "Ping"));
        Assert.Equal(WaylandDBusMessageType.Error, disposedReply.Type);

        // Provider.Dispose cleans up all active icons
        var icon2 = (WaylandTrayIcon)provider.Create();
        Assert.Equal(1, provider.ActiveIconCount);
        provider.Dispose();
        Assert.True(icon2.IsDisposed);
        Assert.Equal(0, provider.ActiveIconCount);
        Assert.Throws<ObjectDisposedException>(() => provider.Create());
    }
}
