using System;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 指针拖动会话：统一管理拖动激活状态、指针 ID、起始位置、指针捕获与自定义拖动负载，
/// 结束时自动释放捕获并清空状态。
/// </summary>
public struct PointerDragSession<T>
{
    Element? _capture;
    long _pointerId;
    Point _startPosition;
    T _state;

    /// <summary>当前是否处于拖动中。</summary>
    public readonly bool IsActive => _capture is not null;

    /// <summary>拖动起始时的指针位置（仅在 <see cref="IsActive"/> 为 true 时有效）。</summary>
    public readonly Point StartPosition => _startPosition;

    /// <summary>拖动开始时捕获的指针 ID（仅在 <see cref="IsActive"/> 为 true 时有效）。</summary>
    public readonly long PointerId => _pointerId;

    /// <summary>与本次拖动关联的自定义状态（例如起始比例、初始尺寸或当前偏移）。</summary>
    public T State
    {
        readonly get => _state;
        set => _state = value;
    }

    /// <summary>开始一次拖动并对 <paramref name="captureTarget"/> 建立指针捕获。</summary>
    public void Begin(Element captureTarget, PointerEvent e, T state)
    {
        if (captureTarget is null) throw new ArgumentNullException(nameof(captureTarget));
        if (IsActive) End();
        captureTarget.SetPointerCapture(e.PointerId);
        _capture = captureTarget;
        _pointerId = e.PointerId;
        _startPosition = e.Position;
        _state = state;
    }

    /// <summary>判断事件是否属于当前正在进行的拖动。</summary>
    public readonly bool IsActiveFor(PointerEvent e) => _capture is not null && e.PointerId == _pointerId;

    /// <summary>如果事件匹配当前拖动的指针则结束拖动并释放捕获。</summary>
    public bool EndIfMatches(PointerEvent e) => EndIfMatches(e, out _);

    /// <summary>如果事件匹配当前拖动的指针则结束拖动、释放捕获并返回本次拖动的状态。</summary>
    public bool EndIfMatches(PointerEvent e, out T state)
    {
        if (!IsActiveFor(e))
        {
            state = default!;
            return false;
        }
        return End(out state);
    }

    /// <summary>结束当前拖动并释放指针捕获。</summary>
    public bool End() => End(out _);

    /// <summary>结束当前拖动、释放指针捕获并返回本次拖动的状态。</summary>
    public bool End(out T state)
    {
        if (_capture is not { } capture)
        {
            state = default!;
            return false;
        }
        long pointerId = _pointerId;
        state = _state;
        _capture = null;
        _pointerId = 0;
        _startPosition = default;
        _state = default!;
        capture.ReleasePointerCapture(pointerId);
        return true;
    }
}
