using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.X11;

// 本目录（Input/）只含与 Xlib 无关的纯逻辑：由测试以源码链接方式在任何系统上编译运行，不能引用 Interop/ 中的 P/Invoke。

/// <summary>
/// X11 全局快捷键（<c>XGrabKey</c>）的纯逻辑映射（design/59，D95）：<see cref="KeyModifiers"/> → X 修饰键掩码、
/// <see cref="PhysicalKey"/> → keysym（再由 <c>XKeysymToKeycode</c> 换成当前键盘映射下的 keycode），
/// 以及 keysym 查不到时按 evdev 布局反查 keycode 的兜底。
/// </summary>
internal static class X11HotKeyLogic
{
    // X.h 的修饰键掩码（与 Interop/Xlib 中的常量相同；这里重复定义以保持本目录不依赖 P/Invoke）
    public const uint ShiftMask = 1 << 0, LockMask = 1 << 1, ControlMask = 1 << 2, Mod1Mask = 1 << 3, Mod2Mask = 1 << 4,
        Mod4Mask = 1 << 6, Mod5Mask = 1 << 7;

    /// <summary>参与匹配的修饰键：Shift / Control / Alt（Mod1）/ Super（Mod4）/ AltGr（Mod5）。CapsLock（Lock）与 NumLock（Mod2）被忽略。</summary>
    public const uint RelevantModifiers = ShiftMask | ControlMask | Mod1Mask | Mod4Mask | Mod5Mask;

    /// <summary>
    /// 每个快捷键都要以这四种「锁定键」变体各抓取一次：被动抓取要求修饰键状态完全相等，
    /// 否则打开 CapsLock 或 NumLock 后快捷键就不再触发。
    /// </summary>
    public static readonly uint[] LockVariants = { 0, LockMask, Mod2Mask, LockMask | Mod2Mask };

    /// <summary>KeyModifiers → X 修饰键掩码（Alt → Mod1、Meta → Mod4/Super、AltGraph → Mod5，均为常见 XKB 默认映射）。</summary>
    public static uint MapModifiers(KeyModifiers modifiers)
    {
        uint result = 0;
        if ((modifiers & KeyModifiers.Shift) != 0) result |= ShiftMask;
        if ((modifiers & KeyModifiers.Control) != 0) result |= ControlMask;
        if ((modifiers & KeyModifiers.Alt) != 0) result |= Mod1Mask;
        if ((modifiers & KeyModifiers.Meta) != 0) result |= Mod4Mask;
        if ((modifiers & KeyModifiers.AltGraph) != 0) result |= Mod5Mask;
        return result;
    }

    /// <summary>按键事件的 state → 只保留参与匹配的修饰键（去掉 CapsLock / NumLock 与鼠标按钮位）。</summary>
    public static uint NormalizeState(uint state) => state & RelevantModifiers;

    /// <summary>
    /// 物理键 → 美式布局下该位置的 keysym（字母取小写 keysym，<c>XKeysymToKeycode</c> 对大小写都能找到同一个键）。
    /// 没有稳定 keysym 的键（ISO / JIS 附加键）返回 false，由 <see cref="TryGetEvdevKeycode"/> 兜底。
    /// </summary>
    public static bool TryMapKeysym(PhysicalKey key, out ulong keysym)
    {
        keysym = 0;
        if (key is >= PhysicalKey.KeyA and <= PhysicalKey.KeyZ)
            keysym = (ulong)('a' + (key - PhysicalKey.KeyA));
        else if (key is >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9)
            keysym = (ulong)('0' + (key - PhysicalKey.Digit0));
        else if (key is >= PhysicalKey.F1 and <= PhysicalKey.F12)
            keysym = X11Keysyms.XK_F1 + (ulong)(key - PhysicalKey.F1);
        else if (key is >= PhysicalKey.F13 and <= PhysicalKey.F24)
            keysym = X11Keysyms.XK_F1 + 12 + (ulong)(key - PhysicalKey.F13);
        else if (key is >= PhysicalKey.Numpad0 and <= PhysicalKey.Numpad9)
            keysym = X11Keysyms.XK_KP_0 + (ulong)(key - PhysicalKey.Numpad0);
        else
        {
            keysym = key switch
            {
                PhysicalKey.Space => 0x20,
                PhysicalKey.Enter => X11Keysyms.XK_Return,
                PhysicalKey.Tab => X11Keysyms.XK_Tab,
                PhysicalKey.Escape => X11Keysyms.XK_Escape,
                PhysicalKey.Backspace => X11Keysyms.XK_BackSpace,
                PhysicalKey.Delete => X11Keysyms.XK_Delete,
                PhysicalKey.Insert => X11Keysyms.XK_Insert,
                PhysicalKey.Home => X11Keysyms.XK_Home,
                PhysicalKey.End => X11Keysyms.XK_End,
                PhysicalKey.PageUp => X11Keysyms.XK_Prior,
                PhysicalKey.PageDown => X11Keysyms.XK_Next,
                PhysicalKey.ArrowLeft => X11Keysyms.XK_Left,
                PhysicalKey.ArrowUp => X11Keysyms.XK_Up,
                PhysicalKey.ArrowRight => X11Keysyms.XK_Right,
                PhysicalKey.ArrowDown => X11Keysyms.XK_Down,
                PhysicalKey.PrintScreen => X11Keysyms.XK_Print,
                PhysicalKey.Pause => X11Keysyms.XK_Pause,
                PhysicalKey.ScrollLock => X11Keysyms.XK_Scroll_Lock,
                PhysicalKey.NumLock => X11Keysyms.XK_Num_Lock,
                PhysicalKey.CapsLock => X11Keysyms.XK_Caps_Lock,
                PhysicalKey.ContextMenu => X11Keysyms.XK_Menu,
                PhysicalKey.Minus => 0x2D,
                PhysicalKey.Equal => 0x3D,
                PhysicalKey.BracketLeft => 0x5B,
                PhysicalKey.BracketRight => 0x5D,
                PhysicalKey.Backslash => 0x5C,
                PhysicalKey.Semicolon => 0x3B,
                PhysicalKey.Quote => 0x27,
                PhysicalKey.Backquote => 0x60,
                PhysicalKey.Comma => 0x2C,
                PhysicalKey.Period => 0x2E,
                PhysicalKey.Slash => 0x2F,
                PhysicalKey.NumpadAdd => X11Keysyms.XK_KP_Add,
                PhysicalKey.NumpadSubtract => X11Keysyms.XK_KP_Subtract,
                PhysicalKey.NumpadMultiply => X11Keysyms.XK_KP_Multiply,
                PhysicalKey.NumpadDivide => X11Keysyms.XK_KP_Divide,
                PhysicalKey.NumpadDecimal => X11Keysyms.XK_KP_Decimal,
                PhysicalKey.NumpadEnter => X11Keysyms.XK_KP_Enter,
                PhysicalKey.NumpadEqual => X11Keysyms.XK_KP_Equal,
                PhysicalKey.NumpadComma => X11Keysyms.XK_KP_Separator,
                PhysicalKey.ShiftLeft => X11Keysyms.XK_Shift_L,
                PhysicalKey.ShiftRight => X11Keysyms.XK_Shift_R,
                PhysicalKey.ControlLeft => X11Keysyms.XK_Control_L,
                PhysicalKey.ControlRight => X11Keysyms.XK_Control_R,
                PhysicalKey.AltLeft => X11Keysyms.XK_Alt_L,
                PhysicalKey.AltRight => X11Keysyms.XK_Alt_R,
                PhysicalKey.MetaLeft => X11Keysyms.XK_Super_L,
                PhysicalKey.MetaRight => X11Keysyms.XK_Super_R,
                _ => 0UL,
            };
        }
        return keysym != 0;
    }

