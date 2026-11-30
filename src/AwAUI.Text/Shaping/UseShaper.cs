using System;
using AwAUI.Text.OpenType;
using AwAUI.Text.OpenType.Layout;
using AwAUI.Unicode;

namespace AwAUI.Text.Shaping;

/// <summary>
/// Universal Shaping Engine（USE）与高棉/缅甸文整形器：
/// <list type="bullet">
/// <item>高棉文（Khmer）：前置元音（U+17C1..17C3）重排到音节首、Coeng+Ro（pref）重排到基辅音前、Coeng+辅音（blwf/pstf）掩码与簇合并。</item>
/// <item>缅甸文（Myanmar）：前置元音（U+1031 / U+1084）重排到音节首、Medial Ra（U+103C, pref）重排到基辅音前、Kinzi（U+1004+103A+1039, rphf）重排到基辅音后。</item>
/// <item>USE 通用复杂文字（藏文、僧伽罗、爪哇、巴厘、占文、兰纳、悉昙、婆罗米等）：音节簇划分、VPre/MPre/VMPre 前置、Repha 后置、rphf/pref/blwf/pstf 掩码与簇合并。</item>
/// </list>
/// </summary>
internal static class UseShaper
{
    public enum UseCat : byte
    {
        O = 0,
        B,      // Base
        GB,     // Generic Base (U+25CC)
        H,      // Halant / Virama / Coeng
        N,      // Nukta
        R,      // Repha / Kinzi / Robat
        SUB,    // Subjoined consonant (e.g. Tibetan)
        MPre,   // Medial Pre (e.g. Myanmar U+103C)
        MAbv,
        MBlw,
        MPst,
        VPre,   // Vowel Pre (e.g. Khmer U+17C1..17C3, Myanmar U+1031)
        VAbv,
        VBlw,
        VPst,
        VMPre,
        VMAbv,
        VMBlw,
        VMPst,
        FAbv,
        FBlw,
        FPst,
        SM,     // Syllable Modifier
        Asat,   // Myanmar Asat (U+103A)
        ZWJ,
        ZWNJ,
    }

    public static void Preprocess(OpenTypeFace face, GlyphBuffer b, Script script, GdefTable? gdef)
    {
        if (script != Script.Khmer) return;
        // 高棉文双段元音（OE/YA/IE/OO/AU）在字型存在分解字形时拆分为 U+17C1 + 后半部分
        bool gdefClasses = gdef is { HasGlyphClasses: true };
        for (int i = 0; i < b.Len; i++)
        {
            int second = b.Info[i].CodePoint switch
            {
                0x17BE => 0x17B8, // OE -> E + II (近似视觉分解，若字型无 17BE 则保留)
                0x17C0 => 0x17BF,
                0x17C4 => 0x17B6, // OO -> E + AA
                0x17C5 => 0x17C5,
                _ => 0,
            };
            if (second == 0 || second == b.Info[i].CodePoint) continue;
            // 仅当字型缺少原组合字形但有分解字形时才拆分，避免破坏 GSUB 对原码点的连字规则
            if (b.Info[i].Glyph != 0) continue;
            if (!face.TryGetGlyph(0x17C1, out ushort g1) || !face.TryGetGlyph(second, out ushort g2)) continue;
            var orig = b.Info[i];
            b.Info[i] = new GlyphInfo
            {
                CodePoint = 0x17C1,
                Glyph = g1,
                Cluster = orig.Cluster,
                Mask = orig.Mask,
                Flags = UFlags.Continuation,
                Props = gdefClasses ? gdef!.GetGlyphProps(g1) : GlyphProps.Mark,
            };
            InsertAt(b, i + 1, new GlyphInfo
            {
                CodePoint = second,
                Glyph = g2,
                Cluster = orig.Cluster,
                Mask = orig.Mask,
                Flags = UFlags.Continuation,
                Props = gdefClasses ? gdef!.GetGlyphProps(g2) : GlyphProps.Mark,
            });
            i++;
        }
    }

    public static void SetupMasksAndReorder(GlyphBuffer b, ShapePlan plan, Script script)
    {
        var info = b.Info;
        int n = b.Len;
        for (int i = 0; i < n; i++)
            info[i].ComplexCat = (byte)Classify(info[i].CodePoint, script);

        int sylIdx = 1;
        int idx = 0;
        while (idx < n)
        {
            int start = idx;
            bool isCluster = ScanCluster(info, n, script, ref idx);
            ushort sylTag = (ushort)((sylIdx << 4) | (isCluster ? 1 : 0));
            for (int k = start; k < idx; k++) info[k].Syllable = sylTag;
            if (isCluster)
                InitialReorderCluster(b, plan, script, start, idx);
            sylIdx++;
        }
    }

