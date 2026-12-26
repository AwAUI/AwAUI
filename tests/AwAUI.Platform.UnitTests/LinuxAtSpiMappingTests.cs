using System;
using System.Collections.Generic;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

/// <summary>ARIA 快照 → AT-SPI 角色 / 状态位 / 动作 / 接口 / 关系 / 对象路径。</summary>
public class LinuxAtSpiMappingTests
{
    static AccessibilityNodeSnapshot Node(string role, string[]? states = null, string? name = null,
        AccessibilityActionKind[]? actions = null, AccessibilityTextSnapshot? text = null) =>
        new AccessibilityNodeSnapshot
        {
            Id = "n",
            Role = role,
            Name = name,
            States = states ?? Array.Empty<string>(),
            Actions = actions ?? Array.Empty<AccessibilityActionKind>(),
            Text = text,
        };

    [Theory]
    [InlineData("button", 43)]
    [InlineData("checkbox", 7)]
    [InlineData("radio", 44)]
    [InlineData("textbox", 61)]
    [InlineData("list", 31)]
    [InlineData("listitem", 32)]
    [InlineData("tab", 37)]
    [InlineData("tablist", 38)]
    [InlineData("slider", 51)]
    [InlineData("progressbar", 42)]
    [InlineData("heading", 83)]
    [InlineData("img", 27)]
    [InlineData("dialog", 16)]
    [InlineData("table", 55)]
    [InlineData("cell", 56)]
    [InlineData("link", 88)]
    [InlineData("root", 23)]
    [InlineData("madeup", 67)]
    public void Aria_roles_map_to_at_spi_roles(string role, int expected) =>
        Assert.Equal(expected, LinuxAtSpiMapping.Role(role));

    [Fact]
    public void Role_names_are_the_at_spi_canonical_strings()
    {
        Assert.Equal("push button", LinuxAtSpiRoles.Name(LinuxAtSpiRoles.PushButton));
        Assert.Equal("check box", LinuxAtSpiRoles.Name(LinuxAtSpiRoles.CheckBox));
        Assert.Equal("list item", LinuxAtSpiRoles.Name(LinuxAtSpiRoles.ListItem));
        Assert.Equal("static", LinuxAtSpiRoles.Name(LinuxAtSpiRoles.Static));
        Assert.Equal("landmark", LinuxAtSpiRoles.Name(LinuxAtSpiRoles.Landmark));
        Assert.Equal("unknown", LinuxAtSpiRoles.Name(999));
        Assert.Equal("push button", LinuxAtSpiMapping.RoleName(Node("button")));
    }

    [Fact]
    public void Enum_values_match_at_spi_constants()
    {
        // AtspiRole（atspi-constants.h）
        Assert.Equal(16, LinuxAtSpiRoles.Dialog);
        Assert.Equal(37, LinuxAtSpiRoles.PageTab);
        Assert.Equal(43, LinuxAtSpiRoles.PushButton);
        Assert.Equal(55, LinuxAtSpiRoles.Table);
        Assert.Equal(61, LinuxAtSpiRoles.Text);
        Assert.Equal(87, LinuxAtSpiRoles.Form);
        Assert.Equal(88, LinuxAtSpiRoles.Link);
        Assert.Equal(90, LinuxAtSpiRoles.TableRow);
        Assert.Equal(110, LinuxAtSpiRoles.Landmark);
        Assert.Equal(116, LinuxAtSpiRoles.Static);

        // AtspiStateType
        Assert.Equal(8, LinuxAtSpiStates.Enabled);
        Assert.Equal(12, LinuxAtSpiStates.Focused);
        Assert.Equal(25, LinuxAtSpiStates.Showing);
        Assert.Equal(30, LinuxAtSpiStates.Visible);
        Assert.Equal(32, LinuxAtSpiStates.Indeterminate);
        Assert.Equal(43, LinuxAtSpiStates.ReadOnly);

        // AtspiRelationType
        Assert.Equal(2, LinuxAtSpiRelations.LabelledBy);
        Assert.Equal(3, LinuxAtSpiRelations.ControllerFor);
        Assert.Equal(17, LinuxAtSpiRelations.DescriptionFor);
        Assert.Equal(18, LinuxAtSpiRelations.DescribedBy);
    }

