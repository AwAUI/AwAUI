namespace AwAUI.UI.UnitTests;

public sealed class BindingNotificationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Text_changes_preserve_selection_accessibility_and_observer_order(bool accessibilityFirst)
    {
        var h = new PipelineHarness(new Text("first") { Id = "label" }, deferMount: true);
        if (accessibilityFirst) _ = h.Root.Accessibility;
        h.MountNow();
        h.Frame();
        var tree = h.Root.Accessibility;
        var label = Assert.IsType<TextElement>(h.El("label"));
        var version = tree.Version;
        label.SetFormattedContent("second");
        Assert.Equal(version + 1, tree.Version);
        label.SetFormattedContent("second");
        Assert.Equal(version + 1, tree.Version);
        h.Frame();
        Assert.True(h.Root.Selection.Select(label, 1, 3));
        label.SetFormattedContent("third");
        Assert.False(h.Root.Selection.HasSelection);
        var observer = new RecordingObserver();
        h.Root.AddObserver(observer);
        version = tree.Version;
        label.SetFormattedContent("fourth");
        Assert.Equal(version + 1, tree.Version);
        Assert.Equal(1, observer.Count("text label"));
        h.Root.RemoveObserver(observer);
        label.SetFormattedContent("fifth");
        Assert.Equal(version + 2, tree.Version);
        Assert.Equal(1, observer.Count("text label"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Text_changes_invalidate_empty_and_relational_selectors(bool accessibility)
    {
        var value = new State<string>("abc");
        var h = new PipelineHarness(new Div
        {
            Id = "group",
            Children = [new Text { Id = "label", BindContent = () => value.Value }],
        }, """
            #group { color:red; }
            #group:has(> text:empty) { color:blue; }
            #label { font-size:11px; }
            #label:empty { font-size:16px; }
            """);
        if (accessibility) _ = h.Root.Accessibility;
        h.Frame();
        foreach (var s in new[] { "", "x", "", "abc" })
        {
            value.Value = s;
            h.Frame();
            Assert.Equal(s.Length == 0 ? "16px" : "11px", h.El("label").Render!.Style!.GetPropertyValueText("font-size"));
            Assert.Equal(s.Length == 0 ? "rgb(0, 0, 255)" : "rgb(255, 0, 0)", h.El("group").Render!.Style!.GetPropertyValueText("color"));
        }
    }

    [Fact]
    public void Class_bindings_still_track_changes_when_the_value_is_interned()
    {
        var n = new State<int>(0);
        var h = new PipelineHarness(new Div { BindClass = () => n.Value < 5 ? "low" : "high" });
        h.Frame();
        var observer = new RecordingObserver();
        h.Root.AddObserver(observer);
        for (int i = 1; i <= 10; i++)
        {
            n.Value = i;
            h.Frame();
            Assert.True(h.Root.RootElement.FirstChild!.HasClass(i < 5 ? "low" : "high"));
        }
        Assert.Equal(1, observer.Count("class "));
    }
}
