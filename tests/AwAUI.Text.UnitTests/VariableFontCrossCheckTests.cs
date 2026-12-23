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
}
