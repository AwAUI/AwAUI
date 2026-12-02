using System;
using AwAUI.Platform;

namespace AwAUI.MacOS;

// 本目录（Input/）只含与 AppKit 无关的纯逻辑：由 tests/AwAUI.Platform.UnitTests 以源码链接方式在任何系统上编译运行。

/// <summary>
/// macOS 指针输入中与 objc 互操作无关的翻译：NSEvent type/subtype、手写笔按钮掩码、压感、
/// 触控点坐标与指针编号命名空间。常数值来自 NSEvent.h / IOLLEvent.h。
/// </summary>
internal static class MacPointerInput
{
    // NSEventType
    public const ulong EventTypeLeftMouseDown = 1;
    public const ulong EventTypeLeftMouseUp = 2;
    public const ulong EventTypeRightMouseDown = 3;
    public const ulong EventTypeRightMouseUp = 4;
    public const ulong EventTypeMouseMoved = 5;
    public const ulong EventTypeLeftMouseDragged = 6;
    public const ulong EventTypeRightMouseDragged = 7;
    public const ulong EventTypeMouseEntered = 8;
    public const ulong EventTypeMouseExited = 9;
    public const ulong EventTypeScrollWheel = 22;
    public const ulong EventTypeOtherMouseDown = 25;
    public const ulong EventTypeOtherMouseUp = 26;
    public const ulong EventTypeOtherMouseDragged = 27;
    public const ulong EventTypeRotate = 18;
    public const ulong EventTypeBeginGesture = 19;
    public const ulong EventTypeEndGesture = 20;
    public const ulong EventTypeTabletPoint = 23;
    public const ulong EventTypeTabletProximity = 24;
    public const ulong EventTypeGesture = 29;
    public const ulong EventTypeMagnify = 30;
    public const ulong EventTypeSwipe = 31;
    public const ulong EventTypePressure = 34;

    // 鼠标事件 subtype（NX_SUBTYPE_*）
    public const long SubtypeTabletPoint = 1;
    public const long SubtypeTabletProximity = 2;
    public const long SubtypeTouch = 3;

    // NSEventButtonMask（手写笔）
    public const ulong PenTipMask = 1;
    public const ulong PenLowerSideMask = 2;
    public const ulong PenUpperSideMask = 4;

    // NSTouchPhase 位
    public const ulong TouchPhaseBegan = 1;
    public const ulong TouchPhaseMoved = 2;
    public const ulong TouchPhaseStationary = 4;
    public const ulong TouchPhaseEnded = 8;
    public const ulong TouchPhaseCancelled = 16;

    /// <summary>
    /// subtype 只对真正的鼠标按键 / 移动 / 滚动事件（以及 kit/system/app-defined）有效；
    /// 对 MouseEntered / MouseExited 访问会抛 NSInternalInconsistencyException（冒烟实测）。
    /// </summary>
    public static bool CanReadSubtype(ulong eventType) => eventType is EventTypeLeftMouseDown or EventTypeLeftMouseUp
        or EventTypeRightMouseDown or EventTypeRightMouseUp or EventTypeMouseMoved
        or EventTypeLeftMouseDragged or EventTypeRightMouseDragged or EventTypeScrollWheel
        or EventTypeOtherMouseDown or EventTypeOtherMouseUp or EventTypeOtherMouseDragged;

    /// <summary>pressure 对鼠标 down/up/drag、原生 TabletPoint 与 Pressure 事件有效；对 mouseMoved / enter / exit 访问会抛异常。</summary>
    public static bool CanReadPressure(ulong eventType) => eventType is EventTypeLeftMouseDown or EventTypeLeftMouseUp
        or EventTypeRightMouseDown or EventTypeRightMouseUp
        or EventTypeLeftMouseDragged or EventTypeRightMouseDragged
        or EventTypeOtherMouseDown or EventTypeOtherMouseUp or EventTypeOtherMouseDragged
        or EventTypeTabletPoint or EventTypePressure;

    /// <summary>手写笔指针事件：原生 NSTabletPoint，或鼠标事件带 NSTabletPointEventSubtype。</summary>
    public static bool IsTabletPoint(ulong eventType, long subtype) =>
        eventType == EventTypeTabletPoint || subtype == SubtypeTabletPoint;

    /// <summary>手写笔 proximity：原生 NSTabletProximity，或鼠标事件带 NSTabletProximityEventSubtype。</summary>
    public static bool IsTabletProximity(ulong eventType, long subtype) =>
        eventType == EventTypeTabletProximity || subtype == SubtypeTabletProximity;

    /// <summary>Force Touch 触控板的压强变化事件。</summary>
    public static bool IsPressureEvent(ulong eventType) => eventType == EventTypePressure;

    /// <summary>由触控表面（触控板 / Magic Mouse）产生的鼠标或滚动事件。</summary>
    public static bool IsTouchSurfaceSubtype(long subtype) => subtype == SubtypeTouch;

