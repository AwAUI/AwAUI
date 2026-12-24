using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.MacOS.Fonts;

namespace AwAUI.Text.UnitTests;

/// <summary>CoreText 原生字体服务。族名分类与平台无关；其余用例只在 macOS 上运行，且不依赖具体的回退字体名称（随系统版本变化）。</summary>
public class MacSystemFontProviderTests
{
    static FontCollection Collection() => new() { SystemFonts = SystemFonts.CreateProvider(new MacSystemFontProvider()) };

    [Theory]
    [InlineData("system-ui", "SansSerif")]
    [InlineData("-apple-system", "SansSerif")]
    [InlineData("BlinkMacSystemFont", "SansSerif")]
    [InlineData("Sans-Serif", "SansSerif")]
    [InlineData("serif", "Serif")]
    [InlineData("ui-serif", "Serif")]
    [InlineData("monospace", "Monospace")]
    [InlineData("ui-monospace", "Monospace")]
    [InlineData("cursive", "Unmapped")]
    [InlineData("Helvetica", "Named")]
    [InlineData("Segoe UI", "Named")]
    public void Generic_families_map_to_system_designs(string family, string design) =>
        Assert.Equal(design, MacSystemFontProvider.ClassifyFamily(family).ToString());

    [Fact]
    public void Css_weights_map_to_increasing_core_text_weights()
    {
        double previous = double.MinValue;
        for (int weight = 100; weight <= 900; weight += 100)
        {
            double trait = MacSystemFontProvider.TraitWeight(weight);
            Assert.True(trait > previous);
            previous = trait;
        }
        Assert.Equal(0, MacSystemFontProvider.TraitWeight(400));
    }

    [Fact]
    public void Ui_font_is_instantiated_per_weight_with_matching_advances_and_outlines()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var fonts = Collection();
        var regular = fonts.Match(new FontQuery("system-ui"))!;
        var bold = fonts.Match(new FontQuery("system-ui", new FontWeight(700)))!;
        Assert.Equal("System Font", regular.Descriptor.FamilyName);
        Assert.Equal(400, regular.Descriptor.Weight.Value);
        Assert.Equal(700, bold.Descriptor.Weight.Value);   // 真实实例，排版层不会再做合成加粗

        Assert.True(regular.TryGetGlyph('m', out var glyph));
        Assert.True(bold.GetAdvance(glyph) > regular.GetAdvance(glyph));
        Assert.True(Width(bold, glyph) > Width(regular, glyph));

        static float Width(FontFace face, ushort glyph)
        {
            var path = new PathBuilder();
            Assert.True(face.GetOutline(glyph, default, path, Matrix3x2.Identity));
            Assert.True(face.TryGetGlyphBounds(glyph, out var bounds));
            Assert.True(bounds.Width > 0 && bounds.Height > 0 && bounds.Top < 0);
            return bounds.Width;
        }
    }

    [Fact]
    public void Generic_families_resolve_to_system_fonts()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var fonts = Collection();
        var mono = fonts.Match(new FontQuery("monospace"))!;
        Assert.True(mono.TryGetGlyph('i', out var i) && mono.TryGetGlyph('W', out _));
        mono.TryGetGlyph('W', out var w);
        Assert.Equal(mono.GetAdvance(i), mono.GetAdvance(w));

        var serif = fonts.Match(new FontQuery("serif"))!;
        var sans = fonts.Match(new FontQuery("sans-serif"))!;
        Assert.NotEqual(sans.Descriptor.FamilyName, serif.Descriptor.FamilyName);
        // 没有系统映射的通用族与不存在的族落到界面字体
        Assert.Equal(sans.Descriptor.FamilyName, fonts.Match(new FontQuery("cursive"))!.Descriptor.FamilyName);
        Assert.Equal(sans.Descriptor.FamilyName, fonts.Match(new FontQuery("No Such Family 177"))!.Descriptor.FamilyName);
        Assert.Equal("Helvetica", fonts.Match(new FontQuery("Helvetica"))!.Descriptor.FamilyName);
    }

    [Theory]
    [InlineData(0x4E2D, "zh-Hans", 400)]
    [InlineData(0x4E2D, "zh-Hant", 700)]
    [InlineData(0x3042, "ja", 400)]
    [InlineData(0xD55C, "ko", 400)]
    [InlineData(0x1F600, null, 400)]
    [InlineData(0x0628, null, 400)]
    [InlineData(0x0628, "ar", 700)]
    [InlineData(0x05D0, null, 400)]
    [InlineData(0x0915, null, 400)]
    [InlineData(0x0E01, null, 400)]
    public void Fallback_finds_a_drawable_glyph(int codePoint, string? locale, int weight)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var face = Collection().Fallback(codePoint, new FontQuery("system-ui", new FontWeight(weight)), locale);
        Assert.NotNull(face);
        Assert.True(face!.TryGetGlyph(codePoint, out var glyph));
        Assert.True(face.GetAdvance(glyph) > 0);
        Assert.True(face.TryGetGlyphBounds(glyph, out var bounds) && bounds.Width > 0);
    }

    [Fact]
    public void Code_points_without_a_font_stay_missing()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.Null(Collection().Fallback(0x10FFFD, new FontQuery("system-ui"), null));
    }

    [Fact]
    public void Concurrent_queries_return_the_same_faces()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var provider = new MacSystemFontProvider();
        var fonts = new FontCollection { SystemFonts = SystemFonts.CreateProvider(provider) };
        var results = new string[64];
        Parallel.For(0, results.Length, i =>
        {
            var query = new FontQuery("system-ui", new FontWeight(100 + i % 4 * 200));
            var face = fonts.Fallback(0x4E00 + i % 8, query, "zh-Hans")!;
            provider.TryMatchFont("monospace", 400, FontStyle.Normal, out var mono);
            var ui = fonts.Match(query)!;
            ui.TryGetGlyph('a', out var glyph);
            results[i] = $"{face.Descriptor.FamilyName}|{mono.PostScriptName}|{ui.GetAdvance(glyph) > 0}";
        });
        Assert.Single(results.Distinct());
    }
}
