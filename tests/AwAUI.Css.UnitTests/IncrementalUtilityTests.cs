namespace AwAUI.Css.UnitTests;

public class IncrementalUtilityTests
{
    const string Prefix = "@layer theme,base,utilities;\r\n@layer base{.base{color:red}}\r\n";
    const string Head = "@layer utilities {\n";
    const string Tail = "}\n@layer theme{:root{--a:2px}}@keyframes k{to{opacity:0}}";

    static void Compare(string text, StyleSheet incremental)
    {
        var full = StyleSheet.Parse(text);
        Assert.Equal(full.Diagnostics.Select(d => (d.Code, d.Severity, d.Range, d.Message)),
            incremental.Diagnostics.Select(d => (d.Code, d.Severity, d.Range, d.Message)));
        var expected = full.EnumerateRules().ToArray();
        var actual = incremental.EnumerateRules().ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].GetType(), actual[i].GetType());
            Assert.Equal(expected[i].Range, actual[i].Range);
            foreach (var child in actual[i].ChildRules) Assert.Same(actual[i], child.Parent);
            if (expected[i] is not CssStyleRule style) continue;
            var other = Assert.IsType<CssStyleRule>(actual[i]);
            Assert.Equal(style.SelectorText, other.SelectorText);
            Assert.Equal(style.PreludeRange, other.PreludeRange);
            Assert.Equal(style.Selectors.Selectors.Select(s => s.Range), other.Selectors.Selectors.Select(s => s.Range));
            Assert.Equal(style.Declarations.Select(d => (d.Name, d.ValueText, d.Important, d.Range, d.NameRange, d.ValueRange)),
                other.Declarations.Select(d => (d.Name, d.ValueText, d.Important, d.Range, d.NameRange, d.ValueRange)));
        }
    }

    [Fact]
    public void Layer_leaves_share_unchanged_data_but_keep_distinct_parents_and_absolute_ranges()
    {
        const string first = ".w-2{width:2px}";
        const string last = ".foo\\:bar { color:var(--a); }";
        var previous = StyleSheet.Parse(Prefix + Head + first + last + Tail);
        previous.PreparseDeclarations();
        var parent = Assert.IsType<CssLayerBlockRule>(previous.Rules[2]);
        var oldFirst = Assert.IsType<CssStyleRule>(parent.Rules[0]);
        var oldLast = Assert.IsType<CssStyleRule>(parent.Rules[1]);
        string text = Prefix + Head + first + "\r\n@media (hover:hover){.a:hover{opacity:1}}\n" + last + Tail;
        var updated = StyleSheet.ParseIncremental(text, null, previous, Prefix.Length);
        Compare(text, updated);
        var layer = Assert.IsType<CssLayerBlockRule>(updated.Rules[2]);
        var added = Assert.IsType<CssStyleRule>(layer.Rules[0]);
        Assert.NotSame(oldFirst, added);
        Assert.Same(oldFirst.Selectors, added.Selectors);
        Assert.NotNull(oldFirst.CachedBlock);
        Assert.Same(oldFirst.CachedBlock, added.CachedBlock);
        Assert.Same(parent, oldFirst.Parent);
        Assert.Same(parent, oldLast.Parent);
        var moved = Assert.IsType<CssStyleRule>(layer.Rules[2]);
        Assert.NotEqual(oldLast.Range, moved.Range);
        Assert.Same(oldLast.Selectors[0].Subject, moved.Selectors[0].Subject);
        Assert.Equal(text.IndexOf("var(--a)", StringComparison.Ordinal), moved.Declarations[0].Value[0].Range.Start.Offset);
    }

    [Fact]
    public void Mixed_edits_match_full_parse_including_diagnostics_and_old_tree_parent_links()
    {
        string[] parts = [".x{margin:1px}", ".x{margin:2px}", ".m-2 { --X: var(--a); }", ".é{color:blue!important}",
            ".foo\\:bar{padding:1px}", "@media (min-width:800px){.x{display:flex}}", ".a:is(.b,.c){padding:2px}",
            ".b{ & > .x { display:block } }", ".c/**/{padding:4px}", "\r\n", "/* a */", "@supports(display:flex){.a{color:blue}}",
            ".d, .e { display:grid }", "\n", ".broken{color:;bad}", ".bad[ {x:y}"];
        var random = new Random(37);
        var rules = parts.Take(9).ToList();
        var old = StyleSheet.Parse(Prefix + Head + string.Concat(rules) + Tail);
        for (int i = 0; i < 300; i++)
        {
            if (rules.Count > 2 && random.Next(2) == 0) rules.RemoveAt(random.Next(rules.Count));
            else rules.Insert(random.Next(rules.Count + 1), parts[random.Next(parts.Length)]);
            string text = Prefix + Head + string.Concat(rules) + Tail;
            var next = StyleSheet.ParseIncremental(text, "test", old, Prefix.Length);
            Compare(text, next);
            foreach (var p in old.EnumerateRules())
                foreach (var child in p.ChildRules) Assert.Same(p, child.Parent);
            old = next;
        }
    }
}
