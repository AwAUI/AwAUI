using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Wayland;

/// <summary>
/// 分层窗口跟随指针移动时，隐式抓取期间的坐标可相对按下时的原点。button 本身不携带坐标，
/// 原地再次按下之前也不一定会有 motion。仅在窗口位移与指针位移吻合时换算缓存的位置。
/// </summary>
internal struct WaylandPointerGrab
{
    Point _origin;
    Point _press;
    Point _offset;

    public void Begin(Point origin, Point position)
    {
        _origin = origin;
        _press = position;
    }

    public Point End(Point origin, Point position)
    {
        var delta = origin - _origin;
        if (delta == default) return position;
        var local = position - delta;
        // layer-shell 边距为整数，指针坐标可以带小数。已经按新原点发送的坐标不可重复换算。
        if (MathF.Abs(local.X - _press.X) > .5f || MathF.Abs(local.Y - _press.Y) > .5f)
            return position;
        _offset -= delta;
        return local;
    }

    public Point Motion(Point position, bool grabbed)
    {
        // 收到未抓取的定位后，立即恢复使用合成器报告的表面坐标。
        if (!grabbed) _offset = default;
        return position + _offset;
    }
}

/// <summary>
/// Pure timing state for <c>wl_keyboard.repeat_info</c>. Times are Stopwatch-like ticks;
/// the first repeat is due after the compositor delay, later repeats at the compositor rate.
/// </summary>
internal sealed class WaylandKeyRepeat
{
    int _rate;
    int _delayMs;
    uint _key;
    bool _active;
    long _nextDue;
    long _downTicks;
    long _interval = TimeSpan.TicksPerSecond / 25;

    public uint? RepeatedKey => _active ? _key : null;
    public long? NextDueTicks => _active ? _nextDue : null;
    public int Rate => _rate;
    public int DelayMilliseconds => _delayMs;

    public void Configure(int rate, int delayMilliseconds)
    {
        _rate = rate;
        _delayMs = delayMilliseconds;
        if (rate <= 0 || delayMilliseconds < 0)
        {
            Cancel();
            return;
        }
        _interval = Math.Max(1, TimeSpan.TicksPerSecond / rate);
        if (_active) _nextDue = _downTicks + (long)_delayMs * TimeSpan.TicksPerMillisecond;
    }

    public void KeyDown(uint key, long nowTicks)
    {
        if (_rate <= 0 || _delayMs < 0)
        {
            Cancel();
            return;
        }
        _key = key;
        _active = true;
        _downTicks = nowTicks;
        _nextDue = nowTicks + (long)_delayMs * TimeSpan.TicksPerMillisecond;
        if (_nextDue < nowTicks) _nextDue = nowTicks;
    }

    public void KeyUp(uint key)
    {
        if (_active && _key == key) Cancel();
    }

    public void Cancel() => _active = false;

    /// <summary>Returns the number of repeat events due at <paramref name="nowTicks"/> and advances the schedule.</summary>
    public int TakeDueCount(long nowTicks)
    {
        if (!_active || nowTicks < _nextDue) return 0;
        int count = 0;
        do
        {
            count++;
            _nextDue += _interval;
        }
        while (nowTicks >= _nextDue && count < 10_000);
        return count;
    }
}


/// <summary>Touch contacts are primary-button presses in the framework pointer model (same convention as Android/iOS).</summary>
internal static class WaylandTouchMapping
{
    public static (PointerButtons Changed, PointerButtons Buttons) ButtonsFor(RawPointerEventType type) => type switch
    {
        RawPointerEventType.Down => (PointerButtons.Left, PointerButtons.Left),
        RawPointerEventType.Move => (PointerButtons.None, PointerButtons.Left),
        RawPointerEventType.Up => (PointerButtons.Left, PointerButtons.None),
        _ => (PointerButtons.None, PointerButtons.None),
    };
}

internal readonly struct WaylandAxisFrameEvent
{
    public WaylandAxisFrameEvent(uint axis, double value, int? discreteSteps, int? value120, ScrollPhase phase, TimeSpan timestamp)
    {
        Axis = axis;
        Value = value;
        DiscreteSteps = discreteSteps;
        Value120 = value120;
        Phase = phase;
        Timestamp = timestamp;
    }

    public uint Axis { get; }
    public double Value { get; }
    public int? DiscreteSteps { get; }
    public int? Value120 { get; }
    public ScrollPhase Phase { get; }
    public TimeSpan Timestamp { get; }
}

