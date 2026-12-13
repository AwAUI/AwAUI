using System;
using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class ThemeDamageTests
{
    const string Css = "#list {width:320px;height:128px;overflow:auto} .row {height:24px;flex-shrink:0;font-size:12px;background:#fafafa}";
    const string Light = ".row {color:#222;background:#eee}";
    const string Dark = ".row {color:#eee;background:#222}";

    static Div List(bool mixed = false, bool hit = false)
    {
        var rows = new NodeList(320);
        for (int i = 0; i < 320; i++)
        {
            if (mixed && i == 2)
                rows.Add(new Div { Class = "row", Children = { new Text("nested") { Id = "inner", Class = "row" } } });
            else rows.Add(new Text($"row {i}") { Class = hit && i == 0 ? "row hit" : "row" });
        }
        return new Div { Id = "list", Children = rows };
    }

    static void Compare(PipelineHarness actual, PipelineHarness expected, bool scrolled = false)
    {
        using var a = actual.Render();
        using var b = expected.Render();
        Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
        var root = actual.Root.RootElement;
        Assert.Equal(ElementDirtyFlags.None, root.DirtyFlags | root.DescendantDirtyFlags);
        // Scrollbar fading runs on the frame clock independently of style invalidation.
        if (!scrolled) Assert.False(actual.Root.NeedsFrame);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Grouped_damage_invalidates_cached_rows_outside_viewport(bool tracking)
    {
        const string quiet = Css + "#list {scrollbar-width:none}";
        var h = new PipelineHarness(List(), quiet);
        h.Root.TrackInvalidation = tracking;
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        var list = h.El("list");
        list.ScrollController.JumpTo(0, 1200);
        h.Frame();
        Assert.Equal(1200, list.ScrollController.OffsetY);
        list.ScrollController.JumpTo(0, 0);
        h.Frame();
        Assert.Equal(0, list.ScrollController.OffsetY);
        int before = h.Pipeline.GroupedTextDamage;
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(Dark));
        h.Frame();
        Assert.Equal(before + 1, h.Pipeline.GroupedTextDamage);
        var expected = new PipelineHarness(List(), quiet + Dark);
        Compare(h, expected, scrolled: true);
        list.ScrollController.JumpTo(0, 1200);
        expected.El("list").ScrollController.JumpTo(0, 1200);
        h.Frame();
        expected.Frame();
        Assert.InRange(list.Children[50].BoundingRect.Y, 0, 127);
        Compare(h, expected, scrolled: true);
    }

    [Fact]
    public void Sibling_range_resumes_after_nested_content_and_before_last_row()
    {
        var h = new PipelineHarness(List(true), Css);
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        foreach (string theme in new[] { Dark, Light })
        {
            long batched = h.Pipeline.BatchedPaintLeaves;
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(theme))!;
            h.Frame();
            Assert.True(h.Pipeline.BatchedPaintLeaves > batched);
            Assert.Equal(0, h.Pipeline.GroupedTextDamage);
            var fresh = new PipelineHarness(List(true), Css + theme);
            Assert.Equal(fresh.El("inner").ComputedStyle!.Color, h.El("inner").ComputedStyle!.Color);
            Assert.Equal(fresh.El("list").Children[319].ComputedStyle!.Color, h.El("list").Children[319].ComputedStyle!.Color);
            Compare(h, fresh);
        }
    }

    [Theory]
    [InlineData("", true, 1)]
    [InlineData("text-align:center", true, 2)]
    [InlineData("text-align:right", true, 1)]
    [InlineData("background:currentColor", false, 1)]
    [InlineData("border:1px solid currentColor", false, 2)]
    [InlineData("text-shadow:10px 0 2px currentColor", false, 1)]
    [InlineData("box-shadow:3px 1px 2px currentColor", false, 1)]
    public void Local_color_damage_covers_every_changed_pixel(string extra, bool narrow, int scale)
    {
        string css = Css + ".hit {" + extra + "}";
        var h = new PipelineHarness(List(hit: true), css, scale: scale);
        var sheet = h.Pipeline.AddStyleSheet(".hit {color:#222}");
        h.Frame();
        foreach (string theme in new[] { ".hit {color:#e22}", ".hit {color:#222}" })
        {
            using var old = h.Render();
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(theme))!;
            h.Frame();
            Assert.Equal(0, h.Pipeline.GroupedTextDamage);
            var damage = Assert.IsType<Rect>(h.Pipeline.LastDamage);
            Assert.True(narrow ? damage.Width < 160 : damage.Width >= 320, $"damage: {damage}");
            using var current = h.Render();
            var a = old.ToRgbaUnpremultiplied();
            var b = current.ToRgbaUnpremultiplied();
            int pixels = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                if (a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4))) continue;
                pixels++;
                int x = i / 4 % (400 * scale), y = i / 4 / (400 * scale);
                Assert.InRange(x, (int)Math.Floor(damage.Left * scale), (int)Math.Ceiling(damage.Right * scale) - 1);
                Assert.InRange(y, (int)Math.Floor(damage.Top * scale), (int)Math.Ceiling(damage.Bottom * scale) - 1);
            }
            Assert.True(pixels > 0);
            Compare(h, new PipelineHarness(List(hit: true), css + theme, scale: scale));
        }
    }
}
