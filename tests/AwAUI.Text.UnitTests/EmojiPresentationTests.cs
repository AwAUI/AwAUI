using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text.OpenType;
using AwAUI.Text.Testing;
using AwAUI.Text.UnitTests.Layout;

namespace AwAUI.Text.UnitTests;

/// <summary>Emoji 回退族名与表现形式选择符 U+FE0F / U+FE0E 的字型选择（#174）。</summary>
public class EmojiPresentationTests
{
    /// <summary>覆盖给定码点的方块字型；<paramref name="color"/> 为 true 时声明 COLR 表。</summary>
    sealed class StubFace(string family, bool color, params int[] codePoints) : FontFace
    {
        readonly BoxFontFace _box = new(family, coverage: cp => Array.IndexOf(codePoints, cp) >= 0);
        public override FontDescriptor Descriptor => _box.Descriptor;
        public override FontMetrics Metrics => _box.Metrics;
        public override int GlyphCount => _box.GlyphCount;
        public override OutlineFormat OutlineFormat => _box.OutlineFormat;
        public override IReadOnlyList<VariationAxis> Axes => _box.Axes;
        public override ReadOnlyMemory<byte> GetTable(uint tag) => color && tag == OpenTypeTag.Colr ? new byte[14] : default;
        public override bool TryGetGlyph(int codePoint, out ushort glyph) => _box.TryGetGlyph(codePoint, out glyph);
        public override int GetAdvance(ushort glyph) => _box.GetAdvance(glyph);
        public override bool GetOutline(ushort glyph, in FontVariation variation, PathBuilder sink, in Matrix3x2 transform) =>
            _box.GetOutline(glyph, variation, sink, transform);
        public override GlyphImage? GetColorGlyph(ushort glyph, float size) => null;
    }

    static readonly DirectorySystemFontProvider s_provider = new(Array.Empty<string>());

    [Theory]
    [InlineData(0x00A9)]
    [InlineData(0x203C)]
    [InlineData(0x231A)]
    [InlineData(0x2600)]
    [InlineData(0x2708)]
    [InlineData(0x2764)]
    [InlineData(0x2B50)]
    [InlineData(0x1F600)]
    public void Emoji_code_points_fall_back_to_emoji_families(int codePoint) =>
        Assert.Contains("Noto Color Emoji", s_provider.GetFallbackFamilies(codePoint, null));

    [Theory]
    [InlineData('1')]
    [InlineData('#')]
    [InlineData(0x2190)]   // ← 不是 emoji
    [InlineData(0x2211)]   // ∑
    public void Ordinary_symbols_do_not_ask_for_emoji_families(int codePoint) =>
        Assert.Empty(s_provider.GetFallbackFamilies(codePoint, null));

    static readonly StubFace s_text = new("Text", false, 'a', '1', 0x261D, 0x2764, 0x2B50, 0x2B55, 0x20E3, 0x1F3FD);
    static readonly StubFace s_color = new("Color", true, '1', 0x261D, 0x2764, 0x2B50, 0x2B55, 0x1F3FD, 0x1F525, 0x1F600, 0x20E3);

    static readonly string[] s_colorFirst = { "Color", "Text" };

    static string[] Families(string text, string[]? families = null, bool withColor = true)
    {
        var engine = new TestTextEngine();
        engine.Collection.Register(s_text);
        if (withColor) engine.Collection.Register(s_color);
        var style = new ParagraphStyle { TextStyle = new TextStyle { FontFamilies = families ?? new[] { "Text" }, FontSize = 10 } };
        var layout = engine.CreateLayout(text, style, float.PositiveInfinity);
        return Kit.Record(layout).Glyphs.Select(g => g.Run.Face.Descriptor.FamilyName).ToArray();
    }

    [Fact]
    public void Emoji_selector_prefers_the_color_font_even_when_the_primary_has_a_text_glyph()
    {
        Assert.Equal(new[] { "Text" }, Families("a\u2764a"));
        Assert.Equal(new[] { "Text", "Color", "Text" }, Families("a\u2764\uFE0Fa"));
        Assert.Equal(new[] { "Text", "Color" }, Families("a1\uFE0F\u20E3"));                     // 键帽
        Assert.Equal(new[] { "Text", "Color" }, Families("a\u2764\uFE0F\u200D\U0001F525"));      // ZWJ 序列
    }

    [Fact]
    public void Text_selector_avoids_the_color_font()
    {
        Assert.Equal(new[] { "Color" }, Families("\u2764", s_colorFirst));
        Assert.Equal(new[] { "Text" }, Families("\u2764\uFE0E", s_colorFirst));
        Assert.Equal(new[] { "Color", "Text" }, Families("\u2764\uFE0F\u2764\uFE0E", s_colorFirst));
    }

    [Fact]
    public void Selector_without_a_matching_font_or_emoji_base_keeps_the_primary()
    {
        Assert.Equal(new[] { "Text" }, Families("\u2764\uFE0F", withColor: false));
        Assert.Equal(new[] { "Text" }, Families("a\uFE0F"));
    }

