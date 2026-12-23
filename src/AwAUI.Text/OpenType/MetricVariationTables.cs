using System;

namespace AwAUI.Text.OpenType;

/// <summary>'HVAR' 表：水平前进量的增量（左右支撑的映射不使用）。</summary>
internal sealed class HvarTable
{
    readonly DeltaSetIndexMap? _advanceMap;

    HvarTable(ItemVariationStore store, DeltaSetIndexMap? advanceMap)
    {
        Store = store;
        _advanceMap = advanceMap;
    }

    public ItemVariationStore Store { get; }

    public static HvarTable Parse(ReadOnlyMemory<byte> data, int axisCount)
    {
        var s = data.Span;
        if (Be.U16(s, 0) != 1) throw new InvalidFontException("Unsupported 'HVAR' version.");
        var store = ItemVariationStore.Parse(data, Be.Offset32(s, 4), axisCount);
        int map = Be.Offset32(s, 8);
        return new HvarTable(store, map != 0 ? DeltaSetIndexMap.Parse(data, map) : null);
    }

    public float GetAdvanceDelta(int glyph, float[] scalars)
    {
        int outer = 0, inner = glyph;
        _advanceMap?.Map(glyph, out outer, out inner);
        return Store.GetDelta(outer, inner, scalars);
    }
}

/// <summary>'MVAR' 表：全局度量的增量。</summary>
internal sealed class MvarTable
{
    readonly (uint Tag, int Outer, int Inner)[] _records;

    MvarTable(ItemVariationStore store, (uint, int, int)[] records)
    {
        Store = store;
        _records = records;
    }

    public ItemVariationStore Store { get; }

    public static MvarTable Parse(ReadOnlyMemory<byte> data, int axisCount)
    {
        var s = data.Span;
        if (Be.U16(s, 0) != 1) throw new InvalidFontException("Unsupported 'MVAR' version.");
        int size = Be.U16(s, 6), count = Be.U16(s, 8);
        if (size < 8 || 12 + (long)size * count > s.Length) throw new InvalidFontException("'MVAR' value records are invalid.");
        var store = ItemVariationStore.Parse(data, Be.U16(s, 10), axisCount);
        var records = new (uint, int, int)[count];
        for (int i = 0; i < count; i++)
        {
            int p = 12 + i * size;
            records[i] = (Be.U32(s, p), Be.U16(s, p + 4), Be.U16(s, p + 6));
        }
        return new MvarTable(store, records);
    }

    /// <summary>标签对应的增量（四舍五入到设计单位），没有记录时为 0。</summary>
    public int GetDelta(uint tag, float[] scalars)
    {
        foreach (var r in _records)
            if (r.Tag == tag) return (int)MathF.Floor(Math.Clamp(Store.GetDelta(r.Outer, r.Inner, scalars), -(1 << 20), 1 << 20) + 0.5f);
        return 0;
    }
}
