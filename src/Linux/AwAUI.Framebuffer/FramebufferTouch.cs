using System;
using AwAUI.Platform;
using static AwAUI.Framebuffer.FramebufferNative;

namespace AwAUI.Framebuffer;

internal enum FramebufferTouchMode { Legacy, TypeB }

/// <summary>按设备探测时选定的轴和量程解码单指触摸。Type B 只跟踪 slot 0。</summary>
internal sealed class FramebufferTouchDecoder
{
    readonly int _width;
    readonly int _height;
    readonly FbInputAbsInfo _axisX, _axisY, _axisPressure;
    readonly ushort _touchKey;
    int _slot;
    int _trackingId = -1;
    long _activePointerId;
    Point _lastPosition;
    bool _dropped;
    bool _changed;
    int _x;
    int _y;
    int? _pressure;

    public FramebufferTouchMode Mode { get; }

    public FramebufferTouchDecoder(int width, int height, FramebufferTouchMode mode,
        FbInputAbsInfo x, FbInputAbsInfo y, FbInputAbsInfo pressure, ushort touchKey = BTN_TOUCH)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        Mode = mode;
        _touchKey = touchKey;
        _axisX = x;
        _axisY = y;
        _axisPressure = pressure;
        _x = x.Value;
        _y = y.Value;
    }

    /// <returns>丢包后的第一个 SYN_REPORT 返回 true，调用方需从设备重新读取轴状态。</returns>
    public bool Process(in FramebufferInputEvent input, Action<RawPointerEvent> sink)
    {
        if (input.Type == EV_SYN && input.Code == SYN_DROPPED)
        {
            _dropped = true;
            Cancel(sink);
            return false;
        }
        if (_dropped) return input.Type == EV_SYN && input.Code == SYN_REPORT;

        if (input.Type == EV_SYN && input.Code == SYN_REPORT)
        {
            if (_changed) Flush(sink);
        }
        else if (Mode == FramebufferTouchMode.TypeB)
        {
            if (input.Type != EV_ABS) return false;
            if (input.Code == ABS_MT_SLOT) _slot = input.Value;
            else if (_slot == 0)
            {
                switch (input.Code)
                {
                    case ABS_MT_TRACKING_ID: _trackingId = input.Value; break;
                    case ABS_MT_POSITION_X: _x = input.Value; break;
                    case ABS_MT_POSITION_Y: _y = input.Value; break;
                    case ABS_MT_PRESSURE: _pressure = input.Value; break;
                    default: return false;
                }
                _changed = true;
            }
        }
        else
        {
            switch (input.Type, input.Code)
            {
                case (EV_KEY, var key) when key == _touchKey && input.Value is 0 or 1:
                    _trackingId = input.Value == 1 ? 0 : -1;
                    break;
                case (EV_ABS, ABS_X): _x = input.Value; break;
                case (EV_ABS, ABS_Y): _y = input.Value; break;
                case (EV_ABS, ABS_PRESSURE): _pressure = input.Value; break;
                default: return false;
            }
            _changed = true;
        }
        return false;
    }

    public void Cancel(Action<RawPointerEvent> sink)
    {
        _trackingId = -1;
        _pressure = null;
        _changed = false;
        if (_activePointerId == 0) return;
        long id = _activePointerId;
        _activePointerId = 0;
        sink(new RawPointerEvent(RawPointerEventType.Cancel, PointerType.Touch, id, _lastPosition,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, FramebufferClock.MonotonicTime(), 0f));
    }

    // evdev 只发送变化的轴。恢复坐标和当前 slot，但必须等新的按下或 tracking ID 才开始手势。
    public void Resynchronize(int slot, int x, int y)
    {
        _slot = slot;
        _x = x;
        _y = y;
        _dropped = false;
    }

    void Flush(Action<RawPointerEvent> sink)
    {
        _changed = false;
        long nextId = _trackingId + 1L;
        if (nextId <= 0 && _activePointerId == 0) return;
        var position = new Point(Normalize(_x, _axisX) * (_width - 1), Normalize(_y, _axisY) * (_height - 1));
        var timestamp = FramebufferClock.MonotonicTime();
        if (_activePointerId != 0 && _activePointerId != nextId)
        {
            long id = _activePointerId;
            _activePointerId = 0;
            sink(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, id,
                nextId > 0 ? _lastPosition : position, PointerButtons.Left, PointerButtons.None,
                KeyModifiers.None, timestamp, 0f));
        }
        if (nextId <= 0) return;

        bool down = _activePointerId == 0;
        _activePointerId = nextId;
        _lastPosition = position;
        float pressure = _pressure is int value ? Normalize(value, _axisPressure) : 0.5f;
        sink(new RawPointerEvent(down ? RawPointerEventType.Down : RawPointerEventType.Move,
            PointerType.Touch, nextId, position, down ? PointerButtons.Left : PointerButtons.None,
            PointerButtons.Left, KeyModifiers.None, timestamp, pressure));
    }

    static float Normalize(int value, FbInputAbsInfo axis) =>
        Math.Clamp(((long)value - axis.Minimum) / (float)Math.Max(1L, (long)axis.Maximum - axis.Minimum), 0f, 1f);
}
