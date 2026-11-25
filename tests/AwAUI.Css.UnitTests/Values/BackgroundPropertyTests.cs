using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;
using Anim = AwAUI.Css.UnitTests.Animation.AnimationTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>背景图层属性（CSS Backgrounds 3/4）：逐层列表的解析、计算值序列化、<c>background</c> 简写与插值。</summary>
public class BackgroundPropertyTests
{
    static ComputedStyle S(string declarations)
    {
        var e = new AwAUI.Css.Cascade.StyleEngine();
        e.AddStyleSheet(StyleSheet.Parse("div { " + declarations + " }"));
        return e.Resolve(new El("div"), null);
    }

    static string T(ComputedStyle s, string property) => s.GetPropertyValueText(property)!;

    [Theory]
    [InlineData("background-size", "auto", "auto")]
    [InlineData("background-size", "auto auto", "auto")]
    [InlineData("background-size", "cover", "cover")]
    [InlineData("background-size", "CONTAIN", "contain")]
    [InlineData("background-size", "10px", "10px")]
    [InlineData("background-size", "10px auto", "10px")]
    [InlineData("background-size", "auto 50%", "auto 50%")]
    [InlineData("background-size", "2em 3em", "32px 48px")]
    [InlineData("background-size", "calc(50% - 4px) 10px", "calc(50% - 4px) 10px")]
    [InlineData("background-size", "cover, 10px 20px, auto", "cover, 10px 20px, auto")]
    [InlineData("background-position-x", "0", "0px")]
    [InlineData("background-position-x", "center", "50%")]
    [InlineData("background-position-x", "right", "100%")]
    [InlineData("background-position-x", "right 10px", "calc(100% - 10px)")]
    [InlineData("background-position-x", "right 25%", "75%")]
    [InlineData("background-position-x", "left 1em, 30%", "16px, 30%")]
    [InlineData("background-position-x", "x-end", "100%")]
    [InlineData("background-position-y", "bottom 4px", "calc(100% - 4px)")]
    [InlineData("background-position-y", "top, center, 7px", "0%, 50%, 7px")]
    [InlineData("background-repeat", "repeat", "repeat")]
    [InlineData("background-repeat", "repeat no-repeat", "repeat-x")]
    [InlineData("background-repeat", "no-repeat repeat", "repeat-y")]
    [InlineData("background-repeat", "repeat-x", "repeat-x")]
    [InlineData("background-repeat", "space round", "space round")]
    [InlineData("background-repeat", "round round, no-repeat", "round, no-repeat")]
    [InlineData("background-clip", "content-box, text", "content-box, text")]
    [InlineData("background-origin", "border-box", "border-box")]
    [InlineData("background-attachment", "fixed, local", "fixed, local")]
    public void Longhands_parse_and_serialize(string property, string value, string expected) => Assert.Equal(expected, Text(property, value));

    [Theory]
    [InlineData("background-size", "auto auto auto")]
    [InlineData("background-size", "-1px")]
    [InlineData("background-size", "cover contain")]
    [InlineData("background-size", "10px cover")]
    [InlineData("background-size", "10px,")]
    [InlineData("background-position-x", "top")]
    [InlineData("background-position-x", "left right")]
    [InlineData("background-position-x", "center 10px")]
    [InlineData("background-position-y", "left")]
    [InlineData("background-repeat", "repeat-x repeat")]
    [InlineData("background-repeat", "repeat repeat repeat")]
    [InlineData("background-origin", "text")]
    [InlineData("background-clip", "margin-box")]
    [InlineData("background-attachment", "none")]
    [InlineData("background-position", "left 10px 20px")]
    [InlineData("background-position", "10px 20px 30px")]
    [InlineData("background-position", "center 10px top")]
    [InlineData("background-position", "left top right")]
    [InlineData("background-position", "left 10px top 10px 5px")]
    public void Invalid_values(string property, string value) => Assert.False(IsValid(property, value), property + ": " + value);

