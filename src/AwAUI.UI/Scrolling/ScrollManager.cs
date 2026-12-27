using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using AwAUI.Css.Values;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 滚动系统的运行时（每个 <see cref="RenderPipeline"/> 一个）：按帧推进动画与模拟、汇总每帧的 scroll 事件、
/// 把滚轮 / 键盘 / 触摸拖动 / 滚动条操作路由到滚动容器（design/21「嵌套滚动」「滚轮、触控板、键盘」）。
/// 偏移变化只记录在控制器上，几何在下一帧的布局阶段之后施加（<see cref="RenderPipeline"/> 的滚动几何）。
/// </summary>
internal sealed class ScrollManager
{
    readonly RenderPipeline _p;
    readonly List<ScrollController> _active = new();
    readonly List<ScrollController> _geometryDirty = new();
    readonly List<ScrollController> _changed = new();
    readonly List<RevealRequest> _reveals = new();
    UIRoot? _root;
    IDisposable? _wakeTimer;
    double _wakeTimerDue = double.PositiveInfinity;


    /// <summary>键盘方向键一次滚动的距离（逻辑像素）。</summary>
    public const float KeyLineStep = 40f;

    /// <summary>覆盖式滚动条在最后一次活动之后保持可见的时间（秒）与淡出时长（秒）。</summary>
    public const double OverlayHoldSeconds = 1.0, OverlayFadeSeconds = 0.3;

    /// <summary>没有相位信息的精确滚动（逐事件跟随）在最后一个事件之后多久算结束（秒）。</summary>
    public const double GestureEndDelaySeconds = 0.1;

    /// <summary>
    /// 有相位的触控板手势在最后一个滚轮事件之后多久仍没有 Ended / Cancelled 就强制结束（秒）：窗口在手势中途失去焦点、
    /// 平台丢了结束事件时，控制器不会一直处于 <see cref="ScrollController.IsScrolling"/>（覆盖式滚动条不淡出、ScrollEnd 不触发）。
    /// 手指停在触控板上不动时平台也不发事件，所以之后继续滑动会开始一段新的「滚动中」（仍锁定在同一个容器上）。
    /// 由时钟定时器唤醒；没有时钟时随帧推进的时间判定，不为它单独请求帧。
    /// </summary>
    public const double GestureTimeoutSeconds = 0.3;

    /// <summary>
    /// 一段模拟最多推进的时间（秒）：自定义的 <see cref="ScrollPhysics"/> 给出永不结束的模拟（例如无阻尼的弹簧）时，到时强制结束，
    /// 不会无限地请求动画帧。内置物理的模拟都远短于它。
    /// </summary>
    public const double MaxSimulationSeconds = 30;

    public ScrollManager(RenderPipeline pipeline) => _p = pipeline;

    internal void Attach(UIRoot root) => _root = root;

    /// <summary>没有时钟时每帧推进的时间（秒）。</summary>
    const double FrameSeconds = 1.0 / 60;

    double _frameTime;

    /// <summary>
    /// 当前时间（秒）：<see cref="UIRoot.Clock"/>（测试用 <see cref="ManualUIClock"/>）。没有时钟（无窗口的确定性渲染）时按帧推进，
    /// 每帧 1/60 秒，不读墙上时间：同样的输入与帧序列总是给出同样的结果。
    /// </summary>
    public double Now => _root?.Clock is { } clock ? clock.Now.TotalSeconds : _frameTime;

    // ------------------------------------------------------------ 状态变化

    /// <summary>偏移变了：下一帧施加几何、报告 scroll 事件，覆盖式滚动条显示。</summary>
    public void OffsetChanged(ScrollController c)
    {
        if (!_geometryDirty.Contains(c)) _geometryDirty.Add(c);
        if (!_changed.Contains(c)) _changed.Add(c);
        c._lastActivity = Now;
        Activate(c);
    }

    /// <summary>布局后内容变小、偏移被钳制：报告 scroll（几何已在本次遍历中施加）。</summary>
    internal void NoteClamped(ScrollController c)
    {
        if (!_changed.Contains(c)) _changed.Add(c);
    }

    /// <summary>控制器有进行中的动画、手势或滚动条淡出：每帧推进它。</summary>
    public void Activate(ScrollController c)
    {
        if (!_active.Contains(c)) _active.Add(c);
        RequestFrame();
    }

    void RequestFrame() => _root?.OnElementDirty();

    internal bool HasGeometryWork => _geometryDirty.Count > 0 || _reveals.Count > 0;

    /// <summary>需要下一帧：有动画 / 模拟、手势结束的等待、滚动条淡出，或待施加的几何与待报告的事件。</summary>
    public bool NeedsAnimationFrame
    {
        get
        {
            if (_geometryDirty.Count > 0 || _reveals.Count > 0 || _changed.Count > 0) return true;
            double now = Now;
            bool overlay = _p.EffectiveScrollbarStyle == ScrollbarStyle.Overlay;
            bool clock = _root?.Clock is not null;
            foreach (var c in _active)
            {
                if (c._simX is not null || c._simY is not null) return true;
                if (!double.IsNaN(c._preciseBounceAt)) return true;
                if (c._gesture && !double.IsNaN(c._gestureEndDeadline)) return true;
                if (overlay && c._scrollbarOpacity > 0 && !c.IsScrolling && c._scrollbarHover == 0 && c._scrollbarPressed == 0)
                {
                    // 保持可见期间由时钟定时器唤醒；没有时钟时只能逐帧推进
                    if (!clock || now - c._lastActivity >= OverlayHoldSeconds) return true;
                }
            }
            return false;
        }
    }

    internal List<ScrollController> TakeGeometryDirty() => _geometryDirty;

    // ------------------------------------------------------------ 帧

