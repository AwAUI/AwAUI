using System;
using System.Collections.Generic;
using AwAUI.Text.Shaping;

namespace AwAUI.Text.OpenType;

/// <summary>
/// Apple AAT 查找表（Formats 0, 2, 4, 6, 8）：把字形编号映射为 16 位值（目标字形、状态机类别等）。
/// </summary>
internal static class AatLookup
{
    public static bool TryLookup(ReadOnlySpan<byte> s, int offset, ushort glyph, out ushort value)
    {
        value = 0xFFFF;
        if (offset < 0 || offset + 2 > s.Length) return false;
        try
        {
            int format = Be.U16(s, offset);
            switch (format)
            {
                case 0:
                {
                    int p = offset + 2 + glyph * 2;
                    if (p + 2 > s.Length) return false;
                    value = Be.U16(s, p);
                    return value != 0xFFFF;
                }
                case 2:
                {
                    int nUnits = Be.U16(s, offset + 4);
                    int p0 = offset + 12;
                    int lo = 0, hi = nUnits - 1;
                    while (lo <= hi)
                    {
                        int mid = (lo + hi) >> 1;
                        int rec = p0 + mid * 6;
                        ushort last = Be.U16(s, rec);
                        ushort first = Be.U16(s, rec + 2);
                        if (glyph < first) hi = mid - 1;
                        else if (glyph > last) lo = mid + 1;
                        else
                        {
                            value = Be.U16(s, rec + 4);
                            return value != 0xFFFF;
                        }
                    }
                    return false;
                }
                case 4:
                {
                    int nUnits = Be.U16(s, offset + 4);
                    int p0 = offset + 12;
                    int lo = 0, hi = nUnits - 1;
                    while (lo <= hi)
                    {
                        int mid = (lo + hi) >> 1;
                        int rec = p0 + mid * 6;
                        ushort last = Be.U16(s, rec);
                        ushort first = Be.U16(s, rec + 2);
                        if (glyph < first) hi = mid - 1;
                        else if (glyph > last) lo = mid + 1;
                        else
                        {
                            int arrOff = Be.U16(s, rec + 4);
                            int p = offset + arrOff + (glyph - first) * 2;
                            if (p + 2 > s.Length) return false;
                            value = Be.U16(s, p);
                            return value != 0xFFFF;
                        }
                    }
                    return false;
                }
                case 6:
                {
                    int nUnits = Be.U16(s, offset + 4);
                    int p0 = offset + 12;
                    int lo = 0, hi = nUnits - 1;
                    while (lo <= hi)
                    {
                        int mid = (lo + hi) >> 1;
                        int rec = p0 + mid * 4;
                        ushort g = Be.U16(s, rec);
                        if (glyph < g) hi = mid - 1;
                        else if (glyph > g) lo = mid + 1;
                        else
                        {
                            value = Be.U16(s, rec + 2);
                            return value != 0xFFFF;
                        }
                    }
                    return false;
                }
                case 8:
                {
                    ushort first = Be.U16(s, offset + 2);
                    ushort count = Be.U16(s, offset + 4);
                    int idx = glyph - first;
                    if ((uint)idx >= count) return false;
                    value = Be.U16(s, offset + 6 + idx * 2);
                    return value != 0xFFFF;
                }
                default:
                    return false;
            }
        }
        catch (InvalidFontException)
        {
            return false;
        }
    }
}

/// <summary>
/// Apple AAT 'morx'（Extended Glyph Metamorphosis）表解析与执行：
/// 支持非上下文替换（Type 4）、上下文替换状态机（Type 1）、连字状态机（Type 2）、重排状态机（Type 0）与插入状态机（Type 5）。
/// </summary>
internal sealed class MorxTable
{
    readonly struct SubtableInfo
    {
        public readonly byte Type;
        public readonly bool Descending;
        public readonly bool Logical;
        public readonly int DataOffset;
        public readonly int DataLength;

        public SubtableInfo(byte type, bool descending, bool logical, int dataOffset, int dataLength)
        {
            Type = type;
            Descending = descending;
            Logical = logical;
            DataOffset = dataOffset;
            DataLength = dataLength;
        }
    }

    readonly ReadOnlyMemory<byte> _data;
    readonly SubtableInfo[] _subtables;

