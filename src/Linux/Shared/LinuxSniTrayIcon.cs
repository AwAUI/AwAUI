using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    /// <summary>KStatusNotifierItem 约定的“没有 dbusmenu”路径：Plasma 等面板见到它才会在右键时调用 <c>ContextMenu</c>。</summary>
    public const string NoMenuObjectPath = "/NO_DBUSMENU";
    public const string DBusMenuInterface = LinuxDBusMenuConstants.DBusMenuInterface;
    public const string DBusInterface = "org.freedesktop.DBus";
    public const string PropertiesInterface = "org.freedesktop.DBus.Properties";
    public const string IntrospectableInterface = "org.freedesktop.DBus.Introspectable";
    public const string PeerInterface = "org.freedesktop.DBus.Peer";
    public const string WatcherMatchRule =
        "type='signal',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='org.kde.StatusNotifierWatcher'";

    /// <summary>
    /// 向 watcher 注册用的名字。<c>RequestName</c> 答复 1（成为主所有者）或 4（已是所有者）时用 well-known 名字
    /// <c>org.kde.StatusNotifierItem-&lt;pid&gt;-&lt;n&gt;</c>；拿不到这个名字时（例如 Flatpak 沙箱没有 <c>--own-name</c> 权限，
    /// 总线代理以 AccessDenied 拒绝，这里记为 0；或名字已被占用）改用本连接的唯一名：watcher 对非 <c>/</c> 开头的参数
    /// 按“总线名 + /StatusNotifierItem”解析，唯一名同样有效（Qt、libappindicator 在沙箱里也这样注册）。
    /// 没有唯一名时仍用 well-known 名字。
    /// </summary>
    public static string RegistrationName(uint requestNameReply, string wellKnownName, string? uniqueName) =>
        requestNameReply is 1u or 4u || string.IsNullOrEmpty(uniqueName) ? wellKnownName : uniqueName!;

    /// <summary>
    /// 桌面（<c>XDG_CURRENT_DESKTOP</c>）是否要求图标一定带 dbusmenu。GNOME 的 AppIndicator 扩展把
    /// <see cref="NoMenuObjectPath"/> 当作属性未就绪，图标完全不显示，它也从不调用 <c>ContextMenu</c>；Unity 的指示器同样只认 dbusmenu。
    /// </summary>
    public static bool DesktopRequiresMenu(string? currentDesktop) =>
        currentDesktop is not null &&
        (currentDesktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase) ||
         currentDesktop.Contains("Unity", StringComparison.OrdinalIgnoreCase));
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
/// Linux 共享 StatusNotifierItem + com.canonical.dbusmenu 托盘图标实现（X11 / Wayland / GTK 共用），
/// 支持面板重启自动重注册（<c>NameOwnerChanged</c>）。
/// <para>
/// 上下文菜单由与原生菜单栏相同的 <see cref="LinuxDBusMenuModel"/> 提供：稳定 ID、按结构 / 属性差异发出
/// <c>LayoutUpdated</c> 或 <c>ItemsPropertiesUpdated</c>，并处理 GetLayout / GetGroupProperties / GetProperty /
/// Event / EventGroup / AboutToShow / AboutToShowGroup。
/// </para>
/// </summary>
internal sealed class LinuxSniTrayIcon : TrayIcon
{
    static int s_nextInstanceId;

    readonly Action<LinuxSniTrayIcon>? _onDisposed;
    readonly IDispatcher? _dispatcher;
    readonly Action<LinuxDBusMessage>? _signalSink;
    readonly LinuxDBusMenuModel _menuModel = new();
    readonly string _serviceName;
    readonly string _itemId;
    // 实际向 watcher 注册的名字：拥有的 well-known 名字，或拿不到它时的唯一连接名
    string _registrationName;

