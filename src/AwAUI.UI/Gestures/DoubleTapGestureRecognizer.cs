using System;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 双击识别器（design/21）：第一次点按抬起后，在 <see cref="Interval"/>（默认 <see cref="GestureSettings.DoubleTapInterval"/>）与
/// <see cref="MaxDistance"/>（默认 <see cref="GestureSettings.DoubleTapDistance"/>）内再次按下并抬起时胜出，
/// 派发 <see cref="DoubleTapEvent"/>（冒泡，<c>OnDoubleTap</c>）。
/// <list type="bullet">
/// <item>每次按下都通过 <see cref="ArenaEntry.Hold"/> 延后裁决，等第二次点按或超时；超时后一次点按判为失败。</item>
/// <item>超时用 <see cref="UIRoot.Clock"/> 定时器；没有时钟时在下一次按下时按事件时间戳判定（不会永久卡住）。</item>
/// <item>不改变单击 <see cref="TapGestureRecognizer"/> 的行为；需要「单击等双击失败」时由使用方调用 <see cref="GestureRecognizer.RequireFailureOf"/>。</item>
/// </list>
/// </summary>
public sealed class DoubleTapGestureRecognizer : GestureRecognizer
{
    sealed class FirstDown(Point downPosition, PointerType pointerType)
    {
        public Point DownPosition { get; } = downPosition;
        public PointerType PointerType { get; } = pointerType;
    }

    sealed class WaitingSecond(Point upPosition, TimeSpan upTimestamp, PointerType pointerType, ArenaEntry firstEntry)
    {
        public Point UpPosition { get; } = upPosition;
        public TimeSpan UpTimestamp { get; } = upTimestamp;
        public PointerType PointerType { get; } = pointerType;
        public ArenaEntry FirstEntry { get; } = firstEntry;
        public IDisposable? Timer { get; set; }
    }

    sealed class SecondDown(Point downPosition, PointerType pointerType)
    {
        public Point DownPosition { get; } = downPosition;
        public PointerType PointerType { get; } = pointerType;
    }

    internal union PhaseState(FirstDown, WaitingSecond, SecondDown);

    PhaseState _phase;

    /// <summary>两次点按的最大间隔；null 时取 <see cref="GestureSettings.DoubleTapInterval"/>。</summary>
    public TimeSpan? Interval { get; set; }

    /// <summary>两次按下位置之间的最大距离（逻辑像素）；null 时取 <see cref="GestureSettings.DoubleTapDistance"/>。</summary>
    public float? MaxDistance { get; set; }

    /// <summary>只接受主按钮（触摸 / 笔的按下，或鼠标左键）。</summary>
    protected internal override bool AcceptsPointer(in PointerEvent down) => IsPrimaryPointer(down);

    internal override void Reset()
    {
        base.Reset();
        // 第一次点按的待定状态保留：紧接着的按下可能就是第二次点按
        if (_phase is not WaitingSecond) _phase = default;
    }

    protected internal override void OnRejected(long pointerId)
    {
        // 相邻竞技场（第一次点按）的裁决结果不应打断第二次点按
        if (_phase is WaitingSecond w)
        {
            w.Timer?.Dispose();
            _phase = default;
        }
        base.OnRejected(pointerId);
    }

    protected internal override void HandleEvent(in PointerEvent e, ArenaEntry entry)
    {
        switch (e.Type)
        {
            case "pointerdown":
            {
                var interval = Interval ?? Settings.DoubleTapInterval;
                float maxDistance = MaxDistance ?? Settings.DoubleTapDistance;
                if (_phase is WaitingSecond waiting)
                {
                    waiting.Timer?.Dispose();
                    if (e.Timestamp - waiting.UpTimestamp <= interval
                        && WithinDistance(e.Position, waiting.UpPosition, maxDistance))
                    {
                        // 第一次点按的竞技场仍在延后：释放它，避免残留
                        waiting.FirstEntry.Release();
                        _phase = new SecondDown(e.Position, e.PointerType);
                    }
                    else
                    {
                        _phase = new FirstDown(e.Position, e.PointerType);
                    }
                }
                else
                {
                    _phase = new FirstDown(e.Position, e.PointerType);
                }
                // 延后裁决：等第二次点按或超时
                entry.Hold();
                break;
            }

            case "pointermove":
                if (_phase is FirstDown f)
                {
                    if (!WithinDistance(e.Position, f.DownPosition, MaxDistance ?? Settings.SlopFor(e.PointerType)))
                        Fail(entry);
                }
                else if (_phase is SecondDown s)
                {
                    if (!WithinDistance(e.Position, s.DownPosition, MaxDistance ?? Settings.SlopFor(e.PointerType)))
                        Fail(entry);
                }
                break;

            case "pointerup":
                switch (_phase)
                {
                    case SecondDown second:
                        _phase = default;
                        if (!WithinDistance(e.Position, second.DownPosition, MaxDistance ?? Settings.SlopFor(e.PointerType)))
                        {
                            Fail(entry);
                            break;
                        }
                        entry.Accept();
                        State = GestureState.Ended;
                        Dispatch(e, second.PointerType);
                        break;

                    case FirstDown first:
                        if (!WithinDistance(e.Position, first.DownPosition, MaxDistance ?? Settings.SlopFor(e.PointerType)))
                        {
                            Fail(entry);
                            break;
                        }
                        var waiting = new WaitingSecond(e.Position, e.Timestamp, e.PointerType, entry);
                        _phase = waiting;
                        ScheduleTimer(waiting);
                        break;
                }
                break;

            case "pointercancel":
                if (_phase is WaitingSecond w)
                {
                    w.Timer?.Dispose();
                    w.FirstEntry.Reject();
                }
                _phase = default;
                State = GestureState.Cancelled;
                break;
        }
    }

    void ScheduleTimer(WaitingSecond waiting)
    {
        var clock = Target?.Root?.Clock;
        if (clock is null) return;
        var interval = Interval ?? Settings.DoubleTapInterval;
        if (interval < TimeSpan.Zero) interval = TimeSpan.Zero;
        waiting.Timer = clock.Schedule(interval, () =>
        {
            waiting.Timer = null;
            if (!(_phase is WaitingSecond current && ReferenceEquals(current, waiting))) return;
            _phase = default;
            State = GestureState.Failed;
            // 让同一竞技场里的其它识别器（例如要求双击失败的单击）继续裁决
            waiting.FirstEntry.Reject();
        });
    }

    void Fail(ArenaEntry entry)
    {
        State = GestureState.Failed;
        if (_phase is WaitingSecond w)
        {
            w.Timer?.Dispose();
            w.FirstEntry.Reject();
        }
        _phase = default;
        entry.Reject();
    }

    void Dispatch(in PointerEvent e, PointerType pointerType)
    {
        if (Target?.Root is not { } root) return;
        var tap = new DoubleTapEvent
        {
            Position = e.Position,
            PointerType = pointerType,
            Timestamp = e.Timestamp,
        };
        root.Input.DispatchGesture(Target, tap, EventKind.DoubleTap);
    }
}
