using System;

namespace AwAUI.Platform;

/// <summary>窗口状态（design/04「窗口状态与几何」）。</summary>
public enum WindowState
{
    /// <summary>普通（还原）状态。</summary>
    Normal,

    /// <summary>最小化。</summary>
    Minimized,

    /// <summary>最大化。</summary>
    Maximized,

    /// <summary>全屏（独占或无边界的全屏；由平台能力决定）。</summary>
    FullScreen,
}

/// <summary>首次显示窗口时如何决定位置。</summary>
public enum WindowStartupLocation
{
    /// <summary>使用 <see cref="WindowOptions.Position"/>；未给位置时由平台决定。</summary>
    Manual,

    /// <summary>在主显示器工作区居中。</summary>
    CenterScreen,

    /// <summary>在所有者窗口的中心（没有所有者时等同 <see cref="CenterScreen"/>）。</summary>
    CenterOwner,
}

/// <summary>
/// 窗口按内容调整尺寸的策略（默认 <see cref="Manual"/>）。内容尺寸是根元素布局后的外边距盒尺寸；
/// 自动调整只作用于未禁用的轴，并受 <see cref="WindowOptions.MinWidth"/> / <see cref="WindowOptions.MinHeight"/> /
/// <see cref="WindowOptions.MaxWidth"/> / <see cref="WindowOptions.MaxHeight"/> 约束。用户开始交互式调整窗口尺寸后，
/// 该窗口停止自动跟随内容（与 WPF 的 SizeToContent 语义一致）；最大化、全屏或最小化不算用户调整。
/// </summary>
public enum SizeToContent
{
    /// <summary>不按内容调整。</summary>
    Manual,

    /// <summary>只按内容调整宽度，高度保持当前值。</summary>
    Width,

    /// <summary>只按内容调整高度，宽度保持当前值。</summary>
    Height,

    /// <summary>同时按内容调整宽高。</summary>
    WidthAndHeight,
}

/// <summary>
/// <see cref="SizeToContent"/> 的与平台无关的尺寸计算：把内容测量尺寸合并到当前窗口尺寸，再应用最小 / 最大约束。
/// UI 层与桌面后端共用这里，保证各平台对约束冲突、非有限测量值与单轴模式的解释一致。
/// </summary>
public static class SizeToContentResolver
{
    /// <summary>
    /// 计算自动调整后的客户区尺寸（逻辑像素）。<paramref name="measuredSize"/> 是内容的外边距盒尺寸；
    /// 非有限或负数的内容轴退回当前尺寸。约束按 CSS 的冲突顺序应用：先 max 后 min，因此 min 大于 max 时 min 胜出；
    /// NaN 与无穷的约束视为未设置。
    /// </summary>
    public static Size Resolve(
        SizeToContent mode,
        Size measuredSize,
        Size currentSize,
        double? minWidth = null,
        double? minHeight = null,
        double? maxWidth = null,
        double? maxHeight = null)
    {
        double width = UsesContentWidth(mode) ? measuredSize.Width : currentSize.Width;
        double height = UsesContentHeight(mode) ? measuredSize.Height : currentSize.Height;
        if (!IsUsable(width)) width = SanitizeCurrent(currentSize.Width);
        if (!IsUsable(height)) height = SanitizeCurrent(currentSize.Height);
        return new Size(
            (float)Clamp(width, minWidth, maxWidth),
            (float)Clamp(height, minHeight, maxHeight));
    }

    /// <summary>该模式是否按内容调整宽度。</summary>
    public static bool UsesContentWidth(SizeToContent mode) =>
        mode is SizeToContent.Width or SizeToContent.WidthAndHeight;

    /// <summary>该模式是否按内容调整高度。</summary>
    public static bool UsesContentHeight(SizeToContent mode) =>
        mode is SizeToContent.Height or SizeToContent.WidthAndHeight;

    /// <summary>应用一个轴上的最小 / 最大约束；结果不为 NaN 或无穷，最小值不小于 0。</summary>
    public static double Clamp(double value, double? min, double? max)
    {
        if (!IsUsable(value)) value = 0;
        double minimum = IsFinite(min) ? Math.Max(0, min!.Value) : 0;
        double maximum = IsFinite(max) ? Math.Max(0, max!.Value) : double.PositiveInfinity;
        // CSS 的 clamp 顺序：先 max 后 min；min 大于 max 时 min 胜出。
        return Math.Max(minimum, Math.Min(value, maximum));
    }

    static bool IsUsable(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0;

    static bool IsFinite(double? value) =>
        value is { } v && !double.IsNaN(v) && !double.IsInfinity(v);

    static double SanitizeCurrent(double value) => IsUsable(value) ? value : 0;
}
