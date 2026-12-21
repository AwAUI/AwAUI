using System;
using System.Numerics;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 边缘滑动识别器（design/09「可用性约束」的系统返回手势，<c>edgeswipe</c>）：按下位置落在屏幕边缘带内、
/// 且向视口内侧移动超过触摸容差后胜出，抬起时派发 <see cref="EdgeSwipeEvent"/>（冒泡，<c>OnEdgeSwipe</c>）。
/// </summary>
public sealed class EdgeSwipeGestureRecognizer : GestureRecognizer
{
    readonly record struct Tracking(Point Start, PointerType PointerType, EdgeSwipeEdge Edge);

    readonly record struct Active(Point Start, PointerType PointerType, EdgeSwipeEdge Edge);

    [System.Runtime.CompilerServices.Union]
    readonly struct PhaseState
    {
        const byte TagTracking = 1;
        const byte TagActive = 2;

        readonly Point _start;
        readonly byte _tag;
        readonly PointerType _pointerType;
        readonly EdgeSwipeEdge _edge;

        public PhaseState(Tracking t) { _tag = TagTracking; _start = t.Start; _pointerType = t.PointerType; _edge = t.Edge; }
        public PhaseState(Active a) { _tag = TagActive; _start = a.Start; _pointerType = a.PointerType; _edge = a.Edge; }

        public static implicit operator PhaseState(Tracking t) => new(t);
        public static implicit operator PhaseState(Active a) => new(a);

        public bool HasValue => _tag != 0;

        public object? Value => _tag switch
        {
            TagTracking => new Tracking(_start, _pointerType, _edge),
            TagActive => new Active(_start, _pointerType, _edge),
            _ => null,
        };

        public bool TryGetValue(out Tracking value)
        {
            if (_tag == TagTracking) { value = new Tracking(_start, _pointerType, _edge); return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out Active value)
        {
            if (_tag == TagActive) { value = new Active(_start, _pointerType, _edge); return true; }
            value = default;
            return false;
        }
    }

    readonly VelocityTracker _tracker = new();
    PhaseState _phase;

    /// <summary>边缘带宽度（逻辑像素，默认 20）：按下位置距边缘不超过它时进入竞技场。</summary>
    public float EdgeWidth { get; set; } = 20f;

    /// <summary>只接受这一条边缘；null（默认）接受四个边缘，由按下位置判定。</summary>
    public EdgeSwipeEdge? Edge { get; set; }

    /// <summary>只接受主按钮（触摸 / 笔的按下，或鼠标左键）。</summary>
    protected internal override bool AcceptsPointer(in PointerEvent down) =>
        IsPrimaryPointer(down) && TryEdgeOf(down.Position, out _);

    /// <summary>边缘手势是系统返回手势：<c>touch-action</c> 不阻止它入场。</summary>
    internal override bool AllowsTouchAction(CssTouchAction action) => true;

    /// <summary>赢得竞技场不等于已开始：必须向内移动超过容差。</summary>
    protected internal override void OnAccepted(long pointerId) { }

    internal override bool SuppressesTextSelection => _phase is Active || State == GestureState.Ended;

    internal override void Reset()
    {
        base.Reset();
        _tracker.Reset();
        _phase = default;
    }

    protected internal override void HandleEvent(in PointerEvent e, ArenaEntry entry)
    {
        switch (e.Type)
        {
            case "pointerdown":
                _tracker.Reset();
                _tracker.AddSample(e.Timestamp, e.Position);
                if (!TryEdgeOf(e.Position, out var edge))
                {
                    // 视口在按下后变化等情况下兜底
                    _phase = default;
                    State = GestureState.Failed;
                    entry.Reject();
                    break;
                }
                _phase = new Tracking(e.Position, e.PointerType, edge);
                break;

            case "pointermove":
                switch (_phase)
                {
                    case null:
                        break;
                    case Active:
                        _tracker.AddSample(e.Timestamp, e.Position);
                        if (!IsTerminal) State = GestureState.Changed;
                        break;
                    case Tracking t:
                        _tracker.AddSample(e.Timestamp, e.Position);
                        if (IsTerminal) break;
                        var total = e.Position - t.Start;
                        float inward = InwardDistance(t.Edge, total);
                        float slop = Settings.SlopFor(e.PointerType);
                        if (inward > slop)
                        {
                            _phase = new Active(t.Start, t.PointerType, t.Edge);
                            State = GestureState.Began;
                            entry.Accept();
                        }
                        else if (inward <= 0f && total.Length > slop)
                        {
                            // 方向不对（向外拖动或沿边缘平行移动）：失败
                            _phase = default;
                            State = GestureState.Failed;
                            entry.Reject();
                        }
                        break;
                }
                break;

            case "pointerup":
                switch (_phase)
                {
                    case Active a:
                        _phase = default;
                        _tracker.AddSample(e.Timestamp, e.Position);
                        if (IsTerminal) break;
                        State = GestureState.Ended;
                        Dispatch(e, a.Edge, a.PointerType, e.Position - a.Start, _tracker.GetVelocity());
                        break;
                    case Tracking:
                        _phase = default;
                        _tracker.AddSample(e.Timestamp, e.Position);
                        if (!IsTerminal) State = GestureState.Failed;
                        break;
                }
                break;

            case "pointercancel":
                _phase = default;
                State = GestureState.Cancelled;
                break;
        }
    }

    bool TryEdgeOf(Point position, out EdgeSwipeEdge edge)
    {
        edge = EdgeSwipeEdge.Left;
        var viewport = Target?.Root?.ViewportSize ?? default;
        if (viewport.Width <= 0 || viewport.Height <= 0) return false;
        float width = EdgeWidth > 0 ? EdgeWidth : 0;
        EdgeSwipeEdge detected;
        if (position.X <= width) detected = EdgeSwipeEdge.Left;
        else if (position.X >= viewport.Width - width) detected = EdgeSwipeEdge.Right;
        else if (position.Y <= width) detected = EdgeSwipeEdge.Top;
        else if (position.Y >= viewport.Height - width) detected = EdgeSwipeEdge.Bottom;
        else return false;
        if (Edge is { } only && only != detected) return false;
        edge = detected;
        return true;
    }

    static float InwardDistance(EdgeSwipeEdge edge, Point total) => edge switch
    {
        EdgeSwipeEdge.Left => total.X,
        EdgeSwipeEdge.Right => -total.X,
        EdgeSwipeEdge.Top => total.Y,
        _ => -total.Y,
    };

    void Dispatch(in PointerEvent e, EdgeSwipeEdge edge, PointerType pointerType, Point distance, Vector2 velocity)
    {
        if (Target?.Root is not { } root) return;
        var edgeSwipe = new EdgeSwipeEvent
        {
            Edge = edge,
            Position = e.Position,
            Distance = distance,
            Velocity = new Point(velocity.X, velocity.Y),
            PointerType = pointerType,
            Timestamp = e.Timestamp,
        };
        root.Input.DispatchGesture(Target, edgeSwipe, EventKind.EdgeSwipe);
    }
}
