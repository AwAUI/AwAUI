using System;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>macOS 虚拟键码（Carbon kVK_*）→ 物理键。</summary>
internal static class KeyMap
{
    // Carbon 虚拟键码为 7 位；未分配的槽及范围外的码均为 Unknown。
    static ReadOnlySpan<PhysicalKey> Map =>
    [
        /* 0x00 */ PhysicalKey.KeyA, PhysicalKey.KeyS, PhysicalKey.KeyD, PhysicalKey.KeyF,
        /* 0x04 */ PhysicalKey.KeyH, PhysicalKey.KeyG, PhysicalKey.KeyZ, PhysicalKey.KeyX,
        /* 0x08 */ PhysicalKey.KeyC, PhysicalKey.KeyV, PhysicalKey.IntlBackslash, PhysicalKey.KeyB,
        /* 0x0C */ PhysicalKey.KeyQ, PhysicalKey.KeyW, PhysicalKey.KeyE, PhysicalKey.KeyR,
        /* 0x10 */ PhysicalKey.KeyY, PhysicalKey.KeyT, PhysicalKey.Digit1, PhysicalKey.Digit2,
        /* 0x14 */ PhysicalKey.Digit3, PhysicalKey.Digit4, PhysicalKey.Digit6, PhysicalKey.Digit5,
        /* 0x18 */ PhysicalKey.Equal, PhysicalKey.Digit9, PhysicalKey.Digit7, PhysicalKey.Minus,
        /* 0x1C */ PhysicalKey.Digit8, PhysicalKey.Digit0, PhysicalKey.BracketRight, PhysicalKey.KeyO,
        /* 0x20 */ PhysicalKey.KeyU, PhysicalKey.BracketLeft, PhysicalKey.KeyI, PhysicalKey.KeyP,
        /* 0x24 */ PhysicalKey.Enter, PhysicalKey.KeyL, PhysicalKey.KeyJ, PhysicalKey.Quote,
        /* 0x28 */ PhysicalKey.KeyK, PhysicalKey.Semicolon, PhysicalKey.Backslash, PhysicalKey.Comma,
        /* 0x2C */ PhysicalKey.Slash, PhysicalKey.KeyN, PhysicalKey.KeyM, PhysicalKey.Period,
        /* 0x30 */ PhysicalKey.Tab, PhysicalKey.Space, PhysicalKey.Backquote, PhysicalKey.Backspace,
        /* 0x34 */ PhysicalKey.Unknown, PhysicalKey.Escape, PhysicalKey.MetaRight, PhysicalKey.MetaLeft,
        /* 0x38 */ PhysicalKey.ShiftLeft, PhysicalKey.CapsLock, PhysicalKey.AltLeft, PhysicalKey.ControlLeft,
        /* 0x3C */ PhysicalKey.ShiftRight, PhysicalKey.AltRight, PhysicalKey.ControlRight, PhysicalKey.Unknown,
        /* 0x40 */ PhysicalKey.F17, PhysicalKey.NumpadDecimal, PhysicalKey.Unknown, PhysicalKey.NumpadMultiply,
        /* 0x44 */ PhysicalKey.Unknown, PhysicalKey.NumpadAdd, PhysicalKey.Unknown, PhysicalKey.NumLock,
        /* 0x48 */ PhysicalKey.Unknown, PhysicalKey.Unknown, PhysicalKey.Unknown, PhysicalKey.NumpadDivide,
        /* 0x4C */ PhysicalKey.NumpadEnter, PhysicalKey.Unknown, PhysicalKey.NumpadSubtract, PhysicalKey.F18,
        /* 0x50 */ PhysicalKey.F19, PhysicalKey.NumpadEqual, PhysicalKey.Numpad0, PhysicalKey.Numpad1,
        /* 0x54 */ PhysicalKey.Numpad2, PhysicalKey.Numpad3, PhysicalKey.Numpad4, PhysicalKey.Numpad5,
        /* 0x58 */ PhysicalKey.Numpad6, PhysicalKey.Numpad7, PhysicalKey.F20, PhysicalKey.Numpad8,
        /* 0x5C */ PhysicalKey.Numpad9, PhysicalKey.IntlYen, PhysicalKey.IntlRo, PhysicalKey.NumpadComma,
        /* 0x60 */ PhysicalKey.F5, PhysicalKey.F6, PhysicalKey.F7, PhysicalKey.F3,
        /* 0x64 */ PhysicalKey.F8, PhysicalKey.F9, PhysicalKey.Unknown, PhysicalKey.F11,
        /* 0x68 */ PhysicalKey.Unknown, PhysicalKey.F13, PhysicalKey.F16, PhysicalKey.F14,
        /* 0x6C */ PhysicalKey.Unknown, PhysicalKey.F10, PhysicalKey.ContextMenu, PhysicalKey.F12,
        /* 0x70 */ PhysicalKey.Unknown, PhysicalKey.F15, PhysicalKey.Insert, PhysicalKey.Home,
        /* 0x74 */ PhysicalKey.PageUp, PhysicalKey.Delete, PhysicalKey.F4, PhysicalKey.End,
        /* 0x78 */ PhysicalKey.F2, PhysicalKey.PageDown, PhysicalKey.F1, PhysicalKey.ArrowLeft,
        /* 0x7C */ PhysicalKey.ArrowRight, PhysicalKey.ArrowDown, PhysicalKey.ArrowUp, PhysicalKey.Unknown,
    ];

    public static PhysicalKey Get(ushort keyCode) => keyCode < Map.Length ? Map[keyCode] : PhysicalKey.Unknown;

    /// <summary>
    /// 逻辑键（W3C <c>KeyboardEvent.key</c>）：非字符键取键名；字符键取 NSEvent 的 <c>characters</c>（含 Shift 与 Option 的效果，
    /// 死键时为空串 → <c>"Dead"</c>），按住 Ctrl / ⌘ 时取 <c>charactersIgnoringModifiers</c>（只保留 Shift 的效果），
    /// 与 Chromium 在 macOS 上的行为一致。功能键私用区字符（U+F700–U+F8FF）与控制字符不作为键值。
    /// </summary>
    public static string LogicalKey(PhysicalKey key, string? characters, string? charactersIgnoringModifiers, KeyModifiers modifiers)
    {
        if (KeyValues.NamedKey(key) is { } named) return named;
        bool command = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        string? value = command ? charactersIgnoringModifiers : characters;
        if (!command && characters is { Length: 0 }) return KeyValues.Dead;
        if (Usable(value)) return value!;
        if (Usable(charactersIgnoringModifiers)) return charactersIgnoringModifiers!;
        return KeyValues.FromPhysicalKey(key, modifiers);
    }

    static bool Usable(string? s)
    {
        if (string.IsNullOrEmpty(s) || s!.Length > KeyValues.MaxLength) return false;
        foreach (char c in s)
            if (c < 0x20 || c == 0x7F || (c >= 0xF700 && c <= 0xF8FF)) return false;
        return true;
    }

    public static KeyModifiers Modifiers(ulong flags)
    {
        var m = KeyModifiers.None;
        if ((flags & (1 << 17)) != 0) m |= KeyModifiers.Shift;
        if ((flags & (1 << 18)) != 0) m |= KeyModifiers.Control;
        if ((flags & (1 << 19)) != 0) m |= KeyModifiers.Alt;
        if ((flags & (1 << 20)) != 0) m |= KeyModifiers.Meta;
        return m;
    }
}
