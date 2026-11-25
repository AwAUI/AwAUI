using System;
using System.Numerics;

namespace AwAUI;

/// <summary>2D 仿射矩阵的辅助方法。约定与 System.Numerics 一致：行向量右乘，p' = p · M。</summary>
public static class MatrixExtensions
{
    /// <summary>没有旋转与错切（只有缩放与平移）。</summary>
    public static bool IsScaleTranslate(this in Matrix3x2 m) => m.M12 == 0 && m.M21 == 0;

    /// <summary>
    /// 在 <paramref name="m"/> 之前施加平移，即 <c>CreateTranslation(dx, dy) * m</c>，但只有缩放与平移时把设备空间里的增量
    /// （<c>dx · M11</c>、<c>dy · M22</c>）在它与最近整数之差不超过浮点舍入误差时取为该整数。
    /// <para>
    /// 帧管线把对齐到设备像素的盒原点（逻辑坐标 k / 缩放，例如 1.5 倍下的 2/3）作为平移量录制，录制单元复用时又按「合成平移 +
    /// 单元内反向平移」组合；这些增量在实数上是整数，浮点乘积却可能差一两个 ulp，按不同的平移组合累加后设备坐标在末位上不同，
    /// 落在半像素 / 覆盖率舍入边界上的字形与边就会差一个像素或一级抗锯齿。增量取整后，整数平移的累加是精确的，同一局部坐标
    /// 无论经由哪种单元结构重放都得到逐位相同的设备坐标（与之配合，内容在局部坐标中录制，见 <c>TextLayout.Paint</c>）。
    /// 容差：绝对 1/4096 设备像素，或增量的 2^-21（大坐标下的若干 ulp）；真正的小数平移不受影响。
    /// </para>
    /// </summary>
    public static Matrix3x2 PreTranslate(this in Matrix3x2 m, float dx, float dy)
    {
        var r = Matrix3x2.CreateTranslation(dx, dy) * m;
        if (!m.IsScaleTranslate()) return r;
        float ix = dx * m.M11, iy = dy * m.M22;
        if (IsNearInteger(ix, out float sx)) r.M31 = m.M31 + sx;
        if (IsNearInteger(iy, out float sy)) r.M32 = m.M32 + sy;
        return r;
    }

    /// <summary>
    /// 设备空间里的值是否在浮点舍入误差内等于整数（容差与 <see cref="PreTranslate"/> 相同：绝对 1/4096，或值的 2^-21）。
    /// 满足时 <paramref name="rounded"/> 是该整数：这样的平移量经 <see cref="PreTranslate"/> 累加后与精确的整数平移逐位相同。
    /// </summary>
    public static bool IsNearInteger(float v, out float rounded)
    {
        rounded = MathF.Round(v);
        float tolerance = MathF.Max(1f / 4096, MathF.Abs(v) * (1f / (1 << 21)));
        return MathF.Abs(v - rounded) <= tolerance;
    }

    /// <summary>变换的平均缩放因子，用于把设备空间的容差换算到局部空间。</summary>
    public static float AverageScale(this in Matrix3x2 m)
    {
        float det = MathF.Abs(m.M11 * m.M22 - m.M12 * m.M21);
        return det > 0 ? MathF.Sqrt(det) : 0;
    }

    /// <summary>变换的最大缩放因子（奇异值的较大者）。</summary>
    public static float MaxScale(this in Matrix3x2 m)
    {
        float a = m.M11, b = m.M12, c = m.M21, d = m.M22;
        float s1 = a * a + b * b + c * c + d * d;
        float det = a * d - b * c;
        float disc = MathF.Sqrt(MathF.Max(0, s1 * s1 - 4 * det * det));
        return MathF.Sqrt((s1 + disc) * 0.5f);
    }

    public static Vector2 TransformVector(this in Matrix3x2 m, Vector2 v) =>
        new(v.X * m.M11 + v.Y * m.M21, v.X * m.M12 + v.Y * m.M22);
}
