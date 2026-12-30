namespace AwAUI.UI.UnitTests;

public sealed class ScrollingTextLeafGeometryTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Text_leaf_scroll_matches_full_layout_including_hits_and_pixels(double scale)
    {
        var list = new Div { Id = "scroller", Class = "scroller" };
        for (int i = 0; i < 16; i++)
        {
            var row = new Div { Class = "row" };
            row.Children.Add(new Text($"Item {i}") { Id = $"label{i}" });
            row.Children.Add(new Text("123.45") { Class = "number" });
            list.Children.Add(row);
        }
        const string css = ScrollSupport.Css + """
            .row { display:flex; align-items:center; padding-left:3.25px; gap:6px; }
            .number { padding:1px 3px; border:1px solid #234; }
            text { white-space:nowrap; }
            """;
        var (host, window, _) = ScrollSupport.Create(list, scale: scale, css: css, smooth: false);
        using (host)
        {
            var root = host.Root.RootElement;
            var controller = root.ById("scroller").ScrollController;
            foreach (double y in new[] { 8.0, 13.25, 74.375, 100.0, 3.125, 0.0 })
            {
                controller.JumpTo(0, y);
                host.RunFrame();
                var before = Enumerable.Range(0, 16).Select(i => root.ById($"label{i}").BoundingRect).ToArray();
                var pixels = ScrollSupport.Pixels(window);
                var hits = Enumerable.Range(0, 10).Select(i => host.Pipeline.HitTest(new Point(35, 38 + i * 13))?.Id).ToArray();
                host.Pipeline.ForceFullGeometryWalk = true;
                host.Pipeline.InvalidateAll();
                root.Render!.Layout!.MarkDirty();
                host.RunFrame();
                host.Pipeline.ForceFullGeometryWalk = false;
                for (int i = 0; i < before.Length; i++) Assert.Equal(before[i], root.ById($"label{i}").BoundingRect);
                for (int i = 0; i < hits.Length; i++) Assert.Equal(hits[i], host.Pipeline.HitTest(new Point(35, 38 + i * 13))?.Id);
                Assert.True(pixels.AsSpan().SequenceEqual(ScrollSupport.Pixels(window)), $"scale={scale}, scroll={y}");
            }
        }
    }
}
