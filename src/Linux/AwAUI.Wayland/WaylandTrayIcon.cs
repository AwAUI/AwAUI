using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Wayland;

/// <summary>D-Bus constants for freedesktop StatusNotifierItem and com.canonical.dbusmenu.</summary>
internal static class WaylandSniConstants
{
    public const string SniObjectPath = "/StatusNotifierItem";
    public const string SniInterface = "org.kde.StatusNotifierItem";
    public const string WatcherService = "org.kde.StatusNotifierWatcher";
    public const string WatcherPath = "/StatusNotifierWatcher";
    public const string WatcherInterface = "org.kde.StatusNotifierWatcher";
    public const string MenuObjectPath = "/MenuBar";
    public const string DBusMenuInterface = "com.canonical.dbusmenu";
    public const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    public const string IntrospectableInterface = "org.freedesktop.DBus.Introspectable";
    public const string PeerInterface = "org.freedesktop.DBus.Peer";
    public const string DBusInterface = "org.freedesktop.DBus";
    public const string WatcherMatchRule =
        "type='signal',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='org.kde.StatusNotifierWatcher'";
}

/// <summary>Encodes <see cref="Bitmap"/> pixels to StatusNotifierItem ARGB32 network-byte-order pixmaps (<c>a(iiay)</c>).</summary>
internal static class WaylandTrayPixmap
{
    /// <summary>Converts unpremultiplied RGBA bytes into big-endian ARGB32 (<c>[A, R, G, B]</c>) per SNI spec.</summary>
    public static byte[] EncodeRgbaToSniArgb32(byte[] rgba, int width, int height)
    {
        if (rgba is null) throw new ArgumentNullException(nameof(rgba));
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int expected = checked(width * height * 4);
        if (rgba.Length < expected) throw new ArgumentException("RGBA buffer is smaller than width * height * 4.", nameof(rgba));

        var argb = new byte[expected];
        for (int i = 0; i < expected; i += 4)
        {
            argb[i] = rgba[i + 3];     // A (MSB)
            argb[i + 1] = rgba[i];     // R
            argb[i + 2] = rgba[i + 1]; // G
            argb[i + 3] = rgba[i + 2]; // B (LSB)
        }
        return argb;
    }

    public static WaylandDBusValue ToDBusIconPixmap(Bitmap? bitmap)
    {
        if (bitmap is null || bitmap.IsDisposed || bitmap.Width <= 0 || bitmap.Height <= 0)
            return WaylandDBusValue.EmptyArray("(iiay)");

        byte[] rgba = bitmap.ToRgbaUnpremultiplied();
        byte[] argb = EncodeRgbaToSniArgb32(rgba, bitmap.Width, bitmap.Height);
        var entry = WaylandDBusValue.Struct(
            WaylandDBusValue.Int32(bitmap.Width),
            WaylandDBusValue.Int32(bitmap.Height),
            WaylandDBusValue.ByteArray(argb));
        return WaylandDBusValue.Array("(iiay)", new[] { entry });
    }
}

/// <summary>
/// Pure testable <c>com.canonical.dbusmenu</c> tree model built from <see cref="NativeMenu"/>:
/// assigns stable IDs, formats mnemonic labels and shortcuts, serializes <c>GetLayout</c>/<c>GetGroupProperties</c>,
/// and dispatches <c>Event("clicked")</c> to <see cref="NativeMenuItem.RaiseClick"/>.
/// </summary>
internal sealed class WaylandDBusMenuTree
{
    sealed class Node
    {
        public int Id;
        public NativeMenuItem? Item;
        public readonly List<Node> Children = new();
    }

    readonly Dictionary<int, Node> _byId = new();
    Node _root = new() { Id = 0 };
    uint _revision = 1;

    public WaylandDBusMenuTree()
    {
        _byId[0] = _root;
    }

    public uint Revision => _revision;
    public int ItemCount => Math.Max(0, _byId.Count - 1);

