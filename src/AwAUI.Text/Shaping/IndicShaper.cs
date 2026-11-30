using System;
using AwAUI.Text.OpenType;
using AwAUI.Text.OpenType.Layout;
using AwAUI.Unicode;

namespace AwAUI.Text.Shaping;

/// <summary>
/// 印度系文字（Devanagari、Bengali、Gurmukhi、Gujarati、Oriya、Tamil、Telugu、Kannada、Malayalam）与泰/老挝文整形器：
/// <list type="bullet">
/// <item>泰/老挝：Sara Am（U+0E33 / U+0EB3）分解为 Nikhahit + Sara Aa，并把 Nikhahit 移到声调符号之前。</item>
/// <item>印度系：双段元音附标（split matra）分解、音节切分、基辅音识别、特性掩码（rphf / half / blwf / pstf / pref）设置、
/// 前置元音（M_Pre）重排与基本 GSUB 后的 Reph / pref 最终重排及簇合并。</item>
/// </list>
/// </summary>
internal static class IndicShaper
{
    public enum Cat : byte
    {
        X = 0,
        C,      // 辅音
        Ra,     // 特殊辅音 Ra
        V,      // 独立元音
        N,      // Nukta
        H,      // Halant / Virama
        ZWJ,
        ZWNJ,
        M,      // 从属元音附标（Matra）
        SM,     // 音节修饰符（Anusvara / Visarga / Candrabindu）
        VD,     // 吠陀符号
        A,      // Avagraha
        Placeholder,
        DottedCircle,
    }

    public enum Pos : byte
    {
        Start = 0,
        Pre,
        Above,
        Below,
        Post,
        End,
    }

    public enum SyllableType : byte
    {
        NonIndic = 0,
        Consonant = 1,
        Vowel = 2,
        Standalone = 3,
    }

    // ------------------------------------------------------------------ 泰文 / 老挝文

    public static void PreprocessThaiLao(OpenTypeFace face, GlyphBuffer b, Script script, GdefTable? gdef)
    {
        bool lao = script == Script.Lao;
        int saraAm = lao ? 0x0EB3 : 0x0E33;
        int nikhahit = lao ? 0x0ECD : 0x0E4D;
        int saraAa = lao ? 0x0EB2 : 0x0E32;

        if (!face.TryGetGlyph(nikhahit, out ushort nikGlyph) || !face.TryGetGlyph(saraAa, out ushort aaGlyph))
            return;

        bool gdefClasses = gdef is { HasGlyphClasses: true };
        for (int i = 0; i < b.Len; i++)
        {
            if (b.Info[i].CodePoint != saraAm) continue;
            var orig = b.Info[i];
            int cluster = i > 0 && IsThaiLaoConsonantOrMark(b.Info[i - 1].CodePoint, lao)
                ? b.Info[i - 1].Cluster
                : orig.Cluster;

            var nik = new GlyphInfo
            {
                CodePoint = nikhahit,
                Glyph = nikGlyph,
                Cluster = cluster,
                Mask = orig.Mask,
                Flags = UFlags.NonspacingMark | UFlags.Continuation,
                Ccc = MarkOrdering.ModifiedCombiningClass(nikhahit),
                Props = gdefClasses ? gdef!.GetGlyphProps(nikGlyph) : GlyphProps.Mark,
            };
            var aa = new GlyphInfo
            {
                CodePoint = saraAa,
                Glyph = aaGlyph,
                Cluster = orig.Cluster,
                Mask = orig.Mask,
                Flags = UFlags.Continuation,
                Props = gdefClasses ? gdef!.GetGlyphProps(aaGlyph) : GlyphProps.BaseGlyph,
            };

            b.Info[i] = nik;
            InsertAt(b, i + 1, aa);
            i++;
        }
    }

    /// <summary>泰/老挝文：把 Nikhahit（U+0E4D / U+0ECD）移到声调符号（U+0E48..0E4B / U+0EC8..0ECB）之前。</summary>
    public static void ReorderThaiLaoMarks(GlyphBuffer b)
    {
        var info = b.Info;
        int n = b.Len;
        for (int i = 1; i < n; i++)
        {
            int cp = info[i].CodePoint;
            if (cp is not (0x0E4D or 0x0ECD)) continue;
            int j = i;
            while (j > 0 && IsThaiLaoToneMark(info[j - 1].CodePoint)) j--;
            if (j < i)
            {
                var tmp = info[i];
                Array.Copy(info, j, info, j + 1, i - j);
                info[j] = tmp;
                MergeClusterRange(info, j, i + 1);
            }
        }
    }

