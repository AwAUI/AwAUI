using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace AwAUI.Render.Raster;

/// <summary>
/// Vector128 硬件内建档内核（net8.0+，对应 SSE / NEON / WASM SIMD）。
/// 每个元素的浮点运算顺序与 <see cref="ScalarKernels"/> 相同，输出逐字节一致。
/// </summary>
internal static unsafe class Vector128Kernels
{
    const float ToFloat = ScalarKernels.ToFloat;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> Channel(Vector128<uint> u, int shift) =>
        Vector128.ConvertToSingle((Vector128.ShiftRightLogical(u, shift) & Vector128.Create(0xFFu)).AsInt32());

    /// <summary>与 <see cref="ScalarKernels.ToByte"/> 相同：v·255 + 0.5，钳制后截断。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<uint> ToByte(Vector128<float> v)
    {
        v = v * Vector128.Create(255f) + Vector128.Create(0.5f);
        v = Vector128.Min(Vector128.Max(v, Vector128<float>.Zero), Vector128.Create(255f));
        return Vector128.ConvertToInt32(v).AsUInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<uint> Pack(Vector128<uint> c0, Vector128<uint> c1, Vector128<uint> c2, Vector128<uint> c3) =>
        c0 | Vector128.ShiftLeft(c1, 8) | Vector128.ShiftLeft(c2, 16) | Vector128.ShiftLeft(c3, 24);

    public static void FillPixels(Span<byte> row, uint pixel)
    {
        int n = row.Length / 4;
        fixed (byte* p = row)
        {
            uint* u = (uint*)p;
            var v = Vector128.Create(pixel);
            int i = 0;
            // 一次写入 16 像素（64 字节 = Apple Silicon 一整条缓存行），最大化顺序写带宽
            for (; i <= n - 16; i += 16)
            {
                v.Store(u + i);
                v.Store(u + i + 4);
                v.Store(u + i + 8);
                v.Store(u + i + 12);
            }
            for (; i <= n - 4; i += 4) v.Store(u + i);
            for (; i < n; i++) u[i] = pixel;
        }
    }

    /// <summary>常量覆盖率纯色 SrcOver：预乘与 (1 - a·cov) 提到循环外，循环内零覆盖率内存读取，2× 展开流水线。</summary>
    public static void SrcOverSolidConst(Span<byte> dst, bool bgra, Vector4 color, float coverage)
    {
        if (coverage <= 0f) return;
        float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
        if (coverage >= 1f && a >= 1f)
        {
            FillPixels(dst, ScalarKernels.Pack(ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(b), 255));
            return;
        }
        int n = dst.Length / 4;
        float rc = r * coverage, gc = g * coverage, bc = b * coverage, ac = a * coverage;
        float inv = 1f - ac;
        fixed (byte* pd = dst)
        {
            uint* pu = (uint*)pd;
            int i = 0;
            if (n >= 4)
            {
                var vrc = Vector128.Create(rc);
                var vgc = Vector128.Create(gc);
                var vbc = Vector128.Create(bc);
                var vac = Vector128.Create(ac);
                var kInv = Vector128.Create(ToFloat * inv);
                for (; i <= n - 8; i += 8)
                {
                    var u0 = Vector128.Load(pu + i);
                    var u1 = Vector128.Load(pu + i + 4);
                    var p0 = Pack(
                        ToByte(vrc + Channel(u0, 0) * kInv),
                        ToByte(vgc + Channel(u0, 8) * kInv),
                        ToByte(vbc + Channel(u0, 16) * kInv),
                        ToByte(vac + Channel(u0, 24) * kInv));
                    var p1 = Pack(
                        ToByte(vrc + Channel(u1, 0) * kInv),
                        ToByte(vgc + Channel(u1, 8) * kInv),
                        ToByte(vbc + Channel(u1, 16) * kInv),
                        ToByte(vac + Channel(u1, 24) * kInv));
                    p0.Store(pu + i);
                    p1.Store(pu + i + 4);
                }
                for (; i <= n - 4; i += 4)
                {
                    var u = Vector128.Load(pu + i);
                    Pack(
                        ToByte(vrc + Channel(u, 0) * kInv),
                        ToByte(vgc + Channel(u, 8) * kInv),
                        ToByte(vbc + Channel(u, 16) * kInv),
                        ToByte(vac + Channel(u, 24) * kInv)).Store(pu + i);
                }
            }
            float kInvScalar = ToFloat * inv;
            for (; i < n; i++)
            {
                byte* d = pd + i * 4;
                d[0] = ScalarKernels.ToByte(rc + d[0] * kInvScalar);
                d[1] = ScalarKernels.ToByte(gc + d[1] * kInvScalar);
                d[2] = ScalarKernels.ToByte(bc + d[2] * kInvScalar);
                d[3] = ScalarKernels.ToByte(ac + d[3] * kInvScalar);
            }
        }
    }

    /// <summary>Long runs: see <see cref="SrcOverSolidConstRun(Span{byte}, bool, Vector4, float)"/>.</summary>
    public const int ConstCacheRun = 32;

    /// <summary>
    /// Same bytes as <see cref="SrcOverSolidConst"/>, for long runs. Every channel maps its own byte
    /// through the same function, so a uniform group of eight pixels has a uniform result: a later
    /// group with that same input stores the cached output instead of recomputing it. Kept apart so
    /// the short-run kernel (narrow bars, edges) compiles exactly as before.
    /// </summary>
    public static void SrcOverSolidConstRun(Span<byte> dst, bool bgra, Vector4 color, float coverage)
    {
        if (coverage <= 0f) return;
        float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
        if (coverage >= 1f && a >= 1f)
        {
            FillPixels(dst, ScalarKernels.Pack(ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(b), 255));
            return;
        }
        int n = dst.Length / 4;
        float rc = r * coverage, gc = g * coverage, bc = b * coverage, ac = a * coverage;
        float inv = 1f - ac;
        fixed (byte* pd = dst)
        {
            uint* pu = (uint*)pd;
            int i = 0;
            var vrc = Vector128.Create(rc);
            var vgc = Vector128.Create(gc);
            var vbc = Vector128.Create(bc);
            var vac = Vector128.Create(ac);
            var kInv = Vector128.Create(ToFloat * inv);
            bool cached = false;
            Vector128<uint> input = default, output = default;
            for (; i <= n - 8; i += 8)
            {
                var u0 = Vector128.Load(pu + i);
                var u1 = Vector128.Load(pu + i + 4);
                if (cached && ((u0 ^ input) | (u1 ^ input)) == Vector128<uint>.Zero)
                {
                    output.Store(pu + i);
                    output.Store(pu + i + 4);
                    continue;
                }
                var p0 = Pack(
                    ToByte(vrc + Channel(u0, 0) * kInv),
                    ToByte(vgc + Channel(u0, 8) * kInv),
                    ToByte(vbc + Channel(u0, 16) * kInv),
                    ToByte(vac + Channel(u0, 24) * kInv));
                var p1 = Pack(
                    ToByte(vrc + Channel(u1, 0) * kInv),
                    ToByte(vgc + Channel(u1, 8) * kInv),
                    ToByte(vbc + Channel(u1, 16) * kInv),
                    ToByte(vac + Channel(u1, 24) * kInv));
                p0.Store(pu + i);
                p1.Store(pu + i + 4);
                var first = Vector128.Create(u0.ToScalar());
                if (u0 == first && u1 == first)
                {
                    cached = true;
                    input = first;
                    output = p0;
                }
            }
            for (; i <= n - 4; i += 4)
            {
                var u = Vector128.Load(pu + i);
                Pack(
                    ToByte(vrc + Channel(u, 0) * kInv),
                    ToByte(vgc + Channel(u, 8) * kInv),
                    ToByte(vbc + Channel(u, 16) * kInv),
                    ToByte(vac + Channel(u, 24) * kInv)).Store(pu + i);
            }
            float kInvScalar = ToFloat * inv;
            for (; i < n; i++)
            {
                byte* d = pd + i * 4;
                d[0] = ScalarKernels.ToByte(rc + d[0] * kInvScalar);
                d[1] = ScalarKernels.ToByte(gc + d[1] * kInvScalar);
                d[2] = ScalarKernels.ToByte(bc + d[2] * kInvScalar);
                d[3] = ScalarKernels.ToByte(ac + d[3] * kInvScalar);
            }
        }
    }

    public static void SrcOverBitmapRow(Span<byte> destination, ReadOnlySpan<byte> source, float opacity)
    {
        int count = source.Length / 4;
        int i = 0;
        var scale = Vector128.Create(ToFloat);
        var coverage = Vector128.Create(opacity);
        var one = Vector128<float>.One;
        fixed (byte* target = destination)
        fixed (byte* pixels = source)
        {
            var destinationPixels = (uint*)target;
            var sourcePixels = (uint*)pixels;
            if (opacity == 1f)
            {
                var fullAlpha = Vector128.Create(0xFF000000u);
                for (; i <= count - 4; i += 4)
                {
                    var src = Vector128.Load(sourcePixels + i);
                    if (src == Vector128<uint>.Zero) continue;
                    if ((src & fullAlpha) == fullAlpha)
                    {
                        src.Store(destinationPixels + i);
                        continue;
                    }
                    var dst = Vector128.Load(destinationPixels + i);
                    var alpha = Channel(src, 24) * scale;
                    var kInv = scale * (one - alpha);
                    var r = Channel(src, 0) * scale + Channel(dst, 0) * kInv;
                    var g = Channel(src, 8) * scale + Channel(dst, 8) * kInv;
                    var b = Channel(src, 16) * scale + Channel(dst, 16) * kInv;
                    var a = alpha + Channel(dst, 24) * kInv;
                    Pack(ToByte(r), ToByte(g), ToByte(b), ToByte(a)).Store(destinationPixels + i);
                }
            }
            else
            {
                for (; i <= count - 4; i += 4)
                {
                    var src = Vector128.Load(sourcePixels + i);
                    if (src == Vector128<uint>.Zero) continue;
                    var dst = Vector128.Load(destinationPixels + i);
                    var alpha = Channel(src, 24) * scale * coverage;
                    var kInv = scale * (one - alpha);
                    var r = Channel(src, 0) * scale * coverage + Channel(dst, 0) * kInv;
                    var g = Channel(src, 8) * scale * coverage + Channel(dst, 8) * kInv;
                    var b = Channel(src, 16) * scale * coverage + Channel(dst, 16) * kInv;
                    var a = alpha + Channel(dst, 24) * kInv;
                    Pack(ToByte(r), ToByte(g), ToByte(b), ToByte(a)).Store(destinationPixels + i);
                }
            }
        }
        if (i < count) ScalarKernels.SrcOverBitmapRow(destination.Slice(i * 4), source.Slice(i * 4), opacity);
    }

    /// <summary>纯色 SrcOver。SoA：一次 4 个像素，每个通道一个向量。</summary>
    public static void SrcOverSolid(Span<byte> dst, bool bgra, Vector4 color, ReadOnlySpan<float> coverage)
    {
        int n = coverage.Length;
        float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
        bool opaque = a >= 1f;
        fixed (byte* pd = dst)
        fixed (float* pc = coverage)
        {
            uint* pu = (uint*)pd;
            int i = 0;
            if (n >= 4)
            {
                var vr = Vector128.Create(r);
                var vg = Vector128.Create(g);
                var vb = Vector128.Create(b);
                var va = Vector128.Create(a);
                var one = Vector128<float>.One;
                var zero = Vector128<float>.Zero;
                var k = Vector128.Create(ToFloat);
                var solid = Vector128.Create(opaque
                    ? ScalarKernels.Pack(ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(b), 255)
                    : 0u);
                for (; i <= n - 4; i += 4)
                {
                    var c = Vector128.Load(pc + i);
                    if (Vector128.LessThanOrEqualAll(c, zero)) continue;
                    // 不透明纯色的全覆盖段：直接写内存
                    if (opaque && Vector128.GreaterThanOrEqualAll(c, one))
                    {
                        solid.Store(pu + i);
                        continue;
                    }
                    var u = Vector128.Load(pu + i);
                    var kInv = k * (one - va * c);
                    var f0 = vr * c + Channel(u, 0) * kInv;
                    var f1 = vg * c + Channel(u, 8) * kInv;
                    var f2 = vb * c + Channel(u, 16) * kInv;
                    var f3 = va * c + Channel(u, 24) * kInv;
                    if (opaque)
                    {
                        var full = Vector128.GreaterThanOrEqual(c, one);
                        f0 = Vector128.ConditionalSelect(full, vr, f0);
                        f1 = Vector128.ConditionalSelect(full, vg, f1);
                        f2 = Vector128.ConditionalSelect(full, vb, f2);
                        f3 = Vector128.ConditionalSelect(full, va, f3);
                    }
                    var p = Pack(ToByte(f0), ToByte(f1), ToByte(f2), ToByte(f3));
                    var skip = Vector128.LessThanOrEqual(c, zero).AsUInt32();
                    Vector128.ConditionalSelect(skip, u, p).Store(pu + i);
                }
            }
            for (; i < n; i++) ScalarKernels.SrcOverPixel(pd + i * 4, r, g, b, a, pc[i]);
        }
    }

    /// <summary>颜色的三个通道都（在浮点误差内）是 n/255 时打包成目标通道顺序的不透明像素。</summary>
    public static bool TryByteColor(Vector4 c, bool bgra, out uint packed)
    {
        float r = c.X * 255f, g = c.Y * 255f, b = c.Z * 255f;
        packed = 0;
        if (!(r >= 0 && r <= 255.0001f && g >= 0 && g <= 255.0001f && b >= 0 && b <= 255.0001f)) return false;
        if (MathF.Abs(r - MathF.Round(r)) > 1e-4f || MathF.Abs(g - MathF.Round(g)) > 1e-4f || MathF.Abs(b - MathF.Round(b)) > 1e-4f) return false;
        byte r8 = ScalarKernels.ToByte(c.X), g8 = ScalarKernels.ToByte(c.Y), b8 = ScalarKernels.ToByte(c.Z);
        packed = bgra ? ScalarKernels.Pack(b8, g8, r8, 255) : ScalarKernels.Pack(r8, g8, b8, 255);
        return true;
    }

    /// <summary>round((S·m + d·(255 − m)) / 255)，每个通道 16 位；m = 0 时结果就是 d，所以整组写回是安全的。</summary>
    public static void SrcOverOpaqueMask(Span<byte> dst, int stride, int room, uint color, ReadOnlySpan<byte> mask, int maskStride, int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        if (width > room || dst.Length < (height - 1) * stride + room * 4 || mask.Length < (height - 1) * maskStride + width)
            throw new ArgumentException("Mask or destination too short.");
        var solid = Vector128.Create(color);
        var s = Vector128.WidenLower(solid.AsByte());
        var spread = Vector128.Create((byte)0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3);
        int full = width & ~3, rest = width & 3;
        bool wide = full + 4 <= room;   // 行尾不足 4 个的部分：右侧还有可写像素时补零掩码整组处理
        fixed (byte* pd = dst)
        fixed (byte* pm = mask)
        {
            uint* tail = stackalloc uint[4];
            for (int y = 0; y < height; y++)
            {
                uint* d = (uint*)(pd + (long)y * stride);
                byte* c = pm + (long)y * maskStride;
                int i = 0;
                for (; i < full; i += 4)
                {
                    uint m = Unsafe.ReadUnaligned<uint>(c + i);
                    if (m == 0) continue;
                    if (m == uint.MaxValue) { solid.Store(d + i); continue; }
                    Mix(d + i, m, s, spread);
                }
                if (rest == 0) continue;
                uint last = c[i];
                if (rest > 1) last |= (uint)c[i + 1] << 8;
                if (rest > 2) last |= (uint)c[i + 2] << 16;
                if (last == 0) continue;
                if (wide) { Mix(d + i, last, s, spread); continue; }
                for (int j = 0; j < rest; j++) tail[j] = d[i + j];
                Mix(tail, last, s, spread);
                for (int j = 0; j < rest; j++) d[i + j] = tail[j];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Mix(uint* d, uint m, Vector128<ushort> s, Vector128<byte> spread)
    {
        // 用浮点位转换避免 Arm64 CreateScalar(uint) 生成带假依赖的 ins 指令
        var mask = Vector128.Shuffle(Vector128.CreateScalarUnsafe(Unsafe.BitCast<uint, float>(m)).AsByte(), spread);
        var u = Vector128.Load((byte*)d);
        if (AdvSimd.IsSupported)
        {
            var s8 = AdvSimd.ExtractNarrowingLower(s);
            var ff = Vector128.Create((byte)255);
            var invM = ff - mask;
            var c128 = Vector128.Create((ushort)128);
            var lo = AdvSimd.MultiplyWideningLowerAndAdd(
                AdvSimd.MultiplyWideningLowerAndAdd(c128, s8, mask.GetLower()), u.GetLower(), invM.GetLower());
            var hi = AdvSimd.MultiplyWideningUpperAndAdd(
                AdvSimd.MultiplyWideningUpperAndAdd(c128, AdvSimd.DuplicateToVector128(s8.AsUInt32().ToScalar()).AsByte(), mask), u, invM);
            lo = lo + AdvSimd.ShiftRightLogical(lo, 8);
            hi = hi + AdvSimd.ShiftRightLogical(hi, 8);
            var resLo = AdvSimd.ShiftRightLogicalNarrowingLower(lo, 8);
            AdvSimd.ShiftRightLogicalNarrowingUpper(resLo, hi, 8).Store((byte*)d);
            return;
        }
        Vector128.Narrow(Mix(Vector128.WidenLower(u), Vector128.WidenLower(mask), s), Mix(Vector128.WidenUpper(u), Vector128.WidenUpper(mask), s)).Store((byte*)d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<ushort> Mix(Vector128<ushort> d, Vector128<ushort> m, Vector128<ushort> s)
    {
        var x = s * m + d * (Vector128.Create((ushort)255) - m) + Vector128.Create((ushort)128);
        return Vector128.ShiftRightLogical(x + Vector128.ShiftRightLogical(x, 8), 8);
    }

    /// <summary>A8 字形掩码纯色 SrcOver：跳过中间 float[] 覆盖率缓冲写入与二次零扫描，直接以指针读取字节掩码与 L1 查找表。</summary>
    public static void SrcOverSolidA8(Span<byte> dst, bool bgra, Vector4 color, ReadOnlySpan<byte> coverage, float[] lut)
    {
        int n = coverage.Length;
        float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
        bool opaque = a >= 1f;
        fixed (byte* pd = dst)
        fixed (byte* pc = coverage)
        fixed (float* plut = lut)
        {
            uint* pu = (uint*)pd;
            int i = 0;
            if (n >= 4)
            {
                var vr = Vector128.Create(r);
                var vg = Vector128.Create(g);
                var vb = Vector128.Create(b);
                var va = Vector128.Create(a);
                var one = Vector128<float>.One;
                var zero = Vector128<float>.Zero;
                var k = Vector128.Create(ToFloat);
                var solid = Vector128.Create(opaque
                    ? ScalarKernels.Pack(ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(b), 255)
                    : 0u);
                for (; i <= n - 4; i += 4)
                {
                    uint m = Unsafe.ReadUnaligned<uint>(pc + i);
                    if (m == 0) continue;
                    if (opaque && m == 0xFFFFFFFFu)
                    {
                        solid.Store(pu + i);
                        continue;
                    }
                    var c = Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.BitCast<uint, float>(m)).AsByte()))) * k;
                    var u = Vector128.Load(pu + i);
                    var kInv = k * (one - va * c);
                    var f0 = vr * c + Channel(u, 0) * kInv;
                    var f1 = vg * c + Channel(u, 8) * kInv;
                    var f2 = vb * c + Channel(u, 16) * kInv;
                    var f3 = va * c + Channel(u, 24) * kInv;
                    if (opaque)
                    {
                        var full = Vector128.GreaterThanOrEqual(c, one);
                        f0 = Vector128.ConditionalSelect(full, vr, f0);
                        f1 = Vector128.ConditionalSelect(full, vg, f1);
                        f2 = Vector128.ConditionalSelect(full, vb, f2);
                        f3 = Vector128.ConditionalSelect(full, va, f3);
                    }
                    var p = Pack(ToByte(f0), ToByte(f1), ToByte(f2), ToByte(f3));
                    var skip = Vector128.LessThanOrEqual(c, zero).AsUInt32();
                    Vector128.ConditionalSelect(skip, u, p).Store(pu + i);
                }
            }
            for (; i < n; i++)
            {
                byte m = pc[i];
                if (m != 0) ScalarKernels.SrcOverPixel(pd + i * 4, r, g, b, a, plut[m]);
            }
        }
    }

    /// <summary>
    /// 逐像素颜色的 SrcOver，一次 4 个像素。全覆盖且源不透明的组直接按 AoS（每像素一个向量）转换源颜色；
    /// 其余组把颜色转置为每通道一个向量（SoA）后混合。
    /// </summary>
    public static void SrcOver(Span<byte> dst, bool bgra, ReadOnlySpan<Vector4> src, ReadOnlySpan<float> coverage)
    {
        int n = coverage.Length;
        fixed (byte* pd = dst)
        fixed (float* pc = coverage)
        fixed (Vector4* ps = src)
        {
            uint* pu = (uint*)pd;
            int i = 0;
            var one = Vector128<float>.One;
            var zero = Vector128<float>.Zero;
            var k = Vector128.Create(ToFloat);
            var swapOrder = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
            for (; i <= n - 4; i += 4)
            {
                var c = Vector128.Load(pc + i);
                if (Vector128.LessThanOrEqualAll(c, zero)) continue;
                var s = ps + i;
                var q0 = s[0].AsVector128();
                var q1 = s[1].AsVector128();
                var q2 = s[2].AsVector128();
                var q3 = s[3].AsVector128();
                if (Vector128.GreaterThanOrEqualAll(c, one) && s[0].W >= 1f && s[1].W >= 1f && s[2].W >= 1f && s[3].W >= 1f)
                {
                    // 全覆盖且源不透明（与标量的快速分支一致）：窄化后再做一次字节重排即可，省去 3 次 float Shuffle
                    var packed = Vector128.Narrow(Vector128.Narrow(ToByte(q0), ToByte(q1)), Vector128.Narrow(ToByte(q2), ToByte(q3)));
                    (bgra ? Vector128.Shuffle(packed, swapOrder) : packed).Store(pd + i * 4);
                    continue;
                }
                Vector128<float> sx, sg, sz, sa;
                if (AdvSimd.Arm64.IsSupported)
                {
                    var t0 = AdvSimd.Arm64.UnzipEven(q0, q1);
                    var t1 = AdvSimd.Arm64.UnzipOdd(q0, q1);
                    var t2 = AdvSimd.Arm64.UnzipEven(q2, q3);
                    var t3 = AdvSimd.Arm64.UnzipOdd(q2, q3);
                    sx = AdvSimd.Arm64.UnzipEven(t0, t2);
                    sz = AdvSimd.Arm64.UnzipOdd(t0, t2);
                    sg = AdvSimd.Arm64.UnzipEven(t1, t3);
                    sa = AdvSimd.Arm64.UnzipOdd(t1, t3);
                }
                else
                {
                    sx = Vector128.Create(s[0].X, s[1].X, s[2].X, s[3].X);
                    sg = Vector128.Create(s[0].Y, s[1].Y, s[2].Y, s[3].Y);
                    sz = Vector128.Create(s[0].Z, s[1].Z, s[2].Z, s[3].Z);
                    sa = Vector128.Create(s[0].W, s[1].W, s[2].W, s[3].W);
                }
                var sr = bgra ? sz : sx;
                var sb = bgra ? sx : sz;
                var u = Vector128.Load(pu + i);
                var kInv = k * (one - sa * c);
                var full = Vector128.GreaterThanOrEqual(c, one) & Vector128.GreaterThanOrEqual(sa, one);
                var f0 = Vector128.ConditionalSelect(full, sr, sr * c + Channel(u, 0) * kInv);
                var f1 = Vector128.ConditionalSelect(full, sg, sg * c + Channel(u, 8) * kInv);
                var f2 = Vector128.ConditionalSelect(full, sb, sb * c + Channel(u, 16) * kInv);
                var f3 = Vector128.ConditionalSelect(full, sa, sa * c + Channel(u, 24) * kInv);
                var p = Pack(ToByte(f0), ToByte(f1), ToByte(f2), ToByte(f3));
                var skip = Vector128.LessThanOrEqual(c, zero).AsUInt32();
                Vector128.ConditionalSelect(skip, u, p).Store(pu + i);
            }
            for (; i < n; i++)
            {
                var s = ps[i];
                ScalarKernels.SrcOverPixel(pd + i * 4, bgra ? s.Z : s.X, s.Y, bgra ? s.X : s.Z, s.W, pc[i]);
            }
        }
    }

    /// <summary>
    /// 不透明像素的整行直接写入（见 <see cref="ScalarKernels.TryPackOpaque"/>）：一次 4 个像素，
    /// BGRA 目标先混洗通道；结果与标量档逐字节相同。
    /// </summary>
    public static bool TryPackOpaque(Span<byte> dst, bool bgra, ReadOnlySpan<Vector4> src)
    {
        int n = src.Length;
        fixed (byte* pd = dst)
        fixed (Vector4* ps = src)
        {
            int i = 0;
            for (; i <= n - 4; i += 4)
            {
                var s = ps + i;
                if (!(s[0].W >= 1f && s[1].W >= 1f && s[2].W >= 1f && s[3].W >= 1f)) return false;
                var q0 = s[0].AsVector128();
                var q1 = s[1].AsVector128();
                var q2 = s[2].AsVector128();
                var q3 = s[3].AsVector128();
                if (bgra)
                {
                    q0 = Vector128.Shuffle(q0, Vector128.Create(2, 1, 0, 3));
                    q1 = Vector128.Shuffle(q1, Vector128.Create(2, 1, 0, 3));
                    q2 = Vector128.Shuffle(q2, Vector128.Create(2, 1, 0, 3));
                    q3 = Vector128.Shuffle(q3, Vector128.Create(2, 1, 0, 3));
                }
                Vector128.Narrow(Vector128.Narrow(ToByte(q0), ToByte(q1)), Vector128.Narrow(ToByte(q2), ToByte(q3))).Store(pd + i * 4);
            }
            for (; i < n; i++)
            {
                var s = ps[i];
                if (!(s.W >= 1f)) return false;
                pd[i * 4] = ScalarKernels.ToByte(bgra ? s.Z : s.X);
                pd[i * 4 + 1] = ScalarKernels.ToByte(s.Y);
                pd[i * 4 + 2] = ScalarKernels.ToByte(bgra ? s.X : s.Z);
                pd[i * 4 + 3] = 255;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> Coverage(Vector128<float> v, bool nonZero, bool antiAlias)
    {
        var one = Vector128<float>.One;
        var half = Vector128.Create(0.5f);
        v = Vector128.Abs(v);
        if (nonZero) v = Vector128.Min(v, one);
        else
        {
            // cov % 2 == cov - floor(cov / 2)·2（cov ≥ 0，各步均无舍入）
            var two = Vector128.Create(2f);
            v -= Vector128.Floor(v * half) * two;
            v = Vector128.ConditionalSelect(Vector128.GreaterThan(v, one), two - v, v);
        }
        if (!antiAlias) return Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(v, half), one, Vector128<float>.Zero);
        return Vector128.ConditionalSelect(Vector128.LessThan(v, Vector128.Create(1f / 512f)), Vector128<float>.Zero, v);
    }

    /// <summary>
    /// 行内前缀和 + 覆盖率换算：row[x] = Coverage(acc + cells[0..x])。前缀和逐个相加（与标量舍入一致）；
    /// 连续 4 个单元为 0 时累积值不变（x + 0 == x，仅可能改变零的符号，不影响 |acc|），直接写常量覆盖率。
    /// 返回是否存在非零覆盖。
    /// </summary>
    public static bool AccumulateCoverage(ReadOnlySpan<float> cells, ref float acc, Span<float> row, bool nonZero, bool antiAlias)
    {
        float a = acc;
        int n = row.Length;
        fixed (float* pc = cells)
        fixed (float* pr = row)
        {
            int i = 0;
            var anyMask = Vector128<float>.Zero;
            var flat = Coverage(Vector128.Create(a), nonZero, antiAlias);
            for (; i <= n - 4; i += 4)
            {
                var cell = Vector128.Load(pc + i);
                if (cell == Vector128<float>.Zero)
                {
                    flat.Store(pr + i);
                    anyMask |= flat;
                    continue;
                }
                float a0 = a + pc[i];
                float a1 = a0 + pc[i + 1];
                float a2 = a1 + pc[i + 2];
                a = a2 + pc[i + 3];
                var v = Coverage(Vector128.Create(a0, a1, a2, a), nonZero, antiAlias);
                anyMask |= v;
                v.Store(pr + i);
                flat = Coverage(Vector128.Create(a), nonZero, antiAlias);
            }
            // 覆盖率非负，按位或之后不为零即存在正值
            bool any = anyMask.AsUInt32() != Vector128<uint>.Zero;
            for (; i < n; i++)
            {
                a += pc[i];
                float cov = ScalarKernels.Coverage(a, nonZero, antiAlias);
                pr[i] = cov;
                any |= cov > 0;
            }
            acc = a;
            return any;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> Clamp01(Vector128<float> t) => Vector128.Min(Vector128.Max(t, Vector128<float>.Zero), Vector128<float>.One);

    public static void Ramp(Span<float> destination, float t0, float dt, bool clamp, int first)
    {
        int n = destination.Length;
        fixed (float* d = destination)
        {
            int i = 0;
            var vt0 = Vector128.Create(t0);
            var vdt = Vector128.Create(dt);
            var index = Vector128.Create(0f, 1f, 2f, 3f) + Vector128.Create((float)first);
            var stride = Vector128.Create(4f);
            for (; i <= n - 4; i += 4, index += stride)
            {
                var t = vt0 + index * vdt;
                (clamp ? Clamp01(t) : t).Store(d + i);
            }
            for (; i < n; i++)
            {
                float t = t0 + (float)(first + i) * dt;
                d[i] = clamp ? ScalarKernels.Clamp01(t) : t;
            }
        }
    }

    public static void RadialDistance(Span<float> destination, float dx0, float dy0, float sx, float sy, float invRadius, bool clamp, int first)
    {
        int n = destination.Length;
        fixed (float* d = destination)
        {
            int i = 0;
            var vx = Vector128.Create(dx0);
            var vy = Vector128.Create(dy0);
            var vsx = Vector128.Create(sx);
            var vsy = Vector128.Create(sy);
            var vr = Vector128.Create(invRadius);
            var index = Vector128.Create(0f, 1f, 2f, 3f) + Vector128.Create((float)first);
            var stride = Vector128.Create(4f);
            for (; i <= n - 4; i += 4, index += stride)
            {
                var dx = vx + index * vsx;
                var dy = vy + index * vsy;
                var t = Vector128.Sqrt(dx * dx + dy * dy) * vr;
                (clamp ? Clamp01(t) : t).Store(d + i);
            }
            for (; i < n; i++)
            {
                float k = first + i;
                float dx = dx0 + k * sx, dy = dy0 + k * sy;
                float t = MathF.Sqrt(dx * dx + dy * dy) * invRadius;
                d[i] = clamp ? ScalarKernels.Clamp01(t) : t;
            }
        }
    }

    public static void Scale(ReadOnlySpan<float> source, float factor, Span<float> destination)
    {
        int n = source.Length;
        fixed (float* s = source)
        fixed (float* d = destination)
        {
            var f = Vector128.Create(factor);
            int i = 0;
            for (; i <= n - 4; i += 4) (Vector128.Load(s + i) * f).Store(d + i);
            for (; i < n; i++) d[i] = s[i] * factor;
        }
    }

    public static void Multiply(Span<float> values, ReadOnlySpan<float> factors)
    {
        int n = values.Length;
        fixed (float* v = values)
        fixed (float* f = factors)
        {
            int i = 0;
            for (; i <= n - 4; i += 4) (Vector128.Load(v + i) * Vector128.Load(f + i)).Store(v + i);
            for (; i < n; i++) v[i] *= f[i];
        }
    }

    public static void MultiplyByComplement(Span<float> values, ReadOnlySpan<float> factors)
    {
        int n = values.Length;
        fixed (float* v = values)
        fixed (float* f = factors)
        {
            int i = 0;
            var one = Vector128<float>.One;
            for (; i <= n - 4; i += 4) (Vector128.Load(v + i) * (one - Vector128.Load(f + i))).Store(v + i);
            for (; i < n; i++) v[i] *= 1 - f[i];
        }
    }

    public static void Lerp(ReadOnlySpan<float> a, ReadOnlySpan<float> b, float t, Span<float> destination)
    {
        int n = destination.Length;
        fixed (float* pa = a)
        fixed (float* pb = b)
        fixed (float* d = destination)
        {
            var vt = Vector128.Create(t);
            int i = 0;
            for (; i <= n - 4; i += 4)
            {
                var x = Vector128.Load(pa + i);
                (x + (Vector128.Load(pb + i) - x) * vt).Store(d + i);
            }
            for (; i < n; i++) d[i] = pa[i] + (pb[i] - pa[i]) * t;
        }
    }
}
