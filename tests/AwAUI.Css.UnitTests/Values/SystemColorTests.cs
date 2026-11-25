using AwAUI.Css.Cascade;
using AwAUI.Css.Media;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>系统颜色（CSS Color 4 §6.2）：按 used color-scheme、强制颜色模式、强调色与平台覆盖取值，依赖环境。</summary>
public class SystemColorTests
{
    static CssEnvironment Env(bool dark = false, bool forced = false, Color? accent = null)
        => new(new MediaEnvironment { ColorScheme = dark ? MediaColorScheme.Dark : MediaColorScheme.Light, ForcedColors = forced }) { AccentColor = accent };

    public static IEnumerable<object[]> Keywords => Enum.GetValues<CssSystemColor>().Select(c => new object[] { c });

    [Theory]
    [MemberData(nameof(Keywords))]
    public void All_keywords_parse_case_insensitively(CssSystemColor color)
    {
        var name = CssSystemColors.NameOf(color);
        Assert.True(CssColorParser.TryParse(name.ToUpperInvariant(), out var c));
        Assert.True(c.IsSystemColor);
        Assert.Equal(name, c.ToString());
        Assert.Equal(CssColor.System(color), c);
        Assert.True(IsValid("color", name));
    }

    [Theory]
    [InlineData("ActiveBorder", CssSystemColor.ButtonBorder)]
    [InlineData("Window", CssSystemColor.Canvas)]
    [InlineData("WindowText", CssSystemColor.CanvasText)]
    [InlineData("InactiveCaptionText", CssSystemColor.GrayText)]
    [InlineData("ThreeDFace", CssSystemColor.ButtonFace)]
    public void Deprecated_keywords_map_to_current_ones(string keyword, CssSystemColor expected)
    {
        Assert.True(CssColorParser.TryParse(keyword, out var c));
        Assert.Equal(CssColor.System(expected), c);
    }

    [Theory]
    [InlineData("normal", false, "Canvas", "rgb(255, 255, 255)")]
    [InlineData("normal", true, "Canvas", "rgb(18, 18, 18)")]
    [InlineData("dark", false, "CanvasText", "rgb(255, 255, 255)")]
    [InlineData("light", true, "LinkText", "rgb(0, 0, 238)")]
    [InlineData("light", false, "GrayText", "rgb(109, 109, 109)")]
    public void Values_follow_the_used_color_scheme(string scheme, bool envDark, string keyword, string expected)
    {
        var s = Compute("color", keyword, Env(envDark), $"color-scheme: {scheme};");
        Assert.Equal(expected, s.GetPropertyValueText("color"));
        Assert.True((s.Flags & ComputedStyleFlags.DependsOnEnvironment) != 0);
    }

    [Fact]
    public void Forced_colors_use_the_high_contrast_palette()
    {
        Assert.Equal("rgb(0, 0, 0)", Text("background-color", "Canvas", Env(dark: true, forced: true)));
        Assert.Equal("rgb(255, 255, 0)", Text("color", "LinkText", Env(dark: true, forced: true)));
        Assert.Equal("rgb(255, 255, 255)", Text("background-color", "Canvas", Env(forced: true)));
    }

    [Fact]
    public void Accent_color_and_platform_overrides()
    {
        var accent = new Color(1, 0.5f, 0);
        Assert.Equal("rgb(255, 128, 0)", Text("color", "AccentColor", Env(accent: accent)));
        Assert.Equal("rgb(0, 0, 0)", Text("color", "AccentColorText", Env(accent: accent)));
        Assert.Equal("rgb(255, 255, 255)", Text("color", "SelectedItemText", Env(accent: new Color(0, 0, 0.4f))));

        var env = Env();
        env.SetSystemColor(CssSystemColor.Highlight, new Color(0, 1, 0), null);
        Assert.Equal("rgb(0, 255, 0)", Text("background-color", "Highlight", env));
        env.SetSystemColor(CssSystemColor.Highlight, null, null);
        Assert.Equal("rgb(180, 213, 254)", Text("background-color", "Highlight", env));
    }

    [Fact]
    public void System_colors_inside_other_color_functions_and_values()
    {
        Assert.Equal("rgb(128, 128, 128)", Text("color", "color-mix(in srgb, Canvas, CanvasText)"));
        Assert.Equal("rgb(18, 18, 18)", Text("color", "light-dark(red, Canvas)", Env(dark: true)));
        var shadow = Text("box-shadow", "0 0 1px ButtonBorder");
        Assert.Contains("rgb(118, 118, 118)", shadow);
        var gradient = Text("background-image", "linear-gradient(Canvas, CanvasText)", Env(dark: true));
        Assert.Contains("rgb(18, 18, 18)", gradient);
        Assert.Equal("rgb(239, 239, 239)", Text("border-top-color", "ButtonFace", extra: "border-top-style: solid;"));
    }

    [Fact]
    public void Engine_reports_system_color_usage_and_results_track_the_environment()
    {
        var env = Env();
        var engine = new StyleEngine(env);
        engine.AddStyleSheet(StyleSheet.Parse("p { color: CanvasText } .plain { color: red }"));
        var plain = engine.Resolve(new El("div", classes: "plain"), null);
        Assert.False(engine.UsesSystemColors);
        Assert.Equal(ComputedStyleFlags.None, plain.Flags & ComputedStyleFlags.DependsOnEnvironment);
        var root = new El("div");
        var p = new El("p");
        root.Add(p);
        var rs = engine.Resolve(root, null);
        Assert.Equal("rgb(0, 0, 0)", engine.Resolve(p, rs).GetPropertyValueText("color"));
        Assert.True(engine.UsesSystemColors);
        env.Media.ForcedColors = true;
        env.Media.ColorScheme = MediaColorScheme.Dark;
        engine.EnvironmentChanged();
        rs = engine.Resolve(root, null);
        Assert.Equal("rgb(255, 255, 255)", engine.Resolve(p, rs).GetPropertyValueText("color"));
    }

    [Fact]
    public void Resolving_outside_the_cascade_uses_the_default_light_palette()
    {
        Assert.True(CssColorParser.TryParse("Canvas", out var c));
        Assert.Equal(new Color(1, 1, 1), c.Resolve(new Color(0, 0, 0)));
        Assert.Equal(new Color(0, 0, 0), CssSystemColors.Resolve(CssSystemColor.CanvasText, dark: false, null));
    }
}
