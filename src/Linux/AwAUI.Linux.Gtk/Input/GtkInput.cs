using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Linux.Gtk;

/// <summary>每个自绘区独立的 GDK 输入状态。坐标为控件逻辑像素，不再应用窗口缩放。</summary>
internal sealed class GtkInput
{
    readonly HashSet<uint> _keys = new();
    PointerButtons _buttons;
    public Point Position { get; private set; }

    public static KeyModifiers Modifiers(uint state)
    {
        var mods = KeyModifiers.None;
        if ((state & 1) != 0) mods |= KeyModifiers.Shift;
        if ((state & (1 << 2)) != 0) mods |= KeyModifiers.Control;
        if ((state & (1 << 3)) != 0) mods |= KeyModifiers.Alt;
        if ((state & (1 << 7)) != 0) mods |= KeyModifiers.AltGraph; // Mod5
        if ((state & ((1 << 6) | (1 << 26) | (1 << 28))) != 0) mods |= KeyModifiers.Meta; // Mod4 / Super / Meta
        return mods;
    }

    public RawKeyEvent Key(bool down, uint code, uint keyval, string? text, KeyModifiers mods, TimeSpan time)
    {
        bool repeat = down && !_keys.Add(code);
        if (!down) _keys.Remove(code);
        var key = X11KeyCodes.Get(code);
        // GDK 的修饰键掩码是事件发生前的状态。
        var own = key switch
        {
            PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight => KeyModifiers.Shift,
            PhysicalKey.ControlLeft or PhysicalKey.ControlRight => KeyModifiers.Control,
            PhysicalKey.AltRight when keyval == X11Keysyms.XK_ISO_Level3_Shift => KeyModifiers.AltGraph,
            PhysicalKey.AltLeft or PhysicalKey.AltRight => KeyModifiers.Alt,
            PhysicalKey.MetaLeft or PhysicalKey.MetaRight => KeyModifiers.Meta,
            _ => KeyModifiers.None,
        };
        mods = down ? mods | own : mods & ~own;
        string logical = X11Keysyms.ToKeyValue(keyval, text) ?? KeyValues.FromPhysicalKey(key, mods);
        return new RawKeyEvent(down ? RawKeyEventType.Down : RawKeyEventType.Up, key, mods, repeat, (int)code, time, logical);
    }

    public void ClearKeys() => _keys.Clear();

    public RawPointerEvent? Button(bool down, uint button, Point position, KeyModifiers mods, TimeSpan time)
    {
        var changed = button switch
        {
            1 => PointerButtons.Left,
            2 => PointerButtons.Middle,
            3 => PointerButtons.Right,
            8 => PointerButtons.X1,
            9 => PointerButtons.X2,
            _ => PointerButtons.None,
        };
        if (changed == PointerButtons.None || (!down && (_buttons & changed) == 0)) return null;
        _buttons = down ? _buttons | changed : _buttons & ~changed;
        return Pointer(down ? RawPointerEventType.Down : RawPointerEventType.Up, position, mods, time, changed);
    }

    public RawPointerEvent? Cancel(TimeSpan time)
    {
        if (_buttons == PointerButtons.None) return null;
        _buttons = PointerButtons.None;
        return Pointer(RawPointerEventType.Cancel, Position, KeyModifiers.None, time);
    }

    public RawPointerEvent Pointer(RawPointerEventType type, Point position, KeyModifiers mods, TimeSpan time,
        PointerButtons changed = PointerButtons.None)
    {
        Position = position;
        return new RawPointerEvent(type, PointerType.Mouse, 0, position, changed, _buttons, mods, time,
            _buttons == PointerButtons.None ? 0 : 0.5f);
    }

    // GdkInputSource 在 GTK3/4 中取值不同，不能用平滑滚动或像素单位推断触控板。
    public static bool IsTouchpad(bool gtk4, int source)
    {
        const int Gtk3Touchpad = 6, Gtk4Touchpad = 4;
        return source == (gtk4 ? Gtk4Touchpad : Gtk3Touchpad);
    }

    public RawPointerEvent Wheel(Point? position, double dx, double dy, bool pixels, KeyModifiers mods, TimeSpan time,
        bool touchpad = false, bool stop = false)
    {
        // GTK4 的 GdkScrollEvent 不携带坐标，沿用当前指针所在的内容位置。
        if (position is { } point) Position = point;
        // GDK 正方向为右 / 下，AwAUI 为左 / 上。
        float scale = pixels ? -1 : -WheelDeltas.NotchesToPixels(1, WheelDeltas.DefaultLinesPerNotch);
        bool precise = pixels || touchpad;
        return RawPointerEvent.CreateWheel(Position, (float)dx * scale, (float)dy * scale,
            precise ? WheelDeltaMode.Pixel : WheelDeltaMode.Line, precise,
            touchpad && stop ? ScrollPhase.Ended : ScrollPhase.None, ScrollPhase.None,
            _buttons, mods, time, touchpad ? PointerType.Touch : PointerType.Mouse);
    }
}
