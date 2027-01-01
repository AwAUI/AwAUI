using System;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Metal;

internal sealed unsafe partial class MetalCommandList
{
    // quad_solid_rows 的 ABI：前半段是连续的动态实例、块链和每槽 Y 位移，
    // 后半段是 32 个稳定槽。一个槽最多 96 个字形，实例标识为 1 | slot | glyph。
    const int RowBase = 96 * 1024;
    const int OffsetBase = RowBase - 32 * sizeof(int);
    const int MaxGlyphs = 96;

    internal struct RowStamp { public long Version; public int OffsetY; }

    [StructLayout(LayoutKind.Sequential)]
    struct ResidentMask
    {
        public ushort Left, Top, Right, Bottom;
        public int U, V;
        public Vector4 Color;
    }

    bool TryStageRows(ReadOnlySpan<GpuQuadInstance> quads, ReadOnlySpan<SolidTextRow> rows,
        int words, int heads, out UploadChunk chunk, out int tileOffset, out int bytes)
    {
        chunk = null!;
        tileOffset = bytes = 0;
        int total = 0;
        foreach (ref readonly var row in rows) total += row.Count;
        int dynamicBytes = (quads.Length - total) * GpuQuadInstance.SizeInBytes;
        int streamed = dynamicBytes + words * sizeof(uint);
        if (total < 128 || streamed > OffsetBase || quads.Length > MaxSolidInstances) return false;

        // 仅租用已完成或全新的块，绝不在在途帧上改位移或覆盖字形。即便同一设备有多个
        // 窗口，进程唯一的行版本也能区分它们。保留整块，后续任何普通上传不能覆盖尾部。
        chunk = _device.RentChunk(2 * RowBase, first: true);
        chunk.Used = chunk.Size;
        _chunks.Add(chunk);
        chunk.Rows ??= new RowStamp[32];
        tileOffset = dynamicBytes;
        bytes = streamed + PackRows(quads, rows, _tiles.AsSpan(heads, words - heads),
            new Span<byte>((void*)chunk.Contents, 2 * RowBase), chunk.Rows);
        return true;
    }

    // 调用方已验证实例数、像素边界和单批顺序。每个高位标签只出现在对应原实例的链节点，
    // 低 16 位（next）及链头保持不动。仍按源顺序混合，允许普通图元前后穿插。
    internal static int PackRows(ReadOnlySpan<GpuQuadInstance> quads, ReadOnlySpan<SolidTextRow> rows,
        Span<uint> links, Span<byte> storage, Span<RowStamp> stamps)
    {
        Span<ushort> mapping = stackalloc ushort[quads.Length];
        var dst = MemoryMarshal.Cast<byte, GpuQuadInstance>(storage[..OffsetBase]);
        var offsets = MemoryMarshal.Cast<byte, int>(storage[OffsetBase..RowBase]);
        var glyphs = MemoryMarshal.Cast<byte, ResidentMask>(storage[RowBase..]);
        int src = 0, cursor = 0, written = 0;
        foreach (ref readonly var row in rows)
        {
            int gap = row.First - src;
            if (gap != 0)
            {
                quads.Slice(src, gap).CopyTo(dst[cursor..]);
                while (src < row.First) mapping[src++] = (ushort)cursor++;
            }
            int slot = row.Slot;
            ref var stamp = ref stamps[slot];
            if (stamp.Version != row.Version)
            {
                var target = glyphs.Slice(slot * MaxGlyphs, row.Count);
                for (int j = 0; j < target.Length; j++)
                {
                    ref readonly var q = ref quads[src + j];
                    ref var v = ref target[j];
                    v.Left = (ushort)q.Bounds.X;
                    v.Top = (ushort)q.Bounds.Y;
                    v.Right = (ushort)q.Bounds.Z;
                    v.Bottom = (ushort)q.Bounds.W;
                    v.U = (int)q.Texture.X;
                    v.V = (int)q.Texture.Y;
                    v.Color = q.Color;
                }
                stamp = new RowStamp { Version = row.Version, OffsetY = row.OffsetY };
                written += target.Length * sizeof(ResidentMask);
            }
            offsets[slot] = row.OffsetY - stamp.OffsetY;
            int tag = 0x8000 | (slot << 7);
            for (int j = 0; j < row.Count; j++) mapping[src++] = (ushort)(tag + j);
        }
        quads[src..].CopyTo(dst[cursor..]);
        while (src < quads.Length) mapping[src++] = (ushort)cursor++;
        for (int i = 0; i < links.Length; i++)
        {
            uint word = links[i];
            links[i] = ((uint)mapping[(int)(word >> 16)] << 16) | (word & 65535);
        }
        return written + rows.Length * sizeof(int);
    }
}
