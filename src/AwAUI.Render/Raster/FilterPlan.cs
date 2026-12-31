using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>颜色矩阵步：非预乘颜色 × 4×5 矩阵，钳制到 [0, 1] 后再预乘。</summary>
internal readonly record struct ColorMatrixPass(int Input, int Output, float[] Matrix);

/// <summary>k×k 方块平均降采样步（输出在 1/k 分辨率的坐标系中，块按绝对坐标对齐到 k 的倍数）。</summary>
internal readonly record struct DownsamplePass(int Input, int Output, int Scale);

/// <summary>水平方向高斯卷积步（半径 <see cref="Radius"/>，权重 exp(−t²/2σ²) 归一化）。</summary>
internal readonly record struct BlurXPass(int Input, int Output, float Sigma, int Radius);

/// <summary>垂直方向高斯卷积步。</summary>
internal readonly record struct BlurYPass(int Input, int Output, float Sigma, int Radius);

/// <summary>从 1/k 分辨率双线性放大回设备像素：纹素中心在 (i + 0.5)·k。</summary>
internal readonly record struct UpsamplePass(int Input, int Output, int Scale);

/// <summary>投影合成步：out = I + 颜色 × S.a(p − d) × (1 − I.a)，I 为 <see cref="Input"/>，S 为 <see cref="Input2"/>。</summary>
internal readonly record struct DropShadowPass(int Input, int Input2, int Output, Vector4 Color, int Dx, int Dy);

/// <summary>
/// 液态玻璃步（折射 + 边缘高光，见 <see cref="GlassMath"/>）：输出像素取自输入按形状距离场位移后的位置（双线性，钳制在输入范围内），
/// 再叠加高光。<see cref="Params"/> 按 <see cref="GlassMath"/> 的布局存放。
/// </summary>
internal readonly record struct GlassPass(int Input, int Output, float[] Params);

/// <summary>计划中的一张中间图像：设备像素（或 1/<see cref="Scale"/> 分辨率）坐标中的矩形。第 0 张是滤镜的输入。</summary>
internal readonly record struct FilterImage(PixelRect Rect, int Scale)
{
    public override string ToString() => nameof(FilterImage);
}

