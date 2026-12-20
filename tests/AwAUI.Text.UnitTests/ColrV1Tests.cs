using System.Numerics;
using AwAUI.ColorFonts;
using AwAUI.Text.OpenType;
using AwAUI.Tests.Shared;
using P = AwAUI.Tests.Shared.ColrV1TableBuilder;

namespace AwAUI.Text.UnitTests;

/// <summary>
/// COLR v1 解析（src/Shared/OpenType/ColrTables.cs，Text 与 Render 共用）：全部 32 种绘制格式、Var* 格式的默认实例、
/// ClipList、环与深度保护、损坏数据不抛出、前景色标记，以及墨迹包围盒。
/// 真实字体来自 googlefonts/color-fonts（Apache-2.0，见 tests/TestFiles/Fonts/README.md）。
/// </summary>
public class ColrV1Tests
{
    static readonly Lazy<OpenTypeFace> s_static = new(() => OpenTypeFace.Load(System.IO.Path.Combine(TestFonts.FontsDir, "test_glyphs-glyf_colr_1.ttf")));
    static readonly Lazy<OpenTypeFace> s_variable = new(() => OpenTypeFace.Load(System.IO.Path.Combine(TestFonts.FontsDir, "test_glyphs-glyf_colr_1_variable.ttf")));
    static readonly Lazy<OpenTypeFace> s_emoji = new(() => OpenTypeFace.Load(System.IO.Path.Combine(TestFonts.FontsDir, "noto_handwriting-glyf_colr_1.ttf")));

    static OpenTypeFace Static => s_static.Value;
    static OpenTypeFace Variable => s_variable.Value;

    static ColrGlyph V1(OpenTypeFace face, int codePoint)
    {
        Assert.True(face.TryGetGlyph(codePoint, out var g), $"U+{codePoint:X} not mapped");
        var glyph = face.Colr!.GetV1Glyph(g);
        Assert.NotNull(glyph);
        return glyph!;
    }

    static void Walk(ColrPaint? p, Action<ColrPaint> visit, HashSet<ColrPaint> seen)
    {
        if (p is null || !seen.Add(p)) return;
        visit(p);
        switch (p)
        {
            case ColrPaintLayers l: foreach (var c in l.Layers) Walk(c, visit, seen); break;
            case ColrPaintGlyph g: Walk(g.Child, visit, seen); break;
            case ColrPaintColrGlyph cg: Walk(cg.Child, visit, seen); break;
            case ColrPaintTransform t: Walk(t.Child, visit, seen); break;
            case ColrPaintComposite c: Walk(c.Source, visit, seen); Walk(c.Backdrop, visit, seen); break;
        }
    }

    static SortedSet<int> Formats(OpenTypeFace face)
    {
        var formats = new SortedSet<int>();
        var seen = new HashSet<ColrPaint>(ReferenceEqualityComparer.Instance);
        for (int g = 0; g < face.GlyphCount; g++)
            if (face.Colr!.GetV1Glyph((ushort)g) is { } glyph) Walk(glyph.Root, p => formats.Add(p.Format), seen);
        return formats;
    }

    static T Find<T>(ColrPaint root) where T : ColrPaint
    {
        T? found = null;
        Walk(root, p => found ??= p as T, new HashSet<ColrPaint>(ReferenceEqualityComparer.Instance));
        Assert.NotNull(found);
        return found!;
    }

    // ---------------------------------------------------------------- 真实测试字体

