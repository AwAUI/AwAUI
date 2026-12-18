using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.X11;

/// <summary>
/// Linux AT-SPI2 无障碍桥（design/10「平台桥」）：纯 C# D-Bus 客户端 + 无障碍总线发现 +
/// <c>/org/a11y/atspi/accessible/*</c> 对象导出 + 按快照版本差分的事件。
/// <para>
/// 连接 / 认证 / Embed 任一步失败时 <see cref="TryCreate"/> 返回 null，窗口的
/// <see cref="WindowImpl.Accessibility"/> 因此为 null，框架不会创建语义树；绝不抛异常。
/// <c>AWAUI_X11_A11Y=0</c> 关闭。
/// </para>
/// <para>
/// 读取线程只做解码，所有方法处理与快照访问都经平台 <see cref="IDispatcher"/> 封送到 UI 线程。
/// </para>
/// </summary>
internal sealed partial class X11AccessibilityBridge : AccessibilityBridge, IDisposable
{
    const string DisableVariable = "AWAUI_X11_A11Y";

    readonly X11Window _window;
    readonly IDispatcher _dispatcher;
    readonly LinuxDBusClient _bus;
    readonly string _uniqueName;
    readonly string _machineId;
    readonly object _gate = new object();

    AccessibilitySnapshot? _snapshot;
    string? _rootId;
    readonly Dictionary<string, string> _pathToId = new Dictionary<string, string>(StringComparer.Ordinal);
    bool _disposed;

    X11AccessibilityBridge(X11Window window, IDispatcher dispatcher, LinuxDBusClient bus, string uniqueName)
    {
        _window = window;
        _dispatcher = dispatcher;
        _bus = bus;
        _uniqueName = uniqueName;
        _machineId = ReadMachineId();
    }

    /// <summary>
    /// 连接无障碍总线并注册应用根；环境变量关闭、非 Linux、总线不可用时返回 null。
    /// </summary>
    public static X11AccessibilityBridge? TryCreate(X11Window window, IDispatcher dispatcher) => TryCreate(window, dispatcher, out _);

    /// <summary>同 <see cref="TryCreate(X11Window, IDispatcher)"/>，并给出连接状态（诊断：connected / disabled / 未连接的原因）。</summary>
    public static X11AccessibilityBridge? TryCreate(X11Window window, IDispatcher dispatcher, out string status)
    {
        status = "unavailable";
        if (window is null || dispatcher is null) return null;
        if (!IsEnabled()) { status = "disabled (" + DisableVariable + ")"; return null; }
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) { status = "unsupported OS"; return null; }

