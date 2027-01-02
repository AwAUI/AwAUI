using System.Globalization;
using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

public class ScrollingUnitTests
{
    static PipelineHarness Create(bool direct, float scale)
    {
        var extent = new Div { Style = "position:relative;height:480px" };
        for (int i = 0; i < 12; i++)
        {
            extent.Children.Add(new Div
            {
                Id = $"row{i}",
                Style = $"position:absolute;overflow:clip;height:40px;top:{i * 40}px;inset-inline:0;",
                Children = [new Div { Class = "box", Children = [new Text($"Item {i}") { Id = $"label{i}" }] }],
            });
        }
        var h = new PipelineHarness(new Div { Id = "view", Children = [extent] }, """
            #view { height:90px; width:150px; overflow:auto; }
            .box { padding:5px; background:#f8f8ff; border-radius:4px; }
            """, 160, 100, scale, deferMount: true);
        h.Pipeline.BuildLayerTree = false;
        h.Pipeline.ReuseRootDisplayListBuffer = direct;
        h.Root.Clock = new ManualUIClock();
        h.MountNow();
        h.Frame();
        return h;
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(2f)]
    public void Entering_clipped_rows_match_retained_lists_on_scroll_and_reverse(float scale)
    {
        var a = Create(true, scale);
        var b = Create(false, scale);
        foreach (int y in new[] { 8, 16, 24, 32, 40, 88, 320, 288, 32, 0 })
        {
            a.El("view").ScrollController!.JumpTo(0, y);
            b.El("view").ScrollController!.JumpTo(0, y);
            a.Root.RunFrame();
            b.Root.RunFrame();
            Assert.True(a.Pipeline.LastFrameScrolled);
            using var actual = a.Render();
            using var expected = b.Render();
            Assert.True(actual.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(expected.ToRgbaUnpremultiplied()), $"Y={y}");
            for (int j = 0; j < 100; j += 3)
            {
                var point = new Point(12, j);
                Assert.Equal(b.Pipeline.HitTest(point)?.Id, a.Pipeline.HitTest(point)?.Id);
            }
        }
    }

    [Theory]
    [InlineData(1.25f)]
    [InlineData(2.625f)]
    [InlineData(3f)]
    public void Fast_scroll_matches_full_geometry_through_clipping_reversals_and_mixed_positions(float scale)
    {
        PipelineHarness Build(bool full)
        {
            var feed = new Div { Id = "feed" };
            for (int i = 0; i < 48; i++)
                feed.Children.Add(new Div
                {
                    Id = $"card{i}", Class = "card",
                    Children = [new Div { Class = "inner", Children = [new Text($"R{i}") { Id = $"t{i}" }] }],
                });
            var h = new PipelineHarness(feed, """
                #feed { width:110px; height:92px; overflow:auto; position:relative; }
                .card { height:33.3px; border:1px solid #384152; border-radius:3px; }
                .inner { padding:2.7px; background:#e9eef8; }
                #card3 { position:sticky; top:0; }
                #card7 { position:relative; left:2px; }
                #card8 { position:absolute; top:246px; left:64px; }
                #card21 { position:fixed; top:62px; left:66px; }
                #card25 { overflow:auto; }
                #card29 { transform:translateY(0.5px); }
                """, 120, 100, scale, deferMount: true);
            h.Pipeline.BuildLayerTree = false;
            h.Pipeline.ReuseRootDisplayListBuffer = !full;
            h.Pipeline.ForceFullGeometryWalk = full;
            h.Root.Clock = new ManualUIClock();
            h.MountNow();
            h.Frame();
            return h;
        }
        var actual = Build(false);
        var reference = Build(true);
        foreach (double y in new[] { 0.75, 34, 120, 241, 850, 971, 1420, 968, 232, 122.25, 0 })
        {
            foreach (var h in new[] { actual, reference })
            {
                h.El("feed").ScrollController.JumpTo(0, y);
                h.Root.RunFrame();
                Assert.True(h.Pipeline.LastFrameScrolled);
            }
            for (int i = 0; i < 48; i++)
            {
                Assert.Equal(reference.Box($"card{i}"), actual.Box($"card{i}"));
                Assert.Equal(reference.Box($"t{i}"), actual.Box($"t{i}"));
            }
            using var first = actual.Render();
            using var second = reference.Render();
            Assert.True(first.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(second.ToRgbaUnpremultiplied()), $"offset {y}");
            for (int row = 1; row < 92; row += 3)
            {
                var point = new Point(9, row);
                Assert.Equal(reference.Pipeline.HitTest(point)?.Id, actual.Pipeline.HitTest(point)?.Id);
            }
        }
    }

