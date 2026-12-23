using System.Runtime.InteropServices;
using AwAUI.Graphics.Text;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>fontconfig 字体服务：与平台无关的映射规则、库缺失时的降级；装有 libfontconfig 的 Linux 上再验证真实查询。</summary>
public class LinuxFontconfigTests
{
    [Theory]
    [InlineData("Sans-Serif", "sans-serif")]
    [InlineData("ui-sans-serif", "sans-serif")]
    [InlineData("ui-serif", "serif")]
    [InlineData("ui-monospace", "monospace")]
    [InlineData("-apple-system", "system-ui")]
    [InlineData("BlinkMacSystemFont", "system-ui")]
    [InlineData("Segoe UI", null)]
    public void Css_generic_families_map_to_fontconfig_generics(string family, string? expected) =>
        Assert.Equal(expected, FontconfigSystemFontProvider.GenericFamily(family));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("zh", "zh-cn")]
    [InlineData("zh-Hans-SG", "zh-cn")]
    [InlineData("zh_Hant", "zh-tw")]
    [InlineData("zh-Hans-TW", "zh-cn")]
    [InlineData("123", null)]
    [InlineData("zh-Hant-HK", "zh-hk")]
    [InlineData("zh-TW", "zh-tw")]
    [InlineData("ja-JP", "ja")]
    [InlineData("AR-EG", "ar")]
    [InlineData("x-private", null)]
    public void Locales_map_to_fontconfig_languages(string? locale, string? expected) =>
        Assert.Equal(expected, FontconfigSystemFontProvider.LanguageTag(locale));

    [Fact]
    public void Css_weights_map_to_fontconfig_weights()
    {
        Assert.Equal(80, FontconfigSystemFontProvider.FontconfigWeight(400));
        Assert.Equal(200, FontconfigSystemFontProvider.FontconfigWeight(700));
        Assert.True(FontconfigSystemFontProvider.FontconfigWeight(100) < FontconfigSystemFontProvider.FontconfigWeight(900));
    }

    [Fact]
    public void Named_families_are_accepted_only_when_found_or_aliased()
    {
        var unknown = ((string?)"/fonts/DejaVuSans.ttf", 0);
        Assert.True(FontconfigSystemFontProvider.AcceptNamed("dejavu sans", new[] { "DejaVu Sans" }, unknown, unknown));
        Assert.True(FontconfigSystemFontProvider.AcceptNamed("Helvetica", new[] { "TeX Gyre Heros" }, ("/fonts/heros.otf", 0), unknown));
        // 不认识的族名只会得到默认字体：让 CSS 族名链继续向后匹配
        Assert.False(FontconfigSystemFontProvider.AcceptNamed("Segoe UI", new[] { "DejaVu Sans" }, unknown, unknown));
    }

    [Theory]
    [InlineData("/a/b.TTF", true)]
    [InlineData("/a/b.ttc", true)]
    [InlineData("/a/b.pcf.gz", false)]
    [InlineData("/a/b.pfb", false)]
    public void Only_sfnt_files_are_used(string path, bool supported) =>
        Assert.Equal(supported, FontconfigSystemFontProvider.IsSupportedFile(path));

    [Theory]
    [InlineData("libawaui-no-such-library.so.1")]
    [InlineData("")]
    public void Missing_library_answers_nothing_without_throwing(string library)
    {
        var provider = new FontconfigSystemFontProvider(library);
        Assert.Null(provider.DefaultFamilyName);
        Assert.False(provider.TryMatchFont("sans-serif", 400, FontStyle.Normal, out _));
        Assert.False(provider.TryMatchFallbackFont(0x4E2D, "zh-CN", 400, FontStyle.Normal, out _));
        Assert.Empty(provider.FontFiles);
    }

    sealed class FontconfigFactAttribute : FactAttribute
    {
        public FontconfigFactAttribute()
        {
            if (!OperatingSystem.IsLinux() || !NativeLibrary.TryLoad("libfontconfig.so.1", out var library))
                Skip = "Requires Linux with fontconfig.";
            else NativeLibrary.Free(library);
        }
    }

    [FontconfigFact]
    public void Real_fontconfig_resolves_generics_and_fallback()
    {
        var provider = new FontconfigSystemFontProvider();
        Assert.True(provider.TryMatchFont("sans-serif", 400, FontStyle.Normal, out var sans));
        Assert.True(File.Exists(sans.Path));
        Assert.True(provider.TryMatchFont("monospace", 400, FontStyle.Normal, out var mono));
        Assert.True(File.Exists(mono.Path));
        Assert.False(provider.TryMatchFont("awaui no such family 177", 400, FontStyle.Normal, out _));
        Assert.True(provider.TryMatchFallbackFont('A', "en", 400, FontStyle.Normal, out var latin));
        Assert.True(File.Exists(latin.Path));
        Assert.False(provider.TryMatchFallbackFont(0xD800, null, 400, FontStyle.Normal, out _));
        // 超过原生候选集的上限后，旧组合仍能重新解析。
        for (int i = 0; i < 70; i++)
            Assert.True(provider.TryMatchFallbackFont('A', $"{(char)('a' + i / 26)}{(char)('a' + i % 26)}", 400, FontStyle.Normal, out _));
        Assert.True(provider.TryMatchFallbackFont('A', "en", 400, FontStyle.Normal, out var again));
        Assert.Equal(latin.Path, again.Path);
        Assert.False(provider.TryMatchFallbackFont(0x10FFFD, null, 400, FontStyle.Normal, out _));
    }
}