    static bool IsThaiLaoToneMark(int cp) => cp is (>= 0x0E48 and <= 0x0E4C) or (>= 0x0EC8 and <= 0x0ECC);

    static bool IsThaiLaoConsonantOrMark(int cp, bool lao) => lao
        ? cp is (>= 0x0E81 and <= 0x0EAE) or (>= 0x0EC8 and <= 0x0ECC)
        : cp is (>= 0x0E01 and <= 0x0E2E) or (>= 0x0E48 and <= 0x0E4C);

    // ------------------------------------------------------------------ 印度系预处理（双段元音分解）

    public static void Preprocess(OpenTypeFace face, GlyphBuffer b, Script script, GdefTable? gdef)
    {
        bool gdefClasses = gdef is { HasGlyphClasses: true };
        for (int i = 0; i < b.Len; i++)
        {
            if (!TrySplitMatra(b.Info[i].CodePoint, script, out int p1, out int p2, out int p3)) continue;
            if (!face.TryGetGlyph(p1, out ushort g1) || !face.TryGetGlyph(p2, out ushort g2)) continue;
            ushort g3 = 0;
            if (p3 != 0 && !face.TryGetGlyph(p3, out g3)) continue;

            var orig = b.Info[i];
            b.Info[i] = MakeMatraInfo(orig, p1, g1, gdef, gdefClasses);
            InsertAt(b, i + 1, MakeMatraInfo(orig, p2, g2, gdef, gdefClasses));
            i++;
            if (p3 != 0)
            {
                InsertAt(b, i + 1, MakeMatraInfo(orig, p3, g3, gdef, gdefClasses));
                i++;
            }
        }
    }

    static GlyphInfo MakeMatraInfo(in GlyphInfo orig, int cp, ushort glyph, GdefTable? gdef, bool gdefClasses)
    {
        var gc = UnicodeData.GetGeneralCategory(cp);
        UFlags fl = gc == GeneralCategory.NonspacingMark ? UFlags.NonspacingMark | UFlags.Continuation : UFlags.Continuation;
        return new GlyphInfo
        {
            CodePoint = cp,
            Glyph = glyph,
            Cluster = orig.Cluster,
            Mask = orig.Mask,
            Flags = fl,
            Ccc = MarkOrdering.ModifiedCombiningClass(cp),
            Props = gdefClasses ? gdef!.GetGlyphProps(glyph) : (gc == GeneralCategory.NonspacingMark ? GlyphProps.Mark : GlyphProps.BaseGlyph),
        };
    }

    static bool TrySplitMatra(int cp, Script script, out int p1, out int p2, out int p3)
    {
        p3 = 0;
        switch (cp)
        {
            // Bengali
            case 0x09CB when script == Script.Bengali: p1 = 0x09C7; p2 = 0x09BE; return true;
            case 0x09CC when script == Script.Bengali: p1 = 0x09C7; p2 = 0x09D7; return true;
            // Oriya
            case 0x0B48 when script == Script.Oriya: p1 = 0x0B47; p2 = 0x0B56; return true;
            case 0x0B4B when script == Script.Oriya: p1 = 0x0B47; p2 = 0x0B3E; return true;
            case 0x0B4C when script == Script.Oriya: p1 = 0x0B47; p2 = 0x0B57; return true;
            // Tamil
            case 0x0BCA when script == Script.Tamil: p1 = 0x0BC6; p2 = 0x0BBE; return true;
            case 0x0BCB when script == Script.Tamil: p1 = 0x0BC7; p2 = 0x0BBE; return true;
            case 0x0BCC when script == Script.Tamil: p1 = 0x0BC6; p2 = 0x0BD7; return true;
            // Telugu
            case 0x0C48 when script == Script.Telugu: p1 = 0x0C46; p2 = 0x0C56; return true;
            // Kannada
            case 0x0CC0 when script == Script.Kannada: p1 = 0x0CBF; p2 = 0x0CD5; return true;
            case 0x0CC7 when script == Script.Kannada: p1 = 0x0CC6; p2 = 0x0CD5; return true;
            case 0x0CC8 when script == Script.Kannada: p1 = 0x0CC6; p2 = 0x0CD6; return true;
            case 0x0CCA when script == Script.Kannada: p1 = 0x0CC6; p2 = 0x0CC2; return true;
            case 0x0CCB when script == Script.Kannada: p1 = 0x0CC6; p2 = 0x0CC2; p3 = 0x0CD5; return true;
            // Malayalam
            case 0x0D4A when script == Script.Malayalam: p1 = 0x0D46; p2 = 0x0D3E; return true;
            case 0x0D4B when script == Script.Malayalam: p1 = 0x0D47; p2 = 0x0D3E; return true;
            case 0x0D4C when script == Script.Malayalam: p1 = 0x0D46; p2 = 0x0D57; return true;
            default: p1 = p2 = 0; return false;
        }
    }

