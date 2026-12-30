using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class NestedInkTests
{
    const string Base = "#list{width:180px;height:140px;overflow:auto}.row{height:18px;flex-shrink:0;border-bottom:2px solid #335}.body{height:11px;background:#aba}";

    static Div Rows(int count, int cols)
    {
        var nodes = new NodeList(count);
        for (int i = 0; i < count; i++)
        {
            var row = new Div { Class = "row", Id = "r" + i };
            for (int j = 0; j < cols; j++)
                row.Children.Add(new Div { Class = "body", Children = [new Div { Id = $"k{i}-{j}" }] });
            nodes.Add(row);
        }
        return new Div { Id = "list", Children = nodes };
    }

    static void CheckFrame(PipelineHarness updated, PipelineHarness reference, string target)
    {
        reference.Frame();
        Assert.Equal(reference.El("list").Render!.Ink, updated.El("list").Render!.Ink);
        Assert.Equal(reference.El(target).Render!.Ink, updated.El(target).Render!.Ink);
        using var x = updated.Render();
        using var y = reference.Render();
        Assert.True(x.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(y.ToRgbaUnpremultiplied()));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 6)]
    [InlineData(1, 126)]
    [InlineData(2, 3)]
    [InlineData(16, 4)]
    public void Nested_border_change_keeps_ink_and_pixels(int columns, int target)
    {
        const string change = ".row:has([aria-invalid=true]){border-bottom-color:#c31}";
        var h = new PipelineHarness(Rows(128, columns), Base + change);
        h.Frame();
        foreach (bool on in new[] { true, false, true, false })
        {
            int before = h.Pipeline.SparseInkReuses;
            h.El($"k{target}-0").SetAttributeOverride("aria-invalid", on ? "true" : null);
            h.Frame();
            var css = Base + (on ? $"#r{target} {{border-bottom-color:#c31}}" : "");
            CheckFrame(h, new PipelineHarness(Rows(128, columns), css), $"r{target}");
            if (columns == 1) Assert.True(h.Pipeline.SparseInkReuses > before);
            if (columns >= 16) Assert.Equal(before, h.Pipeline.SparseInkReuses);
        }
    }

    [Theory]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(128)]
    public void Adjacent_has_updates_a_visible_nested_border_across_the_sparse_threshold(int count)
    {
        const string change = ".row:has(> .body [aria-invalid]) + .row {border-bottom-color:#c31}";
        var h = new PipelineHarness(Rows(count, 1), Base + change);
        h.Frame();
        foreach (bool on in new[] { true, false, true })
        {
            int before = h.Pipeline.SparseInkReuses;
            h.El("k2-0").SetAttributeOverride("aria-invalid", on ? "true" : null);
            h.Frame();
            Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 6);
            var css = Base + (on ? "#r3 {border-bottom-color:#c31}" : "");
            CheckFrame(h, new PipelineHarness(Rows(count, 1), css), "r3");
            Assert.Equal(count >= 64, h.Pipeline.SparseInkReuses > before);
        }
    }

    [Theory]
    [InlineData("#r3 {box-shadow:20px 0 10px #ccc}")]
    [InlineData("#r3 {transform:translateX(7px)}")]
    [InlineData("#r3 {opacity:.3}")]
    [InlineData("#r3 {outline:5px solid #aaa}")]
    [InlineData("#r3 .body {background:#e81}")]
    [InlineData("#r3 .body {box-shadow:21px 0 7px #ccc}")]
    [InlineData("#r3 {padding-right:7px}")]
    public void Geometry_effects_and_descendant_changes_keep_reference_pixels(string change)
    {
        var h = new PipelineHarness(Rows(128, 1), Base);
        h.Frame();
        h.Pipeline.AddStyleSheet(change);
        h.Frame();
        CheckFrame(h, new PipelineHarness(Rows(128, 1), Base + change), "r3");
    }

    const string ScrollCss = """
        #list {display:flex; flex-direction:column; width:180px; height:140px; overflow:auto; scrollbar-width:none}
        .row {display:flex; flex-direction:row; height:20px; flex-shrink:0; border-bottom:2px solid #335}
        .cell {width:6px; height:10px; background:#aba; order:1}
        """;

    static UIHost CreateScrollHost(int columns, bool incremental, float scale)
    {
        var rows = new NodeList(128);
        for (int i = 0; i < 128; i++)
        {
            var row = new Div { Class = "row", Id = "r" + i };
            // 非零 order 排除子项单调轴，让 15/16 两侧只相差直接子项数量。
            for (int j = 0; j < (i == 126 ? columns : 1); j++)
                row.Children.Add(new Div { Class = "cell", Children = [new Div()] });
            rows.Add(row);
        }
        var rule = incremental ? ".row:has([aria-invalid=true]) {border-bottom-color:#c31}" : "";
        var host = AwApp.CreateHost(new HeadlessPlatform { DefaultScale = scale },
            new WindowOptions { Size = new Size(200, 160) }, new SoftwareRenderBackend(), new TestTextEngine(),
            new Div { Id = "list", Children = rows }, h =>
            {
                h.Pipeline.IncludeAppStyleSheets = false;
                h.Pipeline.IncrementalPaint = h.PartialRaster = h.Pipeline.MonotonicCullingEnabled = incremental;
                h.Root.Clock = new ManualUIClock();
            }, [StyleSheet.Parse(ScrollCss + rule)]);
        host.RunFrame();
        return host;
    }

    [Theory]
    [InlineData(15, 1f)]
    [InlineData(16, 1f)]
    [InlineData(15, 1.5f)]
    [InlineData(16, 1.5f)]
    public void Offscreen_border_repaints_on_reentry_and_when_visible(int columns, float scale)
    {
        using var h = CreateScrollHost(columns, true, scale);
        using var full = CreateScrollHost(columns, false, scale);
        var row = h.Root.RootElement.ById("r126");
        var reference = full.Root.RootElement.ById("r126");
        var marker = row.Children[0].Children[0];
        var window = (HeadlessWindow)h.Window;
        void Check()
        {
            h.RunFrame();
            full.RunFrame();
            var actual = window.Framebuffer!.ToRgbaUnpremultiplied();
            var expected = ((HeadlessWindow)full.Window).Framebuffer!.ToRgbaUnpremultiplied();
            Assert.True(actual.AsSpan().SequenceEqual(expected));
        }
        void Scroll(bool bottom)
        {
            int y = bottom ? 100_000 : 0;
            h.Root.RootElement.ById("list").ScrollController.JumpTo(0, y);
            full.Root.RootElement.ById("list").ScrollController.JumpTo(0, y);
            Check();
            Assert.Equal(bottom, row.BoundingRect.Bottom <= 140);
        }
        void Change(bool red)
        {
            int before = h.Pipeline.SparseInkReuses;
            marker.SetAttributeOverride("aria-invalid", red ? "true" : null);
            reference.SetStyleOverride("border-bottom-color", red ? "#c31" : "#335");
            Check();
            Assert.Equal(columns == 15, h.Pipeline.SparseInkReuses > before);
            var style = row.ComputedStyle!;
            Assert.Equal(Color.Parse(red ? "#c31" : "#335"), style.ResolveColor(style.BorderBottomColor));
        }

        Scroll(true); // 先录制可见行，移出后再改变边框。
        Scroll(false);
        Change(true);
        Scroll(true);
        var point = new Point(row.BoundingRect.Center.X, row.BoundingRect.Bottom - 1);
        Color Border() => window.Framebuffer!.GetPixel((int)(point.X * scale), (int)(point.Y * scale));
        ColorAssert.Near(Color.Parse("#c31"), Border());
        Change(false);
        Assert.True(h.Pipeline.LastDamage is { } damage && damage.Contains(point));
        ColorAssert.Near(Color.Parse("#335"), Border());
    }
}
