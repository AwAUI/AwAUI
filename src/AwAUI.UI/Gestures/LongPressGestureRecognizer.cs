using System;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 长按识别器（design/21）：按住超过 <see cref="Duration"/>（默认 <see cref="GestureSettings.LongPressDuration"/>）且位移未超出容差时胜出，
/// 派发 <see cref="LongPressEvent"/>（冒泡，<c>OnLongPress</c>）。
/// <list type="bullet">
/// <item>开始后指针移动派发 <see cref="LongPressPhase.Moved"/>，抬起 <see cref="LongPressPhase.Ended"/>，取消 <see cref="LongPressPhase.Cancelled"/>。</item>
/// <item>超时用 <see cref="UIRoot.Clock"/> 定时器；没有时钟时在每次移动 / 抬起时按事件时间戳判定，不会永久卡住。</item>
/// <item>长按不是 CSS 默认手势，<c>touch-action: none</c> 不会阻止它入场。</item>
/// </list>
/// </summary>
public sealed class LongPressGestureRecognizer : GestureRecognizer
{
    sealed class Pressing(Point start, TimeSpan downTimestamp, PointerType pointerType, ArenaEntry entry)
    {
        public Point Start { get; } = start;
        public Point Last { get; set; } = start;
        public TimeSpan DownTimestamp { get; } = downTimestamp;
        public TimeSpan LastTimestamp { get; set; } = downTimestamp;
        public PointerType PointerType { get; } = pointerType;
        public ArenaEntry Entry { get; } = entry;
        public IDisposable? Timer { get; set; }
        public bool Activating { get; set; }
    }

    sealed class Active(Point last, PointerType pointerType)
    {
        public Point Last { get; set; } = last;
        public PointerType PointerType { get; } = pointerType;
    }

    internal union PhaseState(Pressing, Active);

    PhaseState _phase;

    /// <summary>长按所需时长；null 时取 <see cref="GestureSettings.LongPressDuration"/>。</summary>
    public TimeSpan? Duration { get; set; }

    /// <summary>允许的最大位移（逻辑像素）；null 时按 <see cref="GestureSettings.SlopFor"/> 选取。</summary>
    public float? MaxDistance { get; set; }

    /// <summary>只接受主按钮（触摸 / 笔的按下，或鼠标左键）。</summary>
    protected internal override bool AcceptsPointer(in PointerEvent down) => IsPrimaryPointer(down);

    /// <summary>长按与 <c>touch-action</c> 无关（它不是 CSS 默认手势）。</summary>
    internal override bool AllowsTouchAction(CssTouchAction action) => true;

    internal override bool SuppressesTextSelection => _phase is Active;

    /// <summary>赢得竞技场不等于开始长按：必须等时长到达后由定时器 / 时间戳判定。</summary>
    protected internal override void OnAccepted(long pointerId)
    {
        if (State == GestureState.Possible) State = GestureState.Began;
        // 因 RequireFailureOf 被推迟到时长之后才获准时，补上已到期的长按
        if (State == GestureState.Began && _phase is Pressing p)
        {
            var duration = Duration ?? Settings.LongPressDuration;
            if (p.LastTimestamp - p.DownTimestamp >= duration) Activate(p, p.LastTimestamp);
        }
    }

    protected internal override void OnRejected(long pointerId)
    {
        ClearPhase();
        base.OnRejected(pointerId);
    }

    internal override void Reset()
    {
        base.Reset();
        ClearPhase();
    }

