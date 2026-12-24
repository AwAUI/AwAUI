using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Wayland;

/// <summary>
/// Lazy-activated Wayland AT-SPI2 accessibility bridge over D-Bus.
/// <para>
/// <see cref="NeedsUpdates"/> starts <c>false</c> so zero semantic tree snapshots are built while no screen reader
/// or assistive technology is querying the window. On first AT-SPI2 client request (or explicit <see cref="Activate"/>),
/// the bridge activates, pulls the current snapshot from <see cref="AccessibilityBridge.SnapshotFactory"/>, and serves
/// AT-SPI2 Accessible / Application / Component / Action / Value / Text / EditableText queries.
/// </para>
/// <para>
/// Introspection XML and reply signatures come from the shared <see cref="LinuxAtSpiIntrospection"/> (the same contract the
/// X11 bridge serves); every method return is validated against it. Wayland has no global screen coordinates, so
/// <c>ATSPI_COORD_TYPE_SCREEN</c> is answered in window coordinates; window and parent coordinates are exact.
/// </para>
/// </summary>
internal sealed class WaylandAccessibilityBridge : AccessibilityBridge, IDisposable
{
    public const string DisableEnvVar = "AWAUI_WAYLAND_A11Y";

    readonly IDispatcher? _dispatcher;
    readonly LinuxDBusClient? _bus;
    readonly Action<LinuxDBusMessage>? _signalSink;
    readonly Func<double> _scaleProvider;
    readonly Func<string?> _titleProvider;
    readonly Func<bool> _activeProvider;
    readonly string _applicationName;
    readonly string _uniqueName;
    readonly string _machineId;
    readonly object _gate = new();
    readonly Dictionary<string, string> _pathToId = new(StringComparer.Ordinal);

    AccessibilitySnapshot? _snapshot;
    string? _rootId;
    // Numeric id written by the registry through Application.Id (readwrite in the AT-SPI spec).
    int _applicationId;
    volatile bool _activated;
    bool _disposed;

    internal WaylandAccessibilityBridge(
        string uniqueName,
        Func<double>? scaleProvider = null,
        Action<LinuxDBusMessage>? signalSink = null,
        bool activateImmediately = false,
        IDispatcher? dispatcher = null,
        LinuxDBusClient? bus = null,
        Func<string?>? titleProvider = null,
        Func<bool>? activeProvider = null,
        string? applicationName = null)
    {
        _uniqueName = string.IsNullOrEmpty(uniqueName) ? ":1.awaui" : uniqueName;
        _scaleProvider = scaleProvider ?? (static () => 1.0);
        _titleProvider = titleProvider ?? (static () => null);
        _activeProvider = activeProvider ?? (static () => true);
        _applicationName = string.IsNullOrEmpty(applicationName) ? LinuxAtSpiApplicationObject.DefaultName() : applicationName!;
        _signalSink = signalSink;
        _activated = activateImmediately;
        _dispatcher = dispatcher;
        _bus = bus;
        _machineId = ReadMachineId();
    }

    /// <summary>True once an assistive technology client has queried the bridge or <see cref="Activate"/> was called.</summary>
    public override bool NeedsUpdates => _activated && !_disposed;

    /// <summary>Unique D-Bus connection name used in AT-SPI2 object references.</summary>
    public string UniqueName => _uniqueName;

    public bool IsConnectedToBus => _bus is not null && !_bus.IsClosed;

