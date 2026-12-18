using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Linux.Shared;

internal static class LinuxSniConstants
{
    public const string SniObjectPath = "/StatusNotifierItem";
    public const string SniInterface = "org.kde.StatusNotifierItem";
    public const string WatcherService = "org.kde.StatusNotifierWatcher";
    public const string WatcherPath = "/StatusNotifierWatcher";
    public const string WatcherInterface = "org.kde.StatusNotifierWatcher";
    public const string MenuObjectPath = "/MenuBar";
    public const string DBusMenuInterface = "com.canonical.dbusmenu";
    public const string DBusInterface = "org.freedesktop.DBus";
    public const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    public const string IntrospectableInterface = "org.freedesktop.DBus.Introspectable";
    public const string PeerInterface = "org.freedesktop.DBus.Peer";
    public const string WatcherMatchRule =
        "type='signal',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='org.kde.StatusNotifierWatcher'";
}

/// <summary>把 <see cref="Bitmap"/> 像素编码为 StatusNotifierItem 的网络字节序 ARGB32 图像（<c>a(iiay)</c>）。</summary>
internal static class LinuxSniTrayPixmap
{
    /// <summary>把非预乘 RGBA 字节转换为 SNI 规范要求的大端 ARGB32（每像素 <c>[A, R, G, B]</c>）。</summary>
    public static byte[] EncodeRgbaToSniArgb32(byte[] rgba, int width, int height)
    {
        if (rgba is null) throw new ArgumentNullException(nameof(rgba));
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int expected = checked(width * height * 4);
        if (rgba.Length < expected) throw new ArgumentException("RGBA buffer is smaller than width * height * 4.", nameof(rgba));

        var argb = new byte[expected];
        for (int i = 0; i < expected; i += 4)
        {
            argb[i] = rgba[i + 3];     // A（最高字节）
            argb[i + 1] = rgba[i];     // R
            argb[i + 2] = rgba[i + 1]; // G
            argb[i + 3] = rgba[i + 2]; // B（最低字节）
        }
        return argb;
    }

    /// <summary><c>IconPixmap</c> 属性值；没有位图或位图已释放时为空数组。</summary>
    public static LinuxDBusValue ToDBusIconPixmap(Bitmap? bitmap)
    {
        if (bitmap is null || bitmap.IsDisposed || bitmap.Width <= 0 || bitmap.Height <= 0)
            return LinuxDBusValue.EmptyArray("(iiay)");

        byte[] argb = EncodeRgbaToSniArgb32(bitmap.ToRgbaUnpremultiplied(), bitmap.Width, bitmap.Height);
        var entry = LinuxDBusValue.Struct(
            LinuxDBusValue.Int32(bitmap.Width),
            LinuxDBusValue.Int32(bitmap.Height),
            LinuxDBusValue.ByteArray(argb));
        return LinuxDBusValue.Array("(iiay)", new[] { entry });
    }
}