/// <summary>One combined frame of vertical and horizontal <c>wl_pointer.axis*</c> events.</summary>
internal readonly struct WaylandCombinedAxisEvent
{
    public WaylandCombinedAxisEvent(
        double verticalValue,
        int? verticalDiscrete,
        int? verticalValue120,
        double horizontalValue,
        int? horizontalDiscrete,
        int? horizontalValue120,
        ScrollPhase phase,
        TimeSpan timestamp)
    {
        VerticalValue = verticalValue;
        VerticalDiscrete = verticalDiscrete;
        VerticalValue120 = verticalValue120;
        HorizontalValue = horizontalValue;
        HorizontalDiscrete = horizontalDiscrete;
        HorizontalValue120 = horizontalValue120;
        Phase = phase;
        Timestamp = timestamp;
    }

    public double VerticalValue { get; }
    public int? VerticalDiscrete { get; }
    public int? VerticalValue120 { get; }
    public double HorizontalValue { get; }
    public int? HorizontalDiscrete { get; }
    public int? HorizontalValue120 { get; }
    public ScrollPhase Phase { get; }
    public TimeSpan Timestamp { get; }
}

/// <summary>
/// Accumulates the double-buffered <c>wl_pointer.axis*</c> events of one frame and synthesizes
/// AwAUI scroll phases for finger sources. Wayland has no explicit begin event: the first non-zero
/// finger motion begins a gesture, <c>axis_stop</c> ends the corresponding axis.
/// </summary>
internal sealed class WaylandAxisTracker
{
    sealed class AxisState
    {
        public double Value;
        public int? Discrete;
        public int? Value120;
        public uint? EventTime;
        public bool Stop;
        public uint? StopTime;
        public bool Active;
    }

    readonly AxisState _vertical = new();
    readonly AxisState _horizontal = new();
    bool _hasEvents;
    bool _hasSource;
    uint _source;

    public bool HasEvents => _hasEvents;
    public uint? Source => _hasSource ? _source : null;

    static AxisState GetAxis(AxisState vertical, AxisState horizontal, uint axis) =>
        axis == WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL ? horizontal : vertical;

    public void Reset()
    {
        _vertical.Value = _horizontal.Value = 0;
        _vertical.Discrete = _horizontal.Discrete = null;
        _vertical.Value120 = _horizontal.Value120 = null;
        _vertical.EventTime = _horizontal.EventTime = null;
        _vertical.Stop = _horizontal.Stop = false;
        _vertical.StopTime = _horizontal.StopTime = null;
        _hasEvents = false;
        _hasSource = false;
    }

    public void OnAxis(uint time, uint axis, double value)
    {
        var s = GetAxis(_vertical, _horizontal, axis);
        s.Value += value;
        s.EventTime = time;
        _hasEvents = true;
    }

    public void OnAxisSource(uint source)
    {
        _source = source;
        _hasSource = true;
    }

    public void OnAxisDiscrete(uint axis, int discrete)
    {
        var s = GetAxis(_vertical, _horizontal, axis);
        s.Discrete = (s.Discrete ?? 0) + discrete;
        _hasEvents = true;
    }

    public void OnAxisValue120(uint axis, int value120)
    {
        var s = GetAxis(_vertical, _horizontal, axis);
        s.Value120 = (s.Value120 ?? 0) + value120;
        _hasEvents = true;
    }

    public void OnAxisStop(uint time, uint axis)
    {
        var s = GetAxis(_vertical, _horizontal, axis);
        s.Stop = true;
        s.StopTime = time;
        _hasEvents = true;
    }