    MorxTable(ReadOnlyMemory<byte> data, SubtableInfo[] subtables)
    {
        _data = data;
        _subtables = subtables;
    }

    public int SubtableCount => _subtables.Length;

    public static MorxTable? Parse(ReadOnlyMemory<byte> table)
    {
        var s = table.Span;
        if (s.Length < 8) return null;
        int version = Be.U16(s, 0);
        if (version is not (2 or 3)) return null;
        uint nChains = Be.U32(s, 4);
        if (nChains == 0 || nChains > 64) return null;

        var list = new List<SubtableInfo>();
        int pos = 8;
        for (uint c = 0; c < nChains && pos + 16 <= s.Length; c++)
        {
            uint defaultFlags = Be.U32(s, pos);
            uint chainLength = Be.U32(s, pos + 4);
            uint nFeatures = Be.U32(s, pos + 8);
            uint nSubtables = Be.U32(s, pos + 12);
            if (chainLength < 16 || chainLength > (uint)(s.Length - pos)) break;
            long featBytes = (long)nFeatures * 12;
            if (featBytes > chainLength - 16) break;

            int subPos = pos + 16 + (int)featBytes;
            int chainEnd = pos + (int)chainLength;
            uint subCount = Math.Min(nSubtables, 256u);
            for (uint i = 0; i < subCount && subPos + 12 <= chainEnd; i++)
            {
                uint subLen = Be.U32(s, subPos);
                uint coverage = Be.U32(s, subPos + 4);
                uint subFlags = Be.U32(s, subPos + 8);
                if (subLen < 12 || subLen > (uint)(chainEnd - subPos)) break;

                bool verticalOnly = (coverage & 0x80000000u) != 0 && (coverage & 0x10000000u) == 0;
                bool active = (defaultFlags & subFlags) != 0;
                if (active && !verticalOnly)
                {
                    byte type = (byte)(coverage & 0xFF);
                    bool descending = (coverage & 0x40000000u) != 0;
                    bool logical = (coverage & 0x20000000u) != 0;
                    list.Add(new SubtableInfo(type, descending, logical, subPos + 12, (int)subLen - 12));
                }
                subPos += (int)subLen;
            }
            pos = chainEnd;
        }
        return list.Count > 0 ? new MorxTable(table, list.ToArray()) : null;
    }

    public void Apply(GlyphBuffer buffer)
    {
        if (buffer.Len == 0) return;
        var s = _data.Span;
        foreach (var st in _subtables)
        {
            bool reverse = !st.Logical && st.Descending;
            if (reverse) ReverseInfo(buffer);
            try
            {
                switch (st.Type)
                {
                    case 0:
                        ApplyRearrangement(s, st.DataOffset, st.DataLength, buffer);
                        break;
                    case 1:
                        ApplyContextual(s, st.DataOffset, st.DataLength, buffer);
                        break;
                    case 2:
                        ApplyLigature(s, st.DataOffset, st.DataLength, buffer);
                        break;
                    case 4:
                        ApplyNonContextual(s, st.DataOffset, buffer);
                        break;
                    case 5:
                        ApplyInsertion(s, st.DataOffset, st.DataLength, buffer);
                        break;
                }
            }
            catch (InvalidFontException)
            {
                // 损坏的子表静默跳过
            }
            if (reverse) ReverseInfo(buffer);
        }
    }

    /// <summary>
    /// 判断字形 <paramref name="glyph"/> 在所有启用的 morx 子表中是否均为完全中立（既无非上下文替换，
    /// 也在状态机起始状态 state=0 下保持 state=0、不压栈/标记、不触发任何重排/替换/连字/插入动作，且 EndOfText 同样中立）。
    /// 当一段文本的所有字形均满足该条件时，<see cref="Apply"/> 在数学上等价于空操作。
    /// </summary>
    public bool IsGlyphNeutral(ushort glyph)
    {
        var s = _data.Span;
        foreach (var st in _subtables)
        {
            try
            {
                switch (st.Type)
                {
                    case 4:
                        if (AatLookup.TryLookup(s, st.DataOffset, glyph, out _)) return false;
                        break;
                    case 0:
                        if (!IsRearrangementNeutral(s, st.DataOffset, st.DataLength, glyph)) return false;
                        break;
                    case 1:
                        if (!IsContextualNeutral(s, st.DataOffset, st.DataLength, glyph)) return false;
                        break;
                    case 2:
                        if (!IsLigatureNeutral(s, st.DataOffset, st.DataLength, glyph)) return false;
                        break;
                    case 5:
                        if (!IsInsertionNeutral(s, st.DataOffset, st.DataLength, glyph)) return false;
                        break;
                    default:
                        return false;
                }
            }
            catch (InvalidFontException)
            {
                return false;
            }
        }
        return true;
    }

