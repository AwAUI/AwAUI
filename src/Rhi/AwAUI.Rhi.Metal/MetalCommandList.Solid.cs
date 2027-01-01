using System;
using System.Numerics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Metal.Interop;
using static AwAUI.Rhi.Metal.Interop.ObjC;

namespace AwAUI.Rhi.Metal;

internal sealed unsafe partial class MetalCommandList
{
    // 每个块头指向一条单向链，节点高 16 位为实例下标、低 16 位为下一节点下标。
    // 每条链只引用相交的实例。反序插入使消耗顺序与常规混合完全一致，0 为链尾。
    const int TileShift = 4;
    const int TileSide = 1 << TileShift;
    const int TileLimit = 1 << 16;
    const int MaxChainLength = 64;
    internal const int MaxSolidInstances = MetalDevice.UploadChunkSize / GpuQuadInstance.SizeInBytes;
    uint[] _tiles = [];

    static class ComputeSelectors
    {
        internal static readonly IntPtr ComputeCommandEncoder = Sel("computeCommandEncoder");
        internal static readonly IntPtr SetComputePipelineState = Sel("setComputePipelineState:");
        internal static readonly IntPtr SetBuffer = Sel("setBuffer:offset:atIndex:");
        internal static readonly IntPtr SetBytes = Sel("setBytes:length:atIndex:");
        internal static readonly IntPtr SetTexture = Sel("setTexture:atIndex:");
        internal static readonly IntPtr Dispatch = Sel("dispatchThreadgroups:threadsPerThreadgroup:");
    }

    internal static bool TryGetSolidGrid(int width, int height, out int columns, out int rows)
    {
        columns = width > 0 ? (width - 1) / TileSide + 1 : 0;
        rows = height > 0 ? (height - 1) / TileSide + 1 : 0;
        return (long)columns * rows is > 0 and < TileLimit;
    }

    bool ISolidFrameEncoder.TryEncodeSolidFrame(GpuTexture target, GpuTexture coverage, Color clear,
        ReadOnlySpan<GpuQuadInstance> instances, ReadOnlySpan<SolidTextRow> textRows, out int uploadBytes)
    {
        uploadBytes = 0;
        if (target is not MetalTexture { WritableDrawable: true, Format: GpuTextureFormat.Bgra8Unorm } drawable
            || ConfigurePassSampling is not null || coverage is not MetalTexture mask) return false;

        ThrowIfDone();
        ThrowIfInPass();
        // 实例流在常规 512 KiB 上传块以内才值得分块。长批次直接留给硬件光栅器。
        if (instances.Length is 0 or > MaxSolidInstances) return false;
        int width = target.Width, height = target.Height;
        // 取得的纹理尺寸可能因拖动缩放而与预录尺寸不同。
        if (!TryGetSolidGrid(width, height, out int columns, out int rows)) return false;
        var pipeline = _device.GetComputeSolidPipeline();
        if (pipeline == IntPtr.Zero) return false;

        float a = Clamp01(clear.A);
        var background = new Vector4(Clamp01(clear.R) * a, Clamp01(clear.G) * a, Clamp01(clear.B) * a, a);
        int first = 0;
        // 覆盖整个目标的不透明前缀可直接作为清屏色，不为每块重复登记。
        while (first < instances.Length)
        {
            ref readonly var q = ref instances[first];
            if (q.Kinds.Shape != QuadShape.Rect || q.Color.W != 1f
                || q.Bounds != new Vector4(0, 0, width, height)
                || !(q.Shape.X <= 0 && q.Shape.Y <= 0 && q.Shape.Z >= width && q.Shape.W >= height)) break;
            background = q.Color;
            first++;
        }
        int words = BuildTiles(ref _tiles, instances, first, columns, rows);
        if (words == 0) return false;

        EndBlit();
        UploadChunk chunk;
        int offset, tileOffset;
        // 行实例常驻于共享 MTLBuffer。普通小批次、插件旧着色器和已有上传仍走原路径。
        if (!textRows.IsEmpty && _device.SupportsResidentRows && _chunks.Count == 0
            && columns * TileSide <= ushort.MaxValue && rows * TileSide <= ushort.MaxValue
            && TryStageRows(instances, textRows, words, columns * rows, out chunk, out tileOffset, out uploadBytes))
        {
            offset = 0;
        }
        else
        {
            int quadBytes = instances.Length * GpuQuadInstance.SizeInBytes;
            uploadBytes = quadBytes + words * sizeof(uint);
            int reserve = MetalDevice.AlignUp(uploadBytes, MetalDevice.SmallUploadChunkSize);
            (chunk, offset) = Allocate(reserve, 256);
            byte* dst = (byte*)chunk.Contents + offset;
            instances.CopyTo(new Span<GpuQuadInstance>(dst, instances.Length));
            tileOffset = offset + quadBytes;
        }
        _tiles.AsSpan(0, words).CopyTo(new Span<uint>((byte*)chunk.Contents + tileOffset, words));
        var maskHandle = mask.RequireHandle();
        var drawableHandle = drawable.RequireHandle();
        using (AutoreleasePool.Push())
        {
            var encoder = Send(_commandBuffer, ComputeSelectors.ComputeCommandEncoder);
            if (encoder == IntPtr.Zero) return false;
            RecordGpuTextureUse(drawable);
            RecordGpuTextureUse(mask);
            SendVoid(encoder, ComputeSelectors.SetComputePipelineState, pipeline);
            SendVoid(encoder, ComputeSelectors.SetBuffer, chunk.Buffer, (ulong)offset, 0);
            SendVoid(encoder, ComputeSelectors.SetBuffer, chunk.Buffer, (ulong)tileOffset, 1);
            SendVoid(encoder, ComputeSelectors.SetBytes, &background, 16, 2);
            SendVoid(encoder, ComputeSelectors.SetTexture, maskHandle, 0UL);
            SendVoid(encoder, ComputeSelectors.SetTexture, drawableHandle, 1UL);
            SendDispatch(encoder, ComputeSelectors.Dispatch,
                new MTLSize(columns, rows), new MTLSize(TileSide, TileSide));
            SendVoid(encoder, MetalSelectors.EndEncoding);
        }
        return true;
    }

