using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace AwAUI.Render.Raster;

/// <summary>
/// 光栅器热循环的内核档位。四档输出逐字节一致，只有吞吐宽度不同。
/// </summary>
internal enum SimdTier
{
    /// <summary>标量基线：不使用任何向量类型，是其他各档的参考实现。</summary>
    Scalar,

    /// <summary><see cref="Vector{T}"/> 档。</summary>
    Vector,

    /// <summary><c>Vector128</c> 硬件内建（SSE / NEON / WASM SIMD，一次 4 像素）。</summary>
    Vector128,

    /// <summary><c>Vector256</c> 硬件内建（AVX2 / 256-bit SIMD，一次 8 像素）。</summary>
    Vector256,
}

/// <summary>选择内核档位。默认取当前运行时硬件加速的最高档；测试与基准可强制指定。</summary>
internal static partial class Kernels
{
    public const string AllowForcedSwitchName = "AwAUI.Render.AllowForcedSimdTier";

    /// <summary>
    /// 是否允许运行时通过 <see cref="ForcedTier"/> 强制切换档位。
    /// 在体积优先的 NativeAOT 构建中设为 <c>false</c> 时，ILLink / ILC 会把分派直接内联到目标架构的硬件内建档并裁剪其余档位代码。
    /// </summary>
    [FeatureSwitchDefinition(AllowForcedSwitchName)]
    internal static bool AllowForcedSimdTier { get; } =
        !AppContext.TryGetSwitch(AllowForcedSwitchName, out bool enabled) || enabled;

    static SimdTier? s_forced;
    static SimdTier s_active = Best;

    /// <summary>当前运行时与架构下硬件加速的最高档。</summary>
    public static SimdTier Best
    {
        get
        {
            if (!BitConverter.IsLittleEndian) return SimdTier.Scalar;
            if (Vector256.IsHardwareAccelerated) return SimdTier.Vector256;
            if (Vector128.IsHardwareAccelerated) return SimdTier.Vector128;
            if (Vector.IsHardwareAccelerated && Vector<float>.Count >= 4) return SimdTier.Vector;
            return SimdTier.Scalar;
        }
    }

    public static SimdTier? ForcedTier
    {
        get => s_forced;
        set
        {
            s_forced = value;
            s_active = value is { } tier ? Clamp(tier) : Best;
        }
    }

    public static SimdTier Active => AllowForcedSimdTier ? s_active : Best;

    static SimdTier Clamp(SimdTier tier) => BitConverter.IsLittleEndian ? tier : SimdTier.Scalar;
}
