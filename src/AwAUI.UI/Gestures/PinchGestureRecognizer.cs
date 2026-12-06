using System;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 捏合识别器（design/21）：观察同时落在命中路径上的两个指针，两指距离相对初始值变化超过
/// <see cref="ScaleThreshold"/>（默认 <see cref="GestureSettings.PinchScaleThreshold"/>）后开始，
/// 派发 <see cref="PinchEvent"/>（冒泡，<c>OnPinch</c>）；两指中点为 <see cref="PinchEvent.Focus"/>。
/// </summary>
public sealed class PinchGestureRecognizer : GestureRecognizer
{
    readonly record struct Tracking(float StartDistance);

    readonly record struct Active(float StartDistance, float LastScale);

    [System.Runtime.CompilerServices.Union]
    readonly struct PhaseState
    {
        const byte TagTracking = 1;
        const byte TagActive = 2;

        readonly float _startDistance;
        readonly float _lastScale;
        readonly byte _tag;

        public PhaseState(Tracking t) { _tag = TagTracking; _startDistance = t.StartDistance; _lastScale = 0f; }
        public PhaseState(Active a) { _tag = TagActive; _startDistance = a.StartDistance; _lastScale = a.LastScale; }

        public static implicit operator PhaseState(Tracking t) => new(t);
        public static implicit operator PhaseState(Active a) => new(a);

        public bool HasValue => _tag != 0;

        public object? Value => _tag switch
        {
            TagTracking => new Tracking(_startDistance),
            TagActive => new Active(_startDistance, _lastScale),
            _ => null,
        };

        public bool TryGetValue(out Tracking value)
        {
            if (_tag == TagTracking) { value = new Tracking(_startDistance); return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out Active value)
        {
            if (_tag == TagActive) { value = new Active(_startDistance, _lastScale); return true; }
            value = default;
            return false;
        }
    }

    PhaseState _phase;

    /// <summary>判为捏合所需的缩放比变化；null 时取 <see cref="GestureSettings.PinchScaleThreshold"/>。</summary>
    public float? ScaleThreshold { get; set; }

    internal override bool UsesAllPointers => true;

    /// <summary><c>touch-action: none</c> 禁止捏合；只有 <c>auto</c>、<c>pinch-zoom</c> 或 <c>manipulation</c> 允许。</summary>
    internal override bool AllowsTouchAction(CssTouchAction action) => AllowsTwoPointerTouchAction(action);

    /// <summary>多指识别器不处理单指针事件。</summary>
    protected internal override void HandleEvent(in PointerEvent e, ArenaEntry entry) { }

    internal override void Reset()
    {
        base.Reset();
        _phase = default;
    }

    internal override void HandleMultiPointer(in MultiPointerEvent e)
    {
        switch (e.Type)
        {
            case "pointerdown":
                if (_phase.HasValue) return; // 第三根手指：保持当前两指
                _phase = new Tracking(Distance(e.First.Position, e.Second.Position));
                State = GestureState.Possible;
                break;

            case "pointermove":
                switch (_phase)
                {
                    case null:
                        return;
                    case Tracking t:
                    {
                        float distance = Distance(e.First.Position, e.Second.Position);
                        if (t.StartDistance <= 1e-4f)
                        {
                            // 两指从同一点出发：以第一次分开的距离为基准
                            _phase = new Tracking(distance);
                            return;
                        }
                        float scale = distance / t.StartDistance;
                        if (Math.Abs(scale - 1f) < Threshold()) return;
                        _phase = new Active(t.StartDistance, scale);
                        State = GestureState.Began;
                        Dispatch(GesturePhase.Started, scale, scale - 1f, e.Focus, e.Changed.PointerType, e.Timestamp);
                        return;
                    }
                    case Active a:
                    {
                        float scale = Distance(e.First.Position, e.Second.Position) / a.StartDistance;
                        float delta = scale - a.LastScale;
                        _phase = new Active(a.StartDistance, scale);
                        State = GestureState.Changed;
                        Dispatch(GesturePhase.Changed, scale, delta, e.Focus, e.Changed.PointerType, e.Timestamp);
                        return;
                    }
                }

            case "pointerup":
                switch (_phase)
                {
                    case Active a:
                        _phase = default;
                        State = GestureState.Ended;
                        Dispatch(GesturePhase.Ended, a.LastScale, 0f, e.Focus, e.Changed.PointerType, e.Timestamp);
                        break;
                    case Tracking:
                        _phase = default;
                        State = GestureState.Failed;
                        break;
                }
                break;

            case "pointercancel":
                if (_phase is Active active)
                    Dispatch(GesturePhase.Cancelled, active.LastScale, 0f, e.Focus, e.Changed.PointerType, e.Timestamp);
                _phase = default;
                State = GestureState.Cancelled;
                break;
        }
    }

    float Threshold()
    {
        float threshold = ScaleThreshold ?? Settings.PinchScaleThreshold;
        return threshold < 0f ? 0f : threshold;
    }

    static float Distance(Point a, Point b)
    {
        var d = b - a;
        return MathF.Sqrt(d.X * d.X + d.Y * d.Y);
    }

    void Dispatch(GesturePhase phase, float scale, float deltaScale, Point focus, PointerType pointerType, TimeSpan timestamp)
    {
        if (Target?.Root is not { } root) return;
        var e = new PinchEvent
        {
            Scale = scale,
            DeltaScale = deltaScale,
            Focus = focus,
            Phase = phase,
            PointerType = pointerType,
            Timestamp = timestamp,
        };
        root.Input.DispatchGesture(Target, e, EventKind.Pinch);
    }
}
