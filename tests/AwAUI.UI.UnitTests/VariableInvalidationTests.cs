using System;
using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class VariableInvalidationTests
{
    static Color Ink(Element element) => element.ComputedStyle!.ResolveColor(element.ComputedStyle.Color);

    static Div List(int count, int consumers)
    {
        var rows = new NodeList(count);
        for (int i = 0; i < count; i++)
            rows.Add(new Text("row") { Class = i < consumers ? "hit" : "plain" });
        return new Div { Id = "list", Children = rows };
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(128)]
    public void Only_consumers_restyle_and_the_index_is_reused(int hits)
    {
        var h = new PipelineHarness(List(128, hits), "#list {--x:#123;--other:#aaa} .hit {color:var(--x)} .plain {color:var(--other)}");
        var list = h.El("list");
        var snapshot = list.Children[127].ComputedStyle!;
        foreach (var value in new[] { "#456", "#789", "#abc" })
        {
            list.SetStyleOverride("--x", value);
            h.Root.RunFrame();
            Assert.Equal(1 + hits, h.Pipeline.LastTimings.StyledElements);
            Assert.False(h.Pipeline.LastTimings.LayoutRan);
            Assert.Equal(Color.Parse(hits > 0 ? value : "#aaa"), Ink(list.Children[0]));
            Assert.Equal(value, list.Children[127].ComputedStyle!.GetCustomPropertyText("--x")!.Trim());
        }
        Assert.Equal("#123", snapshot.GetCustomPropertyText("--x")!.Trim());
        Assert.Equal(1, h.Pipeline.VariableIndexBuilds);
        Assert.Equal(3L * hits, h.Pipeline.VariableBranches);
    }

    [Fact]
    public void Strided_consumers_skip_gaps_and_keep_independent_dependencies_in_order()
    {
        var rows = new NodeList(1000);
        for (int i = 0; i < 1000; i++)
            rows.Add(new Text($"row {i}") { Class = i % 100 == 0 ? "hit" : i % 2 == 0 ? "other" : "gap" });
        var h = new PipelineHarness(new Div { Id = "list", Children = rows },
            "#list {--a:#111;--b:#222} .hit {color:var(--a)} .other {color:var(--b)} .gap {color:#333}");
        var list = h.El("list");
        list.SetStyleOverride("--a", "#abc");
        h.Frame();
        Assert.Equal(11, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(20, h.Pipeline.VariableRunCount(list));
        list.SetStyleOverride("--b", "#def");
        h.Frame();
        Assert.Equal(491, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(1, h.Pipeline.VariableIndexBuilds);
        for (int i = 0; i < 1000; i++)
            Assert.Equal(Color.Parse(i % 100 == 0 ? "#abc" : i % 2 == 0 ? "#def" : "#333"), Ink(list.Children[i]));
    }

    [Fact]
    public void Full_restyle_stops_at_a_different_key_and_preserves_structural_rules_and_dependencies()
    {
        static Div Rows()
        {
            var rows = new NodeList(64);
            for (int i = 0; i < 64; i++)
                rows.Add(new Text($"行 {i}") { Class = i == 20 ? "row special" : "row" });
            return new Div { Id = "list", Children = rows };
        }

        const string common = "#list {--ink:#753} .row {font-size:10px;height:12px;flex-shrink:0}";
        var h = new PipelineHarness(Rows(), common, width: 100, height: 800);
        var sheet = h.Pipeline.AddStyleSheet(".row {color:#111}");
        h.Frame();
        foreach (var css in new[]
        {
            ".row {color:#333} .special {color:var(--ink)}",
            ".row {color:#555} .row:nth-child(odd) {color:#999}",
            ".row {color:#aaa;background:#333}",
            ".row {color:#555} .special {color:var(--ink)}",
        })
        {
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css))!;
            h.Frame();
            var fresh = new PipelineHarness(Rows(), common + css, width: 100, height: 800);
            for (int i = 0; i < 64; i++)
                Assert.Equal(Ink(fresh.El("list").Children[i]), Ink(h.El("list").Children[i]));
            using var expected = fresh.Render();
            using var actual = h.Render();
            Assert.True(expected.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(actual.ToRgbaUnpremultiplied()), css);
        }
        h.El("list").SetStyleOverride("--ink", "#def");
        h.Frame();
        Assert.Equal(2, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(Color.Parse("#def"), Ink(h.El("list").Children[20]));
        Assert.Equal(Color.Parse("#555"), Ink(h.El("list").Children[21]));
    }

    [Fact]
    public void Replacing_colors_and_editing_text_matches_a_fresh_frame()
    {
        var label = new State<string>("row 42");
        var h = new PipelineHarness(new Lambda { Render = () => new Text(label.Value) { Id = "row" } });
        var sheet = h.Pipeline.AddStyleSheet("#row {color:#111}");
        h.Frame();
        var layout = h.El("row").Render!.Paragraph!.Layout;
        foreach (var (color, value) in new[] { ("#eee", "row 42"), ("#222", "row 42"), ("#abc", "row 43"), ("#357", "新 row 44") })
        {
            var css = $"#row {{color:{color};background:#777}}";
            sheet = h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(css))!;
            label.Value = value;
            h.Frame();
            if (value == "row 42")
            {
                Assert.Same(layout, h.El("row").Render!.Paragraph!.Layout);
                Assert.False(h.Pipeline.LastTimings.LayoutRan);
            }
            var fresh = new PipelineHarness(new Text(value) { Id = "row" }, css);
            using var expected = fresh.Render();
            using var actual = h.Render();
            Assert.True(expected.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(actual.ToRgbaUnpremultiplied()));
        }
    }

    [Fact]
    public void Text_nodes_follow_the_updated_parent_snapshot()
    {
        var h = new PipelineHarness(new Text { Id = "t", Children = ["prefix", new Span("suffix")] });
        var text = h.El("t");
        var old = text.Children[0].ComputedStyle!;
        text.SetStyleOverride("--x", "#456");
        h.Frame();
        Assert.Same(text.ComputedStyle, text.Children[0].ComputedStyle);
        Assert.Equal("#456", text.Children[0].ComputedStyle!.GetCustomPropertyText("--x")!.Trim());
        Assert.Null(old.GetCustomPropertyText("--x"));
    }

    [Fact]
    public void Moving_and_removing_keyed_rows_and_replacing_rules_discards_stale_plans()
    {
        var step = new State<int>(0);
        var h = new PipelineHarness(new Lambda { Render = () =>
        {
            var rows = new NodeList();
            for (int i = 0; i < 44; i++)
            {
                int key = step.Value == 0 ? i : 43 - i;
                if (step.Value == 2 && key > 38) continue;
                rows.Add(new Text("row") { Key = key, Id = "r" + key, Class = key == 1 ? "hit" : "plain" });
            }
            return new Div { Id = "list", Children = rows };
        } });
        var sheet = h.Pipeline.AddStyleSheet(".hit { color:var(--ink) }");
        h.Frame();
        foreach (var (n, color) in new[] { (0,"#123"), (1,"#abc"), (2,"#357") })
        {
            step.Value = n;
            h.Frame();
            h.El("list").SetStyleOverride("--ink", color);
            h.Frame();
            Assert.Equal(Color.Parse(color), Ink(h.El("r1")));
        }
        h.Pipeline.ReplaceStyleSheet(sheet, StyleSheet.Parse(".plain { color:var(--ink) } .hit {color:#111}"));
        h.Frame();
        h.El("list").SetStyleOverride("--ink", "#789");
        h.Frame();
        Assert.Equal(Color.Parse("#111"), Ink(h.El("r1")));
        Assert.Equal(Color.Parse("#789"), Ink(h.El("r2")));
    }

    [Fact]
    public void Changing_dependency_without_changing_color_invalidates_the_index()
    {
        var h = new PipelineHarness(List(40, 0), "#list {--a:#123;--b:#123} .plain {color:var(--a)} [data-alt] {color:var(--b)}");
        var list = h.El("list");
        var target = list.Children[20];
        list.SetStyleOverride("--unused", "1");
        h.Frame();
        target.SetAttributeOverride("data-alt", "");
        h.Frame();
        list.SetStyleOverride("--b", "#abc");
        h.Frame();
        Assert.Equal(Color.Parse("#abc"), Ink(target));
        Assert.Equal(Color.Parse("#123"), Ink(list.Children[19]));
        list.SetStyleOverride("--a", "#789");
        target.SetAttributeOverride("data-alt", null);
        h.Frame();
        Assert.Equal(Color.Parse("#789"), Ink(target));
    }

    [Fact]
    public void Late_child_and_new_variable_consumer_see_the_latest_environment()
    {
        var add = new State<bool>(false);
        var h = new PipelineHarness(new Lambda { Render = () => new Div { Id = "outer", Children = [
            new Div { Id = "middle", Children = [add.Value ? new Text("x") { Id = "leaf" } : null] }] } },
            "#leaf, [data-use] {color:var(--ink)}");
        h.El("outer").SetStyleOverride("--ink", "#abc");
        h.Frame();
        add.Value = true;
        h.Frame();
        Assert.Equal(Color.Parse("#abc"), Ink(h.El("leaf")));
        h.El("outer").SetStyleOverride("--ink", "#def");
        h.Frame();
        Assert.Equal(Color.Parse("#def"), Ink(h.El("leaf")));
        h.El("middle").SetAttributeOverride("data-use", "yes");
        h.Frame();
        Assert.Equal(Color.Parse("#def"), Ink(h.El("middle")));
    }

    [Fact]
    public void Providers_shadow_and_resolve_aliases_and_cycles()
    {
        var h = new PipelineHarness(new Div { Id = "root", Children = [new Div { Id = "provider", Children = [
            new Text("x") { Id = "leaf" }] }] },
            "#provider {--alias:var(--x)} #leaf {color:var(--alias,var(--fallback,#111))}");
        var root = h.El("root");
        root.SetStyleOverride("--fallback", "#123");
        h.Frame();
        Assert.Equal(Color.Parse("#123"), Ink(h.El("leaf")));
        root.SetStyleOverride("--x", "#456");
        h.Frame();
        Assert.Equal(Color.Parse("#456"), Ink(h.El("leaf")));
        h.El("provider").SetStyleOverride("--x", "#abc");
        h.Frame();
        root.SetStyleOverride("--x", "#def");
        h.Frame();
        Assert.Equal(Color.Parse("#abc"), Ink(h.El("leaf")));
        h.El("provider").SetStyleOverride("--x", "var(--alias)");
        h.Frame();
        Assert.Equal(Color.Parse("#123"), Ink(h.El("leaf")));
    }

    [Fact]
    public void Variable_replay_matches_full_styles_geometry_and_pixels()
    {
        const string css = """
            #list { --ink: #123; --size: 8px; --bg: #abc; }
            .hit { color: var(--missing, var(--ink)); background: var(--bg); font-size: var(--size); }
            .plain { color: var(--ink); border: 1px solid currentColor; }
            """;
        var a = new PipelineHarness(List(40, 12), css, width: 140, height: 80);
        var b = new PipelineHarness(List(40, 12), css, width: 140, height: 80);
        b.Pipeline.IncrementalVariables = false;
        foreach (var (key, value) in new (string, string?)[] { ("--ink", "#abc"), ("--size", "18px"),
            ("--missing", "#333"), ("--bg", "#fee"), ("--ink", "#456"), ("--missing", null), ("--bg", null), ("--size", null) })
        {
            a.El("list").SetStyleOverride(key, value);
            b.El("list").SetStyleOverride(key, value);
            a.Frame();
            b.Frame();
            for (int i = 0; i < 40; i++)
            {
                var x = a.El("list").Children[i];
                var y = b.El("list").Children[i];
                Assert.Equal(Ink(y), Ink(x));
                Assert.Equal(y.BoundingRect, x.BoundingRect);
                Assert.Equal(y.ComputedStyle!.GetCustomPropertyText(key), x.ComputedStyle!.GetCustomPropertyText(key));
            }
            using var expected = b.Render();
            using var actual = a.Render();
            Assert.True(actual.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(expected.ToRgbaUnpremultiplied()), key);
        }
    }
}
