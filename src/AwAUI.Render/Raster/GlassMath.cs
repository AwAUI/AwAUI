using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>
/// 液态玻璃步（<see cref="GlassPass"/>）的参数布局与数学。软件后端的 <see cref="FilterExecutor"/> 与各 GPU 着色器的
/// <c>glassPass</c> 逐句实现同一套公式（运算顺序相同），两个后端只差浮点舍入。
/// <para>
/// 所有几何在玻璃形状的<b>局部坐标</b>中计算：设备像素中心 p 经逆变换得到局部点 u，求圆角矩形的有向距离 d 与外法线 n，
/// s = −d 是到边缘的向内距离。位移向量在局部坐标中为 n·位移·f(s / 弧面宽度)，再经变换的线性部分换回设备像素，
/// 因此缩放、旋转、斜切都精确支持。
/// </para>
/// </summary>
internal static class GlassMath
{
    // ---------------------------------------------------------------- 参数布局（float[Count]）

    /// <summary>设备 → 局部的逆变换：M11、M12、M21、M22、M31、M32（System.Numerics 行向量约定）。</summary>
    public const int InvM11 = 0, InvM12 = 1, InvM21 = 2, InvM22 = 3, InvM31 = 4, InvM32 = 5;

    /// <summary>形状矩形（局部坐标）left、top、right、bottom。</summary>
    public const int Left = 6, Top = 7, Right = 8, Bottom = 9;

    /// <summary>四角水平半径（左上、右上、右下、左下），从 <see cref="RadiusX"/> 起四个。</summary>
    public const int RadiusX = 10;

    /// <summary>四角垂直半径，从 <see cref="RadiusY"/> 起四个。</summary>
    public const int RadiusY = 14;

    /// <summary>折射：弧面宽度、位移、色散（局部坐标；位移为 0 表示不折射）。</summary>
    public const int Bezel = 18, Displacement = 19, Dispersion = 20;

    /// <summary>高光：强度（0 表示无高光）、带宽（局部坐标）、指向光源的单位向量（sin θ, −cos θ）。</summary>
    public const int SpecularIntensity = 21, SpecularWidth = 22, LightX = 23, LightY = 24;

    /// <summary>局部 → 设备的线性部分，用于把折射位移换回设备坐标；位移不使用变换的平移量。</summary>
    public const int ForwardM11 = 25, ForwardM12 = 26, ForwardM21 = 27, ForwardM22 = 28;

    /// <summary>读取范围（设备像素，整数）：输出像素最多从这么远处取样。</summary>
    public const int Reach = 29;

    public const int Count = 30;

    /// <summary>折射率（玻璃）。</summary>
    public const float Ior = 1.5f;

    /// <summary>1 / tan δ(0)：δ(0) 是掠射（入射角 90°）时的偏折角，tan δ(0) = √(n² − 1)。</summary>
    public const float InvTanDeltaMax = 0.894427191f; // 1 / √1.25

    /// <summary>
    /// 填写参数。<paramref name="ctm"/> 是局部 → 设备的变换（必须可逆）；返回 false 表示变换不可逆或形状为空。
    /// </summary>
    public static bool Fill(float[] p, in Matrix3x2 ctm, in RoundRect shape, RefractFilterOperation? refract, SpecularFilterOperation? specular)
    {
        if (!Matrix3x2.Invert(ctm, out var inv)) return false;
        if (!IsFinite(inv.M11) || !IsFinite(inv.M12) || !IsFinite(inv.M21) || !IsFinite(inv.M22) || !IsFinite(inv.M31) || !IsFinite(inv.M32)) return false;
        var r = shape.Rect;
        if (!(r.Width > 0) || !(r.Height > 0)) return false;
        Array.Clear(p, 0, Count);
        p[InvM11] = inv.M11; p[InvM12] = inv.M12; p[InvM21] = inv.M21; p[InvM22] = inv.M22; p[InvM31] = inv.M31; p[InvM32] = inv.M32;
        p[Left] = r.Left; p[Top] = r.Top; p[Right] = r.Right; p[Bottom] = r.Bottom;
        p[RadiusX] = Radius(shape.TopLeft.Width); p[RadiusX + 1] = Radius(shape.TopRight.Width);
        p[RadiusX + 2] = Radius(shape.BottomRight.Width); p[RadiusX + 3] = Radius(shape.BottomLeft.Width);
        p[RadiusY] = Radius(shape.TopLeft.Height); p[RadiusY + 1] = Radius(shape.TopRight.Height);
        p[RadiusY + 2] = Radius(shape.BottomRight.Height); p[RadiusY + 3] = Radius(shape.BottomLeft.Height);
        if (refract is { IsEffective: true })
        {
            p[Bezel] = refract.BezelWidth;
            p[Displacement] = refract.Displacement;
            p[Dispersion] = refract.Dispersion;
            p[ForwardM11] = ctm.M11; p[ForwardM12] = ctm.M12; p[ForwardM21] = ctm.M21; p[ForwardM22] = ctm.M22;
            p[Reach] = DeviceReach(refract, ctm);
        }
        if (specular is { IsEffective: true })
        {
            p[SpecularIntensity] = specular.Intensity;
            p[SpecularWidth] = specular.Width;
            var (sin, cos) = MathF.SinCos(specular.AngleDegrees * (MathF.PI / 180f));
            p[LightX] = sin;
            p[LightY] = -cos;
        }
        return true;
    }

