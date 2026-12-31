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
    const int TileSide = 16;
    const int TileLimit = 1 << 16;
    const int MaxChainLength = 64;
    internal const int MaxSolidInstances = MetalDevice.UploadChunkSize / GpuQuadInstance.SizeInBytes;
    uint[] _tiles = [];

    internal static bool TryGetSolidGrid(int width, int height, out int columns, out int rows)
    {
        columns = width > 0 ? (width - 1) / TileSide + 1 : 0;
        rows = height > 0 ? (height - 1) / TileSide + 1 : 0;
        return (long)columns * rows is > 0 and < TileLimit;
    }

    bool ISolidFrameEncoder.TryEncodeSolidFrame(GpuTexture target, GpuTexture coverage, Color clear,
        ReadOnlySpan<GpuQuadInstance> instances, out int uploadBytes)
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
        int quadBytes = instances.Length * GpuQuadInstance.SizeInBytes;
        uploadBytes = quadBytes + words * sizeof(uint);
        // 小幅变化的索引长度可能让上传量略超出常规块，仍按 64 KiB 分档以复用相邻帧的缓冲。
        int reserve = MetalDevice.AlignUp(uploadBytes, MetalDevice.SmallUploadChunkSize);
        var (chunk, offset) = Allocate(reserve, 256);
        byte* dst = (byte*)chunk.Contents + offset;
        instances.CopyTo(new Span<GpuQuadInstance>(dst, instances.Length));
        _tiles.AsSpan(0, words).CopyTo(new Span<uint>(dst + quadBytes, words));
        var maskHandle = mask.RequireHandle();
        var drawableHandle = drawable.RequireHandle();
        using (AutoreleasePool.Push())
        {
            var encoder = Send(_commandBuffer, Sel("computeCommandEncoder"));
            if (encoder == IntPtr.Zero) return false;
            RecordGpuTextureUse(drawable);
            RecordGpuTextureUse(mask);
            SendVoid(encoder, Sel("setComputePipelineState:"), pipeline);
            SendVoid(encoder, Sel("setBuffer:offset:atIndex:"), chunk.Buffer, (ulong)offset, 0);
            SendVoid(encoder, Sel("setBuffer:offset:atIndex:"), chunk.Buffer, (ulong)(offset + quadBytes), 1);
            SendVoid(encoder, Sel("setBytes:length:atIndex:"), &background, 16, 2);
            SendVoid(encoder, Sel("setTexture:atIndex:"), maskHandle, 0UL);
            SendVoid(encoder, Sel("setTexture:atIndex:"), drawableHandle, 1UL);
            SendDispatch(encoder, Sel("dispatchThreadgroups:threadsPerThreadgroup:"),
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

        for (int i = instances.Length - 1; i >= first; i--)
        {
            var bounds = instances[i].Bounds;
            // Bounds 已裁到窗口的整数像素。拒绝异常范围，避免越界和整数加法溢出。
            if (!(bounds.X >= 0 && bounds.Y >= 0 && bounds.X < bounds.Z && bounds.Y < bounds.W
                && bounds.Z <= columns * TileSide && bounds.W <= rows * TileSide)) return 0;
            int x0 = (int)bounds.X / TileSide;
            int y0 = (int)bounds.Y / TileSide;
            int x1 = ((int)bounds.Z + TileSide - 1) / TileSide;
            int y1 = ((int)bounds.W + TileSide - 1) / TileSide;
            int end = count + (x1 - x0) * (y1 - y0);
            if (end > TileLimit) return 0;
            if (tiles.Length < end) Array.Resize(ref tiles, Math.Min(TileLimit, Math.Max(tiles.Length * 2, end)));
            for (int y = y0; y < y1; y++)
            {
                int row = y * columns;
                for (int x = row + x0; x < row + x1; x++)
                {
                    // 链头高 16 位只在 CPU 上记录深度，避免大量重叠图元压在同一个线程组上。
                    uint head = tiles[x];
                    if (head >= MaxChainLength << 16) return 0;
                    tiles[count] = ((uint)i << 16) | (head & 65535);
                    tiles[x] = ((head & 0xffff0000) + 65536) | (uint)count++;
                }
            }
        }
        return count;
    }
}
