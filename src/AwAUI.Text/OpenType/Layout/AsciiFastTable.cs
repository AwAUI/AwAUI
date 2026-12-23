using System;
using System.Runtime.CompilerServices;
using System.Threading;
using AwAUI.Text.Shaping;
using AwAUI.Unicode;

namespace AwAUI.Text.OpenType.Layout;

/// <summary>
/// 单样式可打印 ASCII（0x20..0x7E）的确定性零分配整形加速表：
/// 仅对「主字型已覆盖、非 GDEF 标记、不被任何 GSUB 查找覆盖、且不被成对字距之外的 GPOS 查找覆盖」的字符置位 <see cref="SafeLo"/> / <see cref="SafeHi"/>。
/// 满足该掩码的 ASCII 文本与完整 <see cref="OpenTypeShaper"/> 的输出逐字形、逐 ULP 完全等价，同时省去词级 <see cref="ShapedRun"/> 分配与缓存锁开销。
/// </summary>
internal sealed class AsciiFastTable
{
    public const int FirstChar = 0x20;
    public const int CharCount = 95; // 0x20..0x7E

    public readonly bool IsEnabled;
    public readonly ulong SafeLo, SafeHi;
    public readonly ulong KernFirstLo, KernFirstHi;
    public readonly ushort[] Glyphs;
    public readonly int[] Advances;

    readonly OtFaceData _data;
    readonly ShapePlan _latinPlan;
    readonly ShapePlan _commonPlan;
    // 按 (isLatin ? 95 : 0) + firstIdx 惰性填充的 95 元成对字距行（int.MinValue 表示尚未计算）
    readonly int[]?[] _kernRows;

    public AsciiFastTable(OtFaceData data, uint langTag)
    {
        _data = data;
        var face = data.Face;
        var variations = data.GetFeatureVariations(null);
        _latinPlan = data.GetPlan(Script.Latin, langTag, rtl: false, default, variations);
        _commonPlan = data.GetPlan(Script.Common, langTag, rtl: false, default, variations);

        if (_latinPlan.ArabicFallback || _commonPlan.ArabicFallback)
        {
            IsEnabled = false;
            Glyphs = Array.Empty<ushort>();
            Advances = Array.Empty<int>();
            _kernRows = Array.Empty<int[]?>();
            return;
        }

        var glyphs = new ushort[CharCount];
        var advances = new int[CharCount];
        ulong safeLo = 0, safeHi = 0;
        ulong kernLo = 0, kernHi = 0;

        var gdef = data.Gdef;
        bool hasGdefClasses = gdef is { HasGlyphClasses: true };
        var gsub = data.Gsub;
        var morx = gsub is null ? data.Morx : null;
        var gpos = data.Gpos;
        bool aatKerx = ((_latinPlan.ApplyKerxTable && (_latinPlan.GlobalMask & _latinPlan.KernMask) != 0)
            || (_commonPlan.ApplyKerxTable && (_commonPlan.GlobalMask & _commonPlan.KernMask) != 0))
            && data.Kerx is not null;
        bool legacyKern = ((_latinPlan.ApplyKernTable && (_latinPlan.GlobalMask & _latinPlan.KernMask) != 0)
            || (_commonPlan.ApplyKernTable && (_commonPlan.GlobalMask & _commonPlan.KernMask) != 0))
            && data.Kern is not null;

        // 先收集主字型支持的可打印 ASCII 字形集合，用于精确判定 GSUB Type 4 连字与 Type 6 上下文替换在纯 ASCII 下是否可能触发
        var rawGlyphs = new ushort[CharCount];
        var allowedList = new System.Collections.Generic.List<ushort>(CharCount);
        var allowedSet = new System.Collections.Generic.HashSet<ushort>();
        for (int idx = 0; idx < CharCount; idx++)
        {
            if (face.TryGetGlyph(FirstChar + idx, out ushort g))
            {
                rawGlyphs[idx] = g;
                if (allowedSet.Add(g)) allowedList.Add(g);
            }
        }
        var allowedSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(allowedList);

        for (int idx = 0; idx < CharCount; idx++)
        {
            int cp = FirstChar + idx;
            ushort g = rawGlyphs[idx];
            if (g == 0 && !face.TryGetGlyph(cp, out g)) continue;
            if (hasGdefClasses && gdef!.GetGlyphProps(g) == GlyphProps.Mark) continue;

            if (gsub is not null && (CoveredByActiveGsub(gsub, _latinPlan, g, allowedSpan, allowedSet)
                || CoveredByActiveGsub(gsub, _commonPlan, g, allowedSpan, allowedSet)))
                continue;
            if (morx is not null && !morx.IsGlyphNeutral(g))
                continue;

            bool hasPairKern = aatKerx || legacyKern;
            if (gpos is not null)
            {
                if (!CheckGposSafety(gpos, _latinPlan, g, ref hasPairKern)) continue;
                if (!CheckGposSafety(gpos, _commonPlan, g, ref hasPairKern)) continue;
            }

            glyphs[idx] = g;
            advances[idx] = face.GetAdvance(g);
            if (cp < 64)
            {
                safeLo |= 1UL << cp;
                if (hasPairKern) kernLo |= 1UL << cp;
            }
            else
            {
                safeHi |= 1UL << (cp - 64);
                if (hasPairKern) kernHi |= 1UL << (cp - 64);
            }
        }

        IsEnabled = (safeLo | safeHi) != 0;
        SafeLo = safeLo;
        SafeHi = safeHi;
        KernFirstLo = kernLo;
        KernFirstHi = kernHi;
        Glyphs = glyphs;
        Advances = advances;
        _kernRows = (kernLo | kernHi) != 0 ? new int[]?[CharCount * 2] : Array.Empty<int[]?>();
    }

