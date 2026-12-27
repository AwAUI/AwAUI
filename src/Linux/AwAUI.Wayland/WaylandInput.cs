using System;
using System.Globalization;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.Wayland;

/// <summary>
/// Wayland input mapping: evdev scancodes to <see cref="PhysicalKey"/>, Linux pointer buttons,
/// <c>wl_pointer.axis</c> wheel/touchpad translation, and <c>libxkbcommon</c> keymap/state wrapper.
/// </summary>
internal static unsafe class WaylandInput
{
    public const uint BTN_LEFT = 0x110;
    public const uint BTN_RIGHT = 0x111;
    public const uint BTN_MIDDLE = 0x112;
    public const uint BTN_SIDE = 0x113;
    public const uint BTN_EXTRA = 0x114;

    static readonly PhysicalKey[] EvdevTable = BuildEvdevTable();

    static PhysicalKey[] BuildEvdevTable()
    {
        var t = new PhysicalKey[256];
        t[1] = PhysicalKey.Escape;
        t[2] = PhysicalKey.Digit1; t[3] = PhysicalKey.Digit2; t[4] = PhysicalKey.Digit3; t[5] = PhysicalKey.Digit4;
        t[6] = PhysicalKey.Digit5; t[7] = PhysicalKey.Digit6; t[8] = PhysicalKey.Digit7; t[9] = PhysicalKey.Digit8;
        t[10] = PhysicalKey.Digit9; t[11] = PhysicalKey.Digit0;
        t[12] = PhysicalKey.Minus; t[13] = PhysicalKey.Equal; t[14] = PhysicalKey.Backspace; t[15] = PhysicalKey.Tab;
        t[16] = PhysicalKey.KeyQ; t[17] = PhysicalKey.KeyW; t[18] = PhysicalKey.KeyE; t[19] = PhysicalKey.KeyR;
        t[20] = PhysicalKey.KeyT; t[21] = PhysicalKey.KeyY; t[22] = PhysicalKey.KeyU; t[23] = PhysicalKey.KeyI;
        t[24] = PhysicalKey.KeyO; t[25] = PhysicalKey.KeyP;
        t[26] = PhysicalKey.BracketLeft; t[27] = PhysicalKey.BracketRight; t[28] = PhysicalKey.Enter;
        t[29] = PhysicalKey.ControlLeft;
        t[30] = PhysicalKey.KeyA; t[31] = PhysicalKey.KeyS; t[32] = PhysicalKey.KeyD; t[33] = PhysicalKey.KeyF;
        t[34] = PhysicalKey.KeyG; t[35] = PhysicalKey.KeyH; t[36] = PhysicalKey.KeyJ; t[37] = PhysicalKey.KeyK;
        t[38] = PhysicalKey.KeyL;
        t[39] = PhysicalKey.Semicolon; t[40] = PhysicalKey.Quote; t[41] = PhysicalKey.Backquote;
        t[42] = PhysicalKey.ShiftLeft; t[43] = PhysicalKey.Backslash;
        t[44] = PhysicalKey.KeyZ; t[45] = PhysicalKey.KeyX; t[46] = PhysicalKey.KeyC; t[47] = PhysicalKey.KeyV;
        t[48] = PhysicalKey.KeyB; t[49] = PhysicalKey.KeyN; t[50] = PhysicalKey.KeyM;
        t[51] = PhysicalKey.Comma; t[52] = PhysicalKey.Period; t[53] = PhysicalKey.Slash; t[54] = PhysicalKey.ShiftRight;
        t[55] = PhysicalKey.NumpadMultiply;
        t[56] = PhysicalKey.AltLeft; t[57] = PhysicalKey.Space; t[58] = PhysicalKey.CapsLock;
        t[59] = PhysicalKey.F1; t[60] = PhysicalKey.F2; t[61] = PhysicalKey.F3; t[62] = PhysicalKey.F4;
        t[63] = PhysicalKey.F5; t[64] = PhysicalKey.F6; t[65] = PhysicalKey.F7; t[66] = PhysicalKey.F8;
        t[67] = PhysicalKey.F9; t[68] = PhysicalKey.F10; t[87] = PhysicalKey.F11; t[88] = PhysicalKey.F12;
        t[69] = PhysicalKey.NumLock; t[70] = PhysicalKey.ScrollLock;
        t[71] = PhysicalKey.Numpad7; t[72] = PhysicalKey.Numpad8; t[73] = PhysicalKey.Numpad9; t[74] = PhysicalKey.NumpadSubtract;
        t[75] = PhysicalKey.Numpad4; t[76] = PhysicalKey.Numpad5; t[77] = PhysicalKey.Numpad6; t[78] = PhysicalKey.NumpadAdd;
        t[79] = PhysicalKey.Numpad1; t[80] = PhysicalKey.Numpad2; t[81] = PhysicalKey.Numpad3; t[82] = PhysicalKey.Numpad0;
        t[83] = PhysicalKey.NumpadDecimal;
        t[86] = PhysicalKey.IntlBackslash; t[89] = PhysicalKey.IntlRo;
        t[96] = PhysicalKey.NumpadEnter; t[97] = PhysicalKey.ControlRight; t[98] = PhysicalKey.NumpadDivide;
        t[99] = PhysicalKey.PrintScreen; t[100] = PhysicalKey.AltRight;
        t[102] = PhysicalKey.Home; t[103] = PhysicalKey.ArrowUp; t[104] = PhysicalKey.PageUp;
        t[105] = PhysicalKey.ArrowLeft; t[106] = PhysicalKey.ArrowRight; t[107] = PhysicalKey.End;
        t[108] = PhysicalKey.ArrowDown; t[109] = PhysicalKey.PageDown; t[110] = PhysicalKey.Insert; t[111] = PhysicalKey.Delete;
        t[117] = PhysicalKey.NumpadEqual; t[119] = PhysicalKey.Pause; t[121] = PhysicalKey.NumpadComma;
        t[124] = PhysicalKey.IntlYen;
        t[125] = PhysicalKey.MetaLeft; t[126] = PhysicalKey.MetaRight; t[127] = PhysicalKey.ContextMenu;
        for (int i = 0; i < 12; i++) t[183 + i] = (PhysicalKey)((int)PhysicalKey.F13 + i);
        return t;
    }

