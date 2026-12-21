using System;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>拖动识别器允许的轴向。</summary>
public enum PanAxis : byte
{
    /// <summary>两个方向都可拖动（默认）。</summary>
    Both,

    /// <summary>只允许水平拖动。</summary>
    X,

    /// <summary>只允许垂直拖动。</summary>
    Y,
}

/// <summary>
/// 拖动识别器：移动超过触摸容差后胜出，随后按增量派发 <see cref="PanEvent"/>（冒泡，<c>OnPan</c>），
/// 并通过 <see cref="Started"/> / <see cref="Changed"/> / <see cref="Ended"/> / <see cref="Cancelled"/> 报告阶段。
/// <list type="bullet">
/// <item>容差取自 <see cref="MaxDistance"/>，为 null 时按 <see cref="GestureSettings.SlopFor"/> 选取。</item>
/// <item>方向锁定：两轴位移相差超过 <see cref="AxisLockRatio"/> 倍时只保留主导轴；<see cref="Axis"/> 可强制单轴。</item>
/// <item>速度由 <see cref="VelocityTracker"/> 估算（逻辑像素每秒）。</item>
/// <item>胜出时捕获指针，拖动离开元素后仍收到 move。</item>
/// </list>
/// </summary>
public sealed class PanGestureRecognizer : GestureRecognizer
{
    readonly record struct Pending(Point Start);

    readonly record struct Active(Point Start, Point Last, bool LockX, bool LockY)
    {
        public Point LockedTotal(Point position)
        {
            var total = position - Start;
            return new Point(LockX ? 0 : total.X, LockY ? 0 : total.Y);
        }

        public Point LockedDelta(Point delta) => new(LockX ? 0 : delta.X, LockY ? 0 : delta.Y);
    }

