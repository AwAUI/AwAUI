using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;

namespace AwAUI.Css.UnitTests.Cascade;

public sealed class SiblingBatchTests
{
    [Theory]
    [InlineData(".r:nth-child(odd) + .r::before", false)]
    [InlineData(".r:is(.q, :nth-of-type(odd))", false)]
    [InlineData(".r:not(:is(.q, :has(~ .end)))", true)]
    [InlineData(".r:nth-last-child(odd of .q:has(~ .end))", true)]
    public void Relational_detection_preserves_nested_sibling_dependencies(string selector, bool expected)
    {
        var parsed = SelectorParser.Parse(selector)!;
        Assert.Equal(expected, parsed[0].ContainsHas);
        Assert.Equal(expected, CascadeTestHelper.Engine(selector + " { opacity: .5 }").HasInvalidation.UsesHas);
    }

    [Theory]
    [InlineData(".r:nth-of-type(3n+1)")]
    [InlineData(".r:nth-last-of-type(-2n+15)")]
    [InlineData(".r:nth-child(2n of .q)")]
    [InlineData(".r:nth-last-child(3n+1 of .q)")]
    [InlineData(".r:nth-child(odd of :is(.q,.z), :not(.r))")]
    [InlineData(".r:nth-last-child(odd of :not([skip]))")]
    [InlineData(".r:nth-child(3n of .q ~ .r)")]
    [InlineData(".r:nth-child(odd of :has(.flag))")]
    [InlineData(".r:nth-child(even of :not(:nth-of-type(3n)))")]
    [InlineData(".q ~ .r")]
    [InlineData(".r:nth-child(odd of .q) ~ .r")]
    [InlineData(".r:not(:is(.q, [skip])) ~ .r")]
    [InlineData(".q ~ .r + .z")]
    [InlineData(".r:has(~ .r.q)")]
    [InlineData(".r:has(~ :is(.q,.z))")]
    [InlineData(".r:has(~ :not(.q,.z))")]
    [InlineData(".r:has(~ .r:where([skip],.z):not(#x))")]
    [InlineData(".r:has(~ :is(.q + .z))")]
    [InlineData(".r:has(~ :is(:scope,.z))")]
    [InlineData(".r:has(~ .q)")]
    [InlineData(".r:has(~ .q, + .z)")]
    [InlineData(".r:has(~ .none, ~ .q)")]
    [InlineData(".r:has(~ #x)")]
    [InlineData(".r:has(~ [skip])")]
    [InlineData(".r:has(~ x)")]
    [InlineData(".r:has(~ *)")]
    [InlineData(".r:has(~ .q + .z)")]
    [InlineData(".r:has(~ .q .flag)")]
    [InlineData(".q:has(.flag) ~ .r")]
    [InlineData(".r:not(:has(~ .q))")]
    public void Batched_results_match_uncached_selector_in_both_directions(string selector)
    {
        var parsed = SelectorParser.Parse(selector)!;
        Assert.NotNull(parsed);
        var engine = CascadeTestHelper.Engine("* {color:#123} " + selector + " {color:#abc}");
        var parents = new[] { new El("div"), new El("section") };
        for (int k = 0; k < parents.Length; k++)
        {
            for (int i = 0; i < 47; i++)
            {
                var e = new El(i % 3 == 0 ? "X" : i % 3 == 1 ? "x" : "li", i == 32 ? "x" : null,
                    (i % 7 != 3 ? "r" : "other") + (i % 5 == k ? " q" : "") + (i % 4 == 1 ? " z" : ""));
                if (i % 11 == 0) e.Attr("skip", "");
                if (i % 3 == 0) e.Add(new El("span", classes: "flag"));
                parents[k].Add(e);
            }
        }
        var all = parents.SelectMany(x => x.Children).ToArray();
        int[] order = Enumerable.Range(0, all.Length).ToArray();
        var random = new Random(512);
        for (int pass = 0; pass < 4; pass++)
        {
            if (pass == 1) Array.Reverse(order);
            if (pass == 2) random.Shuffle(order);
            if (pass == 3) Array.Sort(order);
            all[9].SetClasses(pass % 2 == 0 ? "r q z" : "other");
            using var scope = engine.BeginRecalcBatch();
            var styles = parents.Select(e => engine.Resolve(e, null)).ToArray();
            foreach (int i in order)
            {
                var e = all[i];
                using var nested = engine.BeginRecalcBatch();
                bool expected = SelectorMatcher.Matches(parsed, e);
                var s = engine.Resolve(e, styles[i / 47]);
                Assert.Equal(Color.Parse(expected ? "#abc" : "#123"), s.ResolveColor(s.Color));
            }
        }
    }

