using System;
using System.Collections.Generic;

namespace AwAUI.Text.OpenType;

/// <summary>
/// ItemVariationStore（HVAR、MVAR、CFF2 等共用）：变化区域列表与按 (outer, inner) 索引的增量行。
/// 解析时检查全部偏移、计数与区域索引，之后的求值不会越界；数据损坏时抛出 <see cref="InvalidFontException"/>。
/// </summary>
internal sealed class ItemVariationStore
{
    readonly struct ItemData
    {
        public ItemData(int itemCount, int wordCount, bool longWords, int regionCount, int regionsPos, int rowsPos, int rowSize)
        {
            ItemCount = itemCount;
            WordCount = wordCount;
            LongWords = longWords;
            RegionCount = regionCount;
            RegionsPos = regionsPos;
            RowsPos = rowsPos;
            RowSize = rowSize;
        }

        public int ItemCount { get; }
        public int WordCount { get; }
        public bool LongWords { get; }
        public int RegionCount { get; }
        public int RegionsPos { get; }
        public int RowsPos { get; }
        public int RowSize { get; }
    }

    readonly ReadOnlyMemory<byte> _data;
    readonly ItemData[] _items;
    readonly int _axisCount;
    readonly int _regionsPos;

    ItemVariationStore(ReadOnlyMemory<byte> data, ItemData[] items, int axisCount, int regionsPos, int regionCount)
    {
        _data = data;
        _items = items;
        _axisCount = axisCount;
        _regionsPos = regionsPos;
        RegionCount = regionCount;
    }

    /// <summary>区域总数（<see cref="ComputeScalars"/> 输出数组的长度）。</summary>
    public int RegionCount { get; }

    /// <summary>从 <paramref name="table"/> 的 <paramref name="offset"/> 处解析；轴数必须与 'fvar' 一致。</summary>
    public static ItemVariationStore Parse(ReadOnlyMemory<byte> table, int offset, int axisCount)
    {
        if (offset <= 0 || offset >= table.Length) throw new InvalidFontException("ItemVariationStore offset is out of range.");
        var data = table.Slice(offset);
        var s = data.Span;
        if (Be.U16(s, 0) != 1) throw new InvalidFontException("Unsupported ItemVariationStore format.");
        int regionList = Be.Offset32(s, 2);
        int dataCount = Be.U16(s, 6);
        if (8 + 4L * dataCount > s.Length) throw new InvalidFontException("ItemVariationStore is truncated.");

        if (Be.U16(s, regionList) != axisCount) throw new InvalidFontException("Variation region axisCount does not match 'fvar'.");
        int regionCount = Be.U16(s, regionList + 2);
        int regionsPos = regionList + 4;
        if (regionsPos + 6L * axisCount * regionCount > s.Length) throw new InvalidFontException("Variation region list is truncated.");

        var items = new ItemData[dataCount];
        // 多个条目可以指向同一数据块：按偏移只校验一次，避免平方级的解析开销
        var seen = new Dictionary<int, int>();
        for (int i = 0; i < dataCount; i++)
        {
            int p = Be.Offset32(s, 8 + i * 4);
            if (p == 0) continue;
            if (seen.TryGetValue(p, out int first)) items[i] = items[first];
            else
            {
                items[i] = ParseItemData(s, p, regionCount);
                seen.Add(p, i);
            }
        }
        return new ItemVariationStore(data, items, axisCount, regionsPos, regionCount);
    }

    static ItemData ParseItemData(ReadOnlySpan<byte> s, int p, int regionCount)
    {
        int itemCount = Be.U16(s, p);
        int word = Be.U16(s, p + 2);
        bool longWords = (word & 0x8000) != 0;
        int wordCount = word & 0x7FFF;
        int regions = Be.U16(s, p + 4);
        if (wordCount > regions) throw new InvalidFontException("ItemVariationData wordDeltaCount exceeds regionIndexCount.");
        int regionsPos = p + 6;
        for (int i = 0; i < regions; i++)
            if (Be.U16(s, regionsPos + i * 2) >= regionCount) throw new InvalidFontException("ItemVariationData region index is out of range.");
        int rowsPos = regionsPos + regions * 2;
        int rowSize = (regions + wordCount) * (longWords ? 2 : 1);
        if (rowsPos + (long)itemCount * rowSize > s.Length) throw new InvalidFontException("ItemVariationData rows are truncated.");
        return new ItemData(itemCount, wordCount, longWords, regions, regionsPos, rowsPos, rowSize);
    }

