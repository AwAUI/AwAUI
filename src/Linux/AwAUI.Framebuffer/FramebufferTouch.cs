using System;
using AwAUI.Platform;

namespace AwAUI.Framebuffer;

/// <summary>把 Linux evdev 触摸事件转换为 AwAUI 的单指触摸事件。</summary>
internal sealed class FramebufferTouchDecoder
{
    readonly int _width;
    readonly int _height;
    readonly int _minimumX;
    readonly int _maximumX;
    readonly int _minimumY;
    readonly int _maximumY;
    readonly int _minimumPressure;
    readonly int _maximumPressure;
    int _slot;
    bool _hasTrackingId;
    int _trackingId = -1;
    long _activeTrackingId = -1;
    bool _touchButton;
    bool _active;
    bool _changed;
    int _x;
    int _y;
    int _pressure;
    bool _hasPressure;

    public FramebufferTouchDecoder(int width, int height, FramebufferNative.FbInputAbsInfo x,
        FramebufferNative.FbInputAbsInfo y, FramebufferNative.FbInputAbsInfo pressure)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        _minimumX = x.Minimum;
        _maximumX = x.Maximum > x.Minimum ? x.Maximum : x.Minimum + 1;
        _minimumY = y.Minimum;
        _maximumY = y.Maximum > y.Minimum ? y.Maximum : y.Minimum + 1;
        _minimumPressure = pressure.Minimum;
        _maximumPressure = pressure.Maximum > pressure.Minimum ? pressure.Maximum : pressure.Minimum + 1;
    }

    public void Process(in FramebufferInputEvent input, Action<RawPointerEvent> sink)
    {
        switch (input.Type)
        {
            case FramebufferNative.EV_ABS:
                ProcessAbsolute(input.Code, input.Value);
                break;
            case FramebufferNative.EV_KEY:
                if (input.Code is FramebufferNative.BTN_TOUCH or FramebufferNative.BTN_TOOL_FINGER)
                {
                    _touchButton = input.Value != 0;
                    _changed = true;
                }
                break;
            case FramebufferNative.EV_SYN when input.Code == FramebufferNative.SYN_REPORT:
                Flush(sink);
                break;
        }
    }

    void ProcessAbsolute(ushort code, int value)
    {
        switch (code)
        {
            case FramebufferNative.ABS_MT_SLOT:
                _slot = value;
                break;
            case FramebufferNative.ABS_MT_TRACKING_ID:
                if (_slot == 0)
                {
                    _hasTrackingId = true;
                    _trackingId = value;
                    _changed = true;
                }
                break;
            case FramebufferNative.ABS_MT_POSITION_X when _slot == 0:
            case FramebufferNative.ABS_X:
                _x = value;
                _changed = true;
                break;
            case FramebufferNative.ABS_MT_POSITION_Y when _slot == 0:
            case FramebufferNative.ABS_Y:
                _y = value;
                _changed = true;
                break;
            case FramebufferNative.ABS_PRESSURE:
                _pressure = value;
                _hasPressure = true;
                _changed = true;
                break;
        }
    }

    void Flush(Action<RawPointerEvent> sink)
    {
        bool down = _hasTrackingId ? _trackingId >= 0 : _touchButton;
        long nextId = _hasTrackingId && _trackingId >= 0 ? _trackingId + 1L : 1L;
        var position = new Point(Map(_x, _minimumX, _maximumX, _width), Map(_y, _minimumY, _maximumY, _height));
        float pressure = _hasPressure && _maximumPressure > _minimumPressure
            ? Math.Clamp((_pressure - _minimumPressure) / (float)(_maximumPressure - _minimumPressure), 0f, 1f)
            : down ? 0.5f : 0f;
        TimeSpan timestamp = FramebufferClock.MonotonicTime();

        if (!down)
        {
            if (_active)
            {
                sink(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, _activeTrackingId,
                    position, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, timestamp, 0f));
                _active = false;
            }
        }
        else if (!_active)
        {
            _active = true;
            _activeTrackingId = nextId;
            sink(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, _activeTrackingId,
                position, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, timestamp, pressure));
        }
        else if (_activeTrackingId != nextId)
        {
            sink(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, _activeTrackingId,
                position, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, timestamp, 0f));
            _activeTrackingId = nextId;
            sink(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, _activeTrackingId,
                position, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, timestamp, pressure));
        }
        else if (_changed)
        {
            sink(new RawPointerEvent(RawPointerEventType.Move, PointerType.Touch, _activeTrackingId,
                position, PointerButtons.None, PointerButtons.Left, KeyModifiers.None, timestamp, pressure));
        }

        _changed = false;
    }

    static float Map(int value, int minimum, int maximum, int size)
    {
        float normalized = Math.Clamp((value - minimum) / (float)(maximum - minimum), 0f, 1f);
        return normalized * Math.Max(0, size - 1);
    }
}