    [Fact]
    public void Read_only_text_is_reported_as_read_only()
    {
        var node = Node("textbox", new[] { "readonly" }, text: new AccessibilityTextSnapshot { Value = "abc" });
        var set = LinuxAtSpiMapping.States(node);
        Assert.True(set.IsSet(LinuxAtSpiStates.ReadOnly));
        Assert.False(set.IsSet(LinuxAtSpiStates.Editable));
    }

    [Fact]
    public void Disabled_nodes_clear_enabled_and_sensitive_but_stay_visible()
    {
        var set = LinuxAtSpiMapping.States(Node("button", new[] { "disabled" }));
        Assert.False(set.IsSet(LinuxAtSpiStates.Enabled));
        Assert.False(set.IsSet(LinuxAtSpiStates.Sensitive));
        Assert.True(set.IsSet(LinuxAtSpiStates.Showing));
        Assert.True(set.IsSet(LinuxAtSpiStates.Visible));
        Assert.True(set.IsSet(LinuxAtSpiStates.Focusable)); // 交互角色可聚焦
    }

    [Fact]
    public void Checked_selected_expanded_and_focused_map_to_distinct_bits()
    {
        var set = LinuxAtSpiMapping.States(Node("checkbox",
            new[] { "checked", "selected", "expanded", "focused" }));
        Assert.True(set.IsSet(LinuxAtSpiStates.Checked));
        Assert.True(set.IsSet(LinuxAtSpiStates.Checkable));
        Assert.True(set.IsSet(LinuxAtSpiStates.Selected));
        Assert.True(set.IsSet(LinuxAtSpiStates.Selectable));
        Assert.True(set.IsSet(LinuxAtSpiStates.Expanded));
        Assert.True(set.IsSet(LinuxAtSpiStates.Expandable));
        Assert.True(set.IsSet(LinuxAtSpiStates.Focused));
        Assert.True(set.IsSet(LinuxAtSpiStates.Focusable));
    }

    [Fact]
    public void Mixed_state_maps_to_indeterminate()
    {
        var set = LinuxAtSpiMapping.States(Node("checkbox", new[] { "mixed" }));
        Assert.True(set.IsSet(LinuxAtSpiStates.Indeterminate));
        Assert.False(set.IsSet(LinuxAtSpiStates.Checked));
    }

    [Fact]
    public void Hidden_nodes_are_not_showing_and_readonly_text_is_not_editable()
    {
        var node = Node("textbox", new[] { "hidden", "readonly" },
            text: new AccessibilityTextSnapshot { Value = "abc", SelectionFocus = 3 });
        var set = LinuxAtSpiMapping.States(node);
        Assert.False(set.IsSet(LinuxAtSpiStates.Showing));
        Assert.False(set.IsSet(LinuxAtSpiStates.Visible));
        Assert.True(set.IsSet(LinuxAtSpiStates.SelectableText));
        Assert.False(set.IsSet(LinuxAtSpiStates.Editable));
        Assert.True(set.IsSet(LinuxAtSpiStates.SingleLine));
    }

    [Fact]
    public void Offscreen_nodes_are_visible_but_not_showing()
    {
        var node = Node("button", Array.Empty<string>());
        Assert.True(LinuxAtSpiMapping.States(node).IsSet(LinuxAtSpiStates.Showing));
        node.IsOffscreen = true;
        var set = LinuxAtSpiMapping.States(node);
        Assert.False(set.IsSet(LinuxAtSpiStates.Showing));
        Assert.True(set.IsSet(LinuxAtSpiStates.Visible));

        // 可滚动到达但当前被裁出视口（VisibleBounds=Empty）时，Showing 也必须为 false
        node.IsOffscreen = false;
        node.VisibleBounds = Rect.Empty;
        Assert.False(LinuxAtSpiMapping.States(node).IsSet(LinuxAtSpiStates.Showing));
    }

