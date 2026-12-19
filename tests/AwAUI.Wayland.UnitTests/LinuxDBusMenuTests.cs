using System.Collections.Generic;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

/// <summary>
/// Linux 全局菜单（design/59 §4.2）：<c>com.canonical.dbusmenu</c> 的稳定 ID、属性映射、布局序列化、增量信号与方法分发，
/// 以及 <see cref="LinuxNativeMenuBar"/> 的离线行为（无会话总线）。
/// </summary>
public class LinuxDBusMenuTests
{
    const string Path = "/com/canonical/menu/4A00007";

    static NativeMenu SampleMenu(out NativeMenuItem save, out NativeMenuItem wrap, out NativeMenuItem file)
    {
        var fileMenu = new NativeMenu();
        save = new NativeMenuItem("&Save") { Gesture = "Control+S" };
        fileMenu.Items.Add(save);
        fileMenu.Items.Add(NativeMenuItem.Separator());
        fileMenu.Items.Add(new NativeMenuItem("E&xit") { IsEnabled = false });

        var viewMenu = new NativeMenu();
        wrap = new NativeMenuItem("Word_wrap") { IsChecked = true };
        viewMenu.Items.Add(wrap);

        var menu = new NativeMenu();
        file = new NativeMenuItem("&File") { Submenu = fileMenu };
        menu.Items.Add(file);
        menu.Items.Add(new NativeMenuItem("&View") { Submenu = viewMenu });
        return menu;
    }

    static LinuxDBusMessage Call(string member, params LinuxDBusValue[] body)
    {
        var call = LinuxDBusMessage.MethodCall(":1.42", Path, LinuxDBusMenuConstants.DBusMenuInterface, member, body);
        call.Serial = 7;
        return call;
    }

    static Dictionary<string, LinuxDBusValue> Props(LinuxDBusValue dict)
    {
        var map = new Dictionary<string, LinuxDBusValue>();
        foreach (var entry in dict.Items) map[entry.Items[0].AsString()] = entry.Items[1].Inner!;
        return map;
    }

    static LinuxDBusMessage RoundTrip(LinuxDBusMessage message)
    {
        if (message.Serial == 0) message.Serial = 1;
        return LinuxDBusWire.Decode(LinuxDBusWire.Encode(message));
    }

    [Fact]
    public void Labels_use_underscore_mnemonics()
    {
        Assert.Equal("_Save", LinuxDBusMenuModel.FormatLabel("&Save"));
        Assert.Equal("Save && Quit".Replace("&&", "&"), LinuxDBusMenuModel.FormatLabel("Save && Quit"));
        Assert.Equal("Word__wrap", LinuxDBusMenuModel.FormatLabel("Word_wrap"));
        Assert.Equal("E_xit", LinuxDBusMenuModel.FormatLabel("E&xit"));
        Assert.Equal("Trailing", LinuxDBusMenuModel.FormatLabel("Trailing&"));
        Assert.Equal("", LinuxDBusMenuModel.FormatLabel(null));
    }

    [Theory]
    [InlineData("Control+S", new[] { "Control", "S" })]
    [InlineData("Meta+Shift+z", new[] { "Shift", "Super", "Z" })]
    [InlineData("Shift+Control+Alt+Delete", new[] { "Control", "Alt", "Shift", "Delete" })]
    [InlineData("Control++", new[] { "Control", "plus" })]
    [InlineData("Control+-", new[] { "Control", "minus" })]
    [InlineData("Alt+ArrowUp", new[] { "Alt", "Up" })]
    [InlineData("Control+PageDown", new[] { "Control", "Page_Down" })]
    [InlineData("F5", new[] { "F5" })]
    [InlineData("Control+Enter Meta+Enter", new[] { "Control", "Return" })]
    public void Shortcuts_map_to_dbusmenu_chords(string gesture, string[] expected)
    {
        Assert.Equal(expected, LinuxDBusMenuModel.ParseShortcut(gesture));
    }

    [Fact]
    public void Shortcut_without_a_key_is_dropped()
    {
        Assert.Empty(LinuxDBusMenuModel.ParseShortcut("Control+Shift"));
        Assert.Empty(LinuxDBusMenuModel.ParseShortcut("  "));
        Assert.Empty(LinuxDBusMenuModel.ParseShortcut(null));
    }

