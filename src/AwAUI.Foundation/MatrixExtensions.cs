using System;
using System.Numerics;

namespace AwAUI;

/// <summary>2D 仿射矩阵的辅助扩展（C# 15 扩展成员与扩展索引器）。约定与 System.Numerics 一致：行向量右乘，p' = p · M。</summary>
public static class MatrixExtensions
{
    extension(in Matrix3x2 m)
    {
        /// <summary>没有旋转与错切（只有缩放与平移）。</summary>
        public bool IsScaleTranslate() => m.M12 == 0 && m.M21 == 0;

        /// <summary>
        /// 在 <paramref name="m"/> 之前施加平移，即 <c>CreateTranslation(dx, dy) * m</c>，但只有缩放与平移时把设备空间里的增量
        /// （<c>dx · M11</c>、<c>dy · M22</c>）在它与最近整数之差不超过浮点舍入误差时取为该整数。
        /// </summary>
        public Matrix3x2 PreTranslate(float dx, float dy)
        {
            var r = Matrix3x2.CreateTranslation(dx, dy) * m;
            if (!m.IsScaleTranslate()) return r;
            float ix = dx * m.M11, iy = dy * m.M22;
            if (IsNearInteger(ix, out float sx)) r.M31 = m.M31 + sx;
            if (IsNearInteger(iy, out float sy)) r.M32 = m.M32 + sy;
            return r;
        }

        /// <summary>变换的平均缩放因子，用于把设备空间的容差换算到局部空间。</summary>
        public float AverageScale()
        {
            float det = MathF.Abs(m.M11 * m.M22 - m.M12 * m.M21);
            return det > 0 ? MathF.Sqrt(det) : 0;
        }

        /// <summary>变换的最大缩放因子（奇异值的较大者）。</summary>
        public float MaxScale()
        {
            float a = m.M11, b = m.M12, c = m.M21, d = m.M22;
            float s1 = a * a + b * b + c * c + d * d;
            float det = a * d - b * c;
            float disc = MathF.Sqrt(MathF.Max(0, s1 * s1 - 4 * det * det));
            return MathF.Sqrt((s1 + disc) * 0.5f);
        }

        public Vector2 TransformVector(Vector2 v) =>
            new(v.X * m.M11 + v.Y * m.M21, v.X * m.M12 + v.Y * m.M22);

#if NETSTANDARD2_0 || NETFRAMEWORK
        /// <summary>按行列下标读取矩阵元素（与 .NET 8+ 内建索引器语义一致）。</summary>
        public float this[int row, int col] => (row, col) switch
        {
            (0, 0) => m.M11,
            (0, 1) => m.M12,
            (1, 0) => m.M21,
            (1, 1) => m.M22,
            (2, 0) => m.M31,
            (2, 1) => m.M32,
            _ => throw new ArgumentOutOfRangeException(),
        };
#endif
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
}
