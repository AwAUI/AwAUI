using AwAUI.Css.Cascade;
using AwAUI.Css.Media;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary><c>light-dark()</c>（CSS Color 5 §6）：按元素的 used color-scheme 在计算值阶段选定分支。</summary>
public class LightDarkTests
{
    const string Red = "rgb(255, 0, 0)";
    const string Blue = "rgb(0, 0, 255)";

    static CssEnvironment Env(bool dark) => new(new MediaEnvironment { ColorScheme = dark ? MediaColorScheme.Dark : MediaColorScheme.Light });

    [Theory]
    [InlineData("light-dark(red, blue)")]
    [InlineData("LIGHT-DARK(red, blue)")]
    [InlineData("light-dark(currentColor, #00f)")]
    [InlineData("light-dark(color-mix(in srgb, red, blue), light-dark(red, blue))")]
    [InlineData("light-dark( red , blue )")]
    public void Valid_syntax(string value) => Assert.True(IsValid("color", value), value);

    [Theory]
    [InlineData("light-dark(red)")]
    [InlineData("light-dark(red, blue, green)")]
    [InlineData("light-dark(red blue)")]
    [InlineData("light-dark(red,)")]
    [InlineData("light-dark(1px, red)")]
    [InlineData("light-dark()")]
    [InlineData("light-dark(red, foo)")]
    [InlineData("rgb(from light-dark(red, blue) r g b)")]   // 相对颜色的来源颜色必须在解析期确定
    public void Invalid_syntax(string value) => Assert.False(IsValid("color", value), value);

    [Theory]
    // color-scheme 为 normal：按环境偏好（本引擎的约定）
    [InlineData("normal", false, Red)]
    [InlineData("normal", true, Blue)]
    // 只支持一种方案：与环境无关
    [InlineData("light", true, Red)]
    [InlineData("dark", false, Blue)]
    [InlineData("only dark", false, Blue)]
    [InlineData("only light", true, Red)]
    // 同时支持两者：按环境偏好
    [InlineData("light dark", false, Red)]
    [InlineData("dark light", true, Blue)]
    // 只有自定义标识符：等同 normal
    [InlineData("foo", true, Blue)]
    public void Branch_follows_the_used_color_scheme(string scheme, bool envDark, string expected)
    {
        var s = Compute("background-color", "light-dark(red, blue)", Env(envDark), $"color-scheme: {scheme};");
        Assert.Equal(expected, s.GetPropertyValueText("background-color"));
        // 只有在读取环境偏好时才标记依赖环境（否则匹配结果缓存可以照常复用）
        bool consultsEnvironment = scheme is "normal" or "light dark" or "dark light" or "foo";
        Assert.Equal(consultsEnvironment, s.Flags.HasFlag(ComputedStyleFlags.DependsOnEnvironment));
    }

    [Fact]
    public void Color_scheme_declared_after_the_color_still_applies()
    {
        // 声明顺序无关：color-scheme 先于颜色属性计算
        var s = Compute("background-color", "light-dark(red, blue)", Env(false));
        Assert.Equal(Red, s.GetPropertyValueText("background-color"));
        var e = new StyleEngine(Env(false));
        e.AddStyleSheet(StyleSheet.Parse("div { background-color: light-dark(red, blue); color: light-dark(red, blue); color-scheme: dark }"));
        var r = e.Resolve(new El("div"), null);
        Assert.Equal(Blue, r.GetPropertyValueText("background-color"));
        Assert.Equal(Blue, r.GetPropertyValueText("color"));
    }

    [Fact]
    public void Color_scheme_is_inherited()
    {
        var e = new StyleEngine(Env(false));
        e.AddStyleSheet(StyleSheet.Parse(".p { color-scheme: dark } .c { background-color: light-dark(red, blue) }"));
        var child = new El("div", classes: "c");
        var parent = new El("div", classes: "p").Add(child);
        var ps = e.Resolve(parent, null);
        Assert.Equal(Blue, e.Resolve(child, ps).GetPropertyValueText("background-color"));
    }