    /// <summary>Maps a Linux evdev keycode (as sent by <c>wl_keyboard.key</c>) to <see cref="PhysicalKey"/>.</summary>
    public static PhysicalKey EvdevToPhysicalKey(uint evdevCode) =>
        evdevCode < (uint)EvdevTable.Length ? EvdevTable[evdevCode] : PhysicalKey.Unknown;

    /// <summary>Maps an XKB keycode (<c>evdev + 8</c>) to <see cref="PhysicalKey"/>.</summary>
    public static PhysicalKey XkbKeycodeToPhysicalKey(uint xkbKeycode) =>
        xkbKeycode >= 8 ? EvdevToPhysicalKey(xkbKeycode - 8) : PhysicalKey.Unknown;

    /// <summary>Maps a Linux <c>input-event-codes.h</c> button code to <see cref="PointerButtons"/>.</summary>
    public static PointerButtons MapPointerButton(uint linuxButton) => linuxButton switch
    {
        BTN_LEFT => PointerButtons.Left,
        BTN_RIGHT => PointerButtons.Right,
        BTN_MIDDLE => PointerButtons.Middle,
        BTN_SIDE => PointerButtons.X1,
        BTN_EXTRA => PointerButtons.X2,
        _ => PointerButtons.None,
    };

    /// <summary>Converts Wayland/XKB modifier masks into <see cref="KeyModifiers"/>.</summary>
    public static KeyModifiers MapModifiers(
        uint depressed,
        uint latched,
        uint locked,
        uint shiftMask,
        uint ctrlMask,
        uint altMask,
        uint metaMask,
        uint altGrMask)
    {
        uint effective = depressed | latched | locked;
        var m = KeyModifiers.None;
        if ((effective & shiftMask) != 0) m |= KeyModifiers.Shift;
        if ((effective & ctrlMask) != 0) m |= KeyModifiers.Control;
        if ((effective & altMask) != 0) m |= KeyModifiers.Alt;
        if ((effective & metaMask) != 0) m |= KeyModifiers.Meta;
        if ((effective & altGrMask) != 0) m |= KeyModifiers.AltGraph;
        return m;
    }

