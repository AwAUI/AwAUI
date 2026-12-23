using AwAUI.Graphics;
using AwAUI.Text.OpenType;
using AwAUI.Text.Shaping;
using static AwAUI.Text.UnitTests.VariationTestTables;

namespace AwAUI.Text.UnitTests;

/// <summary>可变字体的水平步进：'HVAR'、'gvar' 幻影点回退、缓存与损坏数据。</summary>
public class VariableAdvanceTests
{
    const ushort A = 1, B = 2;

    static SyntheticFont Font()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 400)), 600);
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 400)), 700);
        sf.Cmap = SyntheticFont.CmapFormat4(('A', A), ('B', B));
        sf.ExtraTables["fvar"] = WeightFvar();
        return sf;
    }

    // 增量行：(wght=900, wght=100)
    static byte[] Store(params int[][] rows) => VariationTestTables.Store(1, MinMaxRegions, (new[] { 0, 1 }, rows));

    static OpenTypeFace HvarFace(byte[]? map = null, byte[]? store = null)
    {
        var sf = Font();
        sf.ExtraTables["HVAR"] = Hvar(store ?? Store(new[] { 0, 0 }, new[] { 200, -100 }, new[] { 51, -31 }), map);
        return OpenTypeFace.Load(sf.Build());
    }

    static float[] Advances(FontFace face, string text, FontVariation variation) =>
        OpenTypeShaper.Instance.Shape(new ShapeRequest(text, face, 1000) { Variation = variation }).Advances.ToArray()
            .Select(a => a.X).ToArray();

    [Theory]
    [InlineData(400, 600, 700)]    // 默认实例
    [InlineData(900, 800, 751)]    // 最大
    [InlineData(100, 500, 669)]    // 最小
    [InlineData(650, 700, 726)]    // 中间：25.5 向上取整
    [InlineData(5000, 800, 751)]   // 超出范围夹紧
    public void Hvar_varies_advances_with_coordinates(float weight, int a, int b)
    {
        var face = HvarFace();
        var v = Weight(weight);
        Assert.Equal(a, face.GetAdvance(A, v));
        Assert.Equal(b, face.GetAdvance(B, v));
        Assert.Equal(new float[] { a, b }, Advances(face, "AB", v));
        // 静态接口保持默认实例
        Assert.Equal(600, face.GetAdvance(A));
        Assert.Equal(new float[] { 600, 700 }, Advances(face, "AB", default));
    }

    [Fact]
    public void Hvar_uses_avar_mapped_coordinates()
    {
        var sf = Font();
        var avar = new BeWriter();
        avar.U16(1).U16(0).U16(0).U16(1).U16(4);
        foreach (var (from, to) in new[] { (-1f, -1f), (0f, 0f), (0.5f, 0.8f), (1f, 1f) }) avar.F2Dot14(from).F2Dot14(to);
        sf.ExtraTables["avar"] = avar.ToArray();
        sf.ExtraTables["HVAR"] = Hvar(Store(new[] { 0, 0 }, new[] { 100, 0 }, new[] { 0, 0 }));
        var face = OpenTypeFace.Load(sf.Build());
        Assert.Equal(680, face.GetAdvance(A, Weight(650)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Hvar_advance_mapping_repeats_the_last_entry(int format)
    {
        // 字形 0 → 行 1，字形 1 及之后 → 行 0
        var face = HvarFace(DeltaSetIndexMap(format, 4, 2, (0, 1), (0, 0)), Store(new[] { 10, 0 }, new[] { 20, 0 }));
        Assert.Equal(520, face.GetAdvance(0, Weight(900)));
        Assert.Equal(610, face.GetAdvance(A, Weight(900)));
        Assert.Equal(710, face.GetAdvance(B, Weight(900)));
    }

    [Fact]
    public void Hvar_out_of_range_indices_mean_no_delta()
    {
        var face = HvarFace(DeltaSetIndexMap(0, 16, 4, (7, 0), (0, 99), (0xFFFF, 0xFFFF)));
        for (ushort g = 0; g < 3; g++) Assert.Equal(face.GetAdvance(g), face.GetAdvance(g, Weight(900)));
    }

    static OpenTypeFace GvarFace(byte[]? hvar = null)
    {
        var sf = Font();
        // 点序：4 个轮廓点 + 左、右、上、下幻影点
        sf.ExtraTables["gvar"] = Gvar(
            Array.Empty<(float, int[])>(),
            new[] { (1f, new[] { 0, 0, 0, 0, 20, 220, 0, 0 }), (-1f, new[] { 0, 0, 0, 0, 0, -100, 0, 0 }) },
            Array.Empty<(float, int[])>());
        if (hvar is not null) sf.ExtraTables["HVAR"] = hvar;
        return OpenTypeFace.Load(sf.Build());
    }

    [Fact]
    public void Without_hvar_advances_and_origin_come_from_gvar_phantom_points()
    {
        var face = GvarFace();
        Assert.Equal(800, face.GetAdvance(A, Weight(900)));
        Assert.Equal(500, face.GetAdvance(A, Weight(100)));
        Assert.Equal(700, face.GetAdvance(A, Weight(650)));
        Assert.Equal(700, face.GetAdvance(B, Weight(900)));
        Assert.Equal(600, face.GetAdvance(A));
        // 左侧幻影点右移 20：原点随之移动，轮廓相对原点左移
        Assert.True(face.TryGetGlyphBounds(A, Weight(900), out var bounds));
        Assert.Equal(-20f, bounds.Left, 3);
        var path = new PathBuilder();
        Assert.True(face.GetOutline(A, Weight(900), path));
        Assert.Equal(-20f, path.ToPath().Bounds.Left, 3);
    }

    [Fact]
    public void Composite_with_use_my_metrics_takes_the_component_phantom_points()
    {
        var sf = Font();
        int composite = sf.AddGlyph(SyntheticFont.Composite(new Component(A, 0, 0, ExtraFlags: 0x0200)), 600);
        sf.ExtraTables["gvar"] = Gvar(
            Array.Empty<(float, int[])>(),
            new[] { (1f, new[] { 0, 0, 0, 0, 0, 200, 0, 0 }) },
            Array.Empty<(float, int[])>(),
            Array.Empty<(float, int[])>());
        var face = OpenTypeFace.Load(sf.Build());
        Assert.Equal(800, face.GetAdvance((ushort)composite, Weight(900)));
    }

    [Fact]
    public void Hvar_takes_precedence_over_gvar_and_a_broken_hvar_falls_back()
    {
        var hvar = Hvar(Store(new[] { 0, 0 }, new[] { 5, 0 }, new[] { 0, 0 }));
        Assert.Equal(605, GvarFace(hvar).GetAdvance(A, Weight(900)));
        Assert.Equal(800, GvarFace(hvar.AsSpan(0, hvar.Length - 1).ToArray()).GetAdvance(A, Weight(900)));
    }

    [Fact]
    public void Fonts_without_variation_data_keep_static_advances()
    {
        var face = OpenTypeFace.Load(Font().Build());
        Assert.Equal(600, face.GetAdvance(A, Weight(900)));

        var noFvar = Font();
        noFvar.ExtraTables.Remove("fvar");
        noFvar.ExtraTables["HVAR"] = Hvar(Store(new[] { 0, 0 }, new[] { 200, 0 }));
        Assert.Equal(600, OpenTypeFace.Load(noFvar.Build()).GetAdvance(A, Weight(900)));
    }

    [Fact]
    public void Truncated_or_corrupted_hvar_never_escapes_as_an_exception()
    {
        var good = Hvar(Store(new[] { 0, 0 }, new[] { 200, -100 }, new[] { 50, -30 }), DeltaSetIndexMap(0, 4, 1, (0, 0), (0, 1), (0, 2)));
        var sf = Font();
        void Check(byte[] table)
        {
            sf.ExtraTables["HVAR"] = table;
            var face = OpenTypeFace.Load(sf.Build());
            for (ushort g = 0; g < 4; g++)
            {
                _ = face.GetAdvance(g, Weight(900));
                _ = face.GetAdvance(g, Weight(100));
            }
        }
        for (int length = 0; length < good.Length; length++) Check(good.AsSpan(0, length).ToArray());
        for (int i = 0; i < good.Length; i++)
            foreach (byte value in new byte[] { 0, 1, 0x7F, 0xFF })
            {
                var bad = (byte[])good.Clone();
                bad[i] = value;
                Check(bad);
            }
    }

    [Fact]
    public void Region_axis_count_must_match_fvar()
    {
        var store = VariationTestTables.Store(2, new[] { new[] { (0f, 1f, 1f), (0f, 0f, 0f) } }, (new[] { 0 }, new[] { new[] { 100 } }));
        Assert.Equal(600, HvarFace(store: store).GetAdvance(0 + A, Weight(900)));
    }

    [Fact]
    public void Shape_cache_and_ascii_layout_do_not_mix_instances()
    {
        var face = HvarFace();
        var engine = new DefaultTextEngine(new FontCollection());
        ShapedRun Shape(FontVariation v) => engine.ShapeWord("AB".AsMemory(), face, 1000, false, AwAUI.Unicode.Script.Latin, null, v, null);
        foreach (var weight in new float[] { 400, 900, 100, 900, 400, 100 })
        {
            var expected = weight switch { 900 => 800f, 100 => 500f, _ => 600f };
            Assert.Equal(expected, Shape(weight == 400 ? default : Weight(weight)).Advances[0].X);
        }
    }

    [Fact]
    public void Bound_variation_face_shapes_like_an_explicit_variation()
    {
        var face = HvarFace();
        var bold = face.WithVariations(Weight(900));
        Assert.Equal(800, bold.GetAdvance(A));
        var run = OpenTypeShaper.Instance.Shape(new ShapeRequest("A", bold, 1000));
        Assert.Same(bold, run.Face);
        Assert.Equal(800, run.Advances[0].X);
        Assert.Equal(500, Advances(bold, "A", Weight(100))[0]);
        Assert.Equal(800, BasicTextShaper.Instance.Shape(new ShapeRequest("A", bold, 1000)).Advances[0].X);
        Assert.Equal(800, BasicTextShaper.Instance.Shape(new ShapeRequest("A", face, 1000) { Variation = Weight(900) }).Advances[0].X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cached_varied_advances_do_not_allocate(bool gvar)
    {
        var face = gvar ? GvarFace() : HvarFace();
        var v = Weight(900);
        int Sum()
        {
            int total = 0;
            for (int i = 0; i < 1000; i++) total += face.GetAdvance((ushort)(i % 3), v) + face.GetAdvance((ushort)(i % 3));
            return total;
        }
        Sum();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Sum();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
