using System;
using AwAUI.Platform;
using static AwAUI.Framebuffer.FramebufferNative;

namespace AwAUI.Framebuffer;

/// <summary>evdev 相对指针。按 SYN_REPORT 合并两轴位移，再按原始顺序派发同一报告的按钮。</summary>
internal sealed class FramebufferMouseDecoder(PixelSize size)
{
    readonly (PointerButtons Button, bool Down)[] _changes = new (PointerButtons, bool)[16];
    int _count;
    long _dx, _dy, _wheelX, _wheelY;
    bool _dropped;
    public Point Position { get; private set; } = new(size.Width / 2, size.Height / 2);
    public PointerButtons Buttons { get; private set; }

    public void Process(in FramebufferInputEvent e, Action<RawPointerEvent> sink)
    {
        if (e.Type == EV_SYN)
        {
            if (e.Code == SYN_DROPPED) Cancel(sink);
            if (e.Code == SYN_REPORT)
            {
                if (!_dropped) Flush(sink);
                _dropped = false;
            }
            return;
        }
        if (_dropped) return;
        if (e.Type == EV_REL)
        {
            switch (e.Code)
            {
                case REL_X: _dx += e.Value; break;
                case REL_Y: _dy += e.Value; break;
                case REL_WHEEL: _wheelY += e.Value; break;
                case REL_HWHEEL: _wheelX -= e.Value; break; // 框架向左为正
            }
            return;
        }
        if (e.Type != EV_KEY || e.Value is not (0 or 1)) return;
        var button = e.Code switch
        {
            BTN_LEFT => PointerButtons.Left,
            BTN_RIGHT => PointerButtons.Right,
            BTN_MIDDLE => PointerButtons.Middle,
            BTN_SIDE => PointerButtons.X1,
            BTN_EXTRA => PointerButtons.X2,
            _ => PointerButtons.None,
        };
        if (button == PointerButtons.None) return;
        if (_count == _changes.Length) { Cancel(sink); return; }
        _changes[_count++] = (button, e.Value == 1);
    }

    void Flush(Action<RawPointerEvent> sink)
    {
        var time = FramebufferClock.MonotonicTime();
        var pos = new Point(Math.Clamp((long)Position.X + _dx, 0, size.Width - 1),
                            Math.Clamp((long)Position.Y + _dy, 0, size.Height - 1));
        if (pos != Position)
        {
            Position = pos;
            Send(sink, RawPointerEventType.Move, PointerButtons.None, time);
        }
        for (int i = 0; i < _count; i++)
        {
            var (button, down) = _changes[i];
            if (((Buttons & button) != 0) == down) continue;
            Buttons = down ? Buttons | button : Buttons & ~button;
            Send(sink, down ? RawPointerEventType.Down : RawPointerEventType.Up, button, time);
        }
        if (_wheelX != 0 || _wheelY != 0)
            sink(RawPointerEvent.CreateWheel(Position,
                WheelDeltas.NotchesToPixels(_wheelX, WheelDeltas.DefaultLinesPerNotch),
                WheelDeltas.NotchesToPixels(_wheelY, WheelDeltas.DefaultLinesPerNotch), WheelDeltaMode.Line, false,
                ScrollPhase.None, ScrollPhase.None, Buttons, KeyModifiers.None, time));
        ResetReport();
    }

    void ResetReport()
    {
        _count = 0;
        _dx = _dy = _wheelX = _wheelY = 0;
    }

    void Send(Action<RawPointerEvent> sink, RawPointerEventType type, PointerButtons button, TimeSpan time) =>
        sink(new RawPointerEvent(type, PointerType.Mouse, 0, Position, button, Buttons,
            KeyModifiers.None, time, Buttons == PointerButtons.None ? 0 : 0.5f));

    public void Cancel(Action<RawPointerEvent> sink)
    {
        ResetReport();
        _dropped = true;
        if (Buttons == PointerButtons.None) return;
        Buttons = PointerButtons.None;
        Send(sink, RawPointerEventType.Cancel, PointerButtons.None, FramebufferClock.MonotonicTime());
    }

    public void Disconnect(Action<RawPointerEvent> sink)
    {
        Cancel(sink);
        Send(sink, RawPointerEventType.Leave, PointerButtons.None, FramebufferClock.MonotonicTime());
    }
}
