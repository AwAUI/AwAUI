using System;
using System.Linq;
using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class SparseDirtyPathTests
{
    const string Css = "#list {width:180px;height:140px;overflow:auto} .row {height:14px;flex-shrink:0;font-size:10px;color:#123}";

    static Div Rows(int n = 128, bool reversed = false)
    {
        var rows = new NodeList(n);
        for (int i = 0; i < n; i++)
        {
            int key = reversed ? n - i - 1 : i;
            rows.Add(new Text($"row {key}") { Key = key, Class = "row", Id = "r" + key });
        }
        return new Div { Id = "list", Children = rows };
    }

    static void CheckPixels(PipelineHarness actual, PipelineHarness fresh)
    {
        using var a = actual.Render();
        using var b = fresh.Render();
        Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
        Assert.False(actual.Root.NeedsFrame);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Out_of_order_and_duplicate_branches_union_across_dirty_flags(bool tracking)
    {
        var h = new PipelineHarness(Rows(), Css);
        h.Root.TrackInvalidation = tracking;
        var list = h.El("list");
        h.El("r93").MarkDirty(ElementDirtyFlags.Paint);
        h.El("r4").SetStyleOverride("color", "#abc");
        h.El("r2").MarkDirtyQuiet(ElementDirtyFlags.Overlay);
        h.El("r4").MarkDirty(ElementDirtyFlags.Paint);
        Assert.Equal(new[] { 2, 4, 93 }, list.DirtyBranches!.Select(e => e.IndexInParent));
        h.Frame();
        Assert.Null(list.DirtyBranches);
        Assert.Equal(1, h.Pipeline.LastTimings.StyledElements);
        CheckPixels(h, new PipelineHarness(Rows(), Css + "#r4 {color:#abc}"));
    }

    [Fact]
    public void Sparse_style_reuses_ink_but_growth_and_shrink_recompute_it()
    {
        var h = new PipelineHarness(Rows(), Css);
        var sheet = h.Pipeline.AddStyleSheet("#r1 {color:#123}");
        h.Frame();
        foreach (var value in new[] { "color:#a00", "box-shadow:20px 0 3px #333", "color:#555", "transform:translateX(5px)", "color:#123" })
        {
            string rule = "#r1 {" + value + "}";
            int before = h.Pipeline.SparseInkReuses;
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(rule))!;
            h.Frame();
            if (value == "color:#a00") Assert.True(h.Pipeline.SparseInkReuses > before);
            if (value.StartsWith("box-shadow", StringComparison.Ordinal)) Assert.Equal(before, h.Pipeline.SparseInkReuses);
            var fresh = new PipelineHarness(Rows(), Css + rule);
            Assert.Equal(fresh.El("list").Render!.Ink, h.El("list").Render!.Ink);
            Assert.Equal(fresh.El("r1").Render!.Ink, h.El("r1").Render!.Ink);
            CheckPixels(h, fresh);
        }
    }

    [Fact]
    public void Overflow_falls_back_then_recovers_next_frame()
    {
        var h = new PipelineHarness(Rows(), Css);
        var list = h.El("list");
        for (int i = 0; i < 65; i++) list.Children[i].SetStyleOverride("color", "#f00");
        Assert.Null(list.DirtyBranches);
        h.Frame();
        Assert.Equal(65, h.Pipeline.LastTimings.StyledElements);
        Assert.False(h.Root.NeedsFrame);
        h.El("r2").SetStyleOverride("color", "#0f0");
        Assert.Single(list.DirtyBranches!);
        h.Frame();
        Assert.Equal(1, h.Pipeline.LastTimings.StyledElements);
        Assert.False(h.Root.NeedsFrame);
    }

    [Fact]
    public void Keyed_removal_and_move_in_a_dirty_frame_discard_stale_indices()
    {
        var reverse = new State<bool>(false);
        var h = new PipelineHarness(new Lambda { Render = () => Rows(reverse.Value ? 96 : 128, reverse.Value) }, Css);
        // Compare both trees at offset zero. Anchoring would otherwise follow the old first row.
        h.El("list")._scroll!.ScrollAnchoring = false;
        h.El("r124").MarkDirty(ElementDirtyFlags.Paint);
        h.El("r95").SetStyleOverride("color", "#f00");
        reverse.Value = true;
        h.Frame();
        var expected = new PipelineHarness(Rows(96, true), Css + "#r95 {color:#f00}");
        for (int i = 0; i < 96; i++)
        {
            string id = "r" + i;
            Assert.Equal(expected.Box(id), h.Box(id));
            Assert.Equal(expected.El(id).ComputedStyle!.Color, h.El(id).ComputedStyle!.Color);
        }
        CheckPixels(h, expected);
        h.El("r0").MarkDirty(ElementDirtyFlags.Paint);
        h.El("r95").MarkDirty(ElementDirtyFlags.Paint);
        Assert.Equal(new[] { 0, 95 }, h.El("list").DirtyBranches!.Select(e => e.IndexInParent));
        h.Frame();
        Assert.False(h.Root.NeedsFrame);
    }

    [Fact]
    public void Nested_updates_propagate_multiple_siblings_and_inherited_styles()
    {
        var children = new NodeList(80);
        for (int i = 0; i < 80; i++)
            children.Add(new Div { Id = "group" + i, Children = { new Text("t") { Id = "label" + i } } });
        var h = new PipelineHarness(new Div { Id = "top", Children = children });
        h.El("label55").SetStyleOverride("color", "#abc");
        h.El("label12").SetStyleOverride("color", "#def");
        Assert.Equal(new[] { 12, 55 }, h.El("top").DirtyBranches!.Select(e => e.IndexInParent));
        h.Frame();
        Assert.Equal(2, h.Pipeline.LastTimings.StyledElements);
        h.El("label13").MarkDirty(ElementDirtyFlags.Paint);
        h.El("top").SetStyleOverride("color", "#123");
        h.Frame();
        var style = h.El("label79").ComputedStyle!;
        Assert.Equal(Color.Parse("#123"), style.ResolveColor(style.Color));
        Assert.False(h.Root.NeedsFrame);
    }
}
