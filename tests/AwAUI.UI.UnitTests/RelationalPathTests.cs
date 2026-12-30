using AwAUI.Css;

namespace AwAUI.UI.UnitTests;

public sealed class RelationalPathTests
{
    static Div Rows(int count)
    {
        var rows = new NodeList(count);
        for (int i = 0; i < count; i++)
            rows.Add(new Div { Id = $"r{i}", Class = "row", Children = [new Div { Id = $"c{i}", Class = "cell" }] });
        return new Div { Id = "list", Class = "list", Children = rows };
    }

    const string Base = ".row{height:12px;flex-shrink:0;color:#111}.cell{height:6px;color:#111}";
    static Color ColorOf(Element e) => e.ComputedStyle!.ResolveColor(e.ComputedStyle.Color);

    [Theory]
    [InlineData(".row:has(.cell[on]) + .row", "c0", "on", "r1")]
    [InlineData(".row:has(.cell[on]) + .row .cell", "c0", "on", "c1")]
    [InlineData(".row:has(.cell[on]) + .row + .row", "c0", "on", "r2")]
    [InlineData(".row:has(.cell[on]) ~ .row", "c0", "on", "r7")]
    [InlineData(".row:has(+ .row[on]) .cell", "r1", "on", "c0")]
    [InlineData(".row:lang(fr) + .row", "r0", "lang", "r1")]
    [InlineData(".row:has(+ :lang(fr))", "r1", "lang", "r0")]
    [InlineData(".row:has(.cell:lang(fr)) + .row", "c0", "lang", "r1")]
    [InlineData(".row:has(.cell:lang(fr)) + .row", "r0", "lang", "r1")]
    [InlineData(".row:has(.cell:dir(rtl)) + .row", "r0", "dir", "r1")]
    [InlineData(".row:has(+ .row:dir(rtl))", "r1", "dir", "r0")]
    [InlineData(".row:is(:has(.cell[on])) + .row", "c0", "on", "r1")]
    [InlineData(".row:where(:has(.cell[on])) .cell", "c0", "on", "c0")]
    public void Non_subject_inputs_reach_the_actual_subject(string selector, string change, string key, string target)
    {
        var h = new PipelineHarness(Rows(8), Base + selector + "{color:#c31 !important}");
        foreach (bool on in new[] { false, true, false, true })
        {
            h.El(change).SetAttributeOverride(key, on ? (key == "dir" ? "rtl" : "fr") : null);
            h.Frame();
            Assert.Equal(Color.Parse(on ? "#c31" : "#111"), ColorOf(h.El(target)));
        }
    }

    [Theory]
    [InlineData(".row:has(> .cell:open) + .row", "c0", "open", "")]
    [InlineData(".row:nth-child(odd of :has(> .cell:open)) + .row", "c0", "open", "")]
    [InlineData(".row:has(> .cell:read-write) + .row", "c0", "contenteditable", "true")]
    [InlineData(".row:has(> .cell:lang(fr)) + .row", "r0", "LANG", "fr")]
    [InlineData(".row:has(> .cell:dir(rtl)) + .row", "r0", "DIR", "rtl")]
    public void Relational_attributes_are_tracked_without_other_rules(string selector, string change, string key, string value)
    {
        var h = new PipelineHarness(Rows(8), Base + selector + "{color:#c31}", defaultSheet: false);
        foreach (bool on in new[] { true, false })
        {
            h.El(change).SetAttributeOverride(key, on ? value : null);
            h.Frame();
            Assert.Equal(Color.Parse(on ? "#c31" : "#111"), ColorOf(h.El("r1")));
        }
    }

    [Fact]
    public void Keyed_row_changes_notify_the_previous_rows_descendants()
        => CheckReorderedRows(".row:has(+ .hit) .cell", (order, i) => i + 1 < order.Length && order[i + 1] == 1);

    [Theory]
    [InlineData(".cell:nth-child(odd of .row:first-child .cell)")]
    [InlineData(".cell:nth-last-child(1 of :where(.row:first-child > .cell))")]
    [InlineData(".cell:is(.row:first-of-type > .cell)")]
    [InlineData(".cell:not(.row:not(:first-child) .cell)")]
    [InlineData(".cell:is(:nth-child(1 of .row:first-of-type .cell))")]
    public void Nested_first_parent_dependencies_follow_keyed_rows(string selector)
        => CheckReorderedRows(selector, (_, i) => i == 0);

