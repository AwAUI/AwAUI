using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.Tools.UnicodeDataGen;

/// <summary>
/// 三级查找表（trie）：码位按 [高位 | 中位 | 低位] 拆分。
/// 一级、二级存下一层的块起点（以 2^shift 个元素为单位），三级按低位给出值。
/// 二、三级先去重，再重叠相同的块尾与块首。各级元素宽 1 或 2 字节，按需要自动选择；在若干位宽组合中取总字节数最小者。
/// </summary>
internal sealed class TrieBuilder
{
    public required string Name { get; init; }
    public int MidBits { get; private set; }
    public int LowBits { get; private set; }
    // 码位分段位数与存储步长分开：重叠后，块起点不再必须是块长的倍数。
    int _stage2Shift, _stage3Shift;
    public int Stage1Width { get; private set; }
    public int Stage2Width { get; private set; }
    public int ValueWidth { get; private set; }
    public byte[] Stage1 { get; private set; } = Array.Empty<byte>();
    public byte[] Stage2 { get; private set; } = Array.Empty<byte>();
    public byte[] Stage3 { get; private set; } = Array.Empty<byte>();
    public int TotalBytes => Stage1.Length + Stage2.Length + Stage3.Length;

    public static TrieBuilder Build(string name, int[] values, int valueWidth)
    {
        if (values.Length != Ucd.CodePointCount) throw new ArgumentException("values");
        foreach (var v in values)
            if (v < 0 || v >= (1 << (8 * valueWidth))) throw new ArgumentException($"{name}: value {v} does not fit in {valueWidth} byte(s).");
        TrieBuilder? best = null;
        for (int low = 3; low <= 8; low++)
        {
            // 三级表与中位宽度无关，每种低位宽度只构造一次。
            if (BuildLevel(values, low, valueWidth) is not { } leaf) continue;
            for (int mid = 3; mid <= 8; mid++)
            {
                if (BuildLevel(leaf.Indices, mid, leaf.IndexWidth) is not { } branch) continue;
                int bytes = branch.Indices.Length * branch.IndexWidth + branch.Data.Length + leaf.Data.Length;
                if (best is not null && bytes >= best.TotalBytes) continue;
                best = new TrieBuilder
                {
                    Name = name, MidBits = mid, LowBits = low, ValueWidth = valueWidth,
                    _stage2Shift = branch.Shift, _stage3Shift = leaf.Shift,
                    Stage1Width = branch.IndexWidth, Stage2Width = leaf.IndexWidth,
                    Stage1 = Pack(branch.Indices, branch.IndexWidth), Stage2 = branch.Data, Stage3 = leaf.Data,
                };
            }
        }
        return best ?? throw new InvalidOperationException($"{name}: no trie layout fits.");
    }

    sealed record Level(int[] Indices, int IndexWidth, int Shift, byte[] Data);

    static Level? BuildLevel(int[] values, int bits, int width)
    {
        int size = 1 << bits;
        if (values.Length % size != 0) return null;
        var blocks = new List<ReadOnlyMemory<int>>();
        var ids = new Dictionary<ReadOnlyMemory<int>, int>(BlockComparer.Instance);
        var indices = new int[values.Length / size];
        for (int i = 0; i < indices.Length; i++)
        {
            var block = values.AsMemory(i * size, size);
            if (!ids.TryGetValue(block, out int id))
            {
                id = blocks.Count;
                ids.Add(block, id);
                blocks.Add(block);
            }
            indices[i] = id;
        }
        if (blocks.Count > 65536) return null;
        int indexWidth = blocks.Count <= 256 ? 1 : 2;
        // 优先以单个元素为步长；偏移放不下时增大对齐，最坏退回整块索引，不加宽表项。
        for (int shift = 0; shift <= bits; shift++)
        {
            var data = JoinBlocks(blocks, size, 1 << shift, out var offsets);
            if (((data.Length - size) >> shift) >= 1 << (8 * indexWidth)) continue;
            for (int i = 0; i < indices.Length; i++) indices[i] = offsets[indices[i]] >> shift;
            return new Level(indices, indexWidth, shift, Pack(data, width));
        }
        throw new InvalidOperationException("Whole block indices must fit.");
    }