    static bool ScanCluster(GlyphInfo[] info, int n, Script script, ref int idx)
    {
        int i = idx;
        UseCat c0 = (UseCat)info[i].ComplexCat;

        // 缅甸文 Kinzi: Nga (U+1004) + Asat (U+103A) + Virama (U+1039) + Base
        bool hasPrefixRepha = false;
        if (script == Script.Myanmar && i + 3 < n &&
            info[i].CodePoint == 0x1004 &&
            info[i + 1].CodePoint == 0x103A &&
            info[i + 2].CodePoint == 0x1039 &&
            (UseCat)info[i + 3].ComplexCat is UseCat.B or UseCat.GB)
        {
            i += 3;
            hasPrefixRepha = true;
        }
        else if (c0 == UseCat.R && i + 1 < n && (UseCat)info[i + 1].ComplexCat is UseCat.B or UseCat.GB)
        {
            i++;
            hasPrefixRepha = true;
        }

        if (i >= n || (UseCat)info[i].ComplexCat is not (UseCat.B or UseCat.GB))
        {
            if (!hasPrefixRepha)
            {
                idx = i + 1;
                return false;
            }
        }
        else
        {
            i++;
            // Nukta*
            while (i < n && (UseCat)info[i].ComplexCat == UseCat.N) i++;

            // (Halant (B | GB) N* | SUB N*)*
            while (i < n)
            {
                UseCat c = (UseCat)info[i].ComplexCat;
                if (c == UseCat.H)
                {
                    if (i + 1 < n && (UseCat)info[i + 1].ComplexCat is UseCat.B or UseCat.GB)
                    {
                        i += 2;
                        while (i < n && (UseCat)info[i].ComplexCat == UseCat.N) i++;
                        continue;
                    }
                    // 尾随 Halant（如高棉文或缅甸文 Asat）
                    i++;
                    break;
                }
                if (c == UseCat.SUB)
                {
                    i++;
                    while (i < n && (UseCat)info[i].ComplexCat == UseCat.N) i++;
                    continue;
                }
                if (c == UseCat.ZWJ && i + 1 < n && (UseCat)info[i + 1].ComplexCat == UseCat.H)
                {
                    i += 2;
                    if (i < n && (UseCat)info[i].ComplexCat is UseCat.B or UseCat.GB)
                    {
                        i++;
                        continue;
                    }
                    break;
                }
                break;
            }
        }

        // Medials, Vowels, Finals, VowelModifiers, SyllableModifiers, Asat
        while (i < n && (UseCat)info[i].ComplexCat is
            UseCat.MPre or UseCat.MAbv or UseCat.MBlw or UseCat.MPst or
            UseCat.VPre or UseCat.VAbv or UseCat.VBlw or UseCat.VPst or
            UseCat.FAbv or UseCat.FBlw or UseCat.FPst or
            UseCat.VMPre or UseCat.VMAbv or UseCat.VMBlw or UseCat.VMPst or
            UseCat.Asat or UseCat.SM or UseCat.R)
        {
            i++;
        }

        idx = i;
        return true;
    }