    [Theory]
    [InlineData(".cell:nth-child(odd of .hit + .row > .cell)")]
    [InlineData(".cell:nth-child(1 of :is(.hit + .row .cell))")]
    [InlineData(".cell:not(:not(.hit + .row > .cell))")]
    public void Nested_parent_adjacency_follows_keyed_rows(string selector)
        => CheckReorderedRows(selector, (order, i) => i > 0 && order[i - 1] == 1);

    [Fact]
    public void Nested_last_parent_dependency_follows_keyed_rows()
        => CheckReorderedRows(".cell:nth-last-child(odd of .row:last-child > .cell)", (order, i) => i == order.Length - 1);

    [Fact]
    public void Reordering_refreshes_only_subtrees_matching_the_ancestor_key()
    {
        var h = new PipelineHarness(Rows(512), Base + ".cell:nth-child(1 of .watch:first-child > .cell) {color:#c31}", defaultSheet: false);
        h.El("r1").SetClasses("row watch");
        h.Frame();
        Assert.Equal(Color.Parse("#111"), ColorOf(h.El("c1")));
        h.El("list").RemoveChildDirect(h.El("r0"));
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("c1")));
        Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 5);
    }

    static void CheckReorderedRows(string selector, Func<int[], int, bool> matches)
    {
        var keys = new State<int[]>([0, 1, 2, 3]);
        var page = new Lambda
        {
            Render = () =>
            {
                var rows = new NodeList();
                foreach (int key in keys.Value)
                    rows.Add(new Div
                    {
                        Key = key, Id = $"r{key}", Class = key == 1 ? "row hit" : "row",
                        Children = [new Div { Id = $"c{key}", Class = "cell" }]
                    });
                return new Div { Class = "list", Children = rows };
            }
        };
        var h = new PipelineHarness(page, Base + selector + "{color:#c31}", defaultSheet: false);
        var retained = h.El("r0");
        foreach (int[] order in new int[][] { [0, 1, 2, 3], [3, 2, 1, 0], [3, 2, 0], [3, 2, 0, 1], [1, 0] })
        {
            keys.Value = order;
            h.Frame();
            Assert.Same(retained, h.El("r0"));
            for (int i = 0; i < order.Length; i++)
            {
                bool match = matches(order, i);
                Assert.Equal(Color.Parse(match ? "#c31" : "#111"), ColorOf(h.El($"c{order[i]}")));
            }
        }
    }

    [Fact]
    public void Removing_last_child_affects_adjacent_subject()
    {
        var h = new PipelineHarness(Rows(8), Base + ".row:empty + .row {color:#c31 !important}");
        var row = h.El("r0");
        var cell = h.El("c0");
        row.RemoveChildDirect(cell);
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("r1")));
        row.InsertChildDirect(cell);
        h.Frame();
        Assert.Equal(Color.Parse("#111"), ColorOf(h.El("r1")));
    }

    [Fact]
    public void Only_next_branch_is_dirty_for_simple_outer_adjacent()
    {
        var h = new PipelineHarness(Rows(1024), Base + ".row:has(> .cell[on]) + .row .cell { color:#c31 !important }");
        h.El("c0").SetAttributeOverride("on", "yes");
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("c1")));
        Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 10);
    }

    [Theory]
    [InlineData(".open")]
    [InlineData("#open")]
    [InlineData("[open]")]
    public void Unrelated_filtered_ranks_do_not_expand_an_ancestor_change(string key)
    {
        var h = new PipelineHarness(Rows(256), Base + ".row:nth-child(odd of .eligible) {color:#ef0}"
            + key + " > .cell {color:#c31 !important}");
        var first = h.El("r0");
        foreach (bool on in new[] { true, false })
        {
            if (key == ".open") first.SetClasses(on ? "row open" : "row");
            else if (key == "#open") first.SetId(on ? "open" : "r0");
            else first.SetAttributeOverride("open", on ? "" : null);
            h.Frame();
            Assert.Equal(Color.Parse(on ? "#c31" : "#111"), ColorOf(h.El("c0")));
            Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 2);
        }
    }

    [Fact]
    public void A_class_edit_combines_subtree_adjacent_and_filtered_dependencies_in_any_order()
    {
        var h = new PipelineHarness(Rows(32), Base + """
            .open > .cell { color:#c31 }
            .near + .row { color:#d41 }
            .row:nth-child(odd of :not(.skip)) > .cell { color:#070 }
            """);
        var first = h.El("r0");
        foreach (bool on in new[] { true, false, true, false })
        {
            first.SetClasses(on ? "row open near skip" : "row");
            h.Frame();
            Assert.Equal(Color.Parse(on ? "#c31" : "#070"), ColorOf(h.El("c0")));
            Assert.Equal(Color.Parse(on ? "#d41" : "#111"), ColorOf(h.El("r1")));
            Assert.Equal(Color.Parse(on ? "#070" : "#111"), ColorOf(h.El("c31")));
        }
    }

    [Fact]
    public void Inline_style_membership_invalidates_an_outer_has_anchor()
    {
        var h = new PipelineHarness(Rows(8), Base + ".row:has(> .cell[style]) + .row {color:#c31}");
        foreach (bool on in new[] { true, false })
        {
            h.El("c0").SetInlineStyle(on ? "width:1px" : null);
            h.Frame();
            Assert.Equal(Color.Parse(on ? "#c31" : "#111"), ColorOf(h.El("r1")));
        }
    }

    [Theory]
    [InlineData(".row:has(+ .row:nth-child(odd of .row))", "r0")]
    [InlineData(".row:has(+ .row:nth-last-child(odd of .row))", "r4")]
    [InlineData(".row:has(~ #r2:nth-child(odd of :is(.row)))", "r0")]
    [InlineData(".row:has(> .cell:is(.row + .row > .cell))", "r0")]
    public void Changes_outside_the_relative_path_reach_the_anchor(string selector, string changedId)
    {
        var h = new PipelineHarness(Rows(5), Base + selector + " {color:#c31}", defaultSheet: false);
        foreach (bool hit in new[] { true, false, true })
        {
            h.El(changedId).SetClasses(hit ? "row" : "other");
            h.Frame();
            Assert.Equal(Color.Parse(hit ? "#c31" : "#111"), ColorOf(h.El("r1")));
        }
    }

    [Theory]
    [InlineData(":hover")]
    [InlineData("[off]")]
    public void Filtered_relative_ranks_reach_later_anchors(string filter)
    {
        var h = new PipelineHarness(Rows(6), Base + ".row:has(+ .row:nth-child(odd of :not(" + filter + "))) {color:#c31}", defaultSheet: false);
        var first = h.El("r0");
        foreach (bool skip in new[] { false, true, false })
        {
            if (filter == ":hover") first.ForcedStates = skip ? PseudoStates.Hover : PseudoStates.None;
            else first.SetAttributeOverride("off", skip ? "" : null);
            h.Frame();
            for (int i = 0; i < 6; i++)
            {
                bool match = i < 5 && ((i % 2 == 1) ^ skip);
                Assert.Equal(Color.Parse(match ? "#c31" : "#111"), ColorOf(h.El($"r{i}")));
            }
        }
    }

    [Theory]
    [InlineData(".row:has(+ .row:nth-child(odd))")]
    [InlineData(".row:has(~ #r2:nth-of-type(odd))")]
    public void Prepending_a_sibling_updates_existing_anchors(string selector)
    {
        var h = new PipelineHarness(Rows(5), Base + selector + " {color:#c31}", defaultSheet: false);
        var first = new Element("div");
        var list = h.El("list");
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("r1")));
        list.InsertChildDirect(first, 0);
        h.Frame();
        Assert.Equal(Color.Parse("#111"), ColorOf(h.El("r1")));
        Assert.True(list.RemoveChildDirect(first));
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("r1")));
    }

    [Fact]
    public void Moving_a_keyed_child_rechecks_sibling_steps_after_a_child_combinator()
        => CheckReorderedRows(".list:has(> #r0 + #r1) .cell", (order, _) => Array.IndexOf(order, 0) + 1 == Array.IndexOf(order, 1));

    [Theory]
    [InlineData(".row:has(> .cell[on])::before")]
    [InlineData(".row:is(:has(> .cell[on]))::before")]
    public void Pseudo_element_only_dependencies_create_and_remove_content(string selector)
    {
        var h = new PipelineHarness(Rows(5), Base + selector + " {content:'!'}", defaultSheet: false);
        var anchor = h.El("r1");
        foreach (bool on in new[] { false, true, false })
        {
            h.El("c1").SetAttributeOverride("on", on ? "yes" : null);
            h.Frame();
            Assert.Equal(on ? "!" : null, h.Pipeline.GetGenerated(anchor).Before?.Text);
        }
    }

    [Theory]
    [InlineData(".row:has(+ .row:nth-child(odd of :not(:empty)))")]
    [InlineData(".row:has(~ #r2:is(:nth-child(odd of :not(:empty))))")]
    public void Inserting_the_first_child_rechecks_the_filtered_rank_in_the_parent_group(string selector)
    {
        var h = new PipelineHarness(Rows(5), Base + selector + " {color:#c31}", defaultSheet: false);
        var first = h.El("r0");
        var cell = h.El("c0");
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("r1")));
        Assert.True(first.RemoveChildDirect(cell));
        h.Frame();
        Assert.Equal(Color.Parse("#111"), ColorOf(h.El("r1")));
        first.InsertChildDirect(cell);
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("r1")));
    }

    [Theory]
    [InlineData(".row:has(> .cell:is(.row + .row > .cell))")]
    [InlineData(".row:has(+ .row:nth-child(odd of .row))")]
    public void Unchanged_relational_classes_do_not_restyle_the_group(string selector)
    {
        var h = new PipelineHarness(Rows(128), Base + selector + " {color:#c31}", defaultSheet: false);
        var first = h.El("r0");
        foreach (var classes in new[] { "row", "row active", "other", "row" })
        {
            first.SetClasses(classes);
            h.Frame();
            Assert.Equal(Color.Parse(classes == "other" ? "#111" : "#c31"), ColorOf(h.El("r1")));
            if (classes == "row active") Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 4);
        }
    }

    [Fact]
    public void Class_attribute_tests_still_observe_reordering()
    {
        var h = new PipelineHarness(Rows(3), Base + ".row:has(+ [class='row active']) {color:#c31}", defaultSheet: false);
        foreach (string classes in new[] { "row active", "active row", "row active" })
        {
            h.El("r1").SetClasses(classes);
            h.Frame();
            Assert.Equal(Color.Parse(classes == "row active" ? "#c31" : "#111"), ColorOf(h.El("r0")));
        }
    }

    [Theory]
    [InlineData(".outer", true)]
    [InlineData(".inner", false)]
    [InlineData(".zone", true)]
    public void Has_arguments_observe_the_current_scope_root(string root, bool expected)
    {
        var inner = new Div { Class = "zone inner", Children = [Rows(2)] };
        var outer = new Div { Class = "zone outer", Children = [inner] };
        string css = "@scope (" + root + ") { .row:has(> .cell:is(:scope > .inner > .list > .row > .cell)) {color:#c31} }";
        var h = new PipelineHarness(outer, Base + css, defaultSheet: false);
        h.Frame();
        Assert.Equal(Color.Parse(expected ? "#c31" : "#111"), ColorOf(h.El("r0")));
    }

    [Fact]
    public void Inserting_a_grandchild_does_not_change_a_class_filtered_rank()
    {
        const string css = ".row:has(+ .row:nth-child(odd of .row)) {color:#c31}";
        var h = new PipelineHarness(Rows(128), Base + css, defaultSheet: false);
        h.Frame();
        h.El("r0").InsertChildDirect(new Element("span"));
        h.Frame();
        Assert.Equal(Color.Parse("#c31"), ColorOf(h.El("r1")));
        Assert.InRange(h.Pipeline.LastTimings.StyledElements, 1, 4);
    }
}
