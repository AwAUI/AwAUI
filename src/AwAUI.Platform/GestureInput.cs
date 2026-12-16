using System;

namespace AwAUI.Platform;

/// <summary>平台原生触控板 / 间接输入手势的种类（design/21、B9）。</summary>
public enum RawGestureKind : byte
{
    /// <summary>双指捏合缩放（macOS <c>magnifyWithEvent:</c>、Wayland <c>pinch</c>、Browser <c>ctrl+wheel</c> / Safari gesture、iPadOS）。</summary>
    Pinch,

    /// <summary>双指旋转（macOS <c>rotateWithEvent:</c>、Wayland <c>pinch</c> 旋转分量、Safari gesture、iPadOS）。</summary>
    Rotate,

    /// <summary>多指轻扫导航（macOS <c>swipeWithEvent:</c>、Wayland <c>swipe</c>）。</summary>
    Swipe,

    /// <summary>双指轻点智能缩放（macOS <c>smartMagnifyWithEvent:</c>）。</summary>
    SmartMagnify,
}

/// <summary>平台原生手势的阶段。</summary>
public enum RawGesturePhase : byte
{
    /// <summary>无阶段 / 离散触发（如 <see cref="RawGestureKind.SmartMagnify"/> 或 macOS <c>swipeWithEvent:</c>）。</summary>
    None,

    Began,
    Changed,
    Ended,
    Cancelled,
}

