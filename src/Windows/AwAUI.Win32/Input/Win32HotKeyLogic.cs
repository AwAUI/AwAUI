using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>
/// Win32 全局快捷键（<c>RegisterHotKey</c>）修饰键与虚拟键码纯逻辑映射（design/59，D95）。
/// </summary>
internal static class Win32HotKeyLogic
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint ModNoRepeat = 0x4000;

    public static uint MapModifiers(KeyModifiers modifiers, bool noRepeat = true)
    {
        uint result = 0;
        if ((modifiers & KeyModifiers.Alt) != 0) result |= ModAlt;
        if ((modifiers & KeyModifiers.Control) != 0) result |= ModControl;
        if ((modifiers & KeyModifiers.Shift) != 0) result |= ModShift;
        if ((modifiers & KeyModifiers.Meta) != 0) result |= ModWin;
        if (noRepeat) result |= ModNoRepeat;
        return result;
    }

    public static uint MapVirtualKey(PhysicalKey key)
    {
        if (key is >= PhysicalKey.KeyA and <= PhysicalKey.KeyZ)
            return (uint)('A' + (key - PhysicalKey.KeyA));
        if (key is >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9)
            return (uint)('0' + (key - PhysicalKey.Digit0));
        if (key is >= PhysicalKey.F1 and <= PhysicalKey.F12)
            return (uint)(0x70 + (key - PhysicalKey.F1));
        if (key is >= PhysicalKey.F13 and <= PhysicalKey.F24)
            return (uint)(0x7C + (key - PhysicalKey.F13));

        return key switch
        {
            PhysicalKey.Space => 0x20,
            PhysicalKey.Enter => 0x0D,
            PhysicalKey.Tab => 0x09,
            PhysicalKey.Escape => 0x1B,
            PhysicalKey.Backspace => 0x08,
            PhysicalKey.Delete => 0x2E,
            PhysicalKey.Insert => 0x2D,
            PhysicalKey.Home => 0x24,
            PhysicalKey.End => 0x23,
            PhysicalKey.PageUp => 0x21,
            PhysicalKey.PageDown => 0x22,
            PhysicalKey.ArrowLeft => 0x25,
            PhysicalKey.ArrowUp => 0x26,
            PhysicalKey.ArrowRight => 0x27,
            PhysicalKey.ArrowDown => 0x28,
            PhysicalKey.PrintScreen => 0x2C,
            PhysicalKey.Pause => 0x13,
            PhysicalKey.Minus => 0xBD,
            PhysicalKey.Equal => 0xBB,
            PhysicalKey.BracketLeft => 0xDB,
            PhysicalKey.BracketRight => 0xDD,
            PhysicalKey.Backslash => 0xDC,
            PhysicalKey.Semicolon => 0xBA,
            PhysicalKey.Quote => 0xDE,
            PhysicalKey.Backquote => 0xC0,
            PhysicalKey.Comma => 0xBC,
            PhysicalKey.Period => 0xBE,
            PhysicalKey.Slash => 0xBF,
            _ => 0,
        };
    }
}
