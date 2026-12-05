using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public class WaylandAccessibilityTests
{
    [Fact]
    public void DBus_codec_round_trips_complex_messages_and_addresses()
    {
        var msg = WaylandDBusMessage.MethodCall(
            "org.a11y.atspi.Registry",
            "/org/a11y/atspi/accessible/root",
            "org.a11y.atspi.Socket",
            "Embed",
            WaylandDBusValue.Struct(
                WaylandDBusValue.String(":1.42"),
                WaylandDBusValue.ObjectPath("/org/a11y/atspi/accessible/root")),
            WaylandDBusValue.Array("{sv}", new[]
            {
                WaylandDBusValue.DictEntry(WaylandDBusValue.String("count"), WaylandDBusValue.Variant(WaylandDBusValue.Int32(7))),
                WaylandDBusValue.DictEntry(WaylandDBusValue.String("flag"), WaylandDBusValue.Variant(WaylandDBusValue.Boolean(true))),
            }),
            WaylandDBusValue.ByteArray(new byte[] { 0xFF, 0x10, 0x20, 0x30 }));
        msg.Serial = 9;

        byte[] encoded = WaylandDBusCodec.Encode(msg);
        var decoded = WaylandDBusCodec.Decode(encoded);

        Assert.Equal(WaylandDBusMessageType.MethodCall, decoded.Type);
        Assert.Equal(9u, decoded.Serial);
        Assert.Equal("/org/a11y/atspi/accessible/root", decoded.Path);
        Assert.Equal("org.a11y.atspi.Socket", decoded.Interface);
        Assert.Equal("Embed", decoded.Member);
        Assert.Equal(3, decoded.Body.Count);
        Assert.Equal(":1.42", decoded.Body[0].Items[0].AsString());
        Assert.Equal(7, decoded.Body[1].Items[0].Items[1].VariantValue!.AsInt32());
        Assert.Equal(new byte[] { 0xFF, 0x10, 0x20, 0x30 }, decoded.Body[2].RawBytes);

        // Address parser
        Assert.True(WaylandDBusAddressParser.TryParse("tcp:host=127.0.0.1;unix:path=/run/user/1000/bus%20dir,guid=abc", out var addr));
        Assert.NotNull(addr);
        Assert.False(addr!.IsAbstract);
        Assert.Equal("/run/user/1000/bus dir", addr.Value);
        Assert.Equal("abc", addr.Guid);

        Assert.True(WaylandDBusAddressParser.TryParse("unix:abstract=/tmp/dbus-xyz", out var absAddr));
        Assert.True(absAddr!.IsAbstract);
        Assert.Equal("/tmp/dbus-xyz", absAddr.Value);

        // SASL EXTERNAL auth
        Assert.Equal("31303030", WaylandDBusAuth.HexEncode("1000"));
        Assert.True(WaylandDBusAuth.IsOkReply("OK 1234abcd\r\n"));
        Assert.False(WaylandDBusAuth.IsOkReply("REJECTED EXTERNAL\r\n"));
    }

    [Fact]
    public void AccessibilityPaths_encode_and_decode_reversibly()
    {
        Assert.Equal(WaylandAccessibilityPaths.Root, WaylandAccessibilityPaths.ForNode("root-1", "root-1"));

        string[] ids = { "btn_ok", "item/with spaces:中文", "", "a-b.c" };
        foreach (string id in ids)
        {
            string path = WaylandAccessibilityPaths.ForNode(id, "root-1");
            Assert.StartsWith(WaylandAccessibilityPaths.Prefix, path);
            Assert.True(WaylandAccessibilityPaths.TryGetNodeId(path, "root-1", out string? decoded));
            Assert.Equal(id, decoded);
        }
    }

    [Fact]
    public void AccessibilityMapping_maps_roles_states_actions_and_interfaces()
    {
        Assert.Equal(WaylandAccessibilityRoles.PushButton, WaylandAccessibilityMapping.Role("button"));
        Assert.Equal(WaylandAccessibilityRoles.CheckBox, WaylandAccessibilityMapping.Role("checkbox"));
        Assert.Equal(WaylandAccessibilityRoles.Text, WaylandAccessibilityMapping.Role("textbox"));
        Assert.Equal(WaylandAccessibilityRoles.Slider, WaylandAccessibilityMapping.Role("slider"));
        Assert.Equal(WaylandAccessibilityRoles.Heading, WaylandAccessibilityMapping.Role("heading"));

        var inputNode = new AccessibilityNodeSnapshot
        {
            Id = "email",
            Role = "textbox",
            Name = "Email",
            States = new[] { "focused", "required" },
            Actions = new[] { AccessibilityActionKind.Focus, AccessibilityActionKind.SetValue },
            Text = new AccessibilityTextSnapshot { Value = "a@b.com", SelectionStart = 0, SelectionEnd = 3, SelectionFocus = 3 },
        };

        var states = WaylandAccessibilityMapping.States(inputNode);
        Assert.True(states.IsSet(WaylandAccessibilityStates.Enabled));
        Assert.True(states.IsSet(WaylandAccessibilityStates.Focusable));
        Assert.True(states.IsSet(WaylandAccessibilityStates.Focused));
        Assert.True(states.IsSet(WaylandAccessibilityStates.Required));
        Assert.True(states.IsSet(WaylandAccessibilityStates.Editable));
        Assert.True(states.IsSet(WaylandAccessibilityStates.SingleLine));
        Assert.False(states.IsSet(WaylandAccessibilityStates.MultiLine));

        var ifaces = WaylandAccessibilityMapping.Interfaces(inputNode, isRoot: false);
        Assert.Contains(WaylandAccessibilityInterfaces.Accessible, ifaces);
        Assert.Contains(WaylandAccessibilityInterfaces.Component, ifaces);
        Assert.Contains(WaylandAccessibilityInterfaces.Action, ifaces);
        Assert.Contains(WaylandAccessibilityInterfaces.Text, ifaces);
        Assert.Contains(WaylandAccessibilityInterfaces.EditableText, ifaces);

        Assert.Equal("a@b", WaylandAccessibilityMapping.SliceText(inputNode, 0, 3));
        Assert.Equal("a@b.com", WaylandAccessibilityMapping.SliceText(inputNode, 0, -1));
    }

    [Fact]
    public void AccessibilityBridge_is_lazy_activated_and_serves_atspi_queries_and_actions()
    {
        var snapshot = BuildSampleSnapshot(version: 1, buttonFocused: false, textValue: "Hello");
        int factoryCalls = 0;
        var emittedSignals = new List<WaylandDBusMessage>();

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
        var rootRoleReply = bridge.HandleDBusCall(WaylandDBusMessage.MethodCall(
            ":1.99", WaylandAccessibilityPaths.Root, WaylandAccessibilityInterfaces.Accessible, "GetRole"));
        Assert.True(bridge.NeedsUpdates);
        Assert.Equal(1, factoryCalls);
        Assert.Equal((uint)WaylandAccessibilityRoles.Frame, rootRoleReply.Body[0].AsUInt32());

        // Query children on root
        var childrenReply = bridge.HandleDBusCall(WaylandDBusMessage.MethodCall(
            ":1.99", WaylandAccessibilityPaths.Root, WaylandAccessibilityInterfaces.Accessible, "GetChildren"));
        Assert.Equal(2, childrenReply.Body[0].Items.Count);
        string btnPath = childrenReply.Body[0].Items[0].Items[1].AsString();
        string txtPath = childrenReply.Body[0].Items[1].Items[1].AsString();

        // Component.GetExtents applies 2.0 render scale
        var extentsReply = bridge.HandleDBusCall(WaylandDBusMessage.MethodCall(
            ":1.99", btnPath, WaylandAccessibilityInterfaces.Component, "GetExtents", WaylandDBusValue.UInt32(0)));
        Assert.Equal(20, extentsReply.Body[0].Items[0].AsInt32());  // 10 * 2
        Assert.Equal(40, extentsReply.Body[0].Items[1].AsInt32());  // 20 * 2
        Assert.Equal(200, extentsReply.Body[0].Items[2].AsInt32()); // 100 * 2
        Assert.Equal(60, extentsReply.Body[0].Items[3].AsInt32());  // 30 * 2

        // Action.DoAction invokes ActionRequested + ActionHandler
        AccessibilityActionRequest? lastRequest = null;
        bridge.ActionRequested += r => lastRequest = r;
        bridge.ActionHandler = r => r.NodeId == "btn-submit" && r.Action == AccessibilityActionKind.Invoke;

        var doActionReply = bridge.HandleDBusCall(WaylandDBusMessage.MethodCall(
            ":1.99", btnPath, WaylandAccessibilityInterfaces.Action, "DoAction", WaylandDBusValue.Int32(0)));
        Assert.True(doActionReply.Body[0].AsBoolean());
        Assert.NotNull(lastRequest);
        Assert.Equal("btn-submit", lastRequest!.NodeId);
        Assert.Equal(AccessibilityActionKind.Invoke, lastRequest.Action);

        // Text.GetText & EditableText.SetTextContents
        var textReply = bridge.HandleDBusCall(WaylandDBusMessage.MethodCall(
            ":1.99", txtPath, WaylandAccessibilityInterfaces.Text, "GetText",
            WaylandDBusValue.Int32(0), WaylandDBusValue.Int32(-1)));
        Assert.Equal("Hello", textReply.Body[0].AsString());

        bridge.ActionHandler = r => r.NodeId == "txt-name" && r.Action == AccessibilityActionKind.SetValue && r.Value == "World";
        var setTextReply = bridge.HandleDBusCall(WaylandDBusMessage.MethodCall(
            ":1.99", txtPath, WaylandAccessibilityInterfaces.EditableText, "SetTextContents",
            WaylandDBusValue.String("World")));
        Assert.True(setTextReply.Body[0].AsBoolean());

        // Snapshot update diffs and emits Focus + StateChanged + TextChanged signals
        emittedSignals.Clear();
        bridge.Update(BuildSampleSnapshot(version: 2, buttonFocused: true, textValue: "World"));
        Assert.Contains(emittedSignals, s => s.Interface == WaylandAccessibilityInterfaces.EventFocus && s.Member == "Focus");
        Assert.Contains(emittedSignals, s => s.Interface == WaylandAccessibilityInterfaces.EventObject && s.Member == "StateChanged");
        Assert.Contains(emittedSignals, s => s.Interface == WaylandAccessibilityInterfaces.EventObject && s.Member == "TextChanged");

        // IsEnabled respects opt-out env values
        Assert.True(WaylandAccessibilityBridge.IsEnabled(_ => null));
        Assert.False(WaylandAccessibilityBridge.IsEnabled(_ => "0"));
        Assert.False(WaylandAccessibilityBridge.IsEnabled(_ => "false"));
        Assert.False(WaylandAccessibilityBridge.IsEnabled(_ => "off"));

        // Dispose disables updates
        bridge.Dispose();
        Assert.False(bridge.NeedsUpdates);
        var afterDispose = bridge.HandleDBusCall(WaylandDBusMessage.MethodCall(
            ":1.99", WaylandAccessibilityPaths.Root, WaylandAccessibilityInterfaces.Peer, "Ping"));
        Assert.Equal(WaylandDBusMessageType.Error, afterDispose.Type);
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