    sealed class Row(Row? parent, Row[] rows, int index) : StyleElement
    {
        public int Reads;
        public int ClassChecks;
        public Row? Child;
        public override string Tag => "div";
        public override string? Id => null;
        public override IReadOnlyList<string> Classes { get; } = index < 0 ? [] : index == 0 ? ["r", "eligible", "first"] :
            index == rows.Length - 1 ? ["r", "eligible", "end"] :
            index == rows.Length / 2 ? ["r", "eligible", "middle"] : ["r", "eligible"];
        public override bool HasClass(string name)
        {
            ClassChecks++;
            return base.HasClass(name);
        }
        public override string? GetAttribute(string name) => null;
        public override StyleElement? Parent => parent;
        public override StyleElement? FirstChild => parent is null ? rows[0] : Child;
        public override StyleElement? PreviousSibling { get { Reads++; return index > 0 ? rows[index - 1] : null; } }
        public override StyleElement? NextSibling { get { Reads++; return index >= 0 && index + 1 < rows.Length ? rows[index + 1] : null; } }
        public PseudoStates State;
        public override PseudoStates States => State;
        public override bool IsEmpty => parent is not null && Child is null;
    }

    static Row[] CreateRows(int count, out Row root)
    {
        var rows = new Row[count];
        root = new Row(null, rows, -1);
        for (int i = 0; i < rows.Length; i++) rows[i] = new Row(root, rows, i);
        return rows;
    }