    [Fact]
    public void Static_and_variable_test_fonts_cover_all_32_paint_formats()
    {
        var colr = Static.Colr!;
        Assert.Equal(1, colr.Version);
        Assert.Equal(200, colr.V1GlyphCount);
        Assert.Equal(71, colr.V1LayerCount);
        // ClipList 按字形范围存储：13 条 Clip 记录覆盖 172 个字形
        Assert.Equal(13, colr.ClipCount);
        Assert.Equal(172, Enumerable.Range(0, Static.GlyphCount).Count(g => colr.TryGetClipBox((ushort)g, out _)));
        Assert.Equal(1, colr.V0GlyphCount);

        var stat = Formats(Static);
        var var = Formats(Variable);
        Assert.Equal(new[] { 1, 2, 4, 6, 8, 10, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 32 }, stat);
        // 可变字体：全部 Var* 格式（3, 5, …, 31）
        foreach (int f in new[] { 3, 5, 7, 9, 13, 15, 17, 19, 21, 23, 25, 27, 29, 31 }) Assert.Contains(f, var);
        var union = new SortedSet<int>(stat);
        union.UnionWith(var);
        Assert.Equal(Enumerable.Range(1, 32), union);
    }

    [Fact]
    public void Gradients_decode_points_color_lines_and_biased_sweep_angles()
    {
        // gradient_p2_skewed：线性渐变的 p₀ p₁ p₂ 与三个色标
        var lin = Find<ColrPaintLinearGradient>(V1(Static, 0xF0D00).Root);
        Assert.Equal(4, lin.Format);
        Assert.Equal(new Vector2(100, 950), lin.P0);
        Assert.Equal(new Vector2(2300, 950), lin.P1);
        Assert.Equal(new Vector2(-1000, 250), lin.P2);
        Assert.Equal(ColrExtend.Pad, lin.ColorLine.Extend);
        Assert.Equal(new[] { 0f, 0.5f, 1f }, lin.ColorLine.Stops.Select(s => s.Offset));
        Assert.Equal(new ushort[] { 0, 4, 2 }, lin.ColorLine.Stops.Select(s => s.PaletteIndex));

        // sweep_0_360_reflect_wide：F2DOT14 角度带 +1.0 偏置；色标位置超出 [0, 1]
        var sweep = Find<ColrPaintSweepGradient>(V1(Static, 0xF0230).Root);
        Assert.Equal(8, sweep.Format);
        Assert.Equal(new Vector2(500, 600), sweep.Center);
        Assert.Equal(0f, sweep.StartAngle, 2);
        Assert.Equal(360f, sweep.EndAngle, 2);
        Assert.Equal(ColrExtend.Reflect, sweep.ColorLine.Extend);
        Assert.Equal(-0.25f, sweep.ColorLine.Stops[0].Offset);
        Assert.Equal(1.25f, sweep.ColorLine.Stops[^1].Offset);
        // sweep_-180_540_pad_narrow 用到 F2DOT14 的两端
        var wide = Find<ColrPaintSweepGradient>(V1(Static, 0xF020B).Root);
        Assert.Equal(-180f, wide.StartAngle, 2);
        Assert.Equal(540f, wide.EndAngle, 1);

        var radial = Find<ColrPaintRadialGradient>(V1(Static, 0xF0503).Root);
        Assert.Equal(6, radial.Format);
        Assert.True(radial.R1 > radial.R0);
    }