    /// <summary>Checks whether Wayland accessibility is enabled via environment variables.</summary>
    public static bool IsEnabled(Func<string, string?>? envReader = null)
    {
        string? value = (envReader ?? Environment.GetEnvironmentVariable)(DisableEnvVar);
        if (string.IsNullOrEmpty(value)) return true;
        return !(string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Attempts to connect to the AT-SPI2 bus on Linux and register this window's accessible root.
    /// Returns <c>null</c> cleanly when disabled, on non-Linux hosts, or when D-Bus/AT-SPI2 is unavailable.
    /// </summary>
    public static WaylandAccessibilityBridge? TryCreate(WaylandWindow window, IDispatcher dispatcher)
    {
        if (window is null || dispatcher is null) return null;
        if (!IsEnabled()) return null;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return null;

        LinuxDBusClient? client = null;
        try
        {
            // AT_SPI_BUS_ADDRESS 优先，否则经会话总线上的 org.a11y.Bus.GetAddress 发现无障碍总线
            string? a11yAddress = LinuxDBusTransport.ResolveA11yBusAddress(out _);
            if (a11yAddress is null) return null;
            client = LinuxDBusTransport.TryConnectBus(a11yAddress, Timeout.Infinite, out _);
            if (client is null) return null;

            var bridge = new WaylandAccessibilityBridge(
                client.UniqueName ?? "",
                scaleProvider: () => window.RenderScale,
                signalSink: null,
                activateImmediately: false,
                dispatcher: dispatcher,
                bus: client,
                titleProvider: () => window.Title,
                activeProvider: () => window.IsActive);

            client.StartReader(bridge.OnIncomingBusMessage);
            bridge.RegisterWithRegistry();
            client = null;
            return bridge;
        }
        catch
        {
            client?.Dispose();
            return null;
        }
    }

    void RegisterWithRegistry()
    {
        if (_bus is null) return;
        var rootRef = LinuxDBusValue.Struct(
            LinuxDBusValue.String(_uniqueName),
            LinuxDBusValue.ObjectPath(LinuxAtSpiPaths.Root));
        _bus.SendCallNoReply(
            LinuxAtSpiInterfaces.Registry,
            LinuxAtSpiPaths.Root,
            LinuxAtSpiInterfaces.Socket,
            "Embed",
            rootRef);
    }

    /// <summary>Activates the bridge and lazily pulls the initial snapshot if <see cref="AccessibilityBridge.SnapshotFactory"/> is set.</summary>
    public void Activate()
    {
        if (_disposed) return;
        bool wasActive = _activated;
        _activated = true;
        if (!wasActive || _snapshot is null)
        {
            var factory = SnapshotFactory;
            if (factory is not null)
            {
                var snap = factory();
                if (snap is not null) Update(snap);
            }
        }
    }

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) return;
        IReadOnlyList<LinuxAtSpiEvent> diffEvents;
        lock (_gate)
        {
            if (_disposed) return;
            var prev = _snapshot;
            if (prev is not null && prev.Version == snapshot.Version) return;
            _snapshot = snapshot;
            _rootId = snapshot.RootId;
            RebuildPathIndex(snapshot);
            diffEvents = LinuxAtSpiDiff.Compute(prev, snapshot);
        }

        for (int i = 0; i < diffEvents.Count; i++)
            EmitEvent(diffEvents[i]);
    }

    /// <summary>
    /// Looks up a node by its stable AT-SPI2 object path. The window path (the snapshot root) always resolves, with a null
    /// node before the first snapshot; the application object at <see cref="LinuxAtSpiPaths.Root"/> is not a snapshot node.
    /// </summary>
    public bool TryGetNodeByPath(string? path, out AccessibilityNodeSnapshot? node)
    {
        node = null;
        if (string.IsNullOrEmpty(path)) return false;
        lock (_gate)
        {
            if (string.Equals(path, LinuxAtSpiPaths.Window, StringComparison.Ordinal))
            {
                node = _rootId is not null ? _snapshot?.Find(_rootId) : null;
                return true;
            }
            if (!_pathToId.TryGetValue(path!, out string? id)) return false;
            node = _snapshot?.Find(id);
            return node is not null;
        }
    }

    /// <summary>
    /// Pure testable AT-SPI2 D-Bus method call handler. Automatically activates lazy snapshot tracking on first query.
    /// Method returns are checked against the reply signatures advertised by <see cref="LinuxAtSpiIntrospection"/>;
    /// a mismatch is a bridge bug and throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public LinuxDBusMessage HandleDBusCall(LinuxDBusMessage call)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if (_disposed)
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.Disconnected", "Accessibility bridge disposed.");

