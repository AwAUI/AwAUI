using System;
using AwAUI.Platform;

namespace AwAUI.Android;

/// <summary>
/// Android 平台纯逻辑映射（按键、触摸/指针、安全区换算）。
/// 不引用任何 <c>Android.*</c> 类型，以便桌面测试项目（net10.0）直接源码链接测试。
/// </summary>
public static class AndroidInputMapping
{
    // Android MotionEvent.ACTION_* 常量
    public const int ActionDown = 0;
    public const int ActionUp = 1;
    public const int ActionMove = 2;
    public const int ActionCancel = 3;
    public const int ActionPointerDown = 5;
    public const int ActionPointerUp = 6;
    public const int ActionHoverMove = 7;
    public const int ActionScroll = 8;
    public const int ActionHoverEnter = 9;
    public const int ActionHoverExit = 10;

    // Android MotionEvent.TOOL_TYPE_* 常量
    public const int ToolTypeUnknown = 0;
    public const int ToolTypeFinger = 1;
    public const int ToolTypeStylus = 2;
    public const int ToolTypeMouse = 3;
    public const int ToolTypeEraser = 4;

    // Android MotionEvent.BUTTON_* 位掩码
    public const int ButtonPrimary = 1 << 0;
    public const int ButtonSecondary = 1 << 1;
    public const int ButtonTertiary = 1 << 2;
    public const int ButtonBack = 1 << 3;
    public const int ButtonForward = 1 << 4;

    // Android KeyEvent.META_* 位掩码
    public const int MetaAltOn = 0x02;
    public const int MetaShiftOn = 0x01;
    public const int MetaCtrlOn = 0x1000;
    public const int MetaMetaOn = 0x10000;

    // Android KeyEvent.KEYCODE_* 常量（TV / 手柄确认与返回）
    public const int KeyCodeDpadCenter = 23;
    public const int KeyCodeButtonA = 96;
    public const int KeyCodeButtonB = 97;

    // Android Configuration.UI_MODE_TYPE_* 常量
    public const int UiModeTypeMask = 0x0f;
    public const int UiModeTypeNormal = 0x01;
    public const int UiModeTypeDesk = 0x02;
    public const int UiModeTypeCar = 0x03;
    public const int UiModeTypeTelevision = 0x04;
    public const int UiModeTypeAppliance = 0x05;
    public const int UiModeTypeWatch = 0x06;
    public const int UiModeTypeVrHeadset = 0x07;

    /// <summary>把 Android <c>TOOL_TYPE_*</c> 映射为 <see cref="PointerType"/>。</summary>
    public static PointerType MapToolType(int toolType) => toolType switch
    {
        ToolTypeStylus or ToolTypeEraser => PointerType.Pen,
        ToolTypeMouse => PointerType.Mouse,
        _ => PointerType.Touch,
    };

    /// <summary>把 Android <c>MotionEvent.ButtonState</c> 位掩码映射为 <see cref="PointerButtons"/>。</summary>
    public static PointerButtons MapPointerButtons(int buttonState)
    {
        var buttons = PointerButtons.None;
        if ((buttonState & ButtonPrimary) != 0) buttons |= PointerButtons.Left;
        if ((buttonState & ButtonSecondary) != 0) buttons |= PointerButtons.Right;
        if ((buttonState & ButtonTertiary) != 0) buttons |= PointerButtons.Middle;
        if ((buttonState & ButtonBack) != 0) buttons |= PointerButtons.X1;
        if ((buttonState & ButtonForward) != 0) buttons |= PointerButtons.X2;
        return buttons;
    }

    /// <summary>把 Android <c>KeyEvent.MetaState</c> 映射为 <see cref="KeyModifiers"/>。</summary>
    public static KeyModifiers MapMetaState(int metaState)
    {
        var mods = KeyModifiers.None;
        if ((metaState & MetaShiftOn) != 0) mods |= KeyModifiers.Shift;
        if ((metaState & MetaCtrlOn) != 0) mods |= KeyModifiers.Control;
        if ((metaState & MetaAltOn) != 0) mods |= KeyModifiers.Alt;
        if ((metaState & MetaMetaOn) != 0) mods |= KeyModifiers.Meta;
        return mods;
    }

