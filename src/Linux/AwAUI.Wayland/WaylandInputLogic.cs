using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Wayland;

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
