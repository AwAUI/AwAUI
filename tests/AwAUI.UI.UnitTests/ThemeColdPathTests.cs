using System;
using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class ThemeColdPathTests
{
    const string Base = "#list {width:240px;height:128px;overflow:auto} .row {height:20px;flex-shrink:0;font-size:12px}";

    static Div Rows(int hits, int total = 320, bool gap = false)
    {
        var rows = new NodeList(total);
        for (int i = 0; i < total; i++)
        {
            bool hit = gap ? i > 0 && i <= hits : i < hits;
            rows.Add(new Text($"row {i}") { Key = i, Class = hit ? "row hit" : "row" });
        }
        return new Div { Id = "list", Children = rows };
    }

    static Color Ink(Element e) => e.ComputedStyle!.ResolveColor(e.ComputedStyle.Color);

    static void Compare(PipelineHarness actual, PipelineHarness fresh)
    {
        var a = actual.El("list");
        var b = fresh.El("list");
        Assert.Equal(b.Children.Count, a.Children.Count);
        for (int i = 0; i < a.Children.Count; i++)
        {
            Assert.Equal(Ink(b.Children[i]), Ink(a.Children[i]));
            Assert.Equal(b.Children[i].BoundingRect, a.Children[i].BoundingRect);
            Assert.Equal(b.Children[i].Render!.Ink, a.Children[i].Render!.Ink);
        }
        using var x = actual.Render();
        using var y = fresh.Render();
        Assert.True(x.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(y.ToRgbaUnpremultiplied()));
        Assert.False(actual.Root.NeedsFrame);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(256, false)]
    [InlineData(257, false)]
    [InlineData(256, true)]
    [InlineData(257, true)]
    public void Rebound_class_respects_candidate_limit_and_reuses_the_index(int hits, bool gap)
    {
        const string common = ".row {background:#eee} ";
        var h = new PipelineHarness(Rows(hits, gap: gap), Base);
        var sheet = h.Pipeline.AddStyleSheet(common + "#list .row.hit {color:#234}");
        h.Frame();
        foreach (var color in new[] { "#abc", "#654" })
        {
            string css = common + $"#list .row.hit {{color:{color}}}";
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css))!;
            h.Frame();
            Assert.Equal(1, h.Pipeline.RuleTargetScans);
            Assert.Equal(hits > 256 ? 322 : hits, h.Pipeline.LastTimings.StyledElements);
            Compare(h, new PipelineHarness(Rows(hits, gap: gap), Base + css));
        }
    }

    [Fact]
    public void Dense_cache_is_dropped_when_the_same_tree_becomes_sparse()
    {
        var hits = new State<int>(320);
        var h = new PipelineHarness(new Lambda { Render = () => Rows(hits.Value) }, Base);
        var sheet = h.Pipeline.AddStyleSheet(".hit {color:#123}");
        h.Frame();
        sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(".hit {color:#f80}"))!;
        h.Frame();
        Assert.Equal(322, h.Pipeline.LastTimings.StyledElements);
        hits.Value = 2;
        h.Frame();
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(".hit {color:#abc}"));
        h.Frame();
        Assert.Equal(2, h.Pipeline.RuleTargetScans);
        Assert.Equal(2, h.Pipeline.LastTimings.StyledElements);
        Compare(h, new PipelineHarness(Rows(2), Base + ".hit {color:#abc}"));
    }

    [Fact]
    public void Structural_replacement_dirties_old_and_new_subjects_after_rebind()
    {
        var h = new PipelineHarness(Rows(3), Base);
        var sheet = h.Pipeline.AddStyleSheet(".hit {color:#123}");
        h.Frame();
        sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(".hit {color:#f80}"))!;
        h.Frame();
        const string css = ".missing {color:#123}";
        sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css))!;
        h.Frame();
        Assert.Equal(3, h.Pipeline.LastTimings.StyledElements);
        Compare(h, new PipelineHarness(Rows(3), Base + css));
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css));
        h.Frame();
        Assert.Equal(0, h.Pipeline.LastTimings.StyledElements);
    }

    [Fact]
    public void Rebind_combines_selector_lists_and_non_class_keys()
    {
        var h = new PipelineHarness(Rows(2), Base);
        var sheet = h.Pipeline.AddStyleSheet(".hit, .absent {color:#123} #list {background:#eee}");
        h.Frame();
        const string css = ".hit, .absent {color:#987} #list {background:#333}";
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css));
        h.Frame();
        Assert.Equal(3, h.Pipeline.LastTimings.StyledElements);
        Compare(h, new PipelineHarness(Rows(2), Base + css));
    }

    [Fact]
    public void Geometry_change_mid_batch_must_not_keep_the_old_ink()
    {
        var h = new PipelineHarness(Rows(320), Base);
        var sheet = h.Pipeline.AddStyleSheet(".row {color:#123}");
        h.Frame();
        int grouped = h.Pipeline.GroupedTextDamage;
        var row = h.El("list").Children[3];
        row.SetStyleOverride("height", "42px");
        const string css = ".row {color:#abc}";
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css));
        h.Frame();
        Assert.Equal(grouped, h.Pipeline.GroupedTextDamage);
        var fresh = new PipelineHarness(Rows(320), Base + css);
        fresh.El("list").Children[3].SetStyleOverride("height", "42px");
        fresh.Frame();
        Compare(h, fresh);
    }
}
