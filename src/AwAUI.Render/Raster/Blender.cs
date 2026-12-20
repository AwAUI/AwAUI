using System;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>
/// 把预乘颜色按覆盖率与混合模式写入 8 位目标行。SrcOver 按 <see cref="Kernels.Active"/> 分派到三档内核
/// （标量 / Vector&lt;T&gt; / Vector128，输出逐字节一致）；其他混合模式只有标量实现。
/// </summary>
internal static class Blender
{
    const float ToFloat = 1 / 255f;

    public static bool IsSupported(BlendMode mode) => mode is >= BlendMode.SrcOver and <= BlendMode.Xor;

    /// <param name="dst">目标行中从第一个像素开始的字节（每像素 4 字节）。</param>
    public static void BlendRow(Span<byte> dst, bool bgra, ReadOnlySpan<Vector4> src, ReadOnlySpan<float> coverage, BlendMode mode)
    {
        if (mode == BlendMode.SrcOver && Kernels.TrySrcOver(dst, bgra, src, coverage)) return;
        int ir = bgra ? 2 : 0, ib = bgra ? 0 : 2;
        for (int i = 0; i < coverage.Length; i++)
        {
            float c = coverage[i];
            if (c <= 0) continue;
            int o = i * 4;
            var s = src[i];

            if (mode == BlendMode.SrcOver)
            {
                if (c >= 1f && s.W >= 1f)
                {
                    dst[o + ir] = ToByte(s.X); dst[o + 1] = ToByte(s.Y); dst[o + ib] = ToByte(s.Z); dst[o + 3] = 255;
                    continue;
                }
                s *= c;
                float kInv = ToFloat * (1 - s.W);
                dst[o + ir] = ToByte(s.X + dst[o + ir] * kInv);
                dst[o + 1] = ToByte(s.Y + dst[o + 1] * kInv);
                dst[o + ib] = ToByte(s.Z + dst[o + ib] * kInv);
                dst[o + 3] = ToByte(s.W + dst[o + 3] * kInv);
                continue;
            }

            var d = new Vector4(dst[o + ir], dst[o + 1], dst[o + ib], dst[o + 3]) * ToFloat;
            var result = Blend(s, d, mode);
            // 覆盖率在源与结果之间线性插值（等价于先按覆盖率裁剪再混合）
            if (c < 1f) result = Vector4.Lerp(d, result, c);
            dst[o + ir] = ToByte(result.X);
            dst[o + 1] = ToByte(result.Y);
            dst[o + ib] = ToByte(result.Z);
            dst[o + 3] = ToByte(result.W);
        }
    }

    /// <summary>单个预乘像素的混合（全部 Porter-Duff、可分离与非可分离模式；COLR v1 的 PaintComposite 也用它）。</summary>
    internal static Vector4 Blend(Vector4 s, Vector4 d, BlendMode mode)
    {
        switch (mode)
        {
            case BlendMode.Src: return s;
            case BlendMode.Clear: return Vector4.Zero;
            case BlendMode.DstIn: return d * s.W;
            case BlendMode.DstOut: return d * (1 - s.W);
            case BlendMode.Plus: return Vector4.Min(Vector4.One, s + d);
            case BlendMode.SrcOver: return s + d * (1 - s.W);
            case BlendMode.SrcIn: return s * d.W;
            case BlendMode.SrcOut: return s * (1 - d.W);
            case BlendMode.SrcAtop: return s * d.W + d * (1 - s.W);
            case BlendMode.DstOver: return d + s * (1 - d.W);
            case BlendMode.DstAtop: return d * s.W + s * (1 - d.W);
            case BlendMode.Xor: return s * (1 - d.W) + d * (1 - s.W);
        }

        float sa = s.W, da = d.W;
        float ao = sa + da - sa * da;
        if (mode is >= BlendMode.Hue and <= BlendMode.Luminosity)
        {
            // 非可分离混合（W3C Compositing 1）：B 同时作用于三个非预乘颜色通道，再按同一公式回到预乘输出。
            var cs = new Vector3(sa > 0 ? s.X / sa : 0, sa > 0 ? s.Y / sa : 0, sa > 0 ? s.Z / sa : 0);
            var cb = new Vector3(da > 0 ? d.X / da : 0, da > 0 ? d.Y / da : 0, da > 0 ? d.Z / da : 0);
            var b = NonSeparable(cs, cb, mode);
            return new Vector4(
                s.X * (1 - da) + d.X * (1 - sa) + sa * da * b.X,
                s.Y * (1 - da) + d.Y * (1 - sa) + sa * da * b.Y,
                s.Z * (1 - da) + d.Z * (1 - sa) + sa * da * b.Z,
                ao);
        }

        // 可分离混合（W3C Compositing 1）：co = cs(1-ab) + cb(1-as) + as·ab·B(Cs, Cb)
        return new Vector4(
            Channel(s.X, d.X, sa, da, mode),
            Channel(s.Y, d.Y, sa, da, mode),
            Channel(s.Z, d.Z, sa, da, mode),
            ao);
    }

