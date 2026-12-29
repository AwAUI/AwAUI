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
}