    /// <summary>Rebuilds the flat ID-indexed tree from <paramref name="menu"/> and bumps <see cref="Revision"/>.</summary>
    public uint Rebuild(NativeMenu? menu)
    {
        _byId.Clear();
        _root = new Node { Id = 0 };
        _byId[0] = _root;

        int nextId = 1;
        if (menu is not null)
            Populate(_root, menu, ref nextId);

        unchecked { _revision++; }
        if (_revision == 0) _revision = 1;
        return _revision;
    }

    void Populate(Node parent, NativeMenu menu, ref int nextId)
    {
        for (int i = 0; i < menu.Items.Count; i++)
        {
            var item = menu.Items[i];
            if (item is null) continue;
            var node = new Node { Id = nextId++, Item = item };
            parent.Children.Add(node);
            _byId[node.Id] = node;
            if (item.Submenu is { } sub)
                Populate(node, sub, ref nextId);
        }
    }

    public bool TryGetItem(int id, out NativeMenuItem? item)
    {
        if (_byId.TryGetValue(id, out var node) && node.Item is not null)
        {
            item = node.Item;
            return true;
        }
        item = null;
        return false;
    }

    public bool TryDispatchEvent(int id, string? eventId)
    {
        if (!string.Equals(eventId, "clicked", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!TryGetItem(id, out var item) || item is null)
            return false;
        item.RaiseClick();
        return true;
    }

    /// <summary>Converts AwAUI <c>&amp;</c> mnemonic markup to DBusMenu/GTK <c>_</c> mnemonic format.</summary>
    public static string FormatDBusMenuLabel(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string src = text!;
        var sb = new StringBuilder(src.Length);
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '_')
            {
                sb.Append("__");
            }
            else if (c == '&')
            {
                if (i + 1 < src.Length && src[i + 1] == '&')
                {
                    sb.Append('&');
                    i++;
                }
                else
                {
                    sb.Append('_');
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>Parses a gesture string such as <c>"Control+Shift+S"</c> into DBusMenu shortcut tokens.</summary>
    public static IReadOnlyList<string> ParseShortcut(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return Array.Empty<string>();
        string[] parts = gesture!.Split('+');
        var tokens = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            string t = parts[i].Trim();
            if (t.Length > 0) tokens.Add(t);
        }
        return tokens;
    }

    /// <summary>Serializes a node and its descendants as DBusMenu layout struct <c>(ia{sv}av)</c>.</summary>
    public WaylandDBusValue? BuildLayoutValue(int parentId, int recursionDepth, HashSet<string>? propertyNames = null)
    {
        if (!_byId.TryGetValue(parentId, out var node)) return null;
        return SerializeNode(node, recursionDepth, propertyNames);
    }

    /// <summary>Serializes <c>GetGroupProperties</c> result <c>a(ia{sv})</c>.</summary>
    public WaylandDBusValue BuildGroupPropertiesValue(IReadOnlyList<int> ids, HashSet<string>? propertyNames = null)
    {
        var results = new List<WaylandDBusValue>();
        for (int i = 0; i < ids.Count; i++)
        {
            if (_byId.TryGetValue(ids[i], out var node))
            {
                results.Add(WaylandDBusValue.Struct(
                    WaylandDBusValue.Int32(node.Id),
                    BuildPropertiesDict(node, propertyNames)));
            }
        }
        return WaylandDBusValue.Array("(ia{sv})", results);
    }

    public bool TryBuildPropertyValue(int id, string name, out WaylandDBusValue? value)
    {
        value = null;
        if (!_byId.TryGetValue(id, out var node)) return false;
        var props = BuildPropertiesList(node, null);
        for (int i = 0; i < props.Count; i++)
        {
            if (string.Equals(props[i].Key, name, StringComparison.Ordinal))
            {
                value = props[i].Value;
                return true;
            }
        }
        return false;
    }

    WaylandDBusValue SerializeNode(Node node, int depth, HashSet<string>? filter)
    {
        var props = BuildPropertiesDict(node, filter);
        var childVariants = new List<WaylandDBusValue>();
        if (depth != 0)
        {
            int nextDepth = depth < 0 ? -1 : depth - 1;
            for (int i = 0; i < node.Children.Count; i++)
            {
                var childStruct = SerializeNode(node.Children[i], nextDepth, filter);
                childVariants.Add(WaylandDBusValue.Variant(childStruct));
            }
        }

        return WaylandDBusValue.Struct(
            WaylandDBusValue.Int32(node.Id),
            props,
            WaylandDBusValue.Array("v", childVariants));
    }

    WaylandDBusValue BuildPropertiesDict(Node node, HashSet<string>? filter)
    {
        var list = BuildPropertiesList(node, filter);
        var entries = new List<WaylandDBusValue>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            entries.Add(WaylandDBusValue.DictEntry(
                WaylandDBusValue.String(list[i].Key),
                WaylandDBusValue.Variant(list[i].Value)));
        }
        return WaylandDBusValue.Array("{sv}", entries);
    }

    static List<KeyValuePair<string, WaylandDBusValue>> BuildPropertiesList(Node node, HashSet<string>? filter)
    {
        var list = new List<KeyValuePair<string, WaylandDBusValue>>();
        void Add(string key, WaylandDBusValue val)
        {
            if (filter is null || filter.Count == 0 || filter.Contains(key))
                list.Add(new KeyValuePair<string, WaylandDBusValue>(key, val));
        }

        if (node.Item is null)
        {
            Add("children-display", WaylandDBusValue.String("submenu"));
            return list;
        }

        var item = node.Item;
        if (item.IsSeparator)
        {
            Add("type", WaylandDBusValue.String("separator"));
            Add("visible", WaylandDBusValue.Boolean(true));
            return list;
        }

        Add("type", WaylandDBusValue.String("standard"));
        Add("label", WaylandDBusValue.String(FormatDBusMenuLabel(item.Text)));
        Add("enabled", WaylandDBusValue.Boolean(item.IsEnabled));
        Add("visible", WaylandDBusValue.Boolean(true));

        if (item.IsChecked.HasValue)
        {
            Add("toggle-type", WaylandDBusValue.String("checkmark"));
            Add("toggle-state", WaylandDBusValue.Int32(item.IsChecked.Value ? 1 : 0));
        }

        var shortcut = ParseShortcut(item.Gesture);
        if (shortcut.Count > 0)
        {
            var tokens = new List<WaylandDBusValue>(shortcut.Count);
            for (int i = 0; i < shortcut.Count; i++) tokens.Add(WaylandDBusValue.String(shortcut[i]));
            var inner = WaylandDBusValue.Array("s", tokens);
            Add("shortcut", WaylandDBusValue.Array("as", new[] { inner }));
        }

        if (node.Children.Count > 0 || item.Submenu is not null)
            Add("children-display", WaylandDBusValue.String("submenu"));

        return list;
    }
}

/// <summary>
/// Wayland system tray icon implementing freedesktop <c>org.kde.StatusNotifierItem</c> and
/// <c>com.canonical.dbusmenu</c> over D-Bus, with graceful offline fallback when no StatusNotifierWatcher is available.
/// </summary>
internal sealed class WaylandTrayIcon : TrayIcon
{
    static int s_nextInstanceId;