    [Fact]
    public void State_bits_above_31_land_in_the_high_word()
    {
        var set = default(LinuxAtSpiStateSet);
        set.Set(LinuxAtSpiStates.Visible);
        Assert.Equal(0u, set.Hi);
        Assert.NotEqual(0u, set.Lo);

        set = default(LinuxAtSpiStateSet);
        set.Set(LinuxAtSpiStates.ManagesDescendants); // 31
        Assert.NotEqual(0u, set.Lo);
        Assert.Equal(0u, set.Hi);

        set = default(LinuxAtSpiStateSet);
        set.Set(LinuxAtSpiStates.Indeterminate); // 32
        Assert.Equal(0u, set.Lo);
        Assert.Equal(1u, set.Hi);

        set.Set(LinuxAtSpiStates.Required); // 33
        Assert.Equal(3u, set.Hi);
        Assert.True(set.IsSet(32));
        Assert.False(set.IsSet(31));
    }

    [Fact]
    public void Action_names_follow_the_at_spi_vocabulary()
    {
        Assert.Equal("click", LinuxAtSpiMapping.ActionName(AccessibilityActionKind.Invoke));
        Assert.Equal("set value", LinuxAtSpiMapping.ActionName(AccessibilityActionKind.SetValue));
        Assert.Equal("scroll into view", LinuxAtSpiMapping.ActionName(AccessibilityActionKind.ScrollIntoView));
        var node = Node("button", actions: new[]
        {
            AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus,
        });
        Assert.Equal(AccessibilityActionKind.Invoke, LinuxAtSpiMapping.ActionAt(node, 0));
        Assert.Equal(AccessibilityActionKind.Focus, LinuxAtSpiMapping.ActionAt(node, 1));
        Assert.Null(LinuxAtSpiMapping.ActionAt(node, 2));
    }

    [Fact]
    public void Interfaces_depend_on_role_capabilities()
    {
        var root = Node("root");
        // Application 只属于应用对象（LinuxAtSpiApplicationObject）；窗口（快照根）只有 Accessible + Component
        Assert.Equal(new[] { LinuxAtSpiInterfaces.Accessible, LinuxAtSpiInterfaces.Component },
            LinuxAtSpiMapping.Interfaces(root, "root"));

        var button = Node("button", actions: new[] { AccessibilityActionKind.Invoke });
        var buttonInterfaces = LinuxAtSpiMapping.Interfaces(button, "button");
        Assert.Contains(LinuxAtSpiInterfaces.Action, buttonInterfaces);
        Assert.DoesNotContain(LinuxAtSpiInterfaces.Text, buttonInterfaces);
        Assert.DoesNotContain(LinuxAtSpiInterfaces.Value, buttonInterfaces);

        var text = Node("textbox", actions: new[] { AccessibilityActionKind.SetValue },
            text: new AccessibilityTextSnapshot { Value = "hi" });
        var textInterfaces = LinuxAtSpiMapping.Interfaces(text, "textbox");
        Assert.Contains(LinuxAtSpiInterfaces.Text, textInterfaces);
        Assert.Contains(LinuxAtSpiInterfaces.EditableText, textInterfaces);
        Assert.Contains(LinuxAtSpiInterfaces.Value, textInterfaces);
    }

    [Fact]
    public void Relations_map_labelled_by_described_by_and_controls()
    {
        var node = new AccessibilityNodeSnapshot
        {
            Id = "x",
            Role = "textbox",
            LabelledBy = new[] { "label" },
            DescribedBy = new[] { "help" },
            Controls = new[] { "panel" },
        };
        var relations = LinuxAtSpiMapping.Relations(node);
        Assert.Equal(3, relations.Count);
        Assert.Equal(LinuxAtSpiRelations.LabelledBy, relations[0].Type);
        Assert.Equal("label", relations[0].Targets[0]);
        Assert.Equal(LinuxAtSpiRelations.DescribedBy, relations[1].Type);
        Assert.Equal(LinuxAtSpiRelations.ControllerFor, relations[2].Type);

        Assert.Empty(LinuxAtSpiMapping.Relations(Node("button")));
    }

