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
        Assert.Contains(LinuxAtSpiInterfaces.Application, LinuxAtSpiMapping.Interfaces(root, true, "root"));
        Assert.DoesNotContain(LinuxAtSpiInterfaces.Application, LinuxAtSpiMapping.Interfaces(root, false, "root"));

        var button = Node("button", actions: new[] { AccessibilityActionKind.Invoke });
        var buttonInterfaces = LinuxAtSpiMapping.Interfaces(button, false, "button");
        Assert.Contains(LinuxAtSpiInterfaces.Action, buttonInterfaces);
        Assert.DoesNotContain(LinuxAtSpiInterfaces.Text, buttonInterfaces);
        Assert.DoesNotContain(LinuxAtSpiInterfaces.Value, buttonInterfaces);

        var text = Node("textbox", actions: new[] { AccessibilityActionKind.SetValue },
            text: new AccessibilityTextSnapshot { Value = "hi" });
        var textInterfaces = LinuxAtSpiMapping.Interfaces(text, false, "textbox");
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
        Assert.Equal(LinuxAtSpiPaths.Root, LinuxAtSpiPaths.ForNode("root", "root"));
        Assert.Equal("/org/a11y/atspi/accessible/nbutton", LinuxAtSpiPaths.ForNode("button", "root"));
        Assert.Equal("a_20b", LinuxAtSpiPaths.EncodeId("a b"));
        Assert.Equal("a_5fb", LinuxAtSpiPaths.EncodeId("a_b"));
        Assert.Equal("_", LinuxAtSpiPaths.EncodeId(""));
        Assert.Equal("0", LinuxAtSpiPaths.EncodeId("0"));

        const string id = "标签/1 a_b";
        string encoded = LinuxAtSpiPaths.EncodeId(id);
        Assert.True(LinuxAtSpiPaths.TryDecodeId(encoded, out string? decoded));
        Assert.Equal(id, decoded);

        Assert.True(LinuxAtSpiPaths.TryGetNodeId(LinuxAtSpiPaths.Root, "root", out string? rootId));
        Assert.Equal("root", rootId);
        Assert.True(LinuxAtSpiPaths.TryGetNodeId("/org/a11y/atspi/accessible/n" + encoded, "root", out string? nodeId));
        Assert.Equal(id, nodeId);
        Assert.False(LinuxAtSpiPaths.TryGetNodeId("/org/a11y/atspi/accessible/whatever", "root", out _));
        Assert.False(LinuxAtSpiPaths.TryGetNodeId("/other/path", "root", out _));
    }

    [Fact]
    public void Interfaces_ignore_role_case_and_text_slices_clamp()
    {
        var slider = new AccessibilityNodeSnapshot { Id = "s", Role = "Slider", Value = "5" };
        Assert.Contains(LinuxAtSpiInterfaces.Value, LinuxAtSpiMapping.Interfaces(slider, isRoot: false));
        Assert.Contains(LinuxAtSpiInterfaces.Value, LinuxAtSpiMapping.Interfaces(slider, false, "SLIDER"));

        var text = new AccessibilityNodeSnapshot { Id = "t", Role = "textbox", Text = new AccessibilityTextSnapshot { Value = "hello" } };
        Assert.Equal("ell", LinuxAtSpiMapping.SliceText(text, 1, 4));
        Assert.Equal("llo", LinuxAtSpiMapping.SliceText(text, 2, -1));
        Assert.Equal("hello", LinuxAtSpiMapping.SliceText(text, -5, 99));
        Assert.Equal("", LinuxAtSpiMapping.SliceText(text, 4, 2));
        Assert.Equal("", LinuxAtSpiMapping.SliceText(null, 0, -1));
    }
}
