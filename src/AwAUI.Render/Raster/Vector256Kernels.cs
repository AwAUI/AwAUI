using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace AwAUI.Render.Raster;

/// <summary>
/// Vector256 硬件内建档内核（AVX2 / 256-bit SIMD）：每次迭代处理 8 个像素。
/// 每个元素的浮点运算顺序与 <see cref="ScalarKernels"/> / <see cref="Vector128Kernels"/> 完全相同，输出逐字节一致。
/// </summary>
internal static unsafe class Vector256Kernels
{
    const float ToFloat = ScalarKernels.ToFloat;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<float> Channel(Vector256<uint> u, int shift) =>
        Vector256.ConvertToSingle((Vector256.ShiftRightLogical(u, shift) & Vector256.Create(0xFFu)).AsInt32());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<uint> ToByte(Vector256<float> v)
    {
        v = v * Vector256.Create(255f) + Vector256.Create(0.5f);
        v = Vector256.Min(Vector256.Max(v, Vector256<float>.Zero), Vector256.Create(255f));
        return Vector256.ConvertToInt32(v).AsUInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<uint> Pack(Vector256<uint> c0, Vector256<uint> c1, Vector256<uint> c2, Vector256<uint> c3) =>
        c0 | Vector256.ShiftLeft(c1, 8) | Vector256.ShiftLeft(c2, 16) | Vector256.ShiftLeft(c3, 24);

    public static void FillPixels(Span<byte> row, uint pixel)
    {
        int n = row.Length / 4;
        fixed (byte* p = row)
        {
            uint* u = (uint*)p;
            var v = Vector256.Create(pixel);
            int i = 0;
            for (; i <= n - 16; i += 16)
            {
                v.Store(u + i);
                v.Store(u + i + 8);
            }
            for (; i <= n - 8; i += 8) v.Store(u + i);
            for (; i < n; i++) u[i] = pixel;
        }
    }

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
        int i = 0;
        if (n >= 8)
        {
            float rc = r * coverage, gc = g * coverage, bc = b * coverage, ac = a * coverage;
            float inv = 1f - ac;
            fixed (byte* pd = dst)
            {
                uint* pu = (uint*)pd;
                var vrc = Vector256.Create(rc);
                var vgc = Vector256.Create(gc);
                var vbc = Vector256.Create(bc);
                var vac = Vector256.Create(ac);
                var kInv = Vector256.Create(ToFloat * inv);
                for (; i <= n - 8; i += 8)
                {
                    var u = Vector256.Load(pu + i);
                    Pack(
                        ToByte(vrc + Channel(u, 0) * kInv),
                        ToByte(vgc + Channel(u, 8) * kInv),
                        ToByte(vbc + Channel(u, 16) * kInv),
                        ToByte(vac + Channel(u, 24) * kInv)).Store(pu + i);
                }
            }
        }
        if (i < n)
            Vector128Kernels.SrcOverSolidConst(dst.Slice(i * 4), bgra, color, coverage);
    }

    /// <summary>Long runs: same bytes as <see cref="SrcOverSolidConst"/>, see <see cref="Vector128Kernels.SrcOverSolidConstRun"/>.</summary>
    public static void SrcOverSolidConstRun(Span<byte> dst, bool bgra, Vector4 color, float coverage)
    {
        if (coverage <= 0f) return;
        float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
        if (coverage >= 1f && a >= 1f)
        {
            FillPixels(dst, ScalarKernels.Pack(ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(b), 255));
            return;
        }
        int i = SrcOverSolidConstLong(dst, r, g, b, a, coverage);
        if (i < dst.Length / 4)
            Vector128Kernels.SrcOverSolidConst(dst.Slice(i * 4), bgra, color, coverage);
    }

