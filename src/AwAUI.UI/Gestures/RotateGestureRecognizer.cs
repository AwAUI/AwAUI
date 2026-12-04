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
    sealed class Tracking(float lastAngle)
    {
        public float LastAngle { get; set; } = lastAngle;
        public float AccumulatedDegrees { get; set; }
    }

    sealed class Active(float lastAngle, float accumulatedDegrees)
    {
        public float LastAngle { get; set; } = lastAngle;
        public float AccumulatedDegrees { get; set; } = accumulatedDegrees;
    }

    internal union PhaseState(Tracking, Active);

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
                if (_phase.Value is not null) return; // 第三根手指：保持当前两指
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
                        t.LastAngle = angle;
                        t.AccumulatedDegrees += delta;
                        if (Math.Abs(t.AccumulatedDegrees) < Threshold()) return;
                        _phase = new Active(angle, t.AccumulatedDegrees);
                        State = GestureState.Began;
                        Dispatch(GesturePhase.Started, t.AccumulatedDegrees, t.AccumulatedDegrees, e.Focus, e.Changed.PointerType, e.Timestamp);
                        return;
                    }
                    case Active a:
                    {
                        float angle = Angle(e.First.Position, e.Second.Position);
                        float delta = NormalizeDegrees((angle - a.LastAngle) * (180f / MathF.PI));
                        a.LastAngle = angle;
                        a.AccumulatedDegrees += delta;
                        State = GestureState.Changed;
                        Dispatch(GesturePhase.Changed, a.AccumulatedDegrees, delta, e.Focus, e.Changed.PointerType, e.Timestamp);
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