    static void InitialReorderCluster(GlyphBuffer b, ShapePlan plan, Script script, int start, int end)
    {
        var info = b.Info;
        if (end - start < 2) return;

        // 1. 句首 Kinzi / Repha 标记 rphf
        int rephLen = 0;
        if (script == Script.Myanmar && start + 3 < end &&
            info[start].CodePoint == 0x1004 && info[start + 1].CodePoint == 0x103A && info[start + 2].CodePoint == 0x1039)
        {
            rephLen = 3;
            info[start].Mask |= plan.IndicRphfMask;
            info[start + 1].Mask |= plan.IndicRphfMask;
            info[start + 2].Mask |= plan.IndicRphfMask;
        }
        else if ((UseCat)info[start].ComplexCat == UseCat.R)
        {
            rephLen = 1;
            info[start].Mask |= plan.IndicRphfMask;
        }

        // 2. 高棉文 Coeng+Ro (pref) 与 Coeng+C (blwf/pstf)；缅甸文 Medial Ra (pref) 与 Virama+C (blwf)
        for (int k = start + rephLen; k < end; k++)
        {
            if (script == Script.Khmer && info[k].CodePoint == 0x17D2 && k + 1 < end)
            {
                if (info[k + 1].CodePoint == 0x179A && plan.IndicPrefMask != 0)
                {
                    info[k].Mask |= plan.IndicPrefMask;
                    info[k + 1].Mask |= plan.IndicPrefMask;
                }
                else
                {
                    info[k].Mask |= plan.IndicBlwfMask | plan.IndicPstfMask;
                    info[k + 1].Mask |= plan.IndicBlwfMask | plan.IndicPstfMask;
                }
                k++;
            }
            else if ((UseCat)info[k].ComplexCat == UseCat.H && k + 1 < end && (UseCat)info[k + 1].ComplexCat is UseCat.B or UseCat.GB)
            {
                info[k].Mask |= plan.IndicBlwfMask | plan.IndicPstfMask;
                info[k + 1].Mask |= plan.IndicBlwfMask | plan.IndicPstfMask;
                k++;
            }
            else if ((UseCat)info[k].ComplexCat == UseCat.MPre && plan.IndicPrefMask != 0)
            {
                info[k].Mask |= plan.IndicPrefMask;
            }
        }

        // 3. 把 VPre / MPre / VMPre 移到基辅音之前（Reph 之后）
        // 顺序：VPre（最前） -> MPre（紧靠基辅音） -> Base
        int basePos = start + rephLen;
        while (basePos < end && (UseCat)info[basePos].ComplexCat is not (UseCat.B or UseCat.GB)) basePos++;
        if (basePos >= end) return;

        int preInsert = start + rephLen;
        // 先移 VPre / VMPre 到 preInsert
        for (int k = basePos + 1; k < end; k++)
        {
            UseCat c = (UseCat)info[k].ComplexCat;
            if (c is UseCat.VPre or UseCat.VMPre)
            {
                var item = info[k];
                Array.Copy(info, preInsert, info, preInsert + 1, k - preInsert);
                info[preInsert] = item;
                IndicShaper.MergeClusterRange(info, preInsert, k + 1);
                preInsert++;
                basePos++;
            }
        }
        // 再移 MPre 到基辅音之前（VPre 之后）
        for (int k = basePos + 1; k < end; k++)
        {
            if ((UseCat)info[k].ComplexCat == UseCat.MPre)
            {
                var item = info[k];
                Array.Copy(info, preInsert, info, preInsert + 1, k - preInsert);
                info[preInsert] = item;
                IndicShaper.MergeClusterRange(info, preInsert, k + 1);
                preInsert++;
                basePos++;
            }
        }
    }

    public static void FinalReorder(GlyphBuffer b, ShapePlan plan, Script script)
    {
        var info = b.Info;
        int n = b.Len;
        int idx = 0;
        while (idx < n)
        {
            ushort syl = info[idx].Syllable;
            int start = idx;
            while (idx < n && info[idx].Syllable == syl) idx++;
            if ((syl & 0x0F) == 1 && idx - start >= 2)
                FinalReorderCluster(b, plan, script, start, idx);
        }
    }

    static void FinalReorderCluster(GlyphBuffer b, ShapePlan plan, Script script, int start, int end)
    {
        var info = b.Info;

        // 1. 识别仍在开头的 Reph / Kinzi（带有 rphf 掩码）
        int rephLen = 0;
        if (plan.IndicRphfMask != 0 && (info[start].Mask & plan.IndicRphfMask) != 0)
        {
            while (start + rephLen < end && (info[start + rephLen].Mask & plan.IndicRphfMask) != 0)
            {
                rephLen++;
                if ((info[start].Props & GlyphProps.Ligated) != 0) break;
            }
        }

        // 2. 高棉文 Coeng+Ro (pref) 若仍在基辅音后，移到基辅音前（VPre 之后）
        if (plan.IndicPrefMask != 0)
        {
            int prefStart = -1, prefEnd = -1;
            for (int k = start + rephLen; k < end; k++)
            {
                if ((info[k].Mask & plan.IndicPrefMask) != 0)
                {
                    if (prefStart < 0) prefStart = k;
                    prefEnd = k + 1;
                }
                else if (prefStart >= 0) break;
            }
            if (prefStart > start + rephLen)
            {
                int target = start + rephLen;
                while (target < prefStart && (UseCat)info[target].ComplexCat is UseCat.VPre or UseCat.VMPre) target++;
                if (target < prefStart)
                {
                    MoveSlice(info, prefStart, prefEnd, target);
                    IndicShaper.MergeClusterRange(info, target, prefEnd);
                }
            }
        }

        // 3. 把开头的 Reph / Kinzi 移到基辅音及核心元音之后、音节修饰符之前
        if (rephLen > 0 && start + rephLen < end)
        {
            int target = end;
            while (target > start + rephLen && (UseCat)info[target - 1].ComplexCat is
                UseCat.SM or UseCat.VMAbv or UseCat.VMBlw or UseCat.VMPst or UseCat.FAbv or UseCat.FBlw or UseCat.FPst)
            {
                target--;
            }
            if (target > start + rephLen)
            {
                MoveSliceForward(info, start, start + rephLen, target);
                IndicShaper.MergeClusterRange(info, start, target);
            }
        }
        _ = script;
    }