    [Fact]
    public void Computed_value_of_color_is_inherited_as_a_concrete_color()
    {
        // 子元素继承的是父元素选定后的颜色，不是 light-dark() 本身：子元素改 color-scheme 不影响继承值
        var e = new StyleEngine(Env(false));
        e.AddStyleSheet(StyleSheet.Parse(".p { color: light-dark(red, blue) } .c { color-scheme: dark }"));
        var child = new El("div", classes: "c");
        var parent = new El("div", classes: "p").Add(child);
        var ps = e.Resolve(parent, null);
        Assert.Equal(Red, e.Resolve(child, ps).GetPropertyValueText("color"));
    }

    [Fact]
    public void Current_color_branches()
    {
        Assert.Equal("currentcolor", Text("background-color", "light-dark(currentColor, blue)", Env(false)));
        Assert.Equal(Blue, Text("background-color", "light-dark(currentColor, blue)", Env(true)));
        // color: currentColor 等同 inherit
        var e = new StyleEngine(Env(false));
        e.AddStyleSheet(StyleSheet.Parse(".p { color: rgb(0, 128, 0) } .c { color: light-dark(currentColor, blue) }"));
        var child = new El("div", classes: "c");
        var parent = new El("div", classes: "p").Add(child);
        var ps = e.Resolve(parent, null);
        Assert.Equal("rgb(0, 128, 0)", e.Resolve(child, ps).GetPropertyValueText("color"));
    }

    [Fact]
    public void Nested_inside_color_mix()
    {
        Assert.Equal("rgb(255, 128, 128)", Text("background-color", "color-mix(in srgb, light-dark(red, blue), white)", Env(false)));
        Assert.Equal("rgb(128, 128, 255)", Text("background-color", "color-mix(in srgb, light-dark(red, blue), white)", Env(true)));
        // 仍含 currentColor：保留为延迟的 color-mix()，文本中的分支已选定
        Assert.Equal("color-mix(in srgb, rgb(0, 0, 255) 25%, currentcolor 75%)",
            Text("background-color", "color-mix(in srgb, light-dark(red, blue) 25%, currentColor)", Env(true)));
        var s = Compute("background-color", "color-mix(in srgb, light-dark(red, blue) 25%, currentColor)", Env(true), "color: white;");
        Assert.Equal(new Color(0.75f, 0.75f, 1), Round(s.ResolveColor(s.BackgroundColor)));
        // 嵌套的 light-dark()
        Assert.Equal("rgb(0, 128, 0)", Text("background-color", "light-dark(red, light-dark(blue, green))", Env(true), "color-scheme: dark;"));
    }

    static Color Round(Color c) => new(MathF.Round(c.R * 4) / 4, MathF.Round(c.G * 4) / 4, MathF.Round(c.B * 4) / 4, c.A);

    [Fact]
    public void Identical_branches_collapse_at_parse_time()
    {
        Assert.True(CssColorParser.TryParse("light-dark(red, #f00)", out var c));
        Assert.False(c.DependsOnColorScheme);
        Assert.Equal(Red, c.ToString());
    }

    [Fact]
    public void Specified_value_keeps_the_function_and_falls_back_to_light_outside_the_cascade()
    {
        Assert.True(CssColorParser.TryParse("light-dark(red, blue)", out var c));
        Assert.True(c.DependsOnColorScheme);
        Assert.Equal("light-dark(red, blue)", c.ToString());
        Assert.Equal(new Color(1, 0, 0), c.Resolve(default));
        Assert.Equal(Blue, c.ResolveColorScheme(dark: true).ToString());
        Assert.Equal(Red, c.ResolveColorScheme(dark: false).ToString());
    }