    /// <summary>帧开始（样式之前）：推进动画与模拟，结束到期的手势，更新覆盖式滚动条的不透明度。</summary>
    public void BeginFrame()
    {
        if (_root?.Clock is null) _frameTime += FrameSeconds;
        if (_active.Count == 0) return;
        double now = Now;
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var c = _active[i];
            if (c._element is not { IsAttached: true })
            {
                c._simX = c._simY = null;
                c.CompleteAnimation();
                c._gesture = c._dragging = false;
                c._scrollbarPressed = 0;
                _active.RemoveAt(i);
                continue;
            }
            Advance(c, now);
            UpdateScrollbarOpacity(c, now);
            if (c._simX is null && c._simY is null && !c._gesture && !c._dragging && c._scrollbarPressed == 0
                && c._scrollbarOpacity <= 0 && c._scrollbarHover == 0)
                _active.RemoveAt(i);
        }
    }

    void Advance(ScrollController c, double now)
    {
        double x = c._x, y = c._y;
        if (!double.IsNaN(c._preciseBounceAt) && now >= c._preciseBounceAt && !c._preciseBounceActive)
        {
            c._preciseBounceAt = double.NaN;
            if (c._preciseWheelOverscroll) StartPreciseBounceBack(c, now);
        }
        bool hadSimulation = c._simX is not null || c._simY is not null;
        if (c._simX is { } sx)
        {
            double t = now - c._simStartX;
            x = sx.Position(t);
            if (sx.IsDone(t) || t > MaxSimulationSeconds)
            {
                c._simX = null;
                // 插值结束后清掉标记：否则后续 scroll-snap 或程序滚动会被 ScrollByPrecise
                // 当成上一次精确滚轮而把增量叠加到旧 target 上。
                c._preciseWheelX = false;
            }
        }
        if (c._simY is { } sy)
        {
            double t = now - c._simStartY;
            y = sy.Position(t);
            if (sy.IsDone(t) || t > MaxSimulationSeconds)
            {
                c._simY = null;
                c._preciseWheelY = false;
            }
        }
        // 平滑滚动（滚轮、键盘、程序滚动）不越界：内容在动画中变小时立即钳制到新的范围（惯性 / 回弹的越界由物理决定）
        if (hadSimulation && !c._animationIsFling && !c._preciseWheelOverscroll && c._hasMetrics && !c._dragging)
        {
            x = Math.Max(0, Math.Min(c.MaxOffsetX, x));
            y = Math.Max(0, Math.Min(c.MaxOffsetY, y));
        }
        if (hadSimulation && c._simX is null && c._simY is null)
        {
            // 模拟结束：越界的残余（回弹的容差）钳制回范围内；精确触控板的越界保留到抬手后统一回弹
            if (c._hasMetrics && !c._dragging && !c._preciseWheelOverscroll)
            {
                x = Math.Max(0, Math.Min(c.MaxOffsetX, x));
                y = Math.Max(0, Math.Min(c.MaxOffsetY, y));
            }
            c.CompleteAnimation();
        }
        if (c._preciseBounceActive && c._simX is null && c._simY is null)
            c._preciseBounceActive = false;
        bool gestureEnded = false;
        if (c._gesture && !double.IsNaN(c._gestureEndDeadline) && now >= c._gestureEndDeadline)
        {
            c._gesture = false;
            c._gestureEndDeadline = double.NaN;
            gestureEnded = true;
        }
        else if (c._gesture && double.IsNaN(c._gestureEndDeadline))
        {
            // 手势没有收到结束相位：超时兜底（定时器在最早的到期时刻唤醒一次，此后的事件推迟了到期时刻时在这里重新预约）
            if (now >= c._gestureStaleAt)
            {
                c._gesture = false;
                c._gestureStaleAt = double.PositiveInfinity;
                gestureEnded = true;
            }
            else ScheduleWakeup(c._gestureStaleAt);
        }
        c.SetOffset(x, y);
        // 触控板手势结束或精确滚动动画停下后，越界内容统一启动弹簧回弹。
        if (!c._gesture && !c._dragging && c._simX is null && c._simY is null
            && (gestureEnded || c._preciseWheelOverscroll))
        {
            bool preciseOverscroll = c._preciseWheelOverscroll;
            StartBounceBackIfOutOfRange(c, now, preciseOverscroll ? s_preciseBounceSpring : null);
            c._preciseWheelOverscroll = false;
        }
        // 一次用户输入结束（惯性 / 滚轮动画 / 触控板手势）：尝试吸附到最近的吸附点
        if (c._snapEligible && !c._dragging && !c._gesture && c._simX is null && c._simY is null
            && (gestureEnded || hadSimulation))
        {
            c._snapEligible = false;
            MaybeStartSnap(c);
        }
    }

    void UpdateScrollbarOpacity(ScrollController c, double now)
    {
        float target;
        if (_p.EffectiveScrollbarStyle != ScrollbarStyle.Overlay || ScrollCss.Width(c) == ScrollbarWidth.None) target = 0;
        else if (c.IsScrolling || c._scrollbarHover != 0 || c._scrollbarPressed != 0) target = 1;
        else
        {
            double idle = now - c._lastActivity;
            target = idle < OverlayHoldSeconds ? 1 : (float)Math.Max(0, 1 - (idle - OverlayHoldSeconds) / OverlayFadeSeconds);
            if (target > 0 && idle < OverlayHoldSeconds) ScheduleWakeup(c._lastActivity + OverlayHoldSeconds);
        }
        if (target == c._scrollbarOpacity) return;
        c._scrollbarOpacity = target;
        _p.InvalidateScrollbars(c);
    }

    /// <summary>
    /// 等待期间不出帧：用时钟定时器在 <paramref name="due"/> 唤醒（覆盖式滚动条淡出开始、触控板手势超时；没有时钟时靠每帧推进）。
    /// 只保留最早的一个到期时刻。
    /// </summary>
    void ScheduleWakeup(double due)
    {
        var clock = _root?.Clock;
        if (clock is null || due >= _wakeTimerDue) return;
        _wakeTimer?.Dispose();
        _wakeTimerDue = due;
        _wakeTimer = clock.Schedule(TimeSpan.FromSeconds(Math.Max(0, due - Now)), () =>
        {
            _wakeTimer = null;
            _wakeTimerDue = double.PositiveInfinity;
            RequestFrame();
        });
    }

    readonly List<ScrollController> _pendingEnd = new();

    /// <summary>帧末（绘制之后）：每个偏移变化的控制器报告一次 scroll，停下来的报告 ScrollEnd。</summary>
    public void EndFrame()
    {
        if (_changed.Count == 0 && _pendingEnd.Count == 0) return;
        var list = new List<ScrollController>(_changed);
        foreach (var c in _pendingEnd)
            if (!list.Contains(c)) list.Add(c);
        _changed.Clear();
        _pendingEnd.Clear();
        foreach (var c in list)
        {
            if (c._x != c._reportedX || c._y != c._reportedY)
            {
                var e = new ScrollEvent
                {
                    Offset = new Point((float)c._x, (float)c._y),
                    Delta = new Point((float)(c._x - c._reportedX), (float)(c._y - c._reportedY)),
                    Controller = c,
                };
                c._reportedX = c._x;
                c._reportedY = c._y;
                Raise(c, e);
            }
            if (c.IsScrolling && c._element is { IsAttached: true })
            {
                // 还在滚动：滚动停止的那一帧（模拟结束、手势结束、拖动松手都会请求帧）再检查
                _pendingEnd.Add(c);
            }
            else if (c._movedSinceEnd)
            {
                c._movedSinceEnd = false;
                try
                {
                    c.RaiseScrollEnd();
                }
                catch (Exception ex)
                {
                    _root?.ReportError(ex, c._element?.Owner, ErrorPhase.EventHandler);
                }
            }
        }
    }

    void Raise(ScrollController c, ScrollEvent e)
    {
        try
        {
            c.RaiseScrolled(e);
        }
        catch (Exception ex)
        {
            _root?.ReportError(ex, c._element?.Owner, ErrorPhase.EventHandler);
        }
        if (c._element is { IsAttached: true } el && _root is not null)
        {
            var fresh = new ScrollEvent { Offset = e.Offset, Delta = e.Delta, Controller = c };
            _root.Input.Dispatch(el, fresh, EventKind.Scroll, null);
        }
    }

    // ------------------------------------------------------------ 滚动命令（输入路由用）

    ScrollAnimation ResolveWheelAnimation(ScrollController c) =>
        c.WheelAnimation
        ?? _p.WheelAnimation
        ?? (c.Physics ?? _p.DefaultScrollPhysics)?.GetWheelAnimation()
        ?? ScrollAnimation.DefaultWheel;

    ScrollAnimation ResolvePreciseWheelAnimation(ScrollController c, double elapsedMs) =>
        c.PreciseWheelAnimation
        ?? _p.PreciseWheelAnimation
        ?? (c.Physics ?? _p.DefaultScrollPhysics)?.GetPreciseWheelAnimation(elapsedMs)
        ?? ScrollPhysics.DefaultPreciseWheelAnimation(elapsedMs);

    /// <summary>
    /// 按增量滚动：平滑时叠加到进行中的平滑动画的目标上（滚轮、键盘）。<paramref name="source"/> 不是
    /// <see cref="ScrollSource.Programmatic"/> 时调用 <see cref="NestedScrollConnection"/> 的 pre / post 钩子，并在结束后
    /// 允许一次吸附。
    /// </summary>
    void ScrollBy(ScrollController c, double dx, double dy, bool smooth, TimeSpan duration, ScrollEasing easing, ScrollSource source = ScrollSource.Programmatic)
    {
        c._preciseWheelX = c._preciseWheelY = false;
        c._preciseWheelOverscroll = false;
        c._preciseBounceActive = false;
        c._preciseBounceAt = double.NaN;
        bool hooks = source != ScrollSource.Programmatic && c.NestedConnection is not null;
        var available = new Vector2((float)dx, (float)dy);
        if (hooks)
        {
            var pre = PreScroll(c, available, source);
            dx -= pre.X;
            dy -= pre.Y;
        }
        if (dx == 0 && dy == 0)
        {
            if (hooks) PostScroll(c, default, available, source);
            return;
        }
        // 惯性与程序滚动（ScrollTo / ScrollIntoView）被用户输入整体打断：两个轴都停下，任务完成之后不再推进
        // （否则另一轴上的输入只完成了任务，程序动画仍在本轴上继续）
        if (c._animationIsFling || c._animationTask is not null)
        {
            c._simX = c._simY = null;
            c._animationIsFling = false;
        }
        c.CompleteAnimation();
        double consumedX = 0, consumedY = 0;
        if (!smooth || !_p.SmoothScrolling || duration <= TimeSpan.Zero)
        {
            c._simX = c._simY = null;
            double beforeX = c._x, beforeY = c._y;
            c.SetOffset(c.Clamp(c._x + dx, 0), c.Clamp(c._y + dy, 1));
            consumedX = c._x - beforeX;
            consumedY = c._y - beforeY;
        }
        else
        {
            double now = Now;
            if (dx != 0)
            {
                double from = c._x;
                double baseTarget = c._simX is SmoothScrollSimulation s ? s.Target : c._x;
                double target = c.Clamp(baseTarget + dx, 0);
                c._simX = target != from ? new SmoothScrollSimulation(from, target, duration, easing) : null;
                c._simStartX = now;
                consumedX = target - from;
            }
            if (dy != 0)
            {
                double from = c._y;
                double baseTarget = c._simY is SmoothScrollSimulation s ? s.Target : c._y;
                double target = c.Clamp(baseTarget + dy, 1);
                c._simY = target != from ? new SmoothScrollSimulation(from, target, duration, easing) : null;
                c._simStartY = now;
                consumedY = target - from;
            }
            c._lastActivity = now;
            Activate(c);
        }
        if (hooks) PostScroll(c, new Vector2((float)consumedX, (float)consumedY), available, source);
        if (source == ScrollSource.Programmatic) return;
        // 立即滚动（SmoothScrolling 关闭或时长 ≤ 0）没有模拟来触发结束回调，直接尝试吸附
        if (c._simX is null && c._simY is null)
        {
            c._snapEligible = false;
            MaybeStartSnap(c);
        }
        else
        {
            c._snapEligible = true;
        }
    }

    /// <summary>
    /// 当前帧时间点上模拟应到达的位置。输入可能在同一帧内到达多次；此时不能用上一帧的 Offset 作为下次动画的起点，
    /// 否则若干输入会合并成一次可见跳跃。
    /// </summary>
    static double SimulatedOffset(ScrollController c, int axis, double now)
    {
        var simulation = axis == 0 ? c._simX : c._simY;
        if (simulation is null) return axis == 0 ? c._x : c._y;
        double start = axis == 0 ? c._simStartX : c._simStartY;
        return simulation.Position(Math.Max(0, now - start));
    }

    /// <summary>
    /// 精确设备（Windows 精密触控板、高分辨率滚轮）做帧间插值。与普通滚轮的区别：
    /// 增量叠加到旧 target 上；起点取事件时间点旧模拟应到达的位置，而不是上一帧已经渲染的位置；
    /// 时长默认跟随输入事件间隔，平均速度等于手指速度，不会产生固定几百毫秒的拖尾。
    /// 启用触控板越界回弹的平台保留直接跟随路径，由平台提供系统惯性；其余精确设备由本方法按帧追赶 target。
    /// 带相位的触控板输入始终使用内置的线性间隔插值，不受 <see cref="ScrollController.PreciseWheelAnimation"/> 等配置影响。
    /// </summary>
    void ScrollByPrecise(ScrollController c, double dx, double dy, double now, bool bounceX, bool bounceY, bool isMomentum, bool hasPhase)
    {
        bool hooks = c.NestedConnection is not null;
        var available = new Vector2((float)dx, (float)dy);
        if (hooks)
        {
            var pre = PreScroll(c, available, ScrollSource.Wheel);
            dx -= pre.X;
            dy -= pre.Y;
        }
        if (dx == 0 && dy == 0)
        {
            if (hooks) PostScroll(c, default, available, ScrollSource.Wheel);
            // 空增量（典型是手指停顿到插值结束后抬手的 Ended / Cancelled）同样要唤醒帧循环：
            // 调用方紧接着设置 _gestureEndDeadline，若帧循环已休眠，ScrollEnd 与覆盖滚动条淡出会被
            // 延后到兜底超时。Cancelled 且未越界时顺带停掉残余模拟。
            if (c._simX is null && c._simY is null)
            {
                c._preciseWheelX = c._preciseWheelY = false;
            }
            c._lastActivity = now;
            Activate(c);
            RequestFrame();
            return;
        }

        double fromX = SimulatedOffset(c, 0, now);
        double fromY = SimulatedOffset(c, 1, now);
        // 触控板可能把对角线拆成先横后纵的事件。没有新增量的轴不能被另一轴的事件打断，
        // 否则已经排队的几十像素会在半路被冻结。
        bool keepX = dx == 0 && c._preciseWheelX && c._simX is SmoothScrollSimulation;
        bool keepY = dy == 0 && c._preciseWheelY && c._simY is SmoothScrollSimulation;
        double baseX = dx != 0 && c._preciseWheelX && c._simX is SmoothScrollSimulation sx ? sx.Target : fromX;
        double baseY = dy != 0 && c._preciseWheelY && c._simY is SmoothScrollSimulation sy ? sy.Target : fromY;

        // 用户输入接管程序滚动或旧滚轮动画；没有新输入的精确滚轮轴保留原来的短动画。
        c._animationIsFling = false;
        c.CompleteAnimation();
        if (!keepX) c._simX = null;
        if (!keepY) c._simY = null;

        double last = c._lastPreciseWheelAt;
        c._lastPreciseWheelAt = now;
        double elapsedMs = double.IsFinite(last) ? (now - last) * 1000 : double.PositiveInfinity;
        var animation = hasPhase
            ? ScrollPhysics.DefaultPreciseWheelAnimation(elapsedMs)
            : ResolvePreciseWheelAnimation(c, elapsedMs);

        // 反向输入立即接管：不要先耗尽上一方向尚未追完的 target，否则会出现继续前冲或拉回。
        double inputBaseX = (baseX - fromX) * dx < 0 ? fromX : baseX;
        double inputBaseY = (baseY - fromY) * dy < 0 ? fromY : baseY;
        double targetX = dx != 0
            ? bounceX
                ? inputBaseX + ApplyTrackpadAxisDelta(c, 0, dx, isMomentum, inputBaseX)
                : c.Clamp(inputBaseX + dx, 0)
            : keepX && c._simX is SmoothScrollSimulation px ? px.Target : fromX;
        double targetY = dy != 0
            ? bounceY
                ? inputBaseY + ApplyTrackpadAxisDelta(c, 1, dy, isMomentum, inputBaseY)
                : c.Clamp(inputBaseY + dy, 1)
            : keepY && c._simY is SmoothScrollSimulation py ? py.Target : fromY;
        // 浏览器边缘反馈只有几个像素；限制越界幅度，避免变成甩动/大弹簧。
        // 容器显式指定了滚动物理（例如应用自己要的 BouncingPhysics）时尊重它的回弹幅度，
        // 不用合成边缘反馈的 4–10px 限制去压缩。
        bool subtleOverscroll = c.Physics is null;
        if (bounceX && dx != 0 && subtleOverscroll)
        {
            double limitX = SubtleOverscrollLimit(c, 0);
            targetX = Math.Clamp(targetX, -limitX, c.MaxOffsetX + limitX);
        }
        if (bounceY && dy != 0 && subtleOverscroll)
        {
            double limitY = SubtleOverscrollLimit(c, 1);
            targetY = Math.Clamp(targetY, -limitY, c.MaxOffsetY + limitY);
        }
        bool instant = animation.Duration <= TimeSpan.Zero;
        c._preciseWheelX = keepX || (!instant && dx != 0);
        c._preciseWheelY = keepY || (!instant && dy != 0);
        c._preciseTargetX = targetX;
        c._preciseTargetY = targetY;
        c._preciseBounceActive = false;
        c._preciseWheelOverscroll = c._hasMetrics && (targetX < -0.01 || targetX > c.MaxOffsetX + 0.01 ||
            targetY < -0.01 || targetY > c.MaxOffsetY + 0.01);
        if (instant)
        {
            c.SetOffset(dx != 0 ? targetX : c._x, dy != 0 ? targetY : c._y);
        }
        else
        {
            if (dx != 0)
            {
                c._simX = targetX != fromX
                    ? new SmoothScrollSimulation(fromX, targetX, animation.Duration, animation.Easing)
                    : null;
                c._simStartX = now;
            }
            if (dy != 0)
            {
                c._simY = targetY != fromY
                    ? new SmoothScrollSimulation(fromY, targetY, animation.Duration, animation.Easing)
                    : null;
                c._simStartY = now;
            }
        }
        double consumedX = dx != 0 ? targetX - fromX : 0;
        double consumedY = dy != 0 ? targetY - fromY : 0;
        c._lastActivity = now;
        Activate(c);
        if (hooks)
            PostScroll(c, new Vector2((float)consumedX, (float)consumedY), available, ScrollSource.Wheel);
        c._snapEligible = true;
    }

    /// <summary>滚动容器在 <paramref name="axis"/> 方向上还能否按 <paramref name="delta"/> 的符号滚动（用户滚动）。</summary>
    bool CanScroll(Element e, ScrollController c, int axis, double delta)
    {
        if (delta == 0 || !c._hasMetrics) return false;
        int axes = RenderPipeline.ScrollAxes(e);
        if ((axes & (axis == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY)) == 0) return false;
        double max = axis == 0 ? c.MaxOffsetX : c.MaxOffsetY;
        if (max <= 0) return false;
        double cur = PendingTarget(c, axis);
        return delta < 0 ? cur > 0.01 : cur < max - 0.01;
    }

    /// <summary>平滑动画进行中时以其目标为准（连续的滚轮格数叠加时，判断「还能不能滚」看的是目标）。</summary>
    static double PendingTarget(ScrollController c, int axis)
    {
        var sim = axis == 0 ? c._simX : c._simY;
        if (sim is SmoothScrollSimulation s) return s.Target;
        return axis == 0 ? c._x : c._y;
    }

    /// <summary>控制器显式设置的值优先，否则取 CSS <c>overscroll-behavior</c>（<see cref="ScrollCss"/>）。</summary>
    static OverscrollBehavior BehaviorFor(ScrollController c, int axis) => ScrollCss.Overscroll(c, axis);

    // ------------------------------------------------------------ 吸附（scroll-snap-*）

    /// <summary>吸附动画的时长（毫秒）：用户输入结束后从当前位置平滑到吸附点。</summary>
    public const double SnapAnimationMs = 220;

    readonly List<SnapPoint> _snapPoints = new();

    /// <summary>
    /// 一段用户输入引起的运动结束后调用：按 <c>scroll-snap-type</c> 选择最近的吸附点，用平滑模拟动画到那里。
    /// mandatory 总是吸附；proximity 只在距离不超过 <see cref="ScrollSnap.ProximityThresholdRatio"/> × 视口（且不小于
    /// <see cref="ScrollSnap.MinProximityPixels"/>）时吸附。没有时钟时立即跳过去；目标钳制在 [0, MaxOffset]，
    /// 因此不会破坏越界 / 钳制行为。内容 / 视口变化不会立即重新吸附（等到下一次用户滚动），见 design/21。
    /// </summary>
    void MaybeStartSnap(ScrollController c)
    {
        if (!c._hasMetrics || c._dragging || c._element is not { IsAttached: true }) return;
        bool snapX = ScrollSnap.Enabled(c, 0, out bool mandatoryX);
        bool snapY = ScrollSnap.Enabled(c, 1, out bool mandatoryY);
        if (!snapX && !snapY) return;
        double? targetX = null, targetY = null;
        if (snapX)
        {
            ScrollSnap.Collect(c, 0, _p, _snapPoints);
            targetX = ScrollSnap.Nearest(_snapPoints, c._x, mandatoryX, c._viewportW);
        }
        if (snapY)
        {
            ScrollSnap.Collect(c, 1, _p, _snapPoints);
            targetY = ScrollSnap.Nearest(_snapPoints, c._y, mandatoryY, c._viewportH);
        }
        if (targetX is null && targetY is null) return;
        // 没有时钟（确定的离屏渲染）：没有可推进的时间，直接跳到吸附点
        if (_root?.Clock is null)
        {
            c.SetOffset(targetX ?? c._x, targetY ?? c._y);
            return;
        }
        double now = Now;
        var duration = TimeSpan.FromMilliseconds(SnapAnimationMs);
        if (targetX is { } nx)
        {
            c._simX = new SmoothScrollSimulation(c._x, nx, duration, ScrollEasing.EaseOut);
            c._simStartX = now;
        }
        if (targetY is { } ny)
        {
            c._simY = new SmoothScrollSimulation(c._y, ny, duration, ScrollEasing.EaseOut);
            c._simStartY = now;
        }
        c._animationIsFling = false;
        // 吸附动画不是精确滚轮：清掉标记，避免中途到达的精确滚轮把增量叠加到吸附 target 上。
        c._preciseWheelX = c._preciseWheelY = false;
        c._lastActivity = now;
        Activate(c);
    }

    // ------------------------------------------------------------ 嵌套滚动（NestedScrollConnection）

    Vector2 PreScroll(ScrollController c, Vector2 available, ScrollSource source)
    {
        if (c.NestedConnection is not { } connection) return default;
        try
        {
            return SanitizeConsumed(connection.OnPreScroll(available, source), available);
        }
        catch (Exception ex)
        {
            ReportHookError(c, ex);
            return default;
        }
    }

    Vector2 PostScroll(ScrollController c, Vector2 consumed, Vector2 available, ScrollSource source)
    {
        if (c.NestedConnection is not { } connection) return default;
        try
        {
            return SanitizeConsumed(connection.OnPostScroll(consumed, available, source), available - consumed);
        }
        catch (Exception ex)
        {
            ReportHookError(c, ex);
            return default;
        }
    }

    Vector2 PreFling(ScrollController c, Vector2 velocity)
    {
        if (c.NestedConnection is not { } connection) return default;
        try
        {
            return SanitizeConsumed(connection.OnPreFling(velocity), velocity);
        }
        catch (Exception ex)
        {
            ReportHookError(c, ex);
            return default;
        }
    }

    Vector2 PostFling(ScrollController c, Vector2 consumed, Vector2 available)
    {
        if (c.NestedConnection is not { } connection) return default;
        try
        {
            return SanitizeConsumed(connection.OnPostFling(consumed, available), available - consumed);
        }
        catch (Exception ex)
        {
            ReportHookError(c, ex);
            return default;
        }
    }

    void ReportHookError(ScrollController c, Exception ex) =>
        _root?.ReportError(ex, c._element?.Owner, ErrorPhase.EventHandler);

    /// <summary>
    /// 钩子返回值只保留「与可用量同方向、且不超过可用量」的部分：非有限值、反向值、超额值都被忽略（按未消费处理）。
    /// </summary>
    static Vector2 SanitizeConsumed(Vector2 result, Vector2 available) =>
        new(ClampComponent(result.X, available.X), ClampComponent(result.Y, available.Y));

    static float ClampComponent(float v, float available)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) return 0;
        if (available >= 0) return v <= 0 ? 0 : v >= available ? available : v;
        return v >= 0 ? 0 : v <= available ? available : v;
    }

    /// <summary>
    /// 从 <paramref name="start"/> 向上找第一个能按增量滚动的滚动容器（滚动链）。某个容器自己滚不动但其 overscroll-behavior
    /// 为 contain / none 时链在它这里截断（返回 null，且 <paramref name="blocked"/> 为 true）。
    /// </summary>
    ScrollController? FindScroller(Element? start, double dx, double dy, out bool blocked, bool physicalX = false)
    {
        blocked = false;
        int dominant = Math.Abs(dx) > Math.Abs(dy) ? 0 : 1;
        for (var e = start; e is not null; e = e.Parent)
        {
            if (RenderPipeline.ScrollAxes(e) == 0 || e.Render is not { HasBox: true }) continue;
            var c = e.ScrollController;
            // 键盘 / 触摸给的是物理方向；RTL 容器的行内偏移方向相反
            double cx = physicalX && c._rtl ? -dx : dx;
            if (CanScroll(e, c, 0, cx) || CanScroll(e, c, 1, dy)) return c;
            // 只有在该方向上真的有可滚动溢出的容器才截断滚动链（CSS：overscroll-behavior 作用于滚动容器）
            if (BehaviorFor(c, dominant) != OverscrollBehavior.Auto && HasOverflow(c, dominant))
            {
                blocked = true;
                return null;
            }
        }
        return null;
    }

    static bool HasOverflow(ScrollController c, int axis) => (axis == 0 ? c.MaxOffsetX : c.MaxOffsetY) > 0;

    // ------------------------------------------------------------ 滚轮与触控板

    ScrollController? _latched;
    double _latchedEndedAt = double.PositiveInfinity;
    const double MomentumHandoffSeconds = 0.15;
    /// <summary>越界状态下没有新输入多久就视为抬手（兜底丢失 Ended / momentum Ended 的平台事件）。</summary>
    const double PreciseBounceInactivitySeconds = 0.05;
    static readonly BouncingPhysics s_trackpadBouncing = new();
    // 精确触控板边缘反馈：4–10px 的极轻越界，临界阻尼约 80ms 收敛，接近浏览器合成层的淡回弹。
    static readonly SpringDescription s_preciseBounceSpring = SpringDescription.WithDampingRatio(0.5f, 1200f, 1.0f);

    static double SubtleOverscrollLimit(ScrollController c, int axis) =>
        Math.Clamp((axis == 0 ? c._viewportW : c._viewportH) * 0.01, 4, 10);

    void ClearLatch()
    {
        _latched = null;
        _latchedEndedAt = double.PositiveInfinity;
    }

    bool AllowsTrackpadBounce(ScrollController c, int axis)
    {
        if (c._element is not { IsAttached: true } el) return false;
        int axes = RenderPipeline.ScrollAxes(el);
        if ((axes & (axis == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY)) == 0) return false;
        if (!HasOverflow(c, axis)) return false;
        if (BehaviorFor(c, axis) == OverscrollBehavior.None) return false;
        if (c.Physics is { } custom) return custom.Overscroll == OverscrollMode.Bounce;
        return _p.TrackpadBounceEnabled || _p.DefaultScrollPhysics.Overscroll == OverscrollMode.Bounce;
    }

    ScrollController? FindTrackpadBouncingScroller(Element? start, double dx, double dy)
    {
        int axis = Math.Abs(dx) > Math.Abs(dy) ? 0 : 1;
        for (var e = start; e is not null; e = e.Parent)
        {
            int axes = RenderPipeline.ScrollAxes(e);
            if ((axes & (axis == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY)) == 0 || e.Render is not { HasBox: true }) continue;
            var c = e.ScrollController;
            if (!HasOverflow(c, axis)) continue;
            if (AllowsTrackpadBounce(c, axis)) return c;
            if (BehaviorFor(c, axis) != OverscrollBehavior.Auto) return null;
        }
        return null;
    }

    static double ApplyTrackpadAxisDelta(ScrollController c, int axis, double delta, bool isMomentum, double? at = null)
    {
        if (delta == 0) return 0;
        var m = c.MetricsFor(axis);
        if (at is { } position) m = m.WithPixels(position);
        ScrollPhysics physics = c.Physics is { Overscroll: OverscrollMode.Bounce } custom ? custom : s_trackpadBouncing;
        double applied = physics.ApplyDrag(m, delta);
        if (isMomentum)
        {
            // 系统惯性冲过边界时加重阻尼并限制最大越界量，避免惯性把内容甩得过远
            double cap = Math.Min(Math.Max(m.ViewportDimension * 0.25, 24), 120);
            if (applied < 0 && m.Pixels + applied < m.MinScrollExtent)
            {
                if (m.Pixels <= m.MinScrollExtent) applied *= 0.35;
                double minTarget = m.MinScrollExtent - cap;
                if (m.Pixels + applied < minTarget) applied = Math.Min(0, minTarget - m.Pixels);
            }
            else if (applied > 0 && m.Pixels + applied > m.MaxScrollExtent)
            {
                if (m.Pixels >= m.MaxScrollExtent) applied *= 0.35;
                double maxTarget = m.MaxScrollExtent + cap;
                if (m.Pixels + applied > maxTarget) applied = Math.Max(0, maxTarget - m.Pixels);
            }
        }
        return applied;
    }

    /// <summary>
    /// 精确触控板越界抬手：立即停止输入 target（包括随后可能到来的 momentum），从当前/目标越界位置开始快回弹。
    /// </summary>
    bool StartPreciseBounceBack(ScrollController c, double now)
    {
        if (!c._hasMetrics) return false;
        double x = c._x < 0 || c._x > c.MaxOffsetX ? c._x
            : c._preciseTargetX < 0 || c._preciseTargetX > c.MaxOffsetX ? c._preciseTargetX : c._x;
        double y = c._y < 0 || c._y > c.MaxOffsetY ? c._y
            : c._preciseTargetY < 0 || c._preciseTargetY > c.MaxOffsetY ? c._preciseTargetY : c._y;
        if (!(x < 0 || x > c.MaxOffsetX || y < 0 || y > c.MaxOffsetY)) return false;

        c._simX = c._simY = null;
        c.CompleteAnimation();
        c.SetOffset(x, y);
        c._preciseWheelOverscroll = false;
        c._preciseBounceActive = true;
        c._preciseBounceAt = double.NaN;
        c._gesture = false;
        c._gestureEndDeadline = double.NaN;
        c._gestureStaleAt = double.PositiveInfinity;
        if (StartBounceBackIfOutOfRange(c, now, s_preciseBounceSpring)) return true;
        c._preciseBounceActive = false;
        return false;
    }

    bool StartBounceBackIfOutOfRange(ScrollController c, double now, SpringDescription? spring = null)
    {
        if (!c._hasMetrics) return false;
        var description = spring ?? BouncingPhysics.Spring;
        bool started = false;
        if (c._simX is null && (c._x < 0 || c._x > c.MaxOffsetX))
        {
            double targetX = c._x < 0 ? 0 : c.MaxOffsetX;
            c._simX = new SpringSimulation(description, c._x, targetX, 0);
            c._simStartX = now;
            c._animationIsFling = true;
            started = true;
        }
        if (c._simY is null && (c._y < 0 || c._y > c.MaxOffsetY))
        {
            double targetY = c._y < 0 ? 0 : c.MaxOffsetY;
            c._simY = new SpringSimulation(description, c._y, targetY, 0);
            c._simStartY = now;
            c._animationIsFling = true;
            started = true;
        }
        if (started) Activate(c);
        return started;
    }

    static bool IsOutOfRange(ScrollController c) =>
        c._hasMetrics && (c._x < 0 || c._x > c.MaxOffsetX || c._y < 0 || c._y > c.MaxOffsetY);

    /// <summary>
    /// 滚轮：先向指针下的元素派发 <c>wheel</c>（可取消），再滚动最内层能在该方向滚动的容器（不能滚时沿滚动链交给祖先）。
    /// 触控板手势锁定在开始时选中的容器上直到惯性结束。启用回弹且直接跟随时保留平台原生物理；
    /// 其余精确设备（包括 Win32 DirectManipulation）按帧间插值，越界由阻尼 target 和弹簧回位处理。普通滚轮做可叠加的短动画。
    /// </summary>
    public void OnWheel(in RawPointerEvent raw, Element? target)
    {
        double dx = -raw.WheelDeltaX, dy = -raw.WheelDeltaY;
        bool precise = raw.PreciseWheel;
        // Shift + 纵向滚轮 = 横向（触控板自己就能横向滚动，不交换）
        if ((raw.Modifiers & KeyModifiers.Shift) != 0 && !precise && dx == 0)
        {
            dx = dy;
            dy = 0;
        }
        if (target is not null && _root is not null)
        {
            var we = new WheelEvent
            {
                Position = raw.Position,
                DeltaX = (float)dx,
                DeltaY = (float)dy,
                DeltaMode = raw.WheelDeltaMode,
                IsPrecise = precise,
                ScrollPhase = raw.ScrollPhase,
                MomentumPhase = raw.MomentumPhase,
                Modifiers = raw.Modifiers,
                Timestamp = raw.Timestamp,
            };
            if (!_root.Input.Dispatch(target, we, EventKind.Wheel, null)) return;
        }
        var phase = raw.ScrollPhase;
        var momentum = raw.MomentumPhase;
        if (phase == ScrollPhase.MayBegin)
        {
            ClearLatch();
            double mayBeginNow = Now;
            // 手指放上触控板：停止进行中的惯性 / 动画；若停在越界状态，预约极短兜底确保不移动直接抬手也能回弹
            for (var e = target; e is not null; e = e.Parent)
            {
                if (e._scroll is not { } sc) continue;
                if (sc._simX is not null || sc._simY is not null) sc.Stop();
                if (IsOutOfRange(sc))
                {
                    sc._gesture = true;
                    sc._gestureEndDeadline = mayBeginNow + GestureEndDelaySeconds;
                    sc._gestureStaleAt = double.PositiveInfinity;
                    Activate(sc);
                }
            }
            return;
        }
        bool hasPhase = phase != ScrollPhase.None || momentum != ScrollPhase.None;
        bool trackpadBounce = precise && hasPhase && raw.WheelDeltaMode != WheelDeltaMode.Page;
        double now = Now;
        // 越界抬手已经启动回弹：忽略这次手势随后到达的 momentum，直到真正开始下一次手指手势。
        if (_latched is { _preciseBounceActive: true } returning)
        {
            bool freshGesture = momentum == ScrollPhase.None;
            if (!freshGesture)
            {
                ClearLatch();
                return;
            }
            returning._preciseBounceActive = false;
        }
        if (phase == ScrollPhase.Began)
        {
            ClearLatch();
        }
        else if (!double.IsPositiveInfinity(_latchedEndedAt))
        {
            // 上一段手势已 Ended 但无惯性：只在极短的交接窗口内允许 momentum.Began 继承锁定，
            // 超时或收到新的手指阶段时立即解除锁定，避免跨区域/切换页面后卡在旧容器上
            if (phase != ScrollPhase.None || momentum != ScrollPhase.Began || now - _latchedEndedAt > MomentumHandoffSeconds)
                ClearLatch();
            else
                _latchedEndedAt = double.PositiveInfinity;
        }
        if (momentum == ScrollPhase.Began && _latched is null) ClearLatch();
        // 已卸载/被打断手势残余的孤立惯性（Changed/Ended/Cancelled）：不再劫持指针下的新滚动容器
        if (phase == ScrollPhase.None && momentum != ScrollPhase.None && momentum != ScrollPhase.Began
            && (_latched is null || _latched._element is not { IsAttached: true }))
        {
            ClearLatch();
            return;
        }
        if (raw.WheelDeltaMode == WheelDeltaMode.Page)
        {
            // 平台按窗口一页换算：换回页数，再按目标容器的页尺寸换算
            var vp = _p.Viewport;
            dx = vp.Width > 0 ? dx / vp.Width : 0;
            dy = vp.Height > 0 ? dy / vp.Height : 0;
        }

        ScrollController? c = null;
        if (hasPhase && _latched is { _element.IsAttached: true } latched) c = latched;
        else
        {
            double probeX = dx, probeY = dy;
            c = FindScroller(target ?? _root?.RootElement, probeX, probeY, out _, physicalX: true);
            if (c is null && trackpadBounce && (probeX != 0 || probeY != 0))
                c = FindTrackpadBouncingScroller(target ?? _root?.RootElement, probeX, probeY);
            if (hasPhase)
            {
                _latched = c;
                _latchedEndedAt = double.PositiveInfinity;
            }
        }
        if (c is not null)
        {
            if (c._preciseBounceActive)
            {
                bool freshGesture = momentum == ScrollPhase.None;
                if (!freshGesture)
                {
                    ClearLatch();
                    return;
                }
                c._preciseBounceActive = false;
            }
            // 滚轮增量表达物理方向；RTL 容器从右边缘量起，横向取反
            if (c._rtl) dx = -dx;
            if (raw.WheelDeltaMode == WheelDeltaMode.Page)
            {
                dx *= PageSize(c._viewportW);
                dy *= PageSize(c._viewportH);
            }
            // 只在本容器能滚（或允许触控板橡皮筋越界）的轴上滚（另一轴的增量不传给别的容器，与浏览器一致）
            var el = c._element!;
            bool bounceX = trackpadBounce && AllowsTrackpadBounce(c, 0);
            bool bounceY = trackpadBounce && AllowsTrackpadBounce(c, 1);
            if (!bounceX && !CanScroll(el, c, 0, dx)) dx = 0;
            if (!bounceY && !CanScroll(el, c, 1, dy)) dy = 0;
            // 只在平台显式要求插值时进入插值分支：Win32 DirectManipulation 输出频率低，需要帧间追赶；
            // 而 Linux / Headless 等平台没开 InterpolatePreciseWheel，必须保持原来的直接跟随行为。
            // 没有相位的精确滚轮（老式高分辨率滚轮）仍走插值，避免一次事件跳一整格。
            if (precise && _p.SmoothScrolling && (_p.InterpolatePreciseWheel || !hasPhase))
            {
                c._gesture = true;
                bool ended = (phase is ScrollPhase.Ended or ScrollPhase.Cancelled && momentum == ScrollPhase.None)
                             || momentum is ScrollPhase.Ended or ScrollPhase.Cancelled || !hasPhase;
                // 新手势重置 target；Changed / 系统惯性继续在同一个 target 上叠加。
                if (phase == ScrollPhase.Began) c._preciseWheelX = c._preciseWheelY = false;
                ScrollByPrecise(c, dx, dy, now, bounceX, bounceY, momentum != ScrollPhase.None, hasPhase);
                if (ended && c._preciseWheelOverscroll && StartPreciseBounceBack(c, now))
                {
                    // 越界抬手：已经在当前事件里启动快回弹，后续 momentum 会被忽略。
                }
                else
                {
                    // 越界但结束事件丢失时，50ms 无输入后由 Advance 强制启动回弹。
                    c._preciseBounceAt = c._preciseWheelOverscroll
                        ? now + PreciseBounceInactivitySeconds
                        : double.NaN;
                    if (ended)
                    {
                        c._gestureEndDeadline = now + GestureEndDelaySeconds;
                        c._gestureStaleAt = double.PositiveInfinity;
                    }
                    else
                    {
                        c._gestureEndDeadline = double.NaN;
                        c._gestureStaleAt = now + GestureTimeoutSeconds;
                        ScheduleWakeup(c._gestureStaleAt);
                    }
                }
            }
            else if (precise || hasPhase)
            {
                c._preciseWheelX = c._preciseWheelY = false;
                c._preciseWheelOverscroll = false;
                // 嵌套滚动：父级先拿走一部分（折叠标题栏等），剩下的交给本容器
                var available = new Vector2((float)dx, (float)dy);
                if (c.NestedConnection is not null)
                {
                    var pre = PreScroll(c, available, ScrollSource.Wheel);
                    dx -= pre.X;
                    dy -= pre.Y;
                }
                // 启用回弹的相位精确设备：直接跟随；系统惯性相位同样直接跟随（不叠加自己的惯性）
                c._simX = c._simY = null;
                c.CompleteAnimation();
                c._gesture = true;
                bool ended = (phase is ScrollPhase.Ended or ScrollPhase.Cancelled && momentum == ScrollPhase.None)
                             || momentum is ScrollPhase.Ended or ScrollPhase.Cancelled || !hasPhase;
                // 手势结束后惯性可能紧接着开始：留一小段时间再判定结束
                c._gestureEndDeadline = ended ? now + GestureEndDelaySeconds : double.NaN;
                c._gestureStaleAt = ended ? double.PositiveInfinity : now + GestureTimeoutSeconds;
                if (!ended) ScheduleWakeup(c._gestureStaleAt);
                double beforeX = c._x, beforeY = c._y;
                bool isMomentum = momentum != ScrollPhase.None;
                double nextX = bounceX ? c._x + ApplyTrackpadAxisDelta(c, 0, dx, isMomentum) : c.Clamp(c._x + dx, 0);
                double nextY = bounceY ? c._y + ApplyTrackpadAxisDelta(c, 1, dy, isMomentum) : c.Clamp(c._y + dy, 1);
                c.SetOffset(nextX, nextY);
                c._lastActivity = now;
                Activate(c);
                if (c.NestedConnection is not null)
                    PostScroll(c, new Vector2((float)(c._x - beforeX), (float)(c._y - beforeY)), available, ScrollSource.Wheel);
                c._snapEligible = true;
                // 越界回弹：惯性结束 / 手势取消，或手指在越界位置抬起时，立即启动弹簧回弹
                if (trackpadBounce && IsOutOfRange(c) && (
                    momentum is ScrollPhase.Ended or ScrollPhase.Cancelled
                    || (phase is ScrollPhase.Ended or ScrollPhase.Cancelled && momentum == ScrollPhase.None)))
                {
                    StartBounceBackIfOutOfRange(c, now);
                }
            }
            else
            {
                var animation = _p.SmoothScrolling ? ResolveWheelAnimation(c) : ScrollAnimation.Instant;
                ScrollBy(c, dx, dy, smooth: true, animation.Duration, animation.Easing, ScrollSource.Wheel);
            }
        }
        if (momentum is ScrollPhase.Ended or ScrollPhase.Cancelled || (phase == ScrollPhase.Cancelled && momentum == ScrollPhase.None))
        {
            ClearLatch();
        }
        else if (phase == ScrollPhase.Ended && momentum == ScrollPhase.None && _latched is not null)
        {
            _latchedEndedAt = now;
        }
    }

    static double PageSize(double viewport) => Math.Max(KeyLineStep, viewport * 0.875);

    // ------------------------------------------------------------ 键盘

    Element? _lastPointerScope;

    /// <summary>
    /// 未被处理的按键：方向键、PageUp / PageDown、Home / End、空格（Shift+空格向上）滚动焦点所在的最近滚动容器
    /// （没有焦点时为最近一次点击处的容器，再没有则为视口）。输入框内不处理。返回是否消费。
    /// </summary>
    public bool OnKey(Element target, in RawKeyEvent raw)
    {
        if (raw.Type != RawKeyEventType.Down || target is InputElement) return false;
        if (raw.Key == PhysicalKey.Space && target is ButtonElement) return false;
        var mods = raw.Modifiers;
        if ((mods & (KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.AltGraph)) != 0) return false;
        bool ctrl = (mods & KeyModifiers.Control) != 0, shift = (mods & KeyModifiers.Shift) != 0;
        double dx = 0, dy = 0;
        bool page = false, toStart = false, toEnd = false;
        switch (raw.Key)
        {
            case PhysicalKey.ArrowUp when !ctrl: dy = -KeyLineStep; break;
            case PhysicalKey.ArrowDown when !ctrl: dy = KeyLineStep; break;
            case PhysicalKey.ArrowLeft when !ctrl: dx = -KeyLineStep; break;
            case PhysicalKey.ArrowRight when !ctrl: dx = KeyLineStep; break;
            case PhysicalKey.PageUp when !ctrl: dy = -1; page = true; break;
            case PhysicalKey.PageDown when !ctrl: dy = 1; page = true; break;
            case PhysicalKey.Space when !ctrl: dy = shift ? -1 : 1; page = true; break;
            case PhysicalKey.Home: dy = -1; toStart = true; break;
            case PhysicalKey.End: dy = 1; toEnd = true; break;
            default: return false;
        }
        Element? start = target;
        if (_root is not null && ReferenceEquals(target, _root.RootElement) && _lastPointerScope is { IsAttached: true } scope) start = scope;
        var c = FindScroller(start, dx, dy, out bool blocked, physicalX: true);
        if (c is null) return blocked;
        // 方向键表达的是物理方向：RTL 容器中 ArrowLeft 向行内末尾滚动
        if (c._rtl) dx = -dx;
        if (page) dy *= PageSize(c._viewportH);
        if (toStart) dy = -PendingTarget(c, 1);
        if (toEnd) dy = c.MaxOffsetY - PendingTarget(c, 1);
        ScrollBy(c, dx, dy, smooth: true, TimeSpan.FromMilliseconds(page || toStart || toEnd ? 200 : DesktopPhysics.WheelAnimationMs), ScrollEasing.EaseOut, ScrollSource.Keyboard);
        return true;
    }

    // ------------------------------------------------------------ 程序滚动到可见

    readonly struct RevealRequest
    {
        public RevealRequest(ScrollController? controller, Element element, ScrollAlignment alignment, TaskCompletionSource<bool>? task)
        {
            Controller = controller;
            Element = element;
            Alignment = alignment;
            Task = task;
        }

        /// <summary>为 null 表示沿全部滚动祖先立即揭示（焦点导航）。</summary>
        public ScrollController? Controller { get; }
        public Element Element { get; }
        public ScrollAlignment Alignment { get; }
        public TaskCompletionSource<bool>? Task { get; }
    }

    public Task RequestScrollIntoView(ScrollController c, Element element, ScrollAlignment alignment)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reveals.Add(new RevealRequest(c, element, alignment, tcs));
        RequestFrame();
        return tcs.Task;
    }

    /// <summary>焦点导航（键盘 / 程序聚焦）：下一帧布局之后立即把焦点元素滚动到可见（沿全部滚动祖先，最小滚动量）。</summary>
    public void RevealFocused(Element element)
    {
        for (int i = _reveals.Count - 1; i >= 0; i--)
            if (_reveals[i].Controller is null) _reveals.RemoveAt(i);
        _reveals.Add(new RevealRequest(null, element, ScrollAlignment.Nearest, null));
        RequestFrame();
    }

    /// <summary>布局与几何都是最新的之后执行待处理的「滚动到可见」。</summary>
    internal void ProcessReveals()
    {
        if (_reveals.Count == 0) return;
        var list = _reveals.ToArray();
        _reveals.Clear();
        foreach (var r in list)
        {
            var el = r.Element;
            if (!el.IsAttached || el.Render is not { HasBox: true })
            {
                r.Task?.TrySetResult(false);
                continue;
            }
            if (r.Controller is { } c)
            {
                if (c._element is not { IsAttached: true } se || se.Render is not { HasBox: true })
                {
                    r.Task?.TrySetResult(false);
                    continue;
                }
                var target = TargetFor(c, se, ScrollCss.WithScrollMargin(el, el.BoundingRect), r.Alignment);
                c.StartScrollTo(target.X, target.Y, ScrollCss.DefaultAnimation(c), r.Task ?? new TaskCompletionSource<bool>());
                continue;
            }
            // 焦点揭示：从内到外，每层用最小的滚动量，立即生效；仅滚动用户可滚动轴（overflow: auto / scroll），
            // 不滚动 overflow: hidden / clip 等非用户可滚动轴（例如表格单元格或裁剪卡片），避免触发用户无法滚回的意外偏移。
            var rect = ScrollCss.WithScrollMargin(el, el.BoundingRect);
            for (var e = el.Parent; e is not null; e = e.Parent)
            {
                int axes = RenderPipeline.ScrollAxes(e);
                if ((axes & (RenderPipeline.UserScrollX | RenderPipeline.UserScrollY)) == 0 || e.Render is not { HasBox: true }) continue;
                var sc = e.ScrollController;
                if (!sc._hasMetrics) continue;
                var t = TargetFor(sc, e, rect, ScrollAlignment.Nearest, respectSafeArea: true, userScrollOnly: true);
                double ox = sc._appliedX, oy = sc._appliedY;
                if (t.X == sc._x && t.Y == sc._y) continue;
                sc.Stop();
                sc.SetOffset(t.X, t.Y);
                double nx = _p.SnapOffset(sc.TranslationX(sc._x)), ny = _p.SnapOffset(sc._y);
                rect = rect.Offset((float)-(nx - ox), (float)-(ny - oy));
            }
        }
    }

    /// <summary>使 <paramref name="rect"/>（绝对坐标，按当前已施加的偏移）在容器视口中按对齐方式可见的目标偏移。</summary>
    (double X, double Y) TargetFor(ScrollController c, Element scroller, Rect rect, ScrollAlignment alignment, bool respectSafeArea = false, bool userScrollOnly = false)
    {
        // scroll-padding：视口中用于对齐的区域内缩
        var vp = ScrollCss.WithScrollPadding(scroller, _p.ScrollViewportRect(scroller));
        if (respectSafeArea)
        {
            double bottomInset = _p.SafeAreaInsets.Bottom;
            if (bottomInset > 0)
            {
                float unobstructedBottom = Math.Max(vp.Top, (float)(_p.Viewport.Height - bottomInset));
                if (unobstructedBottom < vp.Bottom)
                    vp = new Rect(vp.X, vp.Y, vp.Width, unobstructedBottom - vp.Y);
            }
        }
        double x = c._appliedX + Delta(rect.Left, rect.Right, vp.Left, vp.Right, alignment);
        double y = c._appliedY + Delta(rect.Top, rect.Bottom, vp.Top, vp.Bottom, alignment);
        var axes = RenderPipeline.ScrollAxes(scroller);
        int maskX = userScrollOnly ? RenderPipeline.UserScrollX : RenderPipeline.ScrollContainerX;
        int maskY = userScrollOnly ? RenderPipeline.UserScrollY : RenderPipeline.ScrollContainerY;
        // 横向 delta 是物理平移量；RTL 下换算回从右边缘量起的逻辑偏移
        if ((axes & maskX) == 0) x = c._x;
        else if (c._rtl) x = -x;
        if ((axes & maskY) == 0) y = c._y;
        return (c.Clamp(x, 0), c.Clamp(y, 1));
    }

    static float Delta(float lo, float hi, float vlo, float vhi, ScrollAlignment alignment)
    {
        switch (alignment)
        {
            case ScrollAlignment.Start: return lo - vlo;
            case ScrollAlignment.End: return hi - vhi;
            case ScrollAlignment.Center: return (lo + hi) / 2 - (vlo + vhi) / 2;
            default:
                if (lo >= vlo && hi <= vhi) return 0;
                // 比视口大时对齐起始边
                if (lo < vlo || hi - lo > vhi - vlo) return lo - vlo;
                return hi - vhi;
        }
    }

    // ------------------------------------------------------------ 指针：滚动条与触摸拖动

    sealed class TouchTrack
    {
        public long PointerId;
        public Point Start, Last;
        public Element? Hit;
        public readonly VelocityTracker Tracker = new();
        public ScrollController? Controller;
        /// <summary>按下时命中元素的 <c>touch-action</c> 允许平移的轴（之后样式变化不影响本次手势）。</summary>
        public bool AllowX, AllowY;
        public bool LockX, LockY;
        public ScrollPhysics? Physics;
    }

    TouchTrack? _touch;

    // 滚动条拖动
    ScrollController? _thumbDrag;
    long _thumbPointer;
    int _thumbAxis;
    float _thumbStartPointer;
    double _thumbStartOffset;
    double _thumbStartMax;
    Point _thumbPosition;

    /// <summary>指定指针当前是否正被滚动条拖动或触摸滚动跟踪。</summary>
    internal bool IsPointerActive(long pointerId) =>
        (_thumbDrag is not null && _thumbPointer == pointerId) || (_touch is { } t && t.PointerId == pointerId);

    /// <summary>指定指针已被滚动条拖动或已锁定的触摸滚动独占消费，后续 Move/Up/Cancel 无需整树命中测试。</summary>
    internal bool IsPointerCapturingScroll(long pointerId) =>
        (_thumbDrag is not null && _thumbPointer == pointerId) || (_touch is { Controller: not null } t && t.PointerId == pointerId);

    /// <summary>
    /// 指针事件的预处理：滚动条上的按下 / 拖动、触摸拖动滚动（越过触摸容差后取消点击）。返回 true 表示事件被滚动系统消费，不再派发给元素。
    /// </summary>
    public bool PreviewPointer(in RawPointerEvent raw, Element? hit)
    {
        if (_thumbDrag is { } td && raw.PointerId == _thumbPointer)
        {
            switch (raw.Type)
            {
                case RawPointerEventType.Move:
                    _thumbPosition = raw.Position;
                    DragThumb(td, raw.Position);
                    return true;
                case RawPointerEventType.Up:
                case RawPointerEventType.Cancel:
                    EndThumbDrag();
                    return true;
                default:
                    return true;
            }
        }
        switch (raw.Type)
        {
            case RawPointerEventType.Down:
            {
                ClearLatch();
                _lastPointerScope = hit;
                if (raw.Device == PointerType.Touch) _p.LastPointerWasTouch = true;
                else if (raw.Device == PointerType.Mouse) _p.LastPointerWasTouch = false;
                if ((raw.Device != PointerType.Mouse || raw.ChangedButton == PointerButtons.Left) && TryScrollbarDown(raw, hit)) return true;
                if (raw.Device != PointerType.Mouse && _touch is null)
                {
                    // 按下时停止惯性（点按停止）
                    for (var e = hit; e is not null; e = e.Parent)
                        if (e._scroll is { } sc && sc._animationIsFling && (sc._simX is not null || sc._simY is not null)) sc.Stop();
                    var action = hit is null ? CssTouchAction.Auto : _p.GetEffectiveTouchAction(hit);
                    bool allowX = action == CssTouchAction.Auto || (action & CssTouchAction.PanX) != 0;
                    bool allowY = action == CssTouchAction.Auto || (action & CssTouchAction.PanY) != 0;
                    // 两个轴都不允许平移：不跟踪，这次手势照常派发给元素
                    if (!allowX && !allowY) return false;
                    var t = new TouchTrack
                    {
                        PointerId = raw.PointerId, Start = raw.Position, Last = raw.Position, Hit = hit,
                        AllowX = allowX, AllowY = allowY,
                    };
                    t.Tracker.AddSample(raw.Timestamp, raw.Position);
                    _touch = t;
                }
                return false;
            }
            case RawPointerEventType.Move:
            {
                if (_touch is { } t && raw.PointerId == t.PointerId) return TouchMove(t, raw);
                if (raw.Device == PointerType.Mouse && raw.Buttons == PointerButtons.None) UpdateHover(raw.Position, hit);
                return false;
            }
            case RawPointerEventType.Up:
            case RawPointerEventType.Cancel:
            {
                if (_touch is { } t && raw.PointerId == t.PointerId)
                {
                    _touch = null;
                    if (t.Controller is { } c)
                    {
                        t.Tracker.AddSample(raw.Timestamp, raw.Position);
                        EndDrag(t, c, raw.Type == RawPointerEventType.Cancel);
                        return true;
                    }
                }
                return false;
            }
            case RawPointerEventType.Leave:
                UpdateHover(new Point(float.NaN, float.NaN), null);
                return false;
        }
        return false;
    }

    bool TouchMove(TouchTrack t, in RawPointerEvent raw)
    {
        t.Tracker.AddSample(raw.Timestamp, raw.Position);
        if (t.Controller is null)
        {
            float mx = raw.Position.X - t.Start.X, my = raw.Position.Y - t.Start.Y;
            float slop = GestureSettings.Default.SlopFor(raw.Device);
            if (mx * mx + my * my <= slop * slop) return false;
            // 主导方向是 touch-action 禁止的轴：整个手势不再接管（例如 pan-x 下以竖向为主的拖动）
            if ((!t.AllowX && Math.Abs(mx) > Math.Abs(my)) || (!t.AllowY && Math.Abs(my) > Math.Abs(mx)))
            {
                _touch = null;
                return false;
            }
            var settings = GestureSettings.Default;
            bool lockX = Math.Abs(my) > settings.AxisLockRatio * Math.Abs(mx);
            bool lockY = Math.Abs(mx) > settings.AxisLockRatio * Math.Abs(my);
            // 禁止的轴在整个拖动与惯性中都锁定
            lockX |= !t.AllowX;
            lockY |= !t.AllowY;
            float probeX = lockX ? 0 : -mx, probeY = lockY ? 0 : -my;
            var c = FindScroller(t.Hit, probeX, probeY, out bool blocked, physicalX: true);
            // 允许越界的物理（回弹）：在边缘也可以拖动（橡皮筋），选最内层在该方向上有可滚动溢出的容器
            if (c is null && !blocked) c = FindBouncingScroller(t.Hit, probeX, probeY);
            if (c is null)
            {
                // 没有能滚的容器：不再跟踪，事件照常派发
                _touch = null;
                return false;
            }
            t.Controller = c;
            t.LockX = lockX;
            t.LockY = lockY;
            t.Physics = c.Physics ?? _p.TouchScrollPhysics ?? _p.DefaultScrollPhysics;
            t.Last = raw.Position;
            c.Stop();
            c._dragging = true;
            Activate(c);
            // 按下变成了滚动：取消这次按下（pointercancel，之后不再有 click）
            _root?.Input.CancelPointerForScroll(raw);
            return true;
        }
        var ctl = t.Controller;
        if (ctl._element is not { IsAttached: true })
        {
            _touch = null;
            return true;
        }
        float dx = t.LockX ? 0 : t.Last.X - raw.Position.X;
        float dy = t.LockY ? 0 : t.Last.Y - raw.Position.Y;
        // 手指位移是物理方向：RTL 容器从右边缘量起，横向增量取反
        if (ctl._rtl) dx = -dx;
        t.Last = raw.Position;
        var physics = t.Physics!;
        var available = new Vector2(dx, dy);
        if (ctl.NestedConnection is not null)
        {
            var pre = PreScroll(ctl, available, ScrollSource.Touch);
            dx -= pre.X;
            dy -= pre.Y;
        }
        double ax = AxisDrag(ctl, 0, dx, physics);
        double ay = AxisDrag(ctl, 1, dy, physics);
        ctl.SetOffset(ctl._x + ax, ctl._y + ay);
        if (ctl.NestedConnection is not null)
            PostScroll(ctl, new Vector2((float)ax, (float)ay), available, ScrollSource.Touch);
        return true;
    }

    ScrollController? FindBouncingScroller(Element? start, float dx, float dy)
    {
        int axis = Math.Abs(dx) > Math.Abs(dy) ? 0 : 1;
        for (var e = start; e is not null; e = e.Parent)
        {
            int axes = RenderPipeline.ScrollAxes(e);
            if ((axes & (axis == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY)) == 0 || e.Render is not { HasBox: true }) continue;
            var c = e.ScrollController;
            if (!HasOverflow(c, axis)) continue;
            var physics = c.Physics ?? _p.TouchScrollPhysics ?? _p.DefaultScrollPhysics;
            if (physics.Overscroll == OverscrollMode.Bounce && BehaviorFor(c, axis) != OverscrollBehavior.None) return c;
            return null;
        }
        return null;
    }

    double AxisDrag(ScrollController c, int axis, double delta, ScrollPhysics physics)
    {
        if (delta == 0) return 0;
        var el = c._element!;
        int axes = RenderPipeline.ScrollAxes(el);
        if ((axes & (axis == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY)) == 0) return 0;
        var m = c.MetricsFor(axis);
        if (BehaviorFor(c, axis) == OverscrollBehavior.None || physics.Overscroll == OverscrollMode.None || physics.Overscroll != OverscrollMode.Bounce)
        {
            // 不越界：截断（拉伸 / 辉光效果尚未绘制，按截断处理）
            double applied = physics.ApplyDrag(m, delta);
            double target = Math.Max(Math.Min(m.Pixels, 0), Math.Min(Math.Max(m.Pixels, m.MaxScrollExtent), m.Pixels + applied));
            return target - m.Pixels;
        }
        return physics.ApplyDrag(m, delta);
    }

    void EndDrag(TouchTrack t, ScrollController c, bool cancelled)
    {
        c._dragging = false;
        if (c._element is not { IsAttached: true }) return;
        var v = cancelled ? Vector2.Zero : t.Tracker.GetVelocity();
        var physics = t.Physics ?? _p.DefaultScrollPhysics;
        double now = Now;
        // 手指速度向上 = 偏移增大；RTL 容器从右边缘量起，横向速度取反
        double velocityX = c._rtl ? v.X : -v.X;
        double velocityY = -v.Y;
        // touch-action 禁止的轴连嵌套滚动联结的 fling 钩子也看不到速度
        if (!t.AllowX) velocityX = 0;
        if (!t.AllowY) velocityY = 0;
        var availableVelocity = new Vector2((float)velocityX, (float)velocityY);
        if (c.NestedConnection is not null)
        {
            // 嵌套滚动：联结可以先消费一部分松手速度（下拉刷新、折叠头部等）
            var pre = PreFling(c, availableVelocity);
            velocityX -= pre.X;
            velocityY -= pre.Y;
        }
        var fx = t.LockX ? null : physics.CreateFling(c.MetricsFor(0), velocityX);
        var fy = t.LockY ? null : physics.CreateFling(c.MetricsFor(1), velocityY);
        // scroll-snap-stop: always —— 惯性不能越过第一个 always 吸附点
        if (fx is not null && ScrollSnap.Enabled(c, 0, out _))
        {
            ScrollSnap.Collect(c, 0, _p, _snapPoints);
            if (ScrollSnap.FirstAlwaysStop(_snapPoints, c._x, velocityX) is { } cap)
                fx = new SnapStopSimulation(fx, cap, velocityX > 0);
        }
        if (fy is not null && ScrollSnap.Enabled(c, 1, out _))
        {
            ScrollSnap.Collect(c, 1, _p, _snapPoints);
            if (ScrollSnap.FirstAlwaysStop(_snapPoints, c._y, velocityY) is { } cap)
                fy = new SnapStopSimulation(fy, cap, velocityY > 0);
        }
        if (BehaviorFor(c, 0) == OverscrollBehavior.None && fx is not null) fx = new ClampedSimulation(fx, 0, c.MaxOffsetX);
        if (BehaviorFor(c, 1) == OverscrollBehavior.None && fy is not null) fy = new ClampedSimulation(fy, 0, c.MaxOffsetY);
        c._simX = fx;
        c._simY = fy;
        c._simStartX = c._simStartY = now;
        c._animationIsFling = fx is not null || fy is not null;
        if (c.NestedConnection is not null)
        {
            var consumedVelocity = new Vector2(fx is null ? 0 : (float)velocityX, fy is null ? 0 : (float)velocityY);
            PostFling(c, consumedVelocity, availableVelocity);
        }
        // 没有惯性但越界（拖动松手在橡皮筋里）：交给下一帧钳制
        if (!c._animationIsFling && (c._x < 0 || c._y < 0 || c._x > c.MaxOffsetX || c._y > c.MaxOffsetY))
            c.SetOffset(c.Clamp(c._x, 0), c.Clamp(c._y, 1));
        Activate(c);
        // 没有惯性（停住松手 / 取消）：直接进入吸附
        if (!c._animationIsFling)
        {
            c._snapEligible = false;
            MaybeStartSnap(c);
        }
        else c._snapEligible = true;
    }

    bool TryScrollbarDown(in RawPointerEvent raw, Element? hit)
    {
        var sb = _p.HitTestScrollbar(raw.Position);
        if (sb.Controller is null && _p.EffectiveScrollbarStyle == ScrollbarStyle.Overlay)
        {
            // 覆盖式滚动条已淡出或刚切页/刚移入尚未重绘命中项时，按几何回退命中，避免首次点拖滑块落空
            for (var e = hit; e is not null; e = e.Parent)
            {
                if (e._scroll is not { _hasMetrics: true } sc || RenderPipeline.ScrollAxes(e) == 0) continue;
                var fallbackGeo = _p.ScrollbarGeometryFor(e);
                if (!fallbackGeo.TrackY.IsEmpty && fallbackGeo.TrackY.Contains(raw.Position)) { sb = new ScrollbarHit(sc, 1, fallbackGeo); break; }
                if (!fallbackGeo.TrackX.IsEmpty && fallbackGeo.TrackX.Contains(raw.Position)) { sb = new ScrollbarHit(sc, 0, fallbackGeo); break; }
            }
        }
        if (sb.Controller is not { } c) return false;
        var geo = sb.Geometry;
        int axis = sb.Axis;
        var thumb = axis == 0 ? geo.ThumbX : geo.ThumbY;
        float p = axis == 0 ? raw.Position.X : raw.Position.Y;
        float t0 = axis == 0 ? thumb.Left : thumb.Top, t1 = axis == 0 ? thumb.Right : thumb.Bottom;
        if (thumb.Width > 0 && thumb.Height > 0 && p >= t0 && p < t1)
        {
            c.Stop();
            _thumbDrag = c;
            _thumbPointer = raw.PointerId;
            _thumbAxis = axis;
            _thumbStartPointer = p;
            _thumbPosition = raw.Position;
            _thumbStartOffset = axis == 0 ? c._x : c._y;
            _thumbStartMax = axis == 0 ? c.MaxOffsetX : c.MaxOffsetY;
            c._scrollbarPressed = axis + 1;
            c._lastActivity = Now;
            _p.InvalidateScrollbars(c);
            Activate(c);
            return true;
        }
        // 点击轨道：朝指针方向翻一页
        double page = PageSize(axis == 0 ? c._viewportW : c._viewportH);
        float dir = p < t0 ? -1 : 1;
        // RTL：滑块从右端开始，点轨道左侧是往行内末尾翻页
        if (axis == 0 && c._rtl) dir = -dir;
        if (axis == 0) ScrollBy(c, dir * page, 0, smooth: true, TimeSpan.FromMilliseconds(200), ScrollEasing.EaseOut, ScrollSource.Scrollbar);
        else ScrollBy(c, 0, dir * page, smooth: true, TimeSpan.FromMilliseconds(200), ScrollEasing.EaseOut, ScrollSource.Scrollbar);
        return true;
    }

    void DragThumb(ScrollController c, Point position)
    {
        if (c._element is not { IsAttached: true } el)
        {
            EndThumbDrag();
            return;
        }
        var geo = _p.ScrollbarGeometryFor(el);
        var track = _thumbAxis == 0 ? geo.TrackX : geo.TrackY;
        var thumb = _thumbAxis == 0 ? geo.ThumbX : geo.ThumbY;
        float trackLen = _thumbAxis == 0 ? track.Width : track.Height;
        float thumbLen = _thumbAxis == 0 ? thumb.Width : thumb.Height;
        double max = _thumbAxis == 0 ? c.MaxOffsetX : c.MaxOffsetY;
        double free = trackLen - thumbLen;
        if (free <= 0 || max <= 0) return;
        float p = _thumbAxis == 0 ? position.X : position.Y;
        if (float.IsNaN(p) || float.IsInfinity(p)) return;
        double delta = (p - _thumbStartPointer) * max / free;
        // RTL 的滑块从右端开始：向左拖动增大行内偏移
        // 拖动中内容尺寸可能变化（变高虚拟化列表边滚边测量）：起始偏移按比例换算到新的范围，滑块才会一直跟着指针；
        // 直接用起始时的像素偏移会让滑块与指针错开，并在每次测量后跳动
        double start = max != _thumbStartMax && _thumbStartMax > 0 ? _thumbStartOffset * max / _thumbStartMax : _thumbStartOffset;
        double offset = _thumbAxis == 0 && c._rtl ? start - delta : start + delta;
        if (_thumbAxis == 0) c.SetOffset(c.Clamp(offset, 0), c._y);
        else c.SetOffset(c._x, c.Clamp(offset, 1));
        c._lastActivity = Now;
    }

    /// <summary>
    /// 内容尺寸在拖动中变化之后，按指针的最近位置重新对齐滑块。<paramref name="c"/> 的该轴没有在拖动滑块时返回 false。
    /// </summary>
    internal bool RealignThumbDrag(ScrollController c, int axis)
    {
        if (!ReferenceEquals(_thumbDrag, c) || _thumbAxis != axis) return false;
        DragThumb(c, _thumbPosition);
        return true;
    }

    void EndThumbDrag()
    {
        var c = _thumbDrag;
        _thumbDrag = null;
        if (c is null) return;
        c._scrollbarPressed = 0;
        c._lastActivity = Now;
        _p.InvalidateScrollbars(c);
        Activate(c);
    }

    ScrollController? _hovered;

    /// <summary>鼠标悬停：经典滚动条的滑块高亮；覆盖式滚动条在指针移到其轨道上时显示。</summary>
    void UpdateHover(Point position, Element? hit)
    {
        ScrollController? next = null;
        int part = 0;
        if (!float.IsNaN(position.X))
        {
            var sb = _p.HitTestScrollbar(position);
            if (sb.Controller is { } c)
            {
                next = c;
                part = sb.Axis + 1;
            }
            else if (_p.EffectiveScrollbarStyle == ScrollbarStyle.Overlay)
            {
                // 隐藏的覆盖式滚动条不参与命中：按几何判断指针是否在某个滚动祖先的轨道上
                for (var e = hit; e is not null; e = e.Parent)
                {
                    if (e._scroll is not { } sc || RenderPipeline.ScrollAxes(e) == 0) continue;
                    var geo = _p.ScrollbarGeometryFor(e);
                    if (geo.TrackY.Contains(position)) { next = sc; part = 2; break; }
                    if (geo.TrackX.Contains(position)) { next = sc; part = 1; break; }
                }
            }
        }
        if (_hovered is { } old && (!ReferenceEquals(old, next) || old._scrollbarHover != part))
        {
            old._scrollbarHover = 0;
            old._lastActivity = Now;
            _p.InvalidateScrollbars(old);
            Activate(old);
        }
        _hovered = next;
        if (next is not null && next._scrollbarHover != part)
        {
            next._scrollbarHover = part;
            next._lastActivity = Now;
            _p.InvalidateScrollbars(next);
            Activate(next);
        }
    }

    // ------------------------------------------------------------ 树变更

    internal void OnSubtreeRemoved(Element removed)
    {
        if (_touch?.Hit is { } h && removed.IsInclusiveAncestorOf(h)) _touch = null;
        if (_thumbDrag?._element is { } te && removed.IsInclusiveAncestorOf(te)) _thumbDrag = null;
        if (_latched?._element is { } le && removed.IsInclusiveAncestorOf(le)) ClearLatch();
        if (_hovered?._element is { } he && removed.IsInclusiveAncestorOf(he)) _hovered = null;
        if (_lastPointerScope is { } ps && removed.IsInclusiveAncestorOf(ps)) _lastPointerScope = null;
    }
}