    /// <summary>把 Android <c>Keycode</c> 整数值映射为与布局无关的 <see cref="PhysicalKey"/>。</summary>
    public static PhysicalKey MapKeyCode(int keyCode) => keyCode switch
    {
        7 => PhysicalKey.Digit0,
        8 => PhysicalKey.Digit1,
        9 => PhysicalKey.Digit2,
        10 => PhysicalKey.Digit3,
        11 => PhysicalKey.Digit4,
        12 => PhysicalKey.Digit5,
        13 => PhysicalKey.Digit6,
        14 => PhysicalKey.Digit7,
        15 => PhysicalKey.Digit8,
        16 => PhysicalKey.Digit9,
        19 => PhysicalKey.ArrowUp,
        20 => PhysicalKey.ArrowDown,
        21 => PhysicalKey.ArrowLeft,
        22 => PhysicalKey.ArrowRight,
        KeyCodeDpadCenter => PhysicalKey.Enter,
        29 => PhysicalKey.KeyA,
        30 => PhysicalKey.KeyB,
        31 => PhysicalKey.KeyC,
        32 => PhysicalKey.KeyD,
        33 => PhysicalKey.KeyE,
        34 => PhysicalKey.KeyF,
        35 => PhysicalKey.KeyG,
        36 => PhysicalKey.KeyH,
        37 => PhysicalKey.KeyI,
        38 => PhysicalKey.KeyJ,
        39 => PhysicalKey.KeyK,
        40 => PhysicalKey.KeyL,
        41 => PhysicalKey.KeyM,
        42 => PhysicalKey.KeyN,
        43 => PhysicalKey.KeyO,
        44 => PhysicalKey.KeyP,
        45 => PhysicalKey.KeyQ,
        46 => PhysicalKey.KeyR,
        47 => PhysicalKey.KeyS,
        48 => PhysicalKey.KeyT,
        49 => PhysicalKey.KeyU,
        50 => PhysicalKey.KeyV,
        51 => PhysicalKey.KeyW,
        52 => PhysicalKey.KeyX,
        53 => PhysicalKey.KeyY,
        54 => PhysicalKey.KeyZ,
        55 => PhysicalKey.Comma,
        56 => PhysicalKey.Period,
        57 => PhysicalKey.AltLeft,
        58 => PhysicalKey.AltRight,
        59 => PhysicalKey.ShiftLeft,
        60 => PhysicalKey.ShiftRight,
        61 => PhysicalKey.Tab,
        62 => PhysicalKey.Space,
        66 => PhysicalKey.Enter,
        67 => PhysicalKey.Backspace,
        68 => PhysicalKey.Backquote,
        69 => PhysicalKey.Minus,
        70 => PhysicalKey.Equal,
        71 => PhysicalKey.BracketLeft,
        72 => PhysicalKey.BracketRight,
        73 => PhysicalKey.Backslash,
        74 => PhysicalKey.Semicolon,
        75 => PhysicalKey.Quote,
        76 => PhysicalKey.Slash,
        82 => PhysicalKey.ContextMenu,
        92 => PhysicalKey.PageUp,
        93 => PhysicalKey.PageDown,
        KeyCodeButtonA => PhysicalKey.Enter,
        KeyCodeButtonB => PhysicalKey.Escape,
        111 => PhysicalKey.Escape,
        112 => PhysicalKey.Delete,
        113 => PhysicalKey.ControlLeft,
        114 => PhysicalKey.ControlRight,
        115 => PhysicalKey.CapsLock,
        117 => PhysicalKey.MetaLeft,
        118 => PhysicalKey.MetaRight,
        122 => PhysicalKey.Home,
        123 => PhysicalKey.End,
        124 => PhysicalKey.Insert,
        131 => PhysicalKey.F1,
        132 => PhysicalKey.F2,
        133 => PhysicalKey.F3,
        134 => PhysicalKey.F4,
        135 => PhysicalKey.F5,
        136 => PhysicalKey.F6,
        137 => PhysicalKey.F7,
        138 => PhysicalKey.F8,
        139 => PhysicalKey.F9,
        140 => PhysicalKey.F10,
        141 => PhysicalKey.F11,
        142 => PhysicalKey.F12,
        143 => PhysicalKey.NumLock,
        144 => PhysicalKey.Numpad0,
        145 => PhysicalKey.Numpad1,
        146 => PhysicalKey.Numpad2,
        147 => PhysicalKey.Numpad3,
        148 => PhysicalKey.Numpad4,
        149 => PhysicalKey.Numpad5,
        150 => PhysicalKey.Numpad6,
        151 => PhysicalKey.Numpad7,
        152 => PhysicalKey.Numpad8,
        153 => PhysicalKey.Numpad9,
        154 => PhysicalKey.NumpadDivide,
        155 => PhysicalKey.NumpadMultiply,
        156 => PhysicalKey.NumpadSubtract,
        157 => PhysicalKey.NumpadAdd,
        158 => PhysicalKey.NumpadDecimal,
        159 => PhysicalKey.NumpadComma,
        160 => PhysicalKey.NumpadEnter,
        161 => PhysicalKey.NumpadEqual,
        _ => PhysicalKey.Unknown,
    };

