using System;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 旋转识别器（design/21）：观察同时落在命中路径上的两个指针，两指连线角度相对初始值变化超过
/// <see cref="AngleThreshold"/>（度，默认 <see cref="GestureSettings.RotateAngleThreshold"/>）后开始，
/// 派发 <see cref="RotateEvent"/>（冒泡，<c>OnRotate</c>）；两指中点为 <see cref="RotateEvent.Focus"/>。
/// </summary>
public sealed class RotateGestureRecognizer : GestureRecognizer
{
    readonly record struct Tracking(float LastAngle, float AccumulatedDegrees = 0f);

    readonly record struct Active(float LastAngle, float AccumulatedDegrees);

    [System.Runtime.CompilerServices.Union]
    readonly struct PhaseState
    {
        const byte TagTracking = 1;
        const byte TagActive = 2;

        readonly float _lastAngle;
        readonly float _accumulatedDegrees;
        readonly byte _tag;

        public PhaseState(Tracking t) { _tag = TagTracking; _lastAngle = t.LastAngle; _accumulatedDegrees = t.AccumulatedDegrees; }
        public PhaseState(Active a) { _tag = TagActive; _lastAngle = a.LastAngle; _accumulatedDegrees = a.AccumulatedDegrees; }

        public static implicit operator PhaseState(Tracking t) => new(t);
        public static implicit operator PhaseState(Active a) => new(a);

        public bool HasValue => _tag != 0;

        public object? Value => _tag switch
        {
            TagTracking => new Tracking(_lastAngle, _accumulatedDegrees),
            TagActive => new Active(_lastAngle, _accumulatedDegrees),
            _ => null,
        };

        public bool TryGetValue(out Tracking value)
        {
            if (_tag == TagTracking) { value = new Tracking(_lastAngle, _accumulatedDegrees); return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out Active value)
        {
            if (_tag == TagActive) { value = new Active(_lastAngle, _accumulatedDegrees); return true; }
            value = default;
            return false;
        }
    }

    PhaseState _phase;

    /// <summary>判为旋转所需的角度变化（度）；null 时取 <see cref="GestureSettings.RotateAngleThreshold"/>。</summary>
    public float? AngleThreshold { get; set; }

    internal override bool UsesAllPointers => true;

    /// <summary><c>touch-action: none</c> 禁止旋转；只有 <c>auto</c>、<c>pinch-zoom</c> 或 <c>manipulation</c> 允许。</summary>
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
                _phase = new Tracking(Angle(e.First.Position, e.Second.Position));
                State = GestureState.Possible;
                break;

            case "pointermove":
                switch (_phase)
                {
                    case null:
                        return;
                    case Tracking t:
                    {
                        float angle = Angle(e.First.Position, e.Second.Position);
                        float delta = NormalizeDegrees((angle - t.LastAngle) * (180f / MathF.PI));
                        float acc = t.AccumulatedDegrees + delta;
                        if (Math.Abs(acc) < Threshold())
                        {
                            _phase = new Tracking(angle, acc);
                            return;
                        }
                        _phase = new Active(angle, acc);
                        State = GestureState.Began;
                        Dispatch(GesturePhase.Started, acc, acc, e.Focus, e.Changed.PointerType, e.Timestamp);
                        return;
                    }
                    case Active a:
                    {
                        float angle = Angle(e.First.Position, e.Second.Position);
                        float delta = NormalizeDegrees((angle - a.LastAngle) * (180f / MathF.PI));
                        float acc = a.AccumulatedDegrees + delta;
                        _phase = new Active(angle, acc);
                        State = GestureState.Changed;
                        Dispatch(GesturePhase.Changed, acc, delta, e.Focus, e.Changed.PointerType, e.Timestamp);
                        return;
                    }
                }

            case "pointerup":
                switch (_phase)
                {
                    case Active a:
                        _phase = default;
                        State = GestureState.Ended;
                        Dispatch(GesturePhase.Ended, a.AccumulatedDegrees, 0f, e.Focus, e.Changed.PointerType, e.Timestamp);
                        break;
                    case Tracking:
                        _phase = default;
                        State = GestureState.Failed;
                        break;
                }
                break;

            case "pointercancel":
                if (_phase is Active active)
                    Dispatch(GesturePhase.Cancelled, active.AccumulatedDegrees, 0f, e.Focus, e.Changed.PointerType, e.Timestamp);
                _phase = default;
                State = GestureState.Cancelled;
                break;
        }
    }

    float Threshold()
    {
        float threshold = AngleThreshold ?? Settings.RotateAngleThreshold;
        return threshold < 0f ? 0f : threshold;
    }

    static float Angle(Point a, Point b) => MathF.Atan2(b.Y - a.Y, b.X - a.X);

    static float NormalizeDegrees(float degrees)
    {
        degrees %= 360f;
        if (degrees > 180f) degrees -= 360f;
        else if (degrees <= -180f) degrees += 360f;
        return degrees;
    }

    void Dispatch(GesturePhase phase, float angleDegrees, float deltaDegrees, Point focus, PointerType pointerType, TimeSpan timestamp)
    {
        if (Target?.Root is not { } root) return;
        var e = new RotateEvent
        {
            AngleDegrees = angleDegrees,
            DeltaDegrees = deltaDegrees,
            Focus = focus,
            Phase = phase,
            PointerType = pointerType,
            Timestamp = timestamp,
        };
        root.Input.DispatchGesture(Target, e, EventKind.Rotate);
    }
}
