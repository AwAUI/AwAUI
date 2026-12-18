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
/// </summary>
internal sealed class WaylandAccessibilityBridge : AccessibilityBridge, IDisposable
{
    public const string DisableEnvVar = "AWAUI_WAYLAND_A11Y";

    readonly IDispatcher? _dispatcher;
    readonly LinuxDBusClient? _bus;
    readonly Action<LinuxDBusMessage>? _signalSink;
    readonly Func<double> _scaleProvider;
    readonly string _uniqueName;
    readonly string _machineId;
    readonly object _gate = new();
    readonly Dictionary<string, string> _pathToId = new(StringComparer.Ordinal);

    AccessibilitySnapshot? _snapshot;
    string? _rootId;
    volatile bool _activated;
    bool _disposed;

    internal WaylandAccessibilityBridge(
        string uniqueName,
        Func<double>? scaleProvider = null,
        Action<LinuxDBusMessage>? signalSink = null,
        bool activateImmediately = false,
        IDispatcher? dispatcher = null,
        LinuxDBusClient? bus = null)
    {
        _uniqueName = string.IsNullOrEmpty(uniqueName) ? ":1.awaui" : uniqueName;
        _scaleProvider = scaleProvider ?? (static () => 1.0);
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
                bus: client);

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

    /// <summary>Looks up a node by its stable AT-SPI2 object path.</summary>
    public bool TryGetNodeByPath(string? path, out AccessibilityNodeSnapshot? node)
    {
        node = null;
        if (string.IsNullOrEmpty(path)) return false;
        lock (_gate)
        {
            if (string.Equals(path, LinuxAtSpiPaths.Root, StringComparison.Ordinal))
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
    /// </summary>
    public LinuxDBusMessage HandleDBusCall(LinuxDBusMessage call)
    {
        if (call is null) throw new ArgumentNullException(nameof(call));
        if (_disposed)
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.Disconnected", "Accessibility bridge disposed.");

        Activate();

        string iface = call.Interface ?? "";
        string member = call.Member ?? "";

        if (iface == LinuxAtSpiInterfaces.Peer)
            return HandlePeer(call, member);
        if (iface == LinuxAtSpiInterfaces.Introspectable && member == "Introspect")
            return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(IntrospectionXml));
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

    LinuxDBusMessage HandlePeer(LinuxDBusMessage call, string member) => member switch
    {
        "Ping" => LinuxDBusMessage.MethodReturn(call.Serial),
        "GetMachineId" => LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(_machineId)),
        _ => LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Peer method '{member}'."),
    };

    LinuxDBusMessage HandleProperties(LinuxDBusMessage call, string member)
    {
        if (!TryGetNodeByPath(call.Path, out var node))
            return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownObject", "Unknown object.");

        if (member == "Get" && call.Body.Count >= 2)
        {
            string iface = call.Body[0].AsString();
            string prop = call.Body[1].AsString();
            var value = GetPropertyValue(iface, prop, node);
            return value is not null
                ? LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Variant(value))
                : LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.InvalidArgs", $"Unknown property '{iface}.{prop}'.");
        }
        if (member == "GetAll" && call.Body.Count >= 1)
        {
            string iface = call.Body[0].AsString();
            return LinuxDBusMessage.MethodReturn(call.Serial, GetAllProperties(iface, node));
        }
        return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Properties method '{member}'.");
    }

    LinuxDBusValue? GetPropertyValue(string iface, string prop, AccessibilityNodeSnapshot? node)
    {
        if (iface == LinuxAtSpiInterfaces.Accessible)
        {
            return prop switch
            {
                "Name" => LinuxDBusValue.String(node?.Name ?? ""),
                "Description" => LinuxDBusValue.String(node?.Description ?? ""),
                "Parent" => ParentReference(node),
                "ChildCount" => LinuxDBusValue.Int32(node?.ChildIds.Count ?? 0),
                "AccessibleId" => LinuxDBusValue.String(node?.Id ?? ""),
                _ => null,
            };
        }
        if (iface == LinuxAtSpiInterfaces.Application)
        {
            return prop switch
            {
                "ToolkitName" => LinuxDBusValue.String("AwAUI"),
                "Version" => LinuxDBusValue.String("0.1.0"),
                "AtspiVersion" => LinuxDBusValue.String("2.1"),
                "Id" => LinuxDBusValue.Int32(0),
                _ => null,
            };
        }
        if (iface == LinuxAtSpiInterfaces.Action && prop == "NActions")
            return LinuxDBusValue.Int32(node?.Actions.Count ?? 0);
        if (iface == LinuxAtSpiInterfaces.Text)
        {
            return prop switch
            {
                "CharacterCount" => LinuxDBusValue.Int32((node?.Text?.Value ?? node?.Value ?? "").Length),
                "CaretOffset" => LinuxDBusValue.Int32(node?.Text?.SelectionFocus ?? 0),
                _ => null,
            };
        }
        if (iface == LinuxAtSpiInterfaces.Value)
        {
            return prop switch
            {
                "CurrentValue" => LinuxDBusValue.Double(LinuxAtSpiMapping.Number(node) ?? 0.0),
                "MinimumValue" => LinuxDBusValue.Double(0.0),
                "MaximumValue" => LinuxDBusValue.Double(100.0),
                "MinimumIncrement" => LinuxDBusValue.Double(1.0),
                _ => null,
            };
        }
        return null;
    }

