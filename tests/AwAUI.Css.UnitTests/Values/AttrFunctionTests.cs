using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Cascade.CascadeTestHelper;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary><c>attr()</c> 用于 content 之外的属性（CSS Values 5 §7.7）：类型、回退、自定义属性、attr-taint 与缓存。</summary>
public class AttrFunctionTests
{
    static ComputedStyle Style(string css, El el, ComputedStyle? parent = null)
    {
        var engine = Engine(css);
        return engine.Resolve(el, parent);
    }

    static string Value(string decl, string? attr, string property)
    {
        var el = new El("div");
        if (attr is not null) el.Attr("data-v", attr);
        return Style($"div {{ {decl} }}", el).Text(property);
    }

    [Theory]
    [InlineData("width: attr(data-v px)", "12", "width", "12px")]
    [InlineData("width: attr(data-v px)", " 3.5 ", "width", "3.5px")]
    [InlineData("width: attr(data-v px)", "12px", "width", "auto")]            // 单位类型要求纯数字：不符合 → 无回退 → 无效（unset）
    [InlineData("width: attr(data-v px, 7px)", "abc", "width", "7px")]
    [InlineData("width: attr(data-v px, 7px)", null, "width", "7px")]
    [InlineData("width: attr(data-v em)", "2", "width", "32px")]
    [InlineData("width: attr(data-v %)", "40", "width", "40%")]
    [InlineData("width: attr(data-v type(<length>))", "3em", "width", "48px")]
    [InlineData("width: attr(data-v type(<length> | auto))", "auto", "width", "auto")]
    [InlineData("width: attr(data-v type(<length>), 1px)", "red", "width", "1px")]
    [InlineData("width: calc(attr(data-v number) * 2px)", "4", "width", "8px")]
    [InlineData("opacity: attr(data-v number)", "0.25", "opacity", "0.25")]
    [InlineData("opacity: attr(data-v type(<percentage>))", "50%", "opacity", "0.5")]
    [InlineData("color: attr(data-v type(<color>))", "#00ff00", "color", "rgb(0, 255, 0)")]
    [InlineData("color: attr(data-v color, red)", "notacolor", "color", "rgb(255, 0, 0)")]
    [InlineData("z-index: attr(data-v integer)", "3", "z-index", "3")]
    [InlineData("rotate: attr(data-v deg)", "45", "rotate", "45deg")]
    [InlineData("font-family: attr(data-v)", "My Font", "font-family", "\"My Font\"")]
    [InlineData("font-family: attr(data-v raw-string)", "x", "font-family", "\"x\"")]
    [InlineData("width: var(--nope, attr(data-v px))", "9", "width", "9px")]
    [InlineData("width: attr(data-v type(*))", "5px", "width", "5px")]
    [InlineData("width: attr(data-v type(<length>))", "var(--x)", "width", "auto")]   // 属性值中的替换函数不再替换
    public void Typed_substitution(string decl, string? attr, string property, string expected)
        => Assert.Equal(expected, Value(decl, attr, property));

    [Theory]
    [InlineData("width", "attr()")]
    [InlineData("width", "attr(1px)")]
    [InlineData("width", "attr(data-v foo)")]
    [InlineData("width", "attr(data-v px px)")]
    [InlineData("width", "attr(data-v type(<nope>))")]
    [InlineData("background-image", "attr(data-v type(<url>))")]
    [InlineData("background-image", "attr(data-v type(<image>))")]
    [InlineData("width", "attr(ns|data-v)")]
    public void Invalid_attr_syntax_is_rejected_at_parse_time(string property, string value) => Assert.False(IsValid(property, value), value);

    [Theory]
    [InlineData("width", "attr(data-v px)")]
    [InlineData("color", "attr(data-v type(<color> | currentcolor), red)")]
    [InlineData("margin", "attr(data-a px) attr(data-b px)")]
    [InlineData("--x", "attr(data-v)")]
    public void Valid_attr_syntax(string property, string value) => Assert.True(IsValid(property, value), value);

    [Fact]
    public void Missing_untyped_attribute_without_fallback_is_an_empty_string()
    {
        var el = new El("div");
        var s = Style("div { --s: attr(data-missing); content: attr(data-missing) 'x' }", el);
        Assert.Equal("\"\"", s.GetCustomPropertyText("--s"));
    }