    [Fact]
    public void Transform_formats_become_equivalent_matrices()
    {
        static Vector2 Map(ColrPaintTransform t, float x, float y) => Vector2.Transform(new Vector2(x, y), t.Matrix);

        // rotate_25_center_500_500：绕中心逆时针 25°，中心不动
        var rot = Find<ColrPaintTransform>(V1(Static, 0xF0602).Root);
        Assert.Equal(26, rot.Format);
        Assert.Equal(new Vector2(500, 500), Map(rot, 500, 500), new Vec2Comparer(1e-3f));
        float a = 25 * MathF.PI / 180;
        Assert.Equal(new Vector2(500 + 100 * MathF.Cos(a), 500 + 100 * MathF.Sin(a)), Map(rot, 600, 500), new Vec2Comparer(0.05f));

        // skew_25_0_center_0_0：xy = −tan(25°)
        var skew = Find<ColrPaintTransform>(V1(Static, 0xF0700).Root);
        Assert.Equal(28, skew.Format);
        Assert.Equal(1f, skew.Matrix.M11, 4);
        Assert.Equal(0f, skew.Matrix.M12, 4);
        Assert.Equal(-MathF.Tan(25 * MathF.PI / 180), skew.Matrix.M21, 3);

        // transform_matrix_1_0_0_1_125_125（Affine2x3：xx, yx, xy, yy, dx, dy）
        var aff = Find<ColrPaintTransform>(V1(Static, 0xF0800).Root);
        Assert.Equal(12, aff.Format);
        Assert.Equal(new Matrix3x2(1, 0, 0, 1, 125, 125), aff.Matrix);

        // scale_0.5_1.5_center_500_500
        var scale = Find<ColrPaintTransform>(V1(Static, 0xF0300).Root);
        Assert.Equal(18, scale.Format);
        Assert.Equal(new Vector2(500, 500), Map(scale, 500, 500), new Vec2Comparer(1e-3f));
        Assert.Equal(new Vector2(550, 650), Map(scale, 600, 600), new Vec2Comparer(1e-3f));

        // translate_0_100
        var tr = Find<ColrPaintTransform>(V1(Static, 0xF0901).Root);
        Assert.Equal(14, tr.Format);
        Assert.Equal(Matrix3x2.CreateTranslation(0, 100), tr.Matrix);
    }

    [Fact]
    public void Composite_glyphs_decode_all_28_modes()
    {
        for (int mode = 0; mode <= 27; mode++)
        {
            var c = Find<ColrPaintComposite>(V1(Static, 0xF0A00 + mode).Root);
            Assert.Equal((ColrCompositeMode)mode, c.Mode);
            Assert.NotNull(c.Source);
            Assert.NotNull(c.Backdrop);
        }
    }

    [Fact]
    public void Variable_font_var_formats_match_static_values_at_default_instance()
    {
        foreach (int cp in new[] { 0xF0200, 0xF0300, 0xF0503, 0xF0600, 0xF0602, 0xF0700, 0xF0704, 0xF0800, 0xF0901, 0xF1000 })
        {
            var s = V1(Static, cp);
            var v = V1(Variable, cp);
            var sp = new List<ColrPaint>();
            var vp = new List<ColrPaint>();
            Walk(s.Root, sp.Add, new HashSet<ColrPaint>(ReferenceEqualityComparer.Instance));
            Walk(v.Root, vp.Add, new HashSet<ColrPaint>(ReferenceEqualityComparer.Instance));
            Assert.Equal(sp.Count, vp.Count);
            for (int i = 0; i < sp.Count; i++)
            {
                // Var* 格式号比静态格式号大 1（PaintColrLayers / PaintGlyph / PaintColrGlyph / PaintComposite 没有变体）
                Assert.True(vp[i].Format == sp[i].Format || vp[i].Format == sp[i].Format + 1, $"U+{cp:X}: {sp[i].Format} vs {vp[i].Format}");
                switch (sp[i], vp[i])
                {
                    case (ColrPaintTransform a, ColrPaintTransform b):
                        Assert.Equal(a.Matrix.M11, b.Matrix.M11, 3); Assert.Equal(a.Matrix.M12, b.Matrix.M12, 3);
                        Assert.Equal(a.Matrix.M21, b.Matrix.M21, 3); Assert.Equal(a.Matrix.M22, b.Matrix.M22, 3);
                        Assert.Equal(a.Matrix.M31, b.Matrix.M31, 1); Assert.Equal(a.Matrix.M32, b.Matrix.M32, 1);
                        break;
                    case (ColrPaintSweepGradient a, ColrPaintSweepGradient b):
                        Assert.Equal(a.StartAngle, b.StartAngle, 2); Assert.Equal(a.EndAngle, b.EndAngle, 2);
                        Assert.Equal(a.ColorLine.Stops.Select(x => x.Offset), b.ColorLine.Stops.Select(x => x.Offset));
                        break;
                    case (ColrPaintSolid a, ColrPaintSolid b):
                        Assert.Equal(a.PaletteIndex, b.PaletteIndex); Assert.Equal(a.Alpha, b.Alpha, 3);
                        break;
                }
            }
        }
    }

