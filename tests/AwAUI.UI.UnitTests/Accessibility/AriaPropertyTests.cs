using AwAUI.UI.Accessibility;

namespace AwAUI.UI.UnitTests.Accessibility;

/// <summary><see cref="ElementNode.AriaHidden"/> 与 <see cref="ElementNode.AriaDisabled"/>：与 <see cref="ElementNode.Attributes"/> 共用同一份值（#205）。</summary>
public class AriaPropertyTests
{
    static UIRoot Mount(Func<Node> render)
    {
        var root = new UIRoot();
        root.Mount(new Lambda { Render = render });
        return root;
    }

    [Fact]
    public void Unset_reads_null_and_setting_null_removes()
    {
        var node = new Div();
        Assert.Null(node.AriaHidden);
        Assert.Null(node.AriaDisabled);
        node.AriaHidden = null;
        node.AriaDisabled = null;
        Assert.Null(node.AttributesOrNull); // 读取与写入 null 都不分配属性表

        node.AriaHidden = true;
        node.AriaDisabled = false;
        Assert.Equal("true", node.Attributes["aria-hidden"]);
        Assert.Equal("false", node.Attributes["aria-disabled"]);
        node.AriaHidden = null;
        node.AriaDisabled = null;
        Assert.Empty(node.Attributes);
    }

    [Fact]
    public void Property_and_attribute_share_one_value_and_the_last_write_wins()
    {
        var attributeLast = new Div { AriaHidden = true, AriaDisabled = true, Attributes = { ["ARIA-HIDDEN"] = "false", ["aria-disabled"] = "false" } };
        Assert.False(attributeLast.AriaHidden);
        Assert.False(attributeLast.AriaDisabled);

        var propertyLast = new Div { Attributes = { ["aria-hidden"] = "false", ["aria-disabled"] = "false" }, AriaHidden = true, AriaDisabled = true };
        Assert.Equal("true", propertyLast.Attributes["aria-hidden"]);
        Assert.Equal("true", propertyLast.Attributes["aria-disabled"]);
        Assert.Equal(2, propertyLast.Attributes.Count);
    }

    [Theory]
    [InlineData("true")]
    [InlineData(" TRUE ")]
    [InlineData("false")]
    [InlineData(" False ")]
    [InlineData("")]
    [InlineData("other")]
    public void Reading_attribute_text_agrees_with_the_accessibility_tree(string text)
    {
        var hidden = new Button { Id = "hidden", Attributes = { ["aria-hidden"] = text } };
        var disabled = new Button { Id = "disabled", Attributes = { ["aria-disabled"] = text } };
        var tree = Mount(() => new Div { Children = { hidden, disabled } }).Accessibility;
        Assert.Equal(hidden.AriaHidden, tree.FindById("hidden") is null);
        Assert.Equal(disabled.AriaDisabled, (tree.FindById("disabled")!.State & AccessibilityState.Disabled) != 0);
    }

    [Fact]
    public void Splat_keeps_the_explicit_property_and_fills_the_missing_one()
    {
        var node = new Div { AriaHidden = false };
        node.MergeAttributes(new AttributeDictionary { ["aria-hidden"] = true, ["aria-disabled"] = true });
        Assert.False(node.AriaHidden);
        Assert.True(node.AriaDisabled);
    }

    [Fact]
    public void Updates_reach_the_element_and_the_accessibility_tree()
    {
        var on = new State<bool?>(true);
        int clicks = 0;
        var root = Mount(() => new Div
        {
            Children =
            {
                new Button { Id = "b", AriaDisabled = on.Value, OnClick = _ => clicks++ },
                new Div { AriaHidden = on.Value, Children = { new Button { Id = "inner" } } },
            },
        });
        var button = root.RootElement.ById("b");
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        Assert.False(button.IsDisabled); // 只影响语义
        Assert.True(button.IsFocusable);
        root.Input.Click(button);
        Assert.Equal(1, clicks);
        Assert.True((root.Accessibility.FindById("b")!.State & AccessibilityState.Disabled) != 0);
        Assert.Null(root.Accessibility.FindById("inner"));

        on.Value = false;
        root.RunFrame();
        Assert.Equal("false", button.GetAttribute("aria-disabled"));
        Assert.True((root.Accessibility.FindById("b")!.State & AccessibilityState.Disabled) == 0);
        Assert.NotNull(root.Accessibility.FindById("inner"));

        on.Value = null;
        root.RunFrame();
        Assert.Null(button.GetAttribute("aria-disabled"));
    }

    [Fact]
    public void Css_attribute_selectors_match_the_typed_properties()
    {
        var on = new State<bool>(true);
        var f = new TextInputFixture(_ => new Div
        {
            Children = { new Div { Id = "a", AriaDisabled = on.Value }, new Div { Id = "h", AriaHidden = on.Value } },
        }, "div { height: 10px } [aria-disabled=\"true\"] { height: 20px } [aria-hidden=\"true\"] { height: 30px }");
        Assert.Equal(20, f.Host.Root.RootElement.ById("a").BoundingRect.Height);
        Assert.Equal(30, f.Host.Root.RootElement.ById("h").BoundingRect.Height);

        on.Value = false;
        f.Frame();
        Assert.Equal(10, f.Host.Root.RootElement.ById("a").BoundingRect.Height);
        Assert.Equal(10, f.Host.Root.RootElement.ById("h").BoundingRect.Height);
    }
}
