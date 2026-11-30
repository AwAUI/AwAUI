using AwAUI.Text.OpenType;
using AwAUI.Unicode;

namespace AwAUI.Text.UnitTests;

public class ComplexScriptAndAatTests
{
    static OpenTypeFace BuildFace(
        (int Cp, int Advance)[] glyphs,
        int extraGlyphs = 0,
        byte[]? gsub = null,
        byte[]? gpos = null,
        byte[]? gdef = null,
        byte[]? morx = null,
        byte[]? kerx = null)
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)), 500); // .notdef = 0
        var map = new List<(int Cp, int Glyph)>();
        foreach (var (cp, adv) in glyphs)
        {
            int gid = sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, Math.Max(100, adv))), adv);
            map.Add((cp, gid));
        }
        for (int i = 0; i < extraGlyphs; i++)
            sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 400)), 400);

        sf.Cmap = SyntheticFont.CmapFormat4(map.ToArray());
        if (gsub is not null) sf.ExtraTables["GSUB"] = gsub;
        if (gpos is not null) sf.ExtraTables["GPOS"] = gpos;
        if (gdef is not null) sf.ExtraTables["GDEF"] = gdef;
        if (morx is not null) sf.ExtraTables["morx"] = morx;
        if (kerx is not null) sf.ExtraTables["kerx"] = kerx;
        return OpenTypeFace.Load(sf.Build());
    }

    static ShapedRun Shape(OpenTypeFace face, string text, Script script) =>
        OpenTypeShaper.Instance.Shape(new ShapeRequest(text, face, face.Metrics.UnitsPerEm) { Script = script });

    // ------------------------------------------------------------------ 1. 印度系文字（Indic）

    [Fact]
    public void Devanagari_pre_base_matra_i_reorders_before_base_and_merges_cluster()
    {
        // क (0915)=g1, ि (093F)=g2
        var face = BuildFace([(0x0915, 600), (0x093F, 250)]);
        var run = Shape(face, "\u0915\u093F", Script.Devanagari);
        Assert.Equal(new ushort[] { 2, 1 }, run.Glyphs.ToArray());
        Assert.Equal(new[] { 0, 0 }, run.Clusters.ToArray());
    }

    [Fact]
    public void Devanagari_conjunct_with_half_form_and_pre_base_matra()
    {
        // क(1), ्(2), त(3), ि(4), half-ka(5)
        var gsub = BuildSimpleGsubLigature("dev2", "half", [1, 2], 5);
        var face = BuildFace([(0x0915, 600), (0x094D, 0), (0x0924, 600), (0x093F, 250)], extraGlyphs: 1, gsub: gsub);

        var run = Shape(face, "\u0915\u094D\u0924\u093F", Script.Devanagari);
        // ि(4) 移到最前，क+् 经 half 变成 5，त(3) 在后
        Assert.Equal(new ushort[] { 4, 5, 3 }, run.Glyphs.ToArray());
        Assert.Equal(new[] { 0, 0, 0 }, run.Clusters.ToArray());
    }

    [Fact]
    public void Devanagari_reph_moves_after_base_and_pre_base_matra_stays_at_front()
    {
        // र(1), ्(2), क(3), ि(4), reph(5)
        var gsub = BuildSimpleGsubLigature("dev2", "rphf", [1, 2], 5);
        var face = BuildFace([(0x0930, 500), (0x094D, 0), (0x0915, 600), (0x093F, 250)], extraGlyphs: 1, gsub: gsub);

        // र + ् + क -> [क(3), reph(5)]
        var run1 = Shape(face, "\u0930\u094D\u0915", Script.Devanagari);
        Assert.Equal(new ushort[] { 3, 5 }, run1.Glyphs.ToArray());
        Assert.Equal(new[] { 0, 0 }, run1.Clusters.ToArray());

        // र + ् + क + ि -> [ि(4), क(3), reph(5)]
        var run2 = Shape(face, "\u0930\u094D\u0915\u093F", Script.Devanagari);
        Assert.Equal(new ushort[] { 4, 3, 5 }, run2.Glyphs.ToArray());
        Assert.Equal(new[] { 0, 0, 0 }, run2.Clusters.ToArray());
    }

    [Fact]
    public void Bengali_and_tamil_split_matra_decomposes_and_reorders_pre_part()
    {
        // Bengali: ক(0995)=1, ে(09C7)=2, া(09BE)=3, ো(09CB)=4 -> 分解为 ে(2) + ক(1) + া(3)
        var bengFace = BuildFace([(0x0995, 600), (0x09C7, 250), (0x09BE, 250), (0x09CB, 500)]);
        var bengRun = Shape(bengFace, "\u0995\u09CB", Script.Bengali);
        Assert.Equal(new ushort[] { 2, 1, 3 }, bengRun.Glyphs.ToArray());

        // Tamil: க(0B95)=1, ெ(0BC6)=2, ா(0BBE)=3, ொ(0BCA)=4 -> 分解为 ெ(2) + க(1) + ா(3)
        var tamlFace = BuildFace([(0x0B95, 600), (0x0BC6, 250), (0x0BBE, 250), (0x0BCA, 500)]);
        var tamlRun = Shape(tamlFace, "\u0B95\u0BCA", Script.Tamil);
        Assert.Equal(new ushort[] { 2, 1, 3 }, tamlRun.Glyphs.ToArray());
    }

    // ------------------------------------------------------------------ 2. 泰文 / 老挝文（Thai / Lao）

    [Fact]
    public void Thai_sara_am_decomposes_and_nikhahit_reorders_before_tone_mark()
    {
        // ก(0E01)=1, ่(0E48)=2, ำ(0E33)=3, ํ(0E4D)=4, า(0E32)=5
        var face = BuildFace([(0x0E01, 600), (0x0E48, 200), (0x0E33, 600), (0x0E4D, 200), (0x0E32, 400)]);

        // ก + ำ -> [ก(1), ํ(4), า(5)]
        var run1 = Shape(face, "\u0E01\u0E33", Script.Thai);
        Assert.Equal(new ushort[] { 1, 4, 5 }, run1.Glyphs.ToArray());
        Assert.Equal(0f, run1.Advances[1].X); // Nikhahit 标记宽度清零

        // ก + ่ + ำ -> [ก(1), ํ(4), ่(2), า(5)]
        var run2 = Shape(face, "\u0E01\u0E48\u0E33", Script.Thai);
        Assert.Equal(new ushort[] { 1, 4, 2, 5 }, run2.Glyphs.ToArray());
    }

    [Fact]
    public void Lao_sara_am_decomposes_into_niggahita_and_sara_aa()
    {
        // ກ(0E81)=1, ຳ(0EB3)=2, ໍ(0ECD)=3, າ(0EB2)=4
        var face = BuildFace([(0x0E81, 600), (0x0EB3, 600), (0x0ECD, 200), (0x0EB2, 400)]);
        var run = Shape(face, "\u0E81\u0EB3", Script.Lao);
        Assert.Equal(new ushort[] { 1, 3, 4 }, run.Glyphs.ToArray());
        Assert.Equal(0f, run.Advances[1].X);
    }

    // ------------------------------------------------------------------ 3. 高棉文 / 缅甸文（Khmer / Myanmar）

    [Fact]
    public void Khmer_pre_base_vowel_and_coeng_ro_reorder_before_base()
    {
        // ក(1780)=1, ្(17D2)=2, រ(179A)=3, េ(17C1)=4, pref-ro(5)
        var gsub = BuildSimpleGsubLigature("khmr", "pref", [2, 3], 5);
        var face = BuildFace([(0x1780, 600), (0x17D2, 0), (0x179A, 500), (0x17C1, 250)], extraGlyphs: 1, gsub: gsub);

        // ក + ្ + រ + េ -> [េ(4), pref-ro(5), ក(1)]
        var run = Shape(face, "\u1780\u17D2\u179A\u17C1", Script.Khmer);
        Assert.Equal(new ushort[] { 4, 5, 1 }, run.Glyphs.ToArray());
        Assert.Equal(new[] { 0, 0, 0 }, run.Clusters.ToArray());
    }

    [Fact]
    public void Myanmar_pre_base_vowel_medial_ra_and_kinzi_reorder()
    {
        // က(1000)=1, ြ(103C)=2, ေ(1031)=3, င(1004)=4, ်(103A)=5, ္(1039)=6, kinzi(7)
        var gsub = BuildSimpleGsubLigature("mym2", "rphf", [4, 5, 6], 7);
        var face = BuildFace([
            (0x1000, 600), (0x103C, 300), (0x1031, 250),
            (0x1004, 600), (0x103A, 0), (0x1039, 0)
        ], extraGlyphs: 1, gsub: gsub);

        // က + ြ + ေ -> [ေ(3), ြ(2), က(1)]
        var run1 = Shape(face, "\u1000\u103C\u1031", Script.Myanmar);
        Assert.Equal(new ushort[] { 3, 2, 1 }, run1.Glyphs.ToArray());

        // Kinzi: င + ် + ္ + က -> [က(1), kinzi(7)]
        var run2 = Shape(face, "\u1004\u103A\u1039\u1000", Script.Myanmar);
        Assert.Equal(new ushort[] { 1, 7 }, run2.Glyphs.ToArray());
    }

    // ------------------------------------------------------------------ 4. USE 通用整形引擎

    [Fact]
    public void Use_reorders_pre_base_vowels_for_sinhala_and_javanese()
    {
        // Sinhala: ක(0D9A)=1, ෙ(0DD9)=2
        var sinhGsub = BuildEmptyGsub("sinh");
        var sinhFace = BuildFace([(0x0D9A, 600), (0x0DD9, 250)], gsub: sinhGsub);
        var sinhRun = Shape(sinhFace, "\u0D9A\u0DD9", Script.Sinhala);
        Assert.Equal(new ushort[] { 2, 1 }, sinhRun.Glyphs.ToArray());

        // Javanese: ꦏ(A98F)=1, ꦺ(A9BA)=2
        var javaGsub = BuildEmptyGsub("java");
        var javaFace = BuildFace([(0xA98F, 600), (0xA9BA, 250)], gsub: javaGsub);
        var javaRun = Shape(javaFace, "\uA98F\uA9BA", Script.Javanese);
        Assert.Equal(new ushort[] { 2, 1 }, javaRun.Glyphs.ToArray());
    }

    // ------------------------------------------------------------------ 5. Apple AAT morx / kerx

    [Fact]
    public void Aat_morx_non_contextual_and_contextual_and_ligature_work_without_gsub()
    {
        // 'a'(1), 'b'(2), 'f'(3), 'i'(4), 'A_alt'(5), 'b_ctx'(6), 'fi'(7)
        var morx = BuildMorxChain(
            // Subtable 1: Type 4 Non-contextual: glyph 1 ('a') -> 5
            BuildMorxSubtable(4, BuildAatLookupFormat8(1, [5])),
            // Subtable 2: Type 1 Contextual: glyph 5 之后的 glyph 2 ('b') -> 6
            BuildMorxContextualSubtable(glyphA: 5, glyphB: 2, replaceB: 6),
            // Subtable 3: Type 2 Ligature: glyph 3 ('f') + glyph 4 ('i') -> 7
            BuildMorxLigatureSubtable(glyph1: 3, glyph2: 4, ligGlyph: 7));

        var face = BuildFace([('a', 500), ('b', 500), ('f', 300), ('i', 300)], extraGlyphs: 3, morx: morx);
        var run = Shape(face, "abfi", Script.Latin);
        Assert.Equal(new ushort[] { 5, 6, 7 }, run.Glyphs.ToArray());
        Assert.Equal(new[] { 0, 1, 2 }, run.Clusters.ToArray());
    }

    [Fact]
    public void Aat_kerx_format0_applies_pair_kerning_and_boundary_kerning()
    {
        // 'A'(1, adv=600), 'V'(2, adv=600), kerx(A, V) = -120
        var kerx = BuildKerxFormat0((1, 2, -120));
        var face = BuildFace([('A', 600), ('V', 600)], kerx: kerx);

        var run = Shape(face, "AV", Script.Latin);
        Assert.Equal(480f, run.Advances[0].X);
        Assert.Equal(600f, run.Advances[1].X);

        float boundary = OpenTypeShaper.Instance.GetBoundaryKerning(
            new ShapeRequest("AV", face, face.Metrics.UnitsPerEm) { Script = Script.Latin }, 1, 2);
        Assert.Equal(-120f, boundary);
    }

    // ------------------------------------------------------------------ 合成表构造辅助

    static byte[] BuildEmptyGsub(string scriptTag)
    {
        var w = new BeWriter();
        w.U32(0x00010000).U16(10).U16(30).U16(32); // Header
        // ScriptList at 10: count=1, tag, offset=8 (from ScriptList=18)
        w.U16(1).Tag(scriptTag).U16(8);
        w.U16(4).U16(0); // Script: defaultLangSys=4, langSysCount=0
        w.U16(0).U16(0xFFFF).U16(0); // LangSys: no required, 0 features
        w.U16(0); // FeatureList: 0
        w.U16(0); // LookupList: 0
        return w.ToArray();
    }

    /// <summary>构造只含一个 LigatureSubst (Type 4) 查找的最小 GSUB 表。</summary>
    static byte[] BuildSimpleGsubLigature(string scriptTag, string featureTag, ushort[] components, ushort ligGlyph)
    {
        // Subtable (LigatureSubstFormat1): header is 8 bytes (format, covOff, ligSetCount, ligSetOff[0])
        var st = new BeWriter();
        // coverage offset=8, ligSetCount=1, ligSetOffset=14
        st.U16(1).U16(8).U16(1).U16(14);
        // Coverage Format 1 at 8: count=1, glyph=components[0] (6 bytes)
        st.U16(1).U16(1).U16(components[0]);
        // LigatureSet at 14: ligCount=1, ligOffset=4 (from LigatureSet=18)
        st.U16(1).U16(4);
        // Ligature at 18: ligGlyph, compCount, components[1..]
        st.U16(ligGlyph).U16(components.Length);
        for (int i = 1; i < components.Length; i++) st.U16(components[i]);

        // GSUB: Header (10) -> ScriptList (20) -> FeatureList (14) -> LookupList (12 + st)
        var w = new BeWriter();
        int scriptListOff = 10;
        int featureListOff = 30;
        int lookupListOff = 44;
        w.U32(0x00010000).U16(scriptListOff).U16(featureListOff).U16(lookupListOff);
        // ScriptList at 10 (20 bytes)
        w.U16(1).Tag(scriptTag).U16(8);
        w.U16(4).U16(0);
        w.U16(0).U16(0xFFFF).U16(1).U16(0);
        // FeatureList at 30 (14 bytes)
        w.U16(1).Tag(featureTag).U16(8).U16(0).U16(1).U16(0);
        // LookupList at 44: count=1, offset=4 (from LookupList=48)
        w.U16(1).U16(4);
        // Lookup at 48: type=4, flag=0, subTableCount=1, offset=8 (from Lookup=56)
        w.U16(4).U16(0).U16(1).U16(8);
        w.Bytes(st.ToArray());
        return w.ToArray();
    }

    static byte[] BuildKerxFormat0(params (ushort Left, ushort Right, short Value)[] pairs)
    {
        var w = new BeWriter();
        w.U16(2).U16(0).U32(1); // version=2, padding=0, nTables=1
        uint subLen = (uint)(28 + pairs.Length * 6);
        w.U32(subLen).U32(0).U32(0); // length, coverage=0 (format 0, horizontal), tupleCount=0
        w.U32((uint)pairs.Length).U32(0).U32(0).U32(0);
        foreach (var (l, r, v) in pairs)
            w.U16(l).U16(r).I16(v);
        return w.ToArray();
    }

    static byte[] BuildMorxChain(params byte[][] subtables)
    {
        var body = new BeWriter();
        foreach (var st in subtables) body.Bytes(st);
        var bodyBytes = body.ToArray();

        var w = new BeWriter();
        w.U16(2).U16(0).U32(1); // version=2, unused=0, nChains=1
        w.U32(1u).U32((uint)(16 + bodyBytes.Length)).U32(0).U32((uint)subtables.Length); // defaultFlags=1
        w.Bytes(bodyBytes);
        return w.ToArray();
    }

    static byte[] BuildMorxSubtable(byte type, byte[] data)
    {
        var w = new BeWriter();
        w.U32((uint)(12 + data.Length)).U32(type).U32(1u); // coverage=type, subFeatureFlags=1
        w.Bytes(data);
        return w.ToArray();
    }

    static byte[] BuildAatLookupFormat8(ushort firstGlyph, ushort[] values)
    {
        var w = new BeWriter();
        w.U16(8).U16(firstGlyph).U16(values.Length);
        foreach (var v in values) w.U16(v);
        return w.ToArray();
    }

    static byte[] BuildMorxContextualSubtable(ushort glyphA, ushort glyphB, ushort replaceB)
    {
        // classes: 0=EOT, 1=OOB, 2=Del, 3=EOL, 4=glyphA, 5=glyphB (nClasses=6)
        ushort first = Math.Min(glyphA, glyphB);
        ushort last = Math.Max(glyphA, glyphB);
        var clsVals = new ushort[last - first + 1];
        for (int i = 0; i < clsVals.Length; i++) clsVals[i] = 1;
        clsVals[glyphA - first] = 4;
        clsVals[glyphB - first] = 5;
        var classTable = BuildAatLookupFormat8(first, clsVals);
        var substTable = BuildAatLookupFormat8(glyphB, [replaceB]);

        // STXHeader(20 bytes): nClasses(4), classOff(4), stateOff(4), entryOff(4), substTablesOff(4)
        // States: 0=start, 1=sawA. Entries: 0=(next=0, nop), 1=(next=1, nop), 2=(next=0, curIdx=0)
        int classOff = 20;
        int stateOff = classOff + classTable.Length;
        int entryOff = stateOff + 2 * 6 * 2;
        int substArrOff = entryOff + 3 * 8;
        int substTblOff = substArrOff + 4;

        var w = new BeWriter();
        w.U32(6).U32((uint)classOff).U32((uint)stateOff).U32((uint)entryOff).U32((uint)substArrOff);
        w.Bytes(classTable);
        // State 0: [0,0,0,0,1,0]
        w.U16(0).U16(0).U16(0).U16(0).U16(1).U16(0);
        // State 1: [0,0,0,0,1,2]
        w.U16(0).U16(0).U16(0).U16(0).U16(1).U16(2);
        // Entry 0: next=0, flags=0, mark=FFFF, cur=FFFF
        w.U16(0).U16(0).U16(0xFFFF).U16(0xFFFF);
        // Entry 1: next=1, flags=0, mark=FFFF, cur=FFFF
        w.U16(1).U16(0).U16(0xFFFF).U16(0xFFFF);
        // Entry 2: next=0, flags=0, mark=FFFF, cur=0
        w.U16(0).U16(0).U16(0xFFFF).U16(0);
        // substTables[0]
        w.U32((uint)substTblOff);
        w.Bytes(substTable);
        return BuildMorxSubtable(1, w.ToArray());
    }

    static byte[] BuildMorxLigatureSubtable(ushort glyph1, ushort glyph2, ushort ligGlyph)
    {
        // classes: 4=glyph1, 5=glyph2, nClasses=6
        ushort first = Math.Min(glyph1, glyph2);
        ushort last = Math.Max(glyph1, glyph2);
        var clsVals = new ushort[last - first + 1];
        for (int i = 0; i < clsVals.Length; i++) clsVals[i] = 1;
        clsVals[glyph1 - first] = 4;
        clsVals[glyph2 - first] = 5;
        var classTable = BuildAatLookupFormat8(first, clsVals);

        // STXHeader(28 bytes): nClasses, classOff, stateOff, entryOff, ligActionOff, compOff, ligOff
        int classOff = 28;
        int stateOff = classOff + classTable.Length;
        int entryOff = stateOff + 2 * 6 * 2;
        int ligActOff = entryOff + 3 * 6;
        int compOff = ligActOff + 8;
        int maxGlyph = Math.Max(glyph1, glyph2);
        int ligOff = compOff + (maxGlyph + 1) * 2;

        var w = new BeWriter();
        w.U32(6).U32((uint)classOff).U32((uint)stateOff).U32((uint)entryOff)
            .U32((uint)ligActOff).U32((uint)compOff).U32((uint)ligOff);
        w.Bytes(classTable);
        // State 0: [0,0,0,0,1,0]
        w.U16(0).U16(0).U16(0).U16(0).U16(1).U16(0);
        // State 1: [0,0,0,0,1,2]
        w.U16(0).U16(0).U16(0).U16(0).U16(1).U16(2);
        // Entry 0: next=0, flags=0, act=0
        w.U16(0).U16(0).U16(0);
        // Entry 1: next=1, flags=SetComponent(0x8000), act=0
        w.U16(1).U16(0x8000).U16(0);
        // Entry 2: next=0, flags=SetComponent|PerformAction(0xA000), act=0
        w.U16(0).U16(0xA000).U16(0);
        // ligActions[0]: offset=0 (pop glyph2 -> comp[glyph2]=0), ligActions[1]: last|store (0xC0000000), offset=0 (pop glyph1 -> comp[glyph1]=0)
        w.U32(0u).U32(0xC0000000u);
        // componentTable[0..maxGlyph] = 0
        for (int g = 0; g <= maxGlyph; g++) w.U16(0);
        // ligatureList[0] = ligGlyph
        w.U16(ligGlyph);
        return BuildMorxSubtable(2, w.ToArray());
    }
}