    // A uniform group of eight pixels has a uniform result; a later group with
    // that same input stores the cached output. Returns the pixels processed.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SrcOverSolidConstLong(Span<byte> dst, float r, float g, float b, float a, float coverage)
    {
        int n = dst.Length / 4;
        int i = 0;
        float rc = r * coverage, gc = g * coverage, bc = b * coverage, ac = a * coverage;
        float inv = 1f - ac;
        fixed (byte* pd = dst)
        {
            uint* pu = (uint*)pd;
            var vrc = Vector256.Create(rc);
            var vgc = Vector256.Create(gc);
            var vbc = Vector256.Create(bc);
            var vac = Vector256.Create(ac);
            var kInv = Vector256.Create(ToFloat * inv);
            bool cached = false;
            Vector256<uint> input = default, output = default;
            for (; i <= n - 8; i += 8)
            {
                var u = Vector256.Load(pu + i);
                if (cached && u == input)
                {
                    output.Store(pu + i);
                    continue;
                }
                var p = Pack(
                    ToByte(vrc + Channel(u, 0) * kInv),
                    ToByte(vgc + Channel(u, 8) * kInv),
                    ToByte(vbc + Channel(u, 16) * kInv),
                    ToByte(vac + Channel(u, 24) * kInv));
                p.Store(pu + i);
                var first = Vector256.Create(u.ToScalar());
                if (u == first)
                {
                    cached = true;
                    input = first;
                    output = p;
                }
            }
        }
        return i;
    }

    public static void SrcOverBitmapRow(Span<byte> destination, ReadOnlySpan<byte> source, float opacity)
    {
        int count = source.Length / 4;
        int i = 0;
        var coverage = Vector256.Create(opacity);
        var scale = Vector256.Create(ToFloat);
        var fullAlpha = Vector256.Create(0xFF000000u);
        fixed (byte* target = destination)
        fixed (byte* pixels = source)
        {
            var destinationPixels = (uint*)target;
            var sourcePixels = (uint*)pixels;
            for (; i <= count - 8; i += 8)
            {
                var src = Vector256.Load(sourcePixels + i);
                if (src == Vector256<uint>.Zero) continue;
                if (opacity == 1f && (src & fullAlpha) == fullAlpha)
                {
                    src.Store(destinationPixels + i);
                    continue;
                }
                var dst = Vector256.Load(destinationPixels + i);
                var alpha = Channel(src, 24) * scale * coverage;
                var kInv = scale * (Vector256<float>.One - alpha);
                var r = Channel(src, 0) * scale * coverage + Channel(dst, 0) * kInv;
                var g = Channel(src, 8) * scale * coverage + Channel(dst, 8) * kInv;
                var b = Channel(src, 16) * scale * coverage + Channel(dst, 16) * kInv;
                var a = alpha + Channel(dst, 24) * kInv;
                Pack(ToByte(r), ToByte(g), ToByte(b), ToByte(a)).Store(destinationPixels + i);
            }
        }
        if (i < count)
            Vector128Kernels.SrcOverBitmapRow(destination.Slice(i * 4), source.Slice(i * 4), opacity);
    }

    public static void SrcOverSolid(Span<byte> dst, bool bgra, Vector4 color, ReadOnlySpan<float> coverage)
    {
        int n = coverage.Length;
        float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
        bool opaque = a >= 1f;
        int i = 0;
        if (n >= 8)
        {
            fixed (byte* pd = dst)
            fixed (float* pc = coverage)
            {
                uint* pu = (uint*)pd;
                var vr = Vector256.Create(r);
                var vg = Vector256.Create(g);
                var vb = Vector256.Create(b);
                var va = Vector256.Create(a);
                var one = Vector256<float>.One;
                var zero = Vector256<float>.Zero;
                var k = Vector256.Create(ToFloat);
                var solid = Vector256.Create(opaque
                    ? ScalarKernels.Pack(ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(b), 255)
                    : 0u);
                for (; i <= n - 8; i += 8)
                {
                    var c = Vector256.Load(pc + i);
                    if (Vector256.LessThanOrEqualAll(c, zero)) continue;
                    if (opaque && Vector256.GreaterThanOrEqualAll(c, one))
                    {
                        solid.Store(pu + i);
                        continue;
                    }
                    var u = Vector256.Load(pu + i);
                    var kInv = k * (one - va * c);
                    var f0 = vr * c + Channel(u, 0) * kInv;
                    var f1 = vg * c + Channel(u, 8) * kInv;
                    var f2 = vb * c + Channel(u, 16) * kInv;
                    var f3 = va * c + Channel(u, 24) * kInv;
                    if (opaque)
                    {
                        var full = Vector256.GreaterThanOrEqual(c, one);
                        f0 = Vector256.ConditionalSelect(full, vr, f0);
                        f1 = Vector256.ConditionalSelect(full, vg, f1);
                        f2 = Vector256.ConditionalSelect(full, vb, f2);
                        f3 = Vector256.ConditionalSelect(full, va, f3);
                    }
                    var p = Pack(ToByte(f0), ToByte(f1), ToByte(f2), ToByte(f3));
                    var skip = Vector256.LessThanOrEqual(c, zero).AsUInt32();
                    Vector256.ConditionalSelect(skip, u, p).Store(pu + i);
                }
            }
        }
        if (i < n)
            Vector128Kernels.SrcOverSolid(dst.Slice(i * 4), bgra, color, coverage.Slice(i));
    }

