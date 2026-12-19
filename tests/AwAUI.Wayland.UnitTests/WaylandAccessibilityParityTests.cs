using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

/// <summary>
/// The Wayland AT-SPI bridge serves the same introspection contract as the X11 bridge
/// (<see cref="LinuxAtSpiIntrospection"/>) and answers every advertised member.
/// </summary>
public class WaylandAccessibilityParityTests
{
    const string Bus = ":1.99";

    [Fact]
    public void Introspect_returns_the_shared_introspection_xml()
    {
        using var bridge = CreateBridge(scale: 1.0);
        var reply = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Introspectable, "Introspect"));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, reply.Type);
        Assert.Equal(LinuxAtSpiIntrospection.Xml, reply.Body[0].AsString());
    }

    [Fact]
    public void Cache_path_answers_get_items_with_an_empty_cache_like_the_x11_bridge()
    {
        // libatspi 发现应用时立即调用 Cache.GetItems；以前这里是 UnknownObject，客户端会打印 GetItems 错误警告
        using var bridge = CreateBridge(scale: 1.0);
        var reply = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Cache, "GetItems"));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, reply.Type);
        Assert.Equal("a" + LinuxAtSpiIntrospection.CacheItemSignature, LinuxDBusSignature.Of(reply.Body));
        Assert.Empty(reply.Body[0].Items);

        var introspect = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Introspectable, "Introspect"));
        Assert.Equal(LinuxAtSpiIntrospection.CacheXml, introspect.Body[0].AsString());
        var role = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Cache, LinuxAtSpiInterfaces.Accessible, "GetRole"));
        Assert.Equal("org.freedesktop.DBus.Error.UnknownInterface", role.ErrorName);
    }

    [Fact]
    public void Window_hangs_under_an_application_object_with_the_title_and_activation_of_the_platform_window()
    {
        // Orca 只把“父对象是 application 的对象”当顶层窗口；窗口直接挂在桌面下时它找不到活动窗口
        bool active = true;
        var signals = new List<LinuxDBusMessage>();
        using var bridge = new WaylandAccessibilityBridge(Bus, signalSink: signals.Add, activateImmediately: true,
            titleProvider: () => "Probe window", activeProvider: () => active, applicationName: "probe-app");
        var snapshot = Snapshot();
        snapshot.Nodes[0].Name = null; // 真实快照的根没有可访问名称：用窗口标题
        bridge.Update(snapshot);

        Assert.Equal((uint)LinuxAtSpiRoles.Application,
            bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Accessible, "GetRole")).Body[0].AsUInt32());
        Assert.Equal("probe-app", GetProperty(bridge, LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Accessible, "Name").AsString());
        Assert.Equal(LinuxAtSpiInterfaces.Registry,
            GetProperty(bridge, LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Accessible, "Parent").Items[0].AsString());

        var windowParent = GetProperty(bridge, LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "Parent");
        Assert.Equal((Bus, LinuxAtSpiPaths.Root), (windowParent.Items[0].AsString(), windowParent.Items[1].AsString()));
        Assert.Equal(0, bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "GetIndexInParent")).Body[0].AsInt32());
        Assert.Equal("Probe window", GetProperty(bridge, LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "Name").AsString());
        Assert.Equal((uint)LinuxAtSpiRoles.Frame,
            bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "GetRole")).Body[0].AsUInt32());
        Assert.DoesNotContain(LinuxAtSpiInterfaces.Application, bridge.HandleDBusCall(
            Call(LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "GetInterfaces")).Body[0].Items.Select(v => v.AsString()));
        var groupParent = GetProperty(bridge, PathOf("group"), LinuxAtSpiInterfaces.Accessible, "Parent");
        Assert.Equal(LinuxAtSpiPaths.Window, groupParent.Items[1].AsString());

        bool WindowActive()
        {
            var state = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Accessible, "GetState")).Body[0].Items;
            return (state[0].AsUInt32() & (1u << LinuxAtSpiStates.Active)) != 0;
        }
        Assert.True(WindowActive());
        active = false;
        Assert.False(WindowActive());

        signals.Clear();
        bridge.OnWindowActivated(false);
        Assert.Equal(new[] { "StateChanged", "Deactivate" }, signals.Select(s => s.Member));
        Assert.All(signals, s => Assert.Equal(LinuxAtSpiPaths.Window, s.Path));
        Assert.Equal("Probe window", signals[1].Body[3].Inner!.AsString());
    }

    [Fact]
    public void Every_advertised_method_is_handled_with_the_advertised_reply_signature()
    {
        using var bridge = CreateBridge(scale: 1.0);
        bridge.ActionHandler = _ => true;
        string fieldPath = PathOf("field");

        foreach (var (iface, member, inSignatures, outSignature) in AdvertisedMethods())
        {
            foreach (string path in new[] { LinuxAtSpiPaths.Window, fieldPath })
            {
                var args = iface == LinuxAtSpiInterfaces.Properties
                    ? PropertiesArguments(member)
                    : inSignatures.Select(DefaultArgument).ToArray();
                var reply = bridge.HandleDBusCall(Call(path, iface, member, args));

                Assert.False(reply.Type == LinuxDBusMessageType.Error
                        && reply.ErrorName is "org.freedesktop.DBus.Error.UnknownMethod" or "org.freedesktop.DBus.Error.UnknownInterface",
                    $"{iface}.{member} on {path} is not handled: {reply.ErrorName}");
                if (reply.Type == LinuxDBusMessageType.MethodReturn)
                    Assert.Equal(outSignature, LinuxDBusSignature.Of(reply.Body));
            }
        }
    }

    [Fact]
    public void Accessible_relations_and_extra_properties_match_the_x11_bridge()
    {
        using var bridge = CreateBridge(scale: 1.0);
        string fieldPath = PathOf("field");

        var relations = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Accessible, "GetRelationSet"));
        var relation = Assert.Single(relations.Body[0].Items);
        Assert.Equal((uint)LinuxAtSpiRelations.LabelledBy, relation.Items[0].AsUInt32());
        Assert.Equal(PathOf("label"), Assert.Single(relation.Items[1].Items).Items[1].AsString());

        Assert.Equal(1u, GetProperty(bridge, fieldPath, LinuxAtSpiInterfaces.Accessible, "version").AsUInt32());
        Assert.Equal("Your name", GetProperty(bridge, fieldPath, LinuxAtSpiInterfaces.Accessible, "HelpText").AsString());
        Assert.Equal(LinuxAtSpiMapping.Locale(),
            GetProperty(bridge, fieldPath, LinuxAtSpiInterfaces.Accessible, "Locale").AsString());
        Assert.Equal("Hello", GetProperty(bridge, fieldPath, LinuxAtSpiInterfaces.Value, "Text").AsString());
        Assert.Equal("0.1.0", GetProperty(bridge, LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Application, "ToolkitVersion").AsString());
        Assert.Equal(1u, GetProperty(bridge, LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Application, "InterfaceVersion").AsUInt32());

        var getAll = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Properties, "GetAll",
            LinuxDBusValue.String(LinuxAtSpiInterfaces.Accessible)));
        var names = getAll.Body[0].Items.Select(e => e.Items[0].AsString()).ToArray();
        Assert.Equal(LinuxAtSpiProperties.Names(LinuxAtSpiInterfaces.Accessible), names);

        var unknown = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Properties, "Get",
            LinuxDBusValue.String(LinuxAtSpiInterfaces.Accessible), LinuxDBusValue.String("Nope")));
        Assert.Equal("org.freedesktop.DBus.Error.UnknownProperty", unknown.ErrorName);
    }

    [Fact]
    public void Application_locale_and_writable_properties()
    {
        using var bridge = CreateBridge(scale: 1.0);

        var locale = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Application, "GetLocale",
            LinuxDBusValue.UInt32(0)));
        Assert.Equal(LinuxAtSpiMapping.Locale(), locale.Body[0].AsString());

        var setId = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Properties, "Set",
            LinuxDBusValue.String(LinuxAtSpiInterfaces.Application), LinuxDBusValue.String("Id"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(42))));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, setId.Type);
        Assert.Equal(42, GetProperty(bridge, LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Application, "Id").AsInt32());

        var wrongType = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Root, LinuxAtSpiInterfaces.Properties, "Set",
            LinuxDBusValue.String(LinuxAtSpiInterfaces.Application), LinuxDBusValue.String("Id"),
            LinuxDBusValue.Variant(LinuxDBusValue.String("x"))));
        Assert.Equal("org.freedesktop.DBus.Error.InvalidArgs", wrongType.ErrorName);

        AccessibilityActionRequest? request = null;
        bridge.ActionHandler = r => { request = r; return true; };
        var setValue = bridge.HandleDBusCall(Call(PathOf("slider"), LinuxAtSpiInterfaces.Properties, "Set",
            LinuxDBusValue.String(LinuxAtSpiInterfaces.Value), LinuxDBusValue.String("CurrentValue"),
            LinuxDBusValue.Variant(LinuxDBusValue.Double(75))));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, setValue.Type);
        Assert.Equal("slider", request!.NodeId);
        Assert.Equal(AccessibilityActionKind.SetValue, request.Action);
        Assert.Equal("75", request.Value);

        var readOnly = bridge.HandleDBusCall(Call(PathOf("field"), LinuxAtSpiInterfaces.Properties, "Set",
            LinuxDBusValue.String(LinuxAtSpiInterfaces.Accessible), LinuxDBusValue.String("Name"),
            LinuxDBusValue.Variant(LinuxDBusValue.String("x"))));
        Assert.Equal("org.freedesktop.DBus.Error.PropertyReadOnly", readOnly.ErrorName);
    }

    [Fact]
    public void Component_coordinates_treat_screen_as_window_and_support_parent()
    {
        using var bridge = CreateBridge(scale: 2.0);
        string fieldPath = PathOf("field");

        // field (40, 30, 100, 20) inside group (20, 10, ...): window and screen agree, parent is relative.
        Assert.Equal(new[] { 80, 60, 200, 40 }, Extents(bridge, fieldPath, LinuxAtSpiGeometry.CoordScreen));
        Assert.Equal(new[] { 80, 60, 200, 40 }, Extents(bridge, fieldPath, LinuxAtSpiGeometry.CoordWindow));
        Assert.Equal(new[] { 40, 40, 200, 40 }, Extents(bridge, fieldPath, LinuxAtSpiGeometry.CoordParent));

        var position = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Component, "GetPosition",
            LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordParent)));
        Assert.Equal(40, position.Body[0].AsInt32());
        Assert.Equal(40, position.Body[1].AsInt32());

        var contains = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Component, "Contains",
            LinuxDBusValue.Int32(45), LinuxDBusValue.Int32(45), LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordParent)));
        Assert.True(contains.Body[0].AsBoolean());

        // Hit test picks the smallest visible node under the point, in device pixels.
        var hit = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Component, "GetAccessibleAtPoint",
            LinuxDBusValue.Int32(100), LinuxDBusValue.Int32(70), LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordScreen)));
        Assert.Equal(Bus, hit.Body[0].Items[0].AsString());
        Assert.Equal(fieldPath, hit.Body[0].Items[1].AsString());
        var miss = bridge.HandleDBusCall(Call(LinuxAtSpiPaths.Window, LinuxAtSpiInterfaces.Component, "GetAccessibleAtPoint",
            LinuxDBusValue.Int32(5000), LinuxDBusValue.Int32(5000), LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordWindow)));
        Assert.Equal(LinuxAtSpiPaths.Window, miss.Body[0].Items[1].AsString());

        Assert.Equal(0u, bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Component, "GetLayer")).Body[0].AsUInt32());
        Assert.Equal("n", bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Component, "GetMDIZOrder")).Body[0].Signature);

        AccessibilityActionRequest? request = null;
        bridge.ActionHandler = r => { request = r; return true; };
        var scrolled = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Component, "ScrollToPoint",
            LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordWindow), LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(0)));
        Assert.True(scrolled.Body[0].AsBoolean());
        Assert.Equal(AccessibilityActionKind.ScrollIntoView, request!.Action);
    }

    [Fact]
    public void Action_localized_name_matches_the_action_name()
    {
        using var bridge = CreateBridge(scale: 1.0);
        var reply = bridge.HandleDBusCall(Call(PathOf("field"), LinuxAtSpiInterfaces.Action, "GetLocalizedName",
            LinuxDBusValue.Int32(1)));
        Assert.Equal("focus", reply.Body[0].AsString());
        var outOfRange = bridge.HandleDBusCall(Call(PathOf("field"), LinuxAtSpiInterfaces.Action, "GetLocalizedName",
            LinuxDBusValue.Int32(9)));
        Assert.Equal("", outOfRange.Body[0].AsString());
    }

    [Fact]
    public void Text_queries_extents_and_selection()
    {
        using var bridge = CreateBridge(scale: 1.0);
        string fieldPath = PathOf("field");

        var at = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetTextAtOffset",
            LinuxDBusValue.Int32(2), LinuxDBusValue.UInt32(1)));
        Assert.Equal("Hello", at.Body[0].AsString());
        Assert.Equal(0, at.Body[1].AsInt32());
        Assert.Equal(5, at.Body[2].AsInt32());

        var ch = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetCharacterAtOffset", LinuxDBusValue.Int32(1)));
        Assert.Equal('e', ch.Body[0].AsInt32());
        var past = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetCharacterAtOffset", LinuxDBusValue.Int32(5)));
        Assert.Equal(-1, past.Body[0].AsInt32());

        var attrs = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetAttributes", LinuxDBusValue.Int32(0)));
        Assert.Empty(attrs.Body[0].Items);
        Assert.Equal(5, attrs.Body[2].AsInt32());

        // 100 px wide, 5 characters: 20 px per character; field origin (40, 30).
        var charExtents = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetCharacterExtents",
            LinuxDBusValue.Int32(1), LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordWindow)));
        Assert.Equal(new[] { 60, 30, 20, 20 }, charExtents.Body.Select(v => v.AsInt32()).ToArray());
        var rangeExtents = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetRangeExtents",
            LinuxDBusValue.Int32(1), LinuxDBusValue.Int32(3), LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordParent)));
        Assert.Equal(new[] { 40, 20, 40, 20 }, rangeExtents.Body.Select(v => v.AsInt32()).ToArray());

        var offset = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetOffsetAtPoint",
            LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(0), LinuxDBusValue.UInt32(LinuxAtSpiGeometry.CoordWindow)));
        Assert.Equal(-1, offset.Body[0].AsInt32());

        var selection = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetSelection", LinuxDBusValue.Int32(0)));
        Assert.Equal(1, selection.Body[0].AsInt32());
        Assert.Equal(3, selection.Body[1].AsInt32());
        var secondSelection = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetSelection", LinuxDBusValue.Int32(1)));
        Assert.Equal("org.freedesktop.DBus.Error.InvalidArgs", secondSelection.ErrorName);

        foreach (var (member, args) in new (string, LinuxDBusValue[])[]
        {
            ("AddSelection", new[] { LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(1) }),
            ("RemoveSelection", new[] { LinuxDBusValue.Int32(0) }),
            ("SetSelection", new[] { LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(1) }),
            ("SetCaretOffset", new[] { LinuxDBusValue.Int32(0) }),
        })
        {
            var reply = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, member, args));
            Assert.False(reply.Body[0].AsBoolean());
        }
    }

    [Fact]
    public void Text_boundary_queries_dispatch_to_the_shared_segmenter_with_code_point_offsets()
    {
        // "Hi \U0001F600 there. Bye\nnext"：\U0001F600 占两个 UTF-16 码元，但偏移按码位计
        using var bridge = CreateBridge(scale: 1.0, fieldText: "Hi \U0001F600 there. Bye\nnext");
        string fieldPath = PathOf("field");

        (string, int, int) Query(string member, int offset, uint type)
        {
            var reply = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, member,
                LinuxDBusValue.Int32(offset), LinuxDBusValue.UInt32(type)));
            Assert.Equal("sii", LinuxDBusSignature.Of(reply.Body));
            return (reply.Body[0].AsString(), reply.Body[1].AsInt32(), reply.Body[2].AsInt32());
        }

        Assert.Equal(("\U0001F600", 3, 4), Query("GetTextAtOffset", 3, LinuxAtSpiTextBoundary.Char));
        Assert.Equal(("there. ", 5, 12), Query("GetTextAtOffset", 6, LinuxAtSpiTextBoundary.WordStart));
        Assert.Equal(("Hi \U0001F600 ", 0, 5), Query("GetTextBeforeOffset", 6, LinuxAtSpiTextBoundary.WordStart));
        Assert.Equal(("Bye\n", 12, 16), Query("GetTextAfterOffset", 6, LinuxAtSpiTextBoundary.WordStart));
        Assert.Equal(("Hi \U0001F600 there. ", 0, 12), Query("GetTextAtOffset", 1, LinuxAtSpiTextBoundary.SentenceStart));
        Assert.Equal(("next", 16, 20), Query("GetTextAfterOffset", 0, LinuxAtSpiTextBoundary.LineStart));
        Assert.Equal(("there", 5, 10), Query("GetStringAtOffset", 10, LinuxAtSpiTextGranularity.Word));
        Assert.Equal(("Hi \U0001F600 there. Bye", 0, 15), Query("GetStringAtOffset", 4, LinuxAtSpiTextGranularity.Line));
        Assert.Equal(("", 0, 0), Query("GetTextAtOffset", 21, LinuxAtSpiTextBoundary.Char));

        var ch = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetCharacterAtOffset", LinuxDBusValue.Int32(3)));
        Assert.Equal(0x1F600, ch.Body[0].AsInt32());
        Assert.Equal(20, GetProperty(bridge, fieldPath, LinuxAtSpiInterfaces.Text, "CharacterCount").AsInt32());
        var slice = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.Text, "GetText",
            LinuxDBusValue.Int32(3), LinuxDBusValue.Int32(5)));
        Assert.Equal("\U0001F600 ", slice.Body[0].AsString());
    }

    [Fact]
    public void EditableText_edits_go_through_set_value()
    {
        using var bridge = CreateBridge(scale: 1.0);
        string fieldPath = PathOf("field");
        var values = new List<string?>();
        bridge.ActionHandler = r => { values.Add(r.Value); return r.Action == AccessibilityActionKind.SetValue; };

        Assert.True(bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.EditableText, "InsertText",
            LinuxDBusValue.Int32(5), LinuxDBusValue.String(" world"), LinuxDBusValue.Int32(6))).Body[0].AsBoolean());
        Assert.True(bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.EditableText, "DeleteText",
            LinuxDBusValue.Int32(1), LinuxDBusValue.Int32(4))).Body[0].AsBoolean());
        Assert.Equal(new[] { "Hello world", "Ho" }, values);

        var copy = bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.EditableText, "CopyText",
            LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(1)));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, copy.Type);
        Assert.Empty(copy.Body);
        Assert.False(bridge.HandleDBusCall(Call(fieldPath, LinuxAtSpiInterfaces.EditableText, "PasteText",
            LinuxDBusValue.Int32(0))).Body[0].AsBoolean());
    }

    // ---------------------------------------------------------------- helpers

    static WaylandAccessibilityBridge CreateBridge(double scale, string fieldText = "Hello")
    {
        var bridge = new WaylandAccessibilityBridge(Bus, scaleProvider: () => scale, activateImmediately: true);
        bridge.Update(Snapshot(fieldText));
        return bridge;
    }

    static AccessibilitySnapshot Snapshot(string fieldText = "Hello")
    {
        var root = new AccessibilityNodeSnapshot
        {
            Id = "root", Role = "root", Name = "Main", ChildIds = new[] { "group" }, Bounds = new Rect(0, 0, 800, 600),
        };
        var group = new AccessibilityNodeSnapshot
        {
            Id = "group", Role = "group", ParentId = "root", ChildIds = new[] { "label", "field", "slider" },
            Bounds = new Rect(20, 10, 400, 300),
        };
        var label = new AccessibilityNodeSnapshot
        {
            Id = "label", Role = "label", Name = "Name", ParentId = "group", Bounds = new Rect(20, 10, 200, 20),
        };
        var field = new AccessibilityNodeSnapshot
        {
            Id = "field",
            Role = "textbox",
            Name = "Name",
            Description = "Your name",
            ParentId = "group",
            Bounds = new Rect(40, 30, 100, 20),
            LabelledBy = new[] { "label" },
            Actions = new[] { AccessibilityActionKind.SetValue, AccessibilityActionKind.Focus },
            Text = new AccessibilityTextSnapshot { Value = fieldText, SelectionStart = 1, SelectionEnd = 3, SelectionFocus = 3 },
        };
        var slider = new AccessibilityNodeSnapshot
        {
            Id = "slider", Role = "slider", Value = "50", ParentId = "group", Bounds = new Rect(40, 80, 200, 20),
            Actions = new[] { AccessibilityActionKind.Increment, AccessibilityActionKind.Decrement },
        };
        return new AccessibilitySnapshot
        {
            Version = 1, RootId = "root", Nodes = new[] { root, group, label, field, slider },
        };
    }

    static string PathOf(string id) => LinuxAtSpiPaths.ForNode(id, "root");

    static LinuxDBusMessage Call(string path, string iface, string member, params LinuxDBusValue[] body) =>
        LinuxDBusMessage.MethodCall(Bus, path, iface, member, body);

    static LinuxDBusValue GetProperty(WaylandAccessibilityBridge bridge, string path, string iface, string property)
    {
        var reply = bridge.HandleDBusCall(Call(path, LinuxAtSpiInterfaces.Properties, "Get",
            LinuxDBusValue.String(iface), LinuxDBusValue.String(property)));
        Assert.Equal(LinuxDBusMessageType.MethodReturn, reply.Type);
        return reply.Body[0].Inner!;
    }

    static int[] Extents(WaylandAccessibilityBridge bridge, string path, int coordType)
    {
        var reply = bridge.HandleDBusCall(Call(path, LinuxAtSpiInterfaces.Component, "GetExtents",
            LinuxDBusValue.UInt32((uint)coordType)));
        return reply.Body[0].Items.Select(v => v.AsInt32()).ToArray();
    }

    static IEnumerable<(string Interface, string Member, string[] In, string Out)> AdvertisedMethods()
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(LinuxAtSpiIntrospection.Xml), settings);
        var doc = XDocument.Load(reader);
        var result = new List<(string, string, string[], string)>();
        foreach (var iface in doc.Descendants("interface"))
        {
            string ifaceName = (string?)iface.Attribute("name") ?? "";
            foreach (var method in iface.Elements("method"))
            {
                var args = method.Elements("arg").ToList();
                result.Add((ifaceName, (string?)method.Attribute("name") ?? "",
                    args.Where(a => (string?)a.Attribute("direction") == "in").Select(a => (string?)a.Attribute("type") ?? "").ToArray(),
                    string.Concat(args.Where(a => (string?)a.Attribute("direction") == "out").Select(a => (string?)a.Attribute("type") ?? ""))));
            }
        }
        Assert.NotEmpty(result);
        return result;
    }

    static LinuxDBusValue DefaultArgument(string signature) => signature switch
    {
        "i" => LinuxDBusValue.Int32(0),
        "u" => LinuxDBusValue.UInt32(1),
        "s" => LinuxDBusValue.String(""),
        _ => throw new InvalidOperationException($"No default argument for '{signature}'."),
    };

    static LinuxDBusValue[] PropertiesArguments(string member) => member switch
    {
        "Get" => new[] { LinuxDBusValue.String(LinuxAtSpiInterfaces.Accessible), LinuxDBusValue.String("Name") },
        "GetAll" => new[] { LinuxDBusValue.String(LinuxAtSpiInterfaces.Accessible) },
        "Set" => new[]
        {
            LinuxDBusValue.String(LinuxAtSpiInterfaces.Application), LinuxDBusValue.String("Id"),
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(7)),
        },
        _ => Array.Empty<LinuxDBusValue>(),
    };
}