    // ---------------------------------------------------------------- 非可分离混合（W3C Compositing 1 §4.3.2）

    static Vector3 NonSeparable(Vector3 cs, Vector3 cb, BlendMode mode) => mode switch
    {
        BlendMode.Hue => SetLuminosity(SetSaturation(cs, Saturation(cb)), Luminosity(cb)),
        BlendMode.Saturation => SetLuminosity(SetSaturation(cb, Saturation(cs)), Luminosity(cb)),
        BlendMode.Color => SetLuminosity(cs, Luminosity(cb)),
        BlendMode.Luminosity => SetLuminosity(cb, Luminosity(cs)),
        _ => cs,
    };

    static float Luminosity(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;

    static float Saturation(Vector3 c) => Max(c) - Min(c);

    static Vector3 SetLuminosity(Vector3 c, float l)
    {
        float d = l - Luminosity(c);
        return ClipColor(c + new Vector3(d));
    }

    static Vector3 ClipColor(Vector3 c)
    {
        float l = Luminosity(c);
        float n = Min(c), x = Max(c);
        if (n < 0)
        {
            float k = l / (l - n);
            c = new Vector3(l) + (c - new Vector3(l)) * k;
        }
        if (x > 1)
        {
            float k = (1 - l) / (x - l);
            c = new Vector3(l) + (c - new Vector3(l)) * k;
        }
        return c;
    }

    static Vector3 SetSaturation(Vector3 c, float s)
    {
        float n = Min(c), x = Max(c);
        if (!(x > n)) return Vector3.Zero;
        float k = s / (x - n);
        return new Vector3(
            c.X == n ? 0 : c.X == x ? s : (c.X - n) * k,
            c.Y == n ? 0 : c.Y == x ? s : (c.Y - n) * k,
            c.Z == n ? 0 : c.Z == x ? s : (c.Z - n) * k);
    }

    static float Min(Vector3 c) => MathF.Min(c.X, MathF.Min(c.Y, c.Z));
    static float Max(Vector3 c) => MathF.Max(c.X, MathF.Max(c.Y, c.Z));

    static float Channel(float cs, float cb, float sa, float da, BlendMode mode)
    {
        float Cs = sa > 0 ? cs / sa : 0, Cb = da > 0 ? cb / da : 0;
        float b = mode switch
        {
            BlendMode.Multiply => Cs * Cb,
            BlendMode.Screen => Cs + Cb - Cs * Cb,
            BlendMode.Overlay => HardLight(Cb, Cs),
            BlendMode.Darken => MathF.Min(Cs, Cb),
            BlendMode.Lighten => MathF.Max(Cs, Cb),
            BlendMode.ColorDodge => Cb <= 0 ? 0 : Cs >= 1 ? 1 : MathF.Min(1, Cb / (1 - Cs)),
            BlendMode.ColorBurn => Cb >= 1 ? 1 : Cs <= 0 ? 0 : 1 - MathF.Min(1, (1 - Cb) / Cs),
            BlendMode.HardLight => HardLight(Cs, Cb),
            BlendMode.SoftLight => SoftLight(Cs, Cb),
            BlendMode.Difference => MathF.Abs(Cs - Cb),
            BlendMode.Exclusion => Cs + Cb - 2 * Cs * Cb,
            _ => Cs, // 未知枚举值的防御分支；正常路径会先降级为 SrcOver
        };
        return cs * (1 - da) + cb * (1 - sa) + sa * da * b;
    }

    static float HardLight(float cs, float cb) =>
        cs <= 0.5f ? cb * 2 * cs : Screen(cb, 2 * cs - 1);

    static float Screen(float a, float b) => a + b - a * b;

    static float SoftLight(float cs, float cb)
    {
        if (cs <= 0.5f) return cb - (1 - 2 * cs) * cb * (1 - cb);
        float d = cb <= 0.25f ? ((16 * cb - 12) * cb + 4) * cb : MathF.Sqrt(cb);
        return cb + (2 * cs - 1) * (d - cb);
    }

    /// <summary>纯色（预乘）按覆盖率混合；不需要逐像素着色。</summary>
    public static void BlendSolidRow(Span<byte> dst, bool bgra, Vector4 color, ReadOnlySpan<float> coverage, BlendMode mode, Span<Vector4> scratch)
    {
        if (mode == BlendMode.SrcOver)
        {
            Kernels.SrcOverSolid(dst, bgra, color, coverage);
            return;
        }
        var src = scratch.Slice(0, coverage.Length);
        src.Fill(color);
        BlendRow(dst, bgra, src, coverage, mode);
    }

    static byte ToByte(float v) => ScalarKernels.ToByte(v);
}