/// <summary>
/// 托盘菜单的 <c>com.canonical.dbusmenu</c> 树模型（纯逻辑，可单测）：由 <see cref="NativeMenu"/> 分配 ID、
/// 转换助记符与快捷键、序列化 <c>GetLayout</c> / <c>GetGroupProperties</c>，并把 <c>Event("clicked")</c>
/// 分发到 <see cref="NativeMenuItem.RaiseClick"/>。
/// </summary>
internal sealed class LinuxDBusMenuTree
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

    public LinuxDBusMenuTree()
    {
        _byId[0] = _root;
    }

    public uint Revision => _revision;

    /// <summary>当前菜单项数（不含根）。</summary>
    public int ItemCount => Math.Max(0, _byId.Count - 1);

    /// <summary>按 <paramref name="menu"/> 重建按 ID 索引的树，并递增 <see cref="Revision"/>。</summary>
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

    /// <summary>按 ID 查菜单项；根或未知 ID 返回 false。</summary>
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

    /// <summary>处理 <c>Event</c>：只有 <c>clicked</c> 触发菜单项（禁用项与分隔符由 <see cref="NativeMenuItem.RaiseClick"/> 自行忽略）。</summary>
    public bool TryDispatchEvent(int id, string? eventId)
    {
        if (!string.Equals(eventId, "clicked", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!TryGetItem(id, out var item) || item is null)
            return false;
        item.RaiseClick();
        return true;
    }

    /// <summary>
    /// 助记符转换：AwAUI 用 <c>&amp;</c> 标记助记符（<c>&amp;&amp;</c> 为字面 &amp;），dbusmenu / GTK 用 <c>_</c>（<c>__</c> 为字面下划线）。
    /// </summary>
    public static string FormatDBusMenuLabel(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string src = text!;
        var sb = new StringBuilder(src.Length);
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '_') sb.Append("__");
            else if (c == '&')
            {
                if (i + 1 < src.Length && src[i + 1] == '&') { sb.Append('&'); i++; }
                else sb.Append('_');
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>把 <c>"Control+Shift+S"</c> 形式的手势拆成 dbusmenu 快捷键记号。</summary>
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

    /// <summary>把节点及其后代序列化为 dbusmenu 布局结构 <c>(ia{sv}av)</c>；未知 ID 返回 null。</summary>
    public LinuxDBusValue? BuildLayoutValue(int parentId, int depth, HashSet<string>? filter = null)
    {
        if (!_byId.TryGetValue(parentId, out var node)) return null;
        return SerializeNode(node, depth, filter);
    }

    /// <summary><c>GetGroupProperties</c> 的结果 <c>a(ia{sv})</c>；未知 ID 被跳过。</summary>
    public LinuxDBusValue BuildGroupPropertiesValue(IReadOnlyList<int> ids, HashSet<string>? filter = null)
    {
        var results = new List<LinuxDBusValue>(ids.Count);
        for (int i = 0; i < ids.Count; i++)
        {
            if (_byId.TryGetValue(ids[i], out var node))
            {
                results.Add(LinuxDBusValue.Struct(
                    LinuxDBusValue.Int32(node.Id),
                    BuildPropertiesDict(node, filter)));
            }
        }
        return LinuxDBusValue.Array("(ia{sv})", results);
    }

    public bool TryBuildPropertyValue(int id, string name, out LinuxDBusValue? value)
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

    LinuxDBusValue SerializeNode(Node node, int depth, HashSet<string>? filter)
    {
        var props = BuildPropertiesDict(node, filter);
        var children = new List<LinuxDBusValue>();
        if (depth != 0)
        {
            int nextDepth = depth < 0 ? -1 : depth - 1;
            for (int i = 0; i < node.Children.Count; i++)
                children.Add(LinuxDBusValue.Variant(SerializeNode(node.Children[i], nextDepth, filter)));
        }
        return LinuxDBusValue.Struct(LinuxDBusValue.Int32(node.Id), props, LinuxDBusValue.Array("v", children));
    }

    static LinuxDBusValue BuildPropertiesDict(Node node, HashSet<string>? filter)
    {
        var props = BuildPropertiesList(node, filter);
        var entries = new List<LinuxDBusValue>(props.Count);
        for (int i = 0; i < props.Count; i++)
            entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(props[i].Key), LinuxDBusValue.Variant(props[i].Value)));
        return LinuxDBusValue.Array("{sv}", entries);
    }

    static List<KeyValuePair<string, LinuxDBusValue>> BuildPropertiesList(Node node, HashSet<string>? filter)
    {
        var list = new List<KeyValuePair<string, LinuxDBusValue>>();
        void Add(string key, LinuxDBusValue val)
        {
            if (filter is null || filter.Count == 0 || filter.Contains(key))
                list.Add(new KeyValuePair<string, LinuxDBusValue>(key, val));
        }

        if (node.Item is null)
        {
            Add("children-display", LinuxDBusValue.String("submenu"));
            return list;
        }

        var item = node.Item;
        if (item.IsSeparator)
        {
            Add("type", LinuxDBusValue.String("separator"));
            Add("visible", LinuxDBusValue.Boolean(true));
            return list;
        }

        Add("type", LinuxDBusValue.String("standard"));
        Add("label", LinuxDBusValue.String(FormatDBusMenuLabel(item.Text)));
        Add("enabled", LinuxDBusValue.Boolean(item.IsEnabled));
        Add("visible", LinuxDBusValue.Boolean(true));

        if (item.IsChecked.HasValue)
        {
            Add("toggle-type", LinuxDBusValue.String("checkmark"));
            Add("toggle-state", LinuxDBusValue.Int32(item.IsChecked.Value ? 1 : 0));
        }

        var shortcut = ParseShortcut(item.Gesture);
        if (shortcut.Count > 0)
        {
            var tokens = new LinuxDBusValue[shortcut.Count];
            for (int i = 0; i < tokens.Length; i++) tokens[i] = LinuxDBusValue.String(shortcut[i]);
            Add("shortcut", LinuxDBusValue.Array("as", new[] { LinuxDBusValue.Array("s", tokens) }));
        }

        if (node.Children.Count > 0 || item.Submenu is not null)
            Add("children-display", LinuxDBusValue.String("submenu"));

        return list;
    }

}