/// <summary>
/// 平台原生识别的高级触控板手势事件（与多点触摸屏的 <see cref="RawPointerEvent"/> 并列）。
/// <para>
/// 坐标与方向约定：
/// <list type="bullet">
/// <item><see cref="Position"/>：手势发生时的光标 / 焦点客户区逻辑坐标（左上原点）。</item>
/// <item><see cref="Scale"/> / <see cref="DeltaScale"/>：捏合缩放的累计倍率（开始时为 1.0，正有限值）与本次事件增量。</item>
/// <item><see cref="RotationDegrees"/> / <see cref="DeltaRotationDegrees"/>：旋转角度（度，<b>顺时针为正</b>，与 <c>RotateEvent</c> 一致）。</item>
/// <item><see cref="DeltaX"/> / <see cref="DeltaY"/>：轻扫方向/累计位移（逻辑像素或归一方向；<b>向右为正 X，向下为正 Y</b>）。</item>
/// </list>
/// </para>
/// </summary>
public readonly struct RawGestureEvent
{
    public const float MinScale = 0.001f;
    public const float MaxScale = 1000f;
    public const float MaxMagnitude = 10_000_000f;

    RawGestureEvent(
        RawGestureKind kind,
        RawGesturePhase phase,
        Point position,
        float scale,
        float deltaScale,
        float rotationDegrees,
        float deltaRotationDegrees,
        float deltaX,
        float deltaY,
        byte fingerCount,
        KeyModifiers modifiers,
        TimeSpan timestamp)
    {
        Kind = kind;
        Phase = phase;
        Position = new Point(SanitizeFinite(position.X), SanitizeFinite(position.Y));
        Scale = SanitizeScale(scale);
        DeltaScale = SanitizeFinite(deltaScale);
        RotationDegrees = SanitizeFinite(rotationDegrees);
        DeltaRotationDegrees = SanitizeFinite(deltaRotationDegrees);
        DeltaX = SanitizeFinite(deltaX);
        DeltaY = SanitizeFinite(deltaY);
        FingerCount = fingerCount;
        Modifiers = modifiers;
        Timestamp = timestamp;
    }

    public RawGestureKind Kind { get; }
    public RawGesturePhase Phase { get; }

    /// <summary>光标 / 焦点在客户区中的位置（逻辑像素，左上原点）。</summary>
    public Point Position { get; }

    /// <summary>捏合累计缩放比（相对手势开始时的 1.0）；非捏合事件为 1.0。</summary>
    public float Scale { get; }

    /// <summary>本次事件带来的缩放比增量。</summary>
    public float DeltaScale { get; }

    /// <summary>旋转累计角度（度，顺时针为正）。</summary>
    public float RotationDegrees { get; }

    /// <summary>本次事件带来的旋转角度增量（度，顺时针为正）。</summary>
    public float DeltaRotationDegrees { get; }

    /// <summary>轻扫横向位移/方向（向右为正）。</summary>
    public float DeltaX { get; }

    /// <summary>轻扫纵向位移/方向（向下为正）。</summary>
    public float DeltaY { get; }

    /// <summary>平台报告的手指数；平台未提供时为 0。</summary>
    public byte FingerCount { get; }

    public KeyModifiers Modifiers { get; }
    public TimeSpan Timestamp { get; }

    /// <summary>构造捏合缩放手势事件。</summary>
    public static RawGestureEvent CreatePinch(
        RawGesturePhase phase,
        Point position,
        float scale,
        float deltaScale,
        KeyModifiers modifiers,
        TimeSpan timestamp,
        byte fingerCount = 2) =>
        new(RawGestureKind.Pinch, phase, position, scale, deltaScale, 0f, 0f, 0f, 0f, fingerCount, modifiers, timestamp);

    /// <summary>构造旋转手势事件（顺时针为正，单位：度）。</summary>
    public static RawGestureEvent CreateRotate(
        RawGesturePhase phase,
        Point position,
        float rotationDegrees,
        float deltaRotationDegrees,
        KeyModifiers modifiers,
        TimeSpan timestamp,
        byte fingerCount = 2) =>
        new(RawGestureKind.Rotate, phase, position, 1f, 0f, rotationDegrees, deltaRotationDegrees, 0f, 0f, fingerCount, modifiers, timestamp);

    /// <summary>构造轻扫手势事件（向右为正 X，向下为正 Y）。</summary>
    public static RawGestureEvent CreateSwipe(
        RawGesturePhase phase,
        Point position,
        float deltaX,
        float deltaY,
        KeyModifiers modifiers,
        TimeSpan timestamp,
        byte fingerCount = 0) =>
        new(RawGestureKind.Swipe, phase, position, 1f, 0f, 0f, 0f, deltaX, deltaY, fingerCount, modifiers, timestamp);

    /// <summary>构造双指轻点智能缩放事件（离散触发，<see cref="Phase"/> 固定为 <see cref="RawGesturePhase.None"/>）。</summary>
    public static RawGestureEvent CreateSmartMagnify(
        Point position,
        KeyModifiers modifiers,
        TimeSpan timestamp) =>
        new(RawGestureKind.SmartMagnify, RawGesturePhase.None, position, 1f, 0f, 0f, 0f, 0f, 0f, 2, modifiers, timestamp);

    /// <summary>
    /// 返回位置乘以 <paramref name="factor"/> 的副本（缩放比、角度与轻扫方向不变）。
    /// 宿主用它在窗口客户区坐标与内容缩放后的内容坐标之间换算；<paramref name="factor"/> 非正或非有限时原样返回。
    /// </summary>
    public RawGestureEvent Scaled(double factor)
    {
        if (!(factor > 0) || double.IsInfinity(factor) || factor == 1) return this;
        var position = new Point((float)(Position.X * factor), (float)(Position.Y * factor));
        return new RawGestureEvent(Kind, Phase, position, Scale, DeltaScale, RotationDegrees, DeltaRotationDegrees, DeltaX, DeltaY,
            FingerCount, Modifiers, Timestamp);
    }

    public static float SanitizeFinite(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value)) return 0f;
        if (value > MaxMagnitude) return MaxMagnitude;
        if (value < -MaxMagnitude) return -MaxMagnitude;
        return value;
    }

    public static float SanitizeScale(float scale)
    {
        if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f) return 1f;
        if (scale < MinScale) return MinScale;
        if (scale > MaxScale) return MaxScale;
        return scale;
    }
}

/// <summary>
/// 平台 → 框架的可选原生触控板手势回调（design/21、B9）。与 <see cref="IWindowEvents"/> 分开以保持既有实现兼容；
/// 平台通过 <c>Events as IWindowGestureEvents</c> 查询调用。
/// </summary>
public interface IWindowGestureEvents
{
    /// <summary>平台交付了一条原生触控板手势事件（主线程调用）。</summary>
    void OnGesture(in RawGestureEvent e);
}
