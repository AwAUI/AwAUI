using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>为一行像素产生预乘颜色（RGBA，0..1，C# 15 封闭继承层次）。</summary>
internal closed class Shader
{
    /// <summary>所有像素颜色相同（可跳过逐像素求值）。</summary>
    public virtual bool IsConstant => false;

    public abstract void Shade(int x, int y, Span<Vector4> destination);

    /// <summary>非预乘 → 预乘（NaN 分量按 0，与 GPU 后端相同）。</summary>
    public static Vector4 Premultiply(Color c) => GradientLut.Premultiply(c);

    /// <summary>
    /// 按画刷创建着色器。<paramref name="deviceTransform"/> 为局部坐标到设备像素的完整变换。
    /// 渐变的查找表从 <paramref name="luts"/> 取（按色标内容缓存）；为 null 时每次重新构造。
    /// </summary>
    public static Shader Create(Brush? brush, Color solid, in Matrix3x2 deviceTransform, GradientLutCache? luts = null) =>
        brush switch
        {
            null => new SolidShader(Premultiply(solid)),
            SolidColorBrush s => new SolidShader(Premultiply(s.Color)),
            GradientBrush g => Matrix3x2.Invert(g.Transform * deviceTransform, out var inv)
                ? new GradientShader(g, inv, luts)
                : new SolidShader(GradientLut.Premultiply(g.StopsSpan[g.StopsSpan.Length - 1].Color)),
        };

    /// <summary>
    /// 在调用方持有的单实例槽位上就地准备着色器（避免逐命令分配 <see cref="GradientShader"/> / <see cref="SolidShader"/>）。
    /// 注意：使用穷尽 switch 表达式（而非无 default 的非 void switch 语句），以规避 Roslyn C# 15 preview 在 Release 优化下对 closed 类型 switch 语句尾部缺少指令的 IL 生成缺陷。
    /// </summary>
    public static Shader Prepare(Brush? brush, Color solid, in Matrix3x2 deviceTransform,
        SolidShader solidSlot, GradientShader gradientSlot, GradientLutCache? luts = null) =>
        brush switch
        {
            null => SetSolid(solidSlot, Premultiply(solid)),
            SolidColorBrush s => SetSolid(solidSlot, Premultiply(s.Color)),
            GradientBrush g => PrepareGradient(g, deviceTransform, solidSlot, gradientSlot, luts),
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static SolidShader SetSolid(SolidShader slot, Vector4 premultiplied)
    {
        slot.Set(premultiplied);
        return slot;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Shader PrepareGradient(GradientBrush g, in Matrix3x2 deviceTransform,
        SolidShader solidSlot, GradientShader gradientSlot, GradientLutCache? luts)
    {
        if (Matrix3x2.Invert(g.Transform * deviceTransform, out var inv))
        {
            gradientSlot.Reset(g, inv, luts);
            return gradientSlot;
        }
        var stops = g.StopsSpan;
        solidSlot.Set(GradientLut.Premultiply(stops[stops.Length - 1].Color));
        return solidSlot;
    }
}

internal sealed class SolidShader : Shader
{
    public SolidShader(Vector4 premultiplied) => Color = premultiplied;
    public Vector4 Color { get; private set; }
    public override bool IsConstant => true;
    public override void Shade(int x, int y, Span<Vector4> destination) => destination.Fill(Color);

    /// <summary>
    /// 改写颜色。纯色填充可以复用一个实例（<see cref="RasterContext"/> 持有一个）：着色器只在当前绘制命令内被读取，
    /// 颜色由 <c>FillSink.Reset</c> 复制一份，所以下一条命令改写它不会影响已经结束的命令。
    /// </summary>
    public void Set(Vector4 premultiplied) => Color = premultiplied;
}

internal sealed class GradientShader : Shader
{
    const int LutSize = GradientLut.Size;
    Vector4[] _lut = Array.Empty<Vector4>();
    Matrix3x2 _inverse;
    GradientBrush _brush = null!;
    SpreadMode _spread;

    // 线性渐变
    Vector2 _start;
    Vector2 _axis;
    float _invAxisLenSq;
    // 径向 / 锥形
    Vector2 _center;
    float _invRadius;
    float _startAngle;
    // 锥形：转数 → t 的仿射参数（见 ConicGradientBrush.SweepParameters）
    float _sweepBias, _sweepScale = 1;
    // 双点锥形（带焦点的径向渐变），见 TwoPointConical
    bool _conical;
    double _fx, _fy, _norm, _cdx, _cdy, _r0, _dr, _a;

    // 跨帧行颜色缓存的键（色标 + 形状 + 逆变换的模板）：同一画刷的每一行只组合 y / x / count
    StopsKey _rowStops;
    GradientShape _rowShape;
    bool _allStopsOpaque;

    public GradientShader() { }

    public GradientShader(GradientBrush brush, Matrix3x2 inverse, GradientLutCache? luts = null) =>
        Reset(brush, inverse, luts);

    public void Reset(GradientBrush brush, in Matrix3x2 inverse, GradientLutCache? luts = null)
    {
        _brush = brush;
        _inverse = inverse;
        _spread = brush.Spread;
        _conical = false;
        if (luts is not null)
        {
            _lut = luts.Get(brush, out _rowStops);
        }
        else
        {
            _lut = new Vector4[LutSize];
            GradientLut.Build(brush.Stops, _lut);
            _rowStops = new StopsKey(brush.Stops).Freeze();
        }
        _allStopsOpaque = brush.AllStopsOpaque;

        switch (brush)
        {
            case LinearGradientBrush lin:
                _start = lin.Start;
                _axis = (Vector2)lin.End - _start;
                float lenSq = _axis.LengthSquared();
                _invAxisLenSq = lenSq > 1e-12f ? 1 / lenSq : 0;
                _rowShape = GradientShape.Linear(_start.X, _start.Y, _axis.X, _axis.Y, _spread);
                break;
            case RadialGradientBrush { HasFocus: true } rad:
                _conical = true;
                ConicalParameters(rad, out _fx, out _fy, out _norm, out _cdx, out _cdy, out _r0, out _dr, out _a);
                _rowShape = GradientShape.Conical(_fx, _fy, _norm, _cdx, _cdy, _r0, _dr, _a, _spread);
                break;
            case RadialGradientBrush rad:
                _center = rad.Center;
                _invRadius = rad.Radius > 1e-6f ? 1 / rad.Radius : 0;
                _rowShape = GradientShape.Radial(_center.X, _center.Y, _invRadius, _spread);
                break;
            case ConicGradientBrush con:
                _center = con.Center;
                _startAngle = con.StartAngle;
                con.SweepParameters(out _sweepBias, out _sweepScale);
                _rowShape = GradientShape.Conic(_center.X, _center.Y, _startAngle, _sweepBias, _sweepScale, _spread);
                break;
        }
    }

    public void Clear()
    {
        _brush = null!;
        _lut = Array.Empty<Vector4>();
        _rowStops = default;
    }

    internal bool CanShadeLinearOpaque =>
        _allStopsOpaque && _brush is LinearGradientBrush && _spread == SpreadMode.Pad
        && Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian && Kernels.ForcedTier is null
        && _lut.Length >= LutSize + 1;

    /// <summary>
    /// 行 (y, x..x+count) 的缓存键。行颜色只取决于键里的内容：色标、形状、逆变换与像素坐标。
    /// </summary>
    internal GradientRowKey CreateRowKey(int y, int x, int count, bool bgra) =>
        new(_rowStops, _rowShape, _inverse, y, x, count, bgra);

    /// <summary>
    /// 双点锥形渐变的归一化参数（GPU 后端用同一组参数，见 <c>QuadPaint.TwoPointConical</c>）：以焦点为原点、长度除以
    /// <paramref name="norm"/>（结束圆半径、起始圆半径与圆心距中的最大者），使各量为 O(1)。
    /// cd = 两圆心之差，r0 = 起始圆半径，dr = 半径之差，a = cd·cd − dr²。
    /// </summary>
    internal static void ConicalParameters(RadialGradientBrush rad, out double fx, out double fy, out double norm,
        out double cdx, out double cdy, out double r0, out double dr, out double a)
    {
        fx = rad.FocalPoint.X;
        fy = rad.FocalPoint.Y;
        double dx = (double)rad.Center.X - fx, dy = (double)rad.Center.Y - fy;
        double r1 = rad.Radius, rf = rad.FocalRadius;
        norm = Math.Max(Math.Max(Math.Abs(r1), rf), Math.Sqrt(dx * dx + dy * dy));
        if (!(norm > 0) || double.IsInfinity(norm)) norm = 1;
        cdx = dx / norm;
        cdy = dy / norm;
        r0 = rf / norm;
        dr = (r1 - rf) / norm;
        a = cdx * cdx + cdy * cdy - dr * dr;
    }

    /// <summary>|a| 小于此值时按「焦点恰在结束圆上」的一次方程求解（归一化单位）；否则二次方程的一个根会因相消而失真。</summary>
    internal const double ConicalLinearEpsilon = 1e-5;

    /// <summary>
    /// 双点锥形渐变在（归一化、以焦点为原点的）点 (px, py) 处的参数 t：圆心 c(t) = t·cd、半径 r(t) = r0 + t·dr，
    /// 取 |p − c(t)| = r(t) 且 r(t) ≥ 0 的最大 t；不存在时返回 NaN（该像素不绘制）。
    /// </summary>
    internal static double TwoPointConical(double px, double py, double cdx, double cdy, double r0, double dr, double a)
    {
        double b = px * cdx + py * cdy + r0 * dr;
        double c = px * px + py * py - r0 * r0;
        if (Math.Abs(a) < ConicalLinearEpsilon)
        {
            // a ≈ 0：−2bt + c = 0
            if (b == 0) return double.NaN;
            double t = c / (2 * b);
            return r0 + t * dr >= 0 ? t : double.NaN;
        }
        double disc = b * b - a * c;
        if (disc < 0) return double.NaN;
        double sq = Math.Sqrt(disc);
        double t1 = (b + sq) / a, t2 = (b - sq) / a;
        double hi = Math.Max(t1, t2), lo = Math.Min(t1, t2);
        if (r0 + hi * dr >= 0) return hi;
        if (r0 + lo * dr >= 0) return lo;
        return double.NaN;
    }

    // 整行渐变参数 t 的复用缓冲（按线程）。Shade 是同步的、不会重入：同一线程上一次只服务一个着色器的一行，
    // 不同 RasterContext（不同线程）各用各的。逐命令新建的 GradientShader 因此不再各自分配一份行缓冲。
    [ThreadStatic] static float[]? _tScratch;

    /// <summary>
    /// 先求整行的渐变参数 t（线性与径向走 <see cref="Kernels"/> 的三档内核），再查表插值。
    /// 第 i 个像素的位置按 p0 + i·step 计算（而不是逐像素累加），各档逐元素运算相同，结果逐字节一致。
    /// t 为 NaN 的像素（双点锥形渐变中没有经过它的圆、或非有限的几何）输出透明。
    /// </summary>
    public override void Shade(int x, int y, Span<Vector4> destination)
    {
        int n = destination.Length;
        var scratch = _tScratch;
        if (scratch is null || scratch.Length < n) _tScratch = scratch = new float[Math.Max(n, 64)];
        var t = new Span<float>(scratch, 0, n);
        // 本行第 0 列像素中心；第 c 列为 p + c·step（c 为绝对列号）。按绝对列号求值使每个像素的结果与行从哪一列开始
        // （裁剪区、去掉零覆盖之后的起点）无关
        var p = Vector2.Transform(new Vector2(0.5f, y + 0.5f), _inverse);
        var step = new Vector2(_inverse.M11, _inverse.M12);
        bool pad = _spread == SpreadMode.Pad;
        switch (_brush)
        {
            case LinearGradientBrush:
            {
                float t0 = ((p.X - _start.X) * _axis.X + (p.Y - _start.Y) * _axis.Y) * _invAxisLenSq;
                float dt = (step.X * _axis.X + step.Y * _axis.Y) * _invAxisLenSq;
                Kernels.Ramp(t, t0, dt, pad, x);
                break;
            }
            case RadialGradientBrush when _conical:
            {
                double inv = 1 / _norm;
                for (int i = 0; i < n; i++)
                {
                    double px = ((double)p.X + (x + i) * (double)step.X - _fx) * inv;
                    double py = ((double)p.Y + (x + i) * (double)step.Y - _fy) * inv;
                    t[i] = (float)TwoPointConical(px, py, _cdx, _cdy, _r0, _dr, _a);
                }
                pad = false;
                break;
            }
            case RadialGradientBrush:
                if (_invRadius > 0) Kernels.RadialDistance(t, p.X - _center.X, p.Y - _center.Y, step.X, step.Y, _invRadius, pad, x);
                else t.Fill(1);
                break;
            case ConicGradientBrush:
                for (int i = 0; i < n; i++)
                {
                    float k = x + i;
                    float dx = p.X + k * step.X - _center.X;
                    float dy = p.Y + k * step.Y - _center.Y;
                    float a = MathF.Atan2(dy, dx) - _startAngle;
                    a %= 2 * MathF.PI;
                    if (a < 0) a += 2 * MathF.PI;
                    t[i] = (a / (2 * MathF.PI) - _sweepBias) * _sweepScale;
                }
                pad = false;
                break;
        }
        if (!pad)
            for (int i = 0; i < n; i++) t[i] = ApplySpread(t[i]);

        Sample(t, destination);
    }

    /// <summary>
    /// 融合快路径：不透明 Pad 线性渐变直接在寄存器内完成 Ramp → LUT 线性插值 → 8位打包写出，
    /// 省去整行 float[] 与 Vector4[] 中间缓冲的读写往返；算术顺序与 Ramp + Sample + TryPackOpaque 逐位一致。
    /// </summary>
    internal unsafe bool TryShadeAndPackLinearOpaque(int x, int y, Span<byte> dst, bool bgra)
    {
        if (!_allStopsOpaque || _brush is not LinearGradientBrush || _spread != SpreadMode.Pad)
            return false;
        if (!Vector128.IsHardwareAccelerated || !BitConverter.IsLittleEndian || Kernels.ForcedTier is not null)
            return false;

        var p = Vector2.Transform(new Vector2(0.5f, y + 0.5f), _inverse);
        var step = new Vector2(_inverse.M11, _inverse.M12);
        float t0 = ((p.X - _start.X) * _axis.X + (p.Y - _start.Y) * _axis.Y) * _invAxisLenSq;
        float dt = (step.X * _axis.X + step.Y * _axis.Y) * _invAxisLenSq;
        if (!float.IsFinite(t0) || !float.IsFinite(dt))
            return false;

        int n = dst.Length / 4;
        if (_lut.Length < LutSize + 1) return false;
        fixed (Vector4* lut = _lut)
        fixed (byte* pd = dst)
        {
            int i = 0;
            var vt0 = Vector128.Create(t0);
            var vdt = Vector128.Create(dt);
            var index = Vector128.Create(0f, 1f, 2f, 3f) + Vector128.Create((float)x);
            var stride = Vector128.Create(4f);
            var zero = Vector128<float>.Zero;
            var one = Vector128<float>.One;
            var scaleLut = Vector128.Create((float)(LutSize - 1));
            var c255 = Vector128.Create(255f);
            var cHalf = Vector128.Create(0.5f);
            var bgraMask = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static Vector128<uint> ConvByte(Vector128<float> v, Vector128<float> c255, Vector128<float> cHalf, Vector128<float> zero)
            {
                v = v * c255 + cHalf;
                v = Vector128.Min(Vector128.Max(v, zero), c255);
                return Vector128.ConvertToInt32(v).AsUInt32();
            }

            // lut[256] == lut[255] 哨兵槽：t 已钳制在 [0, 1] 内，0 <= k <= 255 恒成立，k == 255 时 frac == 0，循环内零分支！
            for (; i <= n - 4; i += 4, index += stride)
            {
                var t = Vector128.Min(Vector128.Max(vt0 + index * vdt, zero), one);
                var vf = t * scaleLut;
                var vk = Vector128.ConvertToInt32(vf);
                var vfrac = vf - Vector128.ConvertToSingle(vk);

                int k0 = vk.GetElement(0), k1 = vk.GetElement(1), k2 = vk.GetElement(2), k3 = vk.GetElement(3);
                var a0 = lut[k0].AsVector128();
                var a1 = lut[k1].AsVector128();
                var a2 = lut[k2].AsVector128();
                var a3 = lut[k3].AsVector128();
                var q0 = a0 + (lut[k0 + 1].AsVector128() - a0) * Vector128.Create(vfrac.GetElement(0));
                var q1 = a1 + (lut[k1 + 1].AsVector128() - a1) * Vector128.Create(vfrac.GetElement(1));
                var q2 = a2 + (lut[k2 + 1].AsVector128() - a2) * Vector128.Create(vfrac.GetElement(2));
                var q3 = a3 + (lut[k3 + 1].AsVector128() - a3) * Vector128.Create(vfrac.GetElement(3));

                var packed = Vector128.Narrow(
                    Vector128.Narrow(ConvByte(q0, c255, cHalf, zero), ConvByte(q1, c255, cHalf, zero)),
                    Vector128.Narrow(ConvByte(q2, c255, cHalf, zero), ConvByte(q3, c255, cHalf, zero)));
                if (bgra) packed = Vector128.Shuffle(packed, bgraMask);
                packed.Store(pd + i * 4);
            }
            for (; i < n; i++)
            {
                float tv = ScalarKernels.Clamp01(t0 + (float)(x + i) * dt);
                float f = tv * (LutSize - 1);
                int k = (int)f;
                Vector4 s = lut[k] + (lut[k + 1] - lut[k]) * (f - k);
                pd[i * 4] = ScalarKernels.ToByte(bgra ? s.Z : s.X);
                pd[i * 4 + 1] = ScalarKernels.ToByte(s.Y);
                pd[i * 4 + 2] = ScalarKernels.ToByte(bgra ? s.X : s.Z);
                pd[i * 4 + 3] = 255;
            }
        }
        return true;
    }

    unsafe void Sample(ReadOnlySpan<float> t, Span<Vector4> destination)
    {
        fixed (Vector4* lut = _lut)
        fixed (float* pt = t)
        fixed (Vector4* d = destination)
        {
            for (int i = 0; i < destination.Length; i++)
            {
                float f = pt[i] * (LutSize - 1);
                if (float.IsNaN(f))
                {
                    d[i] = default;
                    continue;
                }
                int k = (int)f;
                if (k >= LutSize - 1) d[i] = lut[LutSize - 1];
                else if (k < 0) d[i] = lut[0];
                else
                {
                    var a = lut[k];
                    d[i] = a + (lut[k + 1] - a) * (f - k);
                }
            }
        }
    }

    float ApplySpread(float t)
    {
        switch (_spread)
        {
            case SpreadMode.Repeat:
                return t - MathF.Floor(t);
            case SpreadMode.Reflect:
            {
                float m = t % 2f;
                if (m < 0) m += 2;
                return m > 1 ? 2 - m : m;
            }
            default:
                return t < 0 ? 0 : t > 1 ? 1 : t;
        }
    }
}

/// <summary>从位图读取预乘像素（用于图层合成）。</summary>
internal sealed class BitmapRowShader : Shader
{
    Bitmap _bitmap = null!;
    int _offsetX, _offsetY;

    public BitmapRowShader() { }

    public BitmapRowShader(Bitmap bitmap, int offsetX, int offsetY) =>
        Reset(bitmap, offsetX, offsetY);

    public void Reset(Bitmap bitmap, int offsetX, int offsetY)
    {
        _bitmap = bitmap;
        _offsetX = offsetX;
        _offsetY = offsetY;
    }

    public void Clear() => _bitmap = null!;

    public override unsafe void Shade(int x, int y, Span<Vector4> destination)
    {
        var row = _bitmap.GetRow(y - _offsetY);
        int start = (x - _offsetX) * 4;
        bool bgra = _bitmap.Format == PixelFormat.Bgra8888;
        const float k = 1 / 255f;
        int n = destination.Length;
        fixed (byte* pRow = row)
        fixed (Vector4* pDst = destination)
        {
            byte* p = pRow + start;
            for (int i = 0; i < n; i++, p += 4)
            {
                float r = p[0] * k, g = p[1] * k, b = p[2] * k, a = p[3] * k;
                pDst[i] = bgra ? new Vector4(b, g, r, a) : new Vector4(r, g, b, a);
            }
        }
    }
}
