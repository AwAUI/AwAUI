using AwAUI.Text.OpenType;

namespace AwAUI.Text.UnitTests;

/// <summary>在测试中构造最小的可变字体表。</summary>
internal static class VariationTestTables
{
    public static readonly uint Wght = OpenTypeTag.Make("wght");

    public static FontVariation Weight(float value) => new(new VariationSetting(Wght, value));

    /// <summary>单个 'wght' 轴：100 / 400 / 900。</summary>
    public static byte[] WeightFvar() => M4TextCompletenessTests.BuildFvar(new[] { (Wght, 100f, 400f, 900f, (ushort)0) }, Array.Empty<float[]>());

    public static void U32At(byte[] data, int offset, int value) =>
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);

    /// <summary>每个区域是各轴的 (start, peak, end)。</summary>
    public static byte[] Store(int axisCount, (float Start, float Peak, float End)[][] regions, params (int[] Regions, int[][] Rows)[] datas)
    {
        var list = new BeWriter();
        list.U16(axisCount).U16(regions.Length);
        foreach (var r in regions)
            foreach (var (s, p, e) in r) list.F2Dot14(s).F2Dot14(p).F2Dot14(e);

        var blocks = new List<byte[]>();
        foreach (var (indices, rows) in datas)
        {
            var b = new BeWriter();
            // 第一列按 16 位写入，其余按 8 位，覆盖两种宽度
            int words = Math.Min(1, indices.Length);
            b.U16(rows.Length).U16(words).U16(indices.Length);
            foreach (int i in indices) b.U16(i);
            foreach (var row in rows)
                for (int i = 0; i < indices.Length; i++)
                {
                    if (i < words) b.I16(row[i]);
                    else b.U8((byte)(sbyte)row[i]);
                }
            blocks.Add(b.ToArray());
        }

        var w = new BeWriter();
        int header = 8 + 4 * datas.Length;
        w.U16(1).U32((uint)header).U16(datas.Length);
        int offset = header + list.Length;
        foreach (var b in blocks)
        {
            w.U32((uint)offset);
            offset += b.Length;
        }
        w.Bytes(list.ToArray());
        foreach (var b in blocks) w.Bytes(b);
        return w.ToArray();
    }

    /// <summary>单轴 wght 的常用区域：0 = 正向（峰值 1），1 = 负向（峰值 −1）。</summary>
    public static readonly (float, float, float)[][] MinMaxRegions =
    {
        new[] { (0f, 1f, 1f) },
        new[] { (-1f, -1f, 0f) },
    };

    public static byte[] DeltaSetIndexMap(int format, int innerBits, int entrySize, params (int Outer, int Inner)[] entries)
    {
        var w = new BeWriter();
        w.U8(format).U8(((entrySize - 1) << 4) | (innerBits - 1));
        if (format == 0) w.U16(entries.Length);
        else w.U32((uint)entries.Length);
        foreach (var (outer, inner) in entries)
        {
            uint v = ((uint)outer << innerBits) | (uint)inner;
            for (int i = entrySize - 1; i >= 0; i--) w.U8((byte)(v >> (8 * i)));
        }
        return w.ToArray();
    }

    public static byte[] Hvar(byte[] store, byte[]? advanceMap = null)
    {
        var w = new BeWriter();
        w.U16(1).U16(0).U32(20).U32(advanceMap is null ? 0u : (uint)(20 + store.Length)).U32(0).U32(0);
        w.Bytes(store);
        if (advanceMap is not null) w.Bytes(advanceMap);
        return w.ToArray();
    }

    /// <summary>每个字形若干个单轴元组（峰值，全部点含 4 个幻影点的 X / Y 增量）。</summary>
    public static byte[] Gvar(params (float Peak, int[] Dx)[][] glyphs)
    {
        var blobs = new List<byte[]>();
        foreach (var tuples in glyphs)
        {
            var b = new BeWriter();
            if (tuples.Length > 0)
            {
                var serialized = tuples.Select(t =>
                {
                    var s = new BeWriter();
                    s.U8(0x40 | (t.Dx.Length - 1));
                    foreach (int d in t.Dx) s.I16(d);
                    s.U8(0x80 | (t.Dx.Length - 1));   // Y 全为 0
                    return s.ToArray();
                }).ToArray();
                b.U16(0x8000 | tuples.Length).U16(4 + tuples.Length * 6);
                for (int i = 0; i < tuples.Length; i++) b.U16(serialized[i].Length).U16(0x8000).F2Dot14(tuples[i].Peak);
                b.U8(0);   // 共享点号：全部点
                foreach (var s in serialized) b.Bytes(s);
                b.Pad4();
            }
            blobs.Add(b.ToArray());
        }
        var w = new BeWriter();
        int dataStart = 20 + (glyphs.Length + 1) * 4;
        w.U16(1).U16(0).U16(1).U16(0).U32(20).U16(glyphs.Length).U16(1).U32((uint)dataStart);
        int offset = 0;
        foreach (var b in blobs)
        {
            w.U32((uint)offset);
            offset += b.Length;
        }
        w.U32((uint)offset);
        foreach (var b in blobs) w.Bytes(b);
        return w.ToArray();
    }
}
