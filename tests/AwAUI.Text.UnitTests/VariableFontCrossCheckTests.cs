using AwAUI.Text.OpenType;
using AwAUI.Text.Shaping;
using static AwAUI.Text.UnitTests.VariationTestTables;

namespace AwAUI.Text.UnitTests;

/// <summary>
/// fontTools varLib 生成的可变字体（AwATest-Var*，见 build_variable_fonts.py）：期望值来自 HarfBuzz 15.1
/// （hb-shape --font-funcs=ot --variations=…）。
/// </summary>
public class VariableFontCrossCheckTests
{
    public const string TrueTypeVar = "AwATest-Var.ttf";
    public const string Cff2Var = "AwATest-VarCff2.otf";

    static FontVariation Variation(float weight, float width) =>
        new(new VariationSetting(Wght, weight), new VariationSetting(OpenTypeTag.Make("wdth"), width));

    static byte[] Without(string file, params string[] tags)
    {
        var tables = SyntheticFont.ReadTables(TestFonts.Bytes(file));
        foreach (var tag in tags) Assert.True(tables.Remove(tag));
        return SyntheticFont.Assemble(tables);
    }

    public static TheoryData<float, float, float[]> Advances => new()
    {
        { 400, 100, new float[] { 600, 640, 560, 250 } },
        { 900, 100, new float[] { 720, 760, 680, 370 } },
        { 100, 100, new float[] { 528, 568, 488, 178 } },
        { 650, 100, new float[] { 672, 712, 632, 322 } },
        { 775, 110, new float[] { 749, 776, 696, 386 } },
    };

    static void AssertAdvances(OpenTypeFace face, float weight, float width, float[] expected)
    {
        var run = OpenTypeShaper.Instance.Shape(new ShapeRequest("ABC ", face, 1000) { Variation = Variation(weight, width) });
        Assert.Equal(expected, run.Advances.ToArray().Select(a => a.X).ToArray());
    }

    [Theory]
    [MemberData(nameof(Advances))]
    public void Advances_match_harfbuzz(float weight, float width, float[] expected)
    {
        AssertAdvances(TestFonts.Load(TrueTypeVar), weight, width, expected);
        AssertAdvances(TestFonts.Load(Cff2Var), weight, width, expected);
    }

    [Theory]
    [MemberData(nameof(Advances))]
    public void Gvar_phantom_points_match_hvar(float weight, float width, float[] expected) =>
        AssertAdvances(OpenTypeFace.Load(Without(TrueTypeVar, "HVAR")), weight, width, expected);

    // 与 hb-info --list-metrics --variations=wght=… 一致
    [Theory]
    [InlineData(400, 800, -200, 0, 500, 700, -100, 50, 300, 50, 900, -250)]
    [InlineData(900, 850, -220, 10, 520, 710, -120, 80, 315, 75, 960, -280)]
    [InlineData(100, 770, -188, -6, 488, 694, -88, 32, 291, 35, 864, -232)]
    public void Metrics_follow_mvar(float weight, int ascender, int descender, int lineGap, int xHeight, int capHeight,
        int underlinePosition, int underlineThickness, int strikeoutPosition, int strikeoutThickness, int winAscender, int winDescender)
    {
        foreach (var file in new[] { TrueTypeVar, Cff2Var })
        {
            var face = TestFonts.Load(file);
            var variation = Variation(weight, 100);
            foreach (var m in new[] { face.GetMetrics(variation), face.WithVariations(variation).Metrics })
            {
                Assert.Equal((ascender, descender, lineGap), (m.Ascender, m.Descender, m.LineGap));
                Assert.Equal((xHeight, capHeight), (m.XHeight, m.CapHeight));
                Assert.Equal((underlinePosition, underlineThickness), (m.UnderlinePosition, m.UnderlineThickness));
                Assert.Equal((strikeoutPosition, strikeoutThickness), (m.StrikeoutPosition, m.StrikeoutThickness));
                Assert.Equal((winAscender, winDescender), (m.Win.Ascender, m.Win.Descender));
            }
            Assert.Equal(800, face.Metrics.Ascender);
        }
    }

    [Fact]
    public void Truncated_mvar_keeps_default_metrics()
    {
        var tables = SyntheticFont.ReadTables(TestFonts.Bytes(TrueTypeVar));
        var mvar = tables["MVAR"];
        for (int length = 0; length < mvar.Length; length++)
        {
            tables["MVAR"] = mvar.AsSpan(0, length).ToArray();
            var m = OpenTypeFace.Load(SyntheticFont.Assemble(tables)).GetMetrics(Variation(900, 100));
            Assert.InRange(m.Ascender, 800, 850);
        }
    }

    [Fact]
    public void Layout_uses_varied_metrics_and_advances_without_leaking_into_the_default_instance()
    {
        var face = TestFonts.Load(TrueTypeVar);
        var fonts = new FontCollection();
        fonts.Register(face);
        var engine = new DefaultTextEngine(fonts, defaultFontFamilies: new[] { face.Descriptor.FamilyName });
        (float Width, float Height) Measure(float weight)
        {
            var style = new TextStyle { FontSize = 1000, Variation = weight == 400 ? default : Variation(weight, 100) };
            var layout = engine.CreateLayout("ABC", new ParagraphStyle { TextStyle = style }, float.PositiveInfinity);
            return (layout.MaxIntrinsicWidth, layout.Height);
        }
        var normal = Measure(400);
        Assert.Equal((1800f, 1000f), normal);
        Assert.Equal((2160f, 1080f), Measure(900));
        Assert.Equal(normal, Measure(400));
    }
}
