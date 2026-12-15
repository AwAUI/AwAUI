using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// macOS Carbon <c>RegisterEventHotKey</c> 修饰键与虚拟键码纯逻辑映射（design/59，D95）。
/// </summary>
internal static class MacHotKeyLogic
{
    public const uint CmdKey = 1u << 8;
    public const uint ShiftKey = 1u << 9;
    public const uint OptionKey = 1u << 11;
    public const uint ControlKey = 1u << 12;

    public static uint MapModifiers(KeyModifiers modifiers)
    {
        uint result = 0;
        if ((modifiers & KeyModifiers.Meta) != 0) result |= CmdKey;
        if ((modifiers & KeyModifiers.Shift) != 0) result |= ShiftKey;
        if ((modifiers & KeyModifiers.Alt) != 0) result |= OptionKey;
        if ((modifiers & KeyModifiers.Control) != 0) result |= ControlKey;
        return result;
    }

    public static bool TryMapKeyCode(PhysicalKey key, out uint keyCode)
    {
        keyCode = key switch
        {
            PhysicalKey.KeyA => 0x00,
            PhysicalKey.KeyS => 0x01,
            PhysicalKey.KeyD => 0x02,
            PhysicalKey.KeyF => 0x03,
            PhysicalKey.KeyH => 0x04,
            PhysicalKey.KeyG => 0x05,
            PhysicalKey.KeyZ => 0x06,
            PhysicalKey.KeyX => 0x07,
            PhysicalKey.KeyC => 0x08,
            PhysicalKey.KeyV => 0x09,
            PhysicalKey.KeyB => 0x0B,
            PhysicalKey.KeyQ => 0x0C,
            PhysicalKey.KeyW => 0x0D,
            PhysicalKey.KeyE => 0x0E,
            PhysicalKey.KeyR => 0x0F,
            PhysicalKey.KeyY => 0x10,
            PhysicalKey.KeyT => 0x11,
            PhysicalKey.Digit1 => 0x12,
            PhysicalKey.Digit2 => 0x13,
            PhysicalKey.Digit3 => 0x14,
            PhysicalKey.Digit4 => 0x15,
            PhysicalKey.Digit6 => 0x16,
            PhysicalKey.Digit5 => 0x17,
            PhysicalKey.Equal => 0x18,
            PhysicalKey.Digit9 => 0x19,
            PhysicalKey.Digit7 => 0x1A,
            PhysicalKey.Minus => 0x1B,
            PhysicalKey.Digit8 => 0x1C,
            PhysicalKey.Digit0 => 0x1D,
            PhysicalKey.BracketRight => 0x1E,
            PhysicalKey.KeyO => 0x1F,
            PhysicalKey.KeyU => 0x20,
            PhysicalKey.BracketLeft => 0x21,
            PhysicalKey.KeyI => 0x22,
            PhysicalKey.KeyP => 0x23,
            PhysicalKey.Enter => 0x24,
            PhysicalKey.KeyL => 0x25,
            PhysicalKey.KeyJ => 0x26,
            PhysicalKey.Quote => 0x27,
            PhysicalKey.KeyK => 0x28,
            PhysicalKey.Semicolon => 0x29,
            PhysicalKey.Backslash => 0x2A,
            PhysicalKey.Comma => 0x2B,
            PhysicalKey.Slash => 0x2C,
            PhysicalKey.KeyN => 0x2D,
            PhysicalKey.KeyM => 0x2E,
            PhysicalKey.Period => 0x2F,
            PhysicalKey.Tab => 0x30,
            PhysicalKey.Space => 0x31,
            PhysicalKey.Backquote => 0x32,
            PhysicalKey.Backspace => 0x33,
            PhysicalKey.Escape => 0x35,
            PhysicalKey.F1 => 0x7A,
            PhysicalKey.F2 => 0x78,
            PhysicalKey.F3 => 0x63,
            PhysicalKey.F4 => 0x76,
            PhysicalKey.F5 => 0x60,
            PhysicalKey.F6 => 0x61,
            PhysicalKey.F7 => 0x62,
            PhysicalKey.F8 => 0x64,
            PhysicalKey.F9 => 0x65,
            PhysicalKey.F10 => 0x6D,
            PhysicalKey.F11 => 0x67,
            PhysicalKey.F12 => 0x6F,
            PhysicalKey.Delete => 0x75,
            PhysicalKey.Home => 0x73,
            PhysicalKey.End => 0x77,
            PhysicalKey.PageUp => 0x74,
            PhysicalKey.PageDown => 0x79,
            PhysicalKey.ArrowLeft => 0x7B,
            PhysicalKey.ArrowRight => 0x7C,
            PhysicalKey.ArrowDown => 0x7D,
            PhysicalKey.ArrowUp => 0x7E,
            _ => uint.MaxValue,
        };
        return keyCode != uint.MaxValue;
    }
}