/// <summary>
/// Linux 共享 StatusNotifierItem + com.canonical.dbusmenu 托盘图标实现（X11 / Wayland / GTK 共用），
/// 支持面板重启自动重注册（<c>NameOwnerChanged</c>）。
/// </summary>
internal sealed class LinuxSniTrayIcon : TrayIcon
{
    static int s_nextInstanceId;

    readonly Action<LinuxSniTrayIcon>? _onDisposed;
    readonly IDispatcher? _dispatcher;
    readonly Action<LinuxDBusMessage>? _signalSink;
    readonly LinuxDBusMenuTree _menuTree = new();
    readonly string _serviceName;
    readonly string _itemId;

    LinuxDBusClient? _bus;
    Bitmap? _icon;
    string? _toolTip;
    string? _title;
    NativeMenu? _menu;
    TrayIconClickBehavior _clickBehavior = TrayIconClickBehavior.PlatformDefault;
    bool _isVisible = true;
    bool _registeredWithWatcher;
    int _registerCount;
    bool _disposed;

    internal LinuxSniTrayIcon(
        IDispatcher? dispatcher,
        bool connectToBus,
        Action<LinuxSniTrayIcon>? onDisposed = null,
        Action<LinuxDBusMessage>? signalSink = null)
    {
        _dispatcher = dispatcher;
        _onDisposed = onDisposed;
        _signalSink = signalSink;

        int id = Interlocked.Increment(ref s_nextInstanceId);
        int pid = GetPidSafe();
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
    internal LinuxDBusMenuTree MenuTree => _menuTree;

    public static bool IsWatcherAvailable()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return false;
        using var client = LinuxDBusTransport.TryConnectSessionBus();
        if (client is null) return false;
        try { return client.NameHasOwner(LinuxSniConstants.WatcherService); }
        catch { return false; }
    }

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

    public override TrayIconClickBehavior ClickBehavior
    {
        get => _clickBehavior;
        set => _clickBehavior = value;
    }