    protected internal override void HandleEvent(in PointerEvent e, ArenaEntry entry)
    {
        switch (e.Type)
        {
            case "pointerdown":
                ClearPhase();
                var pressing = new Pressing(e.Position, e.Timestamp, e.PointerType, entry);
                _phase = pressing;
                ScheduleTimer(pressing);
                break;

            case "pointermove":
                if (IsTerminal) break;
                switch (_phase)
                {
                    case Pressing p:
                        p.Last = e.Position;
                        p.LastTimestamp = e.Timestamp;
                        if (ExceedsSlop(p.Start, e.Position, MaxDistance, e.PointerType))
                        {
                            Fail(entry);
                            break;
                        }
                        // 没有时钟时的回退：按住够久就在移动事件上开始
                        MaybeExpire(p, e.Timestamp);
                        break;

                    case Active a:
                        a.Last = e.Position;
                        State = GestureState.Changed;
                        Dispatch(LongPressPhase.Moved, e.Position, a.PointerType, e.Timestamp);
                        break;
                }
                break;

            case "pointerup":
                switch (_phase)
                {
                    case Pressing p:
                        p.Last = e.Position;
                        p.LastTimestamp = e.Timestamp;
                        if (!ExceedsSlop(p.Start, e.Position, MaxDistance, e.PointerType))
                            MaybeExpire(p, e.Timestamp);
                        if (_phase is Active activated)
                        {
                            State = GestureState.Ended;
                            Dispatch(LongPressPhase.Ended, e.Position, activated.PointerType, e.Timestamp);
                        }
                        else
                        {
                            State = GestureState.Failed;
                        }
                        ClearPhase();
                        break;

                    case Active a:
                        State = GestureState.Ended;
                        Dispatch(LongPressPhase.Ended, e.Position, a.PointerType, e.Timestamp);
                        _phase = default;
                        break;
                }
                break;

            case "pointercancel":
                if (_phase is Active active)
                    Dispatch(LongPressPhase.Cancelled, active.Last, active.PointerType, e.Timestamp);
                ClearPhase();
                State = GestureState.Cancelled;
                break;
        }
    }

    void ScheduleTimer(Pressing pressing)
    {
        var clock = Target?.Root?.Clock;
        if (clock is null) return;
        var duration = Duration ?? Settings.LongPressDuration;
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        pressing.Timer = clock.Schedule(duration, () =>
        {
            pressing.Timer = null;
            if (!(_phase is Pressing current && ReferenceEquals(current, pressing))) return;
            Activate(pressing, pressing.DownTimestamp + duration);
        });
    }

    void ClearPhase()
    {
        if (_phase is Pressing p)
        {
            p.Timer?.Dispose();
            p.Timer = null;
        }
        _phase = default;
    }

    /// <summary>没有时钟时的回退：事件时间戳距按下已超过时长则开始。</summary>
    void MaybeExpire(Pressing p, TimeSpan timestamp)
    {
        var duration = Duration ?? Settings.LongPressDuration;
        if (timestamp - p.DownTimestamp < duration) return;
        Activate(p, timestamp);
    }

    void Activate(Pressing p, TimeSpan timestamp)
    {
        if (p.Activating || IsTerminal) return;
        if (!(_phase is Pressing current && ReferenceEquals(current, p))) return;
        if (ExceedsSlop(p.Start, p.Last, MaxDistance, p.PointerType))
        {
            State = GestureState.Failed;
            ClearPhase();
            p.Entry.Reject();
            return;
        }
        p.Activating = true;
        try
        {
            if (State != GestureState.Began) p.Entry.Accept();
            // RequireFailureOf 仍阻止胜出时保持可能（状态不变），等对方失败后再由竞技场裁决
            if (State != GestureState.Began) return;
            p.Timer?.Dispose();
            p.Timer = null;
            _phase = new Active(p.Last, p.PointerType);
            State = GestureState.Began;
            Dispatch(LongPressPhase.Started, p.Last, p.PointerType, timestamp);
        }
        finally
        {
            p.Activating = false;
        }
    }

    void Fail(ArenaEntry entry)
    {
        State = GestureState.Failed;
        ClearPhase();
        entry.Reject();
    }

    void Dispatch(LongPressPhase phase, Point position, PointerType pointerType, TimeSpan timestamp)
    {
        if (Target?.Root is not { } root) return;
        var e = new LongPressEvent
        {
            Position = position,
            Phase = phase,
            PointerType = pointerType,
            Timestamp = timestamp,
        };
        root.Input.DispatchGesture(Target, e, EventKind.LongPress);
    }
}