    /// <summary>
    /// Converts a Wayland <c>wl_pointer.axis</c> sample into a <see cref="RawPointerEvent"/>.
    /// Wayland reports positive values for scrolling down/right, whereas AwAUI's <see cref="RawPointerEvent.CreateWheel"/>
    /// uses positive values for scrolling up/left (content moving down/right).
    /// </summary>
    public static RawPointerEvent MapAxisWheel(
        Point position,
        uint axis,
        double value,
        uint? axisSource,
        int? discreteSteps,
        int? value120,
        PointerButtons buttons,
        KeyModifiers modifiers,
        TimeSpan timestamp,
        ScrollPhase phase = ScrollPhase.None)
    {
        bool isHorizontal = axis == WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL;
        bool isWheel = axisSource is null or WaylandNative.WL_POINTER_AXIS_SOURCE_WHEEL or WaylandNative.WL_POINTER_AXIS_SOURCE_WHEEL_TILT;

        float delta;
        WheelDeltaMode mode;
        bool precise;

        if (isWheel)
        {
            mode = WheelDeltaMode.Line;
            precise = false;
            if (value120 is int v120 && v120 != 0)
            {
                float notches = -v120 / 120f;
                delta = WheelDeltas.NotchesToPixels(notches, WheelDeltas.DefaultLinesPerNotch);
            }
            else if (discreteSteps is int steps && steps != 0)
            {
                delta = WheelDeltas.NotchesToPixels(-steps, WheelDeltas.DefaultLinesPerNotch);
            }
            else
            {
                // Standard Wayland mouse wheel reports ~10 or 15 per notch; normalize 15.0 -> 1 notch if no discrete event.
                float notches = float.IsNaN((float)value) || float.IsInfinity((float)value) ? 0f : -(float)(value / 15.0);
                delta = WheelDeltas.NotchesToPixels(notches, WheelDeltas.DefaultLinesPerNotch);
            }
        }
        else
        {
            // Finger (touchpad) or continuous scroll: Wayland reports surface-local logical pixels.
            mode = WheelDeltaMode.Pixel;
            precise = true;
            delta = float.IsNaN((float)value) || float.IsInfinity((float)value) ? 0f : WheelDeltas.Sanitize(-(float)value);
        }

        float dx = isHorizontal ? delta : 0f;
        float dy = isHorizontal ? 0f : delta;
        PointerType device = axisSource == WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER ? PointerType.Touch : PointerType.Mouse;
        return RawPointerEvent.CreateWheel(
            position,
            dx,
            dy,
            mode,
            precise,
            phase,
            ScrollPhase.None,
            buttons,
            modifiers,
            timestamp,
            device);
    }

    /// <summary>Converts a combined vertical + horizontal Wayland <c>wl_pointer.frame</c> axis sample into a single wheel event.</summary>
    internal static RawPointerEvent MapCombinedAxisWheel(
        Point position,
        in WaylandCombinedAxisEvent axisEvent,
        uint? axisSource,
        PointerButtons buttons,
        KeyModifiers modifiers)
    {
        bool isWheel = axisSource is null or WaylandNative.WL_POINTER_AXIS_SOURCE_WHEEL or WaylandNative.WL_POINTER_AXIS_SOURCE_WHEEL_TILT;
        WheelDeltaMode mode = isWheel ? WheelDeltaMode.Line : WheelDeltaMode.Pixel;
        bool precise = !isWheel;
        float dx = ComputeAxisDelta(axisEvent.HorizontalValue, axisEvent.HorizontalDiscrete, axisEvent.HorizontalValue120, isWheel);
        float dy = ComputeAxisDelta(axisEvent.VerticalValue, axisEvent.VerticalDiscrete, axisEvent.VerticalValue120, isWheel);
        PointerType device = axisSource == WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER ? PointerType.Touch : PointerType.Mouse;
        return RawPointerEvent.CreateWheel(
            position,
            dx,
            dy,
            mode,
            precise,
            axisEvent.Phase,
            ScrollPhase.None,
            buttons,
            modifiers,
            axisEvent.Timestamp,
            device);
    }