/// <summary>
/// 计划中的一步（零装箱自定义 C# 15 Union）：各变体通过重叠负载共享内存，只暴露对应步骤的强类型字段。
/// </summary>
[Union]
internal readonly struct FilterPass : IUnion
{
    [StructLayout(LayoutKind.Explicit)]
    struct Payload
    {
        [FieldOffset(0)] public int Scale;
        [FieldOffset(0)] public float Sigma;
        [FieldOffset(4)] public int Radius;
        [FieldOffset(0)] public Vector4 Color;
        [FieldOffset(16)] public int Input2;
        [FieldOffset(20)] public int Dx;
        [FieldOffset(24)] public int Dy;
    }

    const byte TagColorMatrix = 1;
    const byte TagDownsample = 2;
    const byte TagBlurX = 3;
    const byte TagBlurY = 4;
    const byte TagUpsample = 5;
    const byte TagDropShadow = 6;
    const byte TagGlass = 7;

    readonly float[]? _matrix;
    readonly Payload _payload;
    readonly int _input;
    readonly int _output;
    readonly byte _tag;

    public FilterPass(ColorMatrixPass pass)
    {
        _tag = TagColorMatrix;
        _input = pass.Input;
        _output = pass.Output;
        _matrix = pass.Matrix;
        _payload = default;
    }

    public FilterPass(DownsamplePass pass)
    {
        _tag = TagDownsample;
        _input = pass.Input;
        _output = pass.Output;
        _matrix = null;
        _payload = new Payload { Scale = pass.Scale };
    }

    public FilterPass(BlurXPass pass)
    {
        _tag = TagBlurX;
        _input = pass.Input;
        _output = pass.Output;
        _matrix = null;
        _payload = new Payload { Sigma = pass.Sigma, Radius = pass.Radius };
    }

    public FilterPass(BlurYPass pass)
    {
        _tag = TagBlurY;
        _input = pass.Input;
        _output = pass.Output;
        _matrix = null;
        _payload = new Payload { Sigma = pass.Sigma, Radius = pass.Radius };
    }

    public FilterPass(UpsamplePass pass)
    {
        _tag = TagUpsample;
        _input = pass.Input;
        _output = pass.Output;
        _matrix = null;
        _payload = new Payload { Scale = pass.Scale };
    }

    public FilterPass(DropShadowPass pass)
    {
        _tag = TagDropShadow;
        _input = pass.Input;
        _output = pass.Output;
        _matrix = null;
        _payload = new Payload { Color = pass.Color, Input2 = pass.Input2, Dx = pass.Dx, Dy = pass.Dy };
    }

    public FilterPass(GlassPass pass)
    {
        _tag = TagGlass;
        _input = pass.Input;
        _output = pass.Output;
        _matrix = pass.Params;
        _payload = default;
    }

    public int Input => _input;
    public int Output => _output;
    public bool HasValue => _tag != 0;

    public object? Value => _tag switch
    {
        TagColorMatrix => new ColorMatrixPass(_input, _output, _matrix!),
        TagDownsample => new DownsamplePass(_input, _output, _payload.Scale),
        TagBlurX => new BlurXPass(_input, _output, _payload.Sigma, _payload.Radius),
        TagBlurY => new BlurYPass(_input, _output, _payload.Sigma, _payload.Radius),
        TagUpsample => new UpsamplePass(_input, _output, _payload.Scale),
        TagDropShadow => new DropShadowPass(_input, _payload.Input2, _output, _payload.Color, _payload.Dx, _payload.Dy),
        TagGlass => new GlassPass(_input, _output, _matrix!),
        _ => null,
    };

    public bool TryGetValue(out ColorMatrixPass value)
    {
        if (_tag == TagColorMatrix) { value = new ColorMatrixPass(_input, _output, _matrix!); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out DownsamplePass value)
    {
        if (_tag == TagDownsample) { value = new DownsamplePass(_input, _output, _payload.Scale); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out BlurXPass value)
    {
        if (_tag == TagBlurX) { value = new BlurXPass(_input, _output, _payload.Sigma, _payload.Radius); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out BlurYPass value)
    {
        if (_tag == TagBlurY) { value = new BlurYPass(_input, _output, _payload.Sigma, _payload.Radius); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out UpsamplePass value)
    {
        if (_tag == TagUpsample) { value = new UpsamplePass(_input, _output, _payload.Scale); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out GlassPass value)
    {
        if (_tag == TagGlass) { value = new GlassPass(_input, _output, _matrix!); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out DropShadowPass value)
    {
        if (_tag == TagDropShadow) { value = new DropShadowPass(_input, _payload.Input2, _output, _payload.Color, _payload.Dx, _payload.Dy); return true; }
        value = default;
        return false;
    }
}

/// <summary>
/// 把 <see cref="Filter"/> 展开为两个后端共用的执行计划：每一步读一两张中间图像、写一张新图像，图像是设备像素中的矩形（范围外为透明黑），
/// 每一步的结果都按 8 位预乘颜色保存。两个后端执行同一份计划，因此只在浮点舍入上有差别。
/// <para>
/// <b>模糊</b>：σ（设备像素）不超过 <see cref="MaxDirectSigma"/> 时在全分辨率上做分离的高斯卷积；更大时先按绝对坐标对齐的 k×k 方块平均降采样
/// （k = ⌈σ / <see cref="MaxDirectSigma"/>⌉），在 1/k 分辨率上以 σ/k 卷积，再双线性放大——工作量与 σ 无关（近似：降采样与双线性放大各自
/// 增加少量模糊，没有补偿）。所有范围都按绝对坐标对齐、只与输入矩形和 <c>limit</c> 有关，与裁剪无关，局部重绘与整帧重绘的结果相同。
/// </para>
/// <para>
/// <b>上限</b>（恶意输入）：每条链最多 <see cref="MaxOperations"/> 个操作（其余忽略）；σ 钳制到 <see cref="MaxSigma"/> 设备像素；
/// 每张图像都与 <c>limit</c>（渲染目标按有限的距离外扩）求交，所以中间图像的面积有界。超出时通过 <c>degraded</c> 上报。
/// </para>
/// </summary>
internal static class FilterPlan
{
    /// <summary>直接卷积的最大 σ（设备像素）；更大的模糊先降采样。</summary>
    public const float MaxDirectSigma = 4f;

    /// <summary>σ 的上限（设备像素）。</summary>
    public const float MaxSigma = 1024f;

    /// <summary>一条滤镜链最多执行的操作数。</summary>
    public const int MaxOperations = 32;

    /// <summary>滤镜输入可以超出渲染目标的最大距离（设备像素）：目标之外的内容最多这么远仍参与模糊。</summary>
    public const int MaxOutsideReach = 256;

    /// <summary>
    /// 滤镜的设备外扩量（左、上、右、下，设备像素，向上取整）：与计划使用的半径一致（σ 按 <see cref="MaxSigma"/> 钳制，降采样的半径按 k 放大）。
    /// </summary>
    public static void DeviceOutset(Filter filter, in Matrix3x2 ctm, out int left, out int top, out int right, out int bottom)
    {
        left = top = right = bottom = 0;
        var ops = filter.Operations;
        int n = Math.Min(ops.Count, MaxOperations);
        for (int i = 0; i < n; i++)
        {
            switch (ops[i])
            {
                case ColorMatrixFilterOperation:
                    break;
                case BlurFilterOperation blur:
                {
                    DeviceSigma(blur.StdDeviationX, blur.StdDeviationY, ctm, out float sx, out float sy, out _);
                    int rx = Reach(sx), ry = Reach(sy);
                    left = Add(left, rx); right = Add(right, rx); top = Add(top, ry); bottom = Add(bottom, ry);
                    break;
                }
                case DropShadowFilterOperation shadow:
                {
                    DeviceSigma(shadow.StdDeviationX, shadow.StdDeviationY, ctm, out float sx, out float sy, out _);
                    int rx = Reach(sx), ry = Reach(sy);
                    ShadowOffset(shadow.OffsetX, shadow.OffsetY, ctm, out int dx, out int dy);
                    left = Add(left, Math.Max(0, rx - dx)); right = Add(right, Math.Max(0, rx + dx));
                    top = Add(top, Math.Max(0, ry - dy)); bottom = Add(bottom, Math.Max(0, ry + dy));
                    break;
                }
                case RefractFilterOperation refract:
                {
                    int reach = GlassMath.DeviceReach(refract, ctm);
                    left = Add(left, reach); right = Add(right, reach); top = Add(top, reach); bottom = Add(bottom, reach);
                    break;
                }
                case SpecularFilterOperation:
                    break;
            }
        }
    }

    static int Add(int a, int b) => (int)Math.Min((long)a + b, 1 << 24);

    /// <summary>模糊在设备像素中的影响半径（含降采样时放大的半径）。</summary>
    static int Reach(float sigma)
    {
        if (!(sigma > 0)) return 0;
        int k = DownsampleFactor(sigma);
        int r = (int)Math.Ceiling(3 * sigma / k);
        // 降采样的块对齐与双线性放大再各多一个低分辨率纹素
        return k == 1 ? r : (r + 2) * k;
    }

    static int DownsampleFactor(float sigma) => sigma <= MaxDirectSigma ? 1 : (int)Math.Min(256, Math.Ceiling(sigma / MaxDirectSigma));

    /// <summary>操作的设备标准差：局部标准差乘以变换在两个轴上的缩放（旋转下是近似）。</summary>
    static void DeviceSigma(float stdDevX, float stdDevY, in Matrix3x2 ctm, out float sx, out float sy, out bool clamped)
    {
        float kx = MathF.Sqrt(ctm.M11 * ctm.M11 + ctm.M12 * ctm.M12);
        float ky = MathF.Sqrt(ctm.M21 * ctm.M21 + ctm.M22 * ctm.M22);
        sx = stdDevX * kx;
        sy = stdDevY * ky;
        clamped = false;
        if (!(sx <= MaxSigma)) { sx = float.IsNaN(sx) ? 0 : MaxSigma; clamped = true; }
        if (!(sy <= MaxSigma)) { sy = float.IsNaN(sy) ? 0 : MaxSigma; clamped = true; }
    }

    /// <summary>投影偏移（局部向量经变换的线性部分，四舍五入到整设备像素）。</summary>
    static void ShadowOffset(float offsetX, float offsetY, in Matrix3x2 ctm, out int dx, out int dy)
    {
        float fx = offsetX * ctm.M11 + offsetY * ctm.M21;
        float fy = offsetX * ctm.M12 + offsetY * ctm.M22;
        dx = ClampInt(fx);
        dy = ClampInt(fy);
    }

    static int ClampInt(float v) => float.IsNaN(v) ? 0 : (int)Math.Max(-(1 << 24), Math.Min(1 << 24, Math.Round(v)));

    /// <summary>
    /// 滤镜链是否保证「全不透明（a == 1）输入在有效支撑内输出仍为 a == 1」：
    /// 满足时，不透明目标上的 <c>DrawBackdrop</c> 可用固定功能 <see cref="BlendMode.SrcOver"/> 替代 <see cref="BlendMode.Src"/>，
    /// 省去目标纹理拷贝（DstCopy）与渲染通道打断。
    /// </summary>
    public static bool PreservesOpaqueAlpha(Filter filter)
    {
        var ops = filter.Operations;
        int n = Math.Min(ops.Count, MaxOperations);
        for (int i = 0; i < n; i++)
        {
            switch (ops[i])
            {
                case BlurFilterOperation:
                case DropShadowFilterOperation:
                // 液态玻璃：位移采样钳制在输入范围内（不透明输入的双线性仍为 a = 1），高光只改 rgb
                case RefractFilterOperation:
                case SpecularFilterOperation:
                    break;
                case ColorMatrixFilterOperation cm:
                {
                    var m = cm.Matrix;
                    if (m.Count < 20) return false;
                    // alpha 行必须是 (0, 0, 0, 1, 0)，确保 a = 1 经矩阵后仍恒为 1
                    if (m[15] != 0f || m[16] != 0f || m[17] != 0f || m[18] != 1f || m[19] != 0f) return false;
                    break;
                }
                default:
                    return false;
            }
        }
        return true;
    }

    [ThreadStatic]
    static float[][]? s_matrixPool;

    static float[] RentMatrix(ref int poolIdx)
    {
        var pool = s_matrixPool ??= new float[MaxOperations][];
        int idx = poolIdx++;
        if (idx < pool.Length)
            return pool[idx] ??= new float[20];
        return new float[20];
    }

    [ThreadStatic]
    static float[][]? s_glassPool;

    static float[] RentGlass(ref int poolIdx)
    {
        var pool = s_glassPool ??= new float[MaxOperations][];
        int idx = poolIdx++;
        if (idx < pool.Length)
            return pool[idx] ??= new float[GlassMath.Count];
        return new float[GlassMath.Count];
    }

    static bool IsIdentityMatrix(IReadOnlyList<float> m)
    {
        if (m.Count < 20) return false;
        return m[0] == 1f && m[1] == 0f && m[2] == 0f && m[3] == 0f && m[4] == 0f
            && m[5] == 0f && m[6] == 1f && m[7] == 0f && m[8] == 0f && m[9] == 0f
            && m[10] == 0f && m[11] == 0f && m[12] == 1f && m[13] == 0f && m[14] == 0f
            && m[15] == 0f && m[16] == 0f && m[17] == 0f && m[18] == 1f && m[19] == 0f;
    }

    /// <summary>
    /// 若第二个颜色矩阵是各通道 ≥ 1 的纯对角缩放（如 <c>brightness(1.06)</c>）且偏移全 0，则对任意实数 x 有
    /// <c>clamp(s · clamp(x, 0, 1), 0, 1) ≡ clamp(s · x, 0, 1)</c>，可无损合并到前一个 <see cref="ColorMatrixPass"/>。
    /// </summary>
    static bool TryFuseScaleColorMatrix(float[] prev, IReadOnlyList<float> next)
    {
        if (next.Count < 20) return false;
        float sr = next[0], sg = next[6], sb = next[12], sa = next[18];
        if (!(sr >= 1f) || !(sg >= 1f) || !(sb >= 1f) || !(sa >= 1f)) return false;
        if (next[1] != 0f || next[2] != 0f || next[3] != 0f || next[4] != 0f
            || next[5] != 0f || next[7] != 0f || next[8] != 0f || next[9] != 0f
            || next[10] != 0f || next[11] != 0f || next[13] != 0f || next[14] != 0f
            || next[15] != 0f || next[16] != 0f || next[17] != 0f || next[19] != 0f)
            return false;
        for (int c = 0; c < 5; c++)
        {
            prev[c] *= sr;
            prev[5 + c] *= sg;
            prev[10 + c] *= sb;
            prev[15 + c] *= sa;
        }
        return true;
    }

    /// <summary>
    /// 生成计划。<paramref name="source"/> 是输入图像的设备矩形，<paramref name="limit"/> 限制所有图像的范围。
    /// 指定 <paramref name="outputDemand"/> 时反向裁剪各中间图像的矩形，只保留对最终输出区域有贡献的像素（结果逐像素相同）。
    /// 返回最终图像的下标（没有任何步骤时为 0）。若 <paramref name="pruneInput"/> 为真，也收紧第 0 张图的读取范围；
    /// 仅用于尚未捕获的背景，已绘制的滤镜图层必须保留原始纹理范围。
    /// <para>
    /// 液态玻璃操作（<see cref="RefractFilterOperation"/>、<see cref="SpecularFilterOperation"/>）的形状依次取操作自带的形状、
    /// <paramref name="contextShape"/>（局部坐标；背景滤镜为 DrawBackdrop 的形状），都没有时取输入图像的范围（逆变换回局部坐标的包围盒）。
    /// 紧邻且形状相同的折射与高光合并为一个 <see cref="GlassPass"/>。
    /// </para>
    /// </summary>
    public static int Build(Filter filter, in Matrix3x2 ctm, PixelRect source, PixelRect limit,
        List<FilterImage> images, List<FilterPass> passes, Action<string>? degraded, PixelRect? outputDemand = null,
        RoundRect? contextShape = null, bool pruneInput = false)
    {
        int glassPoolIdx = 0;
        images.Clear();
        passes.Clear();
        images.Add(new FilterImage(source, 1));
        int current = 0;
        int matrixPoolIdx = 0;
        var ops = filter.Operations;
        if (ops.Count > MaxOperations) degraded?.Invoke($"Filter chains longer than {MaxOperations} operations are truncated.");
        int n = Math.Min(ops.Count, MaxOperations);
        for (int i = 0; i < n; i++)
        {
            var op = ops[i];
            if (images[current].Rect.IsEmpty) break;
            switch (op)
            {
                case ColorMatrixFilterOperation cm:
                {
                    if (IsIdentityMatrix(cm.Matrix)) break;
                    if (passes.Count > 0 && passes[passes.Count - 1] is ColorMatrixPass prevCm
                        && prevCm.Output == current && TryFuseScaleColorMatrix(prevCm.Matrix, cm.Matrix))
                        break;
                    var m = RentMatrix(ref matrixPoolIdx);
                    Array.Clear(m, 0, 20);
                    for (int j = 0; j < 20 && j < cm.Matrix.Count; j++) m[j] = cm.Matrix[j];
                    int output = AddImage(images, images[current].Rect, 1);
                    passes.Add(new ColorMatrixPass(current, output, m));
                    current = output;
                    break;
                }
                case BlurFilterOperation blur:
                {
                    DeviceSigma(blur.StdDeviationX, blur.StdDeviationY, ctm, out float sx, out float sy, out bool clamped);
                    if (clamped) degraded?.Invoke($"Filter blur larger than {MaxSigma} device pixels was clamped.");
                    current = Blur(images, passes, current, sx, sy, limit);
                    break;
                }
                case DropShadowFilterOperation shadow:
                {
                    DeviceSigma(shadow.StdDeviationX, shadow.StdDeviationY, ctm, out float sx, out float sy, out bool clamped);
                    if (clamped) degraded?.Invoke($"Filter blur larger than {MaxSigma} device pixels was clamped.");
                    ShadowOffset(shadow.OffsetX, shadow.OffsetY, ctm, out int dx, out int dy);
                    int blurred = Blur(images, passes, current, sx, sy, limit);
                    var shifted = images[blurred].Rect;
                    shifted = new PixelRect(shifted.X + dx, shifted.Y + dy, shifted.Width, shifted.Height);
                    var outRect = images[current].Rect.Union(shifted).Intersect(limit);
                    var c = shadow.Color;
                    float a = Math.Max(0, Math.Min(1, c.A));
                    var color = new Vector4(Clamp01(c.R) * a, Clamp01(c.G) * a, Clamp01(c.B) * a, a);
                    int output = AddImage(images, outRect, 1);
                    passes.Add(new DropShadowPass(current, blurred, output, color, dx, dy));
                    current = output;
                    break;
                }
                case RefractFilterOperation:
                case SpecularFilterOperation:
                {
                    var refract = op as RefractFilterOperation;
                    var specular = op as SpecularFilterOperation;
                    var shape = GlassShape(op, contextShape, ctm, images[current].Rect);
                    // 折射之后紧跟同形状的高光：合并为一步
                    if (refract is not null && i + 1 < n && ops[i + 1] is SpecularFilterOperation next
                        && GlassShape(next, contextShape, ctm, images[current].Rect).Equals(shape))
                    {
                        specular = next;
                        i++;
                    }
                    if (refract is not { IsEffective: true } && specular is not { IsEffective: true }) break;
                    var prm = RentGlass(ref glassPoolIdx);
                    if (!GlassMath.Fill(prm, ctm, shape, refract, specular))
                    {
                        degraded?.Invoke("Liquid glass filter with a non-invertible transform or an empty shape was skipped.");
                        break;
                    }
                    int output = AddImage(images, images[current].Rect, 1);
                    passes.Add(new GlassPass(current, output, prm));
                    current = output;
                    break;
                }
            }
        }
        if (outputDemand is { } demandRect && passes.Count > 0)
            PruneToDemand(images, passes, current, demandRect, pruneInput);
        return current;
    }

    static void PruneToDemand(List<FilterImage> images, List<FilterPass> passes, int finalIndex, PixelRect demandRect, bool pruneInput)
    {
        int count = images.Count;
        Span<PixelRect> demand = count <= 256 ? stackalloc PixelRect[count] : new PixelRect[count];
        // 模块启用了 SkipLocalsInit：stackalloc 不清零，未清零时需求会并上栈上的残留值，中间图像得不到裁剪
        demand.Clear();
        demand[finalIndex] = images[finalIndex].Rect.Intersect(demandRect);
        for (int i = passes.Count - 1; i >= 0; i--)
        {
            var p = passes[i];
            var outNeed = demand[p.Output].Intersect(images[p.Output].Rect);
            demand[p.Output] = outNeed;
            if (outNeed.IsEmpty) continue;
            switch (p)
            {
                case ColorMatrixPass:
                    AccumulateDemand(demand, p.Input, outNeed);
                    break;
                case DownsamplePass d:
                    AccumulateDemand(demand, p.Input, PixelRect.FromLTRB(
                        outNeed.X * d.Scale, outNeed.Y * d.Scale, outNeed.Right * d.Scale, outNeed.Bottom * d.Scale));
                    break;
                case BlurXPass bx:
                    AccumulateDemand(demand, p.Input, PixelRect.FromLTRB(
                        outNeed.X - bx.Radius, outNeed.Y, outNeed.Right + bx.Radius, outNeed.Bottom));
                    break;
                case BlurYPass by:
                    AccumulateDemand(demand, p.Input, PixelRect.FromLTRB(
                        outNeed.X, outNeed.Y - by.Radius, outNeed.Right, outNeed.Bottom + by.Radius));
                    break;
                case UpsamplePass u:
                    AccumulateDemand(demand, p.Input, PixelRect.FromLTRB(
                        FloorDiv(outNeed.X, u.Scale) - 1, FloorDiv(outNeed.Y, u.Scale) - 1,
                        CeilDiv(outNeed.Right, u.Scale) + 1, CeilDiv(outNeed.Bottom, u.Scale) + 1));
                    break;
                case DropShadowPass ds:
                    AccumulateDemand(demand, p.Input, outNeed);
                    AccumulateDemand(demand, ds.Input2, new PixelRect(outNeed.X - ds.Dx, outNeed.Y - ds.Dy, outNeed.Width, outNeed.Height));
                    break;
                case GlassPass g:
                {
                    int reach = (int)g.Params[GlassMath.Reach];
                    AccumulateDemand(demand, p.Input, PixelRect.FromLTRB(
                        outNeed.X - reach, outNeed.Y - reach, outNeed.Right + reach, outNeed.Bottom + reach));
                    break;
                }
            }
        }
        for (int i = pruneInput ? 0 : 1; i < count; i++)
        {
            var shrunk = images[i].Rect.Intersect(demand[i]);
            // 最终输出为空时保留空矩形；中间图像仅在裁剪后非空时收紧，避免 DropShadow 偏移出视口时误触发空输入早退
            if (!shrunk.IsEmpty || i == finalIndex)
                images[i] = new FilterImage(shrunk, images[i].Scale);
        }
    }

    static void AccumulateDemand(Span<PixelRect> demand, int index, PixelRect req)
    {
        if (req.IsEmpty) return;
        demand[index] = demand[index].IsEmpty ? req : demand[index].Union(req);
    }

    static float Clamp01(float v) => float.IsNaN(v) ? 0 : v < 0 ? 0 : v > 1 ? 1 : v;

    /// <summary>液态玻璃操作的形状：操作自带 → 上下文 → 输入图像范围逆变换回局部坐标的包围盒。</summary>
    static RoundRect GlassShape(FilterOperation op, RoundRect? contextShape, in Matrix3x2 ctm, PixelRect input)
    {
        var own = op switch
        {
            RefractFilterOperation r => r.Shape,
            SpecularFilterOperation s => s.Shape,
            _ => null,
        };
        if (own is { } o) return o;
        if (contextShape is { } c) return c;
        if (!Matrix3x2.Invert(ctm, out var inv)) return default;
        var dev = Rect.FromLTRB(input.X, input.Y, input.Right, input.Bottom);
        return new RoundRect(dev.TransformBounds(inv), 0f);
    }

    static int AddImage(List<FilterImage> images, PixelRect rect, int scale)
    {
        images.Add(new FilterImage(rect, scale));
        return images.Count - 1;
    }

    /// <summary>分离的高斯模糊（必要时降采样）；σ 都不大于 0 时原样返回输入。</summary>
    static int Blur(List<FilterImage> images, List<FilterPass> passes, int input, float sx, float sy, PixelRect limit)
    {
        if (!(sx > 0) && !(sy > 0)) return input;
        int k = DownsampleFactor(Math.Max(sx, sy));
        var src = images[input].Rect;
        int cur = input;
        var lowLimit = k == 1 ? limit : PixelRect.FromLTRB(FloorDiv(limit.X, k), FloorDiv(limit.Y, k), CeilDiv(limit.Right, k), CeilDiv(limit.Bottom, k));
        if (k > 1)
        {
            var low = PixelRect.FromLTRB(FloorDiv(src.X, k), FloorDiv(src.Y, k), CeilDiv(src.Right, k), CeilDiv(src.Bottom, k));
            int output = AddImage(images, low, k);
            passes.Add(new DownsamplePass(cur, output, k));
            cur = output;
        }
        float lsx = sx / k, lsy = sy / k;
        if (lsx > 0)
        {
            int r = (int)Math.Ceiling(3 * lsx);
            var rect = images[cur].Rect;
            rect = PixelRect.FromLTRB(rect.X - r, rect.Y, rect.Right + r, rect.Bottom).Intersect(lowLimit);
            int output = AddImage(images, rect, k);
            passes.Add(new BlurXPass(cur, output, lsx, r));
            cur = output;
        }
        if (lsy > 0)
        {
            int r = (int)Math.Ceiling(3 * lsy);
            var rect = images[cur].Rect;
            rect = PixelRect.FromLTRB(rect.X, rect.Y - r, rect.Right, rect.Bottom + r).Intersect(lowLimit);
            int output = AddImage(images, rect, k);
            passes.Add(new BlurYPass(cur, output, lsy, r));
            cur = output;
        }
        if (k > 1)
        {
            var lr = images[cur].Rect;
            // 双线性放大的支撑比低分辨率范围多半个纹素：外扩 k 个设备像素
            var up = PixelRect.FromLTRB(lr.X * k - k, lr.Y * k - k, lr.Right * k + k, lr.Bottom * k + k).Intersect(limit);
            int output = AddImage(images, up, k);
            passes.Add(new UpsamplePass(cur, output, k));
            cur = output;
        }
        return cur;
    }

    internal static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);
    internal static int CeilDiv(int a, int b) => a >= 0 ? (a + b - 1) / b : -((-a) / b);

    /// <summary>高斯核权重总和（与 <see cref="Weights"/> 逐位一致，零数组分配，供 GPU 录制路径使用）。</summary>
    public static float WeightSum(float sigma, int radius)
    {
        float inv = 1 / (2 * sigma * sigma);
        float sum = 0;
        for (int t = radius; t >= 1; t--) sum += 2 * MathF.Exp(-t * t * inv);
        return sum + 1f;
    }

    /// <summary>高斯核权重（未归一化的 exp(−t²/2σ²)，t = 0..r）与它们的总和（两侧对称），两个后端按同一顺序求和。</summary>
    public static float[] Weights(float sigma, int radius, out float sum)
    {
        var w = new float[radius + 1];
        FillWeights(sigma, radius, w, out sum);
        return w;
    }

    /// <summary>零分配填充高斯核权重到调用方缓冲（长度至少为 <c>radius + 1</c>），求和顺序与 <see cref="Weights"/> 逐位一致。</summary>
    public static void FillWeights(float sigma, int radius, Span<float> w, out float sum)
    {
        float inv = 1 / (2 * sigma * sigma);
        sum = 0;
        for (int t = 0; t <= radius; t++)
            w[t] = MathF.Exp(-t * t * inv);
        // 先加外侧再加中心：与着色器的求和顺序一致
        for (int t = radius; t >= 1; t--) sum += 2 * w[t];
        sum += w[0];
    }
}