    static bool IsRearrangementNeutral(ReadOnlySpan<byte> s, int stxBase, int dataLen, ushort glyph)
    {
        if (dataLen < 16) return true;
        uint nClasses = Be.U32(s, stxBase);
        if (nClasses == 0 || nClasses > 65536) return true;
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);

        ushort cls = GetClass(s, classTable, nClasses, glyph);
        return CheckRearrangementState0(s, stateArray, entryTable, cls)
            && CheckRearrangementState0(s, stateArray, entryTable, 0);

        static bool CheckRearrangementState0(ReadOnlySpan<byte> s, int stateArray, int entryTable, ushort cls)
        {
            int entryIdx = Be.U16(s, stateArray + cls * 2);
            int entry = entryTable + entryIdx * 4;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);
            return newState == 0 && (flags & (0x8000 | 0x4000 | 0x2000 | 0x000F)) == 0;
        }
    }

    static bool IsContextualNeutral(ReadOnlySpan<byte> s, int stxBase, int dataLen, ushort glyph)
    {
        if (dataLen < 20) return true;
        uint nClasses = Be.U32(s, stxBase);
        if (nClasses == 0 || nClasses > 65536) return true;
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);

        ushort cls = GetClass(s, classTable, nClasses, glyph);
        return CheckContextualState0(s, stateArray, entryTable, cls)
            && CheckContextualState0(s, stateArray, entryTable, 0);

        static bool CheckContextualState0(ReadOnlySpan<byte> s, int stateArray, int entryTable, ushort cls)
        {
            int entryIdx = Be.U16(s, stateArray + cls * 2);
            int entry = entryTable + entryIdx * 8;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);
            ushort markIndex = Be.U16(s, entry + 4);
            ushort curIndex = Be.U16(s, entry + 6);
            return newState == 0 && (flags & (0x8000 | 0x4000)) == 0 && markIndex == 0xFFFF && curIndex == 0xFFFF;
        }
    }

    static bool IsLigatureNeutral(ReadOnlySpan<byte> s, int stxBase, int dataLen, ushort glyph)
    {
        if (dataLen < 28) return true;
        uint nClasses = Be.U32(s, stxBase);
        if (nClasses == 0 || nClasses > 65536) return true;
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);

        ushort cls = GetClass(s, classTable, nClasses, glyph);
        return CheckLigatureState0(s, stateArray, entryTable, cls)
            && CheckLigatureState0(s, stateArray, entryTable, 0);

        static bool CheckLigatureState0(ReadOnlySpan<byte> s, int stateArray, int entryTable, ushort cls)
        {
            int entryIdx = Be.U16(s, stateArray + cls * 2);
            int entry = entryTable + entryIdx * 6;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);
            return newState == 0 && (flags & (0x8000 | 0x4000 | 0x2000)) == 0;
        }
    }

    static bool IsInsertionNeutral(ReadOnlySpan<byte> s, int stxBase, int dataLen, ushort glyph)
    {
        if (dataLen < 20) return true;
        uint nClasses = Be.U32(s, stxBase);
        if (nClasses == 0 || nClasses > 65536) return true;
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);

        ushort cls = GetClass(s, classTable, nClasses, glyph);
        return CheckInsertionState0(s, stateArray, entryTable, cls)
            && CheckInsertionState0(s, stateArray, entryTable, 0);

        static bool CheckInsertionState0(ReadOnlySpan<byte> s, int stateArray, int entryTable, ushort cls)
        {
            int entryIdx = Be.U16(s, stateArray + cls * 2);
            int entry = entryTable + entryIdx * 8;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);
            ushort curInsert = Be.U16(s, entry + 4);
            ushort markInsert = Be.U16(s, entry + 6);
            return newState == 0 && (flags & (0x8000 | 0x4000)) == 0 && curInsert == 0xFFFF && markInsert == 0xFFFF;
        }
    }

    static void ReverseInfo(GlyphBuffer b)
    {
        if (b.Len > 1) Array.Reverse(b.Info, 0, b.Len);
    }

    static void ApplyNonContextual(ReadOnlySpan<byte> s, int offset, GlyphBuffer b)
    {
        var info = b.Info;
        for (int i = 0; i < b.Len; i++)
        {
            if (AatLookup.TryLookup(s, offset, info[i].Glyph, out ushort g))
            {
                info[i].Glyph = g;
                info[i].Props |= GlyphProps.Substituted;
            }
        }
    }

    static ushort GetClass(ReadOnlySpan<byte> s, int classTableOffset, uint nClasses, ushort glyph)
    {
        if (glyph == 0xFFFF) return 2; // DeletedGlyph
        if (!AatLookup.TryLookup(s, classTableOffset, glyph, out ushort cls)) return 1; // OutOfBounds
        return cls < nClasses ? cls : (ushort)1;
    }

    static void ApplyContextual(ReadOnlySpan<byte> s, int stxBase, int dataLen, GlyphBuffer b)
    {
        if (dataLen < 20) return;
        uint nClasses = Be.U32(s, stxBase);
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);
        int substTables = stxBase + Be.Offset32(s, stxBase + 16);
        if (nClasses == 0 || nClasses > 65536) return;

        int state = 0;
        int markedPos = -1;
        int i = 0;
        int maxSteps = Math.Max(1024, b.Len * 16);
        for (int step = 0; step < maxSteps && i <= b.Len; step++)
        {
            ushort cls = i < b.Len ? GetClass(s, classTable, nClasses, b.Info[i].Glyph) : (ushort)0; // EndOfText
            int entryIdx = Be.U16(s, stateArray + (int)((long)state * nClasses + cls) * 2);
            int entry = entryTable + entryIdx * 8;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);
            ushort markIndex = Be.U16(s, entry + 4);
            ushort curIndex = Be.U16(s, entry + 6);

            if (markIndex != 0xFFFF && markedPos >= 0 && markedPos < b.Len)
            {
                int tbl = stxBase + Be.Offset32(s, substTables + markIndex * 4);
                if (AatLookup.TryLookup(s, tbl, b.Info[markedPos].Glyph, out ushort g))
                {
                    b.Info[markedPos].Glyph = g;
                    b.Info[markedPos].Props |= GlyphProps.Substituted;
                }
            }
            if (curIndex != 0xFFFF && i < b.Len)
            {
                int tbl = stxBase + Be.Offset32(s, substTables + curIndex * 4);
                if (AatLookup.TryLookup(s, tbl, b.Info[i].Glyph, out ushort g))
                {
                    b.Info[i].Glyph = g;
                    b.Info[i].Props |= GlyphProps.Substituted;
                }
            }

            if ((flags & 0x8000) != 0 && i < b.Len) markedPos = i;
            state = newState;
            if ((flags & 0x4000) == 0) i++;
        }
    }

    static void ApplyLigature(ReadOnlySpan<byte> s, int stxBase, int dataLen, GlyphBuffer b)
    {
        if (dataLen < 28) return;
        uint nClasses = Be.U32(s, stxBase);
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);
        int ligActionBase = stxBase + Be.Offset32(s, stxBase + 16);
        int componentBase = stxBase + Be.Offset32(s, stxBase + 20);
        int ligatureBase = stxBase + Be.Offset32(s, stxBase + 24);
        if (nClasses == 0 || nClasses > 65536) return;

        Span<int> stack = stackalloc int[16];
        Span<int> popped = stackalloc int[16];
        int sp = 0;
        int state = 0;
        int i = 0;
        bool anyDeleted = false;
        int maxSteps = Math.Max(1024, b.Len * 16);

        for (int step = 0; step < maxSteps && i <= b.Len; step++)
        {
            ushort cls = i < b.Len ? GetClass(s, classTable, nClasses, b.Info[i].Glyph) : (ushort)0;
            int entryIdx = Be.U16(s, stateArray + (int)((long)state * nClasses + cls) * 2);
            int entry = entryTable + entryIdx * 6;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);
            ushort ligActionIdx = Be.U16(s, entry + 4);

            if ((flags & 0x8000) != 0 && i < b.Len) // SetComponent
            {
                if (sp < stack.Length) stack[sp++] = i;
                else
                {
                    for (int k = 1; k < stack.Length; k++) stack[k - 1] = stack[k];
                    stack[stack.Length - 1] = i;
                }
            }

            if ((flags & 0x2000) != 0 && sp > 0) // PerformAction
            {
                int actionIdx = ligActionIdx;
                int ligIdx = 0;
                int firstComp = int.MaxValue;
                int minCluster = int.MaxValue;
                int poppedCount = 0;
                int safety = 0;
                while (sp > 0 && safety++ < 16)
                {
                    uint action = Be.U32(s, ligActionBase + actionIdx * 4);
                    actionIdx++;
                    int compPos = stack[--sp];
                    popped[poppedCount++] = compPos;
                    int offset = unchecked((int)(action << 2)) >> 2; // 30-bit signed
                    int compAddr = componentBase + (b.Info[compPos].Glyph + offset) * 2;
                    if (compAddr >= 0 && compAddr + 2 <= s.Length)
                        ligIdx += Be.U16(s, compAddr);

                    if (b.Info[compPos].Cluster < minCluster) minCluster = b.Info[compPos].Cluster;
                    if (compPos < firstComp) firstComp = compPos;

                    bool store = (action & 0x40000000u) != 0;
                    bool last = (action & 0x80000000u) != 0;
                    if (store || last)
                    {
                        int ligAddr = ligatureBase + ligIdx * 2;
                        if (firstComp < b.Len && ligAddr >= 0 && ligAddr + 2 <= s.Length)
                        {
                            ushort ligGlyph = Be.U16(s, ligAddr);
                            b.Info[firstComp].Glyph = ligGlyph;
                            b.Info[firstComp].Cluster = minCluster;
                            b.Info[firstComp].Props = (ushort)((b.Info[firstComp].Props & GlyphProps.Preserve) | GlyphProps.Ligature | GlyphProps.Ligated | GlyphProps.Substituted);
                            for (int p = 0; p < poppedCount; p++)
                            {
                                if (popped[p] != firstComp)
                                {
                                    b.Info[popped[p]].Glyph = 0xFFFF;
                                    anyDeleted = true;
                                }
                            }
                        }
                        ligIdx = 0;
                        poppedCount = 0;
                        firstComp = int.MaxValue;
                        minCluster = int.MaxValue;
                        if (last) break;
                    }
                }
            }

            state = newState;
            if ((flags & 0x4000) == 0) i++;
        }

        if (anyDeleted)
        {
            int w = 0;
            for (int r = 0; r < b.Len; r++)
                if (b.Info[r].Glyph != 0xFFFF) b.Info[w++] = b.Info[r];
            b.Len = w;
        }
    }

    static void ApplyRearrangement(ReadOnlySpan<byte> s, int stxBase, int dataLen, GlyphBuffer b)
    {
        if (dataLen < 16) return;
        uint nClasses = Be.U32(s, stxBase);
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);
        if (nClasses == 0 || nClasses > 65536) return;

        int state = 0;
        int markFirst = -1, markLast = -1;
        int i = 0;
        int maxSteps = Math.Max(1024, b.Len * 16);
        for (int step = 0; step < maxSteps && i <= b.Len; step++)
        {
            ushort cls = i < b.Len ? GetClass(s, classTable, nClasses, b.Info[i].Glyph) : (ushort)0;
            int entryIdx = Be.U16(s, stateArray + (int)((long)state * nClasses + cls) * 2);
            int entry = entryTable + entryIdx * 4;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);

            if ((flags & 0x8000) != 0 && i < b.Len) markFirst = i;
            if ((flags & 0x2000) != 0 && i < b.Len) markLast = i;

            int verb = flags & 0x000F;
            if (verb != 0 && markFirst >= 0 && markLast >= markFirst && markLast < b.Len)
                RearrangeSpan(b, markFirst, markLast + 1, verb);

            state = newState;
            if ((flags & 0x4000) == 0) i++;
        }
    }

    static void RearrangeSpan(GlyphBuffer b, int start, int end, int verb)
    {
        int len = end - start;
        int l = (verb & 0x08) != 0 ? 2 : (verb & 0x04) != 0 ? 1 : 0; // 简化：按 AAT 规范 0..15 映射前后段长度
        int r = verb switch
        {
            1 or 4 or 5 => 0,
            2 or 6 or 7 => 1,
            3 or 8 or 9 or 10 or 11 => 1,
            _ => 0,
        };
        // 按 Apple AAT Rearrangement 动词表精确计算 (l, r)
        l = verb switch { 1 or 3 or 4 or 8 or 9 => 1, 5 or 10 or 11 or 12 or 13 or 14 or 15 => 2, _ => 0 };
        r = verb switch { 2 or 3 or 6 or 8 or 10 => 1, 7 or 9 or 11 or 12 or 13 or 14 or 15 => 2, _ => 0 };
        if (verb is 4 or 5) { l = verb == 4 ? 2 : 2; r = 0; } // verb 4: ABx->xAB, verb 5: ABx->xBA
        if (verb is 6 or 7) { l = 0; r = 2; } // verb 6: xCD->CDx, verb 7: xCD->DCx
        if (verb is 8 or 9) { l = 1; r = 2; } // AxCD -> CDxA / DCxA
        if (verb is 10 or 11) { l = 2; r = 1; } // ABxD -> DxAB / DxBA
        if (verb is 12 or 13 or 14 or 15) { l = 2; r = 2; } // ABxCD
        if (verb == 1) { l = 1; r = 0; }
        if (verb == 2) { l = 0; r = 1; }
        if (verb == 3) { l = 1; r = 1; }

        if (l + r > len) return;
        var buf = new GlyphInfo[len];
        Array.Copy(b.Info, start, buf, 0, len);
        int mid = len - l - r;
        int w = start;
        // 右段移到最前
        if (r == 2 && (verb is 7 or 9 or 13 or 15))
        {
            b.Info[w++] = buf[len - 1];
            b.Info[w++] = buf[len - 2];
        }
        else if (r > 0)
        {
            for (int k = 0; k < r; k++) b.Info[w++] = buf[len - r + k];
        }
        // 中段
        for (int k = 0; k < mid; k++) b.Info[w++] = buf[l + k];
        // 左段移到最后
        if (l == 2 && (verb is 5 or 11 or 14 or 15))
        {
            b.Info[w++] = buf[1];
            b.Info[w++] = buf[0];
        }
        else if (l > 0)
        {
            for (int k = 0; k < l; k++) b.Info[w++] = buf[k];
        }
        b.MergeClusters(start, end);
    }

    static void ApplyInsertion(ReadOnlySpan<byte> s, int stxBase, int dataLen, GlyphBuffer b)
    {
        if (dataLen < 20) return;
        uint nClasses = Be.U32(s, stxBase);
        int classTable = stxBase + Be.Offset32(s, stxBase + 4);
        int stateArray = stxBase + Be.Offset32(s, stxBase + 8);
        int entryTable = stxBase + Be.Offset32(s, stxBase + 12);
        int insertionBase = stxBase + Be.Offset32(s, stxBase + 16);
        if (nClasses == 0 || nClasses > 65536) return;

        int state = 0;
        int markedPos = -1;
        int i = 0;
        int maxSteps = Math.Max(1024, b.Len * 16);
        for (int step = 0; step < maxSteps && i <= b.Len; step++)
        {
            ushort cls = i < b.Len ? GetClass(s, classTable, nClasses, b.Info[i].Glyph) : (ushort)0;
            int entryIdx = Be.U16(s, stateArray + (int)((long)state * nClasses + cls) * 2);
            int entry = entryTable + entryIdx * 8;
            ushort newState = Be.U16(s, entry);
            ushort flags = Be.U16(s, entry + 2);
            ushort curInsert = Be.U16(s, entry + 4);
            ushort markInsert = Be.U16(s, entry + 6);

            if (markInsert != 0xFFFF && markedPos >= 0 && markedPos < b.Len)
            {
                int count = (flags & 0x03E0) >> 5;
                bool before = (flags & 0x0800) != 0;
                int inserted = InsertGlyphs(s, insertionBase + markInsert * 2, count, markedPos + (before ? 0 : 1), markedPos, b);
                if (markedPos <= i) i += inserted;
            }
            if (curInsert != 0xFFFF && i < b.Len)
            {
                int count = flags & 0x001F;
                bool before = (flags & 0x0400) != 0;
                int inserted = InsertGlyphs(s, insertionBase + curInsert * 2, count, i + (before ? 0 : 1), i, b);
                i += inserted;
            }

            if ((flags & 0x8000) != 0 && i < b.Len) markedPos = i;
            state = newState;
            if ((flags & 0x4000) == 0) i++;
        }

        static int InsertGlyphs(ReadOnlySpan<byte> s, int listOffset, int count, int insertAt, int templateIdx, GlyphBuffer b)
        {
            if (count <= 0 || b.Len + count > b.MaxLength || listOffset + count * 2 > s.Length) return 0;
            var tmpl = b.Info[templateIdx];
            if (b.Info.Length < b.Len + count)
            {
                var next = new GlyphInfo[Math.Max(b.Len + count, b.Info.Length * 2)];
                Array.Copy(b.Info, next, b.Len);
                b.Info = next;
            }
            if (insertAt < b.Len)
                Array.Copy(b.Info, insertAt, b.Info, insertAt + count, b.Len - insertAt);
            for (int k = 0; k < count; k++)
            {
                var g = tmpl;
                g.Glyph = Be.U16(s, listOffset + k * 2);
                g.Props |= GlyphProps.Substituted;
                b.Info[insertAt + k] = g;
            }
            b.Len += count;
            return count;
        }
    }
}