    internal static int BuildTiles(ref uint[] tiles, ReadOnlySpan<GpuQuadInstance> instances, int first, int columns, int rows)
    {
        if (columns <= 0 || rows <= 0 || (long)columns * rows >= TileLimit
            || instances.Length > MaxSolidInstances || (uint)first > instances.Length) return 0;
        int headCount = columns * rows;
        int count = headCount;
        if (tiles.Length < headCount)
            tiles = new uint[Math.Min(TileLimit, headCount + instances.Length * 4)];
        else
            Array.Clear(tiles, 0, headCount);

        var buffer = tiles;
        for (int i = instances.Length - 1; i >= first; i--)
        {
            var bounds = instances[i].Bounds;
            // Bounds 已裁到窗口的整数像素。拒绝异常范围，避免越界和整数加法溢出。
            if (!(bounds.X >= 0 && bounds.Y >= 0 && bounds.X < bounds.Z && bounds.Y < bounds.W
                && bounds.Z <= columns * TileSide && bounds.W <= rows * TileSide)) return 0;
            // 裁剪后坐标为非负数，右/下边是开区间。整批验证容量后再写入。
            int x0 = (int)bounds.X >> TileShift, y0 = (int)bounds.Y >> TileShift;
            int cols = (((int)bounds.Z + TileSide - 1) >> TileShift) - x0;
            int lines = (((int)bounds.W + TileSide - 1) >> TileShift) - y0;
            int end = count + cols * lines;
            if (end > TileLimit) return 0; // 节点下标只有 16 位，即使传入的缓冲更大也不能突破。
            if (end > buffer.Length)
            {
                Array.Resize(ref buffer, Math.Min(TileLimit, Math.Max(buffer.Length * 2, end)));
                tiles = buffer;
            }
            int cell = y0 * columns + x0;
            uint tag = (uint)i << 16;
            for (int y = 0; y < lines; y++, cell += columns)
            {
                for (int x = 0; x < cols; x++)
                {
                    ref uint slot = ref buffer[cell + x];
                    uint head = slot;
                    if (head >= MaxChainLength << 16) return 0;
                    buffer[count] = tag | (head & 0xffff);
                    slot = ((head & 0xffff0000) + 65536) | (uint)count++;
                }
            }
        }
        return count;
    }
}
