using System;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>OpenHarmony <c>OH_NativeXComponent_TouchEventType</c>。</summary>
public enum OhosTouchEventType
{
    Down = 0,
    Up = 1,
    Move = 2,
    Cancel = 3,
    Unknown = 4,
}

/// <summary>OpenHarmony <c>OH_NativeXComponent_TouchEvent_SourceTool</c>。</summary>
public enum OhosTouchSourceTool
{
    Unknown = 0,
    Finger = 1,
    Pen = 2,
    Rubber = 3,
    Brush = 4,
    Pencil = 5,
    Airbrush = 6,
    Mouse = 7,
    Lens = 8,
}

/// <summary>OpenHarmony <c>OH_NativeXComponent_MouseEventAction</c>。</summary>
public enum OhosMouseEventAction
{
    None = 0,
    Press = 1,
    Release = 2,
    Move = 3,
    Cancel = 4,
}

/// <summary>OpenHarmony <c>OH_NativeXComponent_MouseEventButton</c>。</summary>
[Flags]
public enum OhosMouseEventButton
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 4,
    Back = 8,
    Forward = 16,
}

/// <summary>OpenHarmony <c>OH_NativeXComponent_KeyAction</c>。</summary>
public enum OhosKeyAction
{
    Unknown = -1,
    Down = 0,
    Up = 1,
}

/// <summary>OpenHarmony 修饰键位掩码（由宿主从 <c>OH_NativeXComponent_KeyEvent</c> / ArkTS 汇总传入）。</summary>
[Flags]
public enum OhosKeyModifierFlags
{
    None = 0,
    Shift = 1 << 0,
    Ctrl = 1 << 1,
    Alt = 1 << 2,
    Meta = 1 << 3,
    AltGraph = 1 << 4,
}

/// <summary>OpenHarmony <c>AbilityConstant.MemoryLevel</c>。</summary>
public enum OhosMemoryLevel
{
    Moderate = 0,
    Low = 1,
    Critical = 2,
}

/// <summary>OpenHarmony 输入法键盘类型（对应 <c>@ohos.inputMethod</c> <c>TextInputType</c>）。</summary>
public enum OhosKeyboardType
{
    None = -1,
    Text = 0,
    Multiline = 1,
    Number = 2,
    Phone = 3,
    Datetime = 4,
    EmailAddress = 5,
    Url = 6,
    VisiblePassword = 7,
    NumberPassword = 8,
    NewPassword = 10,
    OneTimeCode = 11,
}

/// <summary>OpenHarmony 输入法回车键类型（对应 <c>@ohos.inputMethod</c> <c>EnterKeyType</c>）。</summary>
public enum OhosEnterKeyType
{
    Unspecified = 0,
    None = 1,
    Go = 2,
    Search = 3,
    Send = 4,
    Next = 5,
    Done = 6,
    Previous = 7,
    Newline = 8,
}

/// <summary>
/// HarmonyOS / OpenHarmony 输入与显示参数纯逻辑映射（与原生 NDK 解耦，可在桌面 CI 单元测试）。
/// 键码常量遵循 OpenHarmony <c>multimodalinput/oh_key_code.h</c> 规范。
/// </summary>
public static class OhosInputMapping
{
    // OpenHarmony KeyCode 常量（multimodalinput/oh_key_code.h）
    public const int KeyCodeBack = 2;
    public const int KeyCode0 = 2000;
    public const int KeyCode9 = 2009;
    public const int KeyCodeDpadUp = 2012;
    public const int KeyCodeDpadDown = 2013;
    public const int KeyCodeDpadLeft = 2014;
    public const int KeyCodeDpadRight = 2015;
    public const int KeyCodeA = 2017;
    public const int KeyCodeZ = 2042;
    public const int KeyCodeComma = 2043;
    public const int KeyCodePeriod = 2044;
    public const int KeyCodeAltLeft = 2045;
    public const int KeyCodeAltRight = 2046;
    public const int KeyCodeShiftLeft = 2047;
    public const int KeyCodeShiftRight = 2048;
    public const int KeyCodeTab = 2049;
    public const int KeyCodeSpace = 2050;
    public const int KeyCodeEnter = 2054;
    public const int KeyCodeDel = 2055;
    public const int KeyCodeGrave = 2056;
    public const int KeyCodeMinus = 2057;
    public const int KeyCodeEquals = 2058;
    public const int KeyCodeLeftBracket = 2059;
    public const int KeyCodeRightBracket = 2060;
    public const int KeyCodeBackslash = 2061;
    public const int KeyCodeSemicolon = 2062;
    public const int KeyCodeApostrophe = 2063;
    public const int KeyCodeSlash = 2064;
    public const int KeyCodePageUp = 2068;
    public const int KeyCodePageDown = 2069;
    public const int KeyCodeEscape = 2070;
    public const int KeyCodeForwardDel = 2071;
    public const int KeyCodeCtrlLeft = 2072;
    public const int KeyCodeCtrlRight = 2073;
    public const int KeyCodeCapsLock = 2074;
    public const int KeyCodeMetaLeft = 2076;
    public const int KeyCodeMetaRight = 2077;
    public const int KeyCodeMoveHome = 2081;
    public const int KeyCodeMoveEnd = 2082;
    public const int KeyCodeInsert = 2083;
    public const int KeyCodeF1 = 2090;
    public const int KeyCodeF12 = 2101;
    public const int KeyCodeNumpad0 = 2103;
    public const int KeyCodeNumpad9 = 2112;
    public const int KeyCodeNumpadDivide = 2113;
    public const int KeyCodeNumpadMultiply = 2114;
    public const int KeyCodeNumpadSubtract = 2115;
    public const int KeyCodeNumpadAdd = 2116;
    public const int KeyCodeNumpadDot = 2117;
    public const int KeyCodeNumpadEnter = 2119;
    public const int KeyCodeMenu = 2067;