    /// <summary>把物理像素矩形内边距按显示密度换算为逻辑像素 <see cref="Thickness"/>。</summary>
    public static Thickness InsetsFromPixels(int leftPx, int topPx, int rightPx, int bottomPx, double density)
    {
        double scale = NormalizeScale(density);
        return new Thickness(
            Math.Max(0, leftPx) / scale,
            Math.Max(0, topPx) / scale,
            Math.Max(0, rightPx) / scale,
            Math.Max(0, bottomPx) / scale);
    }

    /// <summary>规范化显示密度（非有限或非正值回退为 1）。</summary>
    public static double NormalizeScale(double density) =>
        density > 0 && !double.IsNaN(density) && !double.IsInfinity(density) ? density : 1.0;

    /// <summary>把 Android <c>MotionEvent</c> 单个指针采样构造为 <see cref="RawPointerEvent"/>。</summary>
    public static bool TryCreatePointerEvent(
        int actionMasked,
        int pointerId,
        float xPx,
        float yPx,
        double density,
        float pressure,
        int toolType,
        int buttonState,
        int metaState,
        long eventTimeMs,
        out RawPointerEvent pointerEvent)
    {
        double scale = NormalizeScale(density);
        var pos = new Point((float)(xPx / scale), (float)(yPx / scale));
        var device = MapToolType(toolType);
        var buttons = MapPointerButtons(buttonState);
        var modifiers = MapMetaState(metaState);
        var timestamp = TimeSpan.FromMilliseconds(eventTimeMs);

        RawPointerEventType eventType;
        PointerButtons changedButton = PointerButtons.None;

        switch (actionMasked)
        {
            case ActionDown:
            case ActionPointerDown:
                eventType = RawPointerEventType.Down;
                if (device == PointerType.Touch)
                {
                    changedButton = PointerButtons.Left;
                    buttons |= PointerButtons.Left;
                }
                else if (buttons != PointerButtons.None)
                {
                    changedButton = (buttons & PointerButtons.Left) != 0 ? PointerButtons.Left
                        : (buttons & PointerButtons.Right) != 0 ? PointerButtons.Right
                        : (buttons & PointerButtons.Middle) != 0 ? PointerButtons.Middle
                        : PointerButtons.Left;
                }
                break;

            case ActionUp:
            case ActionPointerUp:
                eventType = RawPointerEventType.Up;
                if (device == PointerType.Touch)
                {
                    changedButton = PointerButtons.Left;
                    buttons &= ~PointerButtons.Left;
                }
                break;

            case ActionMove:
            case ActionHoverMove:
                eventType = RawPointerEventType.Move;
                if (device == PointerType.Touch) buttons |= PointerButtons.Left;
                break;

            case ActionCancel:
                eventType = RawPointerEventType.Cancel;
                break;

            case ActionHoverEnter:
                eventType = RawPointerEventType.Enter;
                break;

            case ActionHoverExit:
                eventType = RawPointerEventType.Leave;
                break;

            default:
                pointerEvent = default;
                return false;
        }

        pointerEvent = new RawPointerEvent(
            eventType,
            device,
            pointerId,
            pos,
            changedButton,
            buttons,
            modifiers,
            timestamp,
            pressure);
        return true;
    }

    /// <summary>把 Android <c>ACTION_SCROLL</c> 的轴值换算为 <see cref="RawPointerEvent"/> 滚轮事件。</summary>
    public static RawPointerEvent CreateWheelEvent(
        float xPx,
        float yPx,
        double density,
        float hScroll,
        float vScroll,
        int toolType,
        int buttonState,
        int metaState,
        long eventTimeMs)
    {
        double scale = NormalizeScale(density);
        var pos = new Point((float)(xPx / scale), (float)(yPx / scale));
        // Android HScroll 正值为向右滚动（内容向左移），AwAUI 的 deltaX 正值为内容向右移（向左滚动）
        float deltaX = WheelDeltas.NotchesToPixels(-hScroll, WheelDeltas.DefaultLinesPerNotch);
        float deltaY = WheelDeltas.NotchesToPixels(vScroll, WheelDeltas.DefaultLinesPerNotch);
        return RawPointerEvent.CreateWheel(
            pos,
            deltaX,
            deltaY,
            WheelDeltaMode.Line,
            precise: false,
            ScrollPhase.None,
            ScrollPhase.None,
            MapPointerButtons(buttonState),
            MapMetaState(metaState),
            TimeSpan.FromMilliseconds(eventTimeMs),
            MapToolType(toolType));
    }

