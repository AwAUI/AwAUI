using AwAUI.Css.Cascade;

namespace AwAUI.Css.UnitTests.Cascade;

/// <summary>
/// 自定义属性映射的共用（VariableResolver.BuildMap）：同一父映射上内容相同的映射只有一个实例，同一组声明直接沿用结果；
/// 声明了自定义属性的元素按自己的映射缓存 var() 替换结果。共用与缓存都不能让不同元素的结果互相串用。
/// </summary>
public class CustomPropertySharingTests
{
    [Fact]
    public void Siblings_with_the_same_declarations_share_one_map_and_recomputation_keeps_it()
    {
        const string css = """
            .card { --tw-shadow: 0 1px 3px var(--tone, #0001); --pad: 4px; padding: var(--pad); box-shadow: var(--tw-shadow); }
            """;
        var engine = CascadeTestHelper.Engine(css);
        var root = new El("div").Add(new El("div", classes: "card"), new El("div", classes: "card"), new El("div", classes: "card"));
        var first = CascadeTestHelper.ResolveTree(engine, root);
        var map = first[root.Children[0]].CustomProperties;
        Assert.NotSame(first[root].CustomProperties, map);
        foreach (var c in root.Children) Assert.Same(map, first[c].CustomProperties);

        // 重算：含 var() 的值每次替换得到新实例，内容相同仍得到同一个映射
        var second = CascadeTestHelper.ResolveTree(engine, root);
        foreach (var c in root.Children)
        {
            Assert.Same(map, second[c].CustomProperties);
            Assert.Equal("4px", second[c].GetPropertyValueText("padding-left"));
        }
    }

    [Fact]
    public void Same_declarations_under_different_parents_resolve_against_each_parent()
    {
        const string css = """
            .a { --base: 1px; }
            .b { --base: 3px; }
            .k { --x: calc(var(--base) * 2); width: var(--x); height: calc(var(--x) + 1px); }
            """;
        var engine = CascadeTestHelper.Engine(css);
        var ka = new El("div", classes: "k");
        var kb = new El("div", classes: "k");
        var ka2 = new El("div", classes: "k");
        var root = new El("div").Add(new El("div", classes: "a").Add(ka, ka2), new El("div", classes: "b").Add(kb));
        var map = CascadeTestHelper.ResolveTree(engine, root);
        Assert.Equal("2px", map[ka].GetPropertyValueText("width"));
        Assert.Equal("3px", map[ka].GetPropertyValueText("height"));
        Assert.Equal("6px", map[kb].GetPropertyValueText("width"));
        Assert.Equal("7px", map[kb].GetPropertyValueText("height"));
        Assert.Same(map[ka].CustomProperties, map[ka2].CustomProperties);
        Assert.NotSame(map[ka].CustomProperties, map[kb].CustomProperties);
    }

    [Fact]
    public void Siblings_declaring_different_values_get_their_own_results()
    {
        const string css = """
            .k { width: var(--w); font-size: var(--fs); line-height: var(--lh, normal); margin: var(--w) 0; }
            .one { --w: 10px; --fs: 12px; --lh: 2; }
            .two { --w: 20px; --fs: 18px; }
            """;
        var engine = CascadeTestHelper.Engine(css);
        var one = new El("div", classes: "k one");
        var two = new El("div", classes: "k two");
        var oneAgain = new El("div", classes: "k one");
        var root = new El("div").Add(one, two, oneAgain);
        for (int pass = 0; pass < 2; pass++)
        {
            var map = CascadeTestHelper.ResolveTree(engine, root);
            foreach (var (el, w, fs) in new[] { (one, "10px", "12px"), (two, "20px", "18px"), (oneAgain, "10px", "12px") })
            {
                Assert.Equal(w, map[el].GetPropertyValueText("width"));
                Assert.Equal(w, map[el].GetPropertyValueText("margin-top"));
                Assert.Equal(fs, map[el].GetPropertyValueText("font-size"));
            }
            Assert.Equal("2", map[one].GetPropertyValueText("line-height"));
            Assert.Equal("normal", map[two].GetPropertyValueText("line-height"));
            Assert.Same(map[one].CustomProperties, map[oneAgain].CustomProperties);
        }
    }

    [Fact]
    public void Typed_registered_lengths_follow_each_elements_font_size()
    {
        const string css = """
            @property --len { syntax: '<length>'; inherits: false; initial-value: 0px; }
            .k { --len: 2em; width: var(--len); }
            .small { font-size: 10px; }
            .big { font-size: 20px; }
            """;
        var engine = CascadeTestHelper.Engine(css);
        var small = new El("div", classes: "k small");
        var big = new El("div", classes: "k big");
        var root = new El("div").Add(small, big);
        var map = CascadeTestHelper.ResolveTree(engine, root);
        Assert.Equal("20px", map[small].GetPropertyValueText("width"));
        Assert.Equal("40px", map[big].GetPropertyValueText("width"));
        Assert.Equal("20px", map[small].GetCustomPropertyText("--len"));
        Assert.Equal("40px", map[big].GetCustomPropertyText("--len"));
    }

    [Fact]
    public void Non_inherited_registered_properties_reset_in_children_of_shared_maps()
    {
        const string css = """
            @property --flag { syntax: '*'; inherits: false; initial-value: off; }
            .p { --flag: on; }
            """;
        var engine = CascadeTestHelper.Engine(css);
        var c1 = new El("span");
        var c2 = new El("span");
        var p1 = new El("div", classes: "p").Add(c1);
        var p2 = new El("div", classes: "p").Add(c2);
        var map = CascadeTestHelper.ResolveTree(engine, new El("div").Add(p1, p2));
        Assert.Same(map[p1].CustomProperties, map[p2].CustomProperties);
        Assert.Equal("on", map[p1].GetCustomPropertyText("--flag"));
        Assert.Equal("off", map[c1].GetCustomPropertyText("--flag"));
        Assert.Equal("off", map[c2].GetCustomPropertyText("--flag"));
    }

    [Fact]
    public void Value_equivalence_is_structural_but_not_for_urls_or_different_tokens()
    {
        // Custom 返回计算值（var() 已替换），所以这里用普通函数比较结构
        var a = Custom("0 1px f(x, [red])");
        Assert.True(CustomPropertyMap.SameValue(a, Custom("0 1px f(x, [red])")));
        Assert.False(CustomPropertyMap.SameValue(a, Custom("0 2px f(x, [red])")));
        Assert.False(CustomPropertyMap.SameValue(a, Custom("0 1px f(y, [red])")));
        Assert.False(CustomPropertyMap.SameValue(a, Custom("0 1px g(x, [red])")));
        Assert.False(CustomPropertyMap.SameValue(a, Custom("0 1px f(x, (red))")));
        Assert.False(CustomPropertyMap.SameValue(Custom("1px"), Custom("1em")));
        Assert.False(CustomPropertyMap.SameValue(Custom("url(a.png)"), Custom("url(a.png)")));
        Assert.False(CustomPropertyMap.SameValue(Custom("url('a.png')"), Custom("url('a.png')")));
        var u = Custom("url(a.png)");
        Assert.True(CustomPropertyMap.SameValue(u, u));
        Assert.False(CustomPropertyMap.SameValue(a, null));
    }

    static AwAUI.Css.Values.CustomPropertyValue Custom(string text)
    {
        var sheet = StyleSheet.Parse($"a {{ --v: {text}; }}");
        var engine = new StyleEngine();
        engine.AddStyleSheet(sheet);
        var style = engine.Resolve(new El("a"), null);
        Assert.True(style.CustomProperties.TryGetValue("--v", out var v));
        return v;
    }
}
