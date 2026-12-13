using System;
using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class DenseThemeTests
{
    const string Css = "#list {width:160px;height:132px;overflow:auto} .row {height:14px;flex-shrink:0;font-size:10px}";
    const string Light = ".row {color:#123;background:#eee}";
    const string Dark = ".row {color:#eee;background:#123}";

    static Div Rows(bool special = false)
    {
        var rows = new NodeList(320);
        for (int i = 0; i < 320; i++)
            rows.Add(new Text($"row {i}") { Class = special && i == 4 ? "row special" : "row" });
        return new Div { Id = "list", Children = rows };
    }

    static void Compare(PipelineHarness h, string css, bool special = false)
    {
        var fresh = new PipelineHarness(Rows(special), Css + css);
        var list = h.El("list");
        var expected = fresh.El("list");
        for (int i = 0; i < 320; i++)
        {
            Assert.Equal(expected.Children[i].ComputedStyle!.Color, list.Children[i].ComputedStyle!.Color);
            Assert.Equal(expected.Children[i].BoundingRect, list.Children[i].BoundingRect);
            Assert.Equal(expected.Children[i].Render!.Ink, list.Children[i].Render!.Ink);
        }
        Assert.Equal(expected.Render!.Ink, list.Render!.Ink);
        using var a = fresh.Render();
        using var b = h.Render();
        Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
        Assert.False(h.Root.NeedsFrame);
    }

    [Fact]
    public void Unrelated_generated_content_rule_does_not_disable_dense_paint()
    {
        const string unrelated = ".badge::before {content:'*'}";
        var h = new PipelineHarness(Rows(), Css + unrelated);
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        foreach (string theme in new[] { Dark, Light, Dark })
        {
            long before = h.Pipeline.BatchedPaintLeaves;
            int reuses = h.Pipeline.DenseInkReuses;
            int uniform = h.Pipeline.UniformTextInkReuses;
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(theme))!;
            h.Frame();
            Assert.Equal(319L, h.Pipeline.BatchedPaintLeaves - before);
            Assert.True(h.Pipeline.DenseInkReuses > reuses);
            Assert.True(h.Pipeline.UniformTextInkReuses > uniform);
            Assert.False(h.Pipeline.LastTimings.LayoutRan);
            Compare(h, unrelated + theme);
        }
    }

    [Fact]
    public void Reused_bounds_do_not_survive_a_font_change_or_shadow()
    {
        var h = new PipelineHarness(Rows(), Css);
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(Dark))!;
        h.Frame();
        int stable = h.Pipeline.UniformTextInkReuses;
        Assert.True(stable > 0);
        foreach (string rule in new[] { Light + ".row {font-size:16px}", Dark + ".row {box-shadow:15px 0 5px #000}", Light })
        {
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(rule))!;
            h.Frame();
            Assert.Equal(stable, h.Pipeline.UniformTextInkReuses);
            Compare(h, rule);
        }
    }

    [Fact]
    public void Special_row_can_gain_and_lose_generated_content_in_a_batch()
    {
        var h = new PipelineHarness(Rows(true), Css);
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        foreach (string theme in new[] { Dark + ".special::before {content:'A'}", Light + ".special::after {content:'B'}", Dark })
        {
            long before = h.Pipeline.BatchedPaintLeaves;
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(theme))!;
            h.Frame();
            Assert.True(h.Pipeline.BatchedPaintLeaves > before);
            Compare(h, theme, true);
        }
    }

    [Fact]
    public void Affected_pseudo_and_counter_rules_keep_individual_updates()
    {
        var h = new PipelineHarness(Rows(), Css);
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        foreach (string theme in new[] { Dark + ".row::before {content:'X'}", Light + ".row {counter-increment:n}", Dark })
        {
            long before = h.Pipeline.BatchedPaintLeaves;
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(theme))!;
            h.Frame();
            Assert.Equal(before, h.Pipeline.BatchedPaintLeaves);
            Compare(h, theme);
        }
    }

    [Fact]
    public void Inspector_observes_all_rows()
    {
        var h = new PipelineHarness(Rows(), Css);
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        long before = h.Pipeline.BatchedPaintLeaves;
        int notifications = 0;
        h.Pipeline.ComputedStyleChanged = e => { if (e.HasClass("row")) notifications++; };
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(Dark));
        h.Frame();
        Assert.Equal(320, notifications);
        Assert.Equal(before, h.Pipeline.BatchedPaintLeaves);
        Compare(h, Dark);
    }

    [Fact]
    public void Changed_ink_and_position_dependent_rules_match_a_full_render()
    {
        var h = new PipelineHarness(Rows(), Css);
        var sheet = h.Pipeline.AddStyleSheet(Light);
        h.Frame();
        foreach (string theme in new[] { Dark + ".row {box-shadow:16px 0 2px #333}", Light,
            Dark + ".row:nth-child(odd) {color:#e30}", Light + ".row {transform:translateX(2px)}", Dark })
        {
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(theme))!;
            h.Frame();
            Compare(h, theme);
        }
    }
}