    /// <summary>
    /// Combines both axes of the current <c>wl_pointer.frame</c> into a single scroll event with a unified
    /// finger gesture <see cref="ScrollPhase"/> (preserving diagonal axis lock and avoiding premature <see cref="ScrollPhase.Ended"/>
    /// when one axis stops before the other).
    /// </summary>
    public WaylandCombinedAxisEvent? EndCombinedFrame(TimeSpan fallbackTimestamp)
    {
        WaylandCombinedAxisEvent? result = null;
        if (_hasEvents)
        {
            bool vMotion = _vertical.Value != 0 || _vertical.Discrete is not null || _vertical.Value120 is not null;
            bool hMotion = _horizontal.Value != 0 || _horizontal.Discrete is not null || _horizontal.Value120 is not null;
            bool hasMotion = vMotion || hMotion;
            bool finger = _hasSource && _source == WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER;
            uint time = _vertical.EventTime ?? _horizontal.EventTime ?? _vertical.StopTime ?? _horizontal.StopTime ?? 0;
            TimeSpan timestamp = time != 0 ? TimeSpan.FromMilliseconds(time) : fallbackTimestamp;

            if (!finger)
            {
                _vertical.Active = _horizontal.Active = false;
                if (hasMotion)
                {
                    result = new WaylandCombinedAxisEvent(
                        _vertical.Value, _vertical.Discrete, _vertical.Value120,
                        _horizontal.Value, _horizontal.Discrete, _horizontal.Value120,
                        ScrollPhase.None, timestamp);
                }
            }
            else
            {
                bool anyWasActive = _vertical.Active || _horizontal.Active;
                if (vMotion) _vertical.Active = !_vertical.Stop;
                else if (_vertical.Stop) _vertical.Active = false;
                if (hMotion) _horizontal.Active = !_horizontal.Stop;
                else if (_horizontal.Stop) _horizontal.Active = false;
                bool anyNowActive = _vertical.Active || _horizontal.Active;

                if (hasMotion)
                {
                    ScrollPhase phase = !anyNowActive
                        ? ScrollPhase.Ended
                        : anyWasActive ? ScrollPhase.Changed : ScrollPhase.Began;
                    result = new WaylandCombinedAxisEvent(
                        _vertical.Value, _vertical.Discrete, _vertical.Value120,
                        _horizontal.Value, _horizontal.Discrete, _horizontal.Value120,
                        phase, timestamp);
                }
                else if ((_vertical.Stop || _horizontal.Stop) && anyWasActive && !anyNowActive)
                {
                    result = new WaylandCombinedAxisEvent(0, null, null, 0, null, null, ScrollPhase.Ended, timestamp);
                }
            }
        }
        Reset();
        return result;
    }

    public List<WaylandAxisFrameEvent> EndFrame(TimeSpan fallbackTimestamp)
    {
        var result = new List<WaylandAxisFrameEvent>(2);
        if (_hasEvents)
        {
            AddAxisEvent(result, _vertical, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL, fallbackTimestamp);
            AddAxisEvent(result, _horizontal, WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL, fallbackTimestamp);
        }
        Reset();
        return result;
    }

    void AddAxisEvent(List<WaylandAxisFrameEvent> result, AxisState s, uint axis, TimeSpan fallbackTimestamp)
    {
        bool hasMotion = s.Value != 0 || s.Discrete is not null || s.Value120 is not null;
        bool finger = _hasSource && _source == WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER;
        uint time = s.EventTime ?? s.StopTime ?? 0;
        TimeSpan timestamp = time != 0 ? TimeSpan.FromMilliseconds(time) : fallbackTimestamp;

        if (!finger)
        {
            s.Active = false;
            if (hasMotion)
                result.Add(new WaylandAxisFrameEvent(axis, s.Value, s.Discrete, s.Value120, ScrollPhase.None, timestamp));
            return;
        }

        if (hasMotion)
        {
            ScrollPhase phase = s.Stop ? ScrollPhase.Ended : s.Active ? ScrollPhase.Changed : ScrollPhase.Began;
            s.Active = !s.Stop;
            result.Add(new WaylandAxisFrameEvent(axis, s.Value, s.Discrete, s.Value120, phase, timestamp));
        }
        else if (s.Stop && s.Active)
        {
            s.Active = false;
            result.Add(new WaylandAxisFrameEvent(axis, 0, null, null, ScrollPhase.Ended, timestamp));
        }
    }
}

/// <summary>
/// Translates Wayland <c>zwp_pointer_gestures_v1</c> (pinch / swipe / hold) protocol events into
/// platform-neutral <see cref="RawGestureEvent"/> (and <see cref="ScrollPhase.MayBegin"/> for hold).
/// </summary>
internal sealed class WaylandGestureTracker
{
    float _pinchScale = 1f;
    float _accumRotation;
    bool _hasRotated;
    byte _pinchFingers;
    byte _swipeFingers;

    public RawGestureEvent OnPinchBegin(uint time, uint fingers, Point position, KeyModifiers modifiers)
    {
        _pinchScale = 1f;
        _accumRotation = 0f;
        _hasRotated = false;
        _pinchFingers = ClampFingers(fingers);
        return RawGestureEvent.CreatePinch(RawGesturePhase.Began, position, 1f, 0f, modifiers,
            TimeSpan.FromMilliseconds(time), _pinchFingers);
    }