    // ------------------------------------------------------------------ 分类

    public static UseCat Classify(int cp, Script script)
    {
        if (cp == 0x200D) return UseCat.ZWJ;
        if (cp == 0x200C) return UseCat.ZWNJ;
        if (cp == 0x25CC) return UseCat.GB;

        if (script == Script.Khmer)
        {
            if (cp == 0x17D2) return UseCat.H;
            if (cp == 0x17CC) return UseCat.R;
            if (cp is >= 0x17C1 and <= 0x17C3) return UseCat.VPre;
            if (cp is 0x17B7 or 0x17B8 or 0x17B9 or 0x17BA or 0x17C6 or (>= 0x17C9 and <= 0x17D1) or 0x17DD) return UseCat.VAbv;
            if (cp is 0x17BB or 0x17BC or 0x17BD) return UseCat.VBlw;
            if (cp is 0x17B6 or 0x17BE or 0x17BF or 0x17C0 or 0x17C4 or 0x17C5) return UseCat.VPst;
            if (cp is 0x17C7 or 0x17C8) return UseCat.SM;
            if (cp is (>= 0x1780 and <= 0x17B3)) return UseCat.B;
            return UseCat.O;
        }

        if (script == Script.Myanmar)
        {
            if (cp == 0x1039) return UseCat.H;
            if (cp == 0x103A) return UseCat.Asat;
            if (cp == 0x103C) return UseCat.MPre;
            if (cp is 0x103B or 0x103E) return UseCat.MPst;
            if (cp is 0x103D or 0x105E or 0x105F or 0x1060) return UseCat.MBlw;
            if (cp is 0x1031 or 0x1084) return UseCat.VPre;
            if (cp is 0x102D or 0x102E or 0x1032 or 0x1033 or 0x1034 or 0x1035 or 0x1071 or 0x1072 or 0x1073 or 0x1074 or 0x1085) return UseCat.VAbv;
            if (cp is 0x102F or 0x1030) return UseCat.VBlw;
            if (cp is 0x102B or 0x102C or 0x1062 or 0x1067 or 0x1068 or 0x1083) return UseCat.VPst;
            if (cp is 0x1036 or 0x1037 or 0x1038 or 0x1087 or 0x1088 or 0x1089 or 0x108A or 0x108B or 0x108C or 0x108D or 0x108F) return UseCat.SM;
            if (cp is (>= 0x1000 and <= 0x102A) or 0x103F or (>= 0x1050 and <= 0x1055) or 0x105A or 0x105B or 0x105C or 0x105D or 0x1061 or 0x1065 or 0x1066 or (>= 0x106E and <= 0x1070) or (>= 0x1075 and <= 0x1081) or 0x108E)
                return UseCat.B;
            return UseCat.O;
        }

        // USE 通用分类：覆盖藏文、僧伽罗、爪哇、巴厘、巽他、占文、兰纳、布吉、巴塔克、悉昙、婆罗米等常见字符
        if (script == Script.Tibetan)
        {
            if (cp is >= 0x0F90 and <= 0x0FBC) return UseCat.SUB;
            if (cp is 0x0F72 or 0x0F7A or 0x0F7B or 0x0F7C or 0x0F7D or 0x0F80) return UseCat.VAbv;
            if (cp is 0x0F71 or 0x0F74 or 0x0F75) return UseCat.VBlw;
            if (cp is 0x0F7E or 0x0F7F or 0x0F82 or 0x0F83) return UseCat.SM;
            if (cp is >= 0x0F40 and <= 0x0F6C) return UseCat.B;
        }
        if (script == Script.Sinhala)
        {
            if (cp == 0x0DCA) return UseCat.H;
            if (cp is 0x0DD9 or 0x0DDA or 0x0DDB or 0x0DDC or 0x0DDD or 0x0DDE) return UseCat.VPre;
            if (cp is 0x0DD2 or 0x0DD3) return UseCat.VAbv;
            if (cp is 0x0DD4 or 0x0DD6) return UseCat.VBlw;
            if (cp is 0x0DCF or 0x0DD0 or 0x0DD1 or 0x0DDF) return UseCat.VPst;
            if (cp is 0x0D82 or 0x0D83) return UseCat.SM;
            if (cp is >= 0x0D85 and <= 0x0DC6) return UseCat.B;
        }
        if (script == Script.Javanese)
        {
            if (cp == 0xA9C0) return UseCat.H;
            if (cp == 0xA9B3) return UseCat.N;
            if (cp is 0xA9BA or 0xA9BB) return UseCat.VPre;
            if (cp is 0xA9B6 or 0xA9B7 or 0xA9BC) return UseCat.VAbv;
            if (cp is 0xA9B8 or 0xA9B9) return UseCat.VBlw;
            if (cp is 0xA9B4 or 0xA9B5) return UseCat.VPst;
            if (cp is 0xA9BD or 0xA9BE or 0xA9BF) return UseCat.MBlw;
            if (cp is 0xA980 or 0xA981 or 0xA982 or 0xA983) return UseCat.SM;
            if (cp is >= 0xA984 and <= 0xA9B2) return UseCat.B;
        }
        if (script == Script.Balinese)
        {
            if (cp == 0x1B44) return UseCat.H;
            if (cp == 0x1B34) return UseCat.N;
            if (cp is 0x1B3E or 0x1B3F) return UseCat.VPre;
            if (cp is 0x1B36 or 0x1B37 or 0x1B42) return UseCat.VAbv;
            if (cp is 0x1B38 or 0x1B39 or 0x1B3A or 0x1B3B or 0x1B3C or 0x1B3D) return UseCat.VBlw;
            if (cp is 0x1B35 or 0x1B40 or 0x1B41 or 0x1B43) return UseCat.VPst;
            if (cp is 0x1B00 or 0x1B01 or 0x1B02 or 0x1B03 or 0x1B04) return UseCat.SM;
            if (cp is >= 0x1B05 and <= 0x1B33) return UseCat.B;
        }
        if (script == Script.TaiTham)
        {
            if (cp == 0x1A60) return UseCat.H;
            if (cp is 0x1A6E or 0x1A6F or 0x1A70 or 0x1A71 or 0x1A72) return UseCat.VPre;
            if (cp is 0x1A55) return UseCat.MPre;
            if (cp is >= 0x1A20 and <= 0x1A54) return UseCat.B;
        }
        if (script == Script.Cham)
        {
            if (cp is 0xAA2F or 0xAA30) return UseCat.VPre;
            if (cp == 0xAA34) return UseCat.MPre;
            if (cp is >= 0xAA00 and <= 0xAA28) return UseCat.B;
        }
        if (script == Script.NewTaiLue)
        {
            if (cp is 0x19B5 or 0x19B6 or 0x19B7 or 0x19BA) return UseCat.VPre;
            if (cp is >= 0x1980 and <= 0x19AB) return UseCat.B;
        }

        // 通用 Unicode 类别回退（覆盖其余 USE 婆罗米系文字：Virama=Mn 且 ccc==9）
        int ccc = UnicodeData.GetCombiningClass(cp);
        if (ccc == 9) return UseCat.H;
        if (ccc == 7) return UseCat.N;
        var gc = UnicodeData.GetGeneralCategory(cp);
        return gc switch
        {
            GeneralCategory.OtherLetter => UseCat.B,
            GeneralCategory.NonspacingMark => UseCat.VAbv,
            GeneralCategory.SpacingMark => UseCat.VPst,
            _ => UseCat.O,
        };
    }

