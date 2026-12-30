namespace AwAUI.UI.UnitTests;

public sealed class ScrollingHitCacheTests
{
    [Fact]
    public void Fractional_scroll_hits_the_same_element_at_a_child_boundary()
    {
        static Node MakeList() => new Div
        {
            Id = "scroller", Class = "scroller",
            Children = [
                new Div { Id = "slot", Class = "slot", Children = [new Div { Id = "child", Class = "chip" }] },
                new Div { Class = "tail" }
            ]
        };
        const string css = """
            .scroller { position:absolute; top:32px; left:20px; width:200px; height:150px; overflow:auto;
                        display:flex; flex-direction:column; border:0; }
            .slot { margin-top:40px; width:100px; height:40px; flex:none; overflow:clip;
                    display:flex; flex-direction:column; background:#abc; }
            .chip { margin-top:6.4px; width:100px; height:12px; background:#135; }
            .tail { height:480px; flex:none; }
            """;
        var (host, _, _) = ScrollSupport.Create(MakeList(), scale: 1.25, css: css, smooth: false);
        var (reference, _, _) = ScrollSupport.Create(MakeList(), scale: 1.25, css: css, smooth: false);
        using (host)
        using (reference)
        {
            reference.Pipeline.IncrementalPaint = false;
            foreach (double y in new[] { 0, 8, 11.2 })
                foreach (var h in new[] { host, reference })
                {
                    h.Root.RootElement.ById("scroller").ScrollController.JumpTo(0, y);
                    h.RunFrame();
                }
            // Device pixel 84 lies immediately above the child's rounded top.
            var boundary = new Point(50, 67.2f);
            Assert.Equal("slot", reference.Pipeline.HitTest(boundary)?.Id);
            Assert.Equal(reference.Pipeline.HitTest(boundary)?.Id, host.Pipeline.HitTest(boundary)?.Id);
        }
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(1.25, "")]
    [InlineData(1.5, "border-radius:12px;")]
    [InlineData(1, "border:2px solid #123;")]
    public void Clipped_rows_match_full_replay_after_scroll_and_layer_changes(double scale, string extra)
    {
        static Node MakeList()
        {
            var extent = new Div { Class = "extent" };
            for (int i = 0; i < 12; i++)
                extent.Children.Add(new Div
                {
                    Id = $"row{i}", Class = "slot", Style = $"top:{40 * i}px;",
                    Children = [new Div { Id = $"child{i}", Class = "tall" }]
                });
            return new Div { Id = "scroller", Class = "scroller", Children = [extent] };
        }

        string css = ScrollSupport.Css + """
            .extent { position:relative; height:480px; }
            .slot { position:absolute; inset-inline:0; height:40px; overflow:clip; box-sizing:border-box; }
            .tall { height:55px; background-color:#135; }
            .slot:nth-child(odd) .tall { background-color:#ea3; }
            """ + ".slot {" + extra + "}";
        var (host, window, _) = ScrollSupport.Create(MakeList(), scale: scale, css: css, smooth: false);
        var (reference, expectedWindow, _) = ScrollSupport.Create(MakeList(), scale: scale, css: css, smooth: false);
        using (host)
        using (reference)
        {
            reference.Pipeline.IncrementalPaint = false;
            foreach (double y in new[] { 8, 16, 24, 32, 40, 48, 56, 123.2, 94.4, 16, 0 })
            {
                foreach (var h in new[] { host, reference })
                {
                    var root = h.Root.RootElement;
                    if (y == 24) root.ById("row11").SetStyleOverride("z-index", "2");
                    root.ById("scroller").ScrollController.JumpTo(0, y);
                    h.RunFrame();
                }
                Assert.True(ScrollSupport.Pixels(window).AsSpan().SequenceEqual(ScrollSupport.Pixels(expectedWindow)));
                foreach (float x in new[] { 22.5f, 28.5f, 64, 213 })
                    for (float py = 29.5f; py <= 181; py += 1)
                    {
                        var point = new Point(x, py);
                        Assert.Equal(reference.Pipeline.HitTest(point)?.Id, host.Pipeline.HitTest(point)?.Id);
                    }
            }
        }
    }
}
