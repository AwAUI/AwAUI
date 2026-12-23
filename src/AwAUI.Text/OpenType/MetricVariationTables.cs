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
