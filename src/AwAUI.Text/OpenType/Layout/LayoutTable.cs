using System;
using System.Collections.Generic;
using System.Threading;

namespace AwAUI.Text.OpenType.Layout;

/// <summary>一个已解析的查找：类型（已穿透扩展子表）、标志、子表的绝对偏移与覆盖摘要。</summary>
internal sealed class OtLookup
{
    public OtLookup(int type, int flag, int markFilteringSet, int[] subtables, GlyphDigest[] subtableDigests, GlyphDigest digest)
    {
        Type = type;
        Flag = flag;
        MarkFilteringSet = markFilteringSet;
        Subtables = subtables;
        SubtableDigests = subtableDigests;
        Digest = digest;
    }

    /// <summary>查找类型（GSUB 1–8、GPOS 1–9；扩展类型已替换为实际类型）。</summary>
    public int Type { get; }
    public int Flag { get; }
    public int MarkFilteringSet { get; }
    /// <summary>各子表相对表开头的偏移（同一查找中的扩展子表都指向同一实际类型）。</summary>
    public int[] Subtables { get; }
    public GlyphDigest Digest { get; }
    /// <summary>每个子表首个字形的覆盖摘要（与 <see cref="Subtables"/> 一一对应）：逐子表快速排除，免去大型 Coverage 表的二分查找。</summary>
    public GlyphDigest[] SubtableDigests { get; }

    /// <summary>匹配属性：低 16 位为 LookupFlag，高 16 位为标记过滤集。</summary>
    public uint Props => (uint)Flag | ((Flag & LookupFlags.UseMarkFilteringSet) != 0 ? (uint)MarkFilteringSet << 16 : 0);

    /// <summary>应用时出现数据错误：此后跳过（坏字体不会在每个字形上反复抛异常）。</summary>
    public volatile bool Broken;
}

internal static class LookupFlags
{
    public const int RightToLeft = 0x0001;
    public const int IgnoreBaseGlyphs = 0x0002;
    public const int IgnoreLigatures = 0x0004;
    public const int IgnoreMarks = 0x0008;
    public const int IgnoreFlags = 0x000E;
    public const int UseMarkFilteringSet = 0x0010;
    public const int MarkAttachmentType = 0xFF00;
}

/// <summary>
/// 'GSUB' 或 'GPOS' 表的公共部分：ScriptList、FeatureList、LookupList 与 FeatureVariations（版本 1.1）。
/// 查找按需解析并缓存（线程安全：解析在锁内进行，结果不可变）。
/// 不可信输入：许多查找可以指向同一个查找表、许多子表可以共享同一个（很大的）覆盖表，解析工作量因此不受表大小约束；
/// 解析预算与表长度成正比（子表引用各计 1，覆盖表按条目数计且按偏移只计算一次），子表引用超出预算的查找视为损坏，
/// 覆盖表超出预算时摘要退化为「全部可能」（只影响速度，不影响结果）。
/// </summary>
internal sealed class LayoutTable
{
    readonly ReadOnlyMemory<byte> _data;
    readonly int _scriptList, _featureList, _lookupList;
    readonly OtLookup?[] _lookups;
    readonly bool _isGpos;
    readonly object _parseLock = new();
    long _parseBudget;
    Dictionary<int, GlyphDigest>? _coverageDigests;

    /// <summary>扩展查找的类型：GSUB 7，GPOS 9。</summary>
    int ExtensionType => _isGpos ? 9 : 7;

    readonly int _featureVariations;

    LayoutTable(ReadOnlyMemory<byte> data, bool isGpos)
    {
        _data = data;
        _isGpos = isGpos;
        var s = data.Span;
        if (Be.U16(s, 0) != 1) throw new InvalidFontException("Unsupported layout table version.");
        _scriptList = Be.U16(s, 4);
        _featureList = Be.U16(s, 6);
        _lookupList = Be.U16(s, 8);
        // 版本 1.1 才有；偏移无效时只是没有特性变化，不影响整张表
        if (Be.U16(s, 2) >= 1 && s.Length >= 14 && Be.U32(s, 10) is var variations && variations < (uint)s.Length)
            _featureVariations = (int)variations;
        int count = _lookupList != 0 ? Be.U16(s, _lookupList) : 0;
        _lookups = new OtLookup?[count];
        _parseBudget = Math.Max(1L << 16, 8L * data.Length);
    }

    public static LayoutTable Parse(ReadOnlyMemory<byte> data, bool isGpos) => new(data, isGpos);

    public ReadOnlyMemory<byte> Data => _data;
    public int LookupCount => _lookups.Length;

