using System;
using AwAUI.Platform;

namespace AwAUI.MacOS;

// 纯逻辑：macOS 触控板原生手势（magnifyWithEvent: / rotateWithEvent: / swipeWithEvent: / smartMagnifyWithEvent:）
// 与 AppKit 互操作无关，经 AwAUI.Platform.UnitTests 源码链接跨平台测试。

/// <summary>
/// 跟踪 macOS 触控板手势的累计状态并转换为平台无关的 <see cref="RawGestureEvent"/>。
/// <list type="bullet">
/// <item>缩放：AppKit 的 <c>magnification</c> 是单次相对增量，这里按 <c>scale *= (1 + magnification)</c> 累乘并计算增量。</item>
/// <item>旋转：AppKit 的 <c>rotation</c> 为逆时针正，转换为 AwAUI 约定的顺时针正并累计角度。</item>
/// <item>轻扫：AppKit 的 <c>swipeWithEvent:</c> 中 <c>deltaX = +1</c> 表示向左、<c>deltaY = +1</c> 表示向上，取反转换为向右 +X、向下 +Y。</item>
/// </list>
/// </summary>
internal sealed class MacGestureTracker
{
    const ulong PhaseBegan = 1;
    const ulong PhaseStationary = 2;
    const ulong PhaseChanged = 4;
    const ulong PhaseEnded = 8;
    const ulong PhaseCancelled = 16;

    float _pinchScale = 1f;
    bool _pinchActive;
    float _rotationDegrees;
    bool _rotateActive;

    /// <summary>NSEventPhase → <see cref="RawGesturePhase"/>。</summary>
    public static RawGesturePhase MapPhase(ulong nsPhase)
    {
        if ((nsPhase & PhaseBegan) != 0) return RawGesturePhase.Began;
        if ((nsPhase & PhaseCancelled) != 0) return RawGesturePhase.Cancelled;
        if ((nsPhase & PhaseEnded) != 0) return RawGesturePhase.Ended;
        if ((nsPhase & (PhaseChanged | PhaseStationary)) != 0) return RawGesturePhase.Changed;
        return RawGesturePhase.None;
    }

    public RawGestureEvent OnMagnify(ulong nsPhase, double magnification, Point position, KeyModifiers modifiers, TimeSpan timestamp)
    {
        var phase = MapPhase(nsPhase);
        if (phase == RawGesturePhase.None)
            phase = _pinchActive ? RawGesturePhase.Changed : RawGesturePhase.Began;

        if (phase == RawGesturePhase.Began)
        {
            _pinchScale = 1f;
            _pinchActive = true;
        }

        double deltaMag = double.IsNaN(magnification) || double.IsInfinity(magnification) ? 0.0 : magnification;
        if (deltaMag < -0.95) deltaMag = -0.95;
        else if (deltaMag > 10.0) deltaMag = 10.0;

        float nextScale = RawGestureEvent.SanitizeScale(_pinchScale * (float)(1.0 + deltaMag));
        float deltaScale = nextScale - _pinchScale;
        _pinchScale = nextScale;

        var ev = RawGestureEvent.CreatePinch(phase, position, nextScale, deltaScale, modifiers, timestamp, fingerCount: 2);
        if (phase is RawGesturePhase.Ended or RawGesturePhase.Cancelled)
        {
            _pinchActive = false;
            _pinchScale = 1f;
        }
        return ev;
    }

    public RawGestureEvent OnRotate(ulong nsPhase, float nsRotationCounterClockwise, Point position, KeyModifiers modifiers, TimeSpan timestamp)
    {
        var phase = MapPhase(nsPhase);
        if (phase == RawGesturePhase.None)
            phase = _rotateActive ? RawGesturePhase.Changed : RawGesturePhase.Began;

        if (phase == RawGesturePhase.Began)
        {
            _rotationDegrees = 0f;
            _rotateActive = true;
        }

        // AppKit NSEvent.rotation 逆时针为正；框架约定顺时针为正
        float deltaDeg = -RawGestureEvent.SanitizeFinite(nsRotationCounterClockwise);
        _rotationDegrees += deltaDeg;
        float totalDeg = _rotationDegrees;

        var ev = RawGestureEvent.CreateRotate(phase, position, totalDeg, deltaDeg, modifiers, timestamp, fingerCount: 2);
        if (phase is RawGesturePhase.Ended or RawGesturePhase.Cancelled)
        {
            _rotateActive = false;
            _rotationDegrees = 0f;
        }
        return ev;
    }

    public static RawGestureEvent OnSwipe(double nsDeltaX, double nsDeltaY, Point position, KeyModifiers modifiers, TimeSpan timestamp)
    {
        // AppKit swipeWithEvent: deltaX = +1 向左 / -1 向右；deltaY = +1 向上 / -1 向下
        float dx = double.IsNaN(nsDeltaX) || double.IsInfinity(nsDeltaX) ? 0f : -(float)nsDeltaX;
        float dy = double.IsNaN(nsDeltaY) || double.IsInfinity(nsDeltaY) ? 0f : -(float)nsDeltaY;
        return RawGestureEvent.CreateSwipe(RawGesturePhase.None, position, dx, dy, modifiers, timestamp, fingerCount: 3);
    }

    public static RawGestureEvent OnSmartMagnify(Point position, KeyModifiers modifiers, TimeSpan timestamp) =>
        RawGestureEvent.CreateSmartMagnify(position, modifiers, timestamp);
}
