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

    static readonly StubFace s_text = new("Text", false, 'a', '1', 0x2764, 0x20E3);
    static readonly StubFace s_color = new("Color", true, '1', 0x2764, 0x1F525, 0x20E3);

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
}