    public static double NormalizeScale(double scale) =>
        scale > 0 && !double.IsNaN(scale) && !double.IsInfinity(scale) ? scale : 1.0;

    public static Point PixelsToDip(float physicalX, float physicalY, double density)
    {
        double scale = NormalizeScale(density);
        return new Point((float)(physicalX / scale), (float)(physicalY / scale));
    }

    public static Thickness PixelsToDip(double leftPx, double topPx, double rightPx, double bottomPx, double density)
    {
        double scale = NormalizeScale(density);
        return new Thickness(
            Math.Max(0, leftPx / scale),
            Math.Max(0, topPx / scale),
            Math.Max(0, rightPx / scale),
            Math.Max(0, bottomPx / scale));
    }

    /// <summary>
    /// 把渲染区客户区逻辑坐标下的光标矩形换算为 OpenHarmony IME 所需的物理屏幕坐标矩形（<c>px</c>，左上角 <c>&gt;= 0</c>，宽高 <c>&gt;= 1</c>）。
    /// 公式：<c>screenPx = surfaceOriginPx + clientDip * density</c>（与 <c>awaui_ohos_napi.cpp</c> 的 <c>ComputeScreenCursorRectPx</c> 一致）。
    /// </summary>
    public static Rect ClientRectToScreenCursorPx(Rect clientRectDip, Point surfaceOriginPx, double density)
    {
        double scale = density > 0 && !double.IsNaN(density) && !double.IsInfinity(density) ? density : 3.0;
        double ox = double.IsFinite(surfaceOriginPx.X) ? surfaceOriginPx.X : 0.0;
        double oy = double.IsFinite(surfaceOriginPx.Y) ? surfaceOriginPx.Y : 0.0;
        double lx = double.IsFinite(clientRectDip.X) ? clientRectDip.X : 0.0;
        double ly = double.IsFinite(clientRectDip.Y) ? clientRectDip.Y : 0.0;
        double lw = double.IsFinite(clientRectDip.Width) ? clientRectDip.Width : 0.0;
        double lh = double.IsFinite(clientRectDip.Height) ? clientRectDip.Height : 0.0;
        return new Rect(
            (float)Math.Max(0.0, ox + lx * scale),
            (float)Math.Max(0.0, oy + ly * scale),
            (float)Math.Max(1.0, lw * scale),
            (float)Math.Max(1.0, lh * scale));
    }

    public static Rect CalculateWorkingArea(Rect bounds, Thickness safeArea)
    {
        float x = bounds.X + (float)Math.Max(0, safeArea.Left);
        float y = bounds.Y + (float)Math.Max(0, safeArea.Top);
        float w = Math.Max(0f, bounds.Width - (float)Math.Max(0, safeArea.Left) - (float)Math.Max(0, safeArea.Right));
        float h = Math.Max(0f, bounds.Height - (float)Math.Max(0, safeArea.Top) - (float)Math.Max(0, safeArea.Bottom));
        return new Rect(x, y, w, h);
    }

    public static RawPointerEventType? MapTouchType(OhosTouchEventType type) => type switch
    {
        OhosTouchEventType.Down => RawPointerEventType.Down,
        OhosTouchEventType.Up => RawPointerEventType.Up,
        OhosTouchEventType.Move => RawPointerEventType.Move,
        OhosTouchEventType.Cancel => RawPointerEventType.Cancel,
        _ => null,
    };