    [Fact]
    public void Item_properties_follow_the_dbusmenu_spec()
    {
        var model = new LinuxDBusMenuModel();
        var menu = SampleMenu(out var save, out var wrap, out var file);
        Assert.NotNull(model.Rebuild(menu));

        int fileId = model.GetId(file), saveId = model.GetId(save), wrapId = model.GetId(wrap);
        Assert.Equal("submenu", model.GetProperty(0, "children-display")!.AsString());
        Assert.Equal("_File", model.GetProperty(fileId, "label")!.AsString());
        Assert.Equal("submenu", model.GetProperty(fileId, "children-display")!.AsString());

        Assert.Equal("standard", model.GetProperty(saveId, "type")!.AsString());
        Assert.True(model.GetProperty(saveId, "enabled")!.AsBoolean());
        Assert.True(model.GetProperty(saveId, "visible")!.AsBoolean());
        var shortcut = model.GetProperty(saveId, "shortcut")!;
        Assert.Equal("aas", shortcut.Signature);
        Assert.Equal(new[] { "Control", "S" }, new[] { shortcut.Items[0].Items[0].AsString(), shortcut.Items[0].Items[1].AsString() });
        Assert.Null(model.GetProperty(saveId, "toggle-type"));
        Assert.Null(model.GetProperty(saveId, "children-display"));

        Assert.Equal("checkmark", model.GetProperty(wrapId, "toggle-type")!.AsString());
        Assert.Equal(1, model.GetProperty(wrapId, "toggle-state")!.AsInt32());
        Assert.Equal("Word__wrap", model.GetProperty(wrapId, "label")!.AsString());

        // 分隔线与禁用项
        int sepId = saveId + 1, exitId = saveId + 2;
        Assert.Equal("separator", model.GetProperty(sepId, "type")!.AsString());
        Assert.False(model.GetProperty(exitId, "enabled")!.AsBoolean());
    }

    [Fact]
    public void Ids_are_stable_across_rebuilds_and_never_reused()
    {
        var model = new LinuxDBusMenuModel();
        var menu = SampleMenu(out var save, out _, out var file);
        model.Rebuild(menu);
        int saveId = model.GetId(save);
        int fileId = model.GetId(file);
        Assert.Equal(6, model.ItemCount);

        // 插入一项：已有项 ID 不变，新项取新的 ID
        var newItem = new NativeMenuItem("&New");
        file.Submenu!.Items.Insert(0, newItem);
        var update = model.Rebuild(menu);
        Assert.NotNull(update);
        Assert.True(update!.IsLayout);
        Assert.Equal(saveId, model.GetId(save));
        Assert.Equal(fileId, model.GetId(file));
        int newId = model.GetId(newItem);
        Assert.True(newId > 6);

        // 删除再加回：ID 不复用
        file.Submenu.Items.Remove(newItem);
        model.Rebuild(menu);
        Assert.Equal(-1, model.GetId(newItem));
        file.Submenu.Items.Add(newItem);
        model.Rebuild(menu);
        Assert.True(model.GetId(newItem) > newId);
    }

    [Fact]
    public void Property_only_changes_emit_items_properties_updated()
    {
        var model = new LinuxDBusMenuModel();
        var menu = SampleMenu(out var save, out var wrap, out _);
        model.Rebuild(menu);
        uint revision = model.Revision;

        // 没有任何变化：不发信号
        Assert.Null(model.Rebuild(menu));

        save.Text = "&Save All";
        save.Gesture = null;
        wrap.IsChecked = false;
        var update = model.Rebuild(menu);
        Assert.NotNull(update);
        Assert.False(update!.IsLayout);
        Assert.Equal(revision, model.Revision); // 结构不变，修订号不变

        var signal = RoundTrip(model.BuildSignal(Path, update));
        Assert.Equal(LinuxDBusMessageType.Signal, signal.Type);
        Assert.Equal("ItemsPropertiesUpdated", signal.Member);
        Assert.Equal(Path, signal.Path);
        Assert.Equal("a(ia{sv})", signal.Body[0].Signature);
        Assert.Equal("a(ias)", signal.Body[1].Signature);

        var updated = new Dictionary<int, Dictionary<string, LinuxDBusValue>>();
        foreach (var entry in signal.Body[0].Items) updated[entry.Items[0].AsInt32()] = Props(entry.Items[1]);
        Assert.Equal("_Save All", updated[model.GetId(save)]["label"].AsString());
        Assert.Equal(0, updated[model.GetId(wrap)]["toggle-state"].AsInt32());
        Assert.Equal(2, updated.Count);
        Assert.Single(updated[model.GetId(save)]);

        var removed = Assert.Single(signal.Body[1].Items);
        Assert.Equal(model.GetId(save), removed.Items[0].AsInt32());
        Assert.Equal("shortcut", Assert.Single(removed.Items[1].Items).AsString());
    }