    static float Radius(float v) => float.IsNaN(v) || v < 0 ? 0 : v;

    static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    /// <summary>折射在设备像素中的读取范围：最大局部位移 × 变换的最大奇异值，向上取整，加双线性采样的一个像素。</summary>
    public static int DeviceReach(RefractFilterOperation refract, in Matrix3x2 ctm)
    {
        if (!refract.IsEffective) return 0;
        float local = Math.Abs(refract.Displacement) * (1 + refract.Dispersion);
        float dev = local * MaxSingularValue(ctm);
        if (!(dev < 1 << 20)) return 1 << 20;
        return (int)MathF.Ceiling(dev) + 1;
    }

    /// <summary>2×2 线性部分的最大奇异值（谱范数）。</summary>
    public static float MaxSingularValue(in Matrix3x2 m)
    {
        double a = m.M11, b = m.M12, c = m.M21, d = m.M22;
        double t = a * a + b * b + c * c + d * d;
        double det = a * d - b * c;
        double disc = Math.Max(0, t * t - 4 * det * det);
        double s = Math.Sqrt(Math.Max(0, (t + Math.Sqrt(disc)) / 2));
        return double.IsNaN(s) ? 0 : (float)s;
    }

    // ---------------------------------------------------------------- 数学（与着色器逐句一致）

    /// <summary>
    /// 形状几何的预计算（每步一次，逐像素复用）：中心、半宽高、按半宽高钳制后的四角半径。
    /// 与着色器逐像素现算的值逐位相同（同样的浮点运算），只是省掉了重复的数组读取与运算。
    /// </summary>
    public readonly struct Shape
    {
        public readonly float Cx, Cy, Hx, Hy;
        readonly float _rx0, _rx1, _rx2, _rx3, _ry0, _ry1, _ry2, _ry3;

        public Shape(float[] p)
        {
            Cx = (p[Left] + p[Right]) * 0.5f;
            Cy = (p[Top] + p[Bottom]) * 0.5f;
            Hx = (p[Right] - p[Left]) * 0.5f;
            Hy = (p[Bottom] - p[Top]) * 0.5f;
            _rx0 = MathF.Min(p[RadiusX], Hx); _rx1 = MathF.Min(p[RadiusX + 1], Hx);
            _rx2 = MathF.Min(p[RadiusX + 2], Hx); _rx3 = MathF.Min(p[RadiusX + 3], Hx);
            _ry0 = MathF.Min(p[RadiusY], Hy); _ry1 = MathF.Min(p[RadiusY + 1], Hy);
            _ry2 = MathF.Min(p[RadiusY + 2], Hy); _ry3 = MathF.Min(p[RadiusY + 3], Hy);
        }

        public Vector4 RadiiX => new(_rx0, _rx1, _rx2, _rx3);
        public Vector4 RadiiY => new(_ry0, _ry1, _ry2, _ry3);

        /// <summary>
        /// 缩放 / 平移（含镜像）下可直接拷贝的保守内区。X 避开所有椭圆角区，X 和 Y 都避开效果带。
        /// 输入输出重叠区之外不使用这个快路径。
        /// </summary>
        public PixelRect FlatInterior(PixelRect overlap, float band, float sx, float sy, float tx, float ty)
        {
            float maxRadiusX = MathF.Max(MathF.Max(_rx0, _rx1), MathF.Max(_rx2, _rx3));
            var (left, right) = FlatAxis(overlap.X, overlap.Right, Cx, Hx, band, maxRadiusX, sx, tx);
            var (top, bottom) = FlatAxis(overlap.Y, overlap.Bottom, Cy, Hy, band, 0f, sy, ty);
            return left < right && top < bottom ? PixelRect.FromLTRB(left, top, right, bottom) : default;
        }

        static (int start, int end) FlatAxis(int min, int max, float centre, float halfSize, float band, float radius, float scale, float offset)
        {
            float innerHalf = halfSize - MathF.Max(band, radius);
            if (!(innerHalf > 0) || scale == 0) return default;
            double mid = ((double)centre - offset) / scale - 0.5;
            double half = innerHalf / Math.Abs((double)scale);
            // 留出一像素容差，并按逐像素的浮点运算检查端点；缩放可能为负，但变换在每轴仍单调。
            if (!double.IsFinite(mid) || !double.IsFinite(half)) return default;
            int start = (int)Math.Clamp(Math.Ceiling(mid - half) + 1, min, max);
            int end = (int)Math.Clamp(Math.Floor(mid + half), min, max);
            return start < end && IsFlat(start) && IsFlat(end - 1) ? (start, end) : default;

            bool IsFlat(int pixel)
            {
                float d = MathF.Abs(((pixel + 0.5f) * scale + offset) - centre);
                return d - halfSize <= -band && d <= halfSize - radius;
            }
        }

        /// <summary>象限的角半径（0 左上、1 右上、2 右下、3 左下）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Corner(bool left, bool top, out float rx, out float ry)
        {
            if (top) { if (left) { rx = _rx0; ry = _ry0; } else { rx = _rx1; ry = _ry1; } }
            else { if (left) { rx = _rx3; ry = _ry3; } else { rx = _rx2; ry = _ry2; } }
        }
    }

