using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Text.OpenType;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>
/// #333 回归测试：可变字体自动应用 <see cref="TextStyle.FontWeight"/> 到 <c>wght</c> 轴、显式 <c>wght</c> 优先、
/// 基于实际渲染字重与 <c>slnt</c>/<c>ital</c> 轴判断合成加粗与合成倾斜，以及静态字体回归验证。
/// </summary>
public class VariableWeightLayoutTests
{
    static readonly uint WghtTag = OpenTypeTag.Make("wght");
    static readonly uint WdthTag = OpenTypeTag.Make("wdth");
    static readonly uint SlntTag = OpenTypeTag.Make("slnt");
    static readonly uint ItalTag = OpenTypeTag.Make("ital");

    static byte[] BuildOs2(ushort weightClass, ushort fsSelection = 0)
    {
        var data = new byte[68];
        // Version = 0
        // usWeightClass @ offset 4, usWidthClass = 5 (Normal) @ offset 6, fsSelection @ offset 62
        data[4] = (byte)(weightClass >> 8);
        data[5] = (byte)(weightClass & 0xFF);
        data[6] = 0;
        data[7] = 5;
        data[62] = (byte)(fsSelection >> 8);
        data[63] = (byte)(fsSelection & 0xFF);
        return data;
    }

    /// <summary>
    /// 构造与 Noto Sans KR 特征一致的可变字体：OS/2 usWeightClass = defaultWeight，fvar 仅含 wght 轴，
    /// 字形 'A'/'0'/'1'/'2'/'9'/'가' 为竖直矩形笔画，随 wght 增大轮廓加宽且 HVAR 步进增长。
    /// </summary>
    static OpenTypeFace BuildVariableWeightFace(
        float minWeight = 100f,
        float defaultWeight = 100f,
        float maxWeight = 900f,
        ushort? os2Weight = null,
        (int Cp, int BaseWidth, int BaseAdvance)[]? chars = null)
    {
        chars ??= new[]
        {
            ((int)'A', 120, 500),
            ((int)'B', 120, 500),
            ((int)'0', 120, 500),
            ((int)'1', 120, 500),
            ((int)'2', 120, 500),
            ((int)'9', 120, 500),
            (0xAC00, 120, 600), // '가'
        };

        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500); // gid 0 (.notdef)

        var cmapPairs = new List<(int Cp, int Glyph)>();
        var gvarGlyphs = new List<(float Peak, int[] Dx)[]> { Array.Empty<(float, int[])>() };
        var hvarRows = new List<int[]> { new[] { 0, 0 } };

        foreach (var (cp, baseW, baseAdv) in chars)
        {
            // 矩形 (50, 0) - (50, 700) - (50 + baseW, 700) - (50 + baseW, 0)
            var contour = new[]
            {
                (50, 0, true),
                (50, 700, true),
                (50 + baseW, 700, true),
                (50 + baseW, 0, true),
            };
            int gid = sf.AddGlyph(SyntheticFont.Simple(contour), baseAdv);
            cmapPairs.Add((cp, gid));

            var tuples = new List<(float Peak, int[] Dx)>();
            if (maxWeight > defaultWeight)
                tuples.Add((1f, new[] { 0, 0, 320, 320, 0, 0, 0, 0 }));
            if (minWeight < defaultWeight)
                tuples.Add((-1f, new[] { 0, 0, -60, -60, 0, 0, 0, 0 }));
            gvarGlyphs.Add(tuples.ToArray());

            hvarRows.Add(new[]
            {
                maxWeight > defaultWeight ? 160 : 0,
                minWeight < defaultWeight ? -40 : 0,
            });
        }

