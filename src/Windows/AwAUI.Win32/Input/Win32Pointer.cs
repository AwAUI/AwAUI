using System;
using AwAUI.Platform;

namespace AwAUI.Win32;

// 本目录（Input/）只含与 Win32 API 无关的纯逻辑：由测试以源码链接方式在任何系统上编译运行（含 net48）。

/// <summary>
/// WM_POINTER 系列消息中与 user32 无关的翻译：指针类型、按钮位、压感归一、兼容鼠标消息识别。
/// 常数值与 winuser.h 一致；结构体读取与 P/Invoke 在 Interop/ 中。
/// </summary>
internal static class Win32Pointer
{
    // POINTER_INPUT_TYPE
    public const uint TypePointer = 1;
    public const uint TypeTouch = 2;
    public const uint TypePen = 3;
    public const uint TypeMouse = 4;
    public const uint TypeTouchpad = 5;

    // WM_POINTER*（winuser.h）
    public const uint MessageUpdate = 0x0245;
    public const uint MessageDown = 0x0246;
    public const uint MessageUp = 0x0247;
    public const uint MessageEnter = 0x0249;
    public const uint MessageLeave = 0x024A;
    public const uint MessageCaptureChanged = 0x024C;
    public const uint MessageWheel = 0x024E;
    public const uint MessageHWheel = 0x024F;

    // POINTER_FLAGS
    public const uint FlagInRange = 0x00000002;
    public const uint FlagInContact = 0x00000004;
    public const uint FlagFirstButton = 0x00000010;
    public const uint FlagSecondButton = 0x00000020;
    public const uint FlagThirdButton = 0x00000040;
    public const uint FlagFourthButton = 0x00000080;
    public const uint FlagFifthButton = 0x00000100;
    public const uint FlagCanceled = 0x00008000;

    // POINTER_BUTTON_CHANGE_TYPE
    public const int ChangeNone = 0;
    public const int ChangeFirstDown = 1;
    public const int ChangeFirstUp = 2;
    public const int ChangeSecondDown = 3;
    public const int ChangeSecondUp = 4;
    public const int ChangeThirdDown = 5;
    public const int ChangeThirdUp = 6;
    public const int ChangeFourthDown = 7;
    public const int ChangeFourthUp = 8;
    public const int ChangeFifthDown = 9;
    public const int ChangeFifthUp = 10;

    // TOUCH_MASK_PRESSURE / PEN_MASK_PRESSURE；压感原始值是 0..1024
    public const uint MaskPressure = 0x00000001;
    public const float PressureMax = 1024f;

    // GetMessageExtraInfo 的触摸 / 笔兼容鼠标消息签名（bit 7 区分触摸与笔，低 7 位是设备游标号）
    public const uint MouseSignatureMask = 0xFFFFFF00;
    public const uint MouseTouchOrPenSignature = 0xFF515700;

    /// <summary>Windows 指针类型 → 框架指针类型。精密触控板没有独立抽象，作为 Touch 报告（其连续滚动是精确滚动）。</summary>
    public static PointerType MapDevice(uint pointerType) => pointerType switch
    {
        TypeTouch or TypeTouchpad => PointerType.Touch,
        TypePen => PointerType.Pen,
        _ => PointerType.Mouse,
    };

    /// <summary>能作为普通触点进入框架指针流的设备。PT_TOUCHPAD 的原始触点坐标不是屏幕坐标，只用于滚动 / 手势识别，不能冒充屏幕触摸。</summary>
    public static bool IsContactDevice(uint pointerType) => pointerType is TypeTouch or TypePen;

    /// <summary>POINTER_FLAG_*BUTTON 的当前状态 → 框架按钮。触摸接触与笔尖无桶键接触都是 FIRSTBUTTON（文档约定）。</summary>
    public static PointerButtons ButtonsFromFlags(uint flags)
    {
        var buttons = PointerButtons.None;
        if ((flags & FlagFirstButton) != 0) buttons |= PointerButtons.Left;
        if ((flags & FlagSecondButton) != 0) buttons |= PointerButtons.Right;
        if ((flags & FlagThirdButton) != 0) buttons |= PointerButtons.Middle;
        if ((flags & FlagFourthButton) != 0) buttons |= PointerButtons.X1;
        if ((flags & FlagFifthButton) != 0) buttons |= PointerButtons.X2;
        return buttons;
    }

    /// <summary>POINTER_BUTTON_CHANGE_TYPE → 框架按钮；没有按钮迁移的触点 down/up 退化为 Left（触摸 / 笔尖接触）。</summary>
    public static PointerButtons ChangedButton(int changeType, RawPointerEventType eventType)
    {
        var button = changeType switch
        {
            ChangeFirstDown or ChangeFirstUp => PointerButtons.Left,
            ChangeSecondDown or ChangeSecondUp => PointerButtons.Right,
            ChangeThirdDown or ChangeThirdUp => PointerButtons.Middle,
            ChangeFourthDown or ChangeFourthUp => PointerButtons.X1,
            ChangeFifthDown or ChangeFifthUp => PointerButtons.X2,
            _ => PointerButtons.None,
        };
        if (button == PointerButtons.None && eventType is RawPointerEventType.Down or RawPointerEventType.Up) return PointerButtons.Left;
        return button;
    }

    /// <summary>WM_POINTER 消息 → 框架事件类型。WM_POINTERUPDATE 带 CANCELED 位与 WM_POINTERCAPTURECHANGED 都是 Cancel。</summary>
    public static bool TryMapEventType(uint message, uint flags, out RawPointerEventType type)
    {
        switch (message)
        {
            case MessageDown: type = RawPointerEventType.Down; return true;
            case MessageUp: type = RawPointerEventType.Up; return true;
            case MessageEnter: type = RawPointerEventType.Enter; return true;
            case MessageLeave: type = RawPointerEventType.Leave; return true;
            case MessageUpdate:
                type = (flags & FlagCanceled) != 0 ? RawPointerEventType.Cancel : RawPointerEventType.Move;
                return true;
            case MessageCaptureChanged:
                type = RawPointerEventType.Cancel;
                return true;
            default:
                type = default;
                return false;
        }
    }

    /// <summary>
    /// 压感归一。触摸 / 笔设备报告 0..1024；掩码不带 PRESSURE 时接触中用 W3C 鼠标按压的 0.5，
    /// 悬停 / 抬起为 0。异常值钳制到 0..1。
    /// </summary>
    public static float NormalizePressure(uint rawPressure, bool hasPressure, bool inContact)
    {
        if (!inContact) return 0f;
        if (!hasPressure) return 0.5f;
        float pressure = rawPressure / PressureMax;
        if (pressure < 0f) return 0f;
        return pressure > 1f ? 1f : pressure;
    }

    /// <summary>
    /// 该鼠标兼容消息是否由触摸 / 笔合成。LPARAM 在 64 位进程里可能符号扩展，因此先取低 32 位再按文档掩码比较。
    /// </summary>
    public static bool IsSyntheticTouchOrPenMouseMessage(long messageExtraInfo) =>
        ((uint)messageExtraInfo & MouseSignatureMask) == MouseTouchOrPenSignature;
}