    public static PointerType MapSourceTool(OhosTouchSourceTool tool) => tool switch
    {
        OhosTouchSourceTool.Pen or OhosTouchSourceTool.Rubber or OhosTouchSourceTool.Brush
            or OhosTouchSourceTool.Pencil or OhosTouchSourceTool.Airbrush => PointerType.Pen,
        OhosTouchSourceTool.Mouse => PointerType.Mouse,
        _ => PointerType.Touch,
    };

    public static RawPointerEventType? MapMouseAction(OhosMouseEventAction action) => action switch
    {
        OhosMouseEventAction.Press => RawPointerEventType.Down,
        OhosMouseEventAction.Release => RawPointerEventType.Up,
        OhosMouseEventAction.Move => RawPointerEventType.Move,
        OhosMouseEventAction.Cancel => RawPointerEventType.Cancel,
        _ => null,
    };

    public static PointerButtons MapMouseButtons(OhosMouseEventButton buttons)
    {
        PointerButtons result = PointerButtons.None;
        if ((buttons & OhosMouseEventButton.Left) != 0) result |= PointerButtons.Left;
        if ((buttons & OhosMouseEventButton.Right) != 0) result |= PointerButtons.Right;
        if ((buttons & OhosMouseEventButton.Middle) != 0) result |= PointerButtons.Middle;
        if ((buttons & OhosMouseEventButton.Back) != 0) result |= PointerButtons.X1;
        if ((buttons & OhosMouseEventButton.Forward) != 0) result |= PointerButtons.X2;
        return result;
    }

    public static KeyModifiers MapModifiers(OhosKeyModifierFlags flags)
    {
        KeyModifiers modifiers = KeyModifiers.None;
        if ((flags & OhosKeyModifierFlags.Shift) != 0) modifiers |= KeyModifiers.Shift;
        if ((flags & OhosKeyModifierFlags.AltGraph) != 0)
        {
            modifiers |= KeyModifiers.AltGraph;
        }
        else
        {
            if ((flags & OhosKeyModifierFlags.Ctrl) != 0) modifiers |= KeyModifiers.Control;
            if ((flags & OhosKeyModifierFlags.Alt) != 0) modifiers |= KeyModifiers.Alt;
        }
        if ((flags & OhosKeyModifierFlags.Meta) != 0) modifiers |= KeyModifiers.Meta;
        return modifiers;
    }

    public static PhysicalKey MapKeyCode(int ohosKeyCode)
    {
        if (ohosKeyCode is >= KeyCodeA and <= KeyCodeZ)
            return (PhysicalKey)((int)PhysicalKey.KeyA + (ohosKeyCode - KeyCodeA));
        if (ohosKeyCode is >= KeyCode0 and <= KeyCode9)
            return (PhysicalKey)((int)PhysicalKey.Digit0 + (ohosKeyCode - KeyCode0));
        if (ohosKeyCode is >= KeyCodeF1 and <= KeyCodeF12)
            return (PhysicalKey)((int)PhysicalKey.F1 + (ohosKeyCode - KeyCodeF1));
        if (ohosKeyCode is >= KeyCodeNumpad0 and <= KeyCodeNumpad9)
            return (PhysicalKey)((int)PhysicalKey.Numpad0 + (ohosKeyCode - KeyCodeNumpad0));

        return ohosKeyCode switch
        {
            KeyCodeEnter => PhysicalKey.Enter,
            KeyCodeEscape => PhysicalKey.Escape,
            KeyCodeDel => PhysicalKey.Backspace,
            KeyCodeForwardDel => PhysicalKey.Delete,
            KeyCodeTab => PhysicalKey.Tab,
            KeyCodeSpace => PhysicalKey.Space,
            KeyCodeMinus => PhysicalKey.Minus,
            KeyCodeEquals => PhysicalKey.Equal,
            KeyCodeLeftBracket => PhysicalKey.BracketLeft,
            KeyCodeRightBracket => PhysicalKey.BracketRight,
            KeyCodeBackslash => PhysicalKey.Backslash,
            KeyCodeSemicolon => PhysicalKey.Semicolon,
            KeyCodeApostrophe => PhysicalKey.Quote,
            KeyCodeGrave => PhysicalKey.Backquote,
            KeyCodeComma => PhysicalKey.Comma,
            KeyCodePeriod => PhysicalKey.Period,
            KeyCodeSlash => PhysicalKey.Slash,
            KeyCodeCapsLock => PhysicalKey.CapsLock,
            KeyCodeInsert => PhysicalKey.Insert,
            KeyCodeMoveHome => PhysicalKey.Home,
            KeyCodeMoveEnd => PhysicalKey.End,
            KeyCodePageUp => PhysicalKey.PageUp,
            KeyCodePageDown => PhysicalKey.PageDown,
            KeyCodeDpadLeft => PhysicalKey.ArrowLeft,
            KeyCodeDpadRight => PhysicalKey.ArrowRight,
            KeyCodeDpadUp => PhysicalKey.ArrowUp,
            KeyCodeDpadDown => PhysicalKey.ArrowDown,
            KeyCodeShiftLeft => PhysicalKey.ShiftLeft,
            KeyCodeShiftRight => PhysicalKey.ShiftRight,
            KeyCodeCtrlLeft => PhysicalKey.ControlLeft,
            KeyCodeCtrlRight => PhysicalKey.ControlRight,
            KeyCodeAltLeft => PhysicalKey.AltLeft,
            KeyCodeAltRight => PhysicalKey.AltRight,
            KeyCodeMetaLeft => PhysicalKey.MetaLeft,
            KeyCodeMetaRight => PhysicalKey.MetaRight,
            KeyCodeMenu => PhysicalKey.ContextMenu,
            KeyCodeNumpadDivide => PhysicalKey.NumpadDivide,
            KeyCodeNumpadMultiply => PhysicalKey.NumpadMultiply,
            KeyCodeNumpadSubtract => PhysicalKey.NumpadSubtract,
            KeyCodeNumpadAdd => PhysicalKey.NumpadAdd,
            KeyCodeNumpadDot => PhysicalKey.NumpadDecimal,
            KeyCodeNumpadEnter => PhysicalKey.NumpadEnter,
            _ => PhysicalKey.Unknown,
        };
    }