        sf.Cmap = SyntheticFont.CmapFormat4(cmapPairs.ToArray());
        sf.ExtraTables["OS/2"] = BuildOs2(os2Weight ?? (ushort)Math.Round(defaultWeight));
        sf.ExtraTables["fvar"] = M4TextCompletenessTests.BuildFvar(
            new[] { (WghtTag, minWeight, defaultWeight, maxWeight, (ushort)0) },
            Array.Empty<float[]>());
        sf.ExtraTables["gvar"] = VariationTestTables.Gvar(gvarGlyphs.ToArray());
        var store = VariationTestTables.Store(1, VariationTestTables.MinMaxRegions,
            (new[] { 0, 1 }, hvarRows.ToArray()));
        sf.ExtraTables["HVAR"] = VariationTestTables.Hvar(store);
        return OpenTypeFace.Load(sf.Build());
    }

    static OpenTypeFace BuildStaticFace(ushort os2Weight, params int[] codePoints)
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        var pairs = new List<(int, int)>();
        foreach (int cp in codePoints)
        {
            int gid = sf.AddGlyph(SyntheticFont.Simple(new[]
            {
                (50, 0, true), (50, 700, true), (250, 700, true), (250, 0, true),
            }), 500);
            pairs.Add((cp, gid));
        }
        sf.Cmap = SyntheticFont.CmapFormat4(pairs.ToArray());
        sf.ExtraTables["OS/2"] = BuildOs2(os2Weight);
        return OpenTypeFace.Load(sf.Build());
    }

    static OpenTypeFace BuildSlantOrItalFace(uint axisTag, float min, float def, float max)
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500);
        int gA = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(50, 0, 400)), 500);
        sf.Cmap = SyntheticFont.CmapFormat4(('A', gA));
        sf.ExtraTables["OS/2"] = BuildOs2(400, fsSelection: 0);
        sf.ExtraTables["fvar"] = M4TextCompletenessTests.BuildFvar(
            new[] { (axisTag, min, def, max, (ushort)0) },
            Array.Empty<float[]>());
        return OpenTypeFace.Load(sf.Build());
    }

    static DefaultTextEngine EngineWith(params (FontFace Face, string Family)[] faces)
    {
        var fonts = new FontCollection();
        foreach (var (face, family) in faces)
        {
            var d = face.Descriptor;
            fonts.Register(face, new FontDescriptor(family, d.Weight, d.Style, d.Stretch));
        }
        fonts.SetGenericFamily("sans-serif", faces[0].Family);
        return new DefaultTextEngine(fonts);
    }

    static int RenderDarkPixels(TextLayout layout, bool paintDirect = false, int width = 260, int height = 80)
    {
        layout.Layout(Inf);
        var dc = new DrawingContext();
        if (paintDirect) layout.PaintDirect(dc, new Point(10, 10));
        else layout.Paint(dc, new Point(10, 10));
        using var bmp = Golden.Render(dc.Finish(), width, height);
        var rgba = bmp.ToRgbaUnpremultiplied();
        int dark = 0;
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i] < 128) dark++;
        return dark;
    }

    static bool TryGetAxis(in FontVariation variation, uint tag, out float value)
    {
        value = 0;
        bool found = false;
        foreach (var s in variation.Settings)
        {
            if (s.Tag == tag)
            {
                value = s.Value;
                found = true;
            }
        }
        return found;
    }

    [Fact]
    public void Variable_font_default_thin_applies_FontWeight_and_avoids_synthetic_bold_pixel_check()
    {
        // 复现 #333：wght 100–900、默认 100、OS/2 字重 100（与 Noto Sans KR 相同结构）
        var face = BuildVariableWeightFace(minWeight: 100f, defaultWeight: 100f, maxWeight: 900f, os2Weight: 100);
        Assert.Equal(100, face.Descriptor.Weight.Value);
        var engine = EngineWith((face, "VarThin"));

        const string sample = "AB가";
        TextLayout Build(FontWeight weight, FontVariation variation = default) =>
            engine.CreateLayout(sample, P(style: new TextStyle
            {
                FontFamilies = new[] { "VarThin" },
                FontSize = 40,
                FontWeight = weight,
                Variation = variation,
            }));

        var thin = Build(FontWeight.Thin);
        var auto400 = Build(default); // default(FontWeight) == 400
        var explicit400 = Build(FontWeight.Normal, new FontVariation(new VariationSetting(WghtTag, 400f)));
        var auto600 = Build(FontWeight.SemiBold);
        var explicit600 = Build(FontWeight.SemiBold, new FontVariation(new VariationSetting(WghtTag, 600f)));
        var ref600 = Build(FontWeight.Medium, new FontVariation(new VariationSetting(WghtTag, 600f)));

        var runThin = Record(thin).Glyphs[0].Run;
        var runAuto400 = Record(auto400).Glyphs[0].Run;
        var runExplicit400 = Record(explicit400).Glyphs[0].Run;
        var runAuto600 = Record(auto600).Glyphs[0].Run;
        var runExplicit600 = Record(explicit600).Glyphs[0].Run;
        var runRef600 = Record(ref600).Glyphs[0].Run;

        Assert.True(runThin.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.None, runThin.Flags);

        Assert.True(TryGetAxis(runAuto400.Variation, WghtTag, out float wAuto400));
        Assert.Equal(400f, wAuto400);
        Assert.Equal(GlyphRunFlags.None, runAuto400.Flags);

        Assert.True(TryGetAxis(runExplicit400.Variation, WghtTag, out float wExp400));
        Assert.Equal(400f, wExp400);
        Assert.Equal(GlyphRunFlags.None, runExplicit400.Flags);

        Assert.True(TryGetAxis(runAuto600.Variation, WghtTag, out float wAuto600));
        Assert.Equal(600f, wAuto600);
        Assert.Equal(GlyphRunFlags.None, runAuto600.Flags);

        Assert.Equal(GlyphRunFlags.None, runExplicit600.Flags);
        Assert.Equal(GlyphRunFlags.None, runRef600.Flags);

        // HVAR 步进随实际字重单调递增，且同字重等价
        Assert.Equal(auto400.MaxIntrinsicWidth, explicit400.MaxIntrinsicWidth, 3);
        Assert.Equal(auto600.MaxIntrinsicWidth, explicit600.MaxIntrinsicWidth, 3);
        Assert.Equal(explicit600.MaxIntrinsicWidth, ref600.MaxIntrinsicWidth, 3);
        Assert.True(thin.MaxIntrinsicWidth < auto400.MaxIntrinsicWidth);
        Assert.True(auto400.MaxIntrinsicWidth < auto600.MaxIntrinsicWidth);

        // 软件光栅化暗像素验证：Row1 == Row2 > Thin，Row3 == Row4 == Row5 > Row1
        int pxThin = RenderDarkPixels(thin);
        int pxAuto400 = RenderDarkPixels(auto400);
        int pxExplicit400 = RenderDarkPixels(explicit400);
        int pxAuto600 = RenderDarkPixels(auto600);
        int pxExplicit600 = RenderDarkPixels(explicit600);
        int pxRef600 = RenderDarkPixels(ref600);

        Assert.True(pxThin > 0);
        Assert.Equal(pxExplicit400, pxAuto400);
        Assert.True(pxAuto400 > pxThin, $"400 ({pxAuto400}) should be heavier than Thin 100 ({pxThin})");
        Assert.Equal(pxRef600, pxAuto600);
        Assert.Equal(pxRef600, pxExplicit600);
        Assert.True(pxAuto600 > pxAuto400, $"600 ({pxAuto600}) should be heavier than 400 ({pxAuto400})");
    }

    [Fact]
    public void Explicit_wght_takes_precedence_over_FontWeight_without_synthetic_bold()
    {
        var face = BuildVariableWeightFace(minWeight: 100f, defaultWeight: 100f, maxWeight: 900f, os2Weight: 100);
        var engine = EngineWith((face, "VarThin"));

        TextLayout Build(FontWeight weight, FontVariation variation = default) =>
            engine.CreateLayout("AB", P(style: new TextStyle
            {
                FontFamilies = new[] { "VarThin" },
                FontSize = 40,
                FontWeight = weight,
                Variation = variation,
            }));

        // FontWeight=700 但显式 wght=300：必须按 300 渲染且不叠加 SyntheticBold
        var boldWithLightWght = Build(FontWeight.Bold, new FontVariation(new VariationSetting(WghtTag, 300f)));
        var lightRef = Build(FontWeight.Light, new FontVariation(new VariationSetting(WghtTag, 300f)));
        var auto400 = Build(FontWeight.Normal);

        var runLightOverride = Record(boldWithLightWght).Glyphs[0].Run;
        Assert.Equal(GlyphRunFlags.None, runLightOverride.Flags);
        Assert.True(TryGetAxis(runLightOverride.Variation, WghtTag, out float w300));
        Assert.Equal(300f, w300);

        int pxOverride = RenderDarkPixels(boldWithLightWght);
        int pxLightRef = RenderDarkPixels(lightRef);
        int px400 = RenderDarkPixels(auto400);
        Assert.Equal(pxLightRef, pxOverride);
        Assert.True(pxOverride < px400, $"explicit wght 300 ({pxOverride}) should be lighter than 400 ({px400})");

        // FontWeight=600 但显式 wght=550：不触发合成加粗，保持单调轻于 600
        var w550 = Build(FontWeight.SemiBold, new FontVariation(new VariationSetting(WghtTag, 550f)));
        var w600 = Build(FontWeight.SemiBold, new FontVariation(new VariationSetting(WghtTag, 600f)));
        Assert.Equal(GlyphRunFlags.None, Record(w550).Glyphs[0].Run.Flags);
        Assert.True(RenderDarkPixels(w550) < RenderDarkPixels(w600));

        // FontWeight=400 但显式 wght=800：按 800 渲染
        var w800 = Build(FontWeight.Normal, new FontVariation(new VariationSetting(WghtTag, 800f)));
        Assert.Equal(GlyphRunFlags.None, Record(w800).Glyphs[0].Run.Flags);
        Assert.True(RenderDarkPixels(w800) > RenderDarkPixels(w600));

        // 重复 wght 项：后设置者胜
        var dupHeavy = Build(FontWeight.Bold, new FontVariation(
            new VariationSetting(WghtTag, 200f), new VariationSetting(WghtTag, 700f)));
        var dupLight = Build(FontWeight.Bold, new FontVariation(
            new VariationSetting(WghtTag, 700f), new VariationSetting(WghtTag, 200f)));
        Assert.Equal(GlyphRunFlags.None, Record(dupHeavy).Glyphs[0].Run.Flags);
        Assert.Equal(GlyphRunFlags.None, Record(dupLight).Glyphs[0].Run.Flags);
        Assert.True(RenderDarkPixels(dupHeavy) > RenderDarkPixels(dupLight));
    }

    [Fact]
    public void Real_variable_font_AwATestVar_applies_FontWeight_and_preserves_other_axes()
    {
        var face = TestFonts.Load("AwATest-Var.ttf");
        var engine = EngineWith((face, "AwATestVar"));

        TextLayout Build(FontWeight weight, FontVariation variation = default) =>
            engine.CreateLayout("AD", P(style: new TextStyle
            {
                FontFamilies = new[] { "AwATestVar" },
                FontSize = 40,
                FontWeight = weight,
                Variation = variation,
            }));

        // AwATest-Var.ttf 默认 wght=400：默认 FontWeight=400 保持 Variation.IsDefault
        var def400 = Build(default);
        var run400 = Record(def400).Glyphs[0].Run;
        Assert.True(run400.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.None, run400.Flags);

        // FontWeight=700 自动补全 wght=700，不触发合成加粗，步进与暗像素大于 400
        var auto700 = Build(FontWeight.Bold);
        var run700 = Record(auto700).Glyphs[0].Run;
        Assert.True(TryGetAxis(run700.Variation, WghtTag, out float w700));
        Assert.Equal(700f, w700);
        Assert.Equal(GlyphRunFlags.None, run700.Flags);
        Assert.True(auto700.MaxIntrinsicWidth > def400.MaxIntrinsicWidth);
        Assert.True(RenderDarkPixels(auto700) > RenderDarkPixels(def400));

        // 保留用户设置的其他轴（wdth=75）同时补全 wght=700
        var wdthAndAutoWght = Build(FontWeight.Bold, new FontVariation(new VariationSetting(WdthTag, 75f)));
        var runCombined = Record(wdthAndAutoWght).Glyphs[0].Run;
        Assert.True(TryGetAxis(runCombined.Variation, WdthTag, out float wdth));
        Assert.True(TryGetAxis(runCombined.Variation, WghtTag, out float wCombined));
        Assert.Equal(75f, wdth);
        Assert.Equal(700f, wCombined);
        Assert.Equal(GlyphRunFlags.None, runCombined.Flags);
    }

    [Fact]
    public void Clamping_and_narrow_wght_range_falls_back_to_synthetic_bold()
    {
        var face = BuildVariableWeightFace(minWeight: 200f, defaultWeight: 400f, maxWeight: 500f, os2Weight: 400);
        var engine = EngineWith((face, "NarrowVar"));

        TextLayout Build(FontWeight weight, FontVariation variation = default) =>
            engine.CreateLayout("AB", P(style: new TextStyle
            {
                FontFamilies = new[] { "NarrowVar" },
                FontSize = 32,
                FontWeight = weight,
                Variation = variation,
            }));

        // FontWeight=700 被夹紧到轴上限 500（< 600）：仍应启用合成加粗
        var boldAuto = Build(FontWeight.Bold);
        var runBoldAuto = Record(boldAuto).Glyphs[0].Run;
        Assert.True(TryGetAxis(runBoldAuto.Variation, WghtTag, out float clampedMax));
        Assert.Equal(500f, clampedMax);
        Assert.Equal(GlyphRunFlags.SyntheticBold, runBoldAuto.Flags);

        // FontWeight=100 被夹紧到轴下限 200
        var thinAuto = Build(FontWeight.Thin);
        var runThinAuto = Record(thinAuto).Glyphs[0].Run;
        Assert.True(TryGetAxis(runThinAuto.Variation, WghtTag, out float clampedMin));
        Assert.Equal(200f, clampedMin);
        Assert.Equal(GlyphRunFlags.None, runThinAuto.Flags);

        // FontWeight=700 + 显式 wght=700：夹紧后仍为 500 (< 600) → 启用合成加粗
        var boldExplicit = Build(FontWeight.Bold, new FontVariation(new VariationSetting(WghtTag, 700f)));
        Assert.Equal(GlyphRunFlags.SyntheticBold, Record(boldExplicit).Glyphs[0].Run.Flags);

        // FontWeight=700 + 显式 wght=300：显式要求较轻字重 → 不启用合成加粗
        var lightExplicit = Build(FontWeight.Bold, new FontVariation(new VariationSetting(WghtTag, 300f)));
        Assert.Equal(GlyphRunFlags.None, Record(lightExplicit).Glyphs[0].Run.Flags);
    }

    [Fact]
    public void Synthetic_oblique_respects_slnt_and_ital_variations()
    {
        var slntFace = BuildSlantOrItalFace(SlntTag, -12f, 0f, 0f);
        var slntEngine = EngineWith((slntFace, "SlntVar"));

        TextLayout LaySlnt(FontStyle style, FontVariation variation = default) =>
            slntEngine.CreateLayout("A", P(style: new TextStyle
            {
                FontFamilies = new[] { "SlntVar" },
                FontSize = 24,
                FontStyle = style,
                Variation = variation,
            }));

        Assert.Equal(GlyphRunFlags.SyntheticOblique, Record(LaySlnt(FontStyle.Italic)).Glyphs[0].Run.Flags);
        Assert.Equal(GlyphRunFlags.None, Record(LaySlnt(FontStyle.Italic, new FontVariation(new VariationSetting(SlntTag, -10f)))).Glyphs[0].Run.Flags);
        Assert.Equal(GlyphRunFlags.None, Record(LaySlnt(FontStyle.Oblique, new FontVariation(new VariationSetting(SlntTag, -12f)))).Glyphs[0].Run.Flags);
        Assert.Equal(GlyphRunFlags.SyntheticOblique, Record(LaySlnt(FontStyle.Italic, new FontVariation(new VariationSetting(SlntTag, 0f)))).Glyphs[0].Run.Flags);

        var italFace = BuildSlantOrItalFace(ItalTag, 0f, 0f, 1f);
        var italEngine = EngineWith((italFace, "ItalVar"));

        TextLayout LayItal(FontStyle style, FontVariation variation = default) =>
            italEngine.CreateLayout("A", P(style: new TextStyle
            {
                FontFamilies = new[] { "ItalVar" },
                FontSize = 24,
                FontStyle = style,
                Variation = variation,
            }));

        Assert.Equal(GlyphRunFlags.SyntheticOblique, Record(LayItal(FontStyle.Italic)).Glyphs[0].Run.Flags);
        Assert.Equal(GlyphRunFlags.None, Record(LayItal(FontStyle.Italic, new FontVariation(new VariationSetting(ItalTag, 1f)))).Glyphs[0].Run.Flags);
    }

    [Fact]
    public void Static_fonts_keep_default_variation_and_synthetic_bold_oblique_regression()
    {
        var notoRegular = TestFonts.Load(TestFonts.NotoSans);
        Assert.Empty(notoRegular.Axes);
        var regularEngine = EngineWith((notoRegular, "StaticReg"));

        TextLayout LayStatic(FontWeight weight, FontStyle style = FontStyle.Normal, FontVariation variation = default) =>
            regularEngine.CreateLayout("Hello", P(style: new TextStyle
            {
                FontFamilies = new[] { "StaticReg" },
                FontSize = 32,
                FontWeight = weight,
                FontStyle = style,
                Variation = variation,
            }));

        var reg = LayStatic(default);
        var runReg = Record(reg).Glyphs[0].Run;
        Assert.True(runReg.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.None, runReg.Flags);

        var bold = LayStatic(FontWeight.Bold);
        var runBold = Record(bold).Glyphs[0].Run;
        Assert.True(runBold.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.SyntheticBold, runBold.Flags);
        Assert.True(RenderDarkPixels(bold) > RenderDarkPixels(reg));

        // 静态字体没有 wght / slnt 轴，显式传入这些 Variation 不得错误抑制合成加粗/合成倾斜
        var boldWithWght = LayStatic(FontWeight.Bold, FontStyle.Normal, new FontVariation(new VariationSetting(WghtTag, 700f)));
        Assert.Equal(GlyphRunFlags.SyntheticBold, Record(boldWithWght).Glyphs[0].Run.Flags);

        var italicWithSlnt = LayStatic(FontWeight.Normal, FontStyle.Italic, new FontVariation(new VariationSetting(SlntTag, -12f)));
        Assert.Equal(GlyphRunFlags.SyntheticOblique, Record(italicWithSlnt).Glyphs[0].Run.Flags);

        // 静态 Bold 字体（OS/2=700）：不叠加合成加粗
        var staticBold = BuildStaticFace(700, 'A');
        var boldEngine = EngineWith((staticBold, "StaticBold"));
        var nativeBold = boldEngine.CreateLayout("A", P(style: new TextStyle
        {
            FontFamilies = new[] { "StaticBold" },
            FontSize = 32,
            FontWeight = FontWeight.Bold,
        }));
        var runNativeBold = Record(nativeBold).Glyphs[0].Run;
        Assert.True(runNativeBold.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.None, runNativeBold.Flags);
    }

    [Fact]
    public void Fallback_between_static_and_variable_font_resolves_per_face()
    {
        var staticLatin = BuildStaticFace(400, 'A');
        var varKorean = BuildVariableWeightFace(minWeight: 100f, defaultWeight: 100f, maxWeight: 900f, os2Weight: 100,
            chars: new[] { (0xAC00, 120, 600) });

        var engine = EngineWith((staticLatin, "StaticLatin"), (varKorean, "VarKorean"));
        var layout = engine.CreateLayout("A가", P(style: new TextStyle
        {
            FontFamilies = new[] { "StaticLatin", "VarKorean" },
            FontSize = 32,
            FontWeight = FontWeight.Bold,
        }));

        var runs = Record(layout).Glyphs;
        Assert.Equal(2, runs.Count);

        // 静态拉丁主字体：保持默认 Variation，启用 SyntheticBold
        Assert.True(runs[0].Run.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.SyntheticBold, runs[0].Run.Flags);

        // 可变韩文回退字体：自动补全 wght=700，不启用 SyntheticBold
        Assert.True(TryGetAxis(runs[1].Run.Variation, WghtTag, out float wFallback));
        Assert.Equal(700f, wFallback);
        Assert.Equal(GlyphRunFlags.None, runs[1].Run.Flags);
    }

    [Fact]
    public void Shaped_numeric_updates_keep_collapsed_spaces_and_breaks()
    {
        var face = BuildVariableWeightFace(minWeight: 100f, defaultWeight: 100f, maxWeight: 900f, os2Weight: 100);
        var engine = EngineWith((face, "Digits"));
        var p = P(style: new TextStyle { FontFamilies = new[] { "Digits" }, FontSize = 20, FontWeight = FontWeight.SemiBold });
        var live = engine.CreateLayout("A0", p);
        foreach (string text in new[] { "A0   00", "A9   09", "A1   12", "A1   26", "A2  100", "A2  245" })
        {
            Assert.True(live.TryUpdateTextOnlyFastAscii(text.AsSpan()));
            var fresh = engine.CreateLayout("A0", p);
            Assert.True(fresh.TryUpdateTextOnlyFastAscii(text));
            live.Layout(48);
            fresh.Layout(48);
            Assert.Equal(fresh.LineCount, live.LineCount);
            Assert.Equal(fresh.MaxIntrinsicWidth, live.MaxIntrinsicWidth);
            Assert.Equal(fresh.MinIntrinsicWidth, live.MinIntrinsicWidth);
            Assert.Equal(RenderDarkPixels(fresh), RenderDarkPixels(live));
        }
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.375f)]
    public void Repeated_proportional_numbers_preserve_pair_spacing_and_line_metrics(float spacing)
    {
        var face = BuildVariableWeightFace(chars: [('0', 120, 450), ('1', 110, 340), ('2', 115, 610),
            ('9', 140, 540), ('.', 75, 120), (',', 70, 125), ('A', 180, 640)]);
        var engine = EngineWith((face, "Price"));
        var p = P(style: new TextStyle { FontFamilies = ["Price"], FontSize = 20,
            FontWeight = FontWeight.SemiBold, LetterSpacing = spacing });
        var live = engine.CreateLayout("A0", p);
        foreach (var value in new[] { "10.20", "99.12", "21,02", "12001", "1A001", "19.10", "11.00", "0", "9" })
        {
            Assert.True(live.TryUpdateTextOnlyFastAscii(value.AsSpan()));
            // A different previous length/script forces the ordinary shaped-ASCII path.
            var fresh = engine.CreateLayout("A0", p);
            Assert.True(fresh.TryUpdateTextOnlyFastAscii(value));
            live.Layout(50);
            fresh.Layout(50);
            Assert.Equal(fresh.MinIntrinsicWidth, live.MinIntrinsicWidth);
            Assert.Equal(fresh.MaxIntrinsicWidth, live.MaxIntrinsicWidth);
            Assert.Equal(fresh.LineCount, live.LineCount);
            Assert.Equal(RenderDarkPixels(fresh), RenderDarkPixels(live));
            var expected = Record(fresh).Glyphs[0].Run;
            var actual = Record(live).Glyphs[0].Run;
            Assert.Equal(expected.Glyphs.ToArray(), actual.Glyphs.ToArray());
            Assert.Equal(expected.Positions.ToArray(), actual.Positions.ToArray());
        }
    }

    [Fact]
    public void Fast_ascii_paint_direct_and_live_text_paths_preserve_variable_weight()
    {
        var face = BuildVariableWeightFace(minWeight: 100f, defaultWeight: 100f, maxWeight: 900f, os2Weight: 100);
        var engine = EngineWith((face, "VarThin"));

        var style = new TextStyle
        {
            FontFamilies = new[] { "VarThin" },
            FontSize = 40,
            FontWeight = FontWeight.SemiBold,
        };
        var p = P(style: style);

        // 纯 ASCII 文本：不得走静态 ASCII 快路径而丢失 wght=600
        var layout = engine.CreateLayout("A0", p);
        var refLayout = engine.CreateLayout("A0", P(style: new TextStyle
        {
            FontFamilies = new[] { "VarThin" },
            FontSize = 40,
            FontWeight = FontWeight.Medium,
            Variation = new FontVariation(new VariationSetting(WghtTag, 600f)),
        }));

        Assert.Equal(refLayout.MaxIntrinsicWidth, layout.MaxIntrinsicWidth, 3);
        Assert.Equal(RenderDarkPixels(refLayout), RenderDarkPixels(layout));
        Assert.Equal(RenderDarkPixels(refLayout), RenderDarkPixels(layout, paintDirect: true));

        // LiveTextSlot 写入与快更必须保留生效的 wght=600 与无合成加粗
        var slot = new LiveTextSlotData();
        Assert.True(layout.TryWriteLiveTextSlot(default, slot));
        Assert.True(TryGetAxis(slot.Variation, WghtTag, out float wSlot));
        Assert.Equal(600f, wSlot);
        Assert.Equal(GlyphRunFlags.None, slot.RunFlags);

        Assert.True(layout.TryUpdateLiveTextSlotFast("A9".AsSpan(), 300f, 300f, default, slot, out _));
        Assert.True(TryGetAxis(slot.Variation, WghtTag, out float wFastSlot));
        Assert.Equal(600f, wFastSlot);
        Assert.Equal(GlyphRunFlags.None, slot.RunFlags);

        // TryUpdateTextOnlyFastAscii 连续调用两次：第二次 _directGlyphs 非空时也不得误走静态 TryPopulateFastSingleAscii
        var updated = engine.CreateLayout("A0", p);
        Assert.True(updated.TryUpdateTextOnlyFastAscii("A1"));
        Assert.True(updated.TryUpdateTextOnlyFastAscii("A2"));
        var runAfterTwoUpdates = Record(updated).Glyphs[0].Run;
        Assert.True(TryGetAxis(runAfterTwoUpdates.Variation, WghtTag, out float wUpdated));
        Assert.Equal(600f, wUpdated);
        Assert.Equal(GlyphRunFlags.None, runAfterTwoUpdates.Flags);
        Assert.Equal(refLayout.MaxIntrinsicWidth, updated.MaxIntrinsicWidth, 3);
    }

    [Fact]
    public void VariedFontFace_respects_bound_weight_and_merges_unbound_weight()
    {
        var baseFace = TestFonts.Load("AwATest-Var.ttf");
        var pinnedBold = baseFace.WithVariations(new FontVariation(new VariationSetting(WghtTag, 700f)));
        var pinnedLight = baseFace.WithVariations(new FontVariation(new VariationSetting(WghtTag, 300f)));
        var pinnedCondensed = baseFace.WithVariations(new FontVariation(new VariationSetting(WdthTag, 75f)));

        var boldEngine = EngineWith((pinnedBold, "PinnedBold"));
        var r1 = Record(boldEngine.CreateLayout("A", P(style: new TextStyle { FontFamilies = new[] { "PinnedBold" }, FontSize = 24, FontWeight = FontWeight.Bold }))).Glyphs[0].Run;
        Assert.True(r1.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.None, r1.Flags);

        var lightEngine = EngineWith((pinnedLight, "PinnedLight"));
        var r2 = Record(lightEngine.CreateLayout("A", P(style: new TextStyle { FontFamilies = new[] { "PinnedLight" }, FontSize = 24, FontWeight = FontWeight.Bold }))).Glyphs[0].Run;
        Assert.True(r2.Variation.IsDefault);
        Assert.Equal(GlyphRunFlags.SyntheticBold, r2.Flags);

        var condEngine = EngineWith((pinnedCondensed, "PinnedCond"));
        var r3 = Record(condEngine.CreateLayout("A", P(style: new TextStyle { FontFamilies = new[] { "PinnedCond" }, FontSize = 24, FontWeight = FontWeight.Bold }))).Glyphs[0].Run;
        Assert.True(TryGetAxis(r3.Variation, WdthTag, out float wdth));
        Assert.True(TryGetAxis(r3.Variation, WghtTag, out float wght));
        Assert.Equal(75f, wdth);
        Assert.Equal(700f, wght);
        Assert.Equal(GlyphRunFlags.None, r3.Flags);
    }
}
