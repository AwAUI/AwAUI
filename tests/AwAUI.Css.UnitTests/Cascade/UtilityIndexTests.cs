using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Cascade;

public class UtilityIndexTests
{
    const string Name = "tailwind:app.css";
    const string Prefix = "@layer base,utilities;@layer base{.a{color:gray}}";
    const string Tail = "@media (min-width:500px){.a,.b{height:20px}}.b{@media(min-width:400px){width:3px}}}"
        + "@property --n{syntax:'*';inherits:false;initial-value:5px}@keyframes spin{to{opacity:0}}";
    static string Sheet(string body) => Prefix + "@layer utilities{" + body + Tail;

    sealed class StableElement(params string[] classes) : StyleElement
    {
        public override string Tag => "div";
        public override string? Id => null;
        public override IReadOnlyList<string> Classes => classes;
        public override bool HasStableClasses => true;
        public override string? GetAttribute(string name) => null;
        public override StyleElement? Parent => null;
        public override StyleElement? PreviousSibling => null;
        public override StyleElement? NextSibling => null;
        public override PseudoStates States => default;
        public override bool IsEmpty => true;
    }

    [Fact]
    public void Mixed_splices_match_full_rebuild_with_stable_class_arrays_media_and_debug_ranges()
    {
        const string first = "@layer utilities{.a{color:blue}.b:has(.x){color:green}}";
        const string last = ".a{padding-top:2px}";
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(first));
        var list = new List<string> { ".a{color:orange}", ".c{margin:4px}" };
        var old = StyleSheet.Parse(Sheet(string.Concat(list)), Name);
        var handle = engine.AddStyleSheet(old);
        var following = engine.AddStyleSheet(StyleSheet.Parse(last));
        var el = new StableElement("a", "b", "w-[7px]", "very-long-class-name", "c");
        engine.Resolve(el, null);
        var rand = new Random(9403);
        string[] pieces = [".a{color:blue}", ".a{color:red!important}", ".c{padding-left:12px}",
            ".b{width:7px}", ".very-long-class-name{color:purple}", ".w-\\[7px\\]{width:var(--n)}"];
        for (int step = 0; step < 240; step++)
        {
            if (list.Count > 0 && rand.Next(2) == 1) list.RemoveAt(rand.Next(list.Count));
            else list.Insert(rand.Next(list.Count + 1), pieces[rand.Next(pieces.Length)]);
            string text = Sheet(string.Concat(list));
            old = StyleSheet.ParseIncremental(text, Name, old, Prefix.Length);
            handle = engine.ReplaceStyleSheet(handle, old)!;
            var full = new StyleEngine();
            full.AddStyleSheet(StyleSheet.Parse(first));
            full.AddStyleSheet(StyleSheet.Parse(text, Name));
            full.AddStyleSheet(StyleSheet.Parse(last));
            engine.Environment.Media.Width = full.Environment.Media.Width = step % 2 == 0 ? 800 : 300;
            engine.EnvironmentChanged();
            var a = new StyleMatchRecord();
            var b = new StyleMatchRecord();
            var result = engine.Resolve(el, null, a);
            var expected = full.Resolve(el, null, b);
            foreach (var prop in new[] { "color", "padding-left", "padding-top", "width", "height" })
                Assert.Equal(expected.GetPropertyValueText(prop), result.GetPropertyValueText(prop));
            Assert.Equal(b.MatchedRules.Select(x => (x.SourceOrder, x.SelectorText, x.SourceRange, x.MatchedSelector?.Range)),
                a.MatchedRules.Select(x => (x.SourceOrder, x.SelectorText, x.SourceRange, x.MatchedSelector?.Range)));
            Assert.All(a.MatchedRules.Where(x => x.StyleSheet?.Sheet.SourceName == Name), x => Assert.Same(handle, x.StyleSheet));
            Assert.NotNull(engine.FindKeyframes("spin"));
            Assert.Equal(1, engine.Registry.Count);
            Assert.Equal(1, engine.IndexBuilds);
        }
        // 前表槽位变化后，后表的普通声明重绑仍应命中。
        engine.ReplaceStyleSheet(following, StyleSheet.Parse(".a{padding-top:8px}"));
        Assert.Equal("8px", engine.Resolve(el, null).GetPropertyValueText("padding-top"));
        Assert.Equal(1, engine.IndexBuilds);
    }

    [Fact]
    public void Empty_layer_and_colliding_class_buckets_can_be_reused_after_removal()
    {
        var e = new StyleEngine();
        static StyleSheet Css(string body) => StyleSheet.Parse("@layer utilities{" + body + "}", Name);
        var handle = e.AddStyleSheet(Css(""));
        _ = e.HasContainerQueries;
        // 从无桶的表开始，覆盖首次建桶与 overflow 新键。
        string many = string.Concat(Enumerable.Range(0, 20).Select(i => $".a{i:D2}xyzab{{color:red}}"));
        handle = e.ReplaceStyleSheet(handle, Css(many))!;
        var node = new StableElement("a18xyzab", "z");
        Assert.Equal("rgb(255, 0, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
        handle = e.ReplaceStyleSheet(handle, Css(".z{color:green}"))!;
        Assert.Equal("rgb(0, 128, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
        handle = e.ReplaceStyleSheet(handle, Css(many))!;
        Assert.Equal("rgb(255, 0, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
        Assert.Equal(1, e.IndexBuilds);
    }

    [Fact]
    public void Filtered_layers_with_identical_source_text_use_their_actual_children()
    {
        var source = StyleSheet.Parse("@layer base{.a{color:red}.b{color:green}}@layer utilities{.c{width:3px}.d{width:7px}}", Name);
        StyleSheet Filter(string library)
        {
            var seen = new HashSet<StyleSheet.LayeredRuleSignature>();
            StyleSheet.CollectUnconditionalLayeredRules(StyleSheet.Parse(library), seen);
            return StyleSheet.DeduplicateUnconditionalLayeredRules(source, seen);
        }
        var e = new StyleEngine();
        var handle = e.AddStyleSheet(Filter("@layer base{.b{color:green}}"));
        var node = new StableElement("a", "b", "c", "d");
        Assert.Equal("rgb(255, 0, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
        handle = e.ReplaceStyleSheet(handle, Filter("@layer base{.a{color:red}}"))!;
        Assert.Equal("rgb(0, 128, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
        Assert.Equal(2, e.IndexBuilds);
        handle = e.ReplaceStyleSheet(handle, Filter("@layer base{.a{color:red}}@layer utilities{.d{width:7px}}"))!;
        Assert.Equal("3px", e.Resolve(node, null).GetPropertyValueText("width"));
        Assert.Equal(2, e.IndexBuilds);
        e.ReplaceStyleSheet(handle, Filter("@layer base{.a{color:red}}"));
        Assert.Equal("7px", e.Resolve(node, null).GetPropertyValueText("width"));
        Assert.Equal(2, e.IndexBuilds);
    }

    [Fact]
    public void Frozen_probe_chains_survive_deletion_of_the_first_key_and_subsequent_reinsertion()
    {
        var e = new StyleEngine();
        var rules = Enumerable.Range(0, 18).Select(i => $".a{i:D2}xyzab{{width:{i + 1}px}}").ToArray();
        var handle = e.AddStyleSheet(StyleSheet.Parse(Sheet(string.Concat(rules)), Name));
        var node = new StableElement("a00xyzab", "a05xyzab", "a17xyzab");
        Assert.Equal("18px", e.Resolve(node, null).GetPropertyValueText("width"));
        for (int n = 1; n <= 18; n++)
        {
            handle = e.ReplaceStyleSheet(handle, StyleSheet.Parse(Sheet(string.Concat(rules.Skip(n))), Name))!;
            Assert.Equal(n == 18 ? "auto" : "18px", e.Resolve(node, null).GetPropertyValueText("width"));
        }
        e.ReplaceStyleSheet(handle, StyleSheet.Parse(Sheet(string.Concat(rules)), Name));
        Assert.Equal("18px", e.Resolve(node, null).GetPropertyValueText("width"));
        Assert.Equal(1, e.IndexBuilds);
    }

    [Theory]
    [InlineData(".a:hover{color:red}")]
    [InlineData(".a::before{content:'a'}")]
    [InlineData(".a .x{color:red}")]
    [InlineData(".a{& .x{color:red}}")]
    [InlineData(".a{bogus:42}")]
    [InlineData("@media(min-width:1px){.a{color:red}}")]
    [InlineData("@layer nested{.a{color:red}}")]
    public void Nonlocal_or_unsupported_changes_rebuild(string body)
    {
        var e = new StyleEngine();
        var handle = e.AddStyleSheet(StyleSheet.Parse(Sheet(".a{width:20px}"), Name));
        _ = e.HasContainerQueries;
        e.ReplaceStyleSheet(handle, StyleSheet.Parse(Sheet(body), Name));
        _ = e.HasContainerQueries;
        Assert.Equal(2, e.IndexBuilds);
    }

    [Fact]
    public void Consecutive_unread_changes_and_new_global_rules_discard_pending_splices()
    {
        var e = new StyleEngine();
        var handle = e.AddStyleSheet(StyleSheet.Parse(Sheet(""), Name));
        _ = e.HasContainerQueries;
        handle = e.ReplaceStyleSheet(handle, StyleSheet.Parse(Sheet(".a{color:green}"), Name))!;
        handle = e.ReplaceStyleSheet(handle, StyleSheet.Parse(Sheet(".b{color:red}"), Name))!;
        Assert.Equal("rgb(255, 0, 0)", e.Resolve(new El("div", classes: "b"), null).GetPropertyValueText("color"));
        Assert.Equal(2, e.IndexBuilds);
        e.ReplaceStyleSheet(handle, StyleSheet.Parse(Sheet(".a{color:blue}") + "@keyframes test{to{opacity:1}}", Name));
        Assert.NotNull(e.FindKeyframes("test"));
        Assert.Equal(3, e.IndexBuilds);
    }
}
