using System;
using AwAUI.Platform;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

internal sealed unsafe partial class WpeView
{
    // WPEEventType / WPEInputSource，来自 WPEEvent.h。
    enum Event { None, Down, Up, Move, Enter, Leave, Scroll, KeyDown, KeyUp, TouchDown, TouchUp, TouchMove, TouchCancel }
    const int Mouse = 0;
    const int Keyboard = 2;
    const int Touchscreen = 3;
    const int Touchpad = 4;
    double _lastX, _lastY;
    WpeInputMethod? _inputMethod;

    internal WpeInputMethod InputMethod => _inputMethod ??= new(_window.TextInput, this);
    internal Rect Bounds => _layout.Bounds;

    public void SetFocus(bool focused)
    {
        if (_disposed || _focused == focused) return;
        _focused = focused;
        if (focused)
        {
            ConnectClipboard();
            wpe_view_focus_in(_view);
        }
        else
        {
            wpe_view_focus_out(_view);
            _inputMethod?.Blur();
            DisconnectClipboard();
        }
    }

    internal static uint Modifiers(KeyModifiers keys, PointerButtons buttons = PointerButtons.None)
    {
        uint result = 0;
        if ((keys & KeyModifiers.Control) != 0) result |= 1;
        if ((keys & KeyModifiers.Shift) != 0) result |= 2;
        if ((keys & KeyModifiers.Alt) != 0) result |= 4;
        if ((keys & KeyModifiers.Meta) != 0) result |= 8;
        if ((buttons & PointerButtons.Left) != 0) result |= 1 << 8;
        if ((buttons & PointerButtons.Middle) != 0) result |= 1 << 9;
        if ((buttons & PointerButtons.Right) != 0) result |= 1 << 10;
        if ((buttons & PointerButtons.X1) != 0) result |= 1 << 11;
        if ((buttons & PointerButtons.X2) != 0) result |= 1 << 12;
        return result;
    }

    public void Key(uint key, uint keysym, uint time, bool down, KeyModifiers modifiers)
    {
        if (_disposed || !_focused) return;
        if (_pendingPaste is { } pending)
        {
            pending.Add(new(key, keysym, time, down, modifiers));
            return;
        }
        if (down && IsPaste(keysym, modifiers) && _window.Clipboard is { } clipboard)
        {
            _pendingPaste = [new(key, keysym, time, down, modifiers)];
            _ = PasteAsync(clipboard, _pendingPaste);
            return;
        }
        SendKey(key, keysym, time, down, modifiers);
    }

    void SendKey(uint key, uint keysym, uint time, bool down, KeyModifiers modifiers)
    {
        // WPE 使用 XKB 键码，Wayland 的 evdev 键码从 0 开始。
        Send(wpe_event_keyboard_new((int)(down ? Event.KeyDown : Event.KeyUp), _view,
            Keyboard, time, Modifiers(modifiers), key + 8, keysym));
    }

    public void Pointer(in RawPointerEvent e, RawPointerEventType type)
    {
        if (_disposed || !_geometry.IsVisible) return;
        uint time = (uint)(e.Timestamp.Ticks / TimeSpan.TicksPerMillisecond);
        uint modifiers = Modifiers(e.Modifiers, e.Buttons);
        double x = e.Position.X - _layout.Bounds.X;
        double y = e.Position.Y - _layout.Bounds.Y;
        if (e.Device == PointerType.Touch)
        {
            var touch = type switch
            {
                RawPointerEventType.Down => Event.TouchDown,
                RawPointerEventType.Up => Event.TouchUp,
                RawPointerEventType.Move => Event.TouchMove,
                _ => Event.TouchCancel,
            };
            Send(wpe_event_touch_new((int)touch, _view, Touchscreen, time, modifiers, (uint)e.PointerId, x, y));
            return;
        }

        switch (type)
        {
            case RawPointerEventType.Down:
            case RawPointerEventType.Up:
                uint button = e.ChangedButton switch
                {
                    PointerButtons.Left => 1,
                    PointerButtons.Middle => 2,
                    PointerButtons.Right => 3,
                    PointerButtons.X1 => 8,
                    PointerButtons.X2 => 9,
                    _ => 0,
                };
                if (button == 0) return;
                bool down = type == RawPointerEventType.Down;
                uint count = down ? wpe_view_compute_press_count(_view, x, y, button, time) : 0;
                Send(wpe_event_pointer_button_new((int)(down ? Event.Down : Event.Up), _view,
                    Mouse, time, modifiers, button, x, y, count));
                break;
            case RawPointerEventType.Wheel:
                double unit = e.PreciseWheel ? 1 : WheelDeltas.NotchesToPixels(1, WheelDeltas.DefaultLinesPerNotch);
                bool stop = e.ScrollPhase is ScrollPhase.Ended or ScrollPhase.Cancelled;
                Send(wpe_event_scroll_new(_view, e.PreciseWheel ? Touchpad : Mouse, time, modifiers,
                    e.WheelDeltaX / unit, e.WheelDeltaY / unit, e.PreciseWheel ? 1 : 0, stop ? 1 : 0, x, y));
                break;
            default:
                var action = type switch
                {
                    RawPointerEventType.Move => Event.Move,
                    RawPointerEventType.Enter => Event.Enter,
                    _ => Event.Leave,
                };
                double dx = action == Event.Move ? x - _lastX : 0;
                double dy = action == Event.Move ? y - _lastY : 0;
                _lastX = x;
                _lastY = y;
                Send(wpe_event_pointer_move_new((int)action, _view, Mouse, time, modifiers, x, y, dx, dy));
                break;
        }
    }

    void Send(IntPtr input)
    {
        if (input == IntPtr.Zero) return;
        wpe_view_event(_view, input);
        wpe_event_unref(input);
    }
}