    LinuxDBusClient? _bus;
    Bitmap? _icon;
    string? _toolTip;
    string? _title;
    NativeMenu? _menu;
    TrayIconClickBehavior _clickBehavior = TrayIconClickBehavior.PlatformDefault;
    bool _isVisible = true;
    bool _desktopRequiresMenu = LinuxSniConstants.DesktopRequiresMenu(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));
    string _menuPath = LinuxSniConstants.MenuObjectPath;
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
        _registrationName = _serviceName;
        _itemId = $"awaui-tray-{pid}-{id}";

        if (connectToBus && RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            TryConnectAndRegister();
    }

    public string ServiceName => _serviceName;
    /// <summary>向 watcher 注册的名字（<see cref="LinuxSniConstants.RegistrationName"/>）。</summary>
    public string RegistrationName => _registrationName;
    public string ItemId => _itemId;
    public bool IsRegisteredWithWatcher => _registeredWithWatcher;
    public int RegisterCount => _registerCount;
    public bool IsDisposed => _disposed;
    internal LinuxDBusMenuModel MenuModel => _menuModel;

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
            UpdateMenuPath();
        }
    }

    /// <summary>见 <see cref="LinuxSniConstants.DesktopRequiresMenu"/>；测试可以改写。</summary>
    internal bool DesktopRequiresMenu
    {
        get => _desktopRequiresMenu;
        set
        {
            _desktopRequiresMenu = value;
            UpdateMenuPath();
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

    protected override void OnContextRequestedHandlersChanged() => UpdateMenuPath();

    /// <summary>
    /// 应用自己处理右键（没有菜单且订阅了 ContextRequested）时，<c>Menu</c> 属性改报 <see cref="LinuxSniConstants.NoMenuObjectPath"/>，
    /// 否则面板只会去取空的 dbusmenu。变化时发 <c>NewMenu</c>，Plasma 据此重新读取。没有订阅者时保持原来的路径。
    /// </summary>
    void UpdateMenuPath()
    {
        if (_disposed) return;
        string path = _menu is null && HasContextRequestedHandlers && !_desktopRequiresMenu
            ? LinuxSniConstants.NoMenuObjectPath
            : LinuxSniConstants.MenuObjectPath;
        if (path == _menuPath) return;
        _menuPath = path;
        EmitSniSignal("NewMenu");
    }

    void OnMenuChanged()
    {
        if (!_disposed) RebuildMenuAndEmit();
    }

    void RebuildMenuAndEmit()
    {
        // 结构变化 → LayoutUpdated(revision, 0)；只有属性变化 → ItemsPropertiesUpdated；没有变化时不发信号
        var update = _menuModel.Rebuild(_menu);
        if (update is not null)
            EmitSignal(_menuModel.BuildSignal(LinuxSniConstants.MenuObjectPath, update));
    }

    void TryConnectAndRegister()
    {
        var client = LinuxDBusTransport.TryConnectSessionBus();
        if (client is null) return;
        try
        {
            uint owned = client.RequestName(_serviceName);
            _registrationName = LinuxSniConstants.RegistrationName(owned, _serviceName, client.UniqueName);
            if (!ReferenceEquals(_registrationName, _serviceName))
                LinuxDiagnosticsLog.Write("Tray", $"Could not own {_serviceName} (RequestName -> {owned}); registering the unique name {_registrationName}.");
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
                LinuxDBusValue.String(_registrationName));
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
            return HandleMenuCall(call);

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
                case "ContextMenu":
                    OnContextRequested();
                    return LinuxDBusMessage.MethodReturn(call.Serial);
                case "SecondaryActivate": // 规范中是鼠标中键，不是右键
                case "Scroll":
                    return LinuxDBusMessage.MethodReturn(call.Serial);
            }
        }

        return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown SNI method '{iface}.{member}'.");
    }

    // /MenuBar 上的 dbusmenu、Properties、Introspectable 调用全部交给共享模型（Event("clicked") 同步触发菜单项）
    LinuxDBusMessage HandleMenuCall(LinuxDBusMessage call) => _menuModel.HandleCall(call);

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
        "Menu" => LinuxDBusValue.ObjectPath(_menuPath),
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

    void EmitSniSignal(string member, params LinuxDBusValue[] body) =>
        EmitSignal(LinuxDBusMessage.Signal(LinuxSniConstants.SniObjectPath, LinuxSniConstants.SniInterface, member, body));

    void EmitSignal(LinuxDBusMessage sig)
    {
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
            <signal name="NewMenu"/>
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
