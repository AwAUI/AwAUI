using System.Runtime.CompilerServices;
using System.Text.Json;
using AwAUI.Css.Introspection;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests;

/// <summary>公共内省 API（CssPropertyRegistry / CssValueIntrospection）的行为。</summary>
public class IntrospectionTests
{
    static string RepoRoot([CallerFilePath] string path = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(path)! })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
            if (dir != null) return dir.FullName;
        }
        throw new InvalidOperationException("找不到仓库根目录");
    }

    [Fact]
    public void Property_count_matches_manifest()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "AwAUI.Css", "Properties.json")));
        int longhands = doc.RootElement.GetProperty("longhands").GetArrayLength();
        int shorthands = doc.RootElement.GetProperty("shorthands").GetArrayLength();
        Assert.Equal(longhands + shorthands, CssPropertyRegistry.Count);
        Assert.Equal(CssPropertyRegistry.Count, CssPropertyRegistry.All.Length);
        Assert.Equal(CssProperties.Count, CssPropertyRegistry.Count);
    }

    public static TheoryData<string, CssValueKind, bool> SpotCheckProperties => new()
    {
        { "display", CssValueKind.Keyword, false },
        { "width", CssValueKind.Length, false },
        { "opacity", CssValueKind.Number, false },
        { "z-index", CssValueKind.Integer, false },
        { "color", CssValueKind.Color, true },
        { "background-image", CssValueKind.Image, false },
        { "box-shadow", CssValueKind.Shadow, false },
        { "font-family", CssValueKind.FontFamily, true },
        { "transform", CssValueKind.Transform, false },
        { "filter", CssValueKind.Filter, false },
        { "clip-path", CssValueKind.ClipPath, false },
        { "grid-template-columns", CssValueKind.Grid, false },
        { "object-position", CssValueKind.Position, false },
        { "aspect-ratio", CssValueKind.Ratio, false },
        { "transition-duration", CssValueKind.Time, false },
        { "transition-timing-function", CssValueKind.Easing, false },
        { "margin", CssValueKind.Shorthand, false },
        { "counter-reset", CssValueKind.Content, false },
        { "will-change", CssValueKind.CustomIdent, false },
        { "mask-repeat", CssValueKind.Raw, false },
    };

    [Theory]
    [MemberData(nameof(SpotCheckProperties))]
    public void Metadata_spot_check(string name, CssValueKind kind, bool inherited)
    {
        Assert.True(CssPropertyRegistry.TryGet(name, out var metadata), name);
        Assert.Equal(name, metadata.Name);
        Assert.Equal(kind, metadata.Kind);
        Assert.Equal(inherited, metadata.Inherited);
        Assert.True(metadata.AcceptsVar);
        Assert.Equal(kind == CssValueKind.Shorthand, metadata.IsShorthand);
    }

    [Fact]
    public void Metadata_exposes_flags_and_keywords()
    {
        Assert.True(CssPropertyRegistry.TryGet("width", out var width));
        Assert.True(width.AcceptsCalc);
        Assert.True(width.Flags.HasFlag(CssPropertyFlags.AllowAuto));
        Assert.True(width.Flags.HasFlag(CssPropertyFlags.AllowIntrinsic));
        Assert.True(width.Flags.HasFlag(CssPropertyFlags.NonNegative));
        Assert.True(width.HasKeyword("auto"));
        Assert.True(width.HasKeyword("MIN-CONTENT"));
        Assert.Equal("auto", width.InitialText);

        Assert.True(CssPropertyRegistry.TryGet("display", out var display));
        foreach (var keyword in new[] { "flex", "grid", "none" }) Assert.True(display.HasKeyword(keyword), keyword);
        Assert.False(display.AcceptsCalc);

        Assert.True(CssPropertyRegistry.TryGet("grid-auto-flow", out var autoFlow));
        foreach (var keyword in new[] { "row", "column", "dense" }) Assert.True(autoFlow.HasKeyword(keyword), keyword);

        Assert.True(CssPropertyRegistry.TryGet("margin", out var margin));
        Assert.True(margin.IsShorthand);
        Assert.True(margin.AcceptsCalc);
        Assert.True(margin.Keywords.IsEmpty);
        Assert.Null(margin.InitialText);
    }

    [Fact]
    public void Every_named_color_round_trips_to_expected_hex()
    {
        Assert.Equal(148, CssPropertyRegistry.NamedColors.Length);
        foreach (var named in CssPropertyRegistry.NamedColors)
        {
            Assert.True(CssColorParser.TryParse(named.Name, out var parsed), named.Name);
            var expected = $"#{named.Rgb:X6}";
            Assert.Equal(expected, named.ToHexString());
            Assert.True(CssColorParser.TryParse(expected, out var fromHex), expected);
            Assert.Equal(fromHex, parsed);

            // 打包值与颜色分量一致
            var rgb = (uint)((named.R << 16) | (named.G << 8) | named.B);
            Assert.Equal(named.Rgb, rgb);
            Assert.Equal(named.Name.Length > 0, named.Name == named.Name.ToLowerInvariant());
        }
        Assert.True(CssPropertyRegistry.TryGetNamedColor("Red", out var red));
        Assert.Equal(0xFF0000u, red.Rgb);
        Assert.Equal("#FF0000", red.ToHexString());
        Assert.False(CssPropertyRegistry.TryGetNamedColor("not-a-color", out _));
    }

    [Fact]
    public void Color_completion_includes_named_colors_and_oklch()
    {
        var candidates = CssValueIntrospection.Complete("color", string.Empty);
        Assert.Contains("red", candidates);
        Assert.Contains(candidates, c => c.StartsWith("oklch", StringComparison.Ordinal));
        Assert.Contains("transparent", candidates);
        Assert.Contains("currentcolor", candidates);
        Assert.Contains(candidates, c => c.StartsWith("color-mix", StringComparison.Ordinal));

        var filtered = CssValueIntrospection.Complete("color", "re");
        Assert.Contains("red", filtered);
        Assert.DoesNotContain("blue", filtered);
    }

    [Fact]
    public void Display_completion_includes_flex_grid_none()
    {
        var candidates = CssValueIntrospection.Complete("display", string.Empty);
        Assert.Contains("flex", candidates);
        Assert.Contains("grid", candidates);
        Assert.Contains("none", candidates);
        Assert.Contains("block", candidates);

        var filtered = CssValueIntrospection.Complete("display", "gr");
        Assert.Equal(new[] { "grid" }, filtered);
    }

    [Fact]
    public void Pseudo_lists_and_at_rules_contain_expected_names()
    {
        Assert.True(CssPropertyRegistry.PseudoClasses.Contains(":hover"));
        Assert.True(CssPropertyRegistry.PseudoClasses.Contains(":focus-visible"));
        Assert.True(CssPropertyRegistry.PseudoClasses.Contains(":disabled"));
        Assert.True(CssPropertyRegistry.PseudoElements.Contains("::before"));
        Assert.True(CssPropertyRegistry.PseudoElements.Contains("::selection"));

        foreach (var atRule in new[] { "@media", "@container", "@supports", "@keyframes", "@font-face", "@layer", "@property", "@theme", "@utility", "@custom-variant" })
            Assert.True(CssPropertyRegistry.AtRules.Contains(atRule), atRule);

        Assert.True(CssPropertyRegistry.MediaFeatures.Contains("prefers-color-scheme"));
        Assert.True(CssPropertyRegistry.ContainerFeatures.Contains("inline-size"));
    }

    [Fact]
    public void Unknown_property_has_no_metadata_or_completion()
    {
        Assert.False(CssPropertyRegistry.TryGet("definitely-not-a-property", out var metadata));
        Assert.Equal(default, metadata);
        Assert.Empty(CssValueIntrospection.Complete("definitely-not-a-property", string.Empty));
        Assert.False(CssValueIntrospection.IsValid("definitely-not-a-property", "anything"));
    }

    [Fact]
    public void Value_validation_uses_metadata_and_engine()
    {
        Assert.True(CssValueIntrospection.IsValid("display", "flex"));
        Assert.True(CssValueIntrospection.IsValid("display", "NONE"));
        Assert.True(CssValueIntrospection.IsValid("width", "12px"));
        Assert.True(CssValueIntrospection.IsValid("width", "calc(100% - 2rem)"));
        Assert.True(CssValueIntrospection.IsValid("color", "rebeccapurple"));
        Assert.True(CssValueIntrospection.IsValid("color", "oklch(62% 0.25 29)"));
        Assert.True(CssValueIntrospection.IsValid("color", "var(--brand)"));
        Assert.True(CssValueIntrospection.IsValid("margin", "1px 2px"));
        Assert.True(CssValueIntrospection.IsValid("display", "inherit"));

        Assert.False(CssValueIntrospection.IsValid("display", "not-a-display-value"));
        Assert.False(CssValueIntrospection.IsValid("width", "definitely-not-a-length"));
    }
}
