using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace AwAUI.Render.Raster;

/// <summary>按 <see cref="Active"/> 分派到各档 SIMD 内核；未强制指定档位时直接走 JIT 常量折叠的硬件内建分支。</summary>
internal static partial class Kernels
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool UseHardwareDefault() => !AllowForcedSimdTier || s_forced is null;

    public static void FillPixels(Span<byte> row, byte c0, byte c1, byte c2, byte c3)
    {
        uint packed = ScalarKernels.Pack(c0, c1, c2, c3);
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.FillPixels(row, packed); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.FillPixels(row, packed); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.FillPixels(row, packed); return;
            case SimdTier.Vector128: Vector128Kernels.FillPixels(row, packed); return;
            case SimdTier.Vector: VectorKernels.FillPixels(row, packed); return;
            default: ScalarKernels.FillPixels(row, c0, c1, c2, c3); return;
        }
    }

    public static void SrcOverBitmapRow(Span<byte> destination, ReadOnlySpan<byte> source, float opacity)
    {
        if (source.Length % 4 != 0 || destination.Length < source.Length)
            throw new ArgumentException("Malformed pixel row.");
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.SrcOverBitmapRow(destination, source, opacity); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.SrcOverBitmapRow(destination, source, opacity); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.SrcOverBitmapRow(destination, source, opacity); return;
            case SimdTier.Vector128: Vector128Kernels.SrcOverBitmapRow(destination, source, opacity); return;
            default: ScalarKernels.SrcOverBitmapRow(destination, source, opacity); return;
        }
    }

    public static void SrcOverSolid(Span<byte> dst, bool bgra, Vector4 color, ReadOnlySpan<float> coverage)
    {
        if (dst.Length < coverage.Length * 4) throw new ArgumentException("Destination too short.", nameof(dst));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.SrcOverSolid(dst, bgra, color, coverage); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.SrcOverSolid(dst, bgra, color, coverage); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.SrcOverSolid(dst, bgra, color, coverage); return;
            case SimdTier.Vector128: Vector128Kernels.SrcOverSolid(dst, bgra, color, coverage); return;
            case SimdTier.Vector: VectorKernels.SrcOverSolid(dst, bgra, color, coverage); return;
            default: ScalarKernels.SrcOverSolid(dst, bgra, color, coverage); return;
        }
    }

    public static void SrcOverSolidConst(Span<byte> dst, bool bgra, Vector4 color, float coverage)
    {
        if (dst.Length % 4 != 0) throw new ArgumentException("Malformed pixel row.", nameof(dst));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            // Long interior runs reuse the result of a repeated uniform input (same bytes).
            bool run = dst.Length >= Vector128Kernels.ConstCacheRun * 4;
            if (Vector256.IsHardwareAccelerated)
            {
                if (run) Vector256Kernels.SrcOverSolidConstRun(dst, bgra, color, coverage);
                else Vector256Kernels.SrcOverSolidConst(dst, bgra, color, coverage);
                return;
            }
            if (Vector128.IsHardwareAccelerated)
            {
                if (run) Vector128Kernels.SrcOverSolidConstRun(dst, bgra, color, coverage);
                else Vector128Kernels.SrcOverSolidConst(dst, bgra, color, coverage);
                return;
            }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.SrcOverSolidConst(dst, bgra, color, coverage); return;
            case SimdTier.Vector128: Vector128Kernels.SrcOverSolidConst(dst, bgra, color, coverage); return;
            case SimdTier.Vector: VectorKernels.SrcOverSolidConst(dst, bgra, color, coverage); return;
            default: ScalarKernels.SrcOverSolidConst(dst, bgra, color, coverage); return;
        }
    }

    public static void SrcOverSolidA8(Span<byte> dst, bool bgra, Vector4 color, ReadOnlySpan<byte> coverage, float[] lut)
    {
        if (dst.Length < coverage.Length * 4) throw new ArgumentException("Destination too short.", nameof(dst));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.SrcOverSolidA8(dst, bgra, color, coverage, lut); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.SrcOverSolidA8(dst, bgra, color, coverage, lut); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.SrcOverSolidA8(dst, bgra, color, coverage, lut); return;
            case SimdTier.Vector128: Vector128Kernels.SrcOverSolidA8(dst, bgra, color, coverage, lut); return;
            case SimdTier.Vector: VectorKernels.SrcOverSolidA8(dst, bgra, color, coverage, lut); return;
            default: ScalarKernels.SrcOverSolidA8(dst, bgra, color, coverage, lut); return;
        }
    }

    /// <summary>
    /// 整块 A8 掩码的纯色 SrcOver。<paramref name="room"/> 是每行从起点开始可以安全读写的像素数（≥ <paramref name="width"/>）。
    /// 颜色不透明且各通道正好是 8 位值时用 16 位整数运算：对全部（颜色，目标，覆盖率）组合与浮点公式逐字节相同。
    /// </summary>
    public static void SrcOverSolidMask(Span<byte> dst, int stride, int room, bool bgra, Vector4 color,
        ReadOnlySpan<byte> mask, int maskStride, int width, int height, float[] lut)
    {
        if (UseHardwareDefault() && BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated && color.W >= 1f
            && Vector128Kernels.TryByteColor(color, bgra, out uint packed))
        {
            Vector128Kernels.SrcOverOpaqueMask(dst, stride, room, packed, mask, maskStride, width, height);
            return;
        }
        for (int y = 0; y < height; y++)
            SrcOverSolidA8(dst.Slice(y * stride, width * 4), bgra, color, mask.Slice(y * maskStride, width), lut);
    }

    public static bool TrySrcOver(Span<byte> dst, bool bgra, ReadOnlySpan<Vector4> src, ReadOnlySpan<float> coverage)
    {
        if (dst.Length < coverage.Length * 4) throw new ArgumentException("Destination too short.", nameof(dst));
        if (src.Length < coverage.Length) throw new ArgumentException("Source too short.", nameof(src));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.SrcOver(dst, bgra, src, coverage); return true; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.SrcOver(dst, bgra, src, coverage); return true; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.SrcOver(dst, bgra, src, coverage); return true;
            case SimdTier.Vector128: Vector128Kernels.SrcOver(dst, bgra, src, coverage); return true;
            case SimdTier.Vector: VectorKernels.SrcOver(dst, bgra, src, coverage); return true;
            default: return false;
        }
    }

    public static bool TryPackOpaque(Span<byte> dst, bool bgra, ReadOnlySpan<Vector4> src)
    {
        if (dst.Length < src.Length * 4) throw new ArgumentException("Destination too short.", nameof(dst));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) return Vector256Kernels.TryPackOpaque(dst, bgra, src);
            if (Vector128.IsHardwareAccelerated) return Vector128Kernels.TryPackOpaque(dst, bgra, src);
        }
        switch (s_active)
        {
            case SimdTier.Vector256: return Vector256Kernels.TryPackOpaque(dst, bgra, src);
            case SimdTier.Vector128: return Vector128Kernels.TryPackOpaque(dst, bgra, src);
            case SimdTier.Vector: return VectorKernels.TryPackOpaque(dst, bgra, src);
            default: return ScalarKernels.TryPackOpaque(dst, bgra, src);
        }
    }

    public static bool AccumulateCoverage(ReadOnlySpan<float> cells, ref float acc, Span<float> row, bool nonZero, bool antiAlias)
    {
        if (cells.Length < row.Length) throw new ArgumentException("Cells too short.", nameof(cells));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) return Vector256Kernels.AccumulateCoverage(cells, ref acc, row, nonZero, antiAlias);
            if (Vector128.IsHardwareAccelerated) return Vector128Kernels.AccumulateCoverage(cells, ref acc, row, nonZero, antiAlias);
        }
        switch (s_active)
        {
            case SimdTier.Vector256: return Vector256Kernels.AccumulateCoverage(cells, ref acc, row, nonZero, antiAlias);
            case SimdTier.Vector128: return Vector128Kernels.AccumulateCoverage(cells, ref acc, row, nonZero, antiAlias);
            case SimdTier.Vector: return VectorKernels.AccumulateCoverage(cells, ref acc, row, nonZero, antiAlias);
            default: return ScalarKernels.AccumulateCoverage(cells, ref acc, row, nonZero, antiAlias);
        }
    }

    public static void Ramp(Span<float> destination, float t0, float dt, bool clamp, int first = 0)
    {
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.Ramp(destination, t0, dt, clamp, first); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.Ramp(destination, t0, dt, clamp, first); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.Ramp(destination, t0, dt, clamp, first); return;
            case SimdTier.Vector128: Vector128Kernels.Ramp(destination, t0, dt, clamp, first); return;
            case SimdTier.Vector: VectorKernels.Ramp(destination, t0, dt, clamp, first); return;
            default: ScalarKernels.Ramp(destination, t0, dt, clamp, first); return;
        }
    }

    public static void RadialDistance(Span<float> destination, float dx0, float dy0, float sx, float sy, float invRadius, bool clamp, int first = 0)
    {
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.RadialDistance(destination, dx0, dy0, sx, sy, invRadius, clamp, first); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.RadialDistance(destination, dx0, dy0, sx, sy, invRadius, clamp, first); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.RadialDistance(destination, dx0, dy0, sx, sy, invRadius, clamp, first); return;
            case SimdTier.Vector128: Vector128Kernels.RadialDistance(destination, dx0, dy0, sx, sy, invRadius, clamp, first); return;
            case SimdTier.Vector: VectorKernels.RadialDistance(destination, dx0, dy0, sx, sy, invRadius, clamp, first); return;
            default: ScalarKernels.RadialDistance(destination, dx0, dy0, sx, sy, invRadius, clamp, first); return;
        }
    }

    public static void Scale(ReadOnlySpan<float> source, float factor, Span<float> destination)
    {
        if (destination.Length < source.Length) throw new ArgumentException("Destination too short.", nameof(destination));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.Scale(source, factor, destination); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.Scale(source, factor, destination); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.Scale(source, factor, destination); return;
            case SimdTier.Vector128: Vector128Kernels.Scale(source, factor, destination); return;
            case SimdTier.Vector: VectorKernels.Scale(source, factor, destination); return;
            default: ScalarKernels.Scale(source, factor, destination); return;
        }
    }

    public static void Multiply(Span<float> values, ReadOnlySpan<float> factors)
    {
        if (factors.Length < values.Length) throw new ArgumentException("Factors too short.", nameof(factors));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.Multiply(values, factors); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.Multiply(values, factors); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.Multiply(values, factors); return;
            case SimdTier.Vector128: Vector128Kernels.Multiply(values, factors); return;
            case SimdTier.Vector: VectorKernels.Multiply(values, factors); return;
            default: ScalarKernels.Multiply(values, factors); return;
        }
    }

    public static void MultiplyByComplement(Span<float> values, ReadOnlySpan<float> factors)
    {
        if (factors.Length < values.Length) throw new ArgumentException("Factors too short.", nameof(factors));
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.MultiplyByComplement(values, factors); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.MultiplyByComplement(values, factors); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.MultiplyByComplement(values, factors); return;
            case SimdTier.Vector128: Vector128Kernels.MultiplyByComplement(values, factors); return;
            case SimdTier.Vector: VectorKernels.MultiplyByComplement(values, factors); return;
            default: ScalarKernels.MultiplyByComplement(values, factors); return;
        }
    }

    public static void Lerp(ReadOnlySpan<float> a, ReadOnlySpan<float> b, float t, Span<float> destination)
    {
        if (a.Length < destination.Length || b.Length < destination.Length) throw new ArgumentException("Inputs too short.");
        if (UseHardwareDefault() && BitConverter.IsLittleEndian)
        {
            if (Vector256.IsHardwareAccelerated) { Vector256Kernels.Lerp(a, b, t, destination); return; }
            if (Vector128.IsHardwareAccelerated) { Vector128Kernels.Lerp(a, b, t, destination); return; }
        }
        switch (s_active)
        {
            case SimdTier.Vector256: Vector256Kernels.Lerp(a, b, t, destination); return;
            case SimdTier.Vector128: Vector128Kernels.Lerp(a, b, t, destination); return;
            case SimdTier.Vector: VectorKernels.Lerp(a, b, t, destination); return;
            default: ScalarKernels.Lerp(a, b, t, destination); return;
        }
    }
}
