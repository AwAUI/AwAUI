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

    [Theory]
    [InlineData(1u, "org.kde.StatusNotifierItem-2-1")] // 成为主所有者
    [InlineData(4u, "org.kde.StatusNotifierItem-2-1")] // 已是所有者
    [InlineData(0u, ":1.42")] // 总线代理拒绝（Flatpak 沙箱没有 --own-name）：RequestName 答复错误
    [InlineData(2u, ":1.42")] // 名字已被占用，排队等待
    [InlineData(3u, ":1.42")]
    public void Tray_registers_the_unique_name_when_it_cannot_own_the_well_known_name(uint requestNameReply, string expected)
    {
        Assert.Equal(expected, LinuxSniConstants.RegistrationName(requestNameReply, "org.kde.StatusNotifierItem-2-1", ":1.42"));
        // 没有唯一名（未完成 Hello）时只能用 well-known 名字
        Assert.Equal("org.kde.StatusNotifierItem-2-1", LinuxSniConstants.RegistrationName(requestNameReply, "org.kde.StatusNotifierItem-2-1", null));
    }

    [Fact]
    public void Tray_without_a_bus_registers_its_well_known_name()
    {
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false);
        var icon = (LinuxSniTrayIcon)provider.Create();
        Assert.StartsWith("org.kde.StatusNotifierItem-", icon.ServiceName, StringComparison.Ordinal);
        Assert.Equal(icon.ServiceName, icon.RegistrationName);
    }

    static LinuxDBusMessage MenuCall(LinuxSniTrayIcon icon, string member, params LinuxDBusValue[] body) =>
        icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.DBusMenuInterface, member, body));

    static LinuxDBusValue MenuProperty(LinuxSniTrayIcon icon, int id, string name)
    {
        var reply = MenuCall(icon, "GetProperty", LinuxDBusValue.Int32(id), LinuxDBusValue.String(name));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, reply.Type);
        return reply.Body[0].Inner!;
    }

    static LinuxDBusValue ClickEvent(int id, string eventId = "clicked") => LinuxDBusValue.Struct(
        LinuxDBusValue.Int32(id), LinuxDBusValue.String(eventId),
        LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0));

    [Fact]
    public void Tray_menu_formats_labels_shortcuts_hierarchy_and_clicks_through_the_dbusmenu_model()
    {
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false);
        var icon = (LinuxSniTrayIcon)provider.Create();

        int openClicks = 0;
        int disabledClicks = 0;
        int childClicks = 0;
        var menu = new NativeMenu();
        var openItem = new NativeMenuItem("&Open", () => openClicks++) { Gesture = "Control+O", IsChecked = true };
        var sep = NativeMenuItem.Separator();
        var disabledItem = new NativeMenuItem("R&&D_Tools", () => disabledClicks++) { IsEnabled = false };
        var subParent = new NativeMenuItem("More") { Submenu = new NativeMenu() };
        subParent.Submenu.Items.Add(new NativeMenuItem("Child", () => childClicks++));

        menu.Items.Add(openItem);
        menu.Items.Add(sep);
        menu.Items.Add(disabledItem);
        menu.Items.Add(subParent);
        icon.Menu = menu;
        Assert.Equal(5, icon.MenuModel.ItemCount);

        var layout = MenuCall(icon, "GetLayout", LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(-1), LinuxDBusValue.EmptyArray("s"));
        Assert.Equal(icon.MenuModel.Revision, layout.Body[0].AsUInt32());
        Assert.Equal(0, layout.Body[1].Items[0].AsInt32());
        Assert.Equal(4, layout.Body[1].Items[2].Items.Count); // 4 top-level children

        // Labels use dbusmenu mnemonics; check items carry toggle state and a single shortcut chord.
        Assert.Equal("_Open", MenuProperty(icon, 1, "label").AsString());
        Assert.Equal("checkmark", MenuProperty(icon, 1, "toggle-type").AsString());
        Assert.Equal(1, MenuProperty(icon, 1, "toggle-state").AsInt32());
        Assert.Equal(new[] { "Control", "O" }, MenuProperty(icon, 1, "shortcut").Items[0].Items.Select(v => v.AsString()).ToArray());
        Assert.Equal("separator", MenuProperty(icon, 2, "type").AsString());
        Assert.Equal("R&D__Tools", MenuProperty(icon, 3, "label").AsString());
        Assert.False(MenuProperty(icon, 3, "enabled").AsBoolean());
        Assert.Equal("submenu", MenuProperty(icon, 4, "children-display").AsString());

        // Clicking the enabled item fires it; separators, disabled items, submenu parents and non-click events do not.
        foreach (int id in new[] { 1, 2, 3, 4 })
            Assert.Equal(LinuxDBusMessageType.MethodReturn, MenuCall(icon, "Event", ClickEvent(id).Items.ToArray()).Type);
        Assert.Equal(1, openClicks);
        Assert.Equal(0, disabledClicks);
        MenuCall(icon, "Event", ClickEvent(1, "hovered").Items.ToArray());
        Assert.Equal(1, openClicks);

        // EventGroup dispatches each event and reports unknown ids.
        var group = MenuCall(icon, "EventGroup", LinuxDBusValue.Array("(isvu)", new[] { ClickEvent(5), ClickEvent(99) }));
        Assert.Equal(1, childClicks);
        Assert.Equal(99, Assert.Single(group.Body[0].Items).AsInt32());

        // Unknown ids are rejected instead of silently ignored.
        Assert.Equal("org.freedesktop.DBus.Error.InvalidArgs", MenuCall(icon, "Event", ClickEvent(42).Items.ToArray()).ErrorName);
        Assert.Equal("org.freedesktop.DBus.Error.InvalidArgs", MenuCall(icon, "AboutToShow", LinuxDBusValue.Int32(42)).ErrorName);
        Assert.False(MenuCall(icon, "AboutToShow", LinuxDBusValue.Int32(0)).Body[0].AsBoolean());
        var aboutToShowGroup = MenuCall(icon, "AboutToShowGroup",
            LinuxDBusValue.Array("i", new[] { LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(42) }));
        Assert.Empty(aboutToShowGroup.Body[0].Items);
        Assert.Equal(42, Assert.Single(aboutToShowGroup.Body[1].Items).AsInt32());
    }

    [Fact]
    public void Tray_menu_keeps_ids_stable_and_signals_layout_or_property_changes()
    {
        var signals = new List<LinuxDBusMessage>();
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false, signalSink: signals.Add);
        var icon = (LinuxSniTrayIcon)provider.Create();

        var menu = new NativeMenu();
        var quit = new NativeMenuItem("Quit");
        var mute = new NativeMenuItem("Mute") { IsChecked = false };
        menu.Items.Add(mute);
        menu.Items.Add(quit);
        icon.Menu = menu;
        var layout = Assert.Single(signals, s => s.Member == "LayoutUpdated");
        Assert.Equal(LinuxSniConstants.MenuObjectPath, layout.Path);
        Assert.Equal(icon.MenuModel.Revision, layout.Body[0].AsUInt32());
        Assert.Equal(0, layout.Body[1].AsInt32());
        int quitId = icon.MenuModel.GetId(quit);
        uint revision = icon.MenuModel.Revision;

        // A property-only change keeps the layout revision and sends ItemsPropertiesUpdated for that item.
        signals.Clear();
        mute.IsChecked = true;
        menu.NotifyChanged();
        var props = Assert.Single(signals);
        Assert.Equal("ItemsPropertiesUpdated", props.Member);
        Assert.Equal(LinuxSniConstants.DBusMenuInterface, props.Interface);
        Assert.Equal(icon.MenuModel.GetId(mute), props.Body[0].Items[0].Items[0].AsInt32());
        Assert.Equal(revision, icon.MenuModel.Revision);

        // No change: no signal.
        signals.Clear();
        menu.NotifyChanged();
        Assert.Empty(signals);

        // Structural change bumps the revision; existing items keep their ids.
        menu.Items.Insert(0, new NativeMenuItem("About"));
        menu.NotifyChanged();
        Assert.Contains(signals, s => s.Member == "LayoutUpdated" && s.Body[0].AsUInt32() == icon.MenuModel.Revision);
        Assert.True(icon.MenuModel.Revision > revision);
        Assert.Equal(quitId, icon.MenuModel.GetId(quit));

        // Detaching the menu empties the layout.
        signals.Clear();
        icon.Menu = null;
        Assert.Contains(signals, s => s.Member == "LayoutUpdated");
        Assert.Equal(0, icon.MenuModel.ItemCount);
    }

    [Fact]
    public void Tray_menu_object_answers_properties_and_introspection()
    {
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false);
        var icon = (LinuxSniTrayIcon)provider.Create();

        var version = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.PropertiesInterface, "Get",
            LinuxDBusValue.String(LinuxSniConstants.DBusMenuInterface), LinuxDBusValue.String("Version")));
        Assert.Equal(3u, version.Body[0].Inner!.AsUInt32());

        var all = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.PropertiesInterface, "GetAll",
            LinuxDBusValue.String(LinuxSniConstants.DBusMenuInterface)));
        var names = all.Body[0].Items.Select(e => e.Items[0].AsString()).ToArray();
        Assert.Contains("TextDirection", names);
        Assert.Contains("Status", names);
        Assert.Contains("IconThemePath", names);

        var introspect = icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.MenuObjectPath, LinuxSniConstants.IntrospectableInterface, "Introspect"));
        Assert.Equal(LinuxDBusMenuModel.IntrospectionXml, introspect.Body[0].AsString());

        var unknown = MenuCall(icon, "NotAMethod");
        Assert.Equal("org.freedesktop.DBus.Error.UnknownMethod", unknown.ErrorName);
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
        Assert.True(icon.MenuModel.Revision > revBefore);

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

    static LinuxDBusMessage SniCall(LinuxSniTrayIcon icon, string member) =>
        icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.SniObjectPath, LinuxSniConstants.SniInterface, member,
            LinuxDBusValue.Int32(10), LinuxDBusValue.Int32(20)));

    static string MenuPath(LinuxSniTrayIcon icon) =>
        icon.HandleDBusCall(LinuxDBusMessage.MethodCall(
            icon.ServiceName, LinuxSniConstants.SniObjectPath, LinuxSniConstants.PropertiesInterface, "Get",
            LinuxDBusValue.String(LinuxSniConstants.SniInterface), LinuxDBusValue.String("Menu"))).Body[0].Inner!.AsString();

    [Fact]
    public void Tray_context_menu_call_raises_context_requested_only_without_a_menu()
    {
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false);
        var icon = (LinuxSniTrayIcon)provider.Create();
        int requests = 0, clicks = 0;
        icon.ContextRequested += () => requests++;
        icon.Clicked += () => clicks++;

        Assert.Equal(LinuxDBusMessageType.MethodReturn, SniCall(icon, "ContextMenu").Type);
        Assert.Equal(1, requests);

        // SecondaryActivate 是鼠标中键
        Assert.Equal(LinuxDBusMessageType.MethodReturn, SniCall(icon, "SecondaryActivate").Type);
        Assert.Equal(1, requests);

        icon.Menu = new NativeMenu();
        Assert.Equal(LinuxDBusMessageType.MethodReturn, SniCall(icon, "ContextMenu").Type);
        Assert.Equal(1, requests);
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void Tray_menu_path_opts_out_of_dbusmenu_only_while_the_app_handles_context_requests()
    {
        var signals = new List<LinuxDBusMessage>();
        using var provider = new LinuxSniTrayIconProvider(dispatcher: null, connectToBus: false, signalSink: signals.Add);
        var icon = (LinuxSniTrayIcon)provider.Create();
        icon.DesktopRequiresMenu = false;
        void OnRequested() { }
        int NewMenuSignals() => signals.Count(s => s.Member == "NewMenu");

        // 没有订阅者：保持原来的路径
        Assert.Equal("/MenuBar", MenuPath(icon));
        Assert.Equal(0, NewMenuSignals());

        icon.ContextRequested += OnRequested;
        Assert.Equal("/NO_DBUSMENU", MenuPath(icon));
        Assert.Equal(1, NewMenuSignals());

        icon.Menu = new NativeMenu();
        Assert.Equal("/MenuBar", MenuPath(icon));
        Assert.Equal(2, NewMenuSignals());

        icon.Menu = null;
        Assert.Equal("/NO_DBUSMENU", MenuPath(icon));
        icon.ContextRequested -= OnRequested;
        Assert.Equal("/MenuBar", MenuPath(icon));
        Assert.Equal(4, NewMenuSignals());

        // GNOME 的 AppIndicator 扩展不显示 /NO_DBUSMENU 的图标
        icon.DesktopRequiresMenu = true;
        icon.ContextRequested += OnRequested;
        Assert.Equal("/MenuBar", MenuPath(icon));
        Assert.Equal(4, NewMenuSignals());
    }

    [Theory]
    [InlineData("GNOME", true)]
    [InlineData("ubuntu:GNOME", true)]
    [InlineData("Unity:Unity7:ubuntu", true)]
    [InlineData("KDE", false)]
    [InlineData("sway", false)]
    [InlineData(null, false)]
    public void Gnome_and_unity_require_a_dbusmenu_path(string? currentDesktop, bool expected) =>
        Assert.Equal(expected, LinuxSniConstants.DesktopRequiresMenu(currentDesktop));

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