    [Fact]
    public void Clip_boxes_and_paint_colr_glyph_reuse()
    {
        Assert.True(Static.TryGetGlyph(0xF0C00, out var g));
        Assert.True(Static.Colr!.TryGetClipBox(g, out var box));
        Assert.True(box.XMax > box.XMin && box.YMax > box.YMin);
        Assert.Equal(box.XMin, V1(Static, 0xF0C00).ClipBox!.Value.XMin);

        // no_cycle_multi_colrglyph：五次 PaintColrGlyph 引用同一个字形，不是环
        var multi = V1(Static, 0xF1200);
        var refs = new List<ColrPaintColrGlyph>();
        Walk(multi.Root, p => { if (p is ColrPaintColrGlyph c) refs.Add(c); }, new HashSet<ColrPaint>(ReferenceEqualityComparer.Instance));
        Assert.NotEmpty(refs);
        Assert.Equal(5, ((ColrPaintLayers)multi.Root).Layers.Length);
    }

    [Fact]
    public void Cycle_through_paint_colr_glyph_drops_the_v1_glyph_so_renderers_fall_back()
    {
        // paintcolrglyph_cycle_first → second → first：整个图只剩成环的边，根无效
        Assert.True(Static.TryGetGlyph(0xF1100, out var first));
        Assert.True(Static.TryGetGlyph(0xF1101, out var second));
        Assert.True(Static.Colr!.HasV1Glyph(first));
        Assert.Null(Static.Colr.GetV1Glyph(first));
        Assert.Null(Static.Colr.GetV1Glyph(second));
        Assert.False(Static.Colr.IsColorGlyph(first));
    }

    [Fact]
    public void Foreground_usage_is_tracked_per_glyph()
    {
        foreach (int cp in new[] { 0xF0B00, 0xF0B01, 0xF0B02, 0xF0B03, 0xF0B04, 0xF0B05, 0xF0B06, 0xF0B07 })
            Assert.True(V1(Static, cp).UsesForeground, $"U+{cp:X}");
        Assert.False(V1(Static, 0xF0100).UsesForeground);
        Assert.False(V1(Static, 0xF0A03).UsesForeground);
        var solid = Find<ColrPaintSolid>(V1(Static, 0xF0B07).Root);
        Assert.Equal(0xFFFF, solid.PaletteIndex);
        Assert.Equal(0.3f, solid.Alpha, 3);
    }

    [Fact]
    public void V0_glyph_in_a_v1_table_still_reads_layers()
    {
        // colored_circles_v0 只在 v0 BaseGlyphRecord 中
        Assert.True(Static.TryGetGlyph(0xF0E00, out var g));
        Assert.Null(Static.Colr!.GetV1Glyph(g));
        Assert.True(Static.TryGetColorGlyphLayers(g, out var layers));
        Assert.True(layers.Count >= 2);
        Assert.All(layers, l => Assert.NotNull(l.Color));
    }