    readonly WaylandTrayIconProvider _provider;
    readonly IDispatcher? _dispatcher;
    readonly Action<WaylandDBusMessage>? _signalSink;
    readonly WaylandDBusMenuTree _menuTree = new();
    readonly string _serviceName;
    readonly string _itemId;

    WaylandDBusClient? _bus;
    Bitmap? _icon;
    string? _toolTip;
    string? _title;
    NativeMenu? _menu;
    TrayIconClickBehavior _clickBehavior = TrayIconClickBehavior.PlatformDefault;
    bool _isVisible = true;
    bool _registeredWithWatcher;
    int _registerCount;
    bool _disposed;

    internal WaylandTrayIcon(
        WaylandTrayIconProvider provider,
        IDispatcher? dispatcher,
        bool connectToBus,
        Action<WaylandDBusMessage>? signalSink = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _dispatcher = dispatcher;
        _signalSink = signalSink;

        int id = Interlocked.Increment(ref s_nextInstanceId);
        int pid = GetProcessIdSafe();
        _serviceName = $"org.kde.StatusNotifierItem-{pid}-{id}";
        _itemId = $"awaui-tray-{pid}-{id}";

        if (connectToBus && RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            TryConnectAndRegister();
    }

    public string ServiceName => _serviceName;
    public string ItemId => _itemId;
    public bool IsRegisteredWithWatcher => _registeredWithWatcher;
    public int RegisterCount => _registerCount;
    public bool IsDisposed => _disposed;
    internal WaylandDBusMenuTree MenuTree => _menuTree;

    public override Bitmap? Icon
    {
        get => _icon;
        set
        {
            if (_disposed) return;
            _icon = value;
            EmitSniSignal("NewIcon");
        }
    }

    public override string? ToolTip
    {
        get => _toolTip;
        set
        {
            if (_disposed) return;
            _toolTip = value;
            EmitSniSignal("NewToolTip");
            if (string.IsNullOrEmpty(_title)) EmitSniSignal("NewTitle");
        }
    }

    public override string? Title
    {
        get => _title;
        set
        {
            if (_disposed) return;
            _title = value;
            EmitSniSignal("NewTitle");
        }
    }

    public override TrayIconClickBehavior ClickBehavior
    {
        get => _clickBehavior;
        set => _clickBehavior = value;
    }

    public override NativeMenu? Menu
    {
        get => _menu;
        set
        {
            if (_disposed || ReferenceEquals(_menu, value)) return;
            if (_menu is not null) _menu.Changed -= OnMenuChanged;
            _menu = value;
            if (_menu is not null) _menu.Changed += OnMenuChanged;
            RebuildMenuAndEmit();
        }
    }

    public override bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_disposed || _isVisible == value) return;
            _isVisible = value;
            EmitSniSignal("NewStatus", WaylandDBusValue.String(StatusString));
        }
    }

    internal string StatusString => _isVisible ? "Active" : "Passive";

    void OnMenuChanged()
    {
        if (!_disposed) RebuildMenuAndEmit();
    }

    void RebuildMenuAndEmit()
    {
        uint rev = _menuTree.Rebuild(_menu);
        EmitMenuSignal("LayoutUpdated", WaylandDBusValue.UInt32(rev), WaylandDBusValue.Int32(0));
    }

    void TryConnectAndRegister()
    {
        WaylandDBusClient? client = null;
        try
        {
            string uid = WaylandDBusUnixSocket.GetUid().ToString(CultureInfo.InvariantCulture);
            string? sessionAddr = WaylandAccessibilityBridge.ResolveSessionBusAddress(uid);
            if (!WaylandDBusAddressParser.TryParse(sessionAddr, out var parsed) || parsed is null) return;
            var stream = WaylandDBusUnixSocket.TryConnect(parsed);
            if (stream is null) return;

            client = new WaylandDBusClient(stream);
            client.Authenticate(uid);
            client.Hello();
            client.RequestName(_serviceName);

            _bus = client;
            client = null;
            _bus.StartReader(OnIncomingBusMessage);
            _bus.SendCallNoReply(
                "org.freedesktop.DBus",
                "/org/freedesktop/DBus",
                WaylandSniConstants.DBusInterface,
                "AddMatch",
                WaylandDBusValue.String(WaylandSniConstants.WatcherMatchRule));

            RegisterWithWatcher();
        }
        catch
        {
            client?.Dispose();
            _registeredWithWatcher = false;
        }
    }

    void RegisterWithWatcher()
    {
        if (_disposed) return;
        _registerCount++;
        if (_bus is null || _bus.IsClosed) return;
        try
        {
            // Register asynchronously (NoReplyExpected) so startup never blocks if watcher is slow or absent.
            _bus.SendCallNoReply(
                WaylandSniConstants.WatcherService,
                WaylandSniConstants.WatcherPath,
                WaylandSniConstants.WatcherInterface,
                "RegisterStatusNotifierItem",
                WaylandDBusValue.String(_serviceName));
            _registeredWithWatcher = true;
        }
        catch
        {
            _registeredWithWatcher = false;
        }
    }

    internal bool HandleIncomingSignal(WaylandDBusMessage message)
    {
        if (_disposed || message.Type != WaylandDBusMessageType.Signal) return false;
        if (!string.Equals(message.Interface, WaylandSniConstants.DBusInterface, StringComparison.Ordinal) ||
            !string.Equals(message.Member, "NameOwnerChanged", StringComparison.Ordinal) ||
            message.Body.Count < 3)
            return false;

        if (!string.Equals(message.Body[0].AsString(), WaylandSniConstants.WatcherService, StringComparison.Ordinal))
            return false;

        if (!string.IsNullOrEmpty(message.Body[2].AsString()))
        {
            RegisterWithWatcher();
            return true;
        }

        _registeredWithWatcher = false;
        return false;
    }

    void OnIncomingBusMessage(WaylandDBusMessage message)
    {
        if (_disposed) return;
        if (message.Type == WaylandDBusMessageType.Signal)
        {
            HandleIncomingSignal(message);
            return;
        }
        if (message.Type != WaylandDBusMessageType.MethodCall) return;
        void Dispatch()
        {
            if (_disposed || _bus is null) return;
            try
            {
                var reply = HandleDBusCall(message);
                if (reply.Type == WaylandDBusMessageType.Error)
                    _bus.ReplyError(message, reply.ErrorName ?? "org.freedesktop.DBus.Error.Failed",
                        reply.Body.Count > 0 ? reply.Body[0].AsString() : "");
                else
                    _bus.Reply(message, ToArray(reply.Body));
            }
            catch (Exception e)
            {
                try { _bus.ReplyError(message, "org.freedesktop.DBus.Error.Failed", e.Message); } catch { }
            }
        }

        if (_dispatcher is null || _dispatcher.CheckAccess()) Dispatch();
        else _dispatcher.Post(Dispatch);
    }

    /// <summary>
    /// Pure testable D-Bus method call handler for both <c>/StatusNotifierItem</c> and <c>/MenuBar</c>.
    /// </summary>
    public WaylandDBusMessage HandleDBusCall(WaylandDBusMessage call)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if (_disposed)
            return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.Disconnected", "Tray icon disposed.");

        string path = call.Path ?? "";
        string iface = call.Interface ?? "";
        string member = call.Member ?? "";

        if (iface == WaylandSniConstants.PeerInterface)
        {
            return member == "Ping"
                ? WaylandDBusMessage.MethodReturn(call.Serial)
                : WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Peer method '{member}'.");
        }

        if (string.Equals(path, WaylandSniConstants.MenuObjectPath, StringComparison.Ordinal))
            return HandleMenuCall(call, iface, member);

        if (string.Equals(path, WaylandSniConstants.SniObjectPath, StringComparison.Ordinal))
            return HandleSniCall(call, iface, member);

        return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", $"Unknown tray object path '{path}'.");
    }

    WaylandDBusMessage HandleSniCall(WaylandDBusMessage call, string iface, string member)
    {
        if (iface == WaylandSniConstants.IntrospectableInterface && member == "Introspect")
            return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.String(SniIntrospectionXml));

        if (iface == WaylandSniConstants.PropertiesInterface)
        {
            if (member == "Get" && call.Body.Count >= 2)
            {
                var prop = GetSniProperty(call.Body[1].AsString());
                return prop is not null
                    ? WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Variant(prop))
                    : WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown SNI property '{call.Body[1].AsString()}'.");
            }
            if (member == "GetAll")
                return WaylandDBusMessage.MethodReturn(call.Serial, GetAllSniProperties());
            return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Properties method '{member}'.");
        }

        if (iface == WaylandSniConstants.SniInterface)
        {
            switch (member)
            {
                case "Activate":
                    OnClicked();
                    return WaylandDBusMessage.MethodReturn(call.Serial);
                case "SecondaryActivate":
                case "ContextMenu":
                case "Scroll":
                    return WaylandDBusMessage.MethodReturn(call.Serial);
            }
        }

        return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown SNI method '{iface}.{member}'.");
    }

    WaylandDBusMessage HandleMenuCall(WaylandDBusMessage call, string iface, string member)
    {
        if (iface == WaylandSniConstants.IntrospectableInterface && member == "Introspect")
            return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.String(MenuIntrospectionXml));

        if (iface == WaylandSniConstants.PropertiesInterface)
        {
            if (member == "Get" && call.Body.Count >= 2)
            {
                var prop = GetMenuProperty(call.Body[1].AsString());
                return prop is not null
                    ? WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Variant(prop))
                    : WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown DBusMenu property '{call.Body[1].AsString()}'.");
            }
            if (member == "GetAll")
            {
                return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Array("{sv}", new[]
                {
                    WaylandDBusValue.DictEntry(WaylandDBusValue.String("Version"), WaylandDBusValue.Variant(WaylandDBusValue.UInt32(3u))),
                    WaylandDBusValue.DictEntry(WaylandDBusValue.String("TextDirection"), WaylandDBusValue.Variant(WaylandDBusValue.String("ltr"))),
                    WaylandDBusValue.DictEntry(WaylandDBusValue.String("Status"), WaylandDBusValue.Variant(WaylandDBusValue.String("normal"))),
                }));
            }
            return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Properties method '{member}'.");
        }

        if (iface == WaylandSniConstants.DBusMenuInterface)
        {
            switch (member)
            {
                case "GetLayout":
                {
                    int parentId = call.Body.Count > 0 ? call.Body[0].AsInt32() : 0;
                    int depth = call.Body.Count > 1 ? call.Body[1].AsInt32() : -1;
                    HashSet<string>? filter = null;
                    if (call.Body.Count > 2 && call.Body[2].Items.Count > 0)
                    {
                        filter = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < call.Body[2].Items.Count; i++)
                            filter.Add(call.Body[2].Items[i].AsString());
                    }
                    var layout = _menuTree.BuildLayoutValue(parentId, depth, filter);
                    if (layout is null)
                        return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu id {parentId}.");
                    return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.UInt32(_menuTree.Revision), layout);
                }
                case "GetGroupProperties":
                {
                    var ids = new List<int>();
                    if (call.Body.Count > 0)
                    {
                        for (int i = 0; i < call.Body[0].Items.Count; i++)
                            ids.Add(call.Body[0].Items[i].AsInt32());
                    }
                    HashSet<string>? filter = null;
                    if (call.Body.Count > 1 && call.Body[1].Items.Count > 0)
                    {
                        filter = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < call.Body[1].Items.Count; i++)
                            filter.Add(call.Body[1].Items[i].AsString());
                    }
                    return WaylandDBusMessage.MethodReturn(call.Serial, _menuTree.BuildGroupPropertiesValue(ids, filter));
                }
                case "GetProperty":
                {
                    int id = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                    string name = call.Body.Count > 1 ? call.Body[1].AsString() : "";
                    if (_menuTree.TryBuildPropertyValue(id, name, out var val) && val is not null)
                        return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Variant(val));
                    return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu property '{name}' on id {id}.");
                }
                case "Event":
                {
                    int id = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                    string eventId = call.Body.Count > 1 ? call.Body[1].AsString() : "";
                    _menuTree.TryDispatchEvent(id, eventId);
                    return WaylandDBusMessage.MethodReturn(call.Serial);
                }
                case "AboutToShow":
                    return WaylandDBusMessage.MethodReturn(call.Serial, WaylandDBusValue.Boolean(false));
            }
        }

        return WaylandDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown DBusMenu method '{iface}.{member}'.");
    }

    WaylandDBusValue? GetSniProperty(string prop) => prop switch
    {
        "Category" => WaylandDBusValue.String("ApplicationStatus"),
        "Id" => WaylandDBusValue.String(_itemId),
        "Title" => WaylandDBusValue.String(string.IsNullOrEmpty(_title) ? (_toolTip ?? "") : _title!),
        "Status" => WaylandDBusValue.String(StatusString),
        "WindowId" => WaylandDBusValue.UInt32(0u),
        "IconName" => WaylandDBusValue.String(""),
        "IconPixmap" => WaylandTrayPixmap.ToDBusIconPixmap(_icon),
        "AttentionIconName" => WaylandDBusValue.String(""),
        "AttentionIconPixmap" => WaylandDBusValue.EmptyArray("(iiay)"),
        "ToolTip" => WaylandDBusValue.Struct(
            WaylandDBusValue.String(""),
            WaylandDBusValue.EmptyArray("(iiay)"),
            WaylandDBusValue.String(_toolTip ?? ""),
            WaylandDBusValue.String("")),
        "ItemIsMenu" => WaylandDBusValue.Boolean(_menu is not null && _clickBehavior == TrayIconClickBehavior.ClickOpensMenu),
        "Menu" => WaylandDBusValue.ObjectPath(WaylandSniConstants.MenuObjectPath),
        _ => null,
    };

    WaylandDBusValue GetAllSniProperties()
    {
        string[] names =
        {
            "Category", "Id", "Title", "Status", "WindowId",
            "IconName", "IconPixmap", "AttentionIconName", "AttentionIconPixmap",
            "ToolTip", "ItemIsMenu", "Menu",
        };
        var entries = new List<WaylandDBusValue>(names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            var val = GetSniProperty(names[i]);
            if (val is not null)
                entries.Add(WaylandDBusValue.DictEntry(WaylandDBusValue.String(names[i]), WaylandDBusValue.Variant(val)));
        }
        return WaylandDBusValue.Array("{sv}", entries);
    }

    static WaylandDBusValue? GetMenuProperty(string prop) => prop switch
    {
        "Version" => WaylandDBusValue.UInt32(3u),
        "TextDirection" => WaylandDBusValue.String("ltr"),
        "Status" => WaylandDBusValue.String("normal"),
        _ => null,
    };

    void EmitSniSignal(string member, params WaylandDBusValue[] body)
    {
        var sig = WaylandDBusMessage.Signal(WaylandSniConstants.SniObjectPath, WaylandSniConstants.SniInterface, member, body);
        _signalSink?.Invoke(sig);
        if (_bus is not null && !_bus.IsClosed)
        {
            try { _bus.Send(sig); } catch { }
        }
    }

    void EmitMenuSignal(string member, params WaylandDBusValue[] body)
    {
        var sig = WaylandDBusMessage.Signal(WaylandSniConstants.MenuObjectPath, WaylandSniConstants.DBusMenuInterface, member, body);
        _signalSink?.Invoke(sig);
        if (_bus is not null && !_bus.IsClosed)
        {
            try { _bus.Send(sig); } catch { }
        }
    }

    static WaylandDBusValue[] ToArray(IReadOnlyList<WaylandDBusValue> items)
    {
        if (items is WaylandDBusValue[] arr) return arr;
        var res = new WaylandDBusValue[items.Count];
        for (int i = 0; i < items.Count; i++) res[i] = items[i];
        return res;
    }

    static int GetProcessIdSafe()
    {
        try { return Process.GetCurrentProcess().Id; }
        catch { return 0; }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_menu is not null)
        {
            _menu.Changed -= OnMenuChanged;
            _menu = null;
        }
        _icon = null;
        _registeredWithWatcher = false;
        try { _bus?.Dispose(); } catch { }
        _bus = null;
        _provider.Remove(this);
    }

    const string SniIntrospectionXml = """
        <!DOCTYPE node PUBLIC "-//freedesktop//DTD D-BUS Object Introspection 1.0//EN"
         "http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd">
        <node>
          <interface name="org.kde.StatusNotifierItem">
            <property name="Category" type="s" access="read"/>
            <property name="Id" type="s" access="read"/>
            <property name="Title" type="s" access="read"/>
            <property name="Status" type="s" access="read"/>
            <property name="WindowId" type="u" access="read"/>
            <property name="IconName" type="s" access="read"/>
            <property name="IconPixmap" type="a(iiay)" access="read"/>
            <property name="AttentionIconName" type="s" access="read"/>
            <property name="AttentionIconPixmap" type="a(iiay)" access="read"/>
            <property name="ToolTip" type="(sa(iiay)ss)" access="read"/>
            <property name="ItemIsMenu" type="b" access="read"/>
            <property name="Menu" type="o" access="read"/>
            <method name="Activate"><arg type="i" direction="in"/><arg type="i" direction="in"/></method>
            <method name="SecondaryActivate"><arg type="i" direction="in"/><arg type="i" direction="in"/></method>
            <method name="ContextMenu"><arg type="i" direction="in"/><arg type="i" direction="in"/></method>
            <method name="Scroll"><arg type="i" direction="in"/><arg type="s" direction="in"/></method>
            <signal name="NewTitle"/>
            <signal name="NewIcon"/>
            <signal name="NewToolTip"/>
            <signal name="NewStatus"><arg type="s"/></signal>
          </interface>
        </node>
        """;

    const string MenuIntrospectionXml = """
        <!DOCTYPE node PUBLIC "-//freedesktop//DTD D-BUS Object Introspection 1.0//EN"
         "http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd">
        <node>
          <interface name="com.canonical.dbusmenu">
            <property name="Version" type="u" access="read"/>
            <property name="TextDirection" type="s" access="read"/>
            <property name="Status" type="s" access="read"/>
            <method name="GetLayout">
              <arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="as" direction="in"/>
              <arg type="u" direction="out"/><arg type="(ia{sv}av)" direction="out"/>
            </method>
            <method name="GetGroupProperties">
              <arg type="ai" direction="in"/><arg type="as" direction="in"/>
              <arg type="a(ia{sv})" direction="out"/>
            </method>
            <method name="GetProperty">
              <arg type="i" direction="in"/><arg type="s" direction="in"/>
              <arg type="v" direction="out"/>
            </method>
            <method name="Event">
              <arg type="i" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="in"/><arg type="u" direction="in"/>
            </method>
            <method name="AboutToShow"><arg type="i" direction="in"/><arg type="b" direction="out"/></method>
            <signal name="LayoutUpdated"><arg type="u"/><arg type="i"/></signal>
          </interface>
        </node>
        """;
}