    /// <summary>
    /// 将 OpenHarmony 实体键码与修饰键/大写锁定状态映射为可打印字符（US 布局）。
    /// 当按下 Ctrl / Alt / Meta（且非 AltGraph）组合键或为非打印功能键时返回 null。
    /// </summary>
    public static string? TryMapKeyToText(int ohosKeyCode, OhosKeyModifierFlags modifiers, bool capsLock = false)
    {
        bool hasCommandModifier = (modifiers & (OhosKeyModifierFlags.Ctrl | OhosKeyModifierFlags.Alt | OhosKeyModifierFlags.Meta)) != 0
            && (modifiers & OhosKeyModifierFlags.AltGraph) == 0;
        if (hasCommandModifier)
            return null;

        bool shift = (modifiers & OhosKeyModifierFlags.Shift) != 0;

        if (ohosKeyCode is >= KeyCodeA and <= KeyCodeZ)
        {
            bool upper = shift ^ capsLock;
            char ch = (char)((upper ? 'A' : 'a') + (ohosKeyCode - KeyCodeA));
            return ch.ToString();
        }

        if (ohosKeyCode is >= KeyCode0 and <= KeyCode9)
        {
            int digit = ohosKeyCode - KeyCode0;
            if (!shift)
                return ((char)('0' + digit)).ToString();

            return digit switch
            {
                0 => ")",
                1 => "!",
                2 => "@",
                3 => "#",
                4 => "$",
                5 => "%",
                6 => "^",
                7 => "&",
                8 => "*",
                9 => "(",
                _ => null,
            };
        }

        if (ohosKeyCode is >= KeyCodeNumpad0 and <= KeyCodeNumpad9)
            return ((char)('0' + (ohosKeyCode - KeyCodeNumpad0))).ToString();

        return ohosKeyCode switch
        {
            KeyCodeSpace => " ",
            KeyCodeGrave => shift ? "~" : "`",
            KeyCodeMinus => shift ? "_" : "-",
            KeyCodeEquals => shift ? "+" : "=",
            KeyCodeLeftBracket => shift ? "{" : "[",
            KeyCodeRightBracket => shift ? "}" : "]",
            KeyCodeBackslash => shift ? "|" : "\\",
            KeyCodeSemicolon => shift ? ":" : ";",
            KeyCodeApostrophe => shift ? "\"" : "'",
            KeyCodeComma => shift ? "<" : ",",
            KeyCodePeriod => shift ? ">" : ".",
            KeyCodeSlash => shift ? "?" : "/",
            KeyCodeNumpadDivide => "/",
            KeyCodeNumpadMultiply => "*",
            KeyCodeNumpadSubtract => "-",
            KeyCodeNumpadAdd => "+",
            KeyCodeNumpadDot => ".",
            _ => null,
        };
    }

