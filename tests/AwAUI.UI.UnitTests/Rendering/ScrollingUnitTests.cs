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
