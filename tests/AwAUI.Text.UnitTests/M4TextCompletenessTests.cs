using System.Numerics;
using System.Text;
using AwAUI.Graphics;
using AwAUI.Text.OpenType;
using AwAUI.Text.Shaping;

namespace AwAUI.Text.UnitTests;

public class M4TextCompletenessTests
{
    static readonly uint WghtTag = OpenTypeTag.Make("wght");
    static readonly uint WdthTag = OpenTypeTag.Make("wdth");
    static readonly uint PngTag = OpenTypeTag.Make("png ");

    // ------------------------------------------------------------------ Variable Fonts (fvar / avar / gvar / WithVariations)

    [Fact]
    public void Fvar_parses_axes_and_named_instances_and_clamps_variations()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        int gA = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 400)), 600);
        sf.Cmap = SyntheticFont.CmapFormat4(('A', gA));
        sf.ExtraTables["fvar"] = BuildFvar(
            axes: new[] { (WghtTag, 100f, 400f, 900f, (ushort)0), (WdthTag, 50f, 100f, 150f, (ushort)1) },
            instances: new[] { (new[] { 700f, 100f }), (new[] { 300f, 75f }) });

        // gvar: glyph gA shifts right edge by +200 at wght=+1 (900), -100 at wght=-1 (100)
        sf.ExtraTables["gvar"] = BuildSimpleGvar(
            glyphCount: sf.Glyphs.Count,
            axisCount: 2,
            targetGlyph: gA,
            tuples: new[]
            {
                (Peak: new[] { 1f, 0f }, Start: (float[]?)null, End: (float[]?)null,
                 Dx: new[] { 0, 0, 200, 200, 0, 0, 0, 0 }, Dy: new int[8]),
                (Peak: new[] { -1f, 0f }, Start: (float[]?)null, End: (float[]?)null,
                 Dx: new[] { 0, 0, -100, -100, 0, 0, 0, 0 }, Dy: new int[8]),
            });

        var face = OpenTypeFace.Load(sf.Build());
        Assert.Equal(2, face.Axes.Count);
        Assert.Equal(WghtTag, face.Axes[0].Tag);
        Assert.Equal(100f, face.Axes[0].MinValue);
        Assert.Equal(400f, face.Axes[0].DefaultValue);
        Assert.Equal(900f, face.Axes[0].MaxValue);
        Assert.False(face.Axes[0].IsHidden);
        Assert.True(face.Axes[1].IsHidden);

        Assert.Equal(2, face.NamedInstances.Count);
        Assert.Equal(700f, face.NamedInstances[0].Coordinates[0].Value);

        // Default outline: [0, 400]
        Assert.True(face.TryGetGlyphBounds((ushort)gA, default, out var defBounds));
        Assert.Equal(400f, defBounds.Width, 1);

        // Clamped max (>900 -> 900): [0, 600]
        var overMax = new FontVariation(new VariationSetting(WghtTag, 2000f));
        Assert.True(face.TryGetGlyphBounds((ushort)gA, overMax, out var maxBounds));
        Assert.Equal(600f, maxBounds.Width, 1);

        // Clamped min (<100 -> 100): [0, 300]
        var underMin = new FontVariation(new VariationSetting(WghtTag, 10f));
        Assert.True(face.TryGetGlyphBounds((ushort)gA, underMin, out var minBounds));
        Assert.Equal(300f, minBounds.Width, 1);

        // WithVariations returns FontFace with bound variation and updated descriptor
        var boldFace = face.WithVariations(new FontVariation(new VariationSetting(WghtTag, 900f), new VariationSetting(WdthTag, 75f)));
        Assert.Equal(900, boldFace.Descriptor.Weight.Value);
        Assert.Equal(FontStretch.Condensed, boldFace.Descriptor.Stretch);
        Assert.True(boldFace.TryGetGlyphBounds((ushort)gA, out var variedBounds));
        Assert.Equal(600f, variedBounds.Width, 1);

        var pb = new PathBuilder();
        Assert.True(boldFace.GetOutline((ushort)gA, default, pb));
        Assert.Equal(600f, pb.ToPath().Bounds.Width, 1);
    }

    [Fact]
    public void Avar_applies_piecewise_linear_mapping_and_iup_interpolates_unreferenced_points()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        // Square: (0,0), (0,400), (400,400), (400,0)
        int gA = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 400)), 600);
        sf.Cmap = SyntheticFont.CmapFormat4(('A', gA));
        sf.ExtraTables["fvar"] = BuildFvar(
            axes: new[] { (WghtTag, 100f, 400f, 900f, (ushort)0) },
            instances: Array.Empty<float[]>());

        // avar maps 0.5 -> 0.75
        sf.ExtraTables["avar"] = BuildAvar(new[]
        {
            new[] { (-1f, -1f), (0f, 0f), (0.5f, 0.75f), (1f, 1f) }
        });

        // gvar only references points 0 (x=0) and 2 (x=400); point 1 (x=0) and 3 (x=400) are unreferenced -> IUP!
        // At peak=1: point 0 dx=0, point 2 dx=200 => IUP gives point 1 dx=0, point 3 dx=200
        sf.ExtraTables["gvar"] = BuildSimpleGvarSparse(
            glyphCount: sf.Glyphs.Count,
            axisCount: 1,
            targetGlyph: gA,
            peak: new[] { 1f },
            pointIndices: new[] { 0, 2 },
            dx: new[] { 0, 200 },
            dy: new[] { 0, 0 });

        var face = OpenTypeFace.Load(sf.Build());
        // wght=650 is normalized 0.5, which avar maps to 0.75 => 200 * 0.75 = 150 => width = 550
        var v = new FontVariation(new VariationSetting(WghtTag, 650f));
        Assert.True(face.TryGetGlyphBounds((ushort)gA, v, out var bounds));
        Assert.Equal(550f, bounds.Width, 1);
    }

    [Fact]
    public void Gvar_supports_intermediate_region_and_composite_component_offset()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        int gChild = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 200)), 300);
        int gComp = sf.AddGlyph(SyntheticFont.Composite(new Component(gChild, 100, 0)), 500);
        sf.Cmap = SyntheticFont.CmapFormat4(('B', gComp));
        sf.ExtraTables["fvar"] = BuildFvar(
            axes: new[] { (WghtTag, 100f, 400f, 900f, (ushort)0) },
            instances: Array.Empty<float[]>());

        // Intermediate region on gChild: start=0, peak=0.5, end=1.0 -> at 650 (norm 0.5) scalar=1, at 900 (norm 1.0) scalar=0
        sf.ExtraTables["gvar"] = BuildSimpleGvar(
            glyphCount: sf.Glyphs.Count,
            axisCount: 1,
            targetGlyph: gChild,
            tuples: new[]
            {
                (Peak: new[] { 0.5f }, Start: (float[]?)new[] { 0f }, End: (float[]?)new[] { 1f },
                 Dx: new[] { 0, 0, 100, 100, 0, 0, 0, 0 }, Dy: new int[8]),
            });

        var face = OpenTypeFace.Load(sf.Build());
        Assert.True(face.TryGetGlyphBounds((ushort)gComp, new FontVariation(new VariationSetting(WghtTag, 650f)), out var midBounds));
        Assert.Equal(300f, midBounds.Width, 1);
        Assert.True(face.TryGetGlyphBounds((ushort)gComp, new FontVariation(new VariationSetting(WghtTag, 900f)), out var endBounds));
        Assert.Equal(200f, endBounds.Width, 1);
    }

    // ------------------------------------------------------------------ CFF FontMatrix

    [Fact]
    public void Cff_font_matrix_scales_outline_and_bounds()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(Array.Empty<byte>(), 500);
        sf.Cmap = SyntheticFont.CmapFormat4(('A', 1));
        sf.ExtraTables["CFF "] = BuildMinimalCffWithFontMatrix(0.002, 0, 0, 0.002, 0, 0); // 2x design scale for upem=1000
        sf.ExtraTables.Remove("glyf");
        sf.ExtraTables.Remove("loca");

        var bytes = BuildCffSfnt(upem: 1000, sf.ExtraTables["CFF "], sf.Cmap);
        var face = OpenTypeFace.Load(bytes);
        Assert.Equal(OutlineFormat.Cff, face.OutlineFormat);
        Assert.True(face.TryGetGlyphBounds(1, out var bounds));
        // Charstring draws 100x100 square; with 2x FontMatrix it becomes 200x200
        Assert.Equal(200f, bounds.Width, 1);
        Assert.Equal(200f, bounds.Height, 1);
    }

    // ------------------------------------------------------------------ Color Fonts (COLR / CPAL / sbix / CBDT)

    [Fact]
    public void Colr_v0_and_cpal_extract_layers_and_foreground_color()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        int gBase = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 500)), 600);
        int gLayer1 = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(50, 50, 400)), 600);
        int gLayer2 = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(100, 100, 200)), 600);
        sf.Cmap = SyntheticFont.CmapFormat4((0x1F600, gBase));

        // CPAL: 2 palettes, 2 entries each (BGRA)
        sf.ExtraTables["CPAL"] = BuildCpal(new[]
        {
            new[] { (R: (byte)255, G: (byte)0, B: (byte)0, A: (byte)255), (R: (byte)0, G: (byte)255, B: (byte)0, A: (byte)255) },
            new[] { (R: (byte)0, G: (byte)0, B: (byte)255, A: (byte)255), (R: (byte)255, G: (byte)255, B: (byte)0, A: (byte)128) },
        });
        // COLR: gBase -> (gLayer1, palIdx=0), (gLayer2, palIdx=0xFFFF foreground)
        sf.ExtraTables["COLR"] = BuildColrV0(
            new[] { (BaseGlyph: (ushort)gBase, FirstLayer: (ushort)0, NumLayers: (ushort)2) },
            new[] { (Glyph: (ushort)gLayer1, PaletteIdx: (ushort)0), (Glyph: (ushort)gLayer2, PaletteIdx: (ushort)0xFFFF) });

        var face = OpenTypeFace.Load(sf.Build());
        Assert.True(face.TryGetColorGlyphLayers((ushort)gBase, out var layers0, paletteIndex: 0));
        Assert.Equal(2, layers0.Count);
        Assert.Equal((ushort)gLayer1, layers0[0].GlyphId);
        Assert.Equal(Color.FromRgba(255, 0, 0, 255), layers0[0].Color);
        Assert.False(layers0[0].UseForegroundColor);

        Assert.Equal((ushort)gLayer2, layers0[1].GlyphId);
        Assert.True(layers0[1].UseForegroundColor);
        Assert.Null(layers0[1].Color);

        Assert.True(face.TryGetColorGlyphLayers((ushort)gBase, out var layers1, paletteIndex: 1));
        Assert.Equal(Color.FromRgba(0, 0, 255, 255), layers1[0].Color);

        var engine = new DefaultTextEngine(new FontCollection());
        Assert.True(engine.TryGetColorGlyphLayers(face, (ushort)gBase, out var engineLayers));
        Assert.Equal(2, engineLayers.Count);
    }

    [Fact]
    public void Sbix_selects_best_strike_and_resolves_dupe()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        int gEmoji = sf.AddGlyph(Array.Empty<byte>(), 1000);
        int gDupe = sf.AddGlyph(Array.Empty<byte>(), 1000);
        sf.Cmap = SyntheticFont.CmapFormat4((0x1F600, gEmoji), (0x1F601, gDupe));

        var png32 = new byte[] { 0x89, 0x50, 0x4E, 0x47, 32 };
        var png64 = new byte[] { 0x89, 0x50, 0x4E, 0x47, 64 };
        sf.ExtraTables["sbix"] = BuildSbix(sf.Glyphs.Count, new[]
        {
            (Ppem: 32, Entries: new (int Glyph, short Ox, short Oy, string Tag, byte[] Data)[]
            {
                (gEmoji, 1, -2, "png ", png32),
                (gDupe, 0, 0, "dupe", new byte[] { (byte)(gEmoji >> 8), (byte)gEmoji }),
            }),
            (Ppem: 64, Entries: new (int Glyph, short Ox, short Oy, string Tag, byte[] Data)[]
            {
                (gEmoji, 2, -4, "png ", png64),
            }),
        });

        var face = OpenTypeFace.Load(sf.Build());
        Assert.True(face.TryGetBitmapGlyph((ushort)gEmoji, 24f, out var b32));
        Assert.Equal(32, b32.Ppem);
        Assert.Equal(PngTag, b32.FormatTag);
        Assert.Equal(png32, b32.ImageBytes.ToArray());

        Assert.True(face.TryGetBitmapGlyph((ushort)gEmoji, 48f, out var b64));
        Assert.Equal(64, b64.Ppem);
        Assert.Equal(png64, b64.ImageBytes.ToArray());

        // Size larger than all strikes falls back to largest (64)
        Assert.True(face.TryGetBitmapGlyph((ushort)gEmoji, 128f, out var bMax));
        Assert.Equal(64, bMax.Ppem);

        // 'dupe' resolves to gEmoji in the same strike
        Assert.True(face.TryGetBitmapGlyph((ushort)gDupe, 32f, out var bDupe));
        Assert.Equal(png32, bDupe.ImageBytes.ToArray());
    }

    [Fact]
    public void Cbdt_and_cblc_lookup_bitmap_emoji_strike()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        int gEmoji = sf.AddGlyph(Array.Empty<byte>(), 1000);
        sf.Cmap = SyntheticFont.CmapFormat4((0x1F600, gEmoji));

        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var (cblc, cbdt) = BuildCblcCbdtFormat17(gEmoji, ppem: 36, width: 36, height: 36, bearingX: 1, bearingY: 32, pngBytes);
        sf.ExtraTables["CBLC"] = cblc;
        sf.ExtraTables["CBDT"] = cbdt;

        var face = OpenTypeFace.Load(sf.Build());
        Assert.True(face.TryGetBitmapGlyph((ushort)gEmoji, 30f, out var bmp));
        Assert.Equal(36, bmp.Ppem);
        Assert.Equal(36, bmp.Width);
        Assert.Equal(36, bmp.Height);
        Assert.Equal(1f, bmp.OriginX);
        Assert.Equal(32f, bmp.OriginY);
        Assert.Equal(PngTag, bmp.FormatTag);
        Assert.Equal(pngBytes, bmp.ImageBytes.ToArray());
    }

    // ------------------------------------------------------------------ GlyphRun.GetInkBounds()

    [Fact]
    public void GlyphRun_GetInkBounds_returns_tight_ink_bounds_and_handles_styles()
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(Array.Empty<byte>(), 500); // glyph 0: space/empty
        int gSmall = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(100, 100, 200)), 500);
        sf.Cmap = SyntheticFont.CmapFormat4((' ', 0), ('a', gSmall));
        var face = OpenTypeFace.Load(sf.Build());

        // At size 100 (upem 1000, scale=0.1), [100, 300] x [100, 300] y-up => [10, -30, 30, -10] y-down
        var run = new GlyphRun(face, 100f, new[] { (ushort)gSmall }, new[] { new Point(5, 20) });
        var ink = run.GetInkBounds();
        Assert.Equal(15f, ink.Left, 1);
        Assert.Equal(-10f, ink.Top, 1);
        Assert.Equal(35f, ink.Right, 1);
        Assert.Equal(10f, ink.Bottom, 1);
        Assert.True(ink.Width < run.Bounds.Width);

        // Empty glyph returns Rect.Empty
        var spaceRun = new GlyphRun(face, 100f, new[] { (ushort)0 }, new[] { new Point(0, 0) });
        Assert.True(spaceRun.GetInkBounds().IsEmpty);

        // SyntheticBold expands ink bounds
        var boldRun = new GlyphRun(face, 100f, new[] { (ushort)gSmall }, new[] { new Point(5, 20) }, GlyphRunFlags.SyntheticBold);
        Assert.True(boldRun.GetInkBounds().Width > ink.Width);
    }

    // ------------------------------------------------------------------ Unicode Normalization & Shaper Decomposition

    [Fact]
    public void UnicodeNormalization_helpers_and_shaper_decomposition_fallback()
    {
        Assert.Equal("e\u0301", UnicodeNormalization.DecomposeNfd("\u00E9"));
        Assert.Equal("\u00E9", UnicodeNormalization.ComposeNfc("e\u0301"));

        Assert.True(UnicodeNormalization.TryDecomposeHangul(0xAC01, out int l, out int v, out int t)); // 각
        Assert.Equal(0x1100, l);
        Assert.Equal(0x1161, v);
        Assert.Equal(0x11A8, t);
        Assert.True(UnicodeNormalization.TryComposeHangul(l, v, out int lv));
        Assert.True(UnicodeNormalization.TryComposeHangul(lv, t, out int composed));
        Assert.Equal(0xAC01, composed);

        // Font has 'e' and U+0301, but NOT precomposed U+00E9
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        int gE = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 300)), 500);
        int gAcute = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(100, 500, 100)), 0);
        sf.Cmap = SyntheticFont.CmapFormat4(('e', gE), (0x0301, gAcute));
        var face = OpenTypeFace.Load(sf.Build());

        var shaped = OpenTypeShaper.Instance.Shape(new ShapeRequest("\u00E9".AsSpan(), face, 16f));
        Assert.Equal(2, shaped.Glyphs.Length);
        Assert.Equal((ushort)gE, shaped.Glyphs[0]);
        Assert.Equal((ushort)gAcute, shaped.Glyphs[1]);
        Assert.Equal(0, shaped.Clusters[0]);
        Assert.Equal(0, shaped.Clusters[1]);
    }

    // ------------------------------------------------------------------ Optional Real System Font Tests (macOS)

    [Fact]
    public void System_variable_font_SFNS_produces_distinct_outlines_when_available()
    {
        const string sfns = "/System/Library/Fonts/SFNS.ttf";
        if (!File.Exists(sfns)) return;

        var face = OpenTypeFace.Load(sfns);
        Assert.NotEmpty(face.Axes);
        Assert.True(face.TryGetGlyph('A', out ushort gA));

        var thin = new FontVariation(new VariationSetting(WghtTag, 100f));
        var black = new FontVariation(new VariationSetting(WghtTag, 900f));
        Assert.True(face.TryGetGlyphBounds(gA, thin, out var thinBounds));
        Assert.True(face.TryGetGlyphBounds(gA, black, out var blackBounds));
        Assert.NotEqual(thinBounds, blackBounds);
    }

    [Fact]
    public void System_color_emoji_font_sbix_loads_png_when_available()
    {
        const string emoji = "/System/Library/Fonts/Apple Color Emoji.ttc";
        if (!File.Exists(emoji)) return;

        var face = OpenTypeFace.Load(emoji, 0);
        Assert.True(face.TryGetGlyph(0x1F600, out ushort g));
        Assert.True(face.TryGetBitmapGlyph(g, 32f, out var bmp));
        Assert.Equal(PngTag, bmp.FormatTag);
        Assert.True(bmp.ImageBytes.Length > 8);
    }

    // ------------------------------------------------------------------ Binary Table Builders

    internal static byte[] BuildFvar(
        (uint Tag, float Min, float Def, float Max, ushort Flags)[] axes,
        float[][] instances)
    {
        var w = new BeWriter();
        w.U16(1).U16(0).U16(16).U16(2).U16(axes.Length).U16(20).U16(instances.Length).U16(4 + axes.Length * 4);
        foreach (var a in axes)
        {
            w.U32(a.Tag);
            w.U32((uint)(int)Math.Round(a.Min * 65536f));
            w.U32((uint)(int)Math.Round(a.Def * 65536f));
            w.U32((uint)(int)Math.Round(a.Max * 65536f));
            w.U16(a.Flags).U16(256);
        }
        foreach (var inst in instances)
        {
            w.U16(256).U16(0);
            foreach (var v in inst) w.U32((uint)(int)Math.Round(v * 65536f));
        }
        return w.ToArray();
    }

    static byte[] BuildAvar((float From, float To)[][] maps)
    {
        var w = new BeWriter();
        w.U16(1).U16(0).U16(0).U16(maps.Length);
        foreach (var m in maps)
        {
            w.U16(m.Length);
            foreach (var (f, t) in m)
                w.F2Dot14(f).F2Dot14(t);
        }
        return w.ToArray();
    }

    static byte[] BuildSimpleGvar(
        int glyphCount, int axisCount, int targetGlyph,
        (float[] Peak, float[]? Start, float[]? End, int[] Dx, int[] Dy)[] tuples)
    {
        var gData = new BeWriter();
        int headersSize = 4 + tuples.Length * (4 + axisCount * 2 + (tuples[0].Start is not null ? axisCount * 4 : 0));
        // Compute exact headers size
        int exactHeaders = 4;
        foreach (var t in tuples)
        {
            exactHeaders += 4 + axisCount * 2;
            if (t.Start is not null) exactHeaders += axisCount * 4;
        }

        var serParts = new List<byte[]>();
        foreach (var t in tuples)
        {
            var sw = new BeWriter();
            WritePackedDeltas(sw, t.Dx);
            WritePackedDeltas(sw, t.Dy);
            serParts.Add(sw.ToArray());
        }

        // tupleVariationCount (0x8000 = SHARED_POINT_NUMBERS, 0 = all points)
        gData.U16(0x8000 | tuples.Length).U16(exactHeaders);
        for (int i = 0; i < tuples.Length; i++)
        {
            var t = tuples[i];
            int idx = 0x8000; // EMBEDDED_PEAK_TUPLE
            if (t.Start is not null) idx |= 0x4000; // INTERMEDIATE_REGION
            gData.U16(serParts[i].Length).U16(idx);
            foreach (var p in t.Peak) gData.F2Dot14(p);
            if (t.Start is not null && t.End is not null)
            {
                foreach (var s in t.Start) gData.F2Dot14(s);
                foreach (var e in t.End) gData.F2Dot14(e);
            }
        }
        gData.U8(0); // shared point numbers = 0 (all points)
        foreach (var sp in serParts) gData.Bytes(sp);
        gData.Pad4();
        var gBytes = gData.ToArray();

        int offsetsLen = (glyphCount + 1) * 4;
        int dataArrayOff = 20 + offsetsLen;
        var w = new BeWriter();
        w.U16(1).U16(0).U16(axisCount).U16(0).U32(20).U16(glyphCount).U16(1).U32((uint)dataArrayOff);
        for (int g = 0; g <= glyphCount; g++)
            w.U32(g <= targetGlyph ? 0u : (uint)gBytes.Length);
        w.Bytes(gBytes);
        return w.ToArray();
    }

    static byte[] BuildSimpleGvarSparse(int glyphCount, int axisCount, int targetGlyph,
        float[] peak, int[] pointIndices, int[] dx, int[] dy)
    {
        var sw = new BeWriter();
        // private point numbers
        sw.U8(pointIndices.Length);
        sw.U8(pointIndices.Length - 1); // runLength - 1
        int prev = 0;
        foreach (var pt in pointIndices) { sw.U8(pt - prev); prev = pt; }
        WritePackedDeltas(sw, dx);
        WritePackedDeltas(sw, dy);
        var ser = sw.ToArray();

        int headerSize = 4 + 4 + axisCount * 2;
        var gData = new BeWriter();
        gData.U16(1).U16(headerSize);
        gData.U16(ser.Length).U16(0x8000 | 0x2000); // EMBEDDED_PEAK | PRIVATE_POINTS
        foreach (var p in peak) gData.F2Dot14(p);
        gData.Bytes(ser);
        gData.Pad4();
        var gBytes = gData.ToArray();

        int dataArrayOff = 20 + (glyphCount + 1) * 4;
        var w = new BeWriter();
        w.U16(1).U16(0).U16(axisCount).U16(0).U32(20).U16(glyphCount).U16(1).U32((uint)dataArrayOff);
        for (int g = 0; g <= glyphCount; g++)
            w.U32(g <= targetGlyph ? 0u : (uint)gBytes.Length);
        w.Bytes(gBytes);
        return w.ToArray();
    }

    static void WritePackedDeltas(BeWriter w, int[] deltas)
    {
        if (deltas.Length == 0) return;
        w.U8(0x40 | (deltas.Length - 1)); // DELTAS_ARE_WORDS
        foreach (var d in deltas) w.I16(d);
    }

    static byte[] BuildCpal((byte R, byte G, byte B, byte A)[][] palettes)
    {
        int entries = palettes[0].Length;
        int totalRecords = palettes.Length * entries;
        int recordsOff = 12 + palettes.Length * 2;
        var w = new BeWriter();
        w.U16(0).U16(entries).U16(palettes.Length).U16(totalRecords).U32((uint)recordsOff);
        for (int i = 0; i < palettes.Length; i++) w.U16(i * entries);
        foreach (var pal in palettes)
            foreach (var c in pal)
                w.U8(c.B).U8(c.G).U8(c.R).U8(c.A);
        return w.ToArray();
    }

    static byte[] BuildColrV0(
        (ushort BaseGlyph, ushort FirstLayer, ushort NumLayers)[] bases,
        (ushort Glyph, ushort PaletteIdx)[] layers)
    {
        int baseOff = 14;
        int layerOff = baseOff + bases.Length * 6;
        var w = new BeWriter();
        w.U16(0).U16(bases.Length).U32((uint)baseOff).U32((uint)layerOff).U16(layers.Length);
        foreach (var b in bases) w.U16(b.BaseGlyph).U16(b.FirstLayer).U16(b.NumLayers);
        foreach (var l in layers) w.U16(l.Glyph).U16(l.PaletteIdx);
        return w.ToArray();
    }

    internal static byte[] BuildSbix(int numGlyphs,
        (int Ppem, (int Glyph, short Ox, short Oy, string Tag, byte[] Data)[] Entries)[] strikes)
    {
        var strikeBytes = new List<byte[]>();
        foreach (var st in strikes)
        {
            var map = st.Entries.ToDictionary(e => e.Glyph);
            var payload = new BeWriter();
            var offsets = new uint[numGlyphs + 1];
            uint baseOff = (uint)(4 + (numGlyphs + 1) * 4);
            for (int g = 0; g < numGlyphs; g++)
            {
                offsets[g] = baseOff + (uint)payload.Length;
                if (map.TryGetValue(g, out var e))
                    payload.I16(e.Ox).I16(e.Oy).Tag(e.Tag).Bytes(e.Data);
            }
            offsets[numGlyphs] = baseOff + (uint)payload.Length;

            var sw = new BeWriter();
            sw.U16(st.Ppem).U16(72);
            foreach (var off in offsets) sw.U32(off);
            sw.Bytes(payload.ToArray());
            strikeBytes.Add(sw.ToArray());
        }

        var w = new BeWriter();
        w.U16(1).U16(1).U32((uint)strikes.Length);
        int cur = 8 + strikes.Length * 4;
        foreach (var sb in strikeBytes) { w.U32((uint)cur); cur += sb.Length; }
        foreach (var sb in strikeBytes) w.Bytes(sb);
        return w.ToArray();
    }

    static (byte[] Cblc, byte[] Cbdt) BuildCblcCbdtFormat17(int glyph, int ppem, int width, int height, sbyte bearingX, sbyte bearingY, byte[] png)
    {
        var cbdt = new BeWriter();
        cbdt.U16(3).U16(0); // CBDT header (4 bytes)
        int imgOffset = cbdt.Length; // 4
        cbdt.U8(height).U8(width).U8((byte)bearingX).U8((byte)bearingY).U8(width);
        cbdt.U32((uint)png.Length).Bytes(png);
        int imgEnd = cbdt.Length;

        // CBLC: header (8) + 1 BitmapSize (48) + 1 IndexSubTableArray entry (8) + IndexSubTable format 1 (8 + 8)
        int arrOff = 8 + 48; // 56
        var cblc = new BeWriter();
        cblc.U16(3).U16(0).U32(1); // CBLC header
        // BitmapSize (48 bytes)
        cblc.U32((uint)arrOff).U32(24).U32(1).U32(0);
        for (int i = 0; i < 24; i++) cblc.U8(0); // hori + vert SbitLineMetrics
        cblc.U16(glyph).U16(glyph).U8(ppem).U8(ppem).U8(32).U8(1);
        // IndexSubTableArray entry
        cblc.U16(glyph).U16(glyph).U32(8); // additionalOffset = 8 from arrOff
        // IndexSubTable format 1, imageFormat 17
        cblc.U16(1).U16(17).U32((uint)imgOffset);
        cblc.U32(0).U32((uint)(imgEnd - imgOffset));
        return (cblc.ToArray(), cbdt.ToArray());
    }

    static byte[] BuildMinimalCffWithFontMatrix(double a, double b, double c, double d, double tx, double ty)
    {
        // Build Top DICT with FontMatrix (12 7) and CharStrings offset (17)
        static byte[] CffReal(double val)
        {
            string s = val.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var nibs = new List<int>();
            foreach (char ch in s)
            {
                if (ch >= '0' && ch <= '9') nibs.Add(ch - '0');
                else if (ch == '.') nibs.Add(0xA);
                else if (ch == '-') nibs.Add(0xE);
            }
            nibs.Add(0xF);
            if (nibs.Count % 2 != 0) nibs.Add(0xF);
            var res = new byte[1 + nibs.Count / 2];
            res[0] = 30;
            for (int i = 0; i < nibs.Count; i += 2) res[1 + i / 2] = (byte)((nibs[i] << 4) | nibs[i + 1]);
            return res;
        }
        static byte[] CffInt(int v) => new byte[] { 29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        static byte[] BuildIndex(params byte[][] items)
        {
            if (items.Length == 0) return new byte[] { 0, 0 };
            var w = new BeWriter();
            w.U16(items.Length).U8(2);
            int off = 1;
            foreach (var it in items) { w.U16(off); off += it.Length; }
            w.U16(off);
            foreach (var it in items) w.Bytes(it);
            return w.ToArray();
        }

        var nameIdx = BuildIndex(Encoding.ASCII.GetBytes("TestCFF"));
        var strIdx = BuildIndex();
        var gsubIdx = BuildIndex();

        // CharStrings: glyph 0 empty, glyph 1 = 100x100 square (rmoveto 0 0, hlineto 100, vlineto 100, hlineto -100, endchar)
        static byte[] CsInt(int v) => new byte[] { 28, (byte)(v >> 8), (byte)v };
        var g1 = new BeWriter();
        g1.Bytes(CsInt(0)).Bytes(CsInt(0)).U8(21); // rmoveto
        g1.Bytes(CsInt(100)).U8(6); // hlineto
        g1.Bytes(CsInt(100)).U8(7); // vlineto
        g1.Bytes(CsInt(-100)).U8(6); // hlineto
        g1.U8(14); // endchar
        var csIdx = BuildIndex(new byte[] { 14 }, g1.ToArray());

        // Top DICT with placeholder offset to calculate length
        byte[] BuildTopDict(int csOffset)
        {
            var td = new BeWriter();
            td.Bytes(CffReal(a)).Bytes(CffReal(b)).Bytes(CffReal(c)).Bytes(CffReal(d)).Bytes(CffReal(tx)).Bytes(CffReal(ty)).U8(12).U8(7);
            td.Bytes(CffInt(csOffset)).U8(17);
            return td.ToArray();
        }

        int dummyLen = BuildIndex(BuildTopDict(0)).Length;
        int csOffset = 4 + nameIdx.Length + dummyLen + strIdx.Length + gsubIdx.Length;
        var topIdx = BuildIndex(BuildTopDict(csOffset));

        var w = new BeWriter();
        w.U8(1).U8(0).U8(4).U8(1); // CFF header
        w.Bytes(nameIdx).Bytes(topIdx).Bytes(strIdx).Bytes(gsubIdx).Bytes(csIdx);
        return w.ToArray();
    }

    static byte[] BuildCffSfnt(int upem, byte[] cff, byte[] cmap)
    {
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["CFF "] = cff,
            ["cmap"] = cmap,
            ["head"] = new BeWriter().U32(0x00010000).U32(0x00010000).U32(0).U32(0).U16(0).U16(upem)
                .U32(0).U32(0).U32(0).U32(0).I16(0).I16(0).I16(1000).I16(1000).U16(0).U16(8).I16(2).I16(0).I16(0).ToArray(),
            ["hhea"] = new BeWriter().U32(0x00010000).I16(800).I16(-200).I16(0).U16(1000).I16(0).I16(0).I16(0)
                .I16(1).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0).U16(2).ToArray(),
            ["hmtx"] = new BeWriter().U16(500).I16(0).U16(500).I16(0).ToArray(),
            ["maxp"] = new BeWriter().U32(0x00005000).U16(2).ToArray(),
        };

        var w = new BeWriter();
        w.U32(0x4F54544F); // OTTO
        int n = tables.Count;
        w.U16(n).U16(16).U16(0).U16(0);
        int off = 12 + n * 16;
        foreach (var kv in tables)
        {
            w.Tag(kv.Key).U32(0).U32((uint)off).U32((uint)kv.Value.Length);
            off += (kv.Value.Length + 3) & ~3;
        }
        foreach (var kv in tables) { w.Bytes(kv.Value); w.Pad4(); }
        return w.ToArray();
    }
}