    public static bool ShouldNotifyMemoryPressure(OhosMemoryLevel level) =>
        level is OhosMemoryLevel.Moderate or OhosMemoryLevel.Low or OhosMemoryLevel.Critical;

    public static OhosKeyboardType MapKeyboardType(TextInputOptions options)
    {
        if (options.IsReadOnly || options.InputMode == TextInputMode.None)
            return OhosKeyboardType.None;

        if (options.ContentType == TextInputContentType.NewPassword)
            return OhosKeyboardType.NewPassword;
        if (options.ContentType == TextInputContentType.Password)
            return OhosKeyboardType.VisiblePassword;
        if (options.ContentType == TextInputContentType.OneTimeCode)
            return OhosKeyboardType.OneTimeCode;

        if (options.InputMode != TextInputMode.Default)
        {
            return options.InputMode switch
            {
                TextInputMode.Numeric or TextInputMode.Decimal => OhosKeyboardType.Number,
                TextInputMode.Tel => OhosKeyboardType.Phone,
                TextInputMode.Email => OhosKeyboardType.EmailAddress,
                TextInputMode.Url => OhosKeyboardType.Url,
                _ => options.Multiline ? OhosKeyboardType.Multiline : OhosKeyboardType.Text,
            };
        }

        return options.ContentType switch
        {
            TextInputContentType.Number => OhosKeyboardType.Number,
            TextInputContentType.Phone => OhosKeyboardType.Phone,
            TextInputContentType.Email => OhosKeyboardType.EmailAddress,
            TextInputContentType.Url => OhosKeyboardType.Url,
            _ => options.Multiline ? OhosKeyboardType.Multiline : OhosKeyboardType.Text,
        };
    }

    public static OhosEnterKeyType MapEnterKeyType(TextInputOptions options)
    {
        if (options.ReturnKeyType != TextInputReturnKeyType.Default)
        {
            return options.ReturnKeyType switch
            {
                TextInputReturnKeyType.Done => OhosEnterKeyType.Done,
                TextInputReturnKeyType.Go => OhosEnterKeyType.Go,
                TextInputReturnKeyType.Next => OhosEnterKeyType.Next,
                TextInputReturnKeyType.Previous => OhosEnterKeyType.Previous,
                TextInputReturnKeyType.Return => OhosEnterKeyType.Newline,
                TextInputReturnKeyType.Search => OhosEnterKeyType.Search,
                TextInputReturnKeyType.Send => OhosEnterKeyType.Send,
                _ => OhosEnterKeyType.Unspecified,
            };
        }

        if (options.Multiline) return OhosEnterKeyType.Newline;
        if (options.ContentType == TextInputContentType.Search) return OhosEnterKeyType.Search;
        return OhosEnterKeyType.Done;
    }

    public static double ClampFontScale(double fontScale) =>
        fontScale > 0 && !double.IsNaN(fontScale) && !double.IsInfinity(fontScale)
            ? Math.Clamp(fontScale, 0.5, 4.0)
            : 1.0;

    /// <summary>把 OpenHarmony 原生触控板手势回调参数转换为平台无关的 <see cref="RawGestureEvent"/>。</summary>
    public static RawGestureEvent CreateGestureEvent(
        RawGestureKind kind,
        RawGesturePhase phase,
        float physicalX,
        float physicalY,
        double renderScale,
        float scale,
        float deltaScale,
        float rotationDegrees,
        float deltaRotationDegrees,
        float deltaX,
        float deltaY,
        byte fingerCount,
        OhosKeyModifierFlags modifiers,
        long timestampNanoseconds)
    {
        var pos = PixelsToDip(physicalX, physicalY, renderScale);
        var mods = MapModifiers(modifiers);
        var ts = TimeSpan.FromTicks(timestampNanoseconds / 100L);
        return kind switch
        {
            RawGestureKind.Rotate => RawGestureEvent.CreateRotate(phase, pos, rotationDegrees, deltaRotationDegrees, mods, ts, fingerCount),
            RawGestureKind.Swipe => RawGestureEvent.CreateSwipe(phase, pos, deltaX, deltaY, mods, ts, fingerCount),
            RawGestureKind.SmartMagnify => RawGestureEvent.CreateSmartMagnify(pos, mods, ts),
            _ => RawGestureEvent.CreatePinch(phase, pos, scale, deltaScale, mods, ts, fingerCount),
        };
    }
}
