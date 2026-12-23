using System.Buffers.Binary;
using AwAUI.Text.OpenType;
using AwAUI.Text.Shaping;
using AwAUI.Unicode;
using static AwAUI.Text.UnitTests.VariationTestTables;

namespace AwAUI.Text.UnitTests;

/// <summary>
/// GSUB / GPOS FeatureVariations。AwATest-Var*：设计字重 ≥ 650 时 D → D.heavy，C A 的字距由 −50 变为 −200；
/// 期望值来自 HarfBuzz 15.1（hb-shape --font-funcs=ot --variations=wght=…）。
/// </summary>
public class VariableFeatureTests
{
    const ushort A = 2, C = 4, D = 5, DHeavy = 6;

    static ShapedRun Shape(FontFace face, float weight, FontFeature[]? features = null) =>
        OpenTypeShaper.Instance.Shape(new ShapeRequest("DCA", face, 1000)
        {
            Script = Script.Latin,
            Variation = weight == 400 ? default : Weight(weight),
            Features = features,
        });

    static void AssertRun(ShapedRun run, ushort first, params float[] advances)
    {
        Assert.Equal(new[] { first, C, A }, run.Glyphs.ToArray());
        Assert.Equal(advances, run.Advances.ToArray().Select(a => a.X).ToArray());
    }

    [Theory]
    [InlineData(VariableFontCrossCheckTests.TrueTypeVar)]
    [InlineData(VariableFontCrossCheckTests.Cff2Var)]
    public void Matches_harfbuzz_and_plans_are_cached_per_variation(string file)
    {
        var face = TestFonts.Load(file);
        // 交替取值：整形计划缓存（含线程内快速路径、带特性设置的路径）不能串用
        FontFeature[] features = { new("liga", 1) };
        for (int round = 0; round < 3; round++)
            foreach (var f in new[] { null, features })
            {
                AssertRun(Shape(face, 400, f), D, 580, 510, 600);
                AssertRun(Shape(face, 900, f), DHeavy, 820, 480, 720);
                AssertRun(Shape(face, 500, f), D, 609, 539, 629);
                AssertRun(Shape(face, 650, f), DHeavy, 772, 432, 672);
                AssertRun(Shape(face, 640, f), DHeavy, 769, 429, 669);
                AssertRun(Shape(face, 100, f), D, 508, 438, 528);
            }
        AssertRun(Shape(face.WithVariations(Weight(900)), 400), DHeavy, 820, 480, 720);
    }

    [Fact]
    public void Boundary_kerning_uses_the_varied_lookups()
    {
        var face = TestFonts.Load(VariableFontCrossCheckTests.TrueTypeVar);
        float Kern(FontVariation v) => OpenTypeShaper.Instance.GetBoundaryKerning(
            new ShapeRequest("", face, 1000) { Script = Script.Latin, Variation = v }, C, A);
        Assert.Equal(-50, Kern(default));
        Assert.Equal(-200, Kern(Weight(900)));
        Assert.Equal(-50, Kern(default));
    }

    [Fact]
    public void Ascii_layout_of_the_default_instance_is_not_affected()
    {
        var face = TestFonts.Load(VariableFontCrossCheckTests.TrueTypeVar);
        var fonts = new FontCollection();
        fonts.Register(face);
        var engine = new DefaultTextEngine(fonts, defaultFontFamilies: new[] { face.Descriptor.FamilyName });
        float Width(FontVariation v) => engine.CreateLayout("DCA",
            new ParagraphStyle { TextStyle = new TextStyle { FontSize = 1000, Variation = v } }, float.PositiveInfinity).MaxIntrinsicWidth;
        Assert.Equal(1690, Width(default));
        Assert.Equal(2020, Width(Weight(900)));
        Assert.Equal(1690, Width(default));
    }

    static int FeatureVariationsOffset(byte[] table) => BinaryPrimitives.ReadInt32BigEndian(table.AsSpan(10));

    static OpenTypeFace LoadWith(Action<Dictionary<string, byte[]>> edit)
    {
        var tables = SyntheticFont.ReadTables(TestFonts.Bytes(VariableFontCrossCheckTests.TrueTypeVar));
        edit(tables);
        return OpenTypeFace.Load(SyntheticFont.Assemble(tables));
    }

    /// <summary>第一条记录的第一个条件在表中的偏移。</summary>
    static int FirstCondition(byte[] table)
    {
        int variations = FeatureVariationsOffset(table);
        int set = variations + BinaryPrimitives.ReadInt32BigEndian(table.AsSpan(variations + 8));
        return set + BinaryPrimitives.ReadInt32BigEndian(table.AsSpan(set + 2));
    }

    [Fact]
    public void Zero_coordinates_match_feature_variations_in_shaping_kerning_and_ascii_layout()
    {
        // 把两张表的条件改成仅匹配归一化坐标 0，覆盖默认实例与显式指定默认字重两条路径。
        var face = LoadWith(t =>
        {
            foreach (string tag in new[] { "GSUB", "GPOS" })
                t[tag].AsSpan(FirstCondition(t[tag]) + 4, 4).Clear();
        });
        var fonts = new FontCollection();
        fonts.Register(face);
        var engine = new DefaultTextEngine(fonts, defaultFontFamilies: new[] { face.Descriptor.FamilyName });
        foreach (var variation in new[] { default(FontVariation), Weight(400) })
        {
            var request = new ShapeRequest("DCA", face, 1000) { Script = Script.Latin, Variation = variation };
            AssertRun(OpenTypeShaper.Instance.Shape(request), DHeavy, 700, 360, 600);
            Assert.Equal(-200, OpenTypeShaper.Instance.GetBoundaryKerning(request, C, A));
            var style = new ParagraphStyle { TextStyle = new TextStyle { FontSize = 1000, Variation = variation } };
            Assert.Equal(1660, engine.CreateLayout("DCA", style, float.PositiveInfinity).MaxIntrinsicWidth);
            Assert.Equal(960, engine.CreateLayout("CA", style, float.PositiveInfinity).MaxIntrinsicWidth);
            AssertRun(Shape(face, 100), D, 508, 438, 528);
        }
    }

    [Theory]
    [InlineData("unknown-format")]
    [InlineData("axis-out-of-range")]
    public void Unsatisfiable_conditions_keep_the_default_features(string kind)
    {
        var face = LoadWith(t =>
        {
            int condition = FirstCondition(t["GPOS"]);
            // 不存在的轴按坐标 0 求值：不在 [0.5, 1] 内
            t["GPOS"][condition + (kind == "unknown-format" ? 1 : 3)] = 9;
        });
        AssertRun(Shape(face, 900), DHeavy, 820, 630, 720);
    }

    [Theory]
    [InlineData("GSUB")]
    [InlineData("GPOS")]
    public void Corrupted_feature_variations_never_escape_as_an_exception(string tag)
    {
        var good = SyntheticFont.ReadTables(TestFonts.Bytes(VariableFontCrossCheckTests.TrueTypeVar))[tag];
        for (int length = FeatureVariationsOffset(good); length < good.Length; length++)
            Shape(LoadWith(t => t[tag] = good.AsSpan(0, length).ToArray()), 900);
        for (int i = 10; i < good.Length; i++)
            foreach (byte value in new byte[] { 0, 1, 0x7F, 0xFF })
                Shape(LoadWith(t => { t[tag] = (byte[])good.Clone(); t[tag][i] = value; }), 900);
    }
}
