using System;
using System.Numerics;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 滑动识别器（design/21）：按下到抬起的位移超过容差，且抬起速度（<see cref="VelocityTracker"/>）超过
/// <see cref="MinVelocity"/>（默认 <see cref="GestureSettings.SwipeMinVelocity"/>）时胜出，派发 <see cref="SwipeEvent"/>
/// （冒泡，<c>OnSwipe</c>）。方向按位移的主导轴判定。
/// </summary>
public sealed class SwipeGestureRecognizer : GestureRecognizer
{
    readonly record struct Tracking(Point Start, PointerType PointerType);

    readonly record struct Accepted(Point Start, PointerType PointerType);

    [System.Runtime.CompilerServices.Union]
    readonly struct PhaseState
    {
        const byte TagTracking = 1;
        const byte TagAccepted = 2;

        readonly Point _start;
        readonly byte _tag;
        readonly PointerType _pointerType;

        public PhaseState(Tracking t) { _tag = TagTracking; _start = t.Start; _pointerType = t.PointerType; }
        public PhaseState(Accepted a) { _tag = TagAccepted; _start = a.Start; _pointerType = a.PointerType; }

        public static implicit operator PhaseState(Tracking t) => new(t);
        public static implicit operator PhaseState(Accepted a) => new(a);

        public bool HasValue => _tag != 0;

        public object? Value => _tag switch
        {
            TagTracking => new Tracking(_start, _pointerType),
            TagAccepted => new Accepted(_start, _pointerType),
            _ => null,
        };

        public bool TryGetValue(out Tracking value)
        {
            if (_tag == TagTracking) { value = new Tracking(_start, _pointerType); return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out Accepted value)
        {
            if (_tag == TagAccepted) { value = new Accepted(_start, _pointerType); return true; }
            value = default;
            return false;
        }
    }

    readonly VelocityTracker _tracker = new();
    PhaseState _phase;
    bool _activated;

    /// <summary>抬起时需要超过的最小速度（逻辑像素每秒）；null 时取 <see cref="GestureSettings.SwipeMinVelocity"/>。</summary>
    public float? MinVelocity { get; set; }

    /// <summary>判定为滑动所需的最小位移（逻辑像素）；null 时按 <see cref="GestureSettings.SlopFor"/> 选取。</summary>
    public float? MaxDistance { get; set; }

    /// <summary>只接受主按钮（触摸 / 笔的按下，或鼠标左键）。</summary>
    protected internal override bool AcceptsPointer(in PointerEvent down) => IsPrimaryPointer(down);

    /// <summary>与拖动一样，<c>touch-action: none</c> 不允许滑动入场。</summary>
    internal override bool AllowsTouchAction(CssTouchAction action) => (action & CssTouchAction.None) == 0;

    internal override bool SuppressesTextSelection => _activated;

    protected internal override void OnAccepted(long pointerId)
    {
        if (_phase is Tracking t) _phase = new Accepted(t.Start, t.PointerType);
        base.OnAccepted(pointerId);
    }

    protected internal override void OnRejected(long pointerId)
    {
        _activated = false;
        base.OnRejected(pointerId);
    }

    internal override void Reset()
    {
        base.Reset();
        _tracker.Reset();
        _phase = default;
        _activated = false;
    }

    protected internal override void HandleEvent(in PointerEvent e, ArenaEntry entry)
    {
        switch (e.Type)
        {
            case "pointerdown":
                _phase = new Tracking(e.Position, e.PointerType);
                _tracker.Reset();
                _tracker.AddSample(e.Timestamp, e.Position);
                break;

            case "pointermove":
                switch (_phase)
                {
                    case null:
                        break;
                    case Accepted a:
                        _tracker.AddSample(e.Timestamp, e.Position);
                        if (!_activated && !IsTerminal && ExceedsSlop(a.Start, e.Position, MaxDistance, e.PointerType)
                            && Velocity().Length() >= MinVelocityValue())
                        {
                            _activated = true;
                        }
                        break;
                    case Tracking t:
                        _tracker.AddSample(e.Timestamp, e.Position);
                        if (IsTerminal) break;
                        if (!ExceedsSlop(t.Start, e.Position, MaxDistance, e.PointerType)) break;
                        // 移动中速度已足够时先赢下竞技场；抬起时再按最终速度确认
                        if (Velocity().Length() >= MinVelocityValue())
                        {
                            _phase = new Accepted(t.Start, t.PointerType);
                            _activated = true;
                            State = GestureState.Began;
                            entry.Accept();
                        }
                        break;
                }
                break;

            case "pointerup":
            {
                Point start;
                PointerType pointerType;
                bool wasAccepted;
                switch (_phase)
                {
                    case null:
                        return;
                    case Tracking t:
                        start = t.Start;
                        pointerType = t.PointerType;
                        wasAccepted = false;
                        break;
                    case Accepted a:
                        start = a.Start;
                        pointerType = a.PointerType;
                        wasAccepted = true;
                        break;
                }
                _phase = default;
                _tracker.AddSample(e.Timestamp, e.Position);
                if (IsTerminal) break;
                var distance = e.Position - start;
                var velocity = Velocity();
                if (ExceedsSlop(start, e.Position, MaxDistance, e.PointerType) && velocity.Length() >= MinVelocityValue())
                {
                    _activated = true;
                    State = GestureState.Ended;
                    if (!wasAccepted) entry.Accept();
                    Dispatch(e, pointerType, distance, velocity);
                }
                else
                {
                    _activated = false;
                    State = GestureState.Failed;
                    entry.Reject();
                }
                break;
            }

            case "pointercancel":
                _phase = default;
                State = GestureState.Cancelled;
                break;
        }
    }

    float MinVelocityValue() => MinVelocity ?? Settings.SwipeMinVelocity;

    Vector2 Velocity() => _tracker.GetVelocity();

    void Dispatch(in PointerEvent e, PointerType pointerType, Point distance, Vector2 velocity)
    {
        if (Target?.Root is not { } root) return;
        var swipe = new SwipeEvent
        {
            Direction = DirectionOf(distance),
            Velocity = new Point(velocity.X, velocity.Y),
            Distance = distance,
            Position = e.Position,
            PointerType = pointerType,
            Timestamp = e.Timestamp,
        };
        root.Input.DispatchGesture(Target, swipe, EventKind.Swipe);
    }

    static SwipeDirection DirectionOf(Point distance)
    {
        if (Math.Abs(distance.X) >= Math.Abs(distance.Y))
            return distance.X >= 0 ? SwipeDirection.Right : SwipeDirection.Left;
        return distance.Y >= 0 ? SwipeDirection.Down : SwipeDirection.Up;
    }
}