    static bool CoveredByActiveGsub(LayoutTable gsub, ShapePlan plan, ushort g,
        ReadOnlySpan<ushort> allowedGlyphs, System.Collections.Generic.HashSet<ushort> allowedSet)
    {
        uint globalMask = plan.GlobalMask;
        var stages = plan.GsubStages;
        for (int s = 0; s < stages.Length; s++)
        {
            var stage = stages[s];
            for (int i = 0; i < stage.Length; i++)
            {
                // 默认 ASCII 整形只启用 plan.GlobalMask 中的特性（如 numr/dnom/frac 等默认关闭的查找不会触发）
                if ((stage[i].Mask & globalMask) == 0) continue;
                if (gsub.MayTriggerGsubOnGlyphSet(stage[i].Lookup, g, allowedGlyphs, allowedSet)) return true;
            }
        }
        return false;
    }

    static bool CheckGposSafety(LayoutTable gpos, ShapePlan plan, ushort g, ref bool hasPairKern)
    {
        if (!plan.ApplyGpos) return true;
        uint globalMask = plan.GlobalMask;
        var lookups = plan.GposLookups;
        var pairKern = plan.PairKernLookups;
        for (int i = 0; i < lookups.Length; i++)
        {
            if ((lookups[i].Mask & globalMask) == 0) continue;
            var lookup = lookups[i].Lookup;
            if (!gpos.CoversPrimary(lookup, g)) continue;
            if (lookup.Type != 2) return false;
            // 必须是包含在 PairKernLookups 中且仅修改首个字形 XAdvance（vf2 == 0、无偏移）的纯字距子表
            bool inPairKern = false;
            for (int k = 0; k < pairKern.Length; k++)
            {
                if (ReferenceEquals(pairKern[k], lookup)) { inPairKern = true; break; }
            }
            if (!inPairKern || !gpos.IsPureFirstXAdvancePair(lookup, g)) return false;
            hasPairKern = true;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSafe(char c) =>
        c < 64 ? ((SafeLo >> c) & 1UL) != 0 : c < 128 && ((SafeHi >> (c - 64)) & 1UL) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MayHaveKernFirst(char c) =>
        c < 64 ? ((KernFirstLo >> c) & 1UL) != 0 : c < 128 && ((KernFirstHi >> (c - 64)) & 1UL) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetPairKern(char first, char second, bool isLatin)
    {
        if (!MayHaveKernFirst(first)) return 0;
        int i1 = first - FirstChar;
        int i2 = second - FirstChar;
        int rowIdx = (isLatin ? CharCount : 0) + i1;
        var row = Volatile.Read(ref _kernRows[rowIdx]);
        if (row is null)
        {
            row = BuildKernRow(i1, isLatin ? _latinPlan : _commonPlan);
            Volatile.Write(ref _kernRows[rowIdx], row);
        }
        return row[i2];
    }

    int[] BuildKernRow(int firstIdx, ShapePlan plan)
    {
        var row = new int[CharCount];
        ushort g1 = Glyphs[firstIdx];
        var gpos = _data.Gpos;
        var pairLookups = plan.PairKernLookups;
        if (pairLookups.Length > 0 && gpos is not null)
        {
            for (int j = 0; j < CharCount; j++)
            {
                ushort g2 = Glyphs[j];
                if (g2 == 0) continue;
                int total = 0;
                for (int k = 0; k < pairLookups.Length; k++)
                {
                    var l = pairLookups[k];
                    if (l.Broken) continue;
                    try
                    {
                        if (OtApplyContext.TryGetPairAdjustment(gpos, l, g1, g2, out int adv)) total += adv;
                    }
                    catch (InvalidFontException)
                    {
                        l.Broken = true;
                    }
                }
                row[j] = total;
            }
        }
        if ((plan.GlobalMask & plan.KernMask) != 0)
        {
            if (plan.ApplyKerxTable && _data.Kerx is { } kerx)
            {
                for (int j = 0; j < CharCount; j++)
                {
                    ushort g2 = Glyphs[j];
                    if (g2 != 0) row[j] += kerx.GetKerning(g1, g2);
                }
            }
            else if (plan.ApplyKernTable)
            {
                var face = _data.Face;
                for (int j = 0; j < CharCount; j++)
                {
                    ushort g2 = Glyphs[j];
                    if (g2 != 0) row[j] += face.GetKerning(g1, g2);
                }
            }
        }
        return row;
    }
}