    [Fact]
    public void Emoji_presentation_defaults_to_color_font_and_respects_text_selector()
    {
        // 裸 Emoji_Presentation=Yes（⭐ / ⭕ / 😀）即使主字体覆盖也优先选用彩色字体（#248）
        Assert.Equal(new[] { "Text", "Color", "Text" }, Families("a\u2B50a"));
        Assert.Equal(new[] { "Text", "Color", "Text" }, Families("a\u2B55a"));
        Assert.Equal(new[] { "Text", "Color", "Text" }, Families("a\U0001F600a"));
        // 肤色修饰序列（Emoji_Presentation=No 基字符 + 肤色修饰符，UTS #51 ED-13）默认彩色表现
        Assert.Equal(new[] { "Text", "Color", "Text" }, Families("a\u261D\U0001F3FDa"));
        // 显式 U+FE0E 仍强制选单色字体
        Assert.Equal(new[] { "Text" }, Families("\u2B50\uFE0E", s_colorFirst));
        Assert.Equal(new[] { "Text" }, Families("\u2B55\uFE0E", s_colorFirst));
        // 无彩色字体时正常回退到单色字体不缺字
        Assert.Equal(new[] { "Text" }, Families("a\u2B50\u2B55a", withColor: false));
    }

    sealed class MockNativeEmojiProvider(string monoPath, string colorPath) : SystemFontProvider
    {
        public int FontFilesAccessed { get; private set; }

        public override IReadOnlyList<string> FontFiles
        {
            get
            {
                FontFilesAccessed++;
                return Array.Empty<string>();
            }
        }

        public override IReadOnlyList<string> GetFallbackFamilies(int codePoint, string? locale) =>
            new[] { "Mock Color Emoji" };

        public override bool TryMatchFont(string familyName, int weight, FontStyle style, out SystemFontFile font)
        {
            if (familyName == "Mock Color Emoji")
            {
                font = new SystemFontFile(colorPath);
                return true;
            }
            font = default;
            return false;
        }

        public override bool TryMatchFallbackFont(int codePoint, string? locale, int weight, FontStyle style, out SystemFontFile font)
        {
            // 复现 Windows DirectWrite：对裸 U+2B50 / U+2B55 返回单色符号字体，对 U+1F600 返回彩色表情字体
            if (codePoint is 0x2B50 or 0x2B55 or 0x2764)
            {
                font = new SystemFontFile(monoPath);
                return true;
            }
            if (codePoint == 0x1F600)
            {
                font = new SystemFontFile(colorPath);
                return true;
            }
            font = default;
            return false;
        }
    }

    static byte[] BuildMinimalFont(string family, bool color, params int[] codePoints)
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        var entries = new List<(int Cp, int Gid)>(codePoints.Length);
        foreach (int cp in codePoints.OrderBy(c => c))
        {
            int gid = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 500)), 600);
            entries.Add((cp, gid));
        }
        // cmap format 12（支持 BMP 与 U+1F600 等辅助平面码点）
        var sub = new BeWriter();
        sub.U16(12).U16(0).U32((uint)(16 + entries.Count * 12)).U32(0).U32((uint)entries.Count);
        foreach (var (cp, gid) in entries) sub.U32((uint)cp).U32((uint)cp).U32((uint)gid);
        sf.Cmap = SyntheticFont.CmapWith((3, 10, sub.ToArray()));
        // name 表（nameID 1：族名，UTF-16BE）
        var strBytes = System.Text.Encoding.BigEndianUnicode.GetBytes(family);
        var name = new BeWriter();
        name.U16(0).U16(1).U16(6 + 12)
            .U16(3).U16(1).U16(0x0409).U16(1).U16(strBytes.Length).U16(0)
            .Bytes(strBytes);
        sf.ExtraTables["name"] = name.ToArray();
        if (color) sf.ExtraTables["COLR"] = new byte[14];
        return sf.Build();
    }

    [Fact]
    public void Native_monochrome_fallback_is_rejected_for_bare_emoji_presentation()
    {
        string dir = Path.Combine(Path.GetTempPath(), "awaui-emoji-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string monoPath = Path.Combine(dir, "MockSymbol.ttf");
            string colorPath = Path.Combine(dir, "MockColorEmoji.ttf");
            File.WriteAllBytes(monoPath, BuildMinimalFont("Mock Symbol", color: false, 0x2764, 0x2B50, 0x2B55));
            File.WriteAllBytes(colorPath, BuildMinimalFont("Mock Color Emoji", color: true, 0x2764, 0x2B50, 0x2B55, 0x1F600));

            var provider = new MockNativeEmojiProvider(monoPath, colorPath);
            var fonts = new FontCollection { SystemFonts = provider };
            fonts.Register(new StubFace("Primary", false, 'a'));
            var engine = new DefaultTextEngine(fonts, defaultFontFamilies: new[] { "Primary" });
            var style = new ParagraphStyle { TextStyle = new TextStyle { FontFamilies = new[] { "Primary" }, FontSize = 10 } };

            string[] RunFamilies(string text) =>
                Kit.Record(engine.CreateLayout(text, style, float.PositiveInfinity))
                    .Glyphs.Select(g => g.Run.Face.Descriptor.FamilyName).ToArray();

            // 原生回退对 ⭐ / ⭕ 返回单色字体时被丢弃，改走彩色表情族
            Assert.Equal(new[] { "Primary", "Mock Color Emoji" }, RunFamilies("a\u2B50"));
            Assert.Equal(new[] { "Primary", "Mock Color Emoji" }, RunFamilies("a\u2B55"));
            // 原生回退对 😀 直接返回彩色字体时直接命中，无需枚举字体目录
            Assert.Equal(new[] { "Primary", "Mock Color Emoji" }, RunFamilies("a\U0001F600"));
            // 显式 U+FE0E 接受单色原生回退
            Assert.Equal(new[] { "Primary", "Mock Symbol" }, RunFamilies("a\u2B50\uFE0E"));
            // 默认文本表现的裸 ❤ 沿用原有单色回退路径
            Assert.Equal(new[] { "Primary", "Mock Symbol" }, RunFamilies("a\u2764"));
            Assert.Equal(0, provider.FontFilesAccessed);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
