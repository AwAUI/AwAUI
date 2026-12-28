using System;
using AwAUI.Graphics.Text;

namespace AwAUI.Text.OpenType;

/// <summary>
/// 一个字型在一组轴取值下的派生数据（归一化坐标与按需计算的缓存）。由 <see cref="OpenTypeFace.GetInstance"/> 创建并缓存；
/// 归一化坐标与步进、轮廓、度量、整形共用。惰性字段的并发计算结果相同，重复计算无害。
/// </summary>
internal sealed class VariationInstance
{
    public VariationInstance(in FontVariation variation, float[] coords)
    {
        Variation = variation;
        Coords = coords;
        bool isDefault = true;
        foreach (float c in coords) isDefault &= c == 0f;
        IsDefault = isDefault;
    }

    public FontVariation Variation { get; }
    /// <summary>归一化坐标（已应用 'avar'），按 'fvar' 轴顺序。</summary>
    public float[] Coords { get; }
    /// <summary>全部坐标为 0：与默认实例相同。</summary>
    public bool IsDefault { get; }

    public float[]? HvarScalars;
    public float[]? CffScalars;
    public float[]? GdefScalars;

    /// <summary>命中的 FeatureVariations 记录（装箱以便原子发布）。</summary>
    public System.Runtime.CompilerServices.StrongBox<Layout.FeatureVariationIndices>? FeatureVariations;

    /// <summary>应用 'MVAR' 后的度量（装箱以便原子发布）。</summary>
    public System.Runtime.CompilerServices.StrongBox<FontMetrics>? Metrics;

    /// <summary>没有 'HVAR' 时由 'gvar' 幻影点算出的前进量（惰性分配；0 表示尚未计算，否则为前进量 + 1）。</summary>
    public int[]? GvarAdvances;
}