    [System.Runtime.CompilerServices.Union]
    readonly struct PhaseState
    {
        const byte TagPending = 1;
        const byte TagActive = 2;

        readonly Point _start;
        readonly Point _last;
        readonly byte _tag;
        readonly bool _lockX;
        readonly bool _lockY;

        public PhaseState(Pending p) { _tag = TagPending; _start = p.Start; _last = default; _lockX = false; _lockY = false; }
        public PhaseState(Active a) { _tag = TagActive; _start = a.Start; _last = a.Last; _lockX = a.LockX; _lockY = a.LockY; }

        public static implicit operator PhaseState(Pending p) => new(p);
        public static implicit operator PhaseState(Active a) => new(a);

        public bool HasValue => _tag != 0;

        public object? Value => _tag switch
        {
            TagPending => new Pending(_start),
            TagActive => new Active(_start, _last, _lockX, _lockY),
            _ => null,
        };

        public bool TryGetValue(out Pending value)
        {
            if (_tag == TagPending) { value = new Pending(_start); return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out Active value)
        {
            if (_tag == TagActive) { value = new Active(_start, _last, _lockX, _lockY); return true; }
            value = default;
            return false;
        }
    }

    readonly VelocityTracker _tracker = new();
    PhaseState _phase;

    /// <summary>开始拖动所需的最大位移（逻辑像素）；null 时按 <see cref="GestureSettings.SlopFor"/> 选取。</summary>
    public float? MaxDistance { get; set; }

    /// <summary>允许的拖动轴向（默认 <see cref="PanAxis.Both"/>）。</summary>
    public PanAxis Axis { get; set; } = PanAxis.Both;

    /// <summary>方向锁定比；null 时取 <see cref="GestureSettings.AxisLockRatio"/>。主导轴的位移超过另一轴的这个倍数时锁定。</summary>
    public float? AxisLockRatio { get; set; }

    /// <summary>是否按主导轴锁定（默认 true）。为 false 时两轴增量都保留。</summary>
    public bool LockAxis { get; set; } = true;

    /// <summary>开始拖动（超过容差、方向确定）。</summary>
    public event Action<PanEvent>? Started;

    /// <summary>拖动中，<see cref="PanEvent.Delta"/> 为相对上一次的位移。</summary>
    public event Action<PanEvent>? Changed;

    /// <summary>抬起结束。</summary>
    public event Action<PanEvent>? Ended;

    /// <summary>被取消（<c>pointercancel</c>）。</summary>
    public event Action<PanEvent>? Cancelled;

    protected internal override bool AcceptsPointer(in PointerEvent down) => IsPrimaryPointer(down);

    internal override bool AllowsTouchAction(CssTouchAction action) => (action & CssTouchAction.None) == 0;

    /// <summary>胜出只表示赢得竞技场；真正开始拖动要等移动超过容差，所以不推进状态。</summary>
    protected internal override void OnAccepted(long pointerId) { }

    internal override bool SuppressesTextSelection => State is GestureState.Began or GestureState.Changed or GestureState.Ended;

    internal override void Reset()
    {
        base.Reset();
        _phase = default;
    }

    protected internal override void HandleEvent(in PointerEvent e, ArenaEntry entry)
    {
        switch (e.Type)
        {
            case "pointerdown":
                _phase = new Pending(e.Position);
                _tracker.Reset();
                _tracker.AddSample(e.Timestamp, e.Position);
                break;

            case "pointermove":
                _tracker.AddSample(e.Timestamp, e.Position);
                if (IsTerminal) break;
                switch (_phase)
                {
                    case Pending pending:
                        if (!ExceedsSlop(pending.Start, e.Position, MaxDistance, e.PointerType)) break;
                        if (!ResolveAxis(e.Position - pending.Start, entry, out bool lockX, out bool lockY)) break;
                        entry.Accept();
                        var started = new Active(pending.Start, e.Position, lockX, lockY);
                        _phase = started;
                        State = GestureState.Began;
                        // 拖动开始才捕获指针：普通点击（未越过容差）不改变 click 的目标
                        Target?.SetPointerCapture(e.PointerId);
                        Dispatch(GesturePhase.Started, e, Point.Zero, started.LockedTotal(e.Position), _tracker.GetVelocity());
                        break;

                    case Active active:
                        var delta = e.Position - active.Last;
                        _phase = active with { Last = e.Position };
                        State = GestureState.Changed;
                        Dispatch(GesturePhase.Changed, e, active.LockedDelta(delta),
                            active.LockedTotal(e.Position), _tracker.GetVelocity());
                        break;
                }
                break;

            case "pointerup":
                if (_phase is not Active activeUp || IsTerminal) break;
                _tracker.AddSample(e.Timestamp, e.Position);
                State = GestureState.Ended;
                _phase = default;
                Dispatch(GesturePhase.Ended, e, Point.Zero, activeUp.LockedTotal(e.Position), _tracker.GetVelocity());
                Target?.ReleasePointerCapture(e.PointerId);
                break;

            case "pointercancel":
                if (_phase is Active activeCancel && !IsTerminal)
                {
                    State = GestureState.Cancelled;
                    Dispatch(GesturePhase.Cancelled, e, Point.Zero, activeCancel.LockedTotal(e.Position), default);
                }
                else
                {
                    State = GestureState.Cancelled;
                }
                _phase = default;
                Target?.ReleasePointerCapture(e.PointerId);
                break;
        }
    }

    /// <summary>根据 <see cref="Axis"/> 与 <c>touch-action</c> 决定是否入场；返回 false 表示退出竞技场。</summary>
    bool ResolveAxis(Point total, ArenaEntry entry, out bool lockX, out bool lockY)
    {
        lockX = lockY = false;
        bool allowX = Axis != PanAxis.Y;
        bool allowY = Axis != PanAxis.X;
        var action = TouchAction;
        if (action is not (CssTouchAction.Auto or CssTouchAction.Manipulation))
        {
            bool touchX = (action & (CssTouchAction.PanX | CssTouchAction.PanLeft | CssTouchAction.PanRight)) != 0;
            bool touchY = (action & (CssTouchAction.PanY | CssTouchAction.PanUp | CssTouchAction.PanDown)) != 0;
            allowX &= touchX;
            allowY &= touchY;
        }
        if (!allowX && !allowY)
        {
            State = GestureState.Failed;
            entry.Reject();
            return false;
        }
        // 只允许单轴时，主导方向必须是允许的轴，否则退出（例如 touch-action: pan-x 下的竖直滑动）
        if (allowX != allowY)
        {
            float absX = Math.Abs(total.X), absY = Math.Abs(total.Y);
            if ((!allowX && absX > absY) || (!allowY && absY > absX))
            {
                State = GestureState.Failed;
                entry.Reject();
                return false;
            }
        }
        lockX = !allowX;
        lockY = !allowY;
        if (LockAxis && allowX && allowY)
        {
            float ratio = AxisLockRatio ?? Settings.AxisLockRatio;
            lockX = Math.Abs(total.Y) > ratio * Math.Abs(total.X);
            lockY = Math.Abs(total.X) > ratio * Math.Abs(total.Y);
        }
        return true;
    }

    void Dispatch(GesturePhase phase, in PointerEvent e, Point delta, Point total, Point velocity)
    {
        var pan = new PanEvent
        {
            Position = e.Position,
            Delta = delta,
            Total = total,
            Velocity = velocity,
            Timestamp = e.Timestamp,
        };
        switch (phase)
        {
            case GesturePhase.Started: Started?.Invoke(pan); break;
            case GesturePhase.Changed: Changed?.Invoke(pan); break;
            case GesturePhase.Ended: Ended?.Invoke(pan); break;
            case GesturePhase.Cancelled: Cancelled?.Invoke(pan); break;
        }
        // 高层 pan 事件（OnPan）：每个阶段都派发，阶段由上面的回调区分（PanEvent 没有 Phase）
        if (Target?.Root is { } root)
            root.Input.DispatchGesture(Target, pan, EventKind.Pan);
    }
}