    /// <summary>
    /// 圆角矩形的向内距离 s（内部为正）与外法线 n（局部坐标，单位向量）。角区用椭圆距离的一阶近似
    /// d ≈ k(k − 1) / |∇|（k = |e / r|），圆角时精确；直边区为轴向距离。
    /// </summary>
    public static void Sdf(float[] p, float ux, float uy, out float s, out float nx, out float ny) =>
        Sdf(new Shape(p), ux, uy, out s, out nx, out ny);

    /// <inheritdoc cref="Sdf(float[], float, float, out float, out float, out float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Sdf(in Shape g, float ux, float uy, out float s, out float nx, out float ny)
    {
        float hx = g.Hx, hy = g.Hy;
        float wx = ux - g.Cx;
        float wy = uy - g.Cy;
        float ax = MathF.Abs(wx);
        float ay = MathF.Abs(wy);
        g.Corner(wx < 0f, wy < 0f, out float rx, out float ry);
        float ex = ax - (hx - rx);
        float ey = ay - (hy - ry);
        float d, nax, nay;
        if (ex > 0f && ey > 0f && rx > 0f && ry > 0f)
        {
            float kx = ex / rx;
            float ky = ey / ry;
            float k = MathF.Sqrt(kx * kx + ky * ky);
            float gx = ex / (rx * rx);
            float gy = ey / (ry * ry);
            float gl = MathF.Sqrt(gx * gx + gy * gy);
            d = (k - 1f) * k / gl;
            nax = gx / gl;
            nay = gy / gl;
        }
        else
        {
            float qx = ax - hx;
            float qy = ay - hy;
            if (qx > qy) { d = qx; nax = 1f; nay = 0f; }
            else { d = qy; nax = 0f; nay = 1f; }
        }
        nx = wx < 0f ? -nax : nax;
        ny = wy < 0f ? -nay : nay;
        s = -d;
    }

    /// <summary>
    /// 透镜剖面 f(x)，x ∈ [0, 1] 是到边缘的距离 / 弧面宽度：弧面高度 h(x) = (1 − (1 − x)⁴)^¼（超椭圆），
    /// 入射角 α = atan(h′)，折射角 β = asin(sin α / n)，偏折 δ = α − β，f = tan δ / tan δ(0)。f(0) = 1，f(1) = 0。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LensProfile(float x)
    {
        float a = 1f - x;
        float a2 = a * a;
        float a4 = a2 * a2;
        float a6 = a4 * a2;
        float b = 1f - a4;
        float b15 = b * MathF.Sqrt(b);
        float den = b15 + a6;
        if (!(den > 0f)) return 0f;
        float sinA = MathF.Sqrt(a6 / den);
        float cosA = MathF.Sqrt(b15 / den);
        float sinB = sinA * (1f / Ior);
        float cosB = MathF.Sqrt(1f - sinB * sinB);
        float sinD = sinA * cosB - cosA * sinB;
        float cosD = cosA * cosB + sinA * sinB;
        return sinD / cosD * InvTanDeltaMax;
    }

    /// <summary>
    /// 高光系数 ∈ [0, 1]：带内衰减 (1 − s / 宽度)² × 光照（迎光面 0.2 + 0.8·cos²，背光面 0.2 + 0.4·cos²）× 强度。
    /// </summary>
    public static float Specular(float[] p, float s, float nx, float ny, float lx, float ly) =>
        Specular(p[SpecularIntensity], p[SpecularWidth], s, nx, ny, lx, ly);

    /// <inheritdoc cref="Specular(float[], float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Specular(float intensity, float width, float s, float nx, float ny, float lx, float ly)
    {
        float t = 1f - MathF.Min(s / width, 1f);
        float band = t * t;
        float dt = nx * lx + ny * ly;
        float lit = dt > 0f ? 0.2f + 0.8f * dt * dt : 0.2f + 0.4f * dt * dt;
        return MathF.Min(intensity * band * lit, 1f);
    }
}