    // ------------------------------------------------------------------ 音节切分、掩码与初始重排

    public static void SetupMasksAndReorder(GlyphBuffer b, ShapePlan plan, Script script)
    {
        var info = b.Info;
        int n = b.Len;
        for (int i = 0; i < n; i++)
        {
            var (cat, pos) = Classify(info[i].CodePoint, script);
            info[i].ComplexCat = (byte)cat;
            info[i].ComplexPos = (byte)pos;
        }

        // 切分音节并执行初始重排
        int sylIdx = 1;
        int idx = 0;
        while (idx < n)
        {
            int start = idx;
            SyllableType sylType = ScanSyllable(info, n, ref idx);
            ushort sylTag = (ushort)((sylIdx << 4) | (int)sylType);
            for (int k = start; k < idx; k++) info[k].Syllable = sylTag;
            if (sylType != SyllableType.NonIndic)
                InitialReorderSyllable(b, plan, script, start, idx, sylType);
            sylIdx++;
        }
    }

    static SyllableType ScanSyllable(GlyphInfo[] info, int n, ref int idx)
    {
        int i = idx;
        Cat c0 = (Cat)info[i].ComplexCat;

        if (c0 is Cat.C or Cat.Ra)
        {
            // ConsonantSyllable: (C N? (H ZWJ? | ZWJ H))* C N? (H ZWJ? | (ZWNJ? H)?)? M* SM* VD*
            while (i < n)
            {
                Cat c = (Cat)info[i].ComplexCat;
                if (c is not (Cat.C or Cat.Ra)) break;
                i++;
                if (i < n && (Cat)info[i].ComplexCat == Cat.N) i++;
                if (i < n && (Cat)info[i].ComplexCat == Cat.H)
                {
                    i++;
                    if (i < n && (Cat)info[i].ComplexCat == Cat.ZWJ)
                    {
                        i++;
                        // ZWJ 后若无辅音则结束
                        if (i >= n || (Cat)info[i].ComplexCat is not (Cat.C or Cat.Ra)) break;
                    }
                    else if (i < n && (Cat)info[i].ComplexCat is (Cat.C or Cat.Ra))
                    {
                        continue;
                    }
                    else
                    {
                        break;
                    }
                }
                else if (i + 1 < n && (Cat)info[i].ComplexCat == Cat.ZWJ && (Cat)info[i + 1].ComplexCat == Cat.H)
                {
                    i += 2;
                    if (i >= n || (Cat)info[i].ComplexCat is not (Cat.C or Cat.Ra)) break;
                }
                else
                {
                    if (i + 1 < n && (Cat)info[i].ComplexCat == Cat.ZWNJ && (Cat)info[i + 1].ComplexCat == Cat.H)
                        i += 2;
                    break;
                }
            }
            while (i < n && (Cat)info[i].ComplexCat == Cat.M) i++;
            while (i < n && (Cat)info[i].ComplexCat == Cat.SM) i++;
            while (i < n && (Cat)info[i].ComplexCat == Cat.VD) i++;
            idx = i;
            return SyllableType.Consonant;
        }

        if (c0 == Cat.V)
        {
            i++;
            if (i < n && (Cat)info[i].ComplexCat == Cat.N) i++;
            while (i + 1 < n && ((Cat)info[i].ComplexCat == Cat.H ||
                   (i + 2 < n && (Cat)info[i].ComplexCat == Cat.ZWJ && (Cat)info[i + 1].ComplexCat == Cat.H)))
            {
                if ((Cat)info[i].ComplexCat == Cat.ZWJ) i++;
                i++;
                if (i < n && (Cat)info[i].ComplexCat is (Cat.C or Cat.Ra))
                {
                    i++;
                    if (i < n && (Cat)info[i].ComplexCat == Cat.N) i++;
                }
                else break;
            }
            while (i < n && (Cat)info[i].ComplexCat == Cat.M) i++;
            while (i < n && (Cat)info[i].ComplexCat == Cat.SM) i++;
            while (i < n && (Cat)info[i].ComplexCat == Cat.VD) i++;
            idx = i;
            return SyllableType.Vowel;
        }

        if (c0 is Cat.Placeholder or Cat.DottedCircle)
        {
            i++;
            if (i < n && (Cat)info[i].ComplexCat == Cat.N) i++;
            if (i < n && (Cat)info[i].ComplexCat == Cat.H) i++;
            while (i < n && (Cat)info[i].ComplexCat == Cat.M) i++;
            while (i < n && (Cat)info[i].ComplexCat == Cat.SM) i++;
            while (i < n && (Cat)info[i].ComplexCat == Cat.VD) i++;
            idx = i;
            return SyllableType.Standalone;
        }

        idx = i + 1;
        return SyllableType.NonIndic;
    }