    static float ComputeAxisDelta(double value, int? discreteSteps, int? value120, bool isWheel)
    {
        if (isWheel)
        {
            if (value120 is int v120 && v120 != 0)
                return WheelDeltas.NotchesToPixels(-v120 / 120f, WheelDeltas.DefaultLinesPerNotch);
            if (discreteSteps is int steps && steps != 0)
                return WheelDeltas.NotchesToPixels(-steps, WheelDeltas.DefaultLinesPerNotch);
            float notches = float.IsNaN((float)value) || float.IsInfinity((float)value) ? 0f : -(float)(value / 15.0);
            return WheelDeltas.NotchesToPixels(notches, WheelDeltas.DefaultLinesPerNotch);
        }
        return float.IsNaN((float)value) || float.IsInfinity((float)value) ? 0f : WheelDeltas.Sanitize(-(float)value);
    }

    /// <summary>Maps an XKB keysym (and optional UTF-8 text) to a W3C <c>KeyboardEvent.key</c> string.</summary>
    public static string? WaylandKeysymToKeyValue(uint keysym, string? utf8)
    {
        if (keysym >= 0x20 && keysym <= 0x7E) return ((char)keysym).ToString();
        if (keysym >= 0xA0 && keysym <= 0xFF) return ((char)keysym).ToString();
        if (keysym >= 0x01000100 && keysym <= 0x0110FFFF)
        {
            int cp = (int)(keysym - 0x01000000);
            if (cp >= 0xD800 && cp <= 0xDFFF) return null;
            var s = char.ConvertFromUtf32(cp);
            return KeyValues.IsCharacter(s) ? s : null;
        }
        if (keysym >= 0xFE50 && keysym <= 0xFE93) return KeyValues.Dead;
        if (keysym >= 0xFFBE && keysym <= 0xFFE0) return "F" + ((int)(keysym - 0xFFBE) + 1).ToString(CultureInfo.InvariantCulture);
        if (keysym >= 0xFFB0 && keysym <= 0xFFB9) return ((char)('0' + (int)(keysym - 0xFFB0))).ToString();

        switch (keysym)
        {
            case 0xFF08: return KeyValues.Backspace;
            case 0xFF09: case 0xFE20: case 0xFF89: return KeyValues.Tab;
            case 0xFF0B: case 0xFF9D: return "Clear";
            case 0xFF0D: case 0xFF8D: return KeyValues.Enter;
            case 0xFF13: return "Pause";
            case 0xFF14: return "ScrollLock";
            case 0xFF1B: return KeyValues.Escape;
            case 0xFF50: case 0xFF95: return "Home";
            case 0xFF51: case 0xFF96: return "ArrowLeft";
            case 0xFF52: case 0xFF97: return "ArrowUp";
            case 0xFF53: case 0xFF98: return "ArrowRight";
            case 0xFF54: case 0xFF99: return "ArrowDown";
            case 0xFF55: case 0xFF9A: return "PageUp";
            case 0xFF56: case 0xFF9B: return "PageDown";
            case 0xFF57: case 0xFF9C: return "End";
            case 0xFF61: return "PrintScreen";
            case 0xFF63: case 0xFF9E: return "Insert";
            case 0xFF67: return "ContextMenu";
            case 0xFF7F: return "NumLock";
            case 0xFF80: return KeyValues.Space;
            case 0xFFBD: return "=";
            case 0xFFAA: return "*";
            case 0xFFAB: return "+";
            case 0xFFAC: return ",";
            case 0xFFAD: return "-";
            case 0xFFAE: return ".";
            case 0xFFAF: return "/";
            case 0xFF9F: case 0xFFFF: return KeyValues.Delete;
            case 0xFFE1: case 0xFFE2: return "Shift";
            case 0xFFE3: case 0xFFE4: return "Control";
            case 0xFFE5: return "CapsLock";
            case 0xFFE7: case 0xFFE8: case 0xFFEB: case 0xFFEC: case 0xFFED: case 0xFFEE: return "Meta";
            case 0xFFE9: case 0xFFEA: return "Alt";
            case 0xFE03: return KeyValues.AltGraph;
        }

        if (utf8 is not null && KeyValues.IsCharacter(utf8)) return utf8;
        return null;
    }
}

