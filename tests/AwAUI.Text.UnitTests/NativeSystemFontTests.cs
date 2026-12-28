using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text.OpenType;

namespace AwAUI.Text.UnitTests;

/// <summary>
/// 原生字体服务（CoreText / fontconfig / DirectWrite）与目录扫描的组合：优先级、缺字回退与失败时的降级。
/// 用仓库内的字体冒充系统字体，结果与平台无关。
/// </summary>
public class NativeSystemFontTests
{
    static string NotoPath => Path.Combine(TestFonts.FontsDir, TestFonts.NotoSans);
    static string AbelPath => Path.Combine(TestFonts.FontsDir, TestFonts.Abel);

    sealed class StubNative : SystemFontProvider
    {
        public Func<string, SystemFontFile?> Family { get; init; } = _ => null;
        public Func<int, SystemFontFile?> Character { get; init; } = _ => null;
        public PlatformGlyphSource? GlyphSource { get; init; }
        public string? Default { get; init; }
        public List<(int CodePoint, string? Locale, int Weight)> Fallbacks { get; } = new();

        public override IReadOnlyList<string> FontFiles => Array.Empty<string>();
        public override string? DefaultFamilyName => Default;

        public override bool TryMatchFont(string familyName, int weight, FontStyle style, out SystemFontFile font)
        {
            var result = Family(familyName);
            font = result.GetValueOrDefault();
            return result is not null;
        }

        public override bool TryMatchFallbackFont(int codePoint, string? locale, int weight, FontStyle style, out SystemFontFile font)
        {
            Fallbacks.Add((codePoint, locale, weight));
            var result = Character(codePoint);
            font = result.GetValueOrDefault();
            return result is not null;
        }

        public override PlatformGlyphSource? TryCreateGlyphSource(string path, string postScriptName, int glyphCount, int weight) => GlyphSource;
    }

    /// <summary>每次调用都像缺少原生库那样失败。</summary>
    sealed class BrokenNative : SystemFontProvider
    {
        public override IReadOnlyList<string> FontFiles => throw new DllNotFoundException();
        public override string? DefaultFamilyName => throw new DllNotFoundException();
        public override bool TryMatchFont(string familyName, int weight, FontStyle style, out SystemFontFile font) => throw new DllNotFoundException();
        public override bool TryMatchFallbackFont(int codePoint, string? locale, int weight, FontStyle style, out SystemFontFile font) =>
            throw new EntryPointNotFoundException();
        public override PlatformGlyphSource? TryCreateGlyphSource(string path, string postScriptName, int glyphCount, int weight) =>
            throw new DllNotFoundException();
    }

    sealed class FixedAdvanceSource : PlatformGlyphSource
    {
        public override int Weight => 400;
        public override bool GetOutline(ushort glyph, PathBuilder sink, in Matrix3x2 transform) => true;
        public override bool TryGetGlyphBounds(ushort glyph, out Rect bounds)
        {
            bounds = new Rect(0, 0, 1, 1);
            return true;
        }
        public override bool TryGetAdvance(ushort glyph, out int advance)
        {
            advance = 1234;
            return true;
        }
    }

    static FontCollection Collection(SystemFontProvider native) =>
        new() { SystemFonts = new DirectorySystemFontProvider(new[] { TestFonts.FontsDir }, native) };

    [Fact]
    public void Native_family_match_is_accepted_even_under_another_name()
    {
        var fonts = Collection(new StubNative { Family = name => name == "system-ui" ? new SystemFontFile(AbelPath) : null });
        Assert.Equal("Abel", fonts.Match(new FontQuery("system-ui"))!.Descriptor.FamilyName);
        // 原生服务不认识的族名走目录索引
        Assert.Equal("Noto Sans", fonts.Match(new FontQuery("Noto Sans"))!.Descriptor.FamilyName);
    }

    [Fact]
    public void Native_default_family_is_used_for_unknown_families()
    {
        var fonts = Collection(new StubNative
        {
            Default = "UI Face",
            Family = name => name == "UI Face" ? new SystemFontFile(AbelPath) : null,
        });
        Assert.Equal("Abel", fonts.Match(new FontQuery("No Such Family"))!.Descriptor.FamilyName);
        Assert.Equal("Abel", fonts.Match(new FontQuery("cursive"))!.Descriptor.FamilyName);
    }

    [Fact]
    public void Native_fallback_receives_locale_and_weight_and_is_cached()
    {
        var native = new StubNative { Character = _ => new SystemFontFile(NotoPath) };
        var fonts = Collection(native);
        var query = new FontQuery("Missing", new FontWeight(700));
        Assert.Equal("Noto Sans", fonts.Fallback('Ж', query, "ru")!.Descriptor.FamilyName);
        Assert.NotNull(fonts.Fallback('Ж', query, "ru"));
        Assert.Equal(('Ж', "ru", 700), Assert.Single(native.Fallbacks));
    }