    [Fact]
    public void Ink_bounds_of_colrv1_emoji_use_the_clip_box()
    {
        var emoji = s_emoji.Value;
        Assert.True(emoji.TryGetGlyph(0x270D, out var g));
        // 基字形没有轮廓：没有 COLR v1 支持时墨迹包围盒为空
        Assert.False(emoji.TryGetGlyphBounds(g, out var outline) && outline.Width > 0);
        var run = new GlyphRun(emoji, 64, new[] { g }, new[] { new Point(0, 0) });
        var ink = run.GetInkBounds();
        Assert.False(ink.IsEmpty);
        Assert.True(emoji.Colr!.TryGetClipBox(g, out var box));
        float s = 64f / emoji.Metrics.UnitsPerEm;
        Assert.Equal(box.XMin * s, ink.Left, 2);
        Assert.Equal(-box.YMax * s, ink.Top, 2);
        Assert.Equal((box.XMax - box.XMin) * s, ink.Width, 2);

        // 没有裁剪框：绘制图中各 PaintGlyph 轮廓（经变换）的并集
        var b = new P();
        b.BaseGlyphs.Add((5, P.Translate(P.Glyph(3, P.Solid(0)), 100, 0)));
        var colr = ColrTable.TryParse(b.Build())!;
        var glyph = colr.GetV1Glyph(5)!;
        Assert.Null(glyph.ClipBox);
        Assert.True(glyph.TryGetPaintBounds(Static, default, Matrix3x2.Identity, out var pb, out bool bounded));
        Assert.True(bounded);
        Assert.True(Static.TryGetGlyphBounds(3, out var g3));
        Assert.Equal(g3.Left + 100, pb.Left, 0);
        Assert.Equal(-g3.Bottom, pb.Top, 0);   // y 向上：设计单位的 y 方向与轮廓的 y 向下相反
    }

    // ---------------------------------------------------------------- 构造的表：保护与容错

    [Fact]
    public void Shared_subgraphs_decode_once_and_self_referencing_layers_are_cut()
    {
        var shared = P.Glyph(3, P.Solid(0));
        var b = new P();
        b.Layers.Add(shared);                       // 0
        b.Layers.Add(P.ColrLayers(2, 0));           // 1：引用 [0, 1]，其中 1 是自己 → 环
        b.BaseGlyphs.Add((10, P.ColrLayers(2, 0))); // 10 → [shared, (shared, 环)]
        b.BaseGlyphs.Add((11, P.Composite(shared, 3, shared)));
        var colr = ColrTable.TryParse(b.Build())!;

        var g10 = colr.GetV1Glyph(10)!;
        var root = (ColrPaintLayers)g10.Root;
        Assert.Equal(2, root.Layers.Length);
        var inner = (ColrPaintLayers)root.Layers[1];
        Assert.Single(inner.Layers);                 // 自引用的那一层被丢弃
        Assert.Same(root.Layers[0], inner.Layers[0]); // 共享子图只解码一次

        var g11 = colr.GetV1Glyph(11)!;
        var comp = (ColrPaintComposite)g11.Root;
        Assert.Same(comp.Source, comp.Backdrop);
        Assert.Equal(3, g11.NodeCount);              // composite、glyph、solid
    }

    [Fact]
    public void Nesting_deeper_than_the_limit_is_ignored()
    {
        static ColrTable Chain(int depth)
        {
            P.Paint p = P.Glyph(3, P.Solid(0));
            for (int i = 0; i < depth; i++) p = P.Translate(p, 1, 0);
            var b = new P();
            b.BaseGlyphs.Add((7, p));
            return ColrTable.TryParse(b.Build())!;
        }
        // 深度 = 平移层数 + PaintGlyph + PaintSolid
        Assert.NotNull(Chain(ColrTable.MaxDepth - 2).GetV1Glyph(7));
        Assert.Null(Chain(ColrTable.MaxDepth + 10).GetV1Glyph(7));
    }