    /// <summary>计算每个区域在归一化坐标 <paramref name="coords"/> 处的标量。</summary>
    public float[] ComputeScalars(ReadOnlySpan<float> coords)
    {
        var s = _data.Span;
        var result = new float[RegionCount];
        for (int r = 0; r < result.Length; r++)
        {
            float scalar = 1f;
            int p = _regionsPos + r * _axisCount * 6;
            for (int a = 0; a < _axisCount && scalar != 0f; a++, p += 6)
            {
                float start = Be.F2Dot14(s, p), peak = Be.F2Dot14(s, p + 2), end = Be.F2Dot14(s, p + 4);
                float coord = a < coords.Length ? coords[a] : 0f;
                // 规范：无效的三元组（顺序错误，或跨越 0 而峰值非 0）忽略该轴
                if (peak == 0f || start > peak || peak > end || start < 0f && end > 0f) continue;
                if (coord == peak) continue;
                if (coord <= start || coord >= end) scalar = 0f;
                else scalar *= coord < peak ? (coord - start) / (peak - start) : (end - coord) / (end - peak);
            }
            result[r] = scalar;
        }
        return result;
    }

    /// <summary>
    /// 数据块 <paramref name="outer"/> 引用的各区域的标量（CFF2 blend 按此顺序排列增量），写入 <paramref name="destination"/>；
    /// 返回区域数。块不存在或缓冲放不下时返回 0。
    /// </summary>
    public int CopyRegionScalars(int outer, float[] scalars, float[] destination)
    {
        if ((uint)outer >= (uint)_items.Length) return 0;
        var item = _items[outer];
        if (item.RegionCount > destination.Length) return 0;
        var s = _data.Span;
        for (int i = 0; i < item.RegionCount; i++) destination[i] = scalars[Be.U16(s, item.RegionsPos + i * 2)];
        return item.RegionCount;
    }

    /// <summary>增量值；索引超出范围（含“无变化”0xFFFF/0xFFFF）时为 0。<paramref name="scalars"/> 来自 <see cref="ComputeScalars"/>。</summary>
    public float GetDelta(int outer, int inner, float[] scalars)
    {
        if ((uint)outer >= (uint)_items.Length) return 0f;
        var item = _items[outer];
        if ((uint)inner >= (uint)item.ItemCount) return 0f;
        var s = _data.Span;
        int p = item.RowsPos + inner * item.RowSize;
        float result = 0f;
        for (int i = 0; i < item.RegionCount; i++)
        {
            int delta;
            if (i < item.WordCount)
            {
                if (item.LongWords) { delta = Be.I32(s, p); p += 4; }
                else { delta = Be.I16(s, p); p += 2; }
            }
            else if (item.LongWords) { delta = Be.I16(s, p); p += 2; }
            else { delta = Be.I8(s, p); p += 1; }
            if (delta != 0) result += delta * scalars[Be.U16(s, item.RegionsPos + i * 2)];
        }
        return result;
    }
}

/// <summary>DeltaSetIndexMap（格式 0 / 1）：把字形号等索引映射到 ItemVariationStore 的 (outer, inner)。</summary>
internal sealed class DeltaSetIndexMap
{
    readonly ReadOnlyMemory<byte> _entries;
    readonly int _count, _entrySize, _innerBits;

    DeltaSetIndexMap(ReadOnlyMemory<byte> entries, int count, int entrySize, int innerBits)
    {
        _entries = entries;
        _count = count;
        _entrySize = entrySize;
        _innerBits = innerBits;
    }

    public static DeltaSetIndexMap Parse(ReadOnlyMemory<byte> table, int offset)
    {
        var s = table.Span;
        int format = Be.U8(s, offset);
        if (format > 1) throw new InvalidFontException("Unsupported DeltaSetIndexMap format.");
        int entryFormat = Be.U8(s, offset + 1);
        long count = format == 0 ? Be.U16(s, offset + 2) : Be.U32(s, offset + 2);
        int start = offset + (format == 0 ? 4 : 6);
        int entrySize = ((entryFormat >> 4) & 3) + 1;
        if (start + count * entrySize > s.Length) throw new InvalidFontException("DeltaSetIndexMap is truncated.");
        return new DeltaSetIndexMap(table.Slice(start, (int)count * entrySize), (int)count, entrySize, (entryFormat & 0x0F) + 1);
    }

    /// <summary>超出映射长度的索引取最后一项；空映射按原索引（outer 0）。</summary>
    public void Map(int index, out int outer, out int inner)
    {
        if (_count == 0)
        {
            outer = 0;
            inner = index;
            return;
        }
        var s = _entries.Span;
        int p = Math.Min(index, _count - 1) * _entrySize;
        uint v = 0;
        for (int i = 0; i < _entrySize; i++) v = (v << 8) | s[p + i];
        outer = (int)(v >> _innerBits);
        inner = (int)(v & ((1u << _innerBits) - 1));
    }
}
