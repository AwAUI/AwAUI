using System.Globalization;
using AwAUI.Graphics;
using AwAUI.Text.OpenType;
using static AwAUI.Text.UnitTests.VariationTestTables;

namespace AwAUI.Text.UnitTests;

/// <summary>CFF2 blend / vsindex 的增量求值；期望边界由 fontTools 插值得到（Expected/dump_variable_outlines.py）。</summary>
public class VariableCffTests
{
    const string Blend = "AwATest-Cff2.otf";

    static FontVariation Variation(float weight, float width) => width == 0 ? Weight(weight)
        : new(new VariationSetting(Wght, weight), new VariationSetting(OpenTypeTag.Make("wdth"), width));

    [Fact]
    public void Glyph_bounds_match_fonttools_at_all_coordinates()
    {
        var faces = new Dictionary<string, OpenTypeFace>();
        int count = 0;
        foreach (var line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Expected", "AwATest-variable-outlines.txt")))
        {
            var p = line.Split(' ');
            float N(int i) => float.Parse(p[i], CultureInfo.InvariantCulture);
            if (!faces.TryGetValue(p[0], out var face)) faces[p[0]] = face = TestFonts.Load(p[0]);
            var variation = Variation(N(1), N(2));
            Assert.True(face.TryGetGlyphBounds((ushort)N(3), variation, out var bounds), line);
            float[] actual = { bounds.Left, -bounds.Bottom, bounds.Right, -bounds.Top };
            for (int i = 0; i < 4; i++) Assert.True(Math.Abs(actual[i] - N(4 + i)) <= 0.05f, $"{line}: {string.Join(' ', actual)}");

            var path = new PathBuilder();
            Assert.True(face.GetOutline((ushort)N(3), variation, path));
            count++;
        }
        Assert.True(count >= 40);
    }

    [Fact]
    public void Default_instance_outline_is_unaffected_by_previous_varied_decodes()
    {
        var face = TestFonts.Load(Blend);
        Assert.True(face.TryGetGlyphBounds(2, out var before));
        Assert.True(face.TryGetGlyphBounds(2, Weight(900), out var bold));
        Assert.True(face.TryGetGlyphBounds(2, out var after));
        Assert.NotEqual(before, bold);
        Assert.Equal(before, after);
        Assert.True(face.WithVariations(Weight(900)).TryGetGlyphBounds(2, out var bound));
        Assert.Equal(bold, bound);
    }

    [Fact]
    public void Corrupted_variation_store_never_escapes_as_an_exception()
    {
        var tables = SyntheticFont.ReadTables(TestFonts.Bytes(Blend));
        var good = tables["CFF2"];
        for (int i = 0; i < good.Length; i++)
            foreach (byte value in new byte[] { 0, 0x7F, 0xFF })
            {
                var bad = (byte[])good.Clone();
                bad[i] = value;
                tables["CFF2"] = bad;
                var face = OpenTypeFace.Load(SyntheticFont.Assemble(tables, 0x4F54544F));
                for (ushort g = 0; g < 5; g++) face.TryGetGlyphBounds(g, Weight(900), out _);
            }
    }
}