    // ------------------------------------------------------------------ Script / LangSys / Feature

    /// <summary>查找文字表；返回其偏移，不存在时 −1。</summary>
    public int FindScript(uint tag)
    {
        if (_scriptList == 0) return -1;
        var s = _data.Span;
        int count = Be.U16(s, _scriptList);
        for (int i = 0; i < count; i++)
        {
            int r = _scriptList + 2 + i * 6;
            if (Be.U32(s, r) == tag) return _scriptList + Be.U16(s, r + 4);
        }
        return -1;
    }

    /// <summary>文字表中的语言系统；找不到指定语言时用默认语言系统；都没有时 −1。</summary>
    public int FindLangSys(int script, uint langTag)
    {
        var s = _data.Span;
        if (langTag != 0)
        {
            int count = Be.U16(s, script + 2);
            for (int i = 0; i < count; i++)
            {
                int r = script + 4 + i * 6;
                if (Be.U32(s, r) == langTag) return script + Be.U16(s, r + 4);
            }
        }
        int def = Be.U16(s, script);
        return def != 0 ? script + def : -1;
    }

    /// <summary>语言系统中的特性（必需特性以 isRequired 标出）。</summary>
    public void GetLangSysFeatures(int langSys, List<int> features, out int required)
    {
        var s = _data.Span;
        required = Be.U16(s, langSys + 2);
        if (required == 0xFFFF) required = -1;
        int count = Be.U16(s, langSys + 4);
        for (int i = 0; i < count; i++) features.Add(Be.U16(s, langSys + 6 + i * 2));
    }

    public uint GetFeatureTag(int featureIndex)
    {
        var s = _data.Span;
        int count = Be.U16(s, _featureList);
        if ((uint)featureIndex >= (uint)count) return 0;
        return Be.U32(s, _featureList + 2 + featureIndex * 6);
    }

    /// <summary>特性引用的查找；<paramref name="variation"/> 是命中的特性变化记录序号（−1 表示没有）。</summary>
    public void GetFeatureLookups(int featureIndex, List<int> lookups, int variation = -1)
    {
        var s = _data.Span;
        int count = Be.U16(s, _featureList);
        if ((uint)featureIndex >= (uint)count) return;
        int start = lookups.Count;
        if (variation >= 0)
        {
            try
            {
                if (FindSubstituteFeature(featureIndex, variation) is int substitute and >= 0)
                {
                    ReadFeature(s, substitute, lookups);
                    return;
                }
            }
            catch (InvalidFontException)
            {
                // 替换表损坏：沿用默认特性表
                lookups.RemoveRange(start, lookups.Count - start);
            }
        }
        ReadFeature(s, _featureList + Be.U16(s, _featureList + 2 + featureIndex * 6 + 4), lookups);
    }

    static void ReadFeature(ReadOnlySpan<byte> s, int feature, List<int> lookups)
    {
        int n = Be.U16(s, feature + 2);
        for (int i = 0; i < n; i++) lookups.Add(Be.U16(s, feature + 4 + i * 2));
    }

    // ------------------------------------------------------------------ FeatureVariations

    /// <summary>
    /// 第一个全部条件都满足归一化坐标 <paramref name="coords"/> 的记录序号；没有或数据损坏时 −1。
    /// 求值的条件总数与表长度成正比（许多记录可以指向同一个很长的条件集）。
    /// </summary>
    public int FindFeatureVariation(ReadOnlySpan<float> coords)
    {
        int table = _featureVariations;
        if (table == 0) return -1;
        var s = _data.Span;
        try
        {
            if (Be.U16(s, table) != 1) return -1;
            uint count = Be.U32(s, table + 4);
            if (count > (uint)(s.Length - table - 8) / 8) return -1;
            int budget = s.Length + 4096;
            for (int i = 0; i < (int)count; i++)
            {
                if (--budget < 0) return -1;
                int offset = Be.Offset32(s, table + 8 + i * 8);
                if (offset == 0) return i;   // 空条件集：总是匹配
                int set = table + offset;
                int conditions = Be.U16(s, set);
                bool match = true;
                for (int c = 0; c < conditions && match; c++)
                {
                    if (--budget < 0) return -1;
                    int condition = set + Be.Offset32(s, set + 2 + c * 4);
                    // 只定义了格式 1（轴取值范围）；未知格式视为不满足
                    if (Be.U16(s, condition) != 1) match = false;
                    else
                    {
                        int axis = Be.U16(s, condition + 2);
                        int coord = axis < coords.Length ? (int)MathF.Round(coords[axis] * 16384f) : 0;
                        match = coord >= Be.I16(s, condition + 4) && coord <= Be.I16(s, condition + 6);
                    }
                }
                if (match) return i;
            }
        }
        catch (InvalidFontException)
        {
        }
        return -1;
    }