    /// <summary>
    /// 滚动事件是否来自触摸表面。多数系统版本用 NSTouchEventSubtype 标记；该字段在部分版本 / 设备上不可靠，
    /// 因此带手势相位或惯性相位的滚动也按触摸表面处理。只有 hasPreciseScrollingDeltas 不足以区分高分辨率滚轮。
    /// </summary>
    public static bool IsTouchScrollDevice(long subtype, ulong phase, ulong momentumPhase) =>
        IsTouchSurfaceSubtype(subtype) || phase != 0 || momentumPhase != 0;

    /// <summary>
    /// NSEventButtonMask → 框架按钮。笔尖接触映射为 Left；下侧桶键映射为 Right（与 Win32 的 pen barrel）、上侧桶键映射为 Middle。
    /// 橡皮身份仍属于 PointerType.Pen；框架抽象当前没有独立橡皮按钮 / 端别（B8）。
    /// </summary>
    public static PointerButtons TabletButtons(ulong buttonMask)
    {
        var buttons = PointerButtons.None;
        if ((buttonMask & PenTipMask) != 0) buttons |= PointerButtons.Left;
        if ((buttonMask & PenLowerSideMask) != 0) buttons |= PointerButtons.Right;
        if ((buttonMask & PenUpperSideMask) != 0) buttons |= PointerButtons.Middle;
        return buttons;
    }

    /// <summary>比较前后按钮状态，返回第一个变化的按钮及对应 Down/Up；没有变化时为 Move + None。</summary>
    public static PointerButtons FirstButtonTransition(PointerButtons before, PointerButtons after, out RawPointerEventType type)
    {
        const PointerButtons all = PointerButtons.Left | PointerButtons.Right | PointerButtons.Middle | PointerButtons.X1 | PointerButtons.X2;
        var changed = (before ^ after) & all;
        if (changed == PointerButtons.None)
        {
            type = RawPointerEventType.Move;
            return PointerButtons.None;
        }
        var button = (changed & PointerButtons.Left) != 0 ? PointerButtons.Left
            : (changed & PointerButtons.Right) != 0 ? PointerButtons.Right
            : (changed & PointerButtons.Middle) != 0 ? PointerButtons.Middle
            : (changed & PointerButtons.X1) != 0 ? PointerButtons.X1
            : PointerButtons.X2;
        type = (after & button) != 0 ? RawPointerEventType.Down : RawPointerEventType.Up;
        return button;
    }

    /// <summary>压感钳制到 0..1；非有限值按 0。</summary>
    public static float ClampPressure(double pressure)
    {
        if (double.IsNaN(pressure) || double.IsInfinity(pressure) || pressure <= 0) return 0f;
        return pressure >= 1 ? 1f : (float)pressure;
    }

    /// <summary>
    /// 压感归一：手写笔 / Force Touch 事件使用 NSEvent.pressure；普通鼠标没有压力轴，按下时用 W3C 的 0.5，未按下为 0。
    /// </summary>
    public static float ResolvePressure(double nativePressure, bool pressureSensitive, bool active) =>
        pressureSensitive ? ClampPressure(nativePressure) : active ? 0.5f : 0f;

    /// <summary>按事件语义修正压感：Enter/Leave/Up/Cancel 不报告残余压力。</summary>
    public static float PressureForEvent(double nativePressure, bool pressureSensitive, RawPointerEventType type, PointerButtons buttons)
    {
        if (type is RawPointerEventType.Enter or RawPointerEventType.Leave or RawPointerEventType.Up or RawPointerEventType.Cancel) return 0f;
        return ResolvePressure(nativePressure, pressureSensitive, buttons != PointerButtons.None || type == RawPointerEventType.Down);
    }

    /// <summary>手写笔 deviceID 的指针编号命名空间（不与鼠标 0 和触摸编号冲突）。</summary>
    public static long TabletPointerId(ulong deviceId) => (long)(0x1_0000_0000UL + (deviceId & 0xFFFF_FFFFUL));

    /// <summary>NSTouch identity/device hash 混合后的触摸指针编号命名空间。identity 在序列中稳定；hash 只用于区分，冲突时按系统触点序列仍然短暂且极少。</summary>
    public static long TouchPointerId(ulong identityHash, ulong deviceHash)
    {
        ulong mixed = (identityHash * 31UL + deviceHash) & 0xFFFF_FFFFUL;
        return (long)(0x40_0000_0000UL + mixed);
    }

    /// <summary>AppKit 视图坐标（左下原点）→ 框架客户区坐标（左上原点）。</summary>
    public static Point PositionInView(double x, double y, double viewHeight) =>
        new((float)x, (float)(viewHeight - y));

    /// <summary>
    /// NSTouch.normalizedPosition（设备左下为 0,0）按视图尺寸比例映射到框架坐标。只有系统版本没有
    /// <c>locationInView:</c> 时才作为退化路径；macOS 触控板触点本来没有屏幕位置，该映射只保留相对几何供手势识别。
    /// </summary>
    public static Point NormalizedTouchPosition(double normalizedX, double normalizedY, double viewWidth, double viewHeight)
    {
        double x = ClampUnit(normalizedX) * Math.Max(0, viewWidth);
        double y = (1 - ClampUnit(normalizedY)) * Math.Max(0, viewHeight);
        return new Point((float)x, (float)y);
    }

    static double ClampUnit(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return 0;
        return value < 0 ? 0 : value > 1 ? 1 : value;
    }
}