    static readonly uint[] EvdevKeycodes = BuildEvdevKeycodes();

    static uint[] BuildEvdevKeycodes()
    {
        var table = new uint[(int)PhysicalKeys.Last + 1];
        // 由 X11KeyCodes（keycode → 物理键）反查；同一物理键出现多次时取最小 keycode
        for (uint keycode = 255; keycode >= 8; keycode--)
        {
            var key = X11KeyCodes.Get(keycode);
            if (key != PhysicalKey.Unknown && (int)key < table.Length) table[(int)key] = keycode;
        }
        return table;
    }

    /// <summary>
    /// 物理键 → evdev 布局（现代 Xorg / XWayland 的 <c>xkb keycodes "evdev"</c>，keycode = evdev 码 + 8）下的 keycode。
    /// 仅在 keysym 路径失败（键盘映射里找不到该 keysym，或没有 keysym 的 ISO/JIS 键）时使用。
    /// </summary>
    public static bool TryGetEvdevKeycode(PhysicalKey key, out uint keycode)
    {
        int index = (int)key;
        keycode = index > 0 && index < EvdevKeycodes.Length ? EvdevKeycodes[index] : 0;
        return keycode != 0;
    }
}

/// <summary>
/// 进程内已抓取的全局快捷键表（纯逻辑）：按 (keycode, 修饰键) 去重、匹配根窗口 KeyPress，并抑制按住不放时的自动重复。
/// 与 Win32 <c>RegisterHotKey</c> / Carbon <c>RegisterEventHotKey</c> 一致，同一组合在进程内只能注册一次。
/// </summary>
internal sealed class X11HotKeyTable<T> where T : class
{
    readonly Dictionary<ulong, T> _entries = new();
    readonly HashSet<uint> _pressed = new();

    static ulong Key(uint keycode, uint modifiers) => ((ulong)keycode << 32) | X11HotKeyLogic.NormalizeState(modifiers);

    public int Count => _entries.Count;

    public bool Contains(uint keycode, uint modifiers) => _entries.ContainsKey(Key(keycode, modifiers));

    /// <summary>登记一个组合；已存在时返回 false。</summary>
    public bool TryAdd(uint keycode, uint modifiers, T value)
    {
        ulong k = Key(keycode, modifiers);
        if (_entries.ContainsKey(k)) return false;
        _entries[k] = value;
        return true;
    }

    public bool Remove(uint keycode, uint modifiers)
    {
        _pressed.Remove(keycode);
        return _entries.Remove(Key(keycode, modifiers));
    }

    public void Clear()
    {
        _entries.Clear();
        _pressed.Clear();
    }

    /// <summary>
    /// 处理被动抓取送到根窗口的 KeyPress：匹配到组合且不是自动重复时返回对应条目。
    /// 同一个键在 KeyRelease 之前的后续 KeyPress（可检测自动重复下的重复按下）返回 null。
    /// </summary>
    public T? OnKeyPress(uint keycode, uint state)
    {
        if (!_entries.TryGetValue(Key(keycode, state), out var value)) return null;
        return _pressed.Add(keycode) ? value : null;
    }

    /// <summary>KeyRelease：结束该键的按下状态。返回该键之前是否处于按下（即是否属于某个快捷键）。</summary>
    public bool OnKeyRelease(uint keycode) => _pressed.Remove(keycode);
}