    /// <summary>记录 <paramref name="variation"/> 为特性 <paramref name="featureIndex"/> 给出的替换特性表偏移，没有时 −1。</summary>
    int FindSubstituteFeature(int featureIndex, int variation)
    {
        var s = _data.Span;
        int offset = Be.Offset32(s, _featureVariations + 8 + variation * 8 + 4);
        if (offset == 0) return -1;
        int table = _featureVariations + offset;
        if (Be.U16(s, table) != 1) return -1;
        int count = Be.U16(s, table + 4);
        for (int i = 0; i < count; i++)
        {
            int record = table + 6 + i * 6;
            if (Be.U16(s, record) == featureIndex) return table + Be.Offset32(s, record + 2);
        }
        return -1;
    }

    // ------------------------------------------------------------------ Lookup

    public OtLookup? GetLookup(int index)
    {
        if ((uint)index >= (uint)_lookups.Length) return null;
        var l = Volatile.Read(ref _lookups[index]);
        if (l is not null) return l;
        lock (_parseLock)
        {
            l = Volatile.Read(ref _lookups[index]);
            if (l is not null) return l;
            try
            {
                l = ParseLookup(index);
            }
            catch (InvalidFontException)
            {
                l = new OtLookup(0, 0, 0, Array.Empty<int>(), Array.Empty<GlyphDigest>(), default) { Broken = true };
            }
            Volatile.Write(ref _lookups[index], l);
            return l;
        }
    }

