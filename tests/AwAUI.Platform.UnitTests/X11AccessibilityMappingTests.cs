using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>ARIA 快照 → AT-SPI 角色 / 状态位 / 动作 / 接口 / 关系 / 对象路径。</summary>
public class X11AccessibilityMappingTests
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
        Assert.Equal(expected, X11AccessibilityMapping.Role(role));

    [Fact]
    public void Role_names_are_the_at_spi_canonical_strings()
    {
        Assert.Equal("push button", X11AccessibilityRoles.Name(X11AccessibilityRoles.PushButton));
        Assert.Equal("check box", X11AccessibilityRoles.Name(X11AccessibilityRoles.CheckBox));
        Assert.Equal("list item", X11AccessibilityRoles.Name(X11AccessibilityRoles.ListItem));
        Assert.Equal("static", X11AccessibilityRoles.Name(X11AccessibilityRoles.Static));
        Assert.Equal("landmark", X11AccessibilityRoles.Name(X11AccessibilityRoles.Landmark));
        Assert.Equal("unknown", X11AccessibilityRoles.Name(999));
        Assert.Equal("push button", X11AccessibilityMapping.RoleName(Node("button")));
    }

    [Fact]
    public void Enum_values_match_at_spi_constants()
    {
        // AtspiRole（atspi-constants.h）
        Assert.Equal(16, X11AccessibilityRoles.Dialog);
        Assert.Equal(37, X11AccessibilityRoles.PageTab);
        Assert.Equal(43, X11AccessibilityRoles.PushButton);
        Assert.Equal(55, X11AccessibilityRoles.Table);
        Assert.Equal(61, X11AccessibilityRoles.Text);
        Assert.Equal(87, X11AccessibilityRoles.Form);
        Assert.Equal(88, X11AccessibilityRoles.Link);
        Assert.Equal(90, X11AccessibilityRoles.TableRow);
        Assert.Equal(110, X11AccessibilityRoles.Landmark);
        Assert.Equal(116, X11AccessibilityRoles.Static);

        // AtspiStateType
        Assert.Equal(8, X11AccessibilityStates.Enabled);
        Assert.Equal(12, X11AccessibilityStates.Focused);
        Assert.Equal(25, X11AccessibilityStates.Showing);
        Assert.Equal(30, X11AccessibilityStates.Visible);
        Assert.Equal(32, X11AccessibilityStates.Indeterminate);
        Assert.Equal(43, X11AccessibilityStates.ReadOnly);

        // AtspiRelationType
        Assert.Equal(2, X11AccessibilityRelations.LabelledBy);
        Assert.Equal(3, X11AccessibilityRelations.ControllerFor);
        Assert.Equal(17, X11AccessibilityRelations.DescriptionFor);
        Assert.Equal(18, X11AccessibilityRelations.DescribedBy);
    }

    [Fact]
    public void Read_only_text_is_reported_as_read_only()
    {
        var node = Node("textbox", new[] { "readonly" }, text: new AccessibilityTextSnapshot { Value = "abc" });
        var set = X11AccessibilityMapping.States(node);
        Assert.True(set.IsSet(X11AccessibilityStates.ReadOnly));
        Assert.False(set.IsSet(X11AccessibilityStates.Editable));
    }

    [Fact]
    public void Disabled_nodes_clear_enabled_and_sensitive_but_stay_visible()
    {
        var set = X11AccessibilityMapping.States(Node("button", new[] { "disabled" }));
        Assert.False(set.IsSet(X11AccessibilityStates.Enabled));
        Assert.False(set.IsSet(X11AccessibilityStates.Sensitive));
        Assert.True(set.IsSet(X11AccessibilityStates.Showing));
        Assert.True(set.IsSet(X11AccessibilityStates.Visible));
        Assert.True(set.IsSet(X11AccessibilityStates.Focusable)); // 交互角色可聚焦
    }

    [Fact]
    public void Checked_selected_expanded_and_focused_map_to_distinct_bits()
    {
        var set = X11AccessibilityMapping.States(Node("checkbox",
            new[] { "checked", "selected", "expanded", "focused" }));
        Assert.True(set.IsSet(X11AccessibilityStates.Checked));
        Assert.True(set.IsSet(X11AccessibilityStates.Checkable));
        Assert.True(set.IsSet(X11AccessibilityStates.Selected));
        Assert.True(set.IsSet(X11AccessibilityStates.Selectable));
        Assert.True(set.IsSet(X11AccessibilityStates.Expanded));
        Assert.True(set.IsSet(X11AccessibilityStates.Expandable));
        Assert.True(set.IsSet(X11AccessibilityStates.Focused));
        Assert.True(set.IsSet(X11AccessibilityStates.Focusable));
    }

    [Fact]
    public void Mixed_state_maps_to_indeterminate()
    {
        var set = X11AccessibilityMapping.States(Node("checkbox", new[] { "mixed" }));
        Assert.True(set.IsSet(X11AccessibilityStates.Indeterminate));
        Assert.False(set.IsSet(X11AccessibilityStates.Checked));
    }

    [Fact]
    public void Hidden_nodes_are_not_showing_and_readonly_text_is_not_editable()
    {
        var node = Node("textbox", new[] { "hidden", "readonly" },
            text: new AccessibilityTextSnapshot { Value = "abc", SelectionFocus = 3 });
        var set = X11AccessibilityMapping.States(node);
        Assert.False(set.IsSet(X11AccessibilityStates.Showing));
        Assert.False(set.IsSet(X11AccessibilityStates.Visible));
        Assert.True(set.IsSet(X11AccessibilityStates.SelectableText));
        Assert.False(set.IsSet(X11AccessibilityStates.Editable));
        Assert.True(set.IsSet(X11AccessibilityStates.SingleLine));
    }

    [Fact]
    public void State_bits_above_31_land_in_the_high_word()
    {
        var set = default(X11AccessibilityStateSet);
        set.Set(X11AccessibilityStates.Visible);
        Assert.Equal(0u, set.Hi);
        Assert.NotEqual(0u, set.Lo);

        set = default(X11AccessibilityStateSet);
        set.Set(X11AccessibilityStates.ManagesDescendants); // 31
        Assert.NotEqual(0u, set.Lo);
        Assert.Equal(0u, set.Hi);

        set = default(X11AccessibilityStateSet);
        set.Set(X11AccessibilityStates.Indeterminate); // 32
        Assert.Equal(0u, set.Lo);
        Assert.Equal(1u, set.Hi);

        set.Set(X11AccessibilityStates.Required); // 33
        Assert.Equal(3u, set.Hi);
        Assert.True(set.IsSet(32));
        Assert.False(set.IsSet(31));
    }

    [Fact]
    public void Action_names_follow_the_at_spi_vocabulary()
    {
        Assert.Equal("click", X11AccessibilityMapping.ActionName(AccessibilityActionKind.Invoke));
        Assert.Equal("set value", X11AccessibilityMapping.ActionName(AccessibilityActionKind.SetValue));
        Assert.Equal("scroll into view", X11AccessibilityMapping.ActionName(AccessibilityActionKind.ScrollIntoView));
        var node = Node("button", actions: new[]
        {
            AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus,
        });
        Assert.Equal(AccessibilityActionKind.Invoke, X11AccessibilityMapping.ActionAt(node, 0));
        Assert.Equal(AccessibilityActionKind.Focus, X11AccessibilityMapping.ActionAt(node, 1));
        Assert.Null(X11AccessibilityMapping.ActionAt(node, 2));
    }

    [Fact]
    public void Interfaces_depend_on_role_capabilities()
    {
        var root = Node("root");
        Assert.Contains(X11AccessibilityInterfaces.Application, X11AccessibilityMapping.Interfaces(root, true, "root"));
        Assert.DoesNotContain(X11AccessibilityInterfaces.Application, X11AccessibilityMapping.Interfaces(root, false, "root"));

        var button = Node("button", actions: new[] { AccessibilityActionKind.Invoke });
        var buttonInterfaces = X11AccessibilityMapping.Interfaces(button, false, "button");
        Assert.Contains(X11AccessibilityInterfaces.Action, buttonInterfaces);
        Assert.DoesNotContain(X11AccessibilityInterfaces.Text, buttonInterfaces);
        Assert.DoesNotContain(X11AccessibilityInterfaces.Value, buttonInterfaces);

        var text = Node("textbox", actions: new[] { AccessibilityActionKind.SetValue },
            text: new AccessibilityTextSnapshot { Value = "hi" });
        var textInterfaces = X11AccessibilityMapping.Interfaces(text, false, "textbox");
        Assert.Contains(X11AccessibilityInterfaces.Text, textInterfaces);
        Assert.Contains(X11AccessibilityInterfaces.EditableText, textInterfaces);
        Assert.Contains(X11AccessibilityInterfaces.Value, textInterfaces);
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
        var relations = X11AccessibilityMapping.Relations(node);
        Assert.Equal(3, relations.Count);
        Assert.Equal(X11AccessibilityRelations.LabelledBy, relations[0].Type);
        Assert.Equal("label", relations[0].Targets[0]);
        Assert.Equal(X11AccessibilityRelations.DescribedBy, relations[1].Type);
        Assert.Equal(X11AccessibilityRelations.ControllerFor, relations[2].Type);

        Assert.Empty(X11AccessibilityMapping.Relations(Node("button")));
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
        var attributes = X11AccessibilityMapping.Attributes(node);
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
        Assert.Equal(expected, X11AccessibilityMapping.Number(node));
    }

    [Fact]
    public void Object_paths_encode_and_decode_arbitrary_ids()
    {
        Assert.Equal(X11AccessibilityPaths.Root, X11AccessibilityPaths.ForNode("root", "root"));
        Assert.Equal("/org/a11y/atspi/accessible/nbutton", X11AccessibilityPaths.ForNode("button", "root"));
        Assert.Equal("a_20b", X11AccessibilityPaths.EncodeId("a b"));
        Assert.Equal("a_5fb", X11AccessibilityPaths.EncodeId("a_b"));
        Assert.Equal("_", X11AccessibilityPaths.EncodeId(""));
        Assert.Equal("0", X11AccessibilityPaths.EncodeId("0"));

        const string id = "标签/1 a_b";
        string encoded = X11AccessibilityPaths.EncodeId(id);
        Assert.True(X11AccessibilityPaths.TryDecodeId(encoded, out string? decoded));
        Assert.Equal(id, decoded);

        Assert.True(X11AccessibilityPaths.TryGetNodeId(X11AccessibilityPaths.Root, "root", out string? rootId));
        Assert.Equal("root", rootId);
        Assert.True(X11AccessibilityPaths.TryGetNodeId("/org/a11y/atspi/accessible/n" + encoded, "root", out string? nodeId));
        Assert.Equal(id, nodeId);
        Assert.False(X11AccessibilityPaths.TryGetNodeId("/org/a11y/atspi/accessible/whatever", "root", out _));
        Assert.False(X11AccessibilityPaths.TryGetNodeId("/other/path", "root", out _));
    }
}