    LinuxDBusValue GetAllProperties(string iface, AccessibilityNodeSnapshot? node)
    {
        var entries = new List<LinuxDBusValue>();
        void Add(string name)
        {
            var v = GetPropertyValue(iface, name, node);
            if (v is not null)
                entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(name), LinuxDBusValue.Variant(v)));
        }

        if (iface == LinuxAtSpiInterfaces.Accessible)
        {
            Add("Name"); Add("Description"); Add("Parent"); Add("ChildCount"); Add("AccessibleId");
        }
        else if (iface == LinuxAtSpiInterfaces.Application)
        {
            Add("ToolkitName"); Add("Version"); Add("AtspiVersion"); Add("Id");
        }
        else if (iface == LinuxAtSpiInterfaces.Action)
        {
            Add("NActions");
        }
        else if (iface == LinuxAtSpiInterfaces.Text)
        {
            Add("CharacterCount"); Add("CaretOffset");
        }
        else if (iface == LinuxAtSpiInterfaces.Value)
        {
            Add("CurrentValue"); Add("MinimumValue"); Add("MaximumValue"); Add("MinimumIncrement");
        }
        return LinuxDBusValue.Array("{sv}", entries);
    }

    LinuxDBusMessage HandleAccessible(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        switch (member)
        {
            case "GetRole":
                return LinuxDBusMessage.MethodReturn(call.Serial,
                    LinuxDBusValue.UInt32((uint)(node is null ? LinuxAtSpiRoles.Frame : LinuxAtSpiMapping.Role(node.Role))));
            case "GetRoleName":
            case "GetLocalizedRoleName":
                return LinuxDBusMessage.MethodReturn(call.Serial,
                    LinuxDBusValue.String(node is null ? "frame" : LinuxAtSpiMapping.RoleName(node)));
            case "GetState":
            {
                var st = LinuxAtSpiMapping.States(node);
                return LinuxDBusMessage.MethodReturn(call.Serial,
                    LinuxDBusValue.Array("u", new[] { LinuxDBusValue.UInt32(st.Lo), LinuxDBusValue.UInt32(st.Hi) }));
            }
            case "GetChildAtIndex":
            {
                int idx = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                var children = node?.ChildIds;
                if (children is null || idx < 0 || idx >= children.Count)
                    return LinuxDBusMessage.MethodReturn(call.Serial, NullReference());
                return LinuxDBusMessage.MethodReturn(call.Serial, NodeReference(children[idx]));
            }
            case "GetChildren":
            {
                var children = node?.ChildIds ?? Array.Empty<string>();
                var refs = new List<LinuxDBusValue>(children.Count);
                for (int i = 0; i < children.Count; i++) refs.Add(NodeReference(children[i]));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("(so)", refs));
            }
            case "GetIndexInParent":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Int32(ComputeIndexInParent(node)));
            case "GetInterfaces":
            {
                bool isRoot = string.Equals(call.Path, LinuxAtSpiPaths.Root, StringComparison.Ordinal);
                var ifaces = LinuxAtSpiMapping.Interfaces(node, isRoot);
                var vals = new List<LinuxDBusValue>(ifaces.Count);
                for (int i = 0; i < ifaces.Count; i++) vals.Add(LinuxDBusValue.String(ifaces[i]));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("s", vals));
            }
            case "GetAttributes":
            {
                var attrs = LinuxAtSpiMapping.Attributes(node);
                var entries = new List<LinuxDBusValue>(attrs.Count);
                for (int i = 0; i < attrs.Count; i++)
                    entries.Add(LinuxDBusValue.DictEntry(LinuxDBusValue.String(attrs[i].Key), LinuxDBusValue.String(attrs[i].Value)));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("{ss}", entries));
            }
            case "GetApplication":
                return LinuxDBusMessage.MethodReturn(call.Serial, RootReference());
            default:
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Accessible method '{member}'.");
        }
    }

    LinuxDBusMessage HandleApplication(LinuxDBusMessage call, string member) =>
        LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Application method '{member}'.");

    LinuxDBusMessage HandleComponent(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        double scale = _scaleProvider();
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1.0;
        Rect b = node?.Bounds ?? default;
        int x = (int)Math.Round(b.X * scale);
        int y = (int)Math.Round(b.Y * scale);
        int w = Math.Max(0, (int)Math.Round(b.Width * scale));
        int h = Math.Max(0, (int)Math.Round(b.Height * scale));

        switch (member)
        {
            case "GetExtents":
                return LinuxDBusMessage.MethodReturn(call.Serial,
                    LinuxDBusValue.Struct(LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y), LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h)));
            case "GetPosition":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y));
            case "GetSize":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h));
            case "Contains":
            {
                int px = call.Body.Count > 0 ? call.Body[0].AsInt32() : 0;
                int py = call.Body.Count > 1 ? call.Body[1].AsInt32() : 0;
                bool inside = px >= x && px < x + w && py >= y && py < y + h;
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(inside));
            }
            case "GrabFocus":
            {
                bool ok = node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.Focus));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(ok));
            }
            case "ScrollTo":
            {
                bool ok = node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.ScrollIntoView));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(ok));
            }
            default:
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Component method '{member}'.");
        }
    }

    LinuxDBusMessage HandleAction(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        var actions = node?.Actions ?? Array.Empty<AccessibilityActionKind>();
        switch (member)
        {
            case "GetName":
            {
                int idx = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                string name = idx >= 0 && idx < actions.Count ? LinuxAtSpiMapping.ActionName(actions[idx]) : "";
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(name));
            }
            case "GetDescription":
            case "GetKeyBinding":
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.String(""));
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
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Array("(sss)", items));
            }
            case "DoAction":
            {
                int idx = call.Body.Count > 0 ? call.Body[0].AsInt32() : -1;
                bool ok = node is not null && idx >= 0 && idx < actions.Count
                    && RaiseActionRequested(new AccessibilityActionRequest(node.Id, actions[idx]));
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(ok));
            }
            default:
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Action method '{member}'.");
        }
    }

    LinuxDBusMessage HandleValue(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node) =>
        LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Value method '{member}'.");

    LinuxDBusMessage HandleText(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        switch (member)
        {
            case "GetText":
            {
                int start = call.Body.Count > 0 ? call.Body[0].AsInt32() : 0;
                int end = call.Body.Count > 1 ? call.Body[1].AsInt32() : -1;
                return LinuxDBusMessage.MethodReturn(call.Serial,
                    LinuxDBusValue.String(LinuxAtSpiMapping.SliceText(node, start, end)));
            }
            case "GetNSelections":
            {
                bool hasSel = node?.Text is { } t && t.SelectionEnd > t.SelectionStart;
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Int32(hasSel ? 1 : 0));
            }
            case "GetSelection":
            {
                int start = node?.Text?.SelectionStart ?? 0;
                int end = node?.Text?.SelectionEnd ?? 0;
                return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Int32(start), LinuxDBusValue.Int32(end));
            }
            default:
                return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown Text method '{member}'.");
        }
    }

    LinuxDBusMessage HandleEditableText(LinuxDBusMessage call, string member, AccessibilityNodeSnapshot? node)
    {
        if (member == "SetTextContents" && call.Body.Count >= 1)
        {
            string newText = call.Body[0].AsString();
            bool ok = node is not null && RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.SetValue, newText));
            return LinuxDBusMessage.MethodReturn(call.Serial, LinuxDBusValue.Boolean(ok));
        }
        return LinuxDBusMessage.Error(call.Serial, "org.freedesktop.DBus.Error.UnknownMethod", $"Unknown EditableText method '{member}'.");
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

    LinuxDBusValue RegistryReference() =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(LinuxAtSpiInterfaces.Registry), LinuxDBusValue.ObjectPath(LinuxAtSpiPaths.Root));

    static LinuxDBusValue NullReference() =>
        LinuxDBusValue.Struct(LinuxDBusValue.String(""), LinuxDBusValue.ObjectPath("/org/a11y/atspi/null"));

    LinuxDBusValue ParentReference(AccessibilityNodeSnapshot? node)
    {
        if (node?.ParentId is string pid) return NodeReference(pid);
        if (node is null || string.Equals(node.Id, _rootId, StringComparison.Ordinal)) return RegistryReference();
        return RootReference();
    }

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

    const string IntrospectionXml = """
        <!DOCTYPE node PUBLIC "-//freedesktop//DTD D-BUS Object Introspection 1.0//EN"
         "http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd">
        <node>
          <interface name="org.freedesktop.DBus.Peer">
            <method name="Ping"/>
            <method name="GetMachineId"><arg type="s" direction="out"/></method>
          </interface>
          <interface name="org.freedesktop.DBus.Introspectable">
            <method name="Introspect"><arg type="s" direction="out"/></method>
          </interface>
          <interface name="org.freedesktop.DBus.Properties">
            <method name="Get"><arg type="s" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="out"/></method>
            <method name="GetAll"><arg type="s" direction="in"/><arg type="a{sv}" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Accessible">
            <property name="Name" type="s" access="read"/>
            <property name="Description" type="s" access="read"/>
            <property name="Parent" type="(so)" access="read"/>
            <property name="ChildCount" type="i" access="read"/>
            <property name="AccessibleId" type="s" access="read"/>
            <method name="GetRole"><arg type="u" direction="out"/></method>
            <method name="GetRoleName"><arg type="s" direction="out"/></method>
            <method name="GetLocalizedRoleName"><arg type="s" direction="out"/></method>
            <method name="GetState"><arg type="au" direction="out"/></method>
            <method name="GetChildAtIndex"><arg type="i" direction="in"/><arg type="(so)" direction="out"/></method>
            <method name="GetChildren"><arg type="a(so)" direction="out"/></method>
            <method name="GetIndexInParent"><arg type="i" direction="out"/></method>
            <method name="GetInterfaces"><arg type="as" direction="out"/></method>
            <method name="GetAttributes"><arg type="a{ss}" direction="out"/></method>
            <method name="GetApplication"><arg type="(so)" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Application">
            <property name="ToolkitName" type="s" access="read"/>
            <property name="Version" type="s" access="read"/>
            <property name="AtspiVersion" type="s" access="read"/>
            <property name="Id" type="i" access="read"/>
          </interface>
          <interface name="org.a11y.atspi.Component">
            <method name="GetExtents"><arg type="u" direction="in"/><arg type="(iiii)" direction="out"/></method>
            <method name="GetPosition"><arg type="u" direction="in"/><arg type="i" direction="out"/><arg type="i" direction="out"/></method>
            <method name="GetSize"><arg type="i" direction="out"/><arg type="i" direction="out"/></method>
            <method name="Contains"><arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="u" direction="in"/><arg type="b" direction="out"/></method>
            <method name="GrabFocus"><arg type="b" direction="out"/></method>
            <method name="ScrollTo"><arg type="u" direction="in"/><arg type="b" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Action">
            <property name="NActions" type="i" access="read"/>
            <method name="GetName"><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetDescription"><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetKeyBinding"><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetActions"><arg type="a(sss)" direction="out"/></method>
            <method name="DoAction"><arg type="i" direction="in"/><arg type="b" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.Value">
            <property name="CurrentValue" type="d" access="read"/>
            <property name="MinimumValue" type="d" access="read"/>
            <property name="MaximumValue" type="d" access="read"/>
            <property name="MinimumIncrement" type="d" access="read"/>
          </interface>
          <interface name="org.a11y.atspi.Text">
            <property name="CharacterCount" type="i" access="read"/>
            <property name="CaretOffset" type="i" access="read"/>
            <method name="GetText"><arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="s" direction="out"/></method>
            <method name="GetNSelections"><arg type="i" direction="out"/></method>
            <method name="GetSelection"><arg type="i" direction="in"/><arg type="i" direction="out"/><arg type="i" direction="out"/></method>
          </interface>
          <interface name="org.a11y.atspi.EditableText">
            <method name="SetTextContents"><arg type="s" direction="in"/><arg type="b" direction="out"/></method>
          </interface>
        </node>
        """;
}
