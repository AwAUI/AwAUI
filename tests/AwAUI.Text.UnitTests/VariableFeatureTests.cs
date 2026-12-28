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

    // ---------- Issue #195: GDEF 1.3 ItemVariationStore + VariationIndex (ValueRecord / Anchor fmt3 / LigCaret fmt3) ----------

    static byte[] BuildGdef13(byte[] store, ushort ligGlyph = 0, short caretCoord = 0, (ushort Outer, ushort Inner)? caretVarIndex = null, ushort caretDeltaFormat = 0x8000)
    {
        var w = new BeWriter();
        int ligCaretOffset = 0;
        byte[] ligCaretBytes = Array.Empty<byte>();
        if (ligGlyph != 0)
        {
            // LigCaretList: coverageOffset(2)=6, ligGlyphCount(2)=1, ligGlyphOffset[0](2)=12
            // Coverage fmt1 @ 6: fmt(2)=1, count(2)=1, glyph(2) -> 6 bytes (ends @ 12)
            // LigGlyph @ 12: caretCount(2)=1, caretValueOffset[0](2)=4 -> 4 bytes (ends @ 16)
            // CaretValue fmt3 @ 16: fmt(2)=3, coord(2), deviceOffset(2)=6 -> 6 bytes (ends @ 22)
            // VariationIndex @ 22: outer(2), inner(2), deltaFormat(2) -> 6 bytes
            var lc = new BeWriter();
            lc.U16(6).U16(1).U16(12);
            lc.U16(1).U16(1).U16(ligGlyph);
            lc.U16(1).U16(4);
            if (caretVarIndex is { } vi)
            {
                lc.U16(3).I16(caretCoord).U16(6);
                lc.U16(vi.Outer).U16(vi.Inner).U16(caretDeltaFormat);
            }
            else
            {
                lc.U16(1).I16(caretCoord);
            }
            ligCaretBytes = lc.ToArray();
            ligCaretOffset = 18;
        }
        int varStoreOffset = 18 + ligCaretBytes.Length;
        // GDEF 1.3 header: 18 bytes
        w.U16(1).U16(3)
            .U16(0) // glyphClassDef
            .U16(0) // attachList
            .U16(ligCaretOffset) // ligCaretList
            .U16(0) // markAttachClassDef
            .U16(0) // markGlyphSetsDef
            .U32((uint)varStoreOffset);
        if (ligCaretBytes.Length > 0) w.Bytes(ligCaretBytes);
        w.Bytes(store);
        return w.ToArray();
    }

    static byte[] WrapGposSingleLookup(uint featureTag, ushort lookupType, byte[] subtable)
    {
        // GPOS v1.0 header (10 bytes): scriptList @ 10, featureList @ 30, lookupList @ 44
        // ScriptList (20 bytes @ 10): count=1, 'DFLT'->6; Script @ 16: defaultLangSys=4, langSysCount=0; LangSys @ 20: req=0xFFFF, count=1, feat=0 -> 10 bytes
        // Wait: compute exact offsets dynamically with BeWriter.
        var scriptList = new BeWriter();
        scriptList.U16(1).U32(OpenTypeTag.Make("DFLT")).U16(8);
        scriptList.U16(4).U16(0); // Script @ 8
        scriptList.U16(0).U16(0xFFFF).U16(1).U16(0); // LangSys @ 12 (lookupOrder=0, req=FFFF, featCount=1, feat[0]=0)

        var featureList = new BeWriter();
        featureList.U16(1).U32(featureTag).U16(8);
        featureList.U16(0).U16(1).U16(0); // Feature @ 8: params=0, lookupCount=1, lookup[0]=0

        var lookupList = new BeWriter();
        lookupList.U16(1).U16(4);
        // Lookup @ 4: type(2), flag(2), subtableCount(2)=1, subtableOffset[0](2)=8
        lookupList.U16(lookupType).U16(0).U16(1).U16(8);
        lookupList.Bytes(subtable);

        var sl = scriptList.ToArray();
        var fl = featureList.ToArray();
        var ll = lookupList.ToArray();

        int slOff = 10;
        int flOff = slOff + sl.Length;
        int llOff = flOff + fl.Length;
        var gpos = new BeWriter();
        gpos.U16(1).U16(0).U16(slOff).U16(flOff).U16(llOff);
        gpos.Bytes(sl).Bytes(fl).Bytes(ll);
        return gpos.ToArray();
    }

    static readonly (float, float, float)[][] TwoAxisWeightRegions =
    {
        new[] { (0f, 1f, 1f), (0f, 0f, 0f) },
        new[] { (-1f, -1f, 0f), (0f, 0f, 0f) },
    };

    [Fact]
    public void Gpos_pair_and_single_value_records_apply_variation_index_deltas()
    {
        // AwATest-Var.ttf 有 2 个轴（wght, wdth），构造 2 轴 GDEF 1.3 ItemVariationStore：
        // wght=900 (coord=+1) 时 delta[0,0] = -100, delta[0,1] = +40, delta[0,2] = -20
        var store = Store(2, TwoAxisWeightRegions, (new[] { 0 }, new[] { new[] { -100 }, new[] { 40 }, new[] { -20 } }));
        var gdef = BuildGdef13(store);

        // PairPos fmt1: C(4) + A(2) -> vf1 = 0x0004 (XAdvance) | 0x0010 (XPlaDevice) | 0x0040 (XAdvDevice) = 0x0054; vf2 = 0
        // ValueRecord: xAdv(2) = -50, xPlaDev(2) -> (0,1), xAdvDev(2) -> (0,0)
        // Subtable layout:
        //  0: fmt=1, 2: covOff=12, 4: vf1=0x0054, 6: vf2=0, 8: pairSetCount=1, 10: pairSetOff[0]=18
        // 12: Coverage fmt1 (6 bytes): fmt=1, count=1, glyph=C(4)
        // 18: PairSet (10 bytes): count=1, secondGlyph=A(2), xAdv=-50, xPlaDev=28, xAdvDev=34
        // 28: VarIdx (0,1) deltaFormat=0x8000 (6 bytes)
        // 34: VarIdx (0,0) deltaFormat=0x8000 (6 bytes)
        var pairSub = new BeWriter();
        pairSub.U16(1).U16(12).U16(0x0054).U16(0).U16(1).U16(18);
        pairSub.U16(1).U16(1).U16(C);
        pairSub.U16(1).U16(A).I16(-50).U16(28).U16(34);
        pairSub.U16(0).U16(1).U16(0x8000);
        pairSub.U16(0).U16(0).U16(0x8000);
        var gpos = WrapGposSingleLookup(OpenTypeTag.Make("kern"), 2, pairSub.ToArray());

        var face = LoadWith(t =>
        {
            t["GDEF"] = gdef;
            t["GPOS"] = gpos;
        });

        // 默认实例（wght=400）：不叠加 VariationIndex，仅基础字距 -50，偏移为 0
        var defReq = new ShapeRequest("CA", face, 1000) { Script = Script.Latin };
        var defRun = OpenTypeShaper.Instance.Shape(defReq);
        int baseCAdv = face.GetAdvance(C);
        Assert.Equal(baseCAdv - 50, defRun.Advances[0].X);
        Assert.Equal(0, defRun.Offsets[0].X);
        Assert.Equal(-50, OpenTypeShaper.Instance.GetBoundaryKerning(defReq, C, A));

        // 中间实例（wght=650，经 'avar' 映射后的归一化坐标 coord）：按实际 coord 线性缩放增量
        var midReq = new ShapeRequest("CA", face, 1000) { Script = Script.Latin, Variation = Weight(650) };
        float midCoord = face.GetInstance(Weight(650))!.Coords[0];
        Assert.InRange(midCoord, 0.1f, 0.9f);
        int expectedMidAdvDelta = (int)MathF.Floor(-100f * midCoord + 0.5f);
        int expectedMidXDelta = (int)MathF.Floor(40f * midCoord + 0.5f);
        var midRun = OpenTypeShaper.Instance.Shape(midReq);
        int midCAdv = face.GetAdvance(C, Weight(650));
        Assert.Equal(midCAdv - 50 + expectedMidAdvDelta, midRun.Advances[0].X);
        Assert.Equal(expectedMidXDelta, midRun.Offsets[0].X);
        Assert.Equal(-50 + expectedMidAdvDelta, OpenTypeShaper.Instance.GetBoundaryKerning(midReq, C, A));

        // 最大实例（wght=900，coord=1.0）：xAdv += -100（总 -150），xOffset += +40
        var maxReq = new ShapeRequest("CA", face, 1000) { Script = Script.Latin, Variation = Weight(900) };
        var maxRun = OpenTypeShaper.Instance.Shape(maxReq);
        int maxCAdv = face.GetAdvance(C, Weight(900));
        Assert.Equal(maxCAdv - 150, maxRun.Advances[0].X);
        Assert.Equal(40, maxRun.Offsets[0].X);
        Assert.Equal(-150, OpenTypeShaper.Instance.GetBoundaryKerning(maxReq, C, A));

        // 再次切回默认实例，确保不同实例不串缓存
        var defAgain = OpenTypeShaper.Instance.Shape(defReq);
        Assert.Equal(baseCAdv - 50, defAgain.Advances[0].X);
        Assert.Equal(0, defAgain.Offsets[0].X);

        // 提示设备表（deltaFormat=1）必须被忽略
        var hintingSub = pairSub.ToArray();
        hintingSub[38] = 0x00;
        hintingSub[39] = 0x01; // deltaFormat = 1 instead of 0x8000
        var hintingFace = LoadWith(t =>
        {
            t["GDEF"] = gdef;
            t["GPOS"] = WrapGposSingleLookup(OpenTypeTag.Make("kern"), 2, hintingSub);
        });
        Assert.Equal(-50, OpenTypeShaper.Instance.GetBoundaryKerning(
            new ShapeRequest("", hintingFace, 1000) { Script = Script.Latin, Variation = Weight(900) }, C, A));
    }

    [Fact]
    public void Gpos_anchor_format3_and_gdef_ligature_caret_format3_apply_variation_deltas()
    {
        // store: (0,0) = +80, (0,1) = -40, (0,2) = +60
        var store = Store(2, TwoAxisWeightRegions, (new[] { 0 }, new[] { new[] { 80 }, new[] { -40 }, new[] { 60 } }));

        // 1. GDEF 1.3 LigCaretList fmt3：基础插入点 300，VariationIndex (0,2) = +60
        var gdefBytes = BuildGdef13(store, ligGlyph: A, caretCoord: 300, caretVarIndex: (0, 2));
        var face = LoadWith(t => t["GDEF"] = gdefBytes);
        var gdef = face.LayoutData.Gdef!;
        Span<short> carets = stackalloc short[1];

        Assert.True(gdef.TryGetLigatureCarets(A, carets, face.LayoutData.GetGdefVariationScalars(null)));
        Assert.Equal(300, carets[0]);

        var midInst = face.GetInstance(Weight(650))!;
        Assert.True(gdef.TryGetLigatureCarets(A, carets, face.LayoutData.GetGdefVariationScalars(midInst)));
        Assert.Equal(300 + (int)MathF.Floor(60f * midInst.Coords[0] + 0.5f), carets[0]);

        Assert.True(gdef.TryGetLigatureCarets(A, carets, face.LayoutData.GetGdefVariationScalars(face.GetInstance(Weight(900)))));
        Assert.Equal(360, carets[0]);

        // 2. GPOS MarkBasePos (type 4) Anchor Format 3：base anchor (200, 500) + VarIdx (+80, -40)；mark anchor (100, 400) fmt1
        // MarkBasePos subtable:
        //  0: fmt=1, 2: markCov=12, 4: baseCov=18, 6: markClassCount=1, 8: markArray=24, 10: baseArray=36
        // 12: markCov (6B): fmt=1, count=1, glyph=C(4)
        // 18: baseCov (6B): fmt=1, count=1, glyph=A(2)
        // 24: markArray (12B): count=1, class=0, anchorOff=6 -> Anchor fmt1 @ 30: fmt=1, x=100, y=400
        // 36: baseArray (26B): count=1, anchorOff=4 -> Anchor fmt3 @ 40: fmt=3, x=200, y=500, xDev=10, yDev=16
        // 50: VarIdx (0,0) -> +80
        // 56: VarIdx (0,1) -> -40
        var markSub = new BeWriter();
        markSub.U16(1).U16(12).U16(18).U16(1).U16(24).U16(36);
        markSub.U16(1).U16(1).U16(C);
        markSub.U16(1).U16(1).U16(A);
        markSub.U16(1).U16(0).U16(6).U16(1).I16(100).I16(400);
        markSub.U16(1).U16(4).U16(3).I16(200).I16(500).U16(10).U16(16);
        markSub.U16(0).U16(0).U16(0x8000);
        markSub.U16(0).U16(1).U16(0x8000);

        // 需要 GDEF 把 C(4) 标为 Mark(class 3)、A(2) 标为 Base(class 1)，这样 FindBase 能找到基字形
        var gdefWithClasses = new BeWriter();
        // GDEF 1.3 header (18B): glyphClassDef @ 18, varStore @ 34
        // ClassDef fmt2 @ 18 (16B): fmt=2, rangeCount=2, [A..A -> 1], [C..C -> 3]
        gdefWithClasses.U16(1).U16(3).U16(18).U16(0).U16(0).U16(0).U16(0).U32(34);
        gdefWithClasses.U16(2).U16(2).U16(A).U16(A).U16(1).U16(C).U16(C).U16(3);
        gdefWithClasses.Bytes(store);

        var markFace = LoadWith(t =>
        {
            t["GDEF"] = gdefWithClasses.ToArray();
            t["GPOS"] = WrapGposSingleLookup(OpenTypeTag.Make("mark"), 4, markSub.ToArray());
        });

        var defMark = OpenTypeShaper.Instance.Shape(new ShapeRequest("AC", markFace, 1000) { Script = Script.Latin });
        var maxMark = OpenTypeShaper.Instance.Shape(new ShapeRequest("AC", markFace, 1000) { Script = Script.Latin, Variation = Weight(900) });

        // Mark offset relative to base:
        // XOffset = (bx - mx) - baseAdvance (after PropagateAttachments for LTR), YOffset = -(by - my) (y-down in ShapedRun)
        int defBaseAdv = markFace.GetAdvance(A);
        int maxBaseAdv = markFace.GetAdvance(A, Weight(900));
        Assert.Equal((200 - 100) - defBaseAdv, defMark.Offsets[1].X);
        Assert.Equal(-(500 - 400), defMark.Offsets[1].Y);

        Assert.Equal(((200 + 80) - 100) - maxBaseAdv, maxMark.Offsets[1].X);
        Assert.Equal(-((500 - 40) - 400), maxMark.Offsets[1].Y);
    }
}