    [Fact]
    public void Native_fallback_without_the_glyph_continues_down_the_chain()
    {
        // Abel 没有西里尔字母：回退要继续找到目录里的 Noto Sans
        var fonts = Collection(new StubNative { Character = _ => new SystemFontFile(AbelPath) });
        var face = fonts.Fallback('Ж', new FontQuery("Missing"), null);
        Assert.NotNull(face);
        Assert.True(face!.TryGetGlyph('Ж', out _));
    }

    [Fact]
    public void Unreadable_native_result_falls_back_to_the_directory()
    {
        var missing = new SystemFontFile(Path.Combine(TestFonts.FontsDir, "does-not-exist.ttf"));
        var fonts = Collection(new StubNative { Family = _ => missing, Character = _ => missing });
        Assert.Equal("Noto Sans", fonts.Match(new FontQuery("Noto Sans"))!.Descriptor.FamilyName);
        Assert.NotNull(fonts.Fallback('Ж', new FontQuery("Missing"), null));
    }

    [Fact]
    public void Failing_native_library_behaves_like_the_directory_provider()
    {
        var provider = new DirectorySystemFontProvider(new[] { TestFonts.FontsDir }, new BrokenNative());
        Assert.Equal(new DirectorySystemFontProvider(new[] { TestFonts.FontsDir }).DefaultFamilyName, provider.DefaultFamilyName);
        Assert.Null(provider.TryCreateGlyphSource(NotoPath, "NotoSans-Regular", 1, 400));
        var fonts = new FontCollection { SystemFonts = provider };
        Assert.Equal("Noto Sans", fonts.Match(new FontQuery("Noto Sans"))!.Descriptor.FamilyName);
        Assert.NotNull(fonts.Fallback('Ж', new FontQuery("Missing"), null));
    }

    [Fact]
    public void No_native_service_means_the_default_provider()
    {
        Assert.Same(SystemFonts.Default, SystemFonts.CreateProvider(null));
        Assert.NotSame(SystemFonts.Default, SystemFonts.CreateProvider(new StubNative()));
    }

    [Fact]
    public void Platform_outlines_take_glyphs_and_advances_from_the_platform_source()
    {
        var file = new SystemFontFile(NotoPath, platformOutlines: true);
        var fonts = Collection(new StubNative { Family = _ => file, GlyphSource = new FixedAdvanceSource() });
        var face = Assert.IsType<OpenTypeFace>(fonts.Match(new FontQuery("system-ui")));
        Assert.Equal(OutlineFormat.Platform, face.OutlineFormat);
        Assert.True(face.TryGetGlyph('A', out var glyph));
        Assert.Equal(1234, face.GetAdvance(glyph));
    }

    [Fact]
    public void Platform_outlines_keep_the_engine_face_when_no_source_is_available()
    {
        var file = new SystemFontFile(NotoPath, platformOutlines: true);
        var fonts = Collection(new StubNative { Family = _ => file });
        var face = Assert.IsType<OpenTypeFace>(fonts.Match(new FontQuery("system-ui")));
        Assert.Equal(OutlineFormat.TrueType, face.OutlineFormat);
    }

    [Fact]
    public void Fallback_prefers_system_family_named_in_query_before_native_character_fallback()
    {
        // CSS font-family 显式列出的系统字体族（例如 "Geist", "PingFang SC", "Microsoft YaHei"）
        // 在缺字回退时应优先于操作系统的无族名默认回退（避免英文系统对汉字混用日/中字体）。
        var native = new StubNative
        {
            Family = name => name == "Preferred Fallback" ? new SystemFontFile(NotoPath) : null,
            Character = _ => new SystemFontFile(AbelPath),
        };
        var fonts = Collection(native);
        fonts.Register(TestFonts.Bytes(TestFonts.Abel));

        var query = new FontQuery(new[] { "Abel", "Preferred Fallback" });
        var face = fonts.Fallback('Ж', query, "en-US");
        Assert.NotNull(face);
        Assert.Equal("Noto Sans", face!.Descriptor.FamilyName);
        Assert.Empty(native.Fallbacks);
    }

    [Fact]
    public void Hiding_outline_tables_keeps_the_rest_of_the_font()
    {
        var data = File.ReadAllBytes(NotoPath);
        FontFileData.HideOutlineTables(data, 0);
        var face = OpenTypeFace.Load(data);
        Assert.Equal(OutlineFormat.None, face.OutlineFormat);
        Assert.True(face.TryGetGlyph('A', out _));
        // 损坏的数据不改写、不抛出
        FontFileData.HideOutlineTables(new byte[] { 1, 2, 3 }, 0);
        FontFileData.HideOutlineTables("ttcf\0\0\0\0\0\0\0\u0001"u8.ToArray(), 5);
    }
}