    [Fact]
    public void Nested_scroll_keeps_parent_translation_separate_from_child_scroll_on_both_axes()
    {
        static PipelineHarness Build(bool full)
        {
            var content = new Div { Id = "content", Children = [new Text("Nested") { Id = "leaf" }] };
            var inner = new Div { Id = "inner", Children = [content] };
            var row = new Div { Id = "row", Children = [inner] };
            var h = new PipelineHarness(new Div { Id = "outer", Children = [row] }, """
                #outer { width:110px; height:80px; overflow:auto; }
                #row { width:244px; height:203px; padding:11.7px; }
                #inner { width:100px; height:70px; overflow:auto; position:relative; }
                #content { width:250px; height:180px; padding:22.4px; background:#bdf; }
                """, 120, 90, 2.625f, deferMount: true);
            h.Pipeline.BuildLayerTree = false;
            h.Pipeline.ReuseRootDisplayListBuffer = !full;
            h.Pipeline.ForceFullGeometryWalk = full;
            h.Root.Clock = new ManualUIClock();
            h.MountNow();
            h.Frame();
            return h;
        }
        var actual = Build(false);
        var reference = Build(true);
        foreach (var (outer, inner) in new[] { (5.25, 4.0), (16, 17.5), (71.5, 80), (9, 0), (9, 12.75), (0, 0) })
        {
            foreach (var h in new[] { actual, reference })
            {
                h.El("outer").ScrollController.JumpTo(outer, outer * .5);
                h.El("inner").ScrollController.JumpTo(inner, inner * .75);
                h.Root.RunFrame();
                Assert.True(h.Pipeline.LastFrameScrolled);
            }
            foreach (string id in new[] { "row", "inner", "content", "leaf" })
                Assert.Equal(reference.Box(id), actual.Box(id));
            using var a = actual.Render();
            using var b = reference.Render();
            Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
        }
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("ar-SA")]
    public void Changing_offsets_keep_author_selectors_and_inherited_styles(string culture)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var offset = new State<string>("120");
            static string Position(string n) => $"position:absolute;height:30px;top:{n}px;left:0px";
            var h = new PipelineHarness(new Lambda
            {
                Render = () => new Div
                {
                    Children =
                    [
                        new Div { Style = Position("100") },
                        new Div { Id = "item", Style = Position(offset.Value), Children = [new Text("X") { Id = "label" }] },
                    ],
                },
            }, """
                :root { color:#001122; }
                [style*="top:120px"] { color:red; }
                [style*="top:160px"] > text { color:green; }
                """);
            foreach (var (n, expected) in new[] { ("120", "255, 0, 0"), ("160", "0, 128, 0"), ("80", "0, 17, 34"), ("120", "255, 0, 0") })
            {
                offset.Value = n;
                h.Frame();
                Assert.Equal(Position(n), h.El("item").GetAttribute("style"));
                Assert.Equal(float.Parse(n, CultureInfo.InvariantCulture), h.Box("item").Y);
                Assert.Equal($"rgb({expected})", h.El("label").Render!.Style!.GetPropertyValueText("color"));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }
}