    [Theory]
    [InlineData("center", "50%", "50%")]
    [InlineData("top", "50%", "0%")]
    [InlineData("right", "100%", "50%")]
    [InlineData("10px", "10px", "50%")]
    [InlineData("top left", "0%", "0%")]
    [InlineData("left bottom", "0%", "100%")]
    [InlineData("25% 75%", "25%", "75%")]
    [InlineData("center 10px", "50%", "10px")]
    [InlineData("left 10px top", "10px", "0%")]                       // 3 值：[关键字 偏移 关键字]
    [InlineData("right top 10px", "100%", "10px")]                    // 3 值：[关键字 关键字 偏移]
    [InlineData("bottom 10px right", "100%", "calc(100% - 10px)")]
    [InlineData("center bottom 5px", "50%", "calc(100% - 5px)")]
    [InlineData("right 10px bottom 20%", "calc(100% - 10px)", "80%")]
    [InlineData("bottom 1em left 2em", "32px", "calc(100% - 16px)")]
    [InlineData("left top, right 4px bottom", "0%, calc(100% - 4px)", "0%, 100%")]
    public void Background_position_shorthand(string value, string x, string y)
    {
        var s = S("background-position: " + value);
        Assert.Equal(x, T(s, "background-position-x"));
        Assert.Equal(y, T(s, "background-position-y"));
    }

    [Fact]
    public void Initial_values()
    {
        var s = ComputedStyle.Initial;
        Assert.Equal("0%", T(s, "background-position-x"));
        Assert.Equal("0%", T(s, "background-position-y"));
        Assert.Equal("auto", T(s, "background-size"));
        Assert.Equal("repeat", T(s, "background-repeat"));
        Assert.Equal("scroll", T(s, "background-attachment"));
        Assert.Equal("padding-box", T(s, "background-origin"));
        Assert.Equal("border-box", T(s, "background-clip"));
        Assert.Equal(CssBackgroundSize.Auto, s.BackgroundSize[0]);
        Assert.Equal(CssBackgroundRepeat.Repeat, s.BackgroundRepeat[0]);
        Assert.Equal(CssBackgroundOrigin.PaddingBox, s.BackgroundOrigin[0]);
    }

    [Fact]
    public void Background_shorthand_sets_every_layer_part()
    {
        var s = S("background: url(a.png) right 10px bottom / 50% auto no-repeat fixed content-box padding-box, linear-gradient(red, blue) center / cover space round border-box #00f");
        Assert.Equal("url(\"a.png\"), linear-gradient(180deg, rgb(255, 0, 0), rgb(0, 0, 255))", T(s, "background-image"));
        Assert.Equal("calc(100% - 10px), 50%", T(s, "background-position-x"));
        Assert.Equal("100%, 50%", T(s, "background-position-y"));
        Assert.Equal("50%, cover", T(s, "background-size"));
        Assert.Equal("no-repeat, space round", T(s, "background-repeat"));
        Assert.Equal("fixed, scroll", T(s, "background-attachment"));
        Assert.Equal("content-box, border-box", T(s, "background-origin"));
        Assert.Equal("padding-box, border-box", T(s, "background-clip"));
        Assert.Equal("rgb(0, 0, 255)", T(s, "background-color"));
    }

    [Fact]
    public void Background_shorthand_resets_omitted_parts()
    {
        var s = S("background-size: 10px; background-repeat: space; background-position: right bottom; background-clip: content-box; background: url(a.png)");
        Assert.Equal("auto", T(s, "background-size"));
        Assert.Equal("repeat", T(s, "background-repeat"));
        Assert.Equal("0%", T(s, "background-position-x"));
        Assert.Equal("0%", T(s, "background-position-y"));
        Assert.Equal("border-box", T(s, "background-clip"));
        Assert.Equal("padding-box", T(s, "background-origin"));
        Assert.Equal("rgba(0, 0, 0, 0)", T(s, "background-color"));

        // 一个盒关键字同时设置 origin 与 clip；text 只设置 clip
        var t = S("background: content-box red");
        Assert.Equal("content-box", T(t, "background-origin"));
        Assert.Equal("content-box", T(t, "background-clip"));
        var u = S("background: url(a.png) text");
        Assert.Equal("padding-box", T(u, "background-origin"));
        Assert.Equal("text", T(u, "background-clip"));

        // 长属性写在简写之后覆盖对应部分
        var v = S("background: url(a.png) no-repeat; background-size: 2em 3em");
        Assert.Equal("32px 48px", T(v, "background-size"));
        Assert.Equal("no-repeat", T(v, "background-repeat"));
    }

