using System;
using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>
/// <c>SetInitialBounds</c> 完成首次 <c>SetWindowPos</c> 后的收尾动作（#320）。
/// </summary>
internal enum Win32PostInitialBoundsAction
{
    /// <summary>窗口尺寸与非客户区已和目标显示器 DPI 一致，无需额外 <c>SetWindowPos</c>。</summary>
    None,

    /// <summary>
    /// 首次 <c>SetWindowPos</c> 已按实际 DPI 算好外框尺寸，但跨屏期间的 <c>WM_NCCALCSIZE</c> 运行在旧 DPI 下；
    /// 对带原生非客户区的窗口补发 <c>SWP_FRAMECHANGED</c> 以按新 DPI 重算客户区与标题栏/边框。
    /// </summary>
    RefreshNonClientFrame,

    /// <summary>
    /// 落点显示器的实际 DPI 与预估目标 DPI 不一致（例如显式坐标落在屏幕间隙或居中窗口跨屏），
    /// 需按实际 DPI 重新换算窗口外框尺寸并刷新非客户区。
    /// </summary>
    RecomputeSizeForActualDpi,
}

/// <summary>
/// Win32 初始窗口定位与 <c>WM_DPICHANGED</c> 协同的纯逻辑（#320）。
/// 放在 <c>Input/</c> 目录且仅依赖 <c>AwAUI.Platform</c>，可随 <c>AwAUI.Platform.UnitTests</c> 跨平台直接验证。
/// </summary>
internal static class Win32DpiBoundsLogic
{
    public const uint DefaultDpi = 96;

    /// <summary>将逻辑缩放倍率换算为 Win32 整数 DPI（不低于 96）。</summary>
    public static uint ScaleToDpi(double scale) =>
        scale > 0 && !double.IsNaN(scale) && !double.IsInfinity(scale)
            ? (uint)Math.Max(DefaultDpi, Math.Round(scale * DefaultDpi))
            : DefaultDpi;

    /// <summary>
    /// 在收到 <c>WM_DPICHANGED</c> 时，是否应直接应用系统给出的建议矩形（<c>lParam</c>）。
    /// 初始定位（<c>SetInitialBounds</c>）期间窗口外框已按目标显示器 DPI 预先换算，
    /// 若再应用系统基于旧 DPI→新 DPI 比例放大/缩小的建议矩形，会导致二次缩放（#320）；
    /// 正常运行期跨屏拖动或系统 DPI 变更则必须应用建议矩形。
    /// </summary>
    public static bool ShouldApplySuggestedRectOnDpiChanged(bool isApplyingInitialBounds) =>
        !isApplyingInitialBounds;

    /// <summary>
    /// 综合 <c>WM_DPICHANGED</c> 上报的 DPI 与 <c>GetWindowDpi</c> 查询结果，得出窗口当前实际 DPI。
    /// 优先采用消息携带的 DPI，避免无 <c>GetDpiForWindow</c> 的旧系统回退到系统 DPI 时覆盖跨屏结果。
    /// </summary>
    public static uint ResolveActualDpi(uint dpiFromMessage, uint queriedWindowDpi)
    {
        if (dpiFromMessage != 0) return dpiFromMessage;
        if (queriedWindowDpi != 0) return queriedWindowDpi;
        return DefaultDpi;
    }

    /// <summary>
    /// 判定首次 <c>SetWindowPos</c> 之后的收尾动作：
    /// 1) 实际 DPI 与预估目标 DPI 不一致 → 按实际 DPI 重算外框尺寸；
    /// 2) 实际 DPI 一致，但发生过跨屏 DPI 切换且窗口有非客户区 → 触发 <c>SWP_FRAMECHANGED</c> 重算非客户区；
    /// 3) 其余情况（未跨 DPI，或无边框窗口外框即客户区）→ 无需额外调用。
    /// </summary>
    public static Win32PostInitialBoundsAction DeterminePostInitialBoundsAction(
        uint targetDpi,
        uint actualDpi,
        bool dpiChangedDuringSetBounds,
        WindowDecorations decorations)
    {
        uint effectiveTarget = targetDpi != 0 ? targetDpi : DefaultDpi;
        uint effectiveActual = actualDpi != 0 ? actualDpi : DefaultDpi;
        if (effectiveActual != effectiveTarget)
            return Win32PostInitialBoundsAction.RecomputeSizeForActualDpi;
        if (dpiChangedDuringSetBounds && decorations != WindowDecorations.None)
            return Win32PostInitialBoundsAction.RefreshNonClientFrame;
        return Win32PostInitialBoundsAction.None;
    }
}
