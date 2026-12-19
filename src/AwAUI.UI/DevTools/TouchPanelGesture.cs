using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 多指轻触开关 DevTools 面板（触屏设备没有 <c>Ctrl+Shift+I</c>）：同时按下的触摸点数达到阈值时触发一次。
/// <para>
/// 触发那根手指从按下到抬起的事件都被截获，不进入应用；之前已经按下的手指照常交给应用（它们按下时还看不出是手势）。
/// 全部手指抬起后才能再次触发，避免同一次多指按压里手指数量来回变化时反复开关。只处理 <see cref="PointerType.Touch"/>。
/// </para>
/// </summary>
internal sealed class TouchPanelGesture
{
    readonly int _requiredPoints;
    readonly HashSet<long> _down = new();
    long? _swallowed;
    bool _fired;

    public TouchPanelGesture(int requiredPoints) => _requiredPoints = requiredPoints;

    /// <summary>
    /// 处理一个指针事件。返回 true 表示事件属于触发手势的那根手指，应从应用的输入路由中截获；
    /// <paramref name="triggered"/> 为 true 表示本事件完成了手势（调用方切换面板）。
    /// </summary>
    public bool Handle(in RawPointerEvent e, out bool triggered)
    {
        triggered = false;
        if (_requiredPoints < 2 || e.Device != PointerType.Touch) return false;
        switch (e.Type)
        {
            case RawPointerEventType.Down:
                _down.Add(e.PointerId);
                if (!_fired && _down.Count >= _requiredPoints)
                {
                    _fired = true;
                    _swallowed = e.PointerId;
                    triggered = true;
                    return true;
                }
                return false;
            case RawPointerEventType.Up:
            case RawPointerEventType.Cancel:
            case RawPointerEventType.Leave:
            {
                _down.Remove(e.PointerId);
                bool swallow = _swallowed == e.PointerId;
                if (swallow) _swallowed = null;
                if (_down.Count == 0) _fired = false;
                return swallow;
            }
            default:
                return _swallowed == e.PointerId;
        }
    }
}