    static void InitialReorderSyllable(GlyphBuffer b, ShapePlan plan, Script script, int start, int end, SyllableType sylType)
    {
        var info = b.Info;
        if (sylType != SyllableType.Consonant) return;

        // 1. 检查句首 Reph：Ra + H（不紧跟 ZWJ，且后面还有至少一个辅音）
        bool hasReph = false;
        if (start + 2 < end &&
            (Cat)info[start].ComplexCat == Cat.Ra &&
            (Cat)info[start + 1].ComplexCat == Cat.H &&
            (Cat)info[start + 2].ComplexCat != Cat.ZWJ)
        {
            for (int k = start + 2; k < end; k++)
            {
                if ((Cat)info[k].ComplexCat is Cat.C or Cat.Ra)
                {
                    hasReph = true;
                    break;
                }
            }
        }

        // 2. 确定基辅音位置（baseIdx）
        int baseIdx = start;
        int limit = end;
        // 若存在后置 H + Ra 且字型支持 pref（如 Malayalam / Telugu / Kannada / Bengali），则最后一个非 Ra 辅音可作为基辅音
        for (int k = end - 1; k >= (hasReph ? start + 2 : start); k--)
        {
            Cat c = (Cat)info[k].ComplexCat;
            if (c is Cat.C or Cat.Ra)
            {
                if (c == Cat.Ra && k >= start + 2 && (Cat)info[k - 1].ComplexCat == Cat.H && plan.IndicPrefMask != 0)
                {
                    // 检查前面是否还有辅音
                    bool prevCons = false;
                    for (int p = k - 2; p >= (hasReph ? start + 2 : start); p--)
                    {
                        if ((Cat)info[p].ComplexCat is Cat.C or Cat.Ra) { prevCons = true; break; }
                    }
                    if (prevCons) continue;
                }
                baseIdx = k;
                break;
            }
        }
        _ = limit;

        // 3. 设置每字形特性掩码
        if (hasReph)
        {
            info[start].Mask |= plan.IndicRphfMask;
            info[start + 1].Mask |= plan.IndicRphfMask;
        }

        // half: 基辅音之前的辅音与 Halant
        int halfStart = hasReph ? start + 2 : start;
        for (int k = halfStart; k < baseIdx; k++)
            info[k].Mask |= plan.IndicHalfMask;

        // 基辅音之后的连缀：pref / blwf / pstf
        for (int k = baseIdx + 1; k < end; k++)
        {
            Cat c = (Cat)info[k].ComplexCat;
            if (c == Cat.H && k + 1 < end && (Cat)info[k + 1].ComplexCat == Cat.Ra && plan.IndicPrefMask != 0)
            {
                info[k].Mask |= plan.IndicPrefMask;
                info[k + 1].Mask |= plan.IndicPrefMask;
                k++;
            }
            else if (c == Cat.H && k + 1 < end && (Cat)info[k + 1].ComplexCat is Cat.C or Cat.Ra)
            {
                info[k].Mask |= plan.IndicBlwfMask | plan.IndicPstfMask;
                info[k + 1].Mask |= plan.IndicBlwfMask | plan.IndicPstfMask;
                k++;
            }
        }

        // 4. 初始重排：把前置元音附标（Pos.Pre）移到基簇开头（Reph 之后）
        int preTarget = hasReph ? start + 2 : start;
        for (int k = baseIdx + 1; k < end; k++)
        {
            if ((Cat)info[k].ComplexCat == Cat.M && (Pos)info[k].ComplexPos == Pos.Pre)
            {
                var matra = info[k];
                Array.Copy(info, preTarget, info, preTarget + 1, k - preTarget);
                info[preTarget] = matra;
                MergeClusterRange(info, preTarget, k + 1);
                preTarget++;
                baseIdx++;
            }
        }
        _ = script;
    }

