using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class StyleScalingTests
{
    static Color Ink(Element e) => e.ComputedStyle!.ResolveColor(e.ComputedStyle.Color);
    static Div Rows(int count, int hits = 0)
    {
        var rows = new NodeList(count);
        for (int i = 0; i < count; i++)
            rows.Add(new Div { Class = i < hits ? "row hit" : "row", Id = $"r{i}" });
        return new Div { Id = "list", Children = rows };
    }

    [Theory]
    [InlineData("attr", "nth-child(odd of :not([skip]))", false)]
    [InlineData("inline", "nth-child(odd of :not([style]))", false)]
    [InlineData("attr", "nth-last-child(odd of :not([skip]))", true)]
    [InlineData("class", "nth-child(odd of .row)", false)]
    [InlineData("state", "nth-child(odd of :not(:hover))", false)]
    [InlineData("id", "nth-child(odd of :not(#skip))", false)]
    [InlineData("id", "nth-child(odd of :not([id=skip]))", false)]
    [InlineData("class", "nth-child(odd of [class~=row])", false)]
    [InlineData("lang", "nth-child(odd of :not(:lang(fr)))", false)]
    [InlineData("has", "nth-child(odd of :not(:has(.skip)))", false)]
    [InlineData("empty", "nth-child(odd of :empty)", false)]
    public void Changing_filter_membership_updates_the_whole_ranked_sequence(string mode, string selector, bool reverse)
    {
        var h = new PipelineHarness(Rows(9), $"#list > div {{color:#000;height:18px;background:currentColor}} #list > div:{selector} {{color:#f00}}");
        var rows = h.El("list").Children;
        var head = rows[reverse ? 8 : 0];
        foreach (bool skip in new[] { false, true, false })
        {
            switch (mode)
            {
                case "id": head.SetId(skip ? "skip" : "r0"); break;
                case "class": head.SetClasses(skip ? "other" : "row"); break;
                case "inline": head.SetInlineStyle(skip ? "width:80px" : null); break;
                case "state": head.ForcedStates = skip ? PseudoStates.Hover : PseudoStates.None; break;
                case "lang": head.SetAttributeOverride("lang", skip ? "fr" : null); break;
                case "has":
                case "empty":
                    if (skip)
                    {
                        var child = new Element("div");
                        child.SetClasses("skip");
                        head.InsertChildDirect(child);
                    }
                    else if (head.Children.Count != 0) head.RemoveChildDirect(head.Children[0]);
                    break;
                default: head.SetAttributeOverride("skip", skip ? "" : null); break;
            }
            h.Frame();
            for (int i = 0; i < rows.Count; i++)
                Assert.Equal(Color.Parse((i % 2 == 0) ^ skip ? "#f00" : "#000"), Ink(rows[i]));
        }
    }

    [Theory]
    [InlineData(".row:hover + .row", 1)]
    [InlineData(".row:hover + .row + .row", 2)]
    [InlineData(".row:hover ~ .row", 70)]
    [InlineData(".row:has(+ [skip])", 70)]
    [InlineData(".row:has(+ .row + [skip])", 69)]
    [InlineData(".row:has(~ [skip])", 0)]
    public void Adjacent_changes_keep_chains_and_general_sibling_dependencies(string rule, int index)
    {
        var h = new PipelineHarness(Rows(72), ".row {color:#000} " + rule + " {color:#f00}");
        foreach (bool on in new[] { true, false, true })
        {
            if (rule.Contains(":has")) h.El("r71").SetAttributeOverride("skip", on ? "" : null);
            else h.El("r0").ForcedStates = on ? PseudoStates.Hover : PseudoStates.None;
            h.Frame();
            Assert.Equal(Color.Parse(on ? "#f00" : "#000"), Ink(h.El($"r{index}")));
            if (rule is ".row:hover + .row" or ".row:has(+ [skip])")
                Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 2);
        }
    }

    [Fact]
    public void A_moving_hover_makes_only_earlier_rows_match_the_following_sibling_query()
    {
        var h = new PipelineHarness(Rows(96), ".row {color:#000} .row:has(~ .row:hover) {color:#f00}");
        var rows = h.El("list").Children;
        int old = -1;
        foreach (int marker in new[] { 95, 43, 0, -1, 75 })
        {
            if (old >= 0) rows[old].ForcedStates = PseudoStates.None;
            if (marker >= 0) rows[marker].ForcedStates = PseudoStates.Hover;
            h.Frame();
            for (int i = 0; i < rows.Count; i++)
                Assert.Equal(Color.Parse(i < marker ? "#f00" : "#000"), Ink(rows[i]));
            old = marker;
        }
    }

    [Fact]
    public void Unrelated_filters_keep_single_element_updates_local()
    {
        var h = new PipelineHarness(Rows(100), ".never:nth-child(odd of :empty) {color:#111} [on]{color:#123}");
        h.El("r0").SetAttributeOverride("on", "");
        h.Frame();
        Assert.Equal(1, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(Color.Parse("#123"), Ink(h.El("r0")));
    }

    [Fact]
    public void Adjacent_element_skips_text_nodes_and_retains_deep_fallback()
    {
        var h = new PipelineHarness(new Div
        {
            Children =
            [new Div { Id = "from" }, "text", new Div { Id = "to", Children = [new Text("ok") { Id = "label" }] }]
        },
            "text{color:#000} [on] + div text {color:#a00}");
        h.El("from").SetAttributeOverride("on", "");
        h.Frame();
        Assert.Equal(Color.Parse("#a00"), Ink(h.El("label")));
    }

    [Theory]
    [InlineData("#r1")]
    [InlineData("[ID=r1]")]
    [InlineData(".row:is(#r1,.never)")]
    [InlineData(".row:not(:where(#r0,#r2))")]
    [InlineData(".row:nth-child(1 of [id=r1])")]
    [InlineData(@"[\69 d=r1]")]
    public void Id_selectors_exclude_pre_match_sharing(string selector)
    {
        var h = new PipelineHarness(Rows(3), ".row {color:#000}");
        var sheet = h.Pipeline.AddStyleSheet(selector + " {color:#f00}");
        h.Frame();
        Assert.Equal(Color.Parse("#000"), Ink(h.El("r0")));
        Assert.Equal(Color.Parse("#f00"), Ink(h.El("r1")));
        Assert.Equal(Color.Parse("#000"), Ink(h.El("r2")));
        h.Pipeline.RemoveStyleSheet(sheet);
        h.Frame();
        Assert.Equal(Color.Parse("#000"), Ink(h.El("r1")));
    }

    [Fact]
    public void Numeric_id_read_from_declaration_keeps_distinct_widths()
    {
        var h = new PipelineHarness(new Div { Children = [new Div { Id = "12" }, new Div { Id = "19" }] },
            "div {width:attr(id px, 50px);height:10px}");
        Assert.Equal(12, h.Box("12").Width);
        Assert.Equal(19, h.Box("19").Width);
    }

    [Fact]
    public void Map_copies_are_not_shared_between_different_parent_maps_or_styles()
    {
        static Div Panel(string id) => new Div
        {
            Id = id,
            Children =
            [new Div { Class = "one", Children = [new Div { Class = "read" }] },
             new Div { Class = "one", Children = [new Div { Class = "read" }] },
             new Div { Class = "two", Children = [new Div { Class = "read" }] }]
        };
        var h = new PipelineHarness(new Div { Children = [Panel("a"), Panel("b")] },
            "#a,#b {--ink:#123} .one {width:10px} .two {width:20px} .read {color:var(--ink)}");
        var old = h.El("a").Children[0].ComputedStyle!;
        foreach (string color in new[] { "#789", "#456" })
        {
            h.El("a").SetStyleOverride("--ink", color);
            h.El("b").SetStyleOverride("--ink", "#def");
            h.Frame();
            foreach (string id in new[] { "a", "b" })
            {
                var list = h.El(id).Children;
                Assert.Same(list[0].ComputedStyle, list[1].ComputedStyle);
                for (int j = 0; j < list.Count; j++)
                {
                    Assert.Equal(j == 2 ? 20 : 10, list[j].BoundingRect.Width);
                    Assert.Equal(Color.Parse(id == "a" ? color : "#def"), Ink(list[j].Children[0]));
                }
            }
        }
        Assert.Equal("#123", old.GetCustomPropertyText("--ink")!.Trim());
    }
}