        LinuxDBusClient? client = null;
        try
        {
            // AT_SPI_BUS_ADDRESS 优先，否则经会话总线上的 org.a11y.Bus.GetAddress 发现无障碍总线
            string? a11yAddress = LinuxDBusTransport.ResolveA11yBusAddress(out bool fromEnvironment);
            if (a11yAddress is null) { status = "no AT-SPI bus (org.a11y.Bus GetAddress failed)"; return null; }
            if (!LinuxDBusAddress.TryParse(a11yAddress, out _)) { status = "unparsable AT-SPI bus address"; return null; }

            client = LinuxDBusTransport.TryConnectBus(a11yAddress, Timeout.Infinite, out string? error);
            if (client is null) { status = "AT-SPI bus connect failed" + (error is null ? "" : ": " + error); return null; }

            var bridge = new X11AccessibilityBridge(window, dispatcher, client, client.UniqueName ?? "");
            client.StartReader(bridge.OnIncomingMessage, bridge.OnConnectionClosed);
            bridge.RegisterWithRegistry();
            client = null; // 所有权移交给桥
            status = fromEnvironment ? "connected (" + LinuxDBusTransport.A11yAddressVariable + ")" : "connected";
            return bridge;
        }
        catch (Exception e)
        {
            client?.Dispose();
            status = "failed: " + e.GetType().Name;
            return null;
        }
    }

    /// <summary>是否启用（默认启用；<c>0 / false / off / no</c> 关闭）。</summary>
    public static bool IsEnabled()
    {
        string? value = Environment.GetEnvironmentVariable(DisableVariable);
        if (string.IsNullOrEmpty(value)) return true;
        return !(string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase));
    }

    void RegisterWithRegistry()
    {
        // org.a11y.atspi.Socket.Embed (so)：把应用根挂到 Registry 的根对象下
        var root = LinuxDBusValue.Struct(LinuxDBusValue.String(_uniqueName), LinuxDBusValue.ObjectPath(X11AccessibilityPaths.Root));
        _bus.SendCallNoReply(X11AccessibilityInterfaces.Registry, X11AccessibilityPaths.Root,
            X11AccessibilityInterfaces.Socket, "Embed", root);
    }

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) return;
        List<X11AccessibilityEvent> events;
        lock (_gate)
        {
            if (_disposed) return;
            var previous = _snapshot;
            if (previous is not null && previous.Version == snapshot.Version) return;
            _snapshot = snapshot;
            _rootId = snapshot.RootId;
            BuildIndex(snapshot);
            events = new List<X11AccessibilityEvent>(X11AccessibilityDiff.Compute(previous, snapshot));
        }
        for (int i = 0; i < events.Count; i++)
        {
            try
            {
                Emit(events[i]);
            }
            catch
            {
                // 总线断开时静默降级；窗口的无障碍属性仍保留，避免后续崩溃
            }
        }
    }

    void BuildIndex(AccessibilitySnapshot snapshot)
    {
        _pathToId.Clear();
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            _pathToId[X11AccessibilityPaths.ForNode(node.Id, snapshot.RootId)] = node.Id;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _snapshot = null;
        }
        try { _bus.Dispose(); } catch { }
    }

    void OnIncomingMessage(LinuxDBusMessage message)
    {
        if (_disposed || message is null) return;
        if (message.Type != LinuxDBusMessageType.MethodCall) return;
        if (_dispatcher.CheckAccess()) HandleCall(message);
        else _dispatcher.Post(() => HandleCall(message));
    }

    void OnConnectionClosed(Exception? error)
    {
        // 总线断开后所有发送都会失败并被静默忽略；保留桥对象，窗口属性不变。
    }

    // ---------------------------------------------------------------- 方法分派

    void HandleCall(LinuxDBusMessage call)
    {
        if (_disposed) return;
        try
        {
            string iface = call.Interface ?? "";
            string member = call.Member ?? "";
            if (iface == X11AccessibilityInterfaces.Properties)
            {
                HandleProperties(call);
                return;
            }
            if (iface == X11AccessibilityInterfaces.Introspectable && member == "Introspect")
            {
                SafeReply(call, LinuxDBusValue.String(X11AccessibilityIntrospection.Xml));
                return;
            }
            if (iface == X11AccessibilityInterfaces.Peer)
            {
                HandlePeer(call);
                return;
            }

            if (!TryGetNode(call.Path, out string? nodeId, out var node))
            {
                SafeError(call, "org.freedesktop.DBus.Error.UnknownObject", "Unknown accessible object path.");
                return;
            }

            switch (iface)
            {
                case X11AccessibilityInterfaces.Accessible:
                    HandleAccessible(call, nodeId, node);
                    break;
                case X11AccessibilityInterfaces.Application:
                    HandleApplication(call, node);
                    break;
                case X11AccessibilityInterfaces.Component:
                    HandleComponent(call, nodeId, node);
                    break;
                case X11AccessibilityInterfaces.Action:
                    HandleAction(call, node);
                    break;
                case X11AccessibilityInterfaces.Value:
                    HandleValue(call, node);
                    break;
                case X11AccessibilityInterfaces.Text:
                    HandleText(call, node);
                    break;
                case X11AccessibilityInterfaces.EditableText:
                    HandleEditableText(call, node);
                    break;
                default:
                    SafeError(call, "org.freedesktop.DBus.Error.UnknownInterface",
                        $"Interface '{iface}' is not implemented.");
                    break;
            }
        }
        catch (Exception e)
        {
            SafeError(call, "org.freedesktop.DBus.Error.Failed", e.Message);
        }
    }

    void HandlePeer(LinuxDBusMessage call)
    {
        switch (call.Member)
        {
            case "Ping":
                SafeReply(call);
                break;
            case "GetMachineId":
                SafeReply(call, LinuxDBusValue.String(_machineId));
                break;
            default:
                SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod", "Unknown Peer method.");
                break;
        }
    }

    bool TryGetNode(string? path, out string? nodeId, out AccessibilityNodeSnapshot? node)
    {
        nodeId = null;
        node = null;
        if (string.IsNullOrEmpty(path)) return false;
        lock (_gate)
        {
            if (string.Equals(path, X11AccessibilityPaths.Root, StringComparison.Ordinal))
            {
                nodeId = _rootId;
                if (_rootId is not null) node = _snapshot?.Find(_rootId);
                return true;
            }
            if (!_pathToId.TryGetValue(path!, out nodeId)) return false;
            node = _snapshot?.Find(nodeId);
            return true;
        }
    }

    string RootId
    {
        get { lock (_gate) return _rootId ?? ""; }
    }

    string PathFor(string nodeId) => X11AccessibilityPaths.ForNode(nodeId, RootId);

    int ChildCount(AccessibilityNodeSnapshot? node) => node?.ChildIds.Count ?? 0;

    IReadOnlyList<string> ChildIds(AccessibilityNodeSnapshot? node) => node?.ChildIds ?? Array.Empty<string>();

    LinuxDBusValue Reference(string nodeId) =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(_uniqueName), LinuxDBusValue.ObjectPath(PathFor(nodeId)));

    LinuxDBusValue RootReference() =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(_uniqueName), LinuxDBusValue.ObjectPath(X11AccessibilityPaths.Root));

    LinuxDBusValue RegistryReference() =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(X11AccessibilityInterfaces.Registry),
            LinuxDBusValue.ObjectPath(X11AccessibilityPaths.Root));

    LinuxDBusValue ParentReference(AccessibilityNodeSnapshot? node)
    {
        if (node?.ParentId is string parentId) return Reference(parentId);
        string rootId = RootId;
        if (node is null || node.Id == rootId) return RegistryReference();
        return RootReference();
    }

    static LinuxDBusValue EmptyDictionary() => LinuxDBusValue.EmptyArray("{sv}");

    void SafeReply(LinuxDBusMessage call, params LinuxDBusValue[] body)
    {
        // 处理器回复必须与内省 XML 声明的出参签名一致；不一致是代码缺陷，交给 HandleCall 转成错误回复。
        X11AccessibilityIntrospection.EnsureReplySignature(call.Interface, call.Member,
            X11AccessibilityIntrospection.BodySignature(body));
        try { _bus.Reply(call, body); } catch { }
    }

    void SafeError(LinuxDBusMessage call, string name, string text)
    {
        try { _bus.ReplyError(call, name, text); } catch { }
    }

    // ---------------------------------------------------------------- 事件

    void Emit(X11AccessibilityEvent evt)
    {
        string? rootId;
        lock (_gate) rootId = _rootId;
        string path = X11AccessibilityPaths.ForNode(evt.NodeId, rootId);
        switch (evt)
        {
            case X11StateChangedEvent state:
            {
                string name = X11AccessibilityStates.Name(state.StateBit);
                var variant = LinuxDBusValue.Variant(LinuxDBusValue.Int32(
                    state.StateBit == X11AccessibilityStates.Enabled && state.StateValue ? 1 : 0));
                EmitObject(path, "StateChanged", name, 0, variant);
                break;
            }
            case X11FocusEvent:
                _bus.EmitSignal(path, X11AccessibilityInterfaces.EventFocus, "Focus", EventBody("", 0,
                    LinuxDBusValue.Variant(LinuxDBusValue.Int32(0))));
                break;
            case X11ChildrenChangedEvent children:
            {
                string childPath = X11AccessibilityPaths.ForNode(children.ChildId, rootId);
                var child = LinuxDBusValue.Variant(LinuxDBusValue.Struct(LinuxDBusValue.String(_uniqueName),
                    LinuxDBusValue.ObjectPath(childPath)));
                EmitObject(path, "ChildrenChanged", children.Added ? "add" : "remove", children.Index, child);
                break;
            }
            case X11PropertyChangedEvent prop:
                EmitObject(path, "PropertyChange", prop.Property, 0,
                    LinuxDBusValue.Variant(LinuxDBusValue.String(prop.Value)));
                break;
            case X11TextChangedEvent text:
                EmitObject(path, "TextChanged", "update", text.Index,
                    LinuxDBusValue.Variant(LinuxDBusValue.String(text.Value)));
                break;
            case X11TextCaretMovedEvent caret:
                EmitObject(path, "TextCaretMoved", "", caret.Index, LinuxDBusValue.Variant(LinuxDBusValue.Int32(0)));
                break;
            case X11AnnouncementEvent announce:
                EmitObject(path, "Announcement",
                    announce.Politeness == AccessibilityPoliteness.Assertive ? "assertive" : "polite",
                    0, LinuxDBusValue.Variant(LinuxDBusValue.String(announce.Value)));
                break;
        }
    }

    void EmitObject(string path, string member, string detail1, int detail2, LinuxDBusValue variant)
    {
        _bus.EmitSignal(path, X11AccessibilityInterfaces.EventObject, member,
            EventBody(detail1, detail2, variant));
    }

    /// <summary>
    /// AT-SPI 事件信号体 <c>siiva{sv}</c>：detail1 字符串、一个保留 int、detail2、variant、属性字典。
    /// </summary>
    static LinuxDBusValue[] EventBody(string detail1, int detail2, LinuxDBusValue variant) => new[]
    {
        LinuxDBusValue.String(detail1),
        LinuxDBusValue.Int32(0),
        LinuxDBusValue.Int32(detail2),
        variant,
        EmptyDictionary(),
    };

    static string ReadMachineId()
    {
        string[] paths = { "/etc/machine-id", "/var/lib/dbus/machine-id" };
        for (int i = 0; i < paths.Length; i++)
        {
            try
            {
                if (File.Exists(paths[i]))
                {
                    string value = File.ReadAllText(paths[i]).Trim();
                    if (value.Length > 0) return value;
                }
            }
            catch
            {
                // 读不到就返回空串
            }
        }
        return "";
    }
}