    // 每块初始自成一条链。按重叠长度从大到小连接链尾与另一条链首，最后一次性写出。
    // 相同前缀的候选按原始块序选取，不依赖字典迭代顺序或哈希种子。
    static int[] JoinBlocks(List<ReadOnlyMemory<int>> blocks, int size, int step, out int[] offsets)
    {
        int n = blocks.Count;
        var tail = new int[n];
        var next = new int[n];
        var skip = new int[n]; // 与前驱重叠的元素数；零标记链首
        for (int i = 0; i < n; i++) tail[i] = i;
        Array.Fill(next, -1);
        var heads = new Dictionary<ReadOnlyMemory<int>, List<int>>(BlockComparer.Instance);
        for (int overlap = size - step; overlap > 0; overlap -= step)
        {
            heads.Clear();
            for (int i = n - 1; i >= 0; i--)
            {
                if (skip[i] != 0) continue;
                var prefix = blocks[i][..overlap];
                if (!heads.TryGetValue(prefix, out var list)) heads.Add(prefix, list = new());
                list.Add(i);
            }
            for (int i = 0; i < n; i++)
            {
                if (skip[i] != 0) continue;
                while (heads.TryGetValue(blocks[tail[i]][^overlap..], out var list) && list.Count != 0)
                {
                    int k = list.Count - 1;
                    if (list[k] == i) k--; // 不闭合自身的链
                    if (k < 0) break;
                    int j = list[k];
                    list.RemoveAt(k);
                    next[tail[i]] = j;
                    skip[j] = overlap;
                    tail[i] = tail[j];
                }
            }
        }
        offsets = new int[n];
        var data = new List<int>(n * size);
        for (int i = 0; i < n; i++)
        {
            if (skip[i] != 0) continue;
            for (int j = i; j >= 0; j = next[j])
            {
                offsets[j] = data.Count - skip[j];
                data.AddRange(blocks[j].Span[skip[j]..]);
            }
        }
        return data.ToArray();
    }

    sealed class BlockComparer : IEqualityComparer<ReadOnlyMemory<int>>
    {
        public static readonly BlockComparer Instance = new();
        public bool Equals(ReadOnlyMemory<int> x, ReadOnlyMemory<int> y) => x.Span.SequenceEqual(y.Span);
        public int GetHashCode(ReadOnlyMemory<int> block)
        {
            var h = new HashCode();
            h.AddBytes(MemoryMarshal.AsBytes(block.Span));
            return h.ToHashCode();
        }
    }

    static byte[] Pack(int[] values, int width)
    {
        var result = new byte[values.Length * width];
        for (int i = 0; i < values.Length; i++)
        {
            result[i * width] = (byte)values[i];
            if (width == 2) result[i * width + 1] = (byte)(values[i] >> 8);
        }
        return result;
    }

    /// <summary>生成方法读取的值，用于自检。</summary>
    public int Lookup(int cp)
    {
        int i1 = Read(Stage1, Stage1Width, cp >> (MidBits + LowBits));
        int i2 = Read(Stage2, Stage2Width, (i1 << _stage2Shift) + ((cp >> LowBits) & ((1 << MidBits) - 1)));
        return Read(Stage3, ValueWidth, (i2 << _stage3Shift) + (cp & ((1 << LowBits) - 1)));
    }

    static int Read(byte[] data, int width, int index)
        => width == 1 ? data[index] : data[index * 2] | (data[index * 2 + 1] << 8);

    /// <summary>输出数据属性与查找方法（调用方保证 0 ≤ cp ≤ 0x10FFFF）。</summary>
    public void Emit(StringBuilder sb, string summary)
    {
        static string Offset(string index, int shift) => shift == 0 ? index : $"({index} << {shift})";
        string s1 = Name + "Stage1", s2 = Name + "Stage2", s3 = Name + "Stage3";
        int midMask = (1 << MidBits) - 1, lowMask = (1 << LowBits) - 1;
        sb.Append("    /// <summary>").Append(summary).Append(string.Format(CultureInfo.InvariantCulture,
            "三级表：{0}+{1}+{2} 位，元素宽 {3}/{4}/{5} 字节，共 {6} 字节。调用方保证 0 ≤ cp ≤ 0x10FFFF。</summary>\n",
            21 - MidBits - LowBits, MidBits, LowBits, Stage1Width, Stage2Width, ValueWidth, TotalBytes));
        sb.Append("    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n");
        sb.Append("    internal static int ").Append(Name).Append("(int cp)\n    {\n");
        sb.Append("        int i1 = ").Append(ReadExpr(s1, Stage1Width, $"cp >> {MidBits + LowBits}")).Append(";\n");
        sb.Append("        int i2 = ").Append(ReadExpr(s2, Stage2Width, $"{Offset("i1", _stage2Shift)} + ((cp >> {LowBits}) & {midMask})")).Append(";\n");
        sb.Append("        return ").Append(ReadExpr(s3, ValueWidth, $"{Offset("i2", _stage3Shift)} + (cp & {lowMask})")).Append(";\n");
        sb.Append("    }\n\n");
        EmitBytes(sb, s1, Stage1);
        EmitBytes(sb, s2, Stage2);
        EmitBytes(sb, s3, Stage3);
    }

    static string ReadExpr(string array, int width, string index)
    {
        if (width == 1) return $"{array}[{index}]";
        return $"ReadUInt16({array}, {index})";
    }

    public static void EmitBytes(StringBuilder sb, string name, byte[] data)
    {
        sb.Append("    internal static ReadOnlySpan<byte> ").Append(name).Append(" => new byte[]\n    {\n");
        for (int i = 0; i < data.Length; i += 48)
        {
            sb.Append("        ");
            int end = Math.Min(data.Length, i + 48);
            for (int j = i; j < end; j++) sb.Append(data[j].ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append('\n');
        }
        sb.Append("    };\n\n");
    }
}
