using System;
using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class RuleInvalidationTests
{
    static Color Ink(Element e) => e.ComputedStyle!.ResolveColor(e.ComputedStyle.Color);

    static Div Rows(int n = 80)
    {
        var rows = new NodeList(n);
        for (int i = 0; i < n; i++)
            rows.Add(new Text($"row {i}") { Id = "r" + i, Class = i % 20 == 0 ? "row hit" : "row" });
        return new Div { Id = "list", Class = "list", Children = rows };
    }

    [Fact]
    public void Declaration_rebind_keeps_pending_structural_invalidation_and_pseudo_content()
    {
        var h = new PipelineHarness(Rows());
        var rule = h.Pipeline.AddStyleSheet(".hit {color:#111}");
        var pseudo = h.Pipeline.AddStyleSheet(".hit::before {color:red}");
        h.Frame();
        pseudo = h.Pipeline.ReplaceStyleSheet(pseudo, StyleSheet.Parse(".hit::before {content:'X'}"))!;
        h.Pipeline.ReplaceStyleSheet(rule, StyleSheet.Parse(".hit {color:#333}"));
        h.Frame();
        var fresh = new PipelineHarness(Rows(), ".hit {color:#333} .hit::before {content:'X'}");
        using var expected = fresh.Render();
        using var actual = h.Render();
        Assert.True(expected.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(actual.ToRgbaUnpremultiplied()));
        h.Pipeline.ReplaceStyleSheet(pseudo, StyleSheet.Parse(".hit::before {color:red}"));
        h.Frame();
        var plain = new PipelineHarness(Rows(), ".hit {color:#333}");
        using var after = h.Render();
        using var reference = plain.Render();
        Assert.True(reference.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(after.ToRgbaUnpremultiplied()));
    }

    [Fact]
    public void Repeated_changes_skip_unchanged_rules_and_reuse_subject_index()
    {
        const string common = ".row {font-size:10px} ";
        var h = new PipelineHarness(Rows());
        var sheet = h.Pipeline.AddStyleSheet(common + ".list .hit {color:#111} .row {height:13px}");
        h.Frame();
        var other = h.El("r1").ComputedStyle;
        foreach (var color in new[] { "#123", "#456", "#789" })
        {
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(common + $".list .hit {{color:{color}}} .row {{height:13px}}"))!;
            h.Frame();
            Assert.Equal(4, h.Pipeline.LastTimings.StyledElements);
            Assert.Equal(1, h.Pipeline.RuleTargetScans);
            Assert.Equal(Color.Parse(color), Ink(h.El("r60")));
            Assert.Same(other, h.El("r1").ComputedStyle);
            Assert.False(h.Pipeline.LastTimings.LayoutRan);
        }
        sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(common + ".absent {color:red} .row {height:13px}"))!;
        h.Frame();
        Assert.Equal(4, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(Ink(h.El("r1")), Ink(h.El("r0")));
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(common + ".absent {color:blue} .row {height:13px}"));
        Assert.True(h.Root.NeedsFrame);
        h.Frame();
        Assert.False(h.Root.NeedsFrame);
        Assert.Equal(0, h.Pipeline.LastTimings.StyledElements);
    }

    [Fact]
    public void Rename_insert_delete_and_reorder_match_fresh_cascade_and_pixels()
    {
        const string common = ".row {color:#123;font-size:10px;height:12px;flex-shrink:0}";
        var h = new PipelineHarness(Rows(), common, width: 120, height: 980);
        var sheet = h.Pipeline.AddStyleSheet(".hit {color:#456}");
        h.Frame();
        foreach (var css in new[] { "#r1 {color:#def}", ".hit {color:#456} #r1 {color:#def}",
            ".hit {color:#456} .hit {color:#abc}", ".hit {color:#abc} .hit {color:#456}",
            ":is(.hit,#r7) {color:#e21}", "#r3 {height:18px}", "" })
        {
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css))!;
            h.Frame();
            var fresh = new PipelineHarness(Rows(), common + css, width: 120, height: 980);
            Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 6);
            for (int i = 0; i < 80; i++)
            {
                Assert.Equal(Ink(fresh.El("r" + i)), Ink(h.El("r" + i)));
                Assert.Equal(fresh.Box("r" + i), h.Box("r" + i));
            }
            using var a = h.Render();
            using var b = fresh.Render();
            Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()), css);
        }
    }

    [Fact]
    public void Consecutive_replacements_accumulate_and_external_generation_wins()
    {
        var h = new PipelineHarness(Rows());
        var a = h.Pipeline.AddStyleSheet("#r1 {color:#111}");
        var b = h.Pipeline.AddStyleSheet("#r2 {color:#222}");
        h.Frame();
        a = h.Pipeline.ReplaceStyleSheet(a, StyleSheet.Parse("#r1 {color:#abc}"))!;
        b = h.Pipeline.ReplaceStyleSheet(b, StyleSheet.Parse("#r2 {color:#def}"))!;
        h.Pipeline.InvalidateAll();
        h.Frame();
        Assert.Equal(2, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(Color.Parse("#abc"), Ink(h.El("r1")));
        Assert.Equal(Color.Parse("#def"), Ink(h.El("r2")));
        h.Pipeline.ReplaceStyleSheet(a, StyleSheet.Parse("#r1 {color:#555}"));
        h.Pipeline.StyleEngine.AddStyleSheet(StyleSheet.Parse("#r3 {color:#777}"));
        h.Frame();
        Assert.Equal(82, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(Color.Parse("#777"), Ink(h.El("r3")));
    }

    [Fact]
    public void Qualified_class_and_root_variable_edits_keep_sparse_dispatch()
    {
        var h = new PipelineHarness(Rows(400));
        var sheet = h.Pipeline.AddStyleSheet(":root {--x:#111} .row.hit {color:var(--x)}");
        h.Frame();
        sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(":root {--x:#222} .row.hit {color:var(--x)}"))!;
        h.Frame();
        Assert.Equal(Color.Parse("#222"), Ink(h.El("r20")));
        Assert.InRange(h.Pipeline.LastTimings.StyledElements, 20, 22);
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(":root {--x:#222} .row.hit {color:#aaa}"));
        h.Frame();
        Assert.Equal(20, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(Color.Parse("#aaa"), Ink(h.El("r20")));
    }

    [Fact]
    public void Membership_changes_invalidate_empty_and_populated_candidates()
    {
        var state = new State<int>(0);
        var h = new PipelineHarness(new Lambda { Render = () =>
        {
            var rows = new NodeList();
            for (int i = 0; i < (state.Value == 1 ? 5 : 4); i++)
                rows.Add(new Text($"row {i}") { Key = i, Id = "r" + i, Class = state.Value == i + 2 || i == 4 ? "hit" : "other" });
            return new Div { Id = "list", Children = rows };
        } });
        var sheet = h.Pipeline.AddStyleSheet(".hit {color:#111}");
        h.Frame();
        for (int step = 0; step <= 4; step++)
        {
            state.Value = step;
            h.Frame();
            string color = step % 2 == 0 ? "#234" : "#567";
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse($".hit {{color:{color}}}"))!;
            h.Frame();
            Assert.Equal(step == 0 ? 0 : 1, h.Pipeline.LastTimings.StyledElements);
            if (step != 0) Assert.Equal(Color.Parse(color), Ink(h.El(step == 1 ? "r4" : "r" + (step - 2))));
        }
    }

    [Fact]
    public void Dense_matches_cache_the_fallback_without_reusing_a_stale_sparse_index()
    {
        var h = new PipelineHarness(Rows(400));
        var sheet = h.Pipeline.AddStyleSheet(".row {color:#111}");
        h.Frame();
        foreach (var color in new[] { "#123", "#abc" })
        {
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse($".row {{color:{color}}}"))!;
            h.Frame();
            Assert.Equal(402, h.Pipeline.LastTimings.StyledElements);
            Assert.Equal(Color.Parse(color), Ink(h.El("r399")));
        }
        Assert.Equal(1, h.Pipeline.RuleTargetScans);
    }

    [Fact]
    public void Changed_provider_uses_variable_dependencies_and_keeps_old_snapshots()
    {
        var h = new PipelineHarness(Rows(), ".hit {color:var(--ink)}");
        var sheet = h.Pipeline.AddStyleSheet("#list {--ink:#123}");
        h.Frame();
        var snapshot = h.El("r1").ComputedStyle!;
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse("#list {--ink:#789}"));
        h.Frame();
        Assert.Equal(5, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(Color.Parse("#789"), Ink(h.El("r20")));
        Assert.Equal("#789", h.El("r1").ComputedStyle!.GetCustomPropertyText("--ink")!.Trim());
        Assert.Equal("#123", snapshot.GetCustomPropertyText("--ink")!.Trim());
    }

    [Theory]
    [InlineData("* {color:#abc}")]
    [InlineData("@media (min-width:1px) { .hit {color:#123} }")]
    [InlineData(".hit::before {content:'hi'}")]
    [InlineData(".list { & .hit {color:#123} }")]
    public void Unbounded_rules_fall_back_to_normal_restyle(string css)
    {
        var h = new PipelineHarness(Rows());
        var sheet = h.Pipeline.AddStyleSheet(".hit {color:#456}");
        h.Frame();
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css));
        h.Frame();
        Assert.Equal(82, h.Pipeline.LastTimings.StyledElements);
    }
}