/// <summary>Manages <c>libxkbcommon</c> context, keymap, and modifier/character state for a Wayland seat.</summary>
internal sealed unsafe class WaylandXkbState : IDisposable
{
    IntPtr _context;
    IntPtr _keymap;
    IntPtr _state;

    uint _shiftMask;
    uint _ctrlMask;
    uint _altMask;
    uint _metaMask;
    uint _altGrMask;

    public KeyModifiers Modifiers { get; private set; }

    public bool LoadKeymapFromMemory(IntPtr mapPtr, uint size)
    {
        if (mapPtr == IntPtr.Zero || size == 0) return false;
        try
        {
            if (_context == IntPtr.Zero)
                _context = WaylandNative.xkb_context_new(0);
            if (_context == IntPtr.Zero) return false;

            IntPtr keymap = WaylandNative.xkb_keymap_new_from_string(
                _context, (byte*)mapPtr, WaylandNative.XKB_KEYMAP_FORMAT_TEXT_V1, 0);
            if (keymap == IntPtr.Zero) return false;

            IntPtr state = WaylandNative.xkb_state_new(keymap);
            if (state == IntPtr.Zero)
            {
                WaylandNative.xkb_keymap_unref(keymap);
                return false;
            }

            if (_state != IntPtr.Zero) WaylandNative.xkb_state_unref(_state);
            if (_keymap != IntPtr.Zero) WaylandNative.xkb_keymap_unref(_keymap);
            _keymap = keymap;
            _state = state;

            _shiftMask = GetModMask("Shift");
            _ctrlMask = GetModMask("Control");
            _altMask = GetModMask("Mod1");
            _metaMask = GetModMask("Mod4");
            _altGrMask = GetModMask("Mod5");
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    uint GetModMask(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            uint idx = WaylandNative.xkb_keymap_mod_get_index(_keymap, p);
            return idx < 32 ? (1u << (int)idx) : 0u;
        }
    }

    public void UpdateModifiers(uint depressed, uint latched, uint locked, uint group)
    {
        if (_state != IntPtr.Zero)
        {
            WaylandNative.xkb_state_update_mask(_state, depressed, latched, locked, 0, 0, group);
        }
        Modifiers = WaylandInput.MapModifiers(depressed, latched, locked, _shiftMask, _ctrlMask, _altMask, _metaMask, _altGrMask);
    }

    public bool KeyRepeats(uint evdevKeycode) =>
        _keymap != IntPtr.Zero && WaylandNative.xkb_keymap_key_repeats(_keymap, evdevKeycode + 8) != 0;

    internal uint KeySym(uint evdevKeycode) => _state == IntPtr.Zero ? 0 :
        WaylandNative.xkb_state_key_get_one_sym(_state, evdevKeycode + 8);

    public (string? logicalKey, string? utf8Text) TranslateKey(uint evdevKeycode)
    {
        if (_state == IntPtr.Zero) return (null, null);
        uint xkbKey = evdevKeycode + 8;
        uint sym = KeySym(evdevKeycode);
        byte* buf = stackalloc byte[64];
        int len = WaylandNative.xkb_state_key_get_utf8(_state, xkbKey, buf, (UIntPtr)64);
        string? utf8 = len > 0 ? Encoding.UTF8.GetString(buf, Math.Min(len, 63)) : null;
        string? logical = WaylandInput.WaylandKeysymToKeyValue(sym, utf8);
        return (logical, utf8);
    }

    public void Dispose()
    {
        if (_state != IntPtr.Zero) { WaylandNative.xkb_state_unref(_state); _state = IntPtr.Zero; }
        if (_keymap != IntPtr.Zero) { WaylandNative.xkb_keymap_unref(_keymap); _keymap = IntPtr.Zero; }
        if (_context != IntPtr.Zero) { WaylandNative.xkb_context_unref(_context); _context = IntPtr.Zero; }
    }
}