    [Fact]
    public void Get_layout_serializes_recursively_and_honours_depth_and_filter()
    {
        var model = new LinuxDBusMenuModel();
        var menu = SampleMenu(out var save, out _, out var file);
        model.Rebuild(menu);

        var reply = RoundTrip(model.HandleCall(Call("GetLayout",
            LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(-1), LinuxDBusValue.EmptyArray("s"))));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, reply.Type);
        Assert.Equal(model.Revision, reply.Body[0].AsUInt32());
        var root = reply.Body[1];
        Assert.Equal("(ia{sv}av)", root.Signature);
        Assert.Equal(0, root.Items[0].AsInt32());
        Assert.Equal(2, root.Items[2].Items.Count);
        var fileNode = root.Items[2].Items[0].Inner!;
        Assert.Equal(model.GetId(file), fileNode.Items[0].AsInt32());
        Assert.Equal("_File", Props(fileNode.Items[1])["label"].AsString());
        var saveNode = fileNode.Items[2].Items[0].Inner!;
        Assert.Equal(model.GetId(save), saveNode.Items[0].AsInt32());

        // depth = 1：只含直接子项（子项不再展开）
        var shallow = model.HandleCall(Call("GetLayout", LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(1), LinuxDBusValue.EmptyArray("s")));
        var shallowFile = shallow.Body[1].Items[2].Items[0].Inner!;
        Assert.Empty(shallowFile.Items[2].Items);

        // 属性过滤
        var filtered = model.HandleCall(Call("GetLayout", LinuxDBusValue.Int32(model.GetId(file)), LinuxDBusValue.Int32(0),
            LinuxDBusValue.Array("s", new[] { LinuxDBusValue.String("label") })));
        var only = Props(filtered.Body[1].Items[1]);
        Assert.Equal(new[] { "label" }, new List<string>(only.Keys).ToArray());