    public static void SrcOverSolidA8(Span<byte> dst, bool bgra, Vector4 color, ReadOnlySpan<byte> coverage, float[] lut)
    {
        int n = coverage.Length;
        int i = 0;
        if (n >= 8)
        {
            float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
            bool opaque = a >= 1f;
            fixed (byte* pd = dst)
            fixed (byte* pc = coverage)
            {
                uint* pu = (uint*)pd;
                var vr = Vector256.Create(r);
                var vg = Vector256.Create(g);
                var vb = Vector256.Create(b);
                var va = Vector256.Create(a);
                var one = Vector256<float>.One;
                var zero = Vector256<float>.Zero;
                var k = Vector256.Create(ToFloat);
                var solid = Vector256.Create(opaque
                    ? ScalarKernels.Pack(ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(b), 255)
                    : 0u);
                for (; i <= n - 8; i += 8)
                {
                    ulong m = Unsafe.ReadUnaligned<ulong>(pc + i);
                    if (m == 0) continue;
                    if (opaque && m == 0xFFFFFFFF_FFFFFFFFul)
                    {
                        solid.Store(pu + i);
                        continue;
                    }
                    var c = Vector256.ConvertToSingle(Vector256.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(m).AsByte()).ToVector256Unsafe())) * k;
                    var u = Vector256.Load(pu + i);
                    var kInv = k * (one - va * c);
                    var f0 = vr * c + Channel(u, 0) * kInv;
                    var f1 = vg * c + Channel(u, 8) * kInv;
                    var f2 = vb * c + Channel(u, 16) * kInv;
                    var f3 = va * c + Channel(u, 24) * kInv;
                    if (opaque)
                    {
                        var full = Vector256.GreaterThanOrEqual(c, one);
                        f0 = Vector256.ConditionalSelect(full, vr, f0);
                        f1 = Vector256.ConditionalSelect(full, vg, f1);
                        f2 = Vector256.ConditionalSelect(full, vb, f2);
                        f3 = Vector256.ConditionalSelect(full, va, f3);
                    }
                    var p = Pack(ToByte(f0), ToByte(f1), ToByte(f2), ToByte(f3));
                    var skip = Vector256.LessThanOrEqual(c, zero).AsUInt32();
                    Vector256.ConditionalSelect(skip, u, p).Store(pu + i);
                }
            }
        }
        if (i < n)
            Vector128Kernels.SrcOverSolidA8(dst.Slice(i * 4), bgra, color, coverage.Slice(i), lut);
    }

    public static void SrcOver(Span<byte> dst, bool bgra, ReadOnlySpan<Vector4> src, ReadOnlySpan<float> coverage)
    {
        int n = coverage.Length;
        int i = 0;
        if (n >= 8)
        {
            fixed (byte* pd = dst)
            fixed (float* pc = coverage)
            fixed (Vector4* ps = src)
            {
                uint* pu = (uint*)pd;
                var one = Vector256<float>.One;
                var zero = Vector256<float>.Zero;
                var k = Vector256.Create(ToFloat);
                for (; i <= n - 8; i += 8)
                {
                    var c = Vector256.Load(pc + i);
                    if (Vector256.LessThanOrEqualAll(c, zero)) continue;
                    var s = ps + i;
                    var sx = Vector256.Create(s[0].X, s[1].X, s[2].X, s[3].X, s[4].X, s[5].X, s[6].X, s[7].X);
                    var sg = Vector256.Create(s[0].Y, s[1].Y, s[2].Y, s[3].Y, s[4].Y, s[5].Y, s[6].Y, s[7].Y);
                    var sz = Vector256.Create(s[0].Z, s[1].Z, s[2].Z, s[3].Z, s[4].Z, s[5].Z, s[6].Z, s[7].Z);
                    var sa = Vector256.Create(s[0].W, s[1].W, s[2].W, s[3].W, s[4].W, s[5].W, s[6].W, s[7].W);
                    var sr = bgra ? sz : sx;
                    var sb = bgra ? sx : sz;
                    if (Vector256.GreaterThanOrEqualAll(c, one) && Vector256.GreaterThanOrEqualAll(sa, one))
                    {
                        Pack(ToByte(sr), ToByte(sg), ToByte(sb), Vector256.Create(255u)).Store(pu + i);
                        continue;
                    }
                    var u = Vector256.Load(pu + i);
                    var kInv = k * (one - sa * c);
                    var full = Vector256.GreaterThanOrEqual(c, one) & Vector256.GreaterThanOrEqual(sa, one);
                    var f0 = Vector256.ConditionalSelect(full, sr, sr * c + Channel(u, 0) * kInv);
                    var f1 = Vector256.ConditionalSelect(full, sg, sg * c + Channel(u, 8) * kInv);
                    var f2 = Vector256.ConditionalSelect(full, sb, sb * c + Channel(u, 16) * kInv);
                    var f3 = Vector256.ConditionalSelect(full, sa, sa * c + Channel(u, 24) * kInv);
                    var p = Pack(ToByte(f0), ToByte(f1), ToByte(f2), ToByte(f3));
                    var skip = Vector256.LessThanOrEqual(c, zero).AsUInt32();
                    Vector256.ConditionalSelect(skip, u, p).Store(pu + i);
                }
            }
        }
        if (i < n)
            Vector128Kernels.SrcOver(dst.Slice(i * 4), bgra, src.Slice(i), coverage.Slice(i));
    }

    public static bool TryPackOpaque(Span<byte> dst, bool bgra, ReadOnlySpan<Vector4> src)
    {
        int n = src.Length;
        int i = 0;
        if (n >= 8)
        {
            fixed (byte* pd = dst)
            fixed (Vector4* ps = src)
            {
                uint* pu = (uint*)pd;
                var one = Vector256<float>.One;
                for (; i <= n - 8; i += 8)
                {
                    var s = ps + i;
                    var sa = Vector256.Create(s[0].W, s[1].W, s[2].W, s[3].W, s[4].W, s[5].W, s[6].W, s[7].W);
                    if (!Vector256.GreaterThanOrEqualAll(sa, one)) return false;
                    var sx = Vector256.Create(s[0].X, s[1].X, s[2].X, s[3].X, s[4].X, s[5].X, s[6].X, s[7].X);
                    var sg = Vector256.Create(s[0].Y, s[1].Y, s[2].Y, s[3].Y, s[4].Y, s[5].Y, s[6].Y, s[7].Y);
                    var sz = Vector256.Create(s[0].Z, s[1].Z, s[2].Z, s[3].Z, s[4].Z, s[5].Z, s[6].Z, s[7].Z);
                    Pack(ToByte(bgra ? sz : sx), ToByte(sg), ToByte(bgra ? sx : sz), Vector256.Create(255u)).Store(pu + i);
                }
            }
        }
        return i == n || Vector128Kernels.TryPackOpaque(dst.Slice(i * 4), bgra, src.Slice(i));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<float> Coverage(Vector256<float> v, bool nonZero, bool antiAlias)
    {
        var one = Vector256<float>.One;
        var half = Vector256.Create(0.5f);
        v = Vector256.Abs(v);
        if (nonZero) v = Vector256.Min(v, one);
        else
        {
            var two = Vector256.Create(2f);
            v -= Vector256.Floor(v * half) * two;
            v = Vector256.ConditionalSelect(Vector256.GreaterThan(v, one), two - v, v);
        }
        if (!antiAlias) return Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(v, half), one, Vector256<float>.Zero);
        return Vector256.ConditionalSelect(Vector256.LessThan(v, Vector256.Create(1f / 512f)), Vector256<float>.Zero, v);
    }

    public static bool AccumulateCoverage(ReadOnlySpan<float> cells, ref float acc, Span<float> row, bool nonZero, bool antiAlias)
    {
        float a = acc;
        int n = row.Length;
        fixed (float* pc = cells)
        fixed (float* pr = row)
        {
            int i = 0;
            var anyMask = Vector256<float>.Zero;
            var flat = Coverage(Vector256.Create(a), nonZero, antiAlias);
            for (; i <= n - 8; i += 8)
            {
                var cell = Vector256.Load(pc + i);
                if (cell == Vector256<float>.Zero)
                {
                    flat.Store(pr + i);
                    anyMask |= flat;
                    continue;
                }
                float a0 = a + pc[i];
                float a1 = a0 + pc[i + 1];
                float a2 = a1 + pc[i + 2];
                float a3 = a2 + pc[i + 3];
                float a4 = a3 + pc[i + 4];
                float a5 = a4 + pc[i + 5];
                float a6 = a5 + pc[i + 6];
                a = a6 + pc[i + 7];
                var v = Coverage(Vector256.Create(a0, a1, a2, a3, a4, a5, a6, a), nonZero, antiAlias);
                anyMask |= v;
                v.Store(pr + i);
                flat = Coverage(Vector256.Create(a), nonZero, antiAlias);
            }
            bool any = anyMask.AsUInt32() != Vector256<uint>.Zero;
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
    static Vector256<float> Clamp01(Vector256<float> t) => Vector256.Min(Vector256.Max(t, Vector256<float>.Zero), Vector256<float>.One);

    public static void Ramp(Span<float> destination, float t0, float dt, bool clamp, int first)
    {
        int n = destination.Length;
        fixed (float* d = destination)
        {
            int i = 0;
            var vt0 = Vector256.Create(t0);
            var vdt = Vector256.Create(dt);
            var offsets = Vector256.Create(0f, 1f, 2f, 3f, 4f, 5f, 6f, 7f);
            for (; i <= n - 8; i += 8)
            {
                var index = Vector256.Create((float)(first + i)) + offsets;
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
            var vx = Vector256.Create(dx0);
            var vy = Vector256.Create(dy0);
            var vsx = Vector256.Create(sx);
            var vsy = Vector256.Create(sy);
            var vr = Vector256.Create(invRadius);
            var offsets = Vector256.Create(0f, 1f, 2f, 3f, 4f, 5f, 6f, 7f);
            for (; i <= n - 8; i += 8)
            {
                var index = Vector256.Create((float)(first + i)) + offsets;
                var dx = vx + index * vsx;
                var dy = vy + index * vsy;
                var t = Vector256.Sqrt(dx * dx + dy * dy) * vr;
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
            var f = Vector256.Create(factor);
            int i = 0;
            for (; i <= n - 8; i += 8) (Vector256.Load(s + i) * f).Store(d + i);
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
            for (; i <= n - 8; i += 8) (Vector256.Load(v + i) * Vector256.Load(f + i)).Store(v + i);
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
            var one = Vector256<float>.One;
            for (; i <= n - 8; i += 8) (Vector256.Load(v + i) * (one - Vector256.Load(f + i))).Store(v + i);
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
            var vt = Vector256.Create(t);
            int i = 0;
            for (; i <= n - 8; i += 8)
            {
                var x = Vector256.Load(pa + i);
                (x + (Vector256.Load(pb + i) - x) * vt).Store(d + i);
            }
            for (; i < n; i++) d[i] = pa[i] + (pb[i] - pa[i]) * t;
        }
    }
}