    // ------------------------------------------------------------------ 基本 GSUB 后的最终重排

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
            if ((SyllableType)(syl & 0x0F) == SyllableType.Consonant)
                FinalReorderSyllable(b, plan, script, start, idx);
        }
    }

    static void FinalReorderSyllable(GlyphBuffer b, ShapePlan plan, Script script, int start, int end)
    {
        var info = b.Info;
        if (end - start < 2) return;

        // 1. 查找基辅音（第一个非前置元音、非 Reph 的基字形）
        bool hasReph = plan.IndicRphfMask != 0 && (info[start].Mask & plan.IndicRphfMask) != 0;
        int rephLen = 0;
        if (hasReph)
        {
            rephLen = 1;
            // 若 rphf 未连字成单字形，Ra + H 仍在开头
            if (start + 1 < end && (info[start + 1].Mask & plan.IndicRphfMask) != 0 && (info[start].Props & GlyphProps.Ligated) == 0)
                rephLen = 2;
        }

        // 2. 若有 pref（前置 Ra）且在基辅音之后，移到基辅音之前（但在 M_Pre 之后）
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
                while (target < prefStart && (Pos)info[target].ComplexPos == Pos.Pre) target++;
                if (target < prefStart)
                {
                    MoveSlice(info, prefStart, prefEnd, target);
                    MergeClusterRange(info, target, prefEnd);
                }
            }
        }

        // 3. 确保任何残留的 M_Pre 位于音节开头（Reph 之后）
        int mPreTarget = start + rephLen;
        for (int k = mPreTarget; k < end; k++)
        {
            if ((Cat)info[k].ComplexCat == Cat.M && (Pos)info[k].ComplexPos == Pos.Pre)
            {
                if (k > mPreTarget)
                {
                    var m = info[k];
                    Array.Copy(info, mPreTarget, info, mPreTarget + 1, k - mPreTarget);
                    info[mPreTarget] = m;
                    MergeClusterRange(info, mPreTarget, k + 1);
                }
                mPreTarget++;
            }
        }

        // 4. Reph 重排：从 start 移到基辅音及后置元音之后、音节修饰符（SM / VD）之前
        if (hasReph && start + rephLen < end)
        {
            int target = end;
            // 停在 SM / VD 之前
            while (target > start + rephLen && (Cat)info[target - 1].ComplexCat is Cat.SM or Cat.VD)
                target--;
            // Telugu / Kannada / Malayalam / Tamil 中 Reph 停在后置辅音后、Above/Post 元音前（若有）
            if (script is Script.Telugu or Script.Kannada or Script.Malayalam or Script.Tamil)
            {
                while (target > start + rephLen && (Cat)info[target - 1].ComplexCat == Cat.M &&
                       (Pos)info[target - 1].ComplexPos is Pos.Above or Pos.Post)
                    target--;
            }
            if (target > start + rephLen)
            {
                MoveSliceForward(info, start, start + rephLen, target);
                MergeClusterRange(info, start, target);
            }
        }
    }

    // ------------------------------------------------------------------ 印度系字符分类

    public static (Cat Cat, Pos Pos) Classify(int cp, Script script)
    {
        if (cp == 0x200D) return (Cat.ZWJ, Pos.End);
        if (cp == 0x200C) return (Cat.ZWNJ, Pos.End);
        if (cp == 0x25CC) return (Cat.DottedCircle, Pos.Start);
        if (cp == 0x00A0) return (Cat.Placeholder, Pos.Start);

        int blockBase = script switch
        {
            Script.Devanagari => 0x0900,
            Script.Bengali => 0x0980,
            Script.Gurmukhi => 0x0A00,
            Script.Gujarati => 0x0A80,
            Script.Oriya => 0x0B00,
            Script.Tamil => 0x0B80,
            Script.Telugu => 0x0C00,
            Script.Kannada => 0x0C80,
            Script.Malayalam => 0x0D00,
            _ => -1,
        };
        if (blockBase < 0 || cp < blockBase || cp >= blockBase + 0x80)
            return (Cat.X, Pos.End);

        int off = cp - blockBase;

        // 通用布局偏移（0x00..0x7F 在九种印度系文字中高度一致，按具体文字微调）
        if (off is 0x01 or 0x02 or 0x03) return (Cat.SM, Pos.End);
        if (off == 0x3C) return (Cat.N, Pos.Below);
        if (off == 0x3D) return (Cat.A, Pos.End);
        if (off == 0x4D) return (Cat.H, Pos.Below);
        if (off is >= 0x05 and <= 0x14) return (Cat.V, Pos.Start);
        if (off is 0x60 or 0x61) return (Cat.V, Pos.Start);
        if (off == 0x30) return (Cat.Ra, Pos.Start);
        if (off is >= 0x15 and <= 0x39) return (Cat.C, Pos.Start);
        if (off is >= 0x58 and <= 0x5F) return (Cat.C, Pos.Start);

        // 特定文字差异
        if (script == Script.Bengali && off == 0x70) return (Cat.SM, Pos.End);
        if (script == Script.Gurmukhi && off is 0x70 or 0x71) return (Cat.SM, Pos.End);
        if (script == Script.Gurmukhi && off is 0x72 or 0x73) return (Cat.V, Pos.Start);
        if (script == Script.Devanagari && off is >= 0x51 and <= 0x54) return (Cat.VD, Pos.End);
        if (script == Script.Devanagari && off is >= 0x72 and <= 0x77) return (Cat.V, Pos.Start);
        if (script == Script.Devanagari && off is >= 0x78 and <= 0x7F) return (Cat.C, Pos.Start);

        // 从属元音附标（Matra）与位置
        if (off == 0x3F) // Short I: Devanagari / Bengali / Gurmukhi / Gujarati / Oriya 为 Pre
        {
            Pos p = script is Script.Tamil or Script.Telugu or Script.Kannada or Script.Malayalam ? Pos.Above : Pos.Pre;
            return (Cat.M, p);
        }
        if (off == 0x46) // E: Tamil / Telugu / Kannada / Malayalam 为 Pre
        {
            Pos p = script is Script.Tamil or Script.Telugu or Script.Kannada or Script.Malayalam ? Pos.Pre : Pos.Above;
            return (Cat.M, p);
        }
        if (off == 0x47) // EE / E: Bengali / Oriya / Tamil / Malayalam 为 Pre
        {
            Pos p = script is Script.Bengali or Script.Oriya or Script.Tamil or Script.Malayalam ? Pos.Pre : Pos.Above;
            return (Cat.M, p);
        }
        if (off == 0x48) // AI: Bengali / Tamil / Malayalam 为 Pre
        {
            Pos p = script is Script.Bengali or Script.Tamil or Script.Malayalam ? Pos.Pre : Pos.Above;
            return (Cat.M, p);
        }
        if (off is 0x3E or 0x40 or 0x49 or 0x4A or 0x4B or 0x4C) return (Cat.M, Pos.Post);
        if (off is 0x41 or 0x42 or 0x43 or 0x44 or 0x62 or 0x63) return (Cat.M, Pos.Below);
        if (off is 0x45 or 0x55 or 0x56 or 0x57) return (Cat.M, Pos.Above);

        return (Cat.X, Pos.End);
    }

    // ------------------------------------------------------------------ 辅助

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

    internal static void MergeClusterRange(GlyphInfo[] info, int start, int end)
    {
        if (end - start < 2) return;
        int cluster = info[start].Cluster;
        for (int i = start + 1; i < end; i++)
            if (info[i].Cluster < cluster) cluster = info[i].Cluster;
        for (int i = start; i < end; i++) info[i].Cluster = cluster;
    }
}
