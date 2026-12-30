namespace AwAUI.UI.UnitTests;

public sealed class BindingStorageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Binding_only_elements_unlink_and_catch_up_when_moved_between_roots(bool nested)
    {
        var text = new TextElement();
        var state = new State<string>("start");
        int calls = 0;
        text.SetBinding(ElementBindingTarget.TextContent, () => { calls++; return state.Value; });
        Assert.True(text.HasTextBinding);
        Assert.Equal(new TextElement().AttributeNameFilter, text.AttributeNameFilter);
        var host = nested ? new Element("div") : (Element)text;
        if (nested) host.InsertChildDirect(text);
        var first = new UIRoot();
        var second = new UIRoot();
        first.RootElement.InsertChildDirect(host);
        state.Value = "one";
        first.RunFrame();
        Assert.Equal("one", text.Content);
        Assert.True(first.RootElement.RemoveChildDirect(host));
        first.RunFrame();
        int previous = calls;
        state.Value = "two";
        first.RunFrame();
        Assert.Equal(previous, calls);
        Assert.Equal("one", text.Content);
        second.RootElement.InsertChildDirect(host);
        second.RunFrame();
        Assert.Equal("two", text.Content);
        state.Value = "three";
        second.RunFrame();
        Assert.Equal("three", text.Content);
        Assert.Equal(previous + 2, calls);
        Assert.True(second.RootElement.RemoveChildDirect(host));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("style")]
    [InlineData("none")]
    public void Mixed_bindings_survive_extra_metadata_and_independent_removal(string metadata)
    {
        var text = new TextElement();
        var root = new UIRoot();
        root.RootElement.InsertChildDirect(text);
        var tone = new State<string>("low");
        var value = new State<string>("1");
        text.SetBinding(ElementBindingTarget.Class, () => tone.Value);
        text.SetFormattedTextBinding(e => e.SetFormattedContent(value.Value));
        var attributes = text.AttributeNameFilter;
        if (metadata == "id") text.SetId("target");
        if (metadata == "style") text.SetInlineStyle("color:red");
        Assert.Equal(metadata == "id" ? "target" : null, text.GetAttribute("id"));
        Assert.Equal(metadata == "style" ? "color:red" : null, text.GetAttribute("style"));
        Assert.Equal(attributes, attributes & text.AttributeNameFilter);
        value.Value = "2";
        tone.Value = "high";
        root.RunFrame();
        Assert.True(text.HasClass("high"));
        Assert.Equal("2", text.Content);
        text.SetBinding(ElementBindingTarget.Class, null);
        text.SetBinding(ElementBindingTarget.TextContent, () => "v" + value.Value);
        value.Value = "3";
        tone.Value = "low";
        root.RunFrame();
        Assert.True(text.HasClass("high"));
        Assert.Equal("v3", text.Content);
        text.SetFormattedTextBinding(null);
        Assert.False(text.HasTextBinding);
        value.Value = "4";
        root.RunFrame();
        Assert.Equal("v3", text.Content);
        text.SetFormattedTextBinding(e => e.SetFormattedContent(value.Value));
        Assert.True(text.HasTextBinding);
        Assert.Equal("4", text.Content);
        Assert.Equal(metadata == "id" ? "target" : null, text.GetAttribute("id"));
        Assert.Equal(metadata == "style" ? "color:red" : null, text.GetAttribute("style"));
        Assert.True(root.RootElement.RemoveChildDirect(text));
    }

    [Fact]
    public void Style_binding_can_expand_storage_while_the_observer_chain_is_being_created()
    {
        var state = new State<bool>(false);
        var text = new TextElement();
        text.SetBinding(ElementBindingTarget.TextContent, () => state.Value ? "active" : "inactive");
        text.SetBinding(ElementBindingTarget.Style, () => state.Value ? "color:red" : "color:blue");
        var root = new UIRoot();
        root.RootElement.InsertChildDirect(text);
        state.Value = true;
        root.RunFrame();
        Assert.Equal("color:red", text.GetAttribute("style"));
        Assert.Equal("active", text.Content);
        text.SetBinding(ElementBindingTarget.Style, null);
        state.Value = false;
        root.RunFrame();
        Assert.Equal("color:red", text.GetAttribute("style"));
        Assert.Equal("inactive", text.Content);
        Assert.True(root.RootElement.RemoveChildDirect(text));
    }
}