    public override bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_disposed || _isVisible == value) return;
            _isVisible = value;
            EmitSniSignal("NewStatus", LinuxDBusValue.String(StatusString));
        }
    }

    internal string StatusString => _isVisible ? "Active" : "Passive";
    internal bool ItemIsMenu => _menu is not null && _clickBehavior == TrayIconClickBehavior.ClickOpensMenu;

    void OnMenuChanged()
    {
        if (!_disposed) RebuildMenuAndEmit();
    }

    void RebuildMenuAndEmit()
    {
        uint rev = _menuTree.Rebuild(_menu);
        EmitMenuSignal("LayoutUpdated", LinuxDBusValue.UInt32(rev), LinuxDBusValue.Int32(0));
    }

    void TryConnectAndRegister()
    {
        var client = LinuxDBusTransport.TryConnectSessionBus();
        if (client is null) return;
        try
        {
            client.RequestName(_serviceName);
            _bus = client;
            _bus.StartReader(OnIncomingBusMessage);
            _bus.AddMatch(LinuxSniConstants.WatcherMatchRule);
            RegisterWithWatcher();
        }
        catch
        {
            client.Dispose();
            _bus = null;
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
            _bus.SendCallNoReply(
                LinuxSniConstants.WatcherService,
                LinuxSniConstants.WatcherPath,
                LinuxSniConstants.WatcherInterface,
                "RegisterStatusNotifierItem",
                LinuxDBusValue.String(_serviceName));
            _registeredWithWatcher = true;
        }
        catch
        {
            _registeredWithWatcher = false;
        }
    }

    void OnIncomingBusMessage(LinuxDBusMessage message)
    {
        if (_disposed) return;

        if (message.Type == LinuxDBusMessageType.Signal)
        {
            HandleIncomingSignal(message);
            return;
        }

        if (message.Type != LinuxDBusMessageType.MethodCall) return;

        void Dispatch()
        {
            if (_disposed || _bus is null) return;
            try
            {
                var reply = HandleDBusCall(message);
                if (reply.Type == LinuxDBusMessageType.Error)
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

    /// <summary>处理 <c>NameOwnerChanged</c>：当 StatusNotifierWatcher 晚启动或重启时重新注册。</summary>
    internal bool HandleIncomingSignal(LinuxDBusMessage signal)
    {
        if (_disposed || signal.Type != LinuxDBusMessageType.Signal) return false;
        if (!string.Equals(signal.Interface, LinuxSniConstants.DBusInterface, StringComparison.Ordinal) ||
            !string.Equals(signal.Member, "NameOwnerChanged", StringComparison.Ordinal))
            return false;

        if (signal.Body.Count < 3) return false;
        string name = signal.Body[0].AsString();
        string newOwner = signal.Body[2].AsString();
        if (!string.Equals(name, LinuxSniConstants.WatcherService, StringComparison.Ordinal))
            return false;

        if (!string.IsNullOrEmpty(newOwner))
        {
            RegisterWithWatcher();
            return true;
        }

        _registeredWithWatcher = false;
        return false;
    }

    /// <summary>纯逻辑的 D-Bus 方法处理（<c>/StatusNotifierItem</c> 与 <c>/MenuBar</c>），返回 MethodReturn 或 Error。</summary>
    public LinuxDBusMessage HandleDBusCall(LinuxDBusMessage call)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if (_disposed)
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.Disconnected", "Tray icon disposed.");

        string path = call.Path ?? "";
        string iface = call.Interface ?? "";
        string member = call.Member ?? "";

        if (iface == LinuxSniConstants.PeerInterface)
        {
            return member == "Ping"
                ? LinuxDBusMessage.MethodReturn(call.Serial)
                : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Peer method '{member}'.");
        }

        if (string.Equals(path, LinuxSniConstants.MenuObjectPath, StringComparison.Ordinal))
            return HandleMenuCall(call, iface, member);

        if (string.Equals(path, LinuxSniConstants.SniObjectPath, StringComparison.Ordinal))
            return HandleSniCall(call, iface, member);

        return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", $"Unknown path '{path}'.");
    }

    LinuxDBusMessage HandleSniCall(LinuxDBusMessage call, string iface, string member)
    {
        if (iface == LinuxSniConstants.IntrospectableInterface && member == "Introspect")
            return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(SniIntrospectionXml));

        if (iface == LinuxSniConstants.PropertiesInterface)
        {
            if (member == "Get" && call.Body.Count >= 2)
            {
                var prop = GetSniProperty(call.Body[1].AsString());
                return prop is not null
                    ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(prop))
                    : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown SNI property '{call.Body[1].AsString()}'.");
            }
            if (member == "GetAll")
                return LinuxDBusMessage.MethodReturn(call.Serial, GetAllSniProperties());
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Properties method '{member}'.");
        }

        if (iface == LinuxSniConstants.SniInterface)
        {
            switch (member)
            {
                case "Activate":
                    OnClicked();
                    return LinuxDBusMessage.MethodReturn(call.Serial);
                case "SecondaryActivate":
                case "ContextMenu":
                case "Scroll":
                    return LinuxDBusMessage.MethodReturn(call.Serial);
            }
        }

        return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown SNI method '{iface}.{member}'.");
    }

    LinuxDBusMessage HandleMenuCall(LinuxDBusMessage call, string iface, string member)
    {
        if (iface == LinuxSniConstants.IntrospectableInterface && member == "Introspect")
            return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(MenuIntrospectionXml));

        if (iface == LinuxSniConstants.PropertiesInterface)
        {
            if (member == "Get" && call.Body.Count >= 2)
            {
                var prop = GetMenuProperty(call.Body[1].AsString());
                return prop is not null
                    ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(prop))
                    : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu property '{call.Body[1].AsString()}'.");
            }
            if (member == "GetAll")
            {
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("{sv}", new[]
                {
                    LinuxDBusValue.DictEntry(LinuxDBusValue.String("Version"), LinuxDBusValue.Variant(LinuxDBusValue.UInt32(3u))),
                    LinuxDBusValue.DictEntry(LinuxDBusValue.String("TextDirection"), LinuxDBusValue.Variant(LinuxDBusValue.String("ltr"))),
                    LinuxDBusValue.DictEntry(LinuxDBusValue.String("Status"), LinuxDBusValue.Variant(LinuxDBusValue.String("normal"))),
                }));
            }
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Properties method '{member}'.");
        }

        if (iface == LinuxSniConstants.DBusMenuInterface)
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
                    return layout is not null
                        ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.UInt32(_menuTree.Revision), layout)
                        : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu id {parentId}.");
                }
                case "GetGroupProperties":
                {
                    var ids = new List<int>();
                    if (call.Body.Count > 0)
                        for (int i = 0; i < call.Body[0].Items.Count; i++) ids.Add(call.Body[0].Items[i].AsInt32());
                    HashSet<string>? filter = null;
                    if (call.Body.Count > 1 && call.Body[1].Items.Count > 0)
                    {
                        filter = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < call.Body[1].Items.Count; i++) filter.Add(call.Body[1].Items[i].AsString());
                    }
                    return LinuxDBusMessage.MethodReturn(call.Serial, _menuTree.BuildGroupPropertiesValue(ids, filter));
                }
                case "GetProperty":
                {
                    int id = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                    string name = call.Body.Count > 1 ? call.Body[1].AsString() : "";
                    return _menuTree.TryBuildPropertyValue(id, name, out var val) && val is not null
                        ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(val))
                        : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown menu property '{name}'.");
                }
                case "Event":
                {
                    int id = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                    string eventId = call.Body.Count > 1 ? call.Body[1].AsString() : "";
                    _menuTree.TryDispatchEvent(id, eventId);
                    return LinuxDBusMessage.MethodReturn(call.Serial);
                }
                case "AboutToShow":
                    return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(false));
            }
        }

        return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown DBusMenu method '{iface}.{member}'.");
    }

    LinuxDBusValue? GetSniProperty(string prop) => prop switch
    {
        "Category" => LinuxDBusValue.String("ApplicationStatus"),
        "Id" => LinuxDBusValue.String(_itemId),
        "Title" => LinuxDBusValue.String(string.IsNullOrEmpty(_title) ? (_toolTip ?? "") : _title!),
        "Status" => LinuxDBusValue.String(StatusString),
        "WindowId" => LinuxDBusValue.UInt32(0u),
        "IconName" => LinuxDBusValue.String(""),
        "IconPixmap" => LinuxSniTrayPixmap.ToDBusIconPixmap(_icon),
        "AttentionIconName" => LinuxDBusValue.String(""),
        "AttentionIconPixmap" => LinuxDBusValue.EmptyArray("(iiay)"),
        "ToolTip" => LinuxDBusValue.Struct(
            LinuxDBusValue.String(""),
            LinuxDBusValue.EmptyArray("(iiay)"),
            LinuxDBusValue.String(_toolTip ?? ""),
            LinuxDBusValue.String("")),
        "ItemIsMenu" => LinuxDBusValue.Boolean(ItemIsMenu),
        "Menu" => LinuxDBusValue.ObjectPath(LinuxSniConstants.MenuObjectPath),
        _ => null,
    };

    LinuxDBusValue GetAllSniProperties()
    {
        string[] names =
        {
            "Category", "Id", "Title", "Status", "WindowId",
            "IconName", "IconPixmap", "AttentionIconName", "AttentionIconPixmap",
            "ToolTip", "ItemIsMenu", "Menu",
        };
        var entries = new List<LinuxDBusValue>(names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            var val = GetSniProperty(names[i]);
            if (val is not null)
                entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(names[i]), LinuxDBusValue.Variant(val)));
        }
        return LinuxDBusValue.Array("{sv}", entries);
    }

    static LinuxDBusValue? GetMenuProperty(string prop) => prop switch
    {
        "Version" => LinuxDBusValue.UInt32(3u),
        "TextDirection" => LinuxDBusValue.String("ltr"),
        "Status" => LinuxDBusValue.String("normal"),
        _ => null,
    };


    void EmitSniSignal(string member, params LinuxDBusValue[] body)
    {
        var sig = LinuxDBusMessage.Signal(LinuxSniConstants.SniObjectPath, LinuxSniConstants.SniInterface, member, body);
        _signalSink?.Invoke(sig);
        if (_bus is not null && !_bus.IsClosed) { try { _bus.Send(sig); } catch { } }
    }

    void EmitMenuSignal(string member, params LinuxDBusValue[] body)
    {
        var sig = LinuxDBusMessage.Signal(LinuxSniConstants.MenuObjectPath, LinuxSniConstants.DBusMenuInterface, member, body);
        _signalSink?.Invoke(sig);
        if (_bus is not null && !_bus.IsClosed) { try { _bus.Send(sig); } catch { } }
    }

    static LinuxDBusValue[] ToArray(IReadOnlyList<LinuxDBusValue> items)
    {
        if (items is LinuxDBusValue[] arr) return arr;
        var res = new LinuxDBusValue[items.Count];
        for (int i = 0; i < items.Count; i++) res[i] = items[i];
        return res;
    }

    static int GetPidSafe()
    {
        try { return Process.GetCurrentProcess().Id; }
        catch { return 0; }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_menu is not null) { _menu.Changed -= OnMenuChanged; _menu = null; }
        _icon = null;
        _registeredWithWatcher = false;
        try { _bus?.Dispose(); } catch { }
        _bus = null;
        _onDisposed?.Invoke(this);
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