    [Theory]
    [InlineData(".r:has(~ :hover)", false)]
    [InlineData(".r:has(~ :required)", false)]
    [InlineData(".r:has(~ .r:is(:checked,:focus):not(:disabled))", false)]
    [InlineData(".r:has(~ :not(:empty))", false)]
    [InlineData(".r:has(~ .r:focus, ~ .r:hover)", false)]
    [InlineData(".r:not(:has(~ :hover))", true)]
    public void State_dependent_suffixes_expire_when_the_batch_ends(string selector, bool negate)
    {
        var rows = Enumerable.Range(0, 128).Select(_ => new El("input", classes: "r")).ToArray();
        var root = new El("div").Add(rows);
        var parsed = SelectorParser.Parse(selector)![0];
        var cache = new HasMatchCache(512, 1400) { BatchActive = true };
        foreach (int marker in new[] { 127, 64, -1, 127 })
        {
            cache.Clear();
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].State = i == marker ? PseudoStates.Hover | PseudoStates.Checked : PseudoStates.None;
                rows[i].Text = i == marker ? "x" : null;
                rows[i].StatePseudoClasses.Clear();
                if (i == marker) rows[i].StatePseudoClasses.Add(PseudoClass.Required);
            }
            for (int i = 0; i < rows.Length; i++)
            {
                cache.ResetBudget();
                Assert.Equal((i < marker) ^ negate, SelectorMatcher.Matches(parsed, root[i], PseudoElementKind.None, cache));
            }
            Assert.Equal(0, cache.BudgetExceededCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shuffled_filtered_ranks_follow_state_changes_between_batches(bool reverse)
    {
        var rows = CreateRows(2048, out _);
        var order = Enumerable.Range(0, rows.Length).ToArray();
        new Random(62).Shuffle(order);
        var nth = reverse ? "nth-last-child" : "nth-child";
        var selector = SelectorParser.Parse($".r:{nth}(odd of :not(:hover))")![0];
        var cache = new HasMatchCache { BatchActive = true };
        foreach (int marker in new[] { rows.Length - 1, rows.Length / 2, -1 })
        {
            cache.Clear();
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].Reads = 0;
                rows[i].State = i == marker ? PseudoStates.Hover : PseudoStates.None;
            }
            foreach (int i in order)
            {
                int rank = reverse ? rows.Length - i : i + 1;
                if (marker >= 0 && (reverse ? i < marker : i > marker)) rank--;
                bool expected = i != marker && rank % 2 == 1;
                Assert.Equal(expected, SelectorMatcher.Matches(selector, rows[i], PseudoElementKind.None, cache));
            }
            Assert.InRange(rows.Sum(r => r.Reads), 1, 32 * rows.Length);
        }
    }

    [Fact]
    public void An_aborted_suffix_cannot_seed_another_anchor()
    {
        var rows = CreateRows(5, out _);
        var parsed = SelectorParser.Parse(".r:has(~ .end)")![0];
        var cache = new HasMatchCache(4, 12) { BatchActive = true };
        Assert.True(cache.Visit());
        Assert.True(cache.Visit());
        Assert.False(SelectorMatcher.Matches(parsed, rows[0], PseudoElementKind.None, cache));
        Assert.Equal(1, cache.BudgetExceededCount);
        Assert.Equal(0, cache.Count);

        cache.ResetBudget();
        Assert.True(SelectorMatcher.Matches(parsed, rows[1], PseudoElementKind.None, cache));
        Assert.Equal(1, cache.BudgetExceededCount);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void A_hit_in_another_relative_branch_cannot_prove_a_matching_suffix()
    {
        var rows = CreateRows(4, out _);
        var parsed = SelectorParser.Parse(".r:has(~ .missing, + .end)")![0];
        var cache = new HasMatchCache { BatchActive = true };
        Assert.True(SelectorMatcher.Matches(parsed, rows[2], PseudoElementKind.None, cache));
        Assert.False(SelectorMatcher.Matches(parsed, rows[3], PseudoElementKind.None, cache));
        Assert.False(SelectorMatcher.Matches(parsed, rows[0], PseudoElementKind.None, cache));
    }

    [Fact]
    public void Reverse_filtered_ranks_check_each_member_of_a_dense_prefix_only_once()
    {
        var rows = CreateRows(1024, out _);
        var parsed = SelectorParser.Parse(":nth-child(odd of .eligible)")![0];
        var cache = new HasMatchCache { BatchActive = true };
        for (int i = rows.Length - 1; i >= 0; i--)
            Assert.Equal(i % 2 == 0, SelectorMatcher.Matches(parsed, rows[i], PseudoElementKind.None, cache));
        Assert.False(cache.Siblings.HasVerifiedPrefix);
        Assert.Equal(rows.Length, rows.Sum(r => r.ClassChecks));
        Assert.InRange(rows.Sum(r => r.Reads), rows.Length, 2 * rows.Length);
    }

    [Fact]
    public void Verified_prefix_requires_a_retained_slot_and_stops_on_replacement()
    {
        var rows = CreateRows(32, out _);
        var cache = new HasMatchCache { BatchActive = true };
        var selectors = Enumerable.Range(1, 65)
            .Select(i => SelectorParser.Parse($":nth-child({i}n+1 of .eligible)")![0]).ToArray();
        for (int i = 0; i < 63; i++)
            Assert.True(SelectorMatcher.Matches(selectors[i], rows[0], PseudoElementKind.None, cache));

        var last = selectors[63];
        Assert.False(SelectorMatcher.Matches(last, rows[28], PseudoElementKind.None, cache));
        Assert.True(cache.Siblings.HasVerifiedPrefix);
        int checks = rows[27].ClassChecks;
        Assert.False(SelectorMatcher.Matches(last, rows[27], PseudoElementKind.None, cache));
        Assert.Equal(checks, rows[27].ClassChecks);
        Assert.False(SelectorMatcher.Matches(last, rows[28], PseudoElementKind.None, cache));
        Assert.False(cache.Siblings.HasVerifiedPrefix);

        // 槽位已满。仍须正确求值，但不能为未保存的查询启用逆序游标。
        Assert.False(SelectorMatcher.Matches(selectors[64], rows[^1], PseudoElementKind.None, cache));
        Assert.False(cache.Siblings.HasVerifiedPrefix);
        Assert.True(SelectorMatcher.Matches(selectors[64], rows[0], PseudoElementKind.None, cache));
    }

    [Fact]
    public void Reverse_filtered_ranks_require_the_same_filter_neighbor_and_batch()
    {
        var rows = Enumerable.Range(0, 128).Select(_ => new El("div", classes: "eligible")).ToArray();
        new El("section").Add(rows);
        var odd = SelectorParser.Parse(":nth-child(odd of .eligible)")![0];
        var other = SelectorParser.Parse(":nth-child(odd of .other)")![0];
        var cache = new HasMatchCache { BatchActive = true };
        bool Match(ComplexSelector selector, int i) =>
            SelectorMatcher.Matches(selector, rows[i], PseudoElementKind.None, cache);

        Assert.False(Match(odd, 127));
        Assert.False(Match(other, 126));
        Assert.True(Match(odd, 126));
        Assert.True(Match(odd, 124)); // 跳过一行，接着改变方向。
        Assert.False(Match(odd, 125));
        cache.Clear();
        Assert.False(Match(odd, 127));
        cache.Clear();
        rows[126].SetClasses("other");
        Assert.False(Match(odd, 126));
        Assert.True(Match(odd, 127));
        Assert.False(Match(odd, 126));
        Assert.False(Match(odd, 125));
    }

    [Theory]
    [InlineData(".eligible")]
    [InlineData(":not(:hover)")]
    [InlineData(":is(.eligible, .other)")]
    public void Reverse_filtered_ranks_do_not_bridge_gaps_or_parent_groups(string filter)
    {
        var dense = Enumerable.Range(0, 96).Select(_ => new El("i", classes: "eligible")).ToArray();
        var sparse = Enumerable.Range(0, 96).Select(_ => new El("i", classes: "eligible")).ToArray();
        new El("div").Add(dense);
        new El("div").Add(sparse);
        var parsed = SelectorParser.Parse($":nth-child(3n+1 of {filter})")![0];
        var cache = new HasMatchCache { BatchActive = true };
        foreach (int gap in new[] { 94, 47, 0 })
        {
            cache.Clear();
            for (int i = 0; i < sparse.Length; i++)
                sparse[i].SetClasses(i == gap ? "" : "eligible").With(i == gap ? PseudoStates.Hover : PseudoStates.None);
            for (int i = dense.Length - 1; i >= 0; i--)
            {
                Assert.Equal(i % 3 == 0, SelectorMatcher.Matches(parsed, dense[i], PseudoElementKind.None, cache));
                int rank = i > gap ? i : i + 1;
                Assert.Equal(i != gap && rank % 3 == 1, SelectorMatcher.Matches(parsed, sparse[i], PseudoElementKind.None, cache));
            }
        }
    }

    [Fact]
    public void A_verified_prefix_cannot_bypass_the_walk_budget_inside_has()
    {
        var rows = CreateRows(8, out _);
        var selector = SelectorParser.Parse(":nth-child(odd of .eligible)")![0];
        var cache = new HasMatchCache(1, 1) { BatchActive = true };
        Assert.False(SelectorMatcher.Matches(selector, rows[7], PseudoElementKind.None, cache));
        var context = new MatchContext { HasCache = cache, HasRelative = selector };
        Assert.False(selector.Subject.Selectors[0].Matches(rows[6], ref context));
        Assert.True(context.HasBudgetExceeded);
        Assert.True(SelectorMatcher.Matches(selector, rows[6], PseudoElementKind.None, cache));
    }

    [Theory]
    [InlineData(".r:nth-last-child(odd of .eligible)")]
    [InlineData(".r:nth-last-of-type(odd)")]
    public void Consecutive_reverse_ranks_do_not_probe_the_opposite_direction(string selector)
    {
        var rows = CreateRows(2048, out _);
        var parsed = SelectorParser.Parse(selector)![0];
        var cache = new HasMatchCache { BatchActive = true };
        for (int i = rows.Length - 1; i >= 0; i--)
            Assert.Equal((rows.Length - i) % 2 == 1, SelectorMatcher.Matches(parsed, rows[i], PseudoElementKind.None, cache));
        Assert.InRange(rows.Sum(r => r.Reads), 1, 3 * rows.Length);
    }

    [Theory]
    [InlineData("div:nth-of-type(odd)", 4096)]
    [InlineData("div:nth-last-of-type(odd)", 4096)]
    [InlineData("div:nth-child(odd of .eligible)", 4096)]
    [InlineData("div:nth-last-child(odd of .eligible)", 4096)]
    [InlineData(".first ~ div", 8191)]
    [InlineData("div:has(~ .end)", 8191)]
    [InlineData("div:has(~ .r.end)", 8191)]
    [InlineData("div:has(~ :is(.end))", 8191)]
    [InlineData("div:has(~ :where(.end,.none):not(.first))", 8191)]
    [InlineData("div:has(~ .missing)", 0)]
    public void Wide_tree_does_not_rescan_the_same_prefix_or_suffix(string selector, int count)
    {
        var rows = CreateRows(8192, out var root);
        var engine = CascadeTestHelper.Engine("* { color:#123 } " + selector + " { color:#abc }");
        using var batch = engine.BeginRecalcBatch();
        var style = engine.Resolve(root, null);
        int matches = 0;
        var ink = Color.Parse("#abc");
        foreach (var row in rows)
        {
            var s = engine.Resolve(row, style);
            if (s.ResolveColor(s.Color).Equals(ink)) matches++;
        }
        Assert.Equal(count, matches);
        Assert.InRange(rows.Sum(x => x.Reads), 1, 3 * rows.Length);
    }

    [Theory]
    [InlineData(".r:has(~ .end)", 8192, 8191, false)]
    [InlineData(".r:has(~ .missing, ~ .end)", 8192, 8191, false)]
    [InlineData(".r:not(:has(~ .missing))", 8192, 8192, true)]
    [InlineData(".first ~ .r", 1024, 1023, false)]
    [InlineData(".r:nth-child(odd of .eligible)", 1024, 512, true)]
    [InlineData(".r:nth-last-child(odd of .eligible)", 1024, 512, true)]
    [InlineData(".r:nth-of-type(odd)", 1024, 512, true)]
    public void Nested_rows_resume_the_outer_sibling_walk(string selector, int n, int outerHits, bool innerHit)
    {
        var rows = CreateRows(n, out var root);
        foreach (var row in rows)
        {
            var inner = new Row[1];
            row.Child = inner[0] = new Row(row, inner, 0);
        }
        var engine = CascadeTestHelper.Engine("* { color:#123 } " + selector + " { color:#abc }");
        var ink = Color.Parse("#abc");
        using var batch = engine.BeginRecalcBatch();
        var parent = engine.Resolve(root, null);
        int hits = 0;
        foreach (var row in rows)
        {
            var style = engine.Resolve(row, parent);
            if (style.ResolveColor(style.Color).Equals(ink)) hits++;
            var child = engine.Resolve(row.Child!, style);
            Assert.Equal(innerHit, child.ResolveColor(child.Color).Equals(ink));
        }
        Assert.Equal(outerHits, hits);
        Assert.InRange(rows.Sum(r => r.Reads + r.Child!.Reads), 1, 4 * n);
    }

    [Fact]
    public void Interleaved_parents_resume_only_their_own_witness()
    {
        var engine = CascadeTestHelper.Engine("* {color:#123} .r:has(~ .middle) {color:#abc}");
        var groups = Enumerable.Range(0, 8).Select(i => CreateRows(1024 + i * 2, out _)).ToArray();
        var ink = Color.Parse("#abc");
        using var batch = engine.BeginRecalcBatch();
        var parents = groups.Select(g => engine.Resolve(g[0].Parent!, null)).ToArray();
        for (int step = 0; step < 1024; step++)
            for (int i = 0; i < groups.Length; i++)
            {
                var rows = groups[i];
                int j = i % 2 == 0 ? step : rows.Length - 1 - step;
                var style = engine.Resolve(rows[j], parents[i]);
                Assert.Equal(j < rows.Length / 2, style.ResolveColor(style.Color).Equals(ink));
            }
        Assert.InRange(groups.Sum(g => g.Sum(r => r.Reads)), 1, 4 * 1024 * groups.Length);
    }

    [Theory]
    [InlineData(".r:has(~ .end)", 95)]
    [InlineData(".r:has(~ .missing, ~ .middle)", 48)]
    [InlineData(".r:has(~ .middle, ~ .end)", 95)]
    [InlineData(".r:not(:has(~ .missing))", 96)]
    public void Local_suffix_survives_more_interleaved_parents_than_saved_walks(string selector, int hits)
    {
        var parsed = SelectorParser.Parse(selector)![0];
        var groups = Enumerable.Range(0, 24).Select(i => CreateRows(96, out _)).ToArray();
        var cache = new HasMatchCache(256, 32000) { BatchActive = true };
        for (int j = 0; j < 96; j++)
            foreach (var rows in groups)
            {
                cache.ResetBudget();
                Assert.Equal(j < hits, SelectorMatcher.Matches(parsed, rows[j], PseudoElementKind.None, cache));
            }
        Assert.Equal(0, cache.BudgetExceededCount);
        Assert.InRange(groups.Sum(g => g.Sum(r => r.Reads)), 1, 6 * 96 * groups.Length);
    }

    [Theory]
    [InlineData(".r:has(~ .end)", false, 8191)]
    [InlineData(".r:has(~ :last-child)", true, 8191)]
    [InlineData(".r:has(~ .end)", true, 8191)]
    [InlineData(".r:has(~ .missing, ~ .end)", true, 8191)]
    [InlineData(".r:has(~ .missing, ~ .none, ~ .end)", true, 8191)]
    [InlineData(".r:has(~ .end, ~ .none, ~ .missing)", true, 8191)]
    [InlineData(".r:not(:has(~ .missing))", true, 8192)]
    public void Following_sibling_queries_keep_their_budget_in_reverse_and_shuffled_order(string selector, bool shuffle, int expected)
    {
        var rows = CreateRows(8192, out var root);
        var engine = CascadeTestHelper.Engine("* { color:#123 } " + selector + " { color:#abc }");
        int[] order = Enumerable.Range(0, rows.Length).Reverse().ToArray();
        if (shuffle) new Random(62).Shuffle(order);
        using var batch = engine.BeginRecalcBatch();
        var parent = engine.Resolve(root, null);
        var ink = Color.Parse("#abc");
        foreach (int i in order)
        {
            var style = engine.Resolve(rows[i], parent);
            Assert.Equal(i < expected, style.ResolveColor(style.Color).Equals(ink));
        }
        Assert.InRange(rows.Sum(r => r.Reads), 1, 32 * rows.Length);
    }

    [Theory]
    [InlineData("first", false)]
    [InlineData("middle", false)]
    [InlineData("missing", false)]
    [InlineData("first", true)]
    [InlineData("middle", true)]
    [InlineData("missing", true)]
    public void Sibling_prefix_is_reused_in_reverse_and_shuffled_order(string marker, bool shuffle)
    {
        var rows = CreateRows(4096, out var root);
        int boundary = marker switch { "first" => 0, "middle" => rows.Length / 2, _ => rows.Length };
        var engine = CascadeTestHelper.Engine("* {color:#123} ." + marker + " ~ .r {color:#abc}");
        var order = Enumerable.Range(0, rows.Length).Reverse().ToArray();
        if (shuffle) new Random(62).Shuffle(order);
        using var batch = engine.BeginRecalcBatch();
        var parent = engine.Resolve(root, null);
        var ink = Color.Parse("#abc");
        foreach (int i in order)
        {
            var s = engine.Resolve(rows[i], parent);
            Assert.Equal(i > boundary, s.ResolveColor(s.Color).Equals(ink));
        }
        Assert.InRange(rows.Sum(r => r.Reads), 1, (shuffle ? 40 : 4) * rows.Length);
    }

    [Fact]
    public void A_rank_index_can_replace_prefix_checkpoints_without_mixing_results()
    {
        var rows = CreateRows(512, out _);
        var prefix = SelectorParser.Parse(".middle ~ .r")![0];
        var nth = SelectorParser.Parse(".r:nth-child(odd of .eligible)")![0];
        var cache = new HasMatchCache { BatchActive = true };
        bool Match(ComplexSelector selector, int index) =>
            SelectorMatcher.Matches(selector, rows[index], PseudoElementKind.None, cache);

        // 两轮不连续、跨过标记的前缀请求后，再用相反方向的序号查询占用同一张表。
        Assert.True(Match(prefix, 480));
        Assert.False(Match(prefix, 160));
        Assert.True(Match(nth, 480));
        Assert.True(Match(nth, 160));
        var order = Enumerable.Range(0, rows.Length).ToArray();
        new Random(147).Shuffle(order);
        foreach (int index in order)
        {
            Assert.Equal(index > rows.Length / 2, Match(prefix, index));
            Assert.Equal(index % 2 == 0, Match(nth, index));
        }
    }

    [Theory]
    [InlineData(9)]
    [InlineData(61)]
    public void Sparse_anchors_do_not_restart_the_same_long_suffix(int stride)
    {
        var rows = CreateRows(8192, out var root);
        var engine = CascadeTestHelper.Engine("* { color:#123 } .r:has(~ .end) { color:#abc }");
        using var batch = engine.BeginRecalcBatch();
        var parent = engine.Resolve(root, null);
        var expected = Color.Parse("#abc");
        for (int i = 0; i < rows.Length - 1; i += stride)
        {
            var style = engine.Resolve(rows[i], parent);
            Assert.Equal(expected, style.ResolveColor(style.Color));
        }
        Assert.InRange(rows.Sum(r => r.Reads), 1, 3 * rows.Length);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(64)]
    [InlineData(65)]
    public void A_cold_overflow_key_does_not_evict_the_whole_set(int keys)
    {
        var rows = CreateRows(256, out var root);
        string rules = string.Concat(Enumerable.Range(0, keys)
            .Select(i => $".r:nth-child(odd of .eligible):not(.never{i}) {{ color:#abc }}"));
        var engine = CascadeTestHelper.Engine("* { color:#123 } " + rules);
        using var batch = engine.BeginRecalcBatch();
        var parent = engine.Resolve(root, null);
        for (int i = 0; i < rows.Length; i++)
        {
            var s = engine.Resolve(rows[i], parent);
            Assert.Equal(Color.Parse(i % 2 == 0 ? "#abc" : "#123"), s.ResolveColor(s.Color));
        }
        int n = rows.Length;
        int limit = keys * n + Math.Max(0, keys - 64) * n * (n - 1) / 2;
        Assert.InRange(rows.Sum(r => r.Reads), 1, limit);
    }

    [Theory]
    [InlineData("div:nth-child(odd of :is(.q, .z))")]
    [InlineData("div:nth-last-child(3n+1 of :not(.z))")]
    [InlineData(".r:nth-last-of-type(2n)")]
    [InlineData(".r:nth-of-type(3n+2)")]
    public void Long_shuffled_queries_drop_ranks_between_batches(string selector)
    {
        var engine = CascadeTestHelper.Engine("* {color:#123} " + selector + " {color:#abc}");
        var parsed = SelectorParser.Parse(selector)!;
        var parent = new El("section");
        for (int i = 0; i < 223; i++)
            parent.Add(new El(i % 5 == 2 ? "span" : "div", classes: i % 3 == 0 ? "r q" : "r"));
        var rows = parent.Children.Cast<El>().ToArray();
        var order = Enumerable.Range(0, rows.Length).ToArray();
        var rng = new Random(4127);
        for (int pass = 0; pass < 3; pass++)
        {
            rows[90].SetClasses(pass % 2 == 0 ? "r z" : "r");
            rows[121].SetClasses(pass % 2 == 0 ? "r q" : "r z");
            rng.Shuffle(order);
            using var batch = engine.BeginRecalcBatch();
            var style = engine.Resolve(parent, null);
            foreach (int i in order)
            {
                bool match = SelectorMatcher.Matches(parsed, rows[i]);
                var s = engine.Resolve(rows[i], style);
                Assert.Equal(Color.Parse(match ? "#abc" : "#123"), s.ResolveColor(s.Color));
            }
        }
    }

    [Theory]
    [InlineData(".r:nth-child(odd of .eligible)", false)]
    [InlineData(".r:nth-last-child(odd of .eligible)", true)]
    [InlineData(".r:nth-of-type(odd)", false)]
    [InlineData(".r:nth-last-of-type(odd)", true)]
    public void Shuffled_wide_rows_stop_at_verified_ranks(string selector, bool fromEnd)
    {
        var rows = CreateRows(8192, out var root);
        var engine = CascadeTestHelper.Engine("* {color:#123} " + selector + " {color:#abc}");
        var order = Enumerable.Range(0, rows.Length).ToArray();
        new Random(61).Shuffle(order);
        using var batch = engine.BeginRecalcBatch();
        var parent = engine.Resolve(root, null);
        foreach (int i in order)
        {
            var s = engine.Resolve(rows[i], parent);
            int rank = fromEnd ? rows.Length - i : i + 1;
            Assert.Equal(Color.Parse(rank % 2 != 0 ? "#abc" : "#123"), s.ResolveColor(s.Color));
        }
        Assert.InRange(rows.Sum(r => r.Reads), 1, 20 * rows.Length);
    }

    [Fact]
    public void Two_sparse_forward_requests_do_not_scan_the_whole_tree()
    {
        var rows = CreateRows(4096, out var root);
        var engine = CascadeTestHelper.Engine(".r:nth-child(odd of .eligible){color:#abc}");
        using var batch = engine.BeginRecalcBatch();
        var parent = engine.Resolve(root, null);
        foreach (int i in new[] { 0, 64 })
        {
            var s = engine.Resolve(rows[i], parent);
            Assert.Equal(Color.Parse("#abc"), s.ResolveColor(s.Color));
        }
        Assert.InRange(rows.Sum(r => r.Reads), 64, 90);
    }

    [Fact]
    public void Negative_suffix_does_not_rule_out_other_branches_before_it()
    {
        var rows = CreateRows(12, out _);
        var cache = new HasMatchCache { BatchActive = true };
        var parsed = SelectorParser.Parse(".r:has(~ .absent, ~ .none, ~ .middle)")![0];
        foreach (int index in new[] { 9, 3, 7, 2, 6, 5 })
            Assert.Equal(index < 6, SelectorMatcher.Matches(parsed, rows[index], PseudoElementKind.None, cache));
    }

    [Theory]
    [InlineData(6, 3, 10)]
    [InlineData(8192, 123, HasMatchCache.MaxVisitsPerResolve)]
    public void Matching_first_branch_cannot_be_starved_by_later_alternatives(int count, int branches, int budget)
    {
        var rows = CreateRows(count, out _);
        string extra = string.Concat(Enumerable.Range(1, branches - 1).Select(i => ", ~ .absent" + i));
        var parsed = SelectorParser.Parse(".r:has(~ .end" + extra + ")")![0];
        var cache = new HasMatchCache(budget, HasMatchCache.MaxVisitsPerBatch) { BatchActive = true };
        bool hit = SelectorMatcher.Matches(parsed, rows[0], PseudoElementKind.None, cache);
        Assert.Equal(0, cache.BudgetExceededCount);
        Assert.True(hit);
    }

    [Theory]
    [InlineData(".r:has(~ .end, ~ .missing)", 6, true)]
    [InlineData(".r:has(~ .missing)", 3, false)]
    public void A_cached_last_row_does_not_exhaust_the_next_reverse_search(string selector, int budget, bool expected)
    {
        var rows = CreateRows(8, out _);
        var cache = new HasMatchCache(budget, 100) { BatchActive = true };
        var parsed = SelectorParser.Parse(selector)![0];
        Assert.False(SelectorMatcher.Matches(parsed, rows[7], PseudoElementKind.None, cache));
        cache.ResetBudget();
        bool hit = SelectorMatcher.Matches(parsed, rows[4], PseudoElementKind.None, cache);
        Assert.Equal(0, cache.BudgetExceededCount);
        Assert.Equal(expected, hit);
    }

    [Fact]
    public void Scope_independent_arguments_still_share_their_cached_result()
    {
        var rows = CreateRows(8, out var root);
        var cache = new HasMatchCache(14, 14) { BatchActive = true };
        var selector = SelectorParser.Parse(".r:has(~ .end)")![0];
        Assert.True(SelectorMatcher.Matches(selector, rows[0], PseudoElementKind.None, cache, root));
        Assert.Equal(1, cache.Count);
        Assert.True(SelectorMatcher.Matches(selector, rows[0], PseudoElementKind.None, cache, rows[0]));
        Assert.Equal(0, cache.BudgetExceededCount);
    }

    [Theory]
    [InlineData(8, 6, 4, 1, 3)]
    [InlineData(16000, 15998, 7834, 122, HasMatchCache.MaxVisitsPerResolve)]
    [InlineData(18000, 8999, 9999, 125, HasMatchCache.MaxVisitsPerResolve)]
    [InlineData(18000, 8998, 9999, 125, HasMatchCache.MaxVisitsPerResolve)]
    [InlineData(18000, 8000, 9999, 125, HasMatchCache.MaxVisitsPerResolve)]
    public void A_short_previous_suffix_does_not_exhaust_a_negative_search(int count, int prior, int index, int branches, int budget)
    {
        var rows = CreateRows(count, out _);
        string extra = string.Concat(Enumerable.Range(1, branches - 1).Select(i => ", ~ .absent" + i));
        var marker = prior < count / 2 ? ".middle" : ".absent";
        var parsed = SelectorParser.Parse(".r:not(:has(~ " + marker + extra + "))")![0];
        var cache = new HasMatchCache(budget, HasMatchCache.MaxVisitsPerBatch) { BatchActive = true };
        Assert.Equal(prior >= count / 2, SelectorMatcher.Matches(parsed, rows[prior], PseudoElementKind.None, cache));
        cache.ResetBudget();
        bool hit = SelectorMatcher.Matches(parsed, rows[index], PseudoElementKind.None, cache);
        Assert.Equal(0, cache.BudgetExceededCount);
        Assert.True(hit);
    }

    [Theory]
    [InlineData(".r:has(~ .missing, ~ .none, ~ .end)")]
    [InlineData(".r:not(:has(~ .missing, ~ .none, ~ .absent))")]
    public void Sparse_queries_reuse_verified_suffixes_across_all_branches(string selector)
    {
        var rows = CreateRows(8192, out _);
        var parsed = SelectorParser.Parse(selector)![0];
        var cache = new HasMatchCache { BatchActive = true };
        for (int i = 0; i < rows.Length - 1; i += 2)
        {
            cache.ResetBudget();
            Assert.True(SelectorMatcher.Matches(parsed, rows[i], PseudoElementKind.None, cache));
        }
        Assert.Equal(0, cache.BudgetExceededCount);
        Assert.InRange(rows.Sum(r => r.Reads), 1, 16 * rows.Length);
    }

    [Fact]
    public void Interrupted_suffixes_do_not_publish_partial_matches()
    {
        var rows = CreateRows(64, out _);
        var selector = SelectorParser.Parse(".r:has(~ .end)")![0];
        var cache = new HasMatchCache(20, 512) { BatchActive = true };
        Assert.True(SelectorMatcher.Matches(selector, rows[45], PseudoElementKind.None, cache));
        foreach (int index in new[] { 0, 16 })
        {
            cache.ResetBudget();
            Assert.False(SelectorMatcher.Matches(selector, rows[index], PseudoElementKind.None, cache));
            Assert.Equal(1, cache.Count);
        }
        Assert.Equal(2, cache.BudgetExceededCount);
        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Sparse_suffix_checkpoints_are_bounded_across_parents()
    {
        var selector = SelectorParser.Parse(".r:has(~ .end)")![0];
        var cache = new HasMatchCache { BatchActive = true };
        for (int i = 0; i < 6; i++)
        {
            var rows = CreateRows(8192, out _);
            cache.ResetBudget();
            Assert.True(SelectorMatcher.Matches(selector, rows[0], PseudoElementKind.None, cache));
            cache.ResetBudget();
            Assert.True(SelectorMatcher.Matches(selector, rows[2], PseudoElementKind.None, cache));
        }
        Assert.InRange(cache.Count, 12, 12 + 4096);
        Assert.Equal(0, cache.BudgetExceededCount);
    }

    [Theory]
    [InlineData(".r:has(~ .missing, ~ .end)", false)]
    [InlineData(".r:not(:has(~ .absent))", true)]
    public void Interleaved_suffixes_keep_their_budget_when_the_history_fills(string selector, bool includeLast)
    {
        const int count = 2048;
        var parents = Enumerable.Range(0, 33).Select(i => CreateRows(count, out _)).ToArray();
        var parsed = SelectorParser.Parse(selector)![0];
        var cache = new HasMatchCache { BatchActive = true };
        for (int i = 0; i < count; i++)
            foreach (var rows in parents)
            {
                cache.ResetBudget();
                bool expected = i < count - 1 || includeLast;
                Assert.Equal(expected, SelectorMatcher.Matches(parsed, rows[i], PseudoElementKind.None, cache));
            }
        Assert.Equal(0, cache.BudgetExceededCount);
        Assert.InRange(parents.Sum(rows => rows.Sum(r => r.Reads)), 1, 3 * count * parents.Length);
    }
}