    [Fact]
    public void Exponential_fan_out_is_bounded_by_the_node_budget()
    {
        // 每一层两次引用下一层：展开后 2^28 条路径，DAG 只有约 80 个节点
        var b = new P();
        const int levels = 28;
        for (int i = 0; i < levels; i++)
            b.Layers.Add(i == levels - 1 ? P.Glyph(3, P.Solid(0)) : P.Composite(P.ColrLayers(1, (uint)(i + 1)), 3, P.ColrLayers(1, (uint)(i + 1))));
        b.BaseGlyphs.Add((9, P.ColrLayers(1, 0)));
        var colr = ColrTable.TryParse(b.Build())!;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var g = colr.GetV1Glyph(9);
        Assert.NotNull(g);
        Assert.True(g!.NodeCount <= ColrTable.MaxNodes);
        Assert.True(g.TryGetPaintBounds(Static, default, Matrix3x2.Identity, out _, out _));
        Assert.True(sw.ElapsedMilliseconds < 5000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Malformed_paints_are_dropped_without_throwing()
    {
        var b = new P();
        b.BaseGlyphs.Add((1, P.Raw(99, 0, 0, 0)));                              // 未知格式 → 根无效
        b.BaseGlyphs.Add((2, P.Raw(10, 0, 0)));                                  // 截断的 PaintGlyph
        b.BaseGlyphs.Add((3, P.ColrLayers(255, 0xFFFFFFF0)));                    // 图层索引越界：空图层
        b.BaseGlyphs.Add((4, P.ColrGlyph(4)));                                   // 引用自己
        b.BaseGlyphs.Add((5, P.ColrGlyph(1234)));                                // 引用不存在的字形
        b.BaseGlyphs.Add((6, P.Composite(P.Raw(77), 200, P.Solid(1))));          // 未知模式 → CLEAR；无效的源 → 透明
        b.BaseGlyphs.Add((8, P.Glyph(3, P.Linear(P.Raw(0, 0xFF, 0xFF), 0, 0, 1, 1, 2, 2)))); // 颜色线截断
        var colr = ColrTable.TryParse(b.Build())!;

        Assert.Null(colr.GetV1Glyph(1));
        Assert.Null(colr.GetV1Glyph(2));
        Assert.Empty(((ColrPaintLayers)colr.GetV1Glyph(3)!.Root).Layers);
        Assert.Null(colr.GetV1Glyph(4));
        Assert.Null(colr.GetV1Glyph(5));
        var comp = (ColrPaintComposite)colr.GetV1Glyph(6)!.Root;
        Assert.Equal(ColrCompositeMode.Clear, comp.Mode);
        Assert.Null(comp.Source);
        Assert.NotNull(comp.Backdrop);
        Assert.Null(colr.GetV1Glyph(8));
        Assert.Null(colr.GetV1Glyph(100));   // 不在 BaseGlyphList 中
    }

    [Fact]
    public void Header_and_subtable_corruption_never_throws()
    {
        Assert.Null(ColrTable.TryParse(new byte[10]));
        Assert.Null(ColrTable.TryParse(new byte[] { 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));   // 版本 2
        Assert.Null(CpalTable.TryParse(new byte[] { 0, 0, 0, 1 }));

        var original = Static.GetTable(OpenTypeTag.Colr).ToArray();
        var rng = new Random(1234);
        for (int iter = 0; iter < 300; iter++)
        {
            var data = (byte[])original.Clone();
            if (iter % 3 == 0) data = data.AsSpan(0, rng.Next(0, data.Length)).ToArray();   // 截断
            int flips = 1 + rng.Next(16);
            for (int k = 0; k < flips && data.Length > 0; k++) data[rng.Next(data.Length)] = (byte)rng.Next(256);
            var colr = ColrTable.TryParse(data);
            if (colr is null) continue;
            for (int g = 0; g < 230; g++)
            {
                var glyph = colr.GetV1Glyph((ushort)g);
                colr.TryGetClipBox((ushort)g, out _);
                colr.IsColorGlyph((ushort)g);
                if (colr.TryGetV0LayerRange((ushort)g, out int first, out int count))
                    for (int i = 0; i < count; i++) colr.GetV0Layer(first + i, out _, out _);
                glyph?.TryGetPaintBounds(Static, default, Matrix3x2.CreateScale(0.05f), out _, out _);
            }
        }
    }

    sealed class Vec2Comparer : IEqualityComparer<Vector2>
    {
        readonly float _tolerance;
        public Vec2Comparer(float tolerance) => _tolerance = tolerance;
        public bool Equals(Vector2 a, Vector2 b) => Vector2.Distance(a, b) <= _tolerance;
        public int GetHashCode(Vector2 v) => 0;
    }
}