    static void InsertAt(GlyphBuffer b, int index, in GlyphInfo item)
    {
        if (b.Len + 1 > b.MaxLength) return;
        if (b.Info.Length < b.Len + 1)
        {
            var next = new GlyphInfo[Math.Max(b.Len + 1, b.Info.Length * 2)];
            Array.Copy(b.Info, next, b.Len);
            b.Info = next;
        }
        if (index < b.Len)
            Array.Copy(b.Info, index, b.Info, index + 1, b.Len - index);
        b.Info[index] = item;
        b.Len++;
    }

    static void MoveSlice(GlyphInfo[] info, int srcStart, int srcEnd, int dstStart)
    {
        int count = srcEnd - srcStart;
        var tmp = new GlyphInfo[count];
        Array.Copy(info, srcStart, tmp, 0, count);
        Array.Copy(info, dstStart, info, dstStart + count, srcStart - dstStart);
        Array.Copy(tmp, 0, info, dstStart, count);
    }

    static void MoveSliceForward(GlyphInfo[] info, int srcStart, int srcEnd, int dstEnd)
    {
        int count = srcEnd - srcStart;
        var tmp = new GlyphInfo[count];
        Array.Copy(info, srcStart, tmp, 0, count);
        Array.Copy(info, srcEnd, info, srcStart, dstEnd - srcEnd);
        Array.Copy(tmp, 0, info, dstEnd - count, count);
    }
}