    [Fact]
    public void Custom_properties_capture_the_attribute_and_inherit_it()
    {
        var engine = Engine(".c { --w: attr(data-w px) } .c > p { width: var(--w) }");
        var a = new El("div", classes: "c").Attr("data-w", "10");
        var b = new El("div", classes: "c").Attr("data-w", "20");
        var pa = new El("p");
        var pb = new El("p");
        a.Add(pa);
        b.Add(pb);
        var root = new El("div").Add(a, b);
        var map = ResolveTree(engine, root);
        Assert.Equal("10px", map[pa].Text("width"));
        Assert.Equal("20px", map[pb].Text("width"));
        Assert.NotSame(map[a].CustomProperties, map[b].CustomProperties);
    }

    [Fact]
    public void Elements_reading_attributes_are_not_shared_through_the_matched_cache()
    {
        var engine = Engine(".row { width: attr(data-w px, 1px); padding-left: 2px }");
        var root = new El("div");
        for (int i = 0; i < 6; i++) root.Add(new El("div", classes: "row").Attr("data-w", (i * 10).ToString()));
        var map = ResolveTree(engine, root);
        for (int i = 0; i < 6; i++) Assert.Equal($"{i * 10}px", map[root[i]].Text("width"));
        Assert.Equal(0, engine.MatchedCacheHits);

        // 属性变化后重算：结果跟随属性（不来自任何缓存）
        root[2].Attr("data-w", "99");
        var rs = map[root];
        Assert.Equal("99px", engine.Resolve(root[2], rs).Text("width"));
    }

    [Fact]
    public void Substitution_results_are_not_cached_across_elements()
    {
        // 同一声明、同一父映射：var() 替换结果缓存不能把一个元素的 attr() 结果给另一个元素
        var engine = Engine("p { margin-left: attr(data-m px); margin-right: calc(var(--k, 0px) + attr(data-m px)) }");
        var root = new El("div");
        var p1 = new El("p").Attr("data-m", "1");
        var p2 = new El("p").Attr("data-m", "2");
        root.Add(p1, p2);
        var map = ResolveTree(engine, root);
        Assert.Equal("1px", map[p1].Text("margin-left"));
        Assert.Equal("2px", map[p2].Text("margin-left"));
        Assert.Equal("2px", map[p2].Text("margin-right"));
    }

    [Fact]
    public void Pseudo_elements_read_the_originating_element()
    {
        var engine = Engine("p::before { content: attr(data-x); width: attr(data-w px) }");
        var p = new El("p").Attr("data-x", "hi").Attr("data-w", "5");
        var ps = engine.Resolve(p, engine.Resolve(new El("div").Add(p), null));
        var before = engine.Resolve(p, ps, PseudoElementKind.Before, null);
        Assert.Equal("5px", before.Text("width"));
        Assert.Equal("\"hi\"", before.Text("content"));
    }

    [Fact]
    public void Attr_results_cannot_become_urls()
    {
        var el = new El("div").Attr("data-src", "a.png");
        Assert.Equal("none", Style("div { background-image: image-set(attr(data-src) 1x) }", el).Text("background-image"));
        var viaVar = Style("div { --u: attr(data-src); background-image: image-set(var(--u) 1x) }", el);
        Assert.Equal("none", viaVar.Text("background-image"));
        Assert.Equal("\"a.png\"", viaVar.GetCustomPropertyText("--u"));
        // 不经由 attr() 的同样写法有效（对照）
        Assert.NotEqual("none", Style("div { --u: 'a.png'; background-image: image-set(var(--u) 1x) }", el).Text("background-image"));
    }

    [Fact]
    public void Legacy_content_attr_keeps_its_direct_path()
    {
        var engine = Engine("p { content: attr(data-x) ' ' attr(data-y, 'fb') }");
        var p = new El("p").Attr("data-x", "a");
        var s = engine.Resolve(p, null);
        Assert.Equal("\"a\" \" \" \"fb\"", s.Text("content"));
        // 带类型的 attr() 在 content 中按替换函数处理
        var typed = Engine("p { content: attr(data-x type(<string>), 'none') }").Resolve(new El("p").Attr("data-x", "\"q\""), null);
        Assert.Equal("\"q\"", typed.Text("content"));
    }

    [Fact]
    public void Specified_value_text_is_preserved_for_devtools()
    {
        var engine = Engine("p { width: attr(data-w px, 3px) }");
        var record = new StyleMatchRecord();
        engine.Resolve(new El("p").Attr("data-w", "4"), null, record);
        var d = Assert.Single(record.Decls, x => x.PropertyName == "width");
        Assert.Equal("attr(data-w px, 3px)", d.Declaration.ValueText);
        Assert.Equal(DeclarationStatus.Active, d.Status);
    }
}
