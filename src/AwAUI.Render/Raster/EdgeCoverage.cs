using System;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>
/// <see cref="EdgeCompensation"/> 的覆盖度曲线 c' = c^e（软件后端与 GPU 后端路径掩码共用）。e = 1 表示不补偿。
/// <para>
/// 线性光混合总比 sRGB 编码值混合亮，所以深色画在浅色上要降低覆盖度（e &gt; 1），浅色画在深色上要提高（e &lt; 1）。
/// 只取到线性光参考值的一部分：完全匹配会让深色细线明显变细、变淡。没有附加对比度 S 曲线：它会让两端偏离参考值。
/// </para>
/// </summary>
internal static class EdgeCoverage
{
    public const float DarkOnLightExponent = 1.35f;
    public const float LightOnDarkExponent = 1f / DarkOnLightExponent;

    public static float Exponent(DrawFlags flags) =>
        (flags & DrawFlags.DarkOnLightEdges) != 0 ? DarkOnLightExponent
        : (flags & DrawFlags.LightOnDarkEdges) != 0 ? LightOnDarkExponent
        : 1f;

    public static float Map(float coverage, float exponent) =>
        coverage > 0f && coverage < 1f ? MathF.Pow(coverage, exponent) : coverage;

    public static void Apply(Span<float> coverage, float exponent)
    {
        for (int i = 0; i < coverage.Length; i++) coverage[i] = Map(coverage[i], exponent);
    }
}

/// <summary>先把覆盖度过一遍 <see cref="EdgeCoverage"/> 曲线，再交给内层接收者。实例复用，不分配。</summary>
internal sealed class EdgeCoverageSink : CoverageSink
{
    CoverageSink _inner = null!;
    float _exponent;

    public CoverageSink Reset(CoverageSink inner, float exponent)
    {
        if (exponent == 1f) return inner;
        _inner = inner;
        _exponent = exponent;
        return this;
    }

    public override void Row(int y, int x, Span<float> coverage)
    {
        EdgeCoverage.Apply(coverage, _exponent);
        _inner.Row(y, x, coverage);
    }

    public override void Run(int y, int x, int length, float coverage) =>
        _inner.Run(y, x, length, EdgeCoverage.Map(coverage, _exponent));
}