/// <summary>StatusNotifierItem 托盘图标工厂（Wayland / GTK 的 <c>TrayIconProvider</c> 服务；X11 在有 watcher 时也用它）。</summary>
internal sealed class LinuxSniTrayIconProvider : TrayIconProvider, IDisposable
{
    readonly IDispatcher? _dispatcher;
    readonly bool _connectToBus;
    readonly Action<LinuxDBusMessage>? _signalSink;
    readonly List<LinuxSniTrayIcon> _icons = new();
    bool _disposed;

    public LinuxSniTrayIconProvider(IDispatcher? dispatcher) : this(dispatcher, connectToBus: true) { }

    /// <summary>测试用：<paramref name="connectToBus"/> 为 false 时离线运行，信号交给 <paramref name="signalSink"/>。</summary>
    internal LinuxSniTrayIconProvider(IDispatcher? dispatcher, bool connectToBus, Action<LinuxDBusMessage>? signalSink = null)
    {
        _dispatcher = dispatcher;
        _connectToBus = connectToBus;
        _signalSink = signalSink;
    }

    internal int ActiveIconCount => _icons.Count;

    public override TrayIcon Create()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(LinuxSniTrayIconProvider));
        var icon = new LinuxSniTrayIcon(_dispatcher, _connectToBus, onDisposed: i => _icons.Remove(i), signalSink: _signalSink);
        _icons.Add(icon);
        return icon;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var icon in _icons.ToArray()) icon.Dispose();
        _icons.Clear();
    }
}
