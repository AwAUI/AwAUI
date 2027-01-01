namespace AwAUI.UI.UnitTests;

public sealed class DynamicWidthCommitTests
{
    const string Css = """
        .viewport { width: 120px; height: 75px; overflow: auto; }
        .track { height: 6px; width: 100px; overflow: hidden; }
        .bar { height: 6px; background: #ff0055; }
        .bar.green { background: #00ff00; }
        .bar.edge { border-left: 2px solid black; }
        """;

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void Local_width_commit_matches_full_layout_through_scroll_and_class_changes(float scale)
    {
        var style = new State<string>("width: 7px;");
        var classes = new State<string>("bar");
        PipelineHarness Create(bool full)
        {
            var page = new Div { Class = "viewport", Id = "viewport" };
            for (int i = 0; i < 160; i++)
            {
                var bar = new Div { Id = "b" + i, BindClass = () => classes.Value, BindStyle = () => style.Value };
                page.Children.Add(new Div { Class = "track", Children = [bar] });
            }
            var h = new PipelineHarness(page, Css, scale: scale);
            h.Pipeline.ForceFullGeometryWalk = full;
            h.Frame();
            return h;
        }
        var fast = Create(false);
        var reference = Create(true);
        void Step(string inline, string cls, int scroll)
        {
            style.Value = inline;
            classes.Value = cls;
            foreach (var h in new[] { fast, reference })
            {
                h.El("viewport").ScrollController.JumpTo(0, scroll);
                h.Frame();
            }
            for (int i = 0; i < 160; i++)
            {
                var name = "b" + i;
                Assert.Equal(reference.Box(name), fast.Box(name));
                Assert.Equal(reference.El(name).Render!.Ink, fast.El(name).Render!.Ink);
            }
            using var x = fast.Render();
            using var y = reference.Render();
            Assert.True(x.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(y.ToRgbaUnpremultiplied()));
        }
        Step("width: 24.3px;", "bar", 0);
        Step("width: 75.1px;", "bar", 0);
        Assert.True(fast.El("b0").Render!.WidthVariant);
        Step("width: 26px;", "bar green", 0);
        Step("width: 40px;", "bar green", 680);
        Step("width: 160px;", "bar green", 680);
        Step("width: 60%; height: 2px;", "bar edge", 300);
        Assert.False(fast.El("b0").Render!.WidthVariant);
        Step("width: 21.4px;", "bar", 0);
        Step("width: 24.1px;", "bar", 0);
        Assert.Equal(6, fast.Box("b0").Height);
    }

    [Fact]
    public void Text_extras_preserve_content_writer_and_highlights_in_any_order()
    {
        var node = Text.BindFormatted(() => 7);
        var writer = node.BindFormattedWriter;
        Assert.NotNull(writer);
        node.Content = "fallback";
        node.HighlightSpans = [];
        Assert.Same(writer, node.BindFormattedWriter);
        Assert.Equal("fallback", node.Content);
        node.BindFormattedWriter = null;
        Assert.NotNull(node.HighlightSpans);
        Assert.Equal("fallback", node.Content);
        node.Content = null;
        Assert.Null(node.Content);
    }
}
