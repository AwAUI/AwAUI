using AwAUI.Css.Cascade;

namespace AwAUI.Css.UnitTests.Cascade;

/// <summary>
/// <c>var()</c> 替换结果缓存（StyleEngine 按「声明, 属性, 来源映射」复用）：结果必须与不缓存时完全相同——
/// 来源映射变化、元素自己声明了自定义属性、简写占位值都要得到正确的值。
/// </summary>
public class SubstitutionCacheTests
{
    const string Css = """
        .p { --gap: 4px; --c: #ff0000; }
        .k { width: calc(var(--gap) * 2); color: var(--c); padding: var(--gap) calc(var(--gap) + 1px); }
        .own { --gap: 10px; }
        """;

    [Fact]
    public void Siblings_with_the_same_parent_map_resolve_identically()
    {
        var engine = CascadeTestHelper.Engine(Css);
        var root = new El("div", classes: "p").Add(new El("div", classes: "k"), new El("div", classes: "k"), new El("div", classes: "k"));
        var map = CascadeTestHelper.ResolveTree(engine, root);
        foreach (var c in root.Children)
        {
            Assert.Equal("8px", map[c].GetPropertyValueText("width"));
            Assert.Equal("rgb(255, 0, 0)", map[c].GetPropertyValueText("color"));
            Assert.Equal("4px", map[c].GetPropertyValueText("padding-top"));
            Assert.Equal("5px", map[c].GetPropertyValueText("padding-left"));
        }
    }

    [Fact]
    public void A_changed_parent_map_is_not_served_from_the_cache()
    {
        var engine = CascadeTestHelper.Engine(Css);
        var child = new El("div", classes: "k");
        var root = new El("div", classes: "p").Add(child);
        Assert.Equal("8px", CascadeTestHelper.ResolveTree(engine, root)[child].GetPropertyValueText("width"));

        root.Style("--gap: 6px; --c: #0000ff");
        var map = CascadeTestHelper.ResolveTree(engine, root);
        Assert.Equal("12px", map[child].GetPropertyValueText("width"));
        Assert.Equal("rgb(0, 0, 255)", map[child].GetPropertyValueText("color"));
        Assert.Equal("6px", map[child].GetPropertyValueText("padding-top"));
        Assert.Equal("7px", map[child].GetPropertyValueText("padding-left"));
    }

    [Fact]
    public void An_element_declaring_its_own_variables_does_not_reuse_its_siblings_results()
    {
        var engine = CascadeTestHelper.Engine(Css);
        var plain = new El("div", classes: "k");
        var own = new El("div", classes: "k own");
        var root = new El("div", classes: "p").Add(plain, own, new El("div", classes: "k"));
        var map = CascadeTestHelper.ResolveTree(engine, root);
        Assert.Equal("8px", map[plain].GetPropertyValueText("width"));
        Assert.Equal("20px", map[own].GetPropertyValueText("width"));
        Assert.Equal("10px", map[own].GetPropertyValueText("padding-top"));
        Assert.Equal("11px", map[own].GetPropertyValueText("padding-left"));
        Assert.Equal("8px", map[root.Children[2]].GetPropertyValueText("width"));
    }

    [Fact]
    public void Replacing_the_style_sheet_clears_cached_results()
    {
        var engine = CascadeTestHelper.Engine(Css);
        var child = new El("div", classes: "k");
        var root = new El("div", classes: "p").Add(child);
        Assert.Equal("8px", CascadeTestHelper.ResolveTree(engine, root)[child].GetPropertyValueText("width"));
        engine.AddStyleSheet(StyleSheet.Parse("@property --gap { syntax: '<length>'; inherits: true; initial-value: 0px; } .p { --gap: 3px; }"), CascadeOrigin.Author);
        Assert.Equal("6px", CascadeTestHelper.ResolveTree(engine, root)[child].GetPropertyValueText("width"));
    }
}