/// <summary>Factory for Wayland <c>StatusNotifierItem</c> tray icons, exposed via <c>WaylandPlatform.GetService&lt;TrayIconProvider&gt;()</c>.</summary>
internal sealed class WaylandTrayIconProvider : TrayIconProvider, IDisposable
{
    readonly IDispatcher? _dispatcher;
    readonly bool _connectToBus;
    readonly Action<WaylandDBusMessage>? _signalSink;
    readonly List<WaylandTrayIcon> _icons = new();
    bool _disposed;

    public WaylandTrayIconProvider(WaylandPlatform platform)
        : this(platform?.Dispatcher ?? throw new ArgumentNullException(nameof(platform)), connectToBus: true, signalSink: null)
    {
    }

    internal WaylandTrayIconProvider(IDispatcher? dispatcher, bool connectToBus, Action<WaylandDBusMessage>? signalSink = null)
    {
        _dispatcher = dispatcher;
        _connectToBus = connectToBus;
        _signalSink = signalSink;
    }

    internal int ActiveIconCount => _icons.Count;

    public override TrayIcon Create()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WaylandTrayIconProvider));
        var icon = new WaylandTrayIcon(this, _dispatcher, _connectToBus, _signalSink);
        _icons.Add(icon);
        return icon;
    }

    internal void Remove(WaylandTrayIcon icon) => _icons.Remove(icon);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var icon in _icons.ToArray())
            icon.Dispose();
        _icons.Clear();
    }
}