    // ------------------------------------------------------------ 窗口主题与系统模糊材质映射（design/58，D98）

    /// <summary>将跨平台 <see cref="WindowTheme"/> 映射为 Android <c>UiModeManager.MODE_NIGHT_*</c> 常量（0=Auto, 1=No/Light, 2=Yes/Dark）。</summary>
    public static int ResolveApplicationNightMode(WindowTheme theme) => theme switch
    {
        WindowTheme.Light => 1, // MODE_NIGHT_NO
        WindowTheme.Dark => 2,  // MODE_NIGHT_YES
        _ => 0,                 // MODE_NIGHT_AUTO
    };

    /// <summary>
    /// 将跨平台 <see cref="WindowBackdrop"/> 换算为 Android 12+（API 31+）<c>Window.setBackgroundBlurRadius</c> 像素半径；
    /// <see cref="WindowBackdrop.None"/> 返回 0。
    /// </summary>
    public static int ResolveBackgroundBlurRadiusPx(WindowBackdrop backdrop, double density)
    {
        double scale = NormalizeScale(density);
        double dip = backdrop switch
        {
            WindowBackdrop.Auto => 28.0,
            WindowBackdrop.Mica => 28.0,
            WindowBackdrop.MicaAlt => 36.0,
            WindowBackdrop.Acrylic => 24.0,
            WindowBackdrop.Vibrancy => 24.0,
            WindowBackdrop.Glass => 20.0,
            _ => 0.0,
        };
        return dip <= 0.0 ? 0 : Math.Max(1, (int)Math.Round(dip * scale));
    }

    /// <summary>判断 Android 按键码是否为遥控器/手柄确认键（<c>KEYCODE_DPAD_CENTER</c> 或 <c>KEYCODE_BUTTON_A</c>）。</summary>
    public static bool IsDpadActivateKeyCode(int keyCode) =>
        keyCode is KeyCodeDpadCenter or KeyCodeButtonA;

    /// <summary>
    /// 结合 Android <c>UiModeManager.CurrentModeType</c> / <c>Configuration.UiMode</c>、Leanback 特性与最小屏幕宽度（dp）
    /// 推导跨平台 <see cref="DeviceFormFactor"/>。
    /// </summary>
    public static DeviceFormFactor ResolveFormFactor(int uiMode, bool hasLeanbackFeature, int smallestScreenWidthDp)
    {
        int modeType = uiMode & UiModeTypeMask;
        if (modeType == UiModeTypeTelevision || hasLeanbackFeature) return DeviceFormFactor.Tv;
        if (modeType == UiModeTypeWatch) return DeviceFormFactor.Watch;
        if (modeType == UiModeTypeCar) return DeviceFormFactor.Automotive;
        if (modeType == UiModeTypeDesk) return DeviceFormFactor.Desktop;
        return smallestScreenWidthDp >= 600 ? DeviceFormFactor.Tablet : DeviceFormFactor.Phone;
    }

    /// <summary>
    /// 结合设备形态、触摸屏能力与精确指针（鼠标/触控板）存在性推导 CSS <c>pointer</c> / <c>any-pointer</c> 能力。
    /// 无触摸屏也无鼠标的 Android TV 返回 <see cref="PointerCapability.None"/>，以匹配 <c>@media (pointer: none)</c>。
    /// </summary>
    public static (PointerCapability Primary, PointerCapability Any) ResolvePointerCapabilities(
        DeviceFormFactor formFactor,
        bool hasTouchscreen,
        bool hasFinePointer)
    {
        if (formFactor == DeviceFormFactor.Tv)
        {
            if (hasTouchscreen)
                return (PointerCapability.Coarse, PointerCapability.Coarse);
            if (hasFinePointer)
                return (PointerCapability.Fine, PointerCapability.Fine);
            return (PointerCapability.None, PointerCapability.None);
        }
        if (formFactor == DeviceFormFactor.Desktop)
        {
            if (hasFinePointer)
                return (PointerCapability.Fine, hasTouchscreen ? PointerCapability.Coarse : PointerCapability.Fine);
            return hasTouchscreen
                ? (PointerCapability.Coarse, PointerCapability.Coarse)
                : (PointerCapability.Fine, PointerCapability.Fine);
        }
        if (!hasTouchscreen && hasFinePointer)
            return (PointerCapability.Fine, PointerCapability.Fine);
        if (!hasTouchscreen)
            return (PointerCapability.None, PointerCapability.None);
        return (PointerCapability.Coarse, PointerCapability.Coarse);
    }
}