    OtLookup ParseLookup(int index)
    {
        var s = _data.Span;
        int lookup = _lookupList + Be.U16(s, _lookupList + 2 + index * 2);
        int type = Be.U16(s, lookup);
        int flag = Be.U16(s, lookup + 2);
        int count = Be.U16(s, lookup + 4);
        int markSet = (flag & LookupFlags.UseMarkFilteringSet) != 0 ? Be.U16(s, lookup + 6 + count * 2) : 0;
        var subtables = new int[count];
        var digests = new GlyphDigest[count];
        int actualType = type;
        var digest = new GlyphDigest();
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            if (--_parseBudget < 0) throw new InvalidFontException("Layout table has too many subtable references.");
            int st = lookup + Be.U16(s, lookup + 6 + i * 2);
            if (type == ExtensionType)
            {
                // 扩展子表：format(1) extensionLookupType extensionOffset(32 位，相对扩展子表)
                if (Be.U16(s, st) != 1) continue;
                int extType = Be.U16(s, st + 2);
                long target = st + (long)Be.U32(s, st + 4);
                if (target >= s.Length || extType == ExtensionType) continue;
                if (actualType == ExtensionType) actualType = extType;
                else if (extType != actualType) continue;   // 同一查找中的扩展子表类型必须一致
                st = (int)target;
            }
            var d = new GlyphDigest();
            try
            {
                AddPrimaryCoverage(ref d, s, st, actualType);
            }
            catch (InvalidFontException)
            {
                d.AddAll();
            }
            digest.Union(d);
            digests[n] = d;
            subtables[n++] = st;
        }
        if (n != count)
        {
            Array.Resize(ref subtables, n);
            Array.Resize(ref digests, n);
        }
        return new OtLookup(actualType == ExtensionType ? 0 : actualType, flag, markSet, subtables, digests, digest);
    }

    /// <summary>子表首个（输入）字形可能命中的集合。</summary>
    void AddPrimaryCoverage(ref GlyphDigest d, ReadOnlySpan<byte> s, int st, int type)
    {
        int format = Be.U16(s, st);
        bool contextual = _isGpos ? type is 7 or 8 : type is 5 or 6;
        bool chain = _isGpos ? type == 8 : type == 6;
        if (contextual && format == 3)
        {
            if (!chain)
            {
                // glyphCount seqLookupCount coverageOffsets[]
                if (Be.U16(s, st + 2) == 0) return;
                AddCoverage(ref d, s, st + Be.U16(s, st + 6));
            }
            else
            {
                int backtrack = Be.U16(s, st + 2);
                int p = st + 4 + backtrack * 2;
                int input = Be.U16(s, p);
                if (input == 0) return;
                AddCoverage(ref d, s, st + Be.U16(s, p + 2));
            }
            return;
        }
        // 其他所有子表（含上下文格式 1 / 2、反向链式、所有 GPOS 类型）的覆盖表都在 +2
        AddCoverage(ref d, s, st + Be.U16(s, st + 2));
    }

    /// <summary>覆盖表的摘要：按偏移缓存（共享的覆盖表只扫描一次），按条目数计入解析预算，预算不足时退化为全部可能。</summary>
    void AddCoverage(ref GlyphDigest d, ReadOnlySpan<byte> s, int offset)
    {
        var memo = _coverageDigests ??= new Dictionary<int, GlyphDigest>();
        if (!memo.TryGetValue(offset, out var cd))
        {
            long cost = 1 + Be.U16(s, offset + 2);
            if (_parseBudget >= cost)
            {
                _parseBudget -= cost;
                Ot.AddCoverage(ref cd, s, offset);
            }
            else cd.AddAll();
            memo[offset] = cd;
        }
        d.Union(cd);
    }

    /// <summary>精确判定字形 <paramref name="glyph"/> 是否位于 <paramref name="lookup"/> 任意子表的首个输入覆盖表中。</summary>
    public bool CoversPrimary(OtLookup lookup, ushort glyph)
    {
        if (lookup.Broken || !lookup.Digest.MayHave(glyph)) return false;
        var s = _data.Span;
        int type = lookup.Type;
        bool contextual = _isGpos ? type is 7 or 8 : type is 5 or 6;
        bool chain = _isGpos ? type == 8 : type == 6;
        var subtables = lookup.Subtables;
        var digests = lookup.SubtableDigests;
        for (int i = 0; i < subtables.Length; i++)
        {
            if (!digests[i].MayHave(glyph)) continue;
            int st = subtables[i];
            try
            {
                int format = Be.U16(s, st);
                int cov;
                if (contextual && format == 3)
                {
                    if (!chain)
                    {
                        if (Be.U16(s, st + 2) == 0) continue;
                        cov = st + Be.U16(s, st + 6);
                    }
                    else
                    {
                        int backtrack = Be.U16(s, st + 2);
                        int p = st + 4 + backtrack * 2;
                        if (Be.U16(s, p) == 0) continue;
                        cov = st + Be.U16(s, p + 2);
                    }
                }
                else
                {
                    cov = st + Be.U16(s, st + 2);
                }
                if (Ot.Coverage(s, cov, glyph) >= 0) return true;
            }
            catch (InvalidFontException)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>GPOS 类型 2（成对定位）：覆盖 <paramref name="glyph"/> 的所有子表是否均只修改首个字形的 XAdvance 且 vf2 为 0。</summary>
    public bool IsPureFirstXAdvancePair(OtLookup lookup, ushort glyph)
    {
        if (!_isGpos || lookup.Type != 2 || lookup.Broken) return false;
        var s = _data.Span;
        var subtables = lookup.Subtables;
        var digests = lookup.SubtableDigests;
        for (int i = 0; i < subtables.Length; i++)
        {
            if (!digests[i].MayHave(glyph)) continue;
            int st = subtables[i];
            try
            {
                if (Ot.Coverage(s, st + Be.U16(s, st + 2), glyph) < 0) continue;
                int vf1 = Be.U16(s, st + 4), vf2 = Be.U16(s, st + 6);
                if ((vf1 & 3) != 0 || vf2 != 0) return false;
            }
            catch (InvalidFontException)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 精确判定 GSUB 查找 <paramref name="lookup"/> 在纯 <paramref name="allowedGlyphs"/> 字形集合构成的文本上
    /// 是否可能以 <paramref name="glyph"/> 为首个输入字形触发替换。
    /// <para>
    /// 典型场景（如 Windows <c>Segoe UI</c>）：数字 <c>0..9</c> 带有键帽 Emoji 连字（Type 4，<c>0 + U+FE0F + U+20E3</c>），
    /// 字母 <c>i/j</c> 带有组合变音符上下文替换（Type 6，<c>i + combining-mark</c>）；这些规则依赖的非 ASCII 组件/前瞻字形
    /// 不在可打印 ASCII 集合中，因此在纯 ASCII 文本上数学上永不触发，可安全保留在 <see cref="AsciiFastTable"/> 中。
    /// </para>
    /// </summary>
    public bool MayTriggerGsubOnGlyphSet(OtLookup lookup, ushort glyph, ReadOnlySpan<ushort> allowedGlyphs,
        System.Collections.Generic.HashSet<ushort> allowedSet)
    {
        if (_isGpos || lookup.Broken || !lookup.Digest.MayHave(glyph)) return false;
        int type = lookup.Type;
        if (type != 4 && type != 6) return CoversPrimary(lookup, glyph);

        var s = _data.Span;
        var subtables = lookup.Subtables;
        var digests = lookup.SubtableDigests;
        for (int i = 0; i < subtables.Length; i++)
        {
            if (!digests[i].MayHave(glyph)) continue;
            int st = subtables[i];
            try
            {
                if (type == 4)
                {
                    // GSUB Type 4: LigatureSubstFormat1
                    int format = Be.U16(s, st);
                    if (format != 1) return true;
                    int covIdx = Ot.Coverage(s, st + Be.U16(s, st + 2), glyph);
                    if (covIdx < 0) continue;
                    int ligSetCount = Be.U16(s, st + 4);
                    if (covIdx >= ligSetCount) continue;
                    int ligSet = st + Be.U16(s, st + 6 + covIdx * 2);
                    int ligCount = Be.U16(s, ligSet);
                    for (int li = 0; li < ligCount; li++)
                    {
                        int lig = ligSet + Be.U16(s, ligSet + 2 + li * 2);
                        int compCount = Be.U16(s, lig + 2);
                        bool allAllowed = true;
                        for (int c = 0; c < compCount - 1; c++)
                        {
                            ushort compGlyph = Be.U16(s, lig + 4 + c * 2);
                            if (!allowedSet.Contains(compGlyph))
                            {
                                allAllowed = false;
                                break;
                            }
                        }
                        if (allAllowed) return true;
                    }
                    continue;
                }

                // GSUB Type 6: ChainContextSubst
                int cfmt = Be.U16(s, st);
                if (cfmt == 3)
                {
                    int backtrackCount = Be.U16(s, st + 2);
                    int p = st + 4 + backtrackCount * 2;
                    int inputCount = Be.U16(s, p);
                    if (inputCount == 0) continue;
                    int firstInputCov = st + Be.U16(s, p + 2);
                    if (Ot.Coverage(s, firstInputCov, glyph) < 0) continue;

                    bool canMatch = true;
                    for (int b = 0; b < backtrackCount && canMatch; b++)
                        canMatch = CoverageIntersects(s, st + Be.U16(s, st + 4 + b * 2), allowedGlyphs);
                    for (int inp = 1; inp < inputCount && canMatch; inp++)
                        canMatch = CoverageIntersects(s, st + Be.U16(s, p + 2 + inp * 2), allowedGlyphs);
                    int laPos = p + 2 + inputCount * 2;
                    int laCount = Be.U16(s, laPos);
                    for (int la = 0; la < laCount && canMatch; la++)
                        canMatch = CoverageIntersects(s, st + Be.U16(s, laPos + 2 + la * 2), allowedGlyphs);
                    if (canMatch) return true;
                    continue;
                }
                if (cfmt == 1)
                {
                    int covIdx = Ot.Coverage(s, st + Be.U16(s, st + 2), glyph);
                    if (covIdx < 0) continue;
                    int setCount = Be.U16(s, st + 4);
                    if (covIdx >= setCount) continue;
                    int setOff = Be.U16(s, st + 6 + covIdx * 2);
                    if (setOff == 0) continue;
                    int ruleSet = st + setOff;
                    int ruleCount = Be.U16(s, ruleSet);
                    for (int r = 0; r < ruleCount; r++)
                    {
                        int rule = ruleSet + Be.U16(s, ruleSet + 2 + r * 2);
                        int bk = Be.U16(s, rule);
                        int pos = rule + 2;
                        bool allAllowed = true;
                        for (int k = 0; k < bk; k++, pos += 2)
                            if (!allowedSet.Contains(Be.U16(s, pos))) allAllowed = false;
                        int inp = Be.U16(s, pos); pos += 2;
                        for (int k = 0; k < inp - 1; k++, pos += 2)
                            if (!allowedSet.Contains(Be.U16(s, pos))) allAllowed = false;
                        int la = Be.U16(s, pos); pos += 2;
                        for (int k = 0; k < la; k++, pos += 2)
                            if (!allowedSet.Contains(Be.U16(s, pos))) allAllowed = false;
                        if (allAllowed) return true;
                    }
                    continue;
                }
                // Format 2（按类）：保守检查首覆盖表
                if (Ot.Coverage(s, st + Be.U16(s, st + 2), glyph) >= 0) return true;
            }
            catch (InvalidFontException)
            {
                return true;
            }
        }
        return false;
    }

    static bool CoverageIntersects(ReadOnlySpan<byte> s, int covOffset, ReadOnlySpan<ushort> glyphs)
    {
        for (int i = 0; i < glyphs.Length; i++)
            if (Ot.Coverage(s, covOffset, glyphs[i]) >= 0) return true;
        return false;
    }
}