        // 未知父 ID
        var error = model.HandleCall(Call("GetLayout", LinuxDBusValue.Int32(999), LinuxDBusValue.Int32(-1), LinuxDBusValue.EmptyArray("s")));
        Assert.Equal(LinuxDBusMessageType.Error, error.Type);
        Assert.Equal(7u, error.ReplySerial);
    }

    [Fact]
    public void Group_properties_and_get_property_round_trip_on_the_wire()
    {
        var model = new LinuxDBusMenuModel();
        var menu = SampleMenu(out var save, out var wrap, out _);
        model.Rebuild(menu);

        var reply = RoundTrip(model.HandleCall(Call("GetGroupProperties",
            LinuxDBusValue.Array("i", new[] { LinuxDBusValue.Int32(model.GetId(save)), LinuxDBusValue.Int32(12345), LinuxDBusValue.Int32(model.GetId(wrap)) }),
            LinuxDBusValue.EmptyArray("s"))));
        Assert.Equal("a(ia{sv})", reply.Body[0].Signature);
        Assert.Equal(2, reply.Body[0].Items.Count); // 未知 ID 被跳过

        var all = model.HandleCall(Call("GetGroupProperties", LinuxDBusValue.EmptyArray("i"), LinuxDBusValue.EmptyArray("s")));
        Assert.Equal(model.ItemCount + 1, all.Body[0].Items.Count); // 空列表 = 全部（含根）

        var prop = RoundTrip(model.HandleCall(Call("GetProperty", LinuxDBusValue.Int32(model.GetId(save)), LinuxDBusValue.String("label"))));
        Assert.Equal("_Save", prop.Body[0].Inner!.AsString());
        Assert.Equal(LinuxDBusMessageType.Error,
            model.HandleCall(Call("GetProperty", LinuxDBusValue.Int32(model.GetId(save)), LinuxDBusValue.String("nope"))).Type);
    }

    [Fact]
    public void Clicked_events_raise_item_clicks_and_skip_disabled_or_submenus()
    {
        var model = new LinuxDBusMenuModel();
        var menu = SampleMenu(out var save, out _, out var file);
        int saves = 0, files = 0;
        save.Click += () => saves++;
        file.Click += () => files++;
        model.Rebuild(menu);

        var ok = model.HandleCall(Call("Event", LinuxDBusValue.Int32(model.GetId(save)), LinuxDBusValue.String("clicked"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0)));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, ok.Type);
        Assert.Equal(1, saves);

        // hovered / opened 不触发；子菜单头不触发
        model.HandleCall(Call("Event", LinuxDBusValue.Int32(model.GetId(save)), LinuxDBusValue.String("hovered"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0)));
        model.HandleCall(Call("Event", LinuxDBusValue.Int32(model.GetId(file)), LinuxDBusValue.String("clicked"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0)));
        Assert.Equal(1, saves);
        Assert.Equal(0, files);

        // 禁用项（Exit）不触发；未知 ID 报错
        int exitId = model.GetId(save) + 2;
        Assert.True(model.TryGetItem(exitId, out var exit));
        int exits = 0;
        exit!.Click += () => exits++;
        model.HandleCall(Call("Event", LinuxDBusValue.Int32(exitId), LinuxDBusValue.String("clicked"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0)));
        Assert.Equal(0, exits);
        Assert.Equal(LinuxDBusMessageType.Error, model.HandleCall(Call("Event", LinuxDBusValue.Int32(4242), LinuxDBusValue.String("clicked"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0))).Type);

        // EventGroup：返回找不到的 ID
        var group = model.HandleCall(Call("EventGroup", LinuxDBusValue.Array("(isvu)", new[]
        {
            LinuxDBusValue.Struct(LinuxDBusValue.Int32(model.GetId(save)), LinuxDBusValue.String("clicked"),
                LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0)),
            LinuxDBusValue.Struct(LinuxDBusValue.Int32(4242), LinuxDBusValue.String("clicked"),
                LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)), LinuxDBusValue.UInt32(0)),
        })));
        Assert.Equal(2, saves);
        Assert.Equal(4242, Assert.Single(group.Body[0].Items).AsInt32());
    }

    [Fact]
    public void About_to_show_and_object_properties()
    {
        var model = new LinuxDBusMenuModel();
        model.Rebuild(SampleMenu(out _, out _, out var file));

        var show = model.HandleCall(Call("AboutToShow", LinuxDBusValue.Int32(model.GetId(file))));
        Assert.False(show.Body[0].AsBoolean());
        var group = RoundTrip(model.HandleCall(Call("AboutToShowGroup",
            LinuxDBusValue.Array("i", new[] { LinuxDBusValue.Int32(model.GetId(file)), LinuxDBusValue.Int32(4242) }))));
        Assert.Empty(group.Body[0].Items);
        Assert.Equal(4242, Assert.Single(group.Body[1].Items).AsInt32());

        var get = LinuxDBusMessage.MethodCall(":1.42", Path, LinuxDBusMenuConstants.PropertiesInterface, "Get",
            LinuxDBusValue.String(LinuxDBusMenuConstants.DBusMenuInterface), LinuxDBusValue.String("Version"));
        Assert.Equal(3u, model.HandleCall(get).Body[0].Inner!.AsUInt32());
        var getAll = LinuxDBusMessage.MethodCall(":1.42", Path, LinuxDBusMenuConstants.PropertiesInterface, "GetAll",
            LinuxDBusValue.String(LinuxDBusMenuConstants.DBusMenuInterface));
        var props = Props(RoundTrip(model.HandleCall(getAll)).Body[0]);
        Assert.Equal("normal", props["Status"].AsString());
        Assert.Equal("ltr", props["TextDirection"].AsString());

        var introspect = LinuxDBusMessage.MethodCall(":1.42", Path, LinuxDBusMenuConstants.IntrospectableInterface, "Introspect");
        Assert.Contains("com.canonical.dbusmenu", model.HandleCall(introspect).Body[0].AsString());
        Assert.Equal(LinuxDBusMessageType.Error, model.HandleCall(Call("Frobnicate")).Type);
    }

    [Fact]
    public void Self_referencing_submenus_do_not_recurse_forever()
    {
        var menu = new NativeMenu();
        var loop = new NativeMenuItem("Loop") { Submenu = menu };
        menu.Items.Add(loop);
        var model = new LinuxDBusMenuModel();
        model.Rebuild(menu);
        Assert.Equal(1, model.ItemCount);
    }

    [Fact]
    public void Menu_bar_emits_layout_then_property_signals_offline()
    {
        var signals = new List<LinuxDBusMessage>();
        using var bar = new LinuxNativeMenuBar(dispatcher: null, windowId: 0x4A00007, bus: null, signals.Add);
        Assert.Equal(Path, bar.ObjectPath);
        Assert.Null(bar.Menu);

        var menu = SampleMenu(out var save, out _, out _);
        bar.Menu = menu;
        Assert.Same(menu, bar.Menu);
        var layout = Assert.Single(signals);
        Assert.Equal("LayoutUpdated", layout.Member);
        Assert.Equal(Path, layout.Path);
        Assert.Equal(bar.Model.Revision, layout.Body[0].AsUInt32());
        Assert.Equal(0, layout.Body[1].AsInt32());
        Assert.Equal(1, bar.RegisterCount); // 有菜单时登记窗口（离线时只计数）
        Assert.False(bar.IsRegistered);

        save.IsEnabled = false;
        menu.NotifyChanged();
        Assert.Equal(2, signals.Count);
        Assert.Equal("ItemsPropertiesUpdated", signals[1].Member);

        // 路径不对的调用被拒绝；正确路径交给模型
        var wrongPath = LinuxDBusMessage.MethodCall(":1.42", "/other", LinuxDBusMenuConstants.DBusMenuInterface, "GetLayout",
            LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(-1), LinuxDBusValue.EmptyArray("s"));
        Assert.Equal("org.freedesktop.DBus.Error.UnknownObject", bar.HandleDBusCall(wrongPath).ErrorName);
        Assert.Equal(LinuxDBusMessageType.MethodReturn,
            bar.HandleDBusCall(Call("GetLayout", LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(-1), LinuxDBusValue.EmptyArray("s"))).Type);

        // 清空菜单：结构变化，发 LayoutUpdated；之后模型变化不再被监听
        bar.Menu = null;
        Assert.Equal("LayoutUpdated", signals[^1].Member);
        int count = signals.Count;
        menu.NotifyChanged();
        Assert.Equal(count, signals.Count);
    }

    [Fact]
    public void Registrar_restart_is_detected_from_name_owner_changed()
    {
        LinuxDBusMessage Owner(string name, string newOwner) =>
            LinuxDBusMessage.Signal("/org/freedesktop/DBus", "org.freedesktop.DBus", "NameOwnerChanged",
                LinuxDBusValue.String(name), LinuxDBusValue.String(""), LinuxDBusValue.String(newOwner));

        Assert.True(LinuxNativeMenuBar.IsRegistrarRestart(Owner(LinuxDBusMenuConstants.RegistrarService, ":1.99")));
        Assert.False(LinuxNativeMenuBar.IsRegistrarRestart(Owner(LinuxDBusMenuConstants.RegistrarService, "")));
        Assert.False(LinuxNativeMenuBar.IsRegistrarRestart(Owner("org.kde.StatusNotifierWatcher", ":1.99")));
    }

    [Fact]
    public void Disposed_menu_bar_rejects_calls()
    {
        var bar = new LinuxNativeMenuBar(null, 1, null);
        bar.Dispose();
        Assert.Equal("org.freedesktop.DBus.Error.Disconnected", bar.HandleDBusCall(Call("GetLayout")).ErrorName);
        bar.Menu = new NativeMenu();
        Assert.Null(bar.Menu);
    }

    [Fact]
    public void Portal_hotkey_service_validates_arguments_and_reports_support_without_throwing()
    {
        using var service = new LinuxPortalGlobalHotKeyService(new ImmediateDispatcher());
        Assert.Throws<System.ArgumentNullException>(() => service.Register(new GlobalHotKeyGesture(PhysicalKey.KeyK, KeyModifiers.None), null!));
        // 没有会话总线或 portal（测试环境）时安全降级：不支持、注册返回 null
        if (!service.IsSupported)
            Assert.Null(service.Register(new GlobalHotKeyGesture(PhysicalKey.KeyK, KeyModifiers.Control | KeyModifiers.Alt), () => { }));
    }

    [Theory]
    [InlineData(PhysicalKey.KeyK, KeyModifiers.Control | KeyModifiers.Alt, "CTRL+ALT+k")]
    [InlineData(PhysicalKey.Digit3, KeyModifiers.Meta | KeyModifiers.Shift, "SHIFT+LOGO+3")]
    [InlineData(PhysicalKey.F12, KeyModifiers.None, "F12")]
    [InlineData(PhysicalKey.Space, KeyModifiers.Control, "CTRL+space")]
    [InlineData(PhysicalKey.PageDown, KeyModifiers.Alt, "ALT+Next")]
    public void Shortcut_triggers_use_xdg_shortcut_syntax(PhysicalKey key, KeyModifiers modifiers, string expected) =>
        Assert.Equal(expected, LinuxShortcutTrigger.Format(new GlobalHotKeyGesture(key, modifiers)));

    [Fact]
    public void Shortcut_trigger_is_null_for_keys_without_a_keysym()
    {
        Assert.Null(LinuxShortcutTrigger.Format(new GlobalHotKeyGesture(PhysicalKey.IntlRo, KeyModifiers.Control)));
    }

    [Fact]
    public void Portal_settings_parse_appearance_values()
    {
        var settings = LinuxPortalSettings.CreateDetached();
        Assert.Null(settings.PrefersDark);

        Assert.True(settings.Apply("org.freedesktop.appearance", "color-scheme", LinuxDBusValue.UInt32(1)));
        Assert.True(settings.PrefersDark);
        Assert.False(settings.Apply("org.freedesktop.appearance", "color-scheme", LinuxDBusValue.UInt32(1)));
        Assert.True(settings.Apply("org.freedesktop.appearance", "color-scheme", LinuxDBusValue.UInt32(2)));
        Assert.False(settings.PrefersDark);
        Assert.True(settings.Apply("org.freedesktop.appearance", "color-scheme", LinuxDBusValue.UInt32(0)));
        Assert.Null(settings.PrefersDark);

        Assert.True(settings.Apply("org.freedesktop.appearance", "accent-color",
            LinuxDBusValue.Struct(LinuxDBusValue.Double(1), LinuxDBusValue.Double(0.5), LinuxDBusValue.Double(0))));
        Assert.Equal(new Color(1f, 0.5f, 0f), settings.AccentColor);
        // 超出 [0,1] 表示未设置
        Assert.True(settings.Apply("org.freedesktop.appearance", "accent-color",
            LinuxDBusValue.Struct(LinuxDBusValue.Double(-1), LinuxDBusValue.Double(-1), LinuxDBusValue.Double(-1))));
        Assert.Null(settings.AccentColor);

        Assert.True(settings.Apply("org.freedesktop.appearance", "contrast", LinuxDBusValue.UInt32(1)));
        Assert.True(settings.HighContrast);
        Assert.True(settings.Apply("org.gnome.desktop.interface", "enable-animations", LinuxDBusValue.Boolean(false)));
        Assert.True(settings.PrefersReducedMotion);

        // 类型不符或未知键被忽略
        Assert.False(settings.Apply("org.freedesktop.appearance", "color-scheme", LinuxDBusValue.String("dark")));
        Assert.False(settings.Apply("org.example", "x", LinuxDBusValue.UInt32(1)));
    }

    sealed class ImmediateDispatcher : AwAUI.Threading.IDispatcher
    {
        public bool CheckAccess() => true;
        public void Post(System.Action action) => action();
    }
}
