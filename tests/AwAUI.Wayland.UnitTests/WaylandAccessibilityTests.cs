using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public class WaylandAccessibilityTests
{
    [Fact]
    public void DBus_codec_round_trips_complex_messages_and_addresses()
    {
        var msg = LinuxDBusMessage.MethodCall(
            "org.a11y.atspi.Registry",
            "/org/a11y/atspi/accessible/root",
            "org.a11y.atspi.Socket",
            "Embed",
            LinuxDBusValue.Struct(
                LinuxDBusValue.String(":1.42"),
                LinuxDBusValue.ObjectPath("/org/a11y/atspi/accessible/root")),
            LinuxDBusValue.Array("{sv}", new[]
            {
                LinuxDBusValue.DictEntry(LinuxDBusValue.String("count"), LinuxDBusValue.Variant(LinuxDBusValue.Int32(7))),
                LinuxDBusValue.DictEntry(LinuxDBusValue.String("flag"), LinuxDBusValue.Variant(LinuxDBusValue.Boolean(true))),
            }),
            LinuxDBusValue.ByteArray(new byte[] { 0xFF, 0x10, 0x20, 0x30 }));
        msg.Serial = 9;

        byte[] encoded = LinuxDBusWire.Encode(msg);
        var decoded = LinuxDBusWire.Decode(encoded);

        Assert.Equal(LinuxDBusMessageType.MethodCall, decoded.Type);
        Assert.Equal(9u, decoded.Serial);
        Assert.Equal("/org/a11y/atspi/accessible/root", decoded.Path);
        Assert.Equal("org.a11y.atspi.Socket", decoded.Interface);
        Assert.Equal("Embed", decoded.Member);
        Assert.Equal(3, decoded.Body.Count);
        Assert.Equal(":1.42", decoded.Body[0].Items[0].AsString());
        Assert.Equal(7, decoded.Body[1].Items[0].Items[1].Inner!.AsInt32());
        Assert.Equal(new byte[] { 0xFF, 0x10, 0x20, 0x30 }, decoded.Body[2].ByteArrayVal);

        // Address parser
        Assert.True(LinuxDBusAddress.TryParse("tcp:host=127.0.0.1;unix:path=/run/user/1000/bus%20dir,guid=abc", out var addr));
        Assert.NotNull(addr);
        Assert.False(addr!.IsAbstract);
        Assert.Equal("/run/user/1000/bus dir", addr.Path);
        Assert.Equal("abc", addr.Guid);

        Assert.True(LinuxDBusAddress.TryParse("unix:abstract=/tmp/dbus-xyz", out var absAddr));
        Assert.True(absAddr!.IsAbstract);
        Assert.Equal("/tmp/dbus-xyz", absAddr.Path);

        // SASL EXTERNAL auth
        Assert.Equal("31303030", LinuxDBusAuth.HexEncode("1000"));
        Assert.True(LinuxDBusAuth.ParseReply("OK 1234abcd\r\n") is LinuxDBusAuthOk);
        Assert.False(LinuxDBusAuth.ParseReply("REJECTED EXTERNAL\r\n") is LinuxDBusAuthOk);
    }

    [Fact]
    public void AccessibilityPaths_encode_and_decode_reversibly()
    {
        Assert.Equal(LinuxAtSpiPaths.Window, LinuxAtSpiPaths.ForNode("root-1", "root-1"));

        string[] ids = { "btn_ok", "item/with spaces:中文", "", "a-b.c" };
        foreach (string id in ids)
        {
            string path = LinuxAtSpiPaths.ForNode(id, "root-1");
            Assert.StartsWith(LinuxAtSpiPaths.Prefix, path);
            Assert.True(LinuxAtSpiPaths.TryGetNodeId(path, "root-1", out string? decoded));
            Assert.Equal(id, decoded);
        }
    }

    [Fact]
    public void AccessibilityMapping_maps_roles_states_actions_and_interfaces()
    {
        Assert.Equal(LinuxAtSpiRoles.PushButton, LinuxAtSpiMapping.Role("button"));
        Assert.Equal(LinuxAtSpiRoles.CheckBox, LinuxAtSpiMapping.Role("checkbox"));
        Assert.Equal(LinuxAtSpiRoles.Text, LinuxAtSpiMapping.Role("textbox"));
        Assert.Equal(LinuxAtSpiRoles.Slider, LinuxAtSpiMapping.Role("slider"));
        Assert.Equal(LinuxAtSpiRoles.Heading, LinuxAtSpiMapping.Role("heading"));

        var inputNode = new AccessibilityNodeSnapshot
        {
            Id = "email",
            Role = "textbox",
            Name = "Email",
            States = new[] { "focused", "required" },
            Actions = new[] { AccessibilityActionKind.Focus, AccessibilityActionKind.SetValue },
            Text = new AccessibilityTextSnapshot { Value = "a@b.com", SelectionStart = 0, SelectionEnd = 3, SelectionFocus = 3 },
        };

        var states = LinuxAtSpiMapping.States(inputNode);
        Assert.True(states.IsSet(LinuxAtSpiStates.Enabled));
        Assert.True(states.IsSet(LinuxAtSpiStates.Focusable));
        Assert.True(states.IsSet(LinuxAtSpiStates.Focused));
        Assert.True(states.IsSet(LinuxAtSpiStates.Required));
        Assert.True(states.IsSet(LinuxAtSpiStates.Editable));
        Assert.True(states.IsSet(LinuxAtSpiStates.SingleLine));
        Assert.False(states.IsSet(LinuxAtSpiStates.MultiLine));

        var ifaces = LinuxAtSpiMapping.Interfaces(inputNode);
        Assert.Contains(LinuxAtSpiInterfaces.Accessible, ifaces);
        Assert.Contains(LinuxAtSpiInterfaces.Component, ifaces);
        Assert.Contains(LinuxAtSpiInterfaces.Action, ifaces);
        Assert.Contains(LinuxAtSpiInterfaces.Text, ifaces);
        Assert.Contains(LinuxAtSpiInterfaces.EditableText, ifaces);

        Assert.Equal("a@b", LinuxAtSpiMapping.SliceText(inputNode, 0, 3));
        Assert.Equal("a@b.com", LinuxAtSpiMapping.SliceText(inputNode, 0, -1));
    }

    [Fact]
    public void AccessibilityBridge_is_lazy_activated_and_serves_atspi_queries_and_actions()
    {
        var snapshot = BuildSampleSnapshot(version: 1, buttonFocused: false, textValue: "Hello");
        int factoryCalls = 0;
        var emittedSignals = new List<LinuxDBusMessage>();

        using var bridge = new WaylandAccessibilityBridge(
            ":1.99",
            scaleProvider: () => 2.0,
            signalSink: emittedSignals.Add,
            activateImmediately: false);

        bridge.SnapshotFactory = () =>
        {
            factoryCalls++;
            return snapshot;
        };

        // Lazy: before any AT client connects, NeedsUpdates is false.
        Assert.False(bridge.NeedsUpdates);
        Assert.Equal(0, factoryCalls);

        // First AT-SPI2 query activates the bridge and pulls the initial snapshot!
        var rootRoleReply = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Accessible, "GetRole"));
        Assert.True(bridge.NeedsUpdates);
        Assert.Equal(1, factoryCalls);
        // The root path is the application object; its only child is the window (the snapshot root).
        Assert.Equal((uint)LinuxAtSpiRoles.Application, rootRoleReply.Body[0].AsUInt32());
        var appChildren = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Accessible, "GetChildren"));
        Assert.Equal(LinuxAtSpiPaths.Window, Assert.Single(appChildren.Body[0].Items).Items[1].AsString());
        var windowRole = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "GetRole"));
        Assert.Equal((uint)LinuxAtSpiRoles.Frame, windowRole.Body[0].AsUInt32());

        // Query children on the window
        var childrenReply = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "GetChildren"));
        Assert.Equal(2, childrenReply.Body[0].Items.Count);
        string btnPath = childrenReply.Body[0].Items[0].Items[1].AsString();
        string txtPath = childrenReply.Body[0].Items[1].Items[1].AsString();

        // Component.GetExtents applies 2.0 render scale
        var extentsReply = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", btnPath, LinuxAtSpiInterfaces.Component, "GetExtents", LinuxDBusValue.UInt32(0)));
        Assert.Equal(20, extentsReply.Body[0].Items[0].AsInt32());  // 10 * 2
        Assert.Equal(40, extentsReply.Body[0].Items[1].AsInt32());  // 20 * 2
        Assert.Equal(200, extentsReply.Body[0].Items[2].AsInt32()); // 100 * 2
        Assert.Equal(60, extentsReply.Body[0].Items[3].AsInt32());  // 30 * 2

        // Action.DoAction invokes ActionRequested + ActionHandler
        AccessibilityActionRequest? lastRequest = null;
        bridge.ActionRequested += r => lastRequest = r;
        bridge.ActionHandler = r => r.NodeId == "btn-submit" && r.Action == AccessibilityActionKind.Invoke;

        var doActionReply = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", btnPath, LinuxAtSpiInterfaces.Action, "DoAction", LinuxDBusValue.Int32(0)));
        Assert.True(doActionReply.Body[0].AsBoolean());
        Assert.NotNull(lastRequest);
        Assert.Equal("btn-submit", lastRequest!.NodeId);
        Assert.Equal(AccessibilityActionKind.Invoke, lastRequest.Action);

        // Text.GetText & EditableText.SetTextContents
        var textReply = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", txtPath, LinuxAtSpiInterfaces.Text, "GetText",
            LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(-1)));
        Assert.Equal("Hello", textReply.Body[0].AsString());

        bridge.ActionHandler = r => r.NodeId == "txt-name" && r.Action == AccessibilityActionKind.SetValue && r.Value == "World";
        var setTextReply = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", txtPath, LinuxAtSpiInterfaces.EditableText, "SetTextContents",
            LinuxDBusValue.String("World")));
        Assert.True(setTextReply.Body[0].AsBoolean());

        // Snapshot update diffs and emits Focus + StateChanged + TextChanged signals
        emittedSignals.Clear();
        bridge.Update(BuildSampleSnapshot(version: 2, buttonFocused: true, textValue: "World"));
        Assert.Contains(emittedSignals, s => s.Interface == LinuxAtSpiInterfaces.EventFocus && s.Member == "Focus");
        Assert.Contains(emittedSignals, s => s.Interface == LinuxAtSpiInterfaces.EventObject && s.Member == "StateChanged");
        Assert.Contains(emittedSignals, s => s.Interface == LinuxAtSpiInterfaces.EventObject && s.Member == "TextChanged");

        // IsEnabled respects opt-out env values
        Assert.True(WaylandAccessibilityBridge.IsEnabled(_ => null));
        Assert.False(WaylandAccessibilityBridge.IsEnabled(_ => "0"));
        Assert.False(WaylandAccessibilityBridge.IsEnabled(_ => "false"));
        Assert.False(WaylandAccessibilityBridge.IsEnabled(_ => "off"));

        // Dispose disables updates
        bridge.Dispose();
        Assert.False(bridge.NeedsUpdates);
        var afterDispose = bridge.HandleDBusCall(LinuxDBusMessage.MethodCall(
            ":1.99", LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Peer, "Ping"));
        Assert.Equal(LinuxDBusMessageType.Error, afterDispose.Type);
    }

    static AccessibilitySnapshot BuildSampleSnapshot(long version, bool buttonFocused, string textValue)
    {
        var root = new AccessibilityNodeSnapshot
        {
            Id = "root",
            Role = "root",
            Name = "Main Window",
            ChildIds = new[] { "btn-submit", "txt-name" },
        };
        var btn = new AccessibilityNodeSnapshot
        {
            Id = "btn-submit",
            Role = "button",
            Name = "Submit",
            ParentId = "root",
            Bounds = new Rect(10, 20, 100, 30),
            States = buttonFocused ? new[] { "focused" } : Array.Empty<string>(),
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus },
        };
        var txt = new AccessibilityNodeSnapshot
        {
            Id = "txt-name",
            Role = "textbox",
            Name = "Name",
            ParentId = "root",
            Bounds = new Rect(10, 60, 200, 28),
            Actions = new[] { AccessibilityActionKind.SetValue, AccessibilityActionKind.Focus },
            Text = new AccessibilityTextSnapshot { Value = textValue, SelectionStart = 0, SelectionEnd = textValue.Length, SelectionFocus = textValue.Length },
        };
        return new AccessibilitySnapshot
        {
            Version = version,
            RootId = "root",
            Nodes = new[] { root, btn, txt },
        };
    }
}