    [Fact]
    public void Attributes_expose_level_position_and_live_region()
    {
        var node = new AccessibilityNodeSnapshot
        {
            Id = "h",
            Role = "heading",
            HeadingLevel = 2,
            PosInSet = 3,
            SetSize = 7,
            LiveRegion = AccessibilityPoliteness.Assertive,
            Description = "desc",
        };
        var attributes = LinuxAtSpiMapping.Attributes(node);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < attributes.Count; i++) map[attributes[i].Key] = attributes[i].Value;
        Assert.Equal("AwAUI", map["toolkit"]);
        Assert.Equal("heading", map["xml-roles"]);
        Assert.Equal("2", map["level"]);
        Assert.Equal("3", map["posinset"]);
        Assert.Equal("7", map["setsize"]);
        Assert.Equal("assertive", map["live"]);
        Assert.Equal("desc", map["description"]);
    }

    [Theory]
    [InlineData("42", 42.0)]
    [InlineData("  3.5 ", 3.5)]
    [InlineData("75%", 75.0)]
    [InlineData("-1", -1.0)]
    [InlineData("abc", null)]
    [InlineData(null, null)]
    public void Numeric_values_are_parsed_invariantly(string? value, double? expected)
    {
        var node = new AccessibilityNodeSnapshot { Id = "v", Role = "slider", Value = value };
        Assert.Equal(expected, LinuxAtSpiMapping.Number(node));
    }

    [Fact]
    public void Object_paths_encode_and_decode_arbitrary_ids()
    {
        // 快照根是窗口；Root 留给应用对象（ROLE_APPLICATION）
        Assert.Equal(LinuxAtSpiPaths.Window, LinuxAtSpiPaths.ForNode("root", "root"));
        Assert.Equal("/org/a11y/atspi/accessible/nbutton", LinuxAtSpiPaths.ForNode("button", "root"));
        Assert.Equal("a_20b", LinuxAtSpiPaths.EncodeId("a b"));
        Assert.Equal("a_5fb", LinuxAtSpiPaths.EncodeId("a_b"));
        Assert.Equal("_", LinuxAtSpiPaths.EncodeId(""));
        Assert.Equal("0", LinuxAtSpiPaths.EncodeId("0"));

        const string id = "标签/1 a_b";
        string encoded = LinuxAtSpiPaths.EncodeId(id);
        Assert.True(LinuxAtSpiPaths.TryDecodeId(encoded, out string? decoded));
        Assert.Equal(id, decoded);

        Assert.True(LinuxAtSpiPaths.TryGetNodeId(LinuxAtSpiPaths.Window, "root", out string? rootId));
        Assert.Equal("root", rootId);
        Assert.False(LinuxAtSpiPaths.TryGetNodeId(LinuxAtSpiPaths.Root, "root", out _));
        Assert.True(LinuxAtSpiPaths.TryGetNodeId("/org/a11y/atspi/accessible/n" + encoded, "root", out string? nodeId));
        Assert.Equal(id, nodeId);
        Assert.False(LinuxAtSpiPaths.TryGetNodeId("/org/a11y/atspi/accessible/whatever", "root", out _));
        Assert.False(LinuxAtSpiPaths.TryGetNodeId("/other/path", "root", out _));
    }

    [Fact]
    public void Interfaces_ignore_role_case_and_text_slices_clamp()
    {
        var slider = new AccessibilityNodeSnapshot { Id = "s", Role = "Slider", Value = "5" };
        Assert.Contains(LinuxAtSpiInterfaces.Value, LinuxAtSpiMapping.Interfaces(slider));
        Assert.Contains(LinuxAtSpiInterfaces.Value, LinuxAtSpiMapping.Interfaces(slider, "SLIDER"));

        var text = new AccessibilityNodeSnapshot { Id = "t", Role = "textbox", Text = new AccessibilityTextSnapshot { Value = "hello" } };
        Assert.Equal("ell", LinuxAtSpiMapping.SliceText(text, 1, 4));
        Assert.Equal("llo", LinuxAtSpiMapping.SliceText(text, 2, -1));
        Assert.Equal("hello", LinuxAtSpiMapping.SliceText(text, -5, 99));
        Assert.Equal("", LinuxAtSpiMapping.SliceText(text, 4, 2));
        Assert.Equal("", LinuxAtSpiMapping.SliceText(null, 0, -1));
    }

    [Fact]
    public void Text_helpers_clamp_offsets_selection_and_edits()
    {
        var node = Node("textbox", text: new AccessibilityTextSnapshot
        {
            Value = "hello", SelectionStart = 4, SelectionEnd = 99, SelectionFocus = 99,
        });
        Assert.Equal(4, LinuxAtSpiMapping.SelectionStart(node));
        Assert.Equal(5, LinuxAtSpiMapping.SelectionEnd(node));
        Assert.Equal(1, LinuxAtSpiMapping.SelectionLength(node));
        Assert.Equal(5, LinuxAtSpiMapping.CaretOffset(node));
        Assert.Equal(0, LinuxAtSpiMapping.SelectionLength(null));

        Assert.Equal('e', LinuxAtSpiMapping.CharacterAt("hello", 1));
        Assert.Equal(-1, LinuxAtSpiMapping.CharacterAt("hello", 5));
        Assert.Equal(-1, LinuxAtSpiMapping.CharacterAt("hello", -1));

        Assert.Equal("heXllo", LinuxAtSpiMapping.InsertText("hello", 2, "X"));
        Assert.Equal("helloX", LinuxAtSpiMapping.InsertText("hello", 99, "X"));
        Assert.Equal("ho", LinuxAtSpiMapping.DeleteText("hello", 1, 4));
        Assert.Equal("hello", LinuxAtSpiMapping.DeleteText("hello", 4, 1));
    }

    [Fact]
    public void Text_helpers_count_code_points_not_utf16_units()
    {
        // "a\U0001F600b\U0001F389c"：5 个字符、7 个 UTF-16 码元；选区 [1, 6) 是 UTF-16 下标（"\U0001F600b\U0001F389"），光标在 6
        const string value = "a\U0001F600b\U0001F389c";
        var node = Node("textbox", text: new AccessibilityTextSnapshot
        {
            Value = value, SelectionStart = 1, SelectionEnd = 6, SelectionFocus = 6,
        });
        Assert.Equal(5, LinuxAtSpiMapping.CharacterCount(node));
        Assert.Equal(1, LinuxAtSpiMapping.SelectionStart(node));
        Assert.Equal(4, LinuxAtSpiMapping.SelectionEnd(node));
        Assert.Equal(3, LinuxAtSpiMapping.SelectionLength(node));
        Assert.Equal(4, LinuxAtSpiMapping.CaretOffset(node));

        // 选区端点落在代理对中间时取该对的起点
        var split = Node("textbox", text: new AccessibilityTextSnapshot { Value = value, SelectionStart = 2, SelectionEnd = 2, SelectionFocus = 2 });
        Assert.Equal(1, LinuxAtSpiMapping.CaretOffset(split));

        Assert.Equal("\U0001F600b", LinuxAtSpiMapping.SliceText(node, 1, 3));
        Assert.Equal("\U0001F389c", LinuxAtSpiMapping.SliceText(node, 3, -1));
        Assert.Equal(0x1F600, LinuxAtSpiMapping.CharacterAt(value, 1));
        Assert.Equal('b', LinuxAtSpiMapping.CharacterAt(value, 2));
        Assert.Equal('c', LinuxAtSpiMapping.CharacterAt(value, 4));
        Assert.Equal(-1, LinuxAtSpiMapping.CharacterAt(value, 5));

        Assert.Equal("a\U0001F600Xb\U0001F389c", LinuxAtSpiMapping.InsertText(value, 2, "X"));
        Assert.Equal("ac", LinuxAtSpiMapping.DeleteText(value, 1, 4));

        Assert.True(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Text, "CharacterCount", node, false, 0,
            () => LinuxDBusValue.String(""), out var countValue));
        Assert.Equal(5, countValue!.AsInt32());
        Assert.True(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Text, "CaretOffset", node, false, 0,
            () => LinuxDBusValue.String(""), out var caretValue));
        Assert.Equal(4, caretValue!.AsInt32());
    }

    [Fact]
    public void Locale_prefers_lc_all_over_lang()
    {
        Assert.Equal("de_DE.UTF-8", LinuxAtSpiMapping.Locale(name => name == "LC_ALL" ? "de_DE.UTF-8" : "en_US.UTF-8"));
        Assert.Equal("en_US.UTF-8", LinuxAtSpiMapping.Locale(name => name == "LANG" ? "en_US.UTF-8" : null));
        Assert.Equal("", LinuxAtSpiMapping.Locale(_ => null));
    }

    [Fact]
    public void Properties_cover_every_advertised_property_and_parse_writes()
    {
        var node = Node("slider", name: "Volume");
        node.Value = "40";
        var parent = LinuxDBusValue.Struct(LinuxDBusValue.String(":1.1"), LinuxDBusValue.ObjectPath("/p"));
        foreach (string iface in new[]
        {
            LinuxAtSpiInterfaces.Accessible, LinuxAtSpiInterfaces.Application, LinuxAtSpiInterfaces.Action,
            LinuxAtSpiInterfaces.Value, LinuxAtSpiInterfaces.Text, LinuxAtSpiInterfaces.EditableText,
        })
        {
            foreach (string property in LinuxAtSpiProperties.Names(iface))
                Assert.True(LinuxAtSpiProperties.TryGet(iface, property, node, false, 7, () => parent, out _),
                    $"{iface}.{property}");
        }
        Assert.True(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Value, "CurrentValue", node, false, 0, () => parent,
            out LinuxDBusValue? current));
        Assert.Equal(40.0, current!.AsDouble());
        Assert.True(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Application, "Id", null, true, 7, () => parent,
            out LinuxDBusValue? id));
        Assert.Equal(7, id!.AsInt32());
        Assert.True(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Accessible, "Name", null, true, 0, () => parent,
            out LinuxDBusValue? rootName));
        Assert.Equal("AwAUI", rootName!.AsString());
        Assert.False(LinuxAtSpiProperties.TryGet(LinuxAtSpiInterfaces.Accessible, "Nope", node, false, 0, () => parent, out _));

        Assert.True(LinuxAtSpiProperties.TryParseSet(LinuxAtSpiInterfaces.Application, "Id",
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(9)), out var write, out _, out _));
        Assert.Equal(new LinuxAtSpiPropertyWrite(LinuxAtSpiPropertyWriteKind.ApplicationId, 9, ""), write);
        Assert.True(LinuxAtSpiProperties.TryParseSet(LinuxAtSpiInterfaces.Value, "CurrentValue",
            LinuxDBusValue.Variant(LinuxDBusValue.Double(2.5)), out write, out _, out _));
        Assert.Equal("2.5", write.Value);
        Assert.False(LinuxAtSpiProperties.TryParseSet(LinuxAtSpiInterfaces.Value, "CurrentValue",
            LinuxDBusValue.Variant(LinuxDBusValue.Int32(2)), out _, out string error, out _));
        Assert.Equal("org.freedesktop.DBus.Error.InvalidArgs", error);
        Assert.False(LinuxAtSpiProperties.TryParseSet(LinuxAtSpiInterfaces.Accessible, "Name",
            LinuxDBusValue.Variant(LinuxDBusValue.String("x")), out _, out error, out _));
        Assert.Equal("org.freedesktop.DBus.Error.PropertyReadOnly", error);
    }

    [Fact]
    public void Password_textbox_maps_to_atspi_password_text_role()
    {
        var password = Node("textbox", states: new[] { "password" });
        var plain = Node("textbox");
        Assert.Equal(LinuxAtSpiRoles.PasswordText, LinuxAtSpiMapping.Role(password));
        Assert.Equal("password text", LinuxAtSpiMapping.RoleName(password));
        Assert.Equal(LinuxAtSpiRoles.Text, LinuxAtSpiMapping.Role(plain));
        Assert.Equal("text", LinuxAtSpiMapping.RoleName(plain));
    }
}