    [Theory]
    [InlineData("url(a) / cover")]                   // 尺寸必须跟在位置之后
    [InlineData("center / cover / contain")]
    [InlineData("red, url(a)")]                      // 颜色只能在最后一层
    [InlineData("no-repeat repeat-x")]
    [InlineData("fixed scroll")]
    [InlineData("border-box padding-box content-box")]
    [InlineData("text border-box")]                  // text 不能作 origin
    [InlineData("left top center")]
    [InlineData("url(a), ")]
    [InlineData("center / ")]
    public void Invalid_background_shorthands(string value) => Assert.False(IsValid("background", value), value);

    [Theory]
    [InlineData("url(a) center / 10px 20px")]
    [InlineData("0 0 / auto repeat-y")]
    [InlineData("left 10px top 15px / cover local")]
    [InlineData("right 4px top red")]
    [InlineData("none, url(b) round space")]
    public void Valid_background_shorthands(string value) => Assert.True(IsValid("background", value), value);

    [Theory]
    [InlineData("background-size", "10px 20%")]
    [InlineData("background-size", "cover, auto 4px")]
    [InlineData("background-position-x", "calc(100% - 10px), 20%")]
    [InlineData("background-position-y", "75%")]
    [InlineData("background-repeat", "repeat-y, space round")]
    [InlineData("background-clip", "padding-box, text")]
    public void Computed_values_round_trip(string property, string value)
    {
        var first = Text(property, value);
        Assert.Equal(first, Text(property, first));
    }

    [Fact]
    public void Viewport_units_mark_the_style_viewport_dependent()
    {
        Assert.True((S("background-size: 10vw").Flags & ComputedStyleFlags.DependsOnViewport) != 0);
        Assert.True((S("background-position-x: 10vh").Flags & ComputedStyleFlags.DependsOnViewport) != 0);
        Assert.False((S("background-size: 10px").Flags & ComputedStyleFlags.DependsOnViewport) != 0);
    }

    [Theory]
    [InlineData("background-position-x", "0px", "100px", 0.25, "25px")]
    [InlineData("background-position-x", "0%", "right 10px", 0.5, "calc(50% - 5px)")]
    [InlineData("background-position-x", "0px, 10px", "20px", 0.5, "10px, 15px")]          // 可重复列表：短列表循环
    [InlineData("background-position-y", "0px, 10px", "20px, 30px, 40px", 0.5, "10px, 20px, 20px, 15px, 15px, 25px")]
    [InlineData("background-size", "10px 20px", "30px 40px", 0.5, "20px 30px")]
    [InlineData("background-size", "10px", "50%", 0.5, "calc(25% + 5px)")]
    [InlineData("background-size", "cover, 0px", "cover, 10px", 0.5, "cover, 5px")]
    [InlineData("background-size", "0px", "10px", -1, "0px")]                              // 超调按非负钳制
    public void Interpolation(string property, string from, string to, double p, string expected)
        => Assert.Equal(expected, Anim.Lerp(property, from, to, p));

    [Theory]
    [InlineData("background-size", "cover", "contain")]
    [InlineData("background-size", "auto", "10px 10px")]
    [InlineData("background-size", "10px", "10px 10px")]
    [InlineData("background-repeat", "repeat", "no-repeat")]
    [InlineData("background-clip", "border-box", "content-box")]
    public void Not_interpolable_pairs_are_discrete(string property, string from, string to)
    {
        Assert.False(Anim.IsSmooth(property, from, to));
        Assert.Equal(Anim.Text(property, Anim.Computed(property, from)), Anim.Lerp(property, from, to, 0.49));
        Assert.Equal(Anim.Text(property, Anim.Computed(property, to)), Anim.Lerp(property, from, to, 0.5));
    }
}