        Activate();

        string iface = call.Interface ?? "";
        string member = call.Member ?? "";
        var reply = Dispatch(call, iface, member);
        if (reply.Type == LinuxDBusMessageType.MethodReturn)
            LinuxAtSpiIntrospection.EnsureReplySignature(iface, member, LinuxAtSpiIntrospection.BodySignature(reply.Body));
        return reply;
    }

    LinuxDBusMessage Dispatch(LinuxDBusMessage call, string iface, string member)
    {
        // libatspi fetches Cache.GetItems as soon as it discovers the application; an empty cache makes clients query live.
        if (LinuxAtSpiCache.IsCachePath(call.Path))
            return LinuxAtSpiCache.Handle(call, _machineId);
        if (iface == LinuxAtSpiInterfaces.Peer)
            return HandlePeer(call, member);
        if (iface == LinuxAtSpiInterfaces.Introspectable && member == "Introspect")
            return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(LinuxAtSpiIntrospection.Xml));
        // The application object (ROLE_APPLICATION) whose only child is the window (the snapshot root).
        if (IsApplicationPath(call.Path))
        {
            bool hasWindow;
            lock (_gate) hasWindow = _rootId is not null;
            return LinuxAtSpiApplicationObject.Handle(call, _uniqueName, _applicationName, hasWindow, ref _applicationId);
        }
        if (iface == LinuxAtSpiInterfaces.Properties)
            return HandleProperties(call, member);

        if (!TryGetNodeByPath(call.Path, out var node))
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", $"Unknown path '{call.Path}'.");

        return iface switch
        {
            LinuxAtSpiInterfaces.Accessible => HandleAccessible(call, member, node),
            LinuxAtSpiInterfaces.Application => HandleApplication(call, member),
            LinuxAtSpiInterfaces.Component => HandleComponent(call, member, node),
            LinuxAtSpiInterfaces.Action => HandleAction(call, member, node),
            LinuxAtSpiInterfaces.Value => HandleValue(call, member, node),
            LinuxAtSpiInterfaces.Text => HandleText(call, member, node),
            LinuxAtSpiInterfaces.EditableText => HandleEditableText(call, member, node),
            _ => LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownInterface", $"Unknown interface '{iface}'."),
        };
    }

    void OnIncomingBusMessage(LinuxDBusMessage message)
    {
        if (_disposed || message.Type != LinuxDBusMessageType.MethodCall) return;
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

    // ---------------------------------------------------------------- arguments

    // Lenient argument readers: a missing argument or a wrong D-Bus type falls back to the given default.
    static int IntArg(LinuxDBusMessage call, int index, int fallback) =>
        call.Body.Count > index && call.Body[index].Signature == "i" ? call.Body[index].AsInt32() : fallback;

    static uint UIntArg(LinuxDBusMessage call, int index, uint fallback) =>
        call.Body.Count > index && call.Body[index].Signature == "u" ? call.Body[index].AsUInt32() : fallback;

    static string StringArg(LinuxDBusMessage call, int index) =>
        call.Body.Count > index ? call.Body[index].AsString() : "";

    static LinuxDBusMessage UnknownMethod(LinuxDBusMessage call, string iface, string member) =>
        LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown {iface} method '{member}'.");

    static LinuxDBusMessage Return(LinuxDBusMessage call, params LinuxDBusValue[] body) =>
        LinuxDBusMessage.MethodReturn(call.Serial, body);

    static LinuxDBusMessage ReturnBool(LinuxDBusMessage call, bool value) =>
        LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(value));

    // ---------------------------------------------------------------- Peer / Properties

    LinuxDBusMessage HandlePeer(LinuxDBusMessage call, string member) => member switch
    {
        "Ping" => LinuxDBusMessage.MethodReturn(call.Serial),
        "GetMachineId" => LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(_machineId)),
        _ => UnknownMethod(call, "Peer", member),
    };

    LinuxDBusMessage HandleProperties(LinuxDBusMessage call, string member)
    {
        if (!TryGetNodeByPath(call.Path, out var node))
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", "Unknown object.");
        bool isRoot = IsWindowPath(call.Path);

        if (member == "Get" && call.Body.Count >= 2)
        {
            string iface = call.Body[0].AsString();
            string prop = call.Body[1].AsString();
            return LinuxAtSpiProperties.TryGet(iface, prop, node, isRoot, _titleProvider(), _applicationId, () => ParentReference(node),
                    out LinuxDBusValue? value)
                ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(value!))
                : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownProperty", $"Unknown property '{iface}.{prop}'.");
        }
        if (member == "GetAll" && call.Body.Count >= 1)
        {
            string iface = call.Body[0].AsString();
            return LinuxDBusMessage.MethodReturn(call.Serial,
                LinuxAtSpiProperties.All(iface, node, isRoot, _titleProvider(), _applicationId, () => ParentReference(node)));
        }
        if (member == "Set" && call.Body.Count >= 3)
        {
            string iface = call.Body[0].AsString();
            string prop = call.Body[1].AsString();
            if (!LinuxAtSpiProperties.TryParseSet(iface, prop, call.Body[2], out var write,
                    out string errorName, out string errorMessage))
                return LinuxDBusMessage.Error(call.Serial, errorName, errorMessage);
            if (write.Kind == LinuxAtSpiPropertyWriteKind.ApplicationId)
                _applicationId = write.ApplicationId;
            else if (node is not null)
                RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.SetValue, write.Value));
            return LinuxDBusMessage.MethodReturn(call.Serial);
        }
        if (member is "Get" or "GetAll" or "Set")
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Missing arguments for Properties.{member}.");
        return UnknownMethod(call, "Properties", member);
    }

    // ---------------------------------------------------------------- Accessible / Application

    LinuxDBusMessage HandleAccessible(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        switch (member)
        {
            case "GetRole":
                return Return(call,
                    LinuxDBusValue.UInt32((uint)(node is null ? LinuxAtSpiRoles.Frame : LinuxAtSpiMapping.Role(node.Role))));
            case "GetRoleName":
            case "GetLocalizedRoleName":
                return Return(call, LinuxDBusValue.String(node is null ? "frame" : LinuxAtSpiMapping.RoleName(node)));
            case "GetState":
            {
                var st = IsWindowPath(call.Path) ? LinuxAtSpiMapping.WindowStates(node, _activeProvider()) : LinuxAtSpiMapping.States(node);
                return Return(call, LinuxDBusValue.Array("u", new[] { LinuxDBusValue.UInt32(st.Lo), LinuxDBusValue.UInt32(st.Hi) }));
            }
            case "GetChildAtIndex":
            {
                int idx = IntArg(call, 0, -1);
                var children = node?.ChildIds;
                if (children is null || idx < 0 || idx >= children.Count)
                    return Return(call, NullReference());
                return Return(call, NodeReference(children[idx]));
            }
            case "GetChildren":
            {
                var children = node?.ChildIds ?? Array.Empty<string>();
                var refs = new List<LinuxDBusValue>(children.Count);
                for (int i = 0; i < children.Count; i++) refs.Add(NodeReference(children[i]));
                return Return(call, LinuxDBusValue.Array("(so)", refs));
            }
            case "GetIndexInParent":
                return Return(call, LinuxDBusValue.Int32(ComputeIndexInParent(node)));
            case "GetInterfaces":
            {
                var ifaces = LinuxAtSpiMapping.Interfaces(node, node is null && IsWindowPath(call.Path) ? "root" : node?.Role);
                var vals = new List<LinuxDBusValue>(ifaces.Count);
                for (int i = 0; i < ifaces.Count; i++) vals.Add(LinuxDBusValue.String(ifaces[i]));
                return Return(call, LinuxDBusValue.Array("s", vals));
            }
            case "GetAttributes":
                return Return(call, AttributesDict(LinuxAtSpiMapping.Attributes(node)));
            case "GetApplication":
                return Return(call, RootReference());
            case "GetRelationSet":
            {
                var relations = LinuxAtSpiMapping.Relations(node);
                var values = new LinuxDBusValue[relations.Count];
                for (int i = 0; i < relations.Count; i++)
                {
                    var targets = new LinuxDBusValue[relations[i].Targets.Count];
                    for (int t = 0; t < targets.Length; t++) targets[t] = NodeReference(relations[i].Targets[t]);
                    values[i] = LinuxDBusValue.Struct(LinuxDBusValue.UInt32(unchecked((uint)relations[i].Type)),
                        LinuxDBusValue.Array("(so)", targets));
                }
                return Return(call, LinuxDBusValue.Array("(ua(so))", values));
            }
            default:
                return UnknownMethod(call, "Accessible", member);
        }
    }

    static LinuxDBusValue AttributesDict(IReadOnlyList<KeyValuePair<string, string>> attributes)
    {
        var entries = new LinuxDBusValue[attributes.Count];
        for (int i = 0; i < attributes.Count; i++)
            entries[i] = LinuxDBusValue.DictEntry(LinuxDBusValue.String(attributes[i].Key), LinuxDBusValue.String(attributes[i].Value));
        return LinuxDBusValue.Array("{ss}", entries);
    }

    LinuxDBusMessage HandleApplication(LinuxDBusMessage call, string member) => member switch
    {
        // lctype is ignored: the bridge has a single locale.
        "GetLocale" => Return(call, LinuxDBusValue.String(LinuxAtSpiMapping.Locale())),
        // The bridge only talks over the accessibility bus; there is no peer-to-peer address.
        "GetApplicationBusAddress" => Return(call, LinuxDBusValue.String("")),
        _ => UnknownMethod(call, "Application", member),
    };

    // ---------------------------------------------------------------- Component

    LinuxDBusMessage HandleComponent(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        switch (member)
        {
            case "GetExtents":
            {
                Extents(node, UIntArg(call, 0, LinuxAtSpiGeometry.CoordWindow), out int x, out int y, out int w, out int h);
                return Return(call,
                    LinuxDBusValue.Struct(LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y), LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h)));
            }
            case "GetPosition":
            {
                Extents(node, UIntArg(call, 0, LinuxAtSpiGeometry.CoordWindow), out int x, out int y, out _, out _);
                return Return(call, LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y));
            }
            case "GetSize":
            {
                Extents(node, LinuxAtSpiGeometry.CoordWindow, out _, out _, out int w, out int h);
                return Return(call, LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h));
            }
            case "Contains":
            {
                int px = IntArg(call, 0, 0);
                int py = IntArg(call, 1, 0);
                uint coordType = UIntArg(call, 2, LinuxAtSpiGeometry.CoordWindow);
                bool inside = node is not null && !node.IsOffscreen && !LinuxAtSpiMapping.HasState(node, "hidden")
                    && LinuxAtSpiGeometry.Contains(node.Bounds, ParentBounds(node), unchecked((int)coordType),
                        LinuxAtSpiGeometry.WaylandWindowPosition, Scale(), px, py);
                return ReturnBool(call, inside);
            }
            case "GetAccessibleAtPoint":
            {
                int px = IntArg(call, 0, 0);
                int py = IntArg(call, 1, 0);
                uint coordType = UIntArg(call, 2, LinuxAtSpiGeometry.CoordWindow);
                string? hit;
                lock (_gate)
                {
                    hit = _snapshot is null
                        ? null
                        : LinuxAtSpiGeometry.HitTest(_snapshot, unchecked((int)coordType),
                            LinuxAtSpiGeometry.WaylandWindowPosition, Scale(), px, py);
                }
                return Return(call, hit is null ? LinuxAtSpiApplicationObject.WindowReference(_uniqueName) : NodeReference(hit));
            }
            case "GrabFocus":
                return ReturnBool(call, RaiseAction(node, AccessibilityActionKind.Focus));
            case "ScrollTo":
            case "ScrollToPoint":
                return ReturnBool(call, RaiseAction(node, AccessibilityActionKind.ScrollIntoView));
            case "GetLayer":
                return Return(call, LinuxDBusValue.UInt32(0));
            case "GetMDIZOrder":
                return Return(call, LinuxDBusValue.Int16(-1));
            default:
                return UnknownMethod(call, "Component", member);
        }
    }

    double Scale() => _scaleProvider();

    void Extents(AccessibilityNodeSnapshot? node, uint coordType, out int x, out int y, out int width, out int height) =>
        LinuxAtSpiGeometry.ToExtents(node?.Bounds ?? default, ParentBounds(node), unchecked((int)coordType),
            LinuxAtSpiGeometry.WaylandWindowPosition, Scale(), out x, out y, out width, out height);

    Rect? ParentBounds(AccessibilityNodeSnapshot? node)
    {
        if (node?.ParentId is not string parentId) return null;
        lock (_gate) return _snapshot?.Find(parentId)?.Bounds;
    }

    // ---------------------------------------------------------------- Action / Value

    LinuxDBusMessage HandleAction(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        var actions = node?.Actions ?? Array.Empty<AccessibilityActionKind>();
        switch (member)
        {
            case "GetName":
            case "GetLocalizedName":
            {
                var action = LinuxAtSpiMapping.ActionAt(node, IntArg(call, 0, -1));
                return Return(call, LinuxDBusValue.String(action is AccessibilityActionKind kind ? LinuxAtSpiMapping.ActionName(kind) : ""));
            }
            case "GetDescription":
            case "GetKeyBinding":
                return Return(call, LinuxDBusValue.String(""));
            case "GetActions":
            {
                var items = new List<LinuxDBusValue>(actions.Count);
                for (int i = 0; i < actions.Count; i++)
                {
                    items.Add(LinuxDBusValue.Struct(
                        LinuxDBusValue.String(LinuxAtSpiMapping.ActionName(actions[i])),
                        LinuxDBusValue.String(""),
                        LinuxDBusValue.String("")));
                }
                return Return(call, LinuxDBusValue.Array("(sss)", items));
            }
            case "DoAction":
            {
                var action = LinuxAtSpiMapping.ActionAt(node, IntArg(call, 0, -1));
                return ReturnBool(call, action is AccessibilityActionKind kind && RaiseAction(node, kind));
            }
            default:
                return UnknownMethod(call, "Action", member);
        }
    }

    bool RaiseAction(AccessibilityNodeSnapshot? node, AccessibilityActionKind action) =>
        node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, action));

    LinuxDBusMessage HandleValue(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node) =>
        LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod",
            $"The Value interface only exposes properties (got '{member}').");

    // ---------------------------------------------------------------- Text

    LinuxDBusMessage HandleText(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        // Offsets are code points (AT-SPI "characters"); conversion and segmentation live in Shared/LinuxAtSpiText, shared with X11.
        string text = LinuxAtSpiMapping.TextValue(node);
        int length = LinuxAtSpiText.Length(text);
        switch (member)
        {
            case "GetText":
            {
                int start = IntArg(call, 0, 0);
                int end = IntArg(call, 1, -1);
                return Return(call, LinuxDBusValue.String(LinuxAtSpiMapping.SliceText(node, start, end)));
            }
            case "GetTextAtOffset":
                return ReturnRange(call, LinuxAtSpiText.TextAtOffset(text, IntArg(call, 0, -1), UIntArg(call, 1, 0)));
            case "GetTextBeforeOffset":
                return ReturnRange(call, LinuxAtSpiText.TextBeforeOffset(text, IntArg(call, 0, -1), UIntArg(call, 1, 0)));
            case "GetTextAfterOffset":
                return ReturnRange(call, LinuxAtSpiText.TextAfterOffset(text, IntArg(call, 0, -1), UIntArg(call, 1, 0)));
            case "GetStringAtOffset":
                return ReturnRange(call, LinuxAtSpiText.StringAtOffset(text, IntArg(call, 0, -1), UIntArg(call, 1, 0)));
            case "GetCharacterAtOffset":
                return Return(call, LinuxDBusValue.Int32(LinuxAtSpiMapping.CharacterAt(text, IntArg(call, 0, -1))));
            case "GetAttributeValue":
                return Return(call, LinuxDBusValue.String(""));
            case "GetAttributes":
                return Return(call, LinuxDBusValue.EmptyArray("{ss}"), LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(length));
            case "GetDefaultAttributes":
                return Return(call, LinuxDBusValue.EmptyArray("{ss}"));
            case "GetCharacterExtents":
            {
                int offset = IntArg(call, 0, 0);
                uint coordType = UIntArg(call, 1, LinuxAtSpiGeometry.CoordWindow);
                TextExtents(node, length, offset, offset + 1, coordType, out int x, out int y, out int w, out int h);
                return Return(call, LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y), LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h));
            }
            case "GetRangeExtents":
            {
                int start = IntArg(call, 0, 0);
                int end = IntArg(call, 1, 0);
                uint coordType = UIntArg(call, 2, LinuxAtSpiGeometry.CoordWindow);
                TextExtents(node, length, start, end, coordType, out int x, out int y, out int w, out int h);
                return Return(call, LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y), LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h));
            }
            case "GetOffsetAtPoint":
                // Character geometry is not in the snapshot; -1 is the spec's "no character at this point".
                return Return(call, LinuxDBusValue.Int32(-1));
            case "GetNSelections":
                return Return(call, LinuxDBusValue.Int32(LinuxAtSpiMapping.SelectionLength(node) > 0 ? 1 : 0));
            case "GetSelection":
            {
                if (IntArg(call, 0, 0) != 0)
                    return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", "Only one selection is supported.");
                return Return(call, LinuxDBusValue.Int32(LinuxAtSpiMapping.SelectionStart(node)),
                    LinuxDBusValue.Int32(LinuxAtSpiMapping.SelectionEnd(node)));
            }
            // No selection / caret action exists in AccessibilityActionKind yet (same as X11): report failure.
            case "AddSelection":
            case "RemoveSelection":
            case "SetSelection":
            case "SetCaretOffset":
                return ReturnBool(call, false);
            default:
                return UnknownMethod(call, "Text", member);
        }
    }

    static LinuxDBusMessage ReturnRange(LinuxDBusMessage call, LinuxAtSpiTextRange range) =>
        Return(call, LinuxDBusValue.String(range.Text), LinuxDBusValue.Int32(range.Start), LinuxDBusValue.Int32(range.End));

    void TextExtents(AccessibilityNodeSnapshot? node, int textLength, int start, int end, uint coordType,
        out int x, out int y, out int width, out int height)
    {
        var slice = LinuxAtSpiGeometry.TextRangeBounds(node?.Bounds ?? default, textLength, start, end);
        LinuxAtSpiGeometry.ToExtents(slice, ParentBounds(node), unchecked((int)coordType),
            LinuxAtSpiGeometry.WaylandWindowPosition, Scale(), out x, out y, out width, out height);
    }

    // ---------------------------------------------------------------- EditableText

    LinuxDBusMessage HandleEditableText(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        string current = node?.Text?.Value ?? "";
        switch (member)
        {
            case "SetTextContents" when call.Body.Count >= 1:
                return ReturnBool(call, SetNodeText(node, StringArg(call, 0)));
            case "InsertText" when call.Body.Count >= 2:
                // The length argument is redundant: the inserted text is given in full.
                return ReturnBool(call, SetNodeText(node,
                    LinuxAtSpiMapping.InsertText(current, IntArg(call, 0, 0), StringArg(call, 1))));
            case "DeleteText":
                return ReturnBool(call, SetNodeText(node,
                    LinuxAtSpiMapping.DeleteText(current, IntArg(call, 0, 0), IntArg(call, 1, 0))));
            case "CopyText":
                // Clipboard is owned by the host input layer; AT-SPI CopyText has no return value.
                return LinuxDBusMessage.MethodReturn(call.Serial);
            case "CutText":
            case "PasteText":
                // The bridge does not proxy the clipboard.
                return ReturnBool(call, false);
            case "SetTextContents":
            case "InsertText":
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Missing arguments for EditableText.{member}.");
            default:
                return UnknownMethod(call, "EditableText", member);
        }
    }

    bool SetNodeText(AccessibilityNodeSnapshot? node, string value) =>
        node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.SetValue, value));

    static bool IsApplicationPath(string? path) => string.Equals(path, LinuxAtSpiPaths.Root, StringComparison.Ordinal);

    static bool IsWindowPath(string? path) => string.Equals(path, LinuxAtSpiPaths.Window, StringComparison.Ordinal);

    /// <summary>Platform window activation changed: emits the window's active state and window:activate / deactivate.</summary>
    internal void OnWindowActivated(bool active)
    {
        if (_disposed) return;
        foreach (var signal in LinuxAtSpiSignals.WindowActivation(active, _titleProvider()))
        {
            _signalSink?.Invoke(signal);
            if (_bus is not null && !_bus.IsClosed)
            {
                try { _bus.Send(signal); } catch { }
            }
        }
    }

    void EmitEvent(LinuxAtSpiEvent evt)
    {
        var signal = LinuxAtSpiSignals.Build(evt, _rootId, _uniqueName);
        _signalSink?.Invoke(signal);
        if (_bus is not null && !_bus.IsClosed)
        {
            try { _bus.Send(signal); } catch { }
        }
    }

    void RebuildPathIndex(AccessibilitySnapshot snapshot)
    {
        _pathToId.Clear();
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            _pathToId[LinuxAtSpiPaths.ForNode(node.Id, snapshot.RootId)] = node.Id;
        }
    }

    int ComputeIndexInParent(AccessibilityNodeSnapshot? node)
    {
        // The window (the snapshot root) is the application object's only child.
        if (node is not null && node.ParentId is null) return 0;
        if (node?.ParentId is null) return -1;
        lock (_gate)
        {
            var parent = _snapshot?.Find(node.ParentId);
            if (parent is null) return -1;
            for (int i = 0; i < parent.ChildIds.Count; i++)
                if (string.Equals(parent.ChildIds[i], node.Id, StringComparison.Ordinal)) return i;
            return -1;
        }
    }

    LinuxDBusValue NodeReference(string nodeId) =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(_uniqueName), LinuxDBusValue.ObjectPath(LinuxAtSpiPaths.ForNode(nodeId, _rootId)));

    LinuxDBusValue RootReference() =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(_uniqueName), LinuxDBusValue.ObjectPath(LinuxAtSpiPaths.Root));

    static LinuxDBusValue NullReference() =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(""), LinuxDBusValue.ObjectPath("/org/a11y/atspi/null"));

    /// <summary>Parent: the snapshot parent; the window (snapshot root) is a child of the application object.</summary>
    LinuxDBusValue ParentReference(AccessibilityNodeSnapshot? node) =>
        node?.ParentId is string pid ? NodeReference(pid) : RootReference();

    static LinuxDBusValue[] ToArray(IReadOnlyList<LinuxDBusValue> items)
    {
        if (items is LinuxDBusValue[] arr) return arr;
        var res = new LinuxDBusValue[items.Count];
        for (int i = 0; i < items.Count; i++) res[i] = items[i];
        return res;
    }

    static string ReadMachineId()
    {
        string[] paths = { "/etc/machine-id", "/var/lib/dbus/machine-id" };
        for (int i = 0; i < paths.Length; i++)
        {
            try
            {
                if (File.Exists(paths[i]))
                {
                    string v = File.ReadAllText(paths[i]).Trim();
                    if (v.Length > 0) return v;
                }
            }
            catch { }
        }
        return "";
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _activated = false;
            _snapshot = null;
            _pathToId.Clear();
        }
        try { _bus?.Dispose(); } catch { }
    }
}