    /// <summary>
    /// Wayland pinch_update carries both absolute <paramref name="scale"/> (relative to begin) and per-frame
    /// clockwise <paramref name="rotationDeltaDegrees"/>. Emits Pinch always, and Rotate whenever rotation occurs.
    /// </summary>
    public void OnPinchUpdate(
        uint time,
        double scale,
        double rotationDeltaDegrees,
        Point position,
        KeyModifiers modifiers,
        out RawGestureEvent pinch,
        out RawGestureEvent? rotate)
    {
        var ts = TimeSpan.FromMilliseconds(time);
        float nextScale = RawGestureEvent.SanitizeScale((float)scale);
        float deltaScale = nextScale - _pinchScale;
        _pinchScale = nextScale;
        pinch = RawGestureEvent.CreatePinch(RawGesturePhase.Changed, position, nextScale, deltaScale, modifiers, ts, _pinchFingers);

        float rotDelta = RawGestureEvent.SanitizeFinite((float)rotationDeltaDegrees);
        if (_hasRotated || Math.Abs(rotDelta) > 0.001f)
        {
            var rotPhase = _hasRotated ? RawGesturePhase.Changed : RawGesturePhase.Began;
            _hasRotated = true;
            _accumRotation += rotDelta;
            rotate = RawGestureEvent.CreateRotate(rotPhase, position, _accumRotation, rotDelta, modifiers, ts, _pinchFingers);
        }
        else
        {
            rotate = null;
        }
    }

    public void OnPinchEnd(
        uint time,
        bool cancelled,
        Point position,
        KeyModifiers modifiers,
        out RawGestureEvent pinch,
        out RawGestureEvent? rotate)
    {
        var ts = TimeSpan.FromMilliseconds(time);
        var phase = cancelled ? RawGesturePhase.Cancelled : RawGesturePhase.Ended;
        pinch = RawGestureEvent.CreatePinch(phase, position, _pinchScale, 0f, modifiers, ts, _pinchFingers);
        rotate = _hasRotated
            ? RawGestureEvent.CreateRotate(phase, position, _accumRotation, 0f, modifiers, ts, _pinchFingers)
            : null;
        _pinchScale = 1f;
        _accumRotation = 0f;
        _hasRotated = false;
        _pinchFingers = 0;
    }

    public RawGestureEvent OnSwipeBegin(uint time, uint fingers, Point position, KeyModifiers modifiers)
    {
        _swipeFingers = ClampFingers(fingers);
        return RawGestureEvent.CreateSwipe(RawGesturePhase.Began, position, 0f, 0f, modifiers,
            TimeSpan.FromMilliseconds(time), _swipeFingers);
    }

    public RawGestureEvent OnSwipeUpdate(uint time, double dx, double dy, Point position, KeyModifiers modifiers) =>
        RawGestureEvent.CreateSwipe(RawGesturePhase.Changed, position,
            RawGestureEvent.SanitizeFinite((float)dx), RawGestureEvent.SanitizeFinite((float)dy),
            modifiers, TimeSpan.FromMilliseconds(time), _swipeFingers);

    public RawGestureEvent OnSwipeEnd(uint time, bool cancelled, Point position, KeyModifiers modifiers)
    {
        byte fingers = _swipeFingers;
        _swipeFingers = 0;
        return RawGestureEvent.CreateSwipe(cancelled ? RawGesturePhase.Cancelled : RawGesturePhase.Ended,
            position, 0f, 0f, modifiers, TimeSpan.FromMilliseconds(time), fingers);
    }

    /// <summary>Touchpad hold begin: equivalent to macOS <see cref="ScrollPhase.MayBegin"/> to cancel momentum.</summary>
    public static RawPointerEvent OnHoldBegin(uint time, Point position, PointerButtons buttons, KeyModifiers modifiers) =>
        RawPointerEvent.CreateWheel(position, 0f, 0f, WheelDeltaMode.Pixel, precise: true,
            ScrollPhase.MayBegin, ScrollPhase.None, buttons, modifiers, TimeSpan.FromMilliseconds(time), PointerType.Touch);

    static byte ClampFingers(uint fingers) => fingers > byte.MaxValue ? byte.MaxValue : (byte)fingers;
}