    [Theory]
    [InlineData("box-shadow", "1px 1px light-dark(red, blue)", "rgb(0, 0, 255) 1px 1px 0px 0px")]
    [InlineData("text-shadow", "light-dark(red, blue) 1px 1px", "rgb(0, 0, 255) 1px 1px 0px")]
    [InlineData("background-image", "linear-gradient(light-dark(red, blue), white)", "linear-gradient(180deg, rgb(0, 0, 255), rgb(255, 255, 255))")]
    [InlineData("filter", "drop-shadow(1px 1px light-dark(red, blue))", "drop-shadow(rgb(0, 0, 255) 1px 1px 0px)")]
    [InlineData("caret-color", "light-dark(red, blue)", Blue)]
    [InlineData("accent-color", "light-dark(red, blue)", Blue)]
    [InlineData("fill", "light-dark(red, blue)", Blue)]
    [InlineData("stroke", "url(#a) light-dark(red, blue)", "url(\"#a\")")]
    [InlineData("scrollbar-color", "light-dark(red, blue) light-dark(white, black)", Blue + " rgb(0, 0, 0)")]
    [InlineData("border-top-color", "light-dark(red, blue)", Blue)]
    [InlineData("outline-color", "light-dark(red, blue)", Blue)]
    [InlineData("text-decoration-color", "light-dark(red, blue)", Blue)]
    [InlineData("-webkit-text-fill-color", "light-dark(red, blue)", Blue)]
    public void Resolved_in_every_color_context(string property, string value, string expected)
        => Assert.Equal(expected, Text(property, value, Env(true)));

    [Fact]
    public void Stroke_fallback_color_is_resolved()
    {
        var s = Compute("stroke", "url(#a) light-dark(red, blue)", Env(true));
        Assert.Equal(new Color(0, 0, 1), s.Stroke.Color.Value);
        Assert.False(s.Stroke.Color.DependsOnColorScheme);
    }

    [Fact]
    public void Works_through_var_substitution()
    {
        Assert.Equal(Blue, Text("background-color", "var(--c)", Env(true), "--c: light-dark(red, blue);"));
        Assert.Equal(Red, Text("background-color", "var(--c)", Env(false), "--c: light-dark(red, blue);"));
    }

    [Fact]
    public void Environment_change_is_never_served_from_a_stale_cache()
    {
        // 匹配结果缓存（同父同声明块）与 var() 替换缓存都不能返回旧方案的结果
        var env = Env(false);
        var e = new StyleEngine(env);
        e.AddStyleSheet(StyleSheet.Parse(".r { background-color: light-dark(red, blue); --c: light-dark(white, black); color: var(--c) }"));
        var root = new El("div");
        for (int i = 0; i < 3; i++) root.Add(new El("div", classes: "r"));
        var rs = e.Resolve(root, null);
        foreach (var row in root.Children)
        {
            var s = e.Resolve(row, rs);
            Assert.Equal(Red, s.GetPropertyValueText("background-color"));
            Assert.Equal("rgb(255, 255, 255)", s.GetPropertyValueText("color"));
        }
        env.Media.ColorScheme = MediaColorScheme.Dark;
        e.EnvironmentChanged();
        rs = e.Resolve(root, null);
        foreach (var row in root.Children)
        {
            var s = e.Resolve(row, rs);
            Assert.Equal(Blue, s.GetPropertyValueText("background-color"));
            Assert.Equal("rgb(0, 0, 0)", s.GetPropertyValueText("color"));
        }
    }

    [Fact]
    public void Fixed_scheme_results_remain_cacheable()
    {
        var e = new StyleEngine(Env(false));
        e.AddStyleSheet(StyleSheet.Parse(".p { color-scheme: dark } .r { background-color: light-dark(red, blue) }"));
        var root = new El("div", classes: "p");
        for (int i = 0; i < 4; i++) root.Add(new El("div", classes: "r"));
        var rs = e.Resolve(root, null);
        long hits = e.MatchedCacheHits;
        foreach (var row in root.Children) Assert.Equal(Blue, e.Resolve(row, rs).GetPropertyValueText("background-color"));
        Assert.Equal(hits + 3, e.MatchedCacheHits);
    }
}