/// <summary>
/// Apple AAT 'kerx'（Extended Kerning）表解析：支持格式 0（有序字距对二分查找）。
/// </summary>
internal sealed class KerxTable
{
    readonly struct PairSubtable
    {
        public PairSubtable(int offset, int count)
        {
            Offset = offset;
            Count = count;
        }
        public int Offset { get; }
        public int Count { get; }
    }

    readonly ReadOnlyMemory<byte> _data;
    readonly PairSubtable[] _subtables;

    KerxTable(ReadOnlyMemory<byte> data, PairSubtable[] subtables)
    {
        _data = data;
        _subtables = subtables;
    }

    public int PairCount
    {
        get
        {
            int n = 0;
            foreach (var t in _subtables) n += t.Count;
            return n;
        }
    }

    public int GetKerning(ushort left, ushort right)
    {
        var s = _data.Span;
        uint key = ((uint)left << 16) | right;
        int value = 0;
        foreach (var t in _subtables)
        {
            int lo = 0, hi = t.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int p = t.Offset + mid * 6;
                uint k = Be.U32(s, p);
                if (k < key) lo = mid + 1;
                else if (k > key) hi = mid - 1;
                else
                {
                    value += Be.I16(s, p + 4);
                    break;
                }
            }
        }
        return value;
    }

    public static KerxTable? Parse(ReadOnlyMemory<byte> table)
    {
        var s = table.Span;
        if (s.Length < 8) return null;
        int version = Be.U16(s, 0);
        if (version < 2) return null;
        uint nTables = Be.U32(s, 4);
        if (nTables == 0 || nTables > 256) return null;

        var list = new List<PairSubtable>();
        int pos = 8;
        for (uint i = 0; i < nTables && pos + 12 <= s.Length; i++)
        {
            uint length = Be.U32(s, pos);
            uint coverage = Be.U32(s, pos + 4);
            if (length < 12 || length > (uint)(s.Length - pos)) break;

            int format = (int)(coverage & 0xFF);
            bool vertical = (coverage & 0x80000000u) != 0;
            bool cross = (coverage & 0x40000000u) != 0;
            bool variation = (coverage & 0x20000000u) != 0;
            if (format == 0 && !vertical && !cross && !variation && length >= 28)
            {
                uint nPairs = Be.U32(s, pos + 12);
                int maxPairs = ((int)length - 28) / 6;
                int count = (int)Math.Min(nPairs, (uint)maxPairs);
                if (count > 0) list.Add(new PairSubtable(pos + 28, count));
            }
            pos += (int)length;
        }
        return list.Count > 0 ? new KerxTable(table, list.ToArray()) : null;
    }
}
