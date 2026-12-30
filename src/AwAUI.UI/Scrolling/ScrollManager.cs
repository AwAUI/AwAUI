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
    /// 手指停在触控板上时可能没有新事件。平台能确认手指仍在接触时延续该手势。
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

    /// <summary>切换到减少动态效果时立即收回正在显示或排队的越界反馈。</summary>
    internal void CancelEdgeFeedback()
    {
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var c = _active[i];
            if (IsOutOfRange(c) || c._preciseWheelOverscroll) c.Stop();
        }
    }

    /// <summary>仅绘制变换改变；不报告逻辑滚动。</summary>
    internal void StretchChanged(ScrollController c)
    {
        if (!_geometryDirty.Contains(c)) _geometryDirty.Add(c);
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
                if (c.HasAnimation) return true;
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
                c.Stop();
                c._gesture = c._dragging = false;
                c._scrollbarPressed = 0;
                _active.RemoveAt(i);
                continue;
            }
            Advance(c, now);
            UpdateScrollbarOpacity(c, now);
            if (!c.HasAnimation && !c._gesture && !c._dragging && c._scrollbarPressed == 0
                && c._scrollbarOpacity <= 0 && c._scrollbarHover == 0)
                _active.RemoveAt(i);
        }
    }

    void Advance(ScrollController c, double now)
    {
        if (!double.IsNaN(c._preciseBounceAt) && now >= c._preciseBounceAt && !c._preciseBounceActive)
        {
            c._preciseBounceAt = double.NaN;
            if (c._preciseWheelOverscroll) StartPreciseBounceBack(c, now);
        }
        double x = c.MotionX, y = c.MotionY;
        bool hadSimulation = c.HasAnimation;
        if (c._preciseWheelX)
        {
            double t = now - c._simStartX;
            x = c._wheelSegmentX.Position(t);
            c._preciseWheelX = t < c._wheelSegmentX.Duration;
        }
        else if (c._simX is { } sx)
        {
            double t = now - c._simStartX;
            x = sx.Sample(t, out bool done);
            if (done || t > MaxSimulationSeconds) c._simX = null;
        }
        if (c._preciseWheelY)
        {
            double t = now - c._simStartY;
            y = c._wheelSegmentY.Position(t);
            c._preciseWheelY = t < c._wheelSegmentY.Duration;
        }
        else if (c._simY is { } sy)
        {
            double t = now - c._simStartY;
            y = sy.Sample(t, out bool done);
            if (done || t > MaxSimulationSeconds) c._simY = null;
        }
        // 平滑滚动（滚轮、键盘、程序滚动）不越界：内容在动画中变小时立即钳制到新的范围（惯性 / 回弹的越界由物理决定）
        if (hadSimulation && ((!c._animationIsFling && !c._preciseWheelOverscroll) || ReduceMotion) && c._hasMetrics && !c._dragging)
        {
            double clampedX = Math.Clamp(x, 0, c.MaxOffsetX);
            double clampedY = Math.Clamp(y, 0, c.MaxOffsetY);
            // 减少动态效果时，惯性撞边的轴应当停下，避免设置切回后又露出仍在运行的回弹。
            if (c._animationIsFling && clampedX != x) c._simX = null;
            if (c._animationIsFling && clampedY != y) c._simY = null;
            x = clampedX;
            y = clampedY;
        }
        if (hadSimulation && !c.HasAnimation)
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
            if (now >= c._gestureStaleAt && HasTrackpadContact(c))
                c._gestureStaleAt = now + GestureTimeoutSeconds;
            if (now >= c._gestureStaleAt)
            {
                c._gesture = false;
                c._gestureStaleAt = double.PositiveInfinity;
                gestureEnded = true;
            }
            else ScheduleWakeup(c._gestureStaleAt);
        }
        c.SetMotion(x, y);
        // 触控板手势结束或精确滚动动画停下后，越界内容统一启动弹簧回弹。
        if (!c._gesture && !c._dragging && !c.HasAnimation
            && (gestureEnded || c._preciseWheelOverscroll))
        {
            StartBounceBackIfOutOfRange(c, now);
            c._preciseWheelOverscroll = false;
        }
        // 一次用户输入结束（惯性 / 滚轮动画 / 触控板手势）：尝试吸附到最近的吸附点
        if (c._snapEligible && !c._dragging && !c._gesture && !c.HasAnimation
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
    List<ScrollController>? _reportScratch;

    /// <summary>帧末（绘制之后）：每个偏移变化的控制器报告一次 scroll，停下来的报告 ScrollEnd。</summary>
    public void EndFrame()
    {
        if (_changed.Count == 0 && _pendingEnd.Count == 0) return;
        // 回调可再入；派发期间借走暂存表，避免每个滚动帧分配列表及其后备数组。
        var list = _reportScratch ?? new List<ScrollController>();
        _reportScratch = null;
        list.AddRange(_changed);
        foreach (var c in _pendingEnd)
            if (!list.Contains(c)) list.Add(c);
        _changed.Clear();
        _pendingEnd.Clear();
        foreach (var c in list)
        {
            if (c._x != c._reportedX || c._y != c._reportedY)
            {
                var offset = new Point((float)c._x, (float)c._y);
                var delta = new Point((float)(c._x - c._reportedX), (float)(c._y - c._reportedY));
                c._reportedX = c._x;
                c._reportedY = c._y;
                Raise(c, offset, delta);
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
        list.Clear();
        _reportScratch = list;
    }

    void Raise(ScrollController c, Point offset, Point delta)
    {
        try
        {
            c.RaiseScrolled(offset, delta);
        }
        catch (Exception ex)
        {
            _root?.ReportError(ex, c._element?.Owner, ErrorPhase.EventHandler);
        }
        // scroll 不冒泡。处理器可能保留事件对象，仅在实际订阅时各自构造一个。
        if (c._element is { IsAttached: true } el && _root is not null && el.GetHandler(EventKind.Scroll) is not null)
        {
            var fresh = new ScrollEvent { Offset = offset, Delta = delta, Controller = c };
            _root.Input.Dispatch(el, fresh, EventKind.Scroll, null);
        }
    }

    // ------------------------------------------------------------ 滚动命令（输入路由用）

    ScrollAnimation ResolveWheelAnimation(ScrollController c) =>
        c.WheelAnimation
        ?? _p.WheelAnimation
        ?? (c.Physics ?? _p.DefaultScrollPhysics)?.GetWheelAnimation()
        ?? ScrollAnimation.DefaultWheel;

    ScrollAnimation ResolvePreciseWheelAnimation(ScrollController c, double elapsedMs)
    {
        if ((c.PreciseWheelAnimation ?? _p.PreciseWheelAnimation) is { } custom) return custom;
        var physics = c.Physics ?? _p.DefaultScrollPhysics ?? ScrollPhysics.None;
        if (OperatingSystem.IsBrowser() && ReferenceEquals(physics, ScrollPhysics.None))
        {
            double previous = c._previousWheelIntervalMs;
            c._previousWheelIntervalMs = elapsedMs;
            return ScrollPhysics.BrowserPreciseWheelAnimation(elapsedMs, previous);
        }
        return physics.GetPreciseWheelAnimation(elapsedMs) ?? ScrollPhysics.None.GetPreciseWheelAnimation(elapsedMs);
    }

    /// <summary>
    /// 按增量滚动：平滑时叠加到进行中的平滑动画的目标上（滚轮、键盘）。<paramref name="source"/> 不是
    /// <see cref="ScrollSource.Programmatic"/> 时调用 <see cref="NestedScrollConnection"/> 的 pre / post 钩子，并在结束后
    /// 允许一次吸附。
    /// </summary>
    void ScrollBy(ScrollController c, double dx, double dy, bool smooth, TimeSpan duration, ScrollEasing easing, ScrollSource source = ScrollSource.Programmatic)
    {
        if (c.HasStretch) c.Stop();
        c._motionPhysics = null;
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
            bool wheel = source == ScrollSource.Wheel;
            if (dx != 0) consumedX = Retarget(c, 0, dx, now, duration, easing, wheel);
            if (dy != 0) consumedY = Retarget(c, 1, dy, now, duration, easing, wheel);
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

    static double Retarget(ScrollController c, int axis, double delta, double now, TimeSpan duration, ScrollEasing easing, bool wheel)
    {
        double current = axis == 0 ? c._x : c._y;
        double from = current, origin = PendingTarget(c, axis);
        if (wheel && origin != current)
        {
            // wheel 常在下一帧绘制前到达。保留两次输入之间已走过的距离，否则连续输入会反复把动画重置到上一帧。
            // 反向滚动从屏幕上的位置接管，丢弃旧方向尚未显示的余量。
            if ((origin - current) * delta < 0) origin = current;
            else from = c.Clamp(SimulatedOffset(c, axis, now), axis);
        }
        double target = c.Clamp(origin + delta, axis);
        var next = target != current ? new SmoothScrollSimulation(from, target, duration, easing) { FromWheel = wheel } : null;
        if (axis == 0) { c._simX = next; c._simStartX = now; }
        else { c._simY = next; c._simStartY = now; }
        // 嵌套容器只应收到本次实际接收的增量。
        return target - origin;
    }

    /// <summary>
    /// 当前帧时间点上模拟应到达的位置。输入可能在同一帧内到达多次；此时不能用上一帧的 Offset 作为下次动画的起点，
    /// 否则若干输入会合并成一次可见跳跃。
    /// </summary>
    static double SimulatedOffset(ScrollController c, int axis, double now)
    {
        if (axis == 0 && c._preciseWheelX) return c._wheelSegmentX.Position(now - c._simStartX);
        if (axis == 1 && c._preciseWheelY) return c._wheelSegmentY.Position(now - c._simStartY);
        var simulation = axis == 0 ? c._simX : c._simY;
        if (simulation is null) return axis == 0 ? c.MotionX : c.MotionY;
        double start = axis == 0 ? c._simStartX : c._simStartY;
        return simulation.Position(Math.Max(0, now - start));
    }

    /// <summary>
    /// 精确设备（Windows 精密触控板、高分辨率滚轮）做帧间插值。与普通滚轮的区别：
    /// 增量叠加到旧 target 上；起点取事件时间点旧模拟应到达的位置，而不是上一帧已经渲染的位置；
    /// 时长默认跟随输入事件间隔，平均速度等于手指速度，不会产生固定几百毫秒的拖尾。
    /// 没有阶段信号的精确设备和 Windows 的精密触控板按帧追赶 target，其余带阶段的手势直接跟随。
    /// 带相位的触控板输入始终使用内置的线性间隔插值，不受 <see cref="ScrollController.PreciseWheelAnimation"/> 等配置影响。
    /// </summary>
    void ScrollByPrecise(ScrollController c, double dx, double dy, double now, bool bounceX, bool bounceY, bool isMomentum, bool interpolate, bool hasPhase, ScrollPhysics? physics)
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
            // 延后到兜底超时。
            c._lastActivity = now;
            Activate(c);
            return;
        }

        double fromX = SimulatedOffset(c, 0, now);
        double fromY = SimulatedOffset(c, 1, now);
        // 触控板可能把对角线拆成先横后纵的事件。没有新增量的轴不能被另一轴的事件打断，
        // 否则已经排队的几十像素会在半路被冻结。
        // 首包可能恰好被识别成按格滚轮。后续样本明确是精确设备时，接续这一串输入的目标，
        // 不继承程序滚动、键盘或吸附的目标，也不打断另一轴未完成的滚轮动画。
        bool wheelX = !hasPhase && c._simX is SmoothScrollSimulation { FromWheel: true };
        bool wheelY = !hasPhase && c._simY is SmoothScrollSimulation { FromWheel: true };
        double baseX = c._preciseWheelX || wheelX ? PendingTarget(c, 0, now) : fromX;
        double baseY = c._preciseWheelY || wheelY ? PendingTarget(c, 1, now) : fromY;
        if (wheelX && (baseX - c._x) * dx < 0) fromX = c._x;
        if (wheelY && (baseY - c._y) * dy < 0) fromY = c._y;
        c.CompleteAnimation();
        double last = c._lastPreciseWheelAt;
        c._lastPreciseWheelAt = now;
        double elapsedMs = double.IsFinite(last) ? (now - last) * 1000 : double.PositiveInfinity;
        var animation = hasPhase
            ? ScrollPhysics.DefaultPreciseWheelAnimation(elapsedMs)
            : ResolvePreciseWheelAnimation(c, elapsedMs);
        double animDuration = Math.Max(0, animation.Duration.TotalSeconds);
        // 高刷新率触控板（120/240 Hz）下保留低至 1ms 的真实采样间隔，避免 8ms 下限削弱撞边速度。
        double impactDuration = double.IsFinite(elapsedMs) && elapsedMs > 0 && elapsedMs <= DesktopPhysics.PreciseWheelNewGestureMs
            ? Math.Clamp(elapsedMs, 1, 50) / 1000
            : 0.016;
        // 反向输入立即接管：不要先耗尽上一方向尚未追完的 target，否则会出现继续前冲或拉回。
        double inputBaseX = (baseX - fromX) * dx < 0 ? fromX : baseX;
        double inputBaseY = (baseY - fromY) * dy < 0 ? fromY : baseY;
        // 系统惯性只交接一次。一个轴撞边后，另一个轴仍可以继续接收 DirectManipulation 增量。
        var edgePhysics = physics ?? c._motionPhysics;
        if (edgePhysics is not null && (bounceX || bounceY)) c._motionPhysics ??= edgePhysics;
        bool overpan = isMomentum && edgePhysics is OverpanPhysics;
        bool hitX = overpan && bounceX && (_momentumHitX || StartOverpan(c, 0, now, fromX, inputBaseX + dx, impactDuration));
        bool hitY = overpan && bounceY && (_momentumHitY || StartOverpan(c, 1, now, fromY, inputBaseY + dy, impactDuration));
        if (hitX) { _momentumHitX = true; c._preciseWheelX = false; dx = 0; }
        else if (dx != 0 || !wheelX) c._simX = null;
        if (hitY) { _momentumHitY = true; c._preciseWheelY = false; dy = 0; }
        else if (dy != 0 || !wheelY) c._simY = null;
        c._animationIsFling = hitX || hitY;
        double targetX = dx != 0
            ? bounceX && edgePhysics is not null
                ? inputBaseX + ApplyTrackpadAxisDelta(c, edgePhysics, 0, dx, isMomentum, inputBaseX)
                : c.Clamp(inputBaseX + dx, 0)
            : baseX;
        double targetY = dy != 0
            ? bounceY && edgePhysics is not null
                ? inputBaseY + ApplyTrackpadAxisDelta(c, edgePhysics, 1, dy, isMomentum, inputBaseY)
                : c.Clamp(inputBaseY + dy, 1)
            : baseY;
        // 记录已施加阻尼的位移，释放时与手指最后一段运动衔接。
        if (bounceX || bounceY)
            EdgeSample(c, now, dx == 0 ? 0 : targetX - inputBaseX, dy == 0 ? 0 : targetY - inputBaseY, isMomentum);
        c._preciseBounceActive = false;
        c._preciseWheelOverscroll = c._hasMetrics && (
            !hitX && (targetX < -0.01 || targetX > c.MaxOffsetX + 0.01) ||
            !hitY && (targetY < -0.01 || targetY > c.MaxOffsetY + 0.01));
        bool instant = !interpolate || animDuration <= 0;
        if (instant)
        {
            if (dx != 0) c._preciseWheelX = false;
            if (dy != 0) c._preciseWheelY = false;
            c.SetMotion(hitX ? c.MotionX : (dx != 0 ? targetX : c.MotionX), hitY ? c.MotionY : (dy != 0 ? targetY : c.MotionY));
        }
        else
        {
            if (dx != 0)
            {
                c._wheelSegmentX = new(fromX, targetX, animDuration, animation.Easing);
                c._preciseWheelX = targetX != fromX;
                c._simStartX = now;
            }
            if (dy != 0)
            {
                c._wheelSegmentY = new(fromY, targetY, animDuration, animation.Easing);
                c._preciseWheelY = targetY != fromY;
                c._simStartY = now;
            }
        }
        double consumedX = dx != 0 ? targetX - inputBaseX : 0;
        double consumedY = dy != 0 ? targetY - inputBaseY : 0;
        c._lastActivity = now;
        Activate(c);
        if (hooks)
            PostScroll(c, new Vector2((float)consumedX, (float)consumedY), available, ScrollSource.Wheel);
        c._snapEligible = true;
    }

    // 从当前显示位置出发，用本次增量和待插值的距离估算碰撞速度。
    // 穿过边界的时刻由物理模拟求解，后续惯性尾包不能再次将同一轴推出去。
    static bool StartOverpan(ScrollController c, int axis, double now, double from, double target, double duration)
    {
        if (target >= 0 && target <= (axis == 0 ? c.MaxOffsetX : c.MaxOffsetY)) return false;
        var metrics = c.MetricsFor(axis).WithPixels(from);
        var simulation = ScrollPhysics.Overpan.CreateFling(metrics, (target - from) / duration);
        if (simulation is null) return false;
        if (axis == 0) { c._simX = simulation; c._simStartX = now; }
        else { c._simY = simulation; c._simStartY = now; }
        return true;
    }

    /// <summary>滚动容器在 <paramref name="axis"/> 方向上还能否按 <paramref name="delta"/> 的符号滚动（用户滚动）。</summary>
    static bool CanScroll(int axes, ScrollController c, int axis, double delta, double? preciseAt)
    {
        if (delta == 0 || !c._hasMetrics) return false;
        if ((axes & (axis == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY)) == 0) return false;
        double max = axis == 0 ? c.MaxOffsetX : c.MaxOffsetY;
        if (max <= 0) return false;
        double cur = PendingTarget(c, axis, preciseAt);
        return delta < 0 ? cur > 0.01 : cur < max - 0.01;
    }

    /// <summary>平滑动画进行中时以其目标为准（连续的滚轮格数叠加时，判断「还能不能滚」看的是目标）。</summary>
    static double PendingTarget(ScrollController c, int axis, double? preciseAt = null)
    {
        if (axis == 0 && c._preciseWheelX) return c._wheelSegmentX.Target;
        if (axis == 1 && c._preciseWheelY) return c._wheelSegmentY.Target;
        var sim = axis == 0 ? c._simX : c._simY;
        // Retarget 只在收到该轴的增量时重置模拟起点。新手势应从当前模拟位置接管；
        // 选择滚动容器时也用同一位置，否则尚未到达的边界会把输入交给外层。
        if (sim is SmoothScrollSimulation { FromWheel: true } && preciseAt is { } now
            && now > (axis == 0 ? c._simStartX : c._simStartY) + DesktopPhysics.PreciseWheelNewGestureMs / 1000)
            return SimulatedOffset(c, axis, now);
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
    /// 沿滚动链优先选择能消耗增量的容器。同时记下允许回弹的最内层容器，
    /// 只有整条链都到达边界时才使用它。普通滚轮与键盘不提供 <paramref name="edgeSource"/>。
    /// </summary>
    ScrollController? FindScroller(Element? start, double dx, double dy, out bool blocked, ScrollSource? edgeSource = null, double? preciseAt = null)
    {
        blocked = false;
        int dominant = Math.Abs(dx) > Math.Abs(dy) ? 0 : 1;
        int userAxis = dominant == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY;
        ScrollController? edge = null;
        for (var e = start; e is not null; e = e.Parent)
        {
            int axes = RenderPipeline.ScrollAxes(e);
            if (axes == 0 || e.Render is not { HasBox: true }) continue;
            var c = e.ScrollController;
            // 输入给的是物理方向，RTL 容器的行内偏移方向相反。
            if (CanScroll(axes, c, 0, c._rtl ? -dx : dx, preciseAt) || CanScroll(axes, c, 1, dy, preciseAt)) return c;
            if (!HasOverflow(c, dominant)) continue;

            var behavior = BehaviorFor(c, dominant);
            if (edge is null && edgeSource is { } source && (axes & userAxis) != 0 && behavior != OverscrollBehavior.None)
            {
                var physics = source == ScrollSource.Touch ? TouchPhysics(c) : TrackpadPhysics(c);
                if (EdgeMotion.Enabled(physics)) edge = c;
            }
            // contain 允许本层回弹，none 连本层回弹也禁用。两者均阻止继续向上传递。
            if (behavior != OverscrollBehavior.Auto)
            {
                blocked = true;
                break;
            }
        }
        return edge;
    }

    static bool HasOverflow(ScrollController c, int axis) => (axis == 0 ? c.MaxOffsetX : c.MaxOffsetY) > 0;

    // ------------------------------------------------------------ 滚轮与触控板

    ScrollController? _latched;
    // 手势和随后的系统惯性共用同一组物理参数，切换预设不应把正在越界的内容突然钳回边界。
    ScrollPhysics? _latchedPhysics;
    bool _momentumHitX, _momentumHitY;
    double _latchedEndedAt = double.PositiveInfinity;
    const double MomentumHandoffSeconds = 0.15;
    /// <summary>越界状态下没有新输入多久就视为抬手（兜底丢失 Ended / momentum Ended 的平台事件）。</summary>
    const double PreciseBounceInactivitySeconds = 0.05;
    const double InferredGestureSeconds = 0.085;
    double _lastContactWheel = double.NegativeInfinity;
    bool ReduceMotion => _p.StyleEngine.Environment.Media.PrefersReducedMotion;

    bool HasTrackpadContact(ScrollController c) =>
        c == _latched && _root?.Host?.Window.HasTrackpadScrollContact == true;

    ScrollPhysics TrackpadPhysics(ScrollController c) => c.Physics ?? _p.EffectiveTrackpadPhysics;

    void ClearLatch()
    {
        _latched = null;
        _latchedPhysics = null;
        _momentumHitX = _momentumHitY = false;
        _latchedEndedAt = double.PositiveInfinity;
    }

    static double ApplyTrackpadAxisDelta(ScrollController c, ScrollPhysics physics, int axis, double delta, bool isMomentum, double? at = null)
    {
        if (delta == 0) return 0;
        var m = c.MetricsFor(axis);
        if (at is { } position) m = m.WithPixels(position);
        double applied = EdgeMotion.Apply(physics, m, delta);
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
        double x = c.MotionX < 0 || c.MotionX > c.MaxOffsetX ? c.MotionX
            : c._preciseWheelX && (c._wheelSegmentX.Target < 0 || c._wheelSegmentX.Target > c.MaxOffsetX) ? c._wheelSegmentX.Target : c.MotionX;
        double y = c.MotionY < 0 || c.MotionY > c.MaxOffsetY ? c.MotionY
            : c._preciseWheelY && (c._wheelSegmentY.Target < 0 || c._wheelSegmentY.Target > c.MaxOffsetY) ? c._wheelSegmentY.Target : c.MotionY;
        if (!(x < 0 || x > c.MaxOffsetX || y < 0 || y > c.MaxOffsetY)) return false;

        c._simX = c._simY = null;
        c.CompleteAnimation();
        c._preciseWheelX = c._preciseWheelY = false;
        c.SetMotion(x, y);
        c._preciseWheelOverscroll = false;
        c._preciseBounceActive = true;
        c._preciseBounceAt = double.NaN;
        c._gesture = false;
        c._gestureEndDeadline = double.NaN;
        c._gestureStaleAt = double.PositiveInfinity;
        if (StartBounceBackIfOutOfRange(c, now)) return true;
        c._preciseBounceActive = false;
        return false;
    }

    bool StartBounceBackIfOutOfRange(ScrollController c, double now)
    {
        if (!IsOutOfRange(c)) return false;
        if (ReduceMotion)
        {
            c.Stop();
            return false;
        }
        var physics = c._motionPhysics ?? ScrollPhysics.Elastic;
        var velocity = now - c._edgeSampleAt < 0.045 ? c._edgeVelocity : default;
        bool started = false;
        if (c._simX is null && c.MetricsFor(0) is { OutOfRange: true } mx)
        {
            c._simX = EdgeMotion.Release(physics, mx, velocity.X) ?? EdgeMotion.Return(mx, 0, BouncingPhysics.Spring, 0);
            c._simStartX = now;
            started = true;
        }
        if (c._simY is null && c.MetricsFor(1) is { OutOfRange: true } my)
        {
            c._simY = EdgeMotion.Release(physics, my, velocity.Y) ?? EdgeMotion.Return(my, 0, BouncingPhysics.Spring, 0);
            c._simStartY = now;
            started = true;
        }
        if (started)
        {
            c._animationIsFling = true;
            c._preciseBounceActive = true;
            c._edgeVelocity = default;
            Activate(c);
        }
        return started;
    }

    // 只传递最近的实际位移速度，不给带系统惯性的触控板叠加第二段惯性。
    static void EdgeSample(ScrollController c, double now, double dx, double dy, bool momentum)
    {
        double dt = now - c._edgeSampleAt;
        c._edgeSampleAt = now;
        c._edgeVelocity = !momentum && dt is > 0.001 and < 0.065
            ? new Vector2((float)(dx / dt), (float)(dy / dt)) * 0.45f
            : default;
    }

    static bool IsOutOfRange(ScrollController c) =>
        c._hasMetrics && (c.HasStretch || c._x < 0 || c._x > c.MaxOffsetX || c._y < 0 || c._y > c.MaxOffsetY);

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
        if (target is not null && _root is not null && InputManager.HasHandlerOnPath(target, EventKind.Wheel))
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
                if (sc.HasAnimation) sc.Stop(holdEdge: true);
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
        double now = Now;
        // XI2、旧版 GDK 和 WM_POINTERWHEEL 可识别来源，却没有完整相位。
        // 只补全已确认来自触控板的像素事件，高精度鼠标滚轮继续走无相位路径。
        bool inferred = precise && raw.Device == PointerType.Touch && raw.WheelDeltaMode == WheelDeltaMode.Pixel
            && phase == ScrollPhase.None && momentum == ScrollPhase.None;
        if (inferred)
        {
            phase = _latched is not null && now - _lastContactWheel < InferredGestureSeconds
                ? ScrollPhase.Changed : ScrollPhase.Began;
            _lastContactWheel = now;
        }
        else _lastContactWheel = double.NegativeInfinity;
        bool hasPhase = phase != ScrollPhase.None || momentum != ScrollPhase.None;
        bool trackpadBounce = precise && hasPhase && raw.WheelDeltaMode != WheelDeltaMode.Page && !ReduceMotion;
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

        double? preciseAt = precise && !hasPhase ? now : null;
        ScrollController? c = null;
        if (hasPhase && _latched is { _element.IsAttached: true } latched) c = latched;
        else
        {
            double probeX = dx, probeY = dy;
            if (precise && hasPhase && dx != 0 && dy != 0)
            {
                // 选择嵌套容器时忽略次轴上的微小位移，避免横向列表到边时被外层纵向列表抢走。
                // 命中双轴容器后仍使用原始增量，保留斜向平移。
                float ratio = GestureSettings.Default.AxisLockRatio;
                if (Math.Abs(dx) > ratio * Math.Abs(dy)) probeY = 0;
                else if (Math.Abs(dy) > ratio * Math.Abs(dx)) probeX = 0;
            }
            bool allowEdge = trackpadBounce && (probeX != 0 || probeY != 0);
            c = FindScroller(target ?? _root?.RootElement, probeX, probeY, out _, allowEdge ? ScrollSource.Wheel : null, preciseAt);
            if (hasPhase)
            {
                _latched = c;
                _latchedPhysics = trackpadBounce && c is not null ? TrackpadPhysics(c) : null;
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
            var physics = trackpadBounce ? _latchedPhysics : null;
            int axes = RenderPipeline.ScrollAxes(el);
            bool bounce = physics is not null && EdgeMotion.Enabled(physics);
            bool bounceX = bounce && (axes & RenderPipeline.UserScrollX) != 0 && HasOverflow(c, 0) && BehaviorFor(c, 0) != OverscrollBehavior.None;
            bool bounceY = bounce && (axes & RenderPipeline.UserScrollY) != 0 && HasOverflow(c, 1) && BehaviorFor(c, 1) != OverscrollBehavior.None;
            if (phase == ScrollPhase.Began) c._edgeSampleAt = double.NegativeInfinity;
            if (phase == ScrollPhase.Cancelled || momentum != ScrollPhase.None) c._edgeVelocity = default;
            c._motionPhysics = bounceX || bounceY ? physics : null;
            if (!bounceX && !CanScroll(axes, c, 0, dx, preciseAt)) dx = 0;
            if (!bounceY && !CanScroll(axes, c, 1, dy, preciseAt)) dy = 0;
            // 低频的 DirectManipulation 与无相位样本需要插值。结束包没有增量，也要完成已排队的插值。
            bool interpolate = precise && _p.SmoothScrolling && (_p.InterpolatePreciseWheel || !hasPhase || inferred
                || c._preciseWheelX || c._preciseWheelY || c._preciseWheelOverscroll);
            bool overpanMomentum = momentum != ScrollPhase.None && c._motionPhysics is OverpanPhysics;
            if (overpanMomentum && momentum == ScrollPhase.Changed && (_momentumHitX || _momentumHitY)
                && (dx == 0 || _momentumHitX) && (dy == 0 || _momentumHitY)) return;
            if (interpolate || overpanMomentum)
            {
                c._gesture = true;
                bool ended = (phase is ScrollPhase.Ended or ScrollPhase.Cancelled && momentum == ScrollPhase.None)
                             || momentum is ScrollPhase.Ended or ScrollPhase.Cancelled || !hasPhase;
                // 新手势重置 target；Changed / 系统惯性继续在同一个 target 上叠加。
                if (phase == ScrollPhase.Began) c._preciseWheelX = c._preciseWheelY = false;
                ScrollByPrecise(c, dx, dy, now, bounceX, bounceY, momentum != ScrollPhase.None, interpolate, hasPhase, physics);
                if (ended && c._preciseWheelOverscroll && StartPreciseBounceBack(c, now))
                {
                    // 越界抬手：已经在当前事件里启动快回弹，后续 momentum 会被忽略。
                }
                else
                {
                    // DirectManipulation 双指停住时不再发送增量。无法确认接触时回弹兜底时长与手势超时对齐，
                    // 避免无相位推断触控板在 50ms 提前回弹、85ms 内下一包到达时发生抖动。
                    c._preciseBounceAt = c._preciseWheelOverscroll && !HasTrackpadContact(c)
                        ? now + (inferred ? InferredGestureSeconds : PreciseBounceInactivitySeconds)
                        : double.NaN;
                    if (ended)
                    {
                        c._gestureEndDeadline = now + GestureEndDelaySeconds;
                        c._gestureStaleAt = double.PositiveInfinity;
                    }
                    else
                    {
                        c._gestureEndDeadline = double.NaN;
                        c._gestureStaleAt = now + (inferred ? InferredGestureSeconds : GestureTimeoutSeconds);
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
                c._gestureStaleAt = ended ? double.PositiveInfinity : now + (inferred ? InferredGestureSeconds : GestureTimeoutSeconds);
                if (!ended) ScheduleWakeup(c._gestureStaleAt);
                double beforeX = c._x, beforeY = c._y;
                bool isMomentum = momentum != ScrollPhase.None;
                var edgePhysics = physics ?? c._motionPhysics;
                if (edgePhysics is not null && (bounceX || bounceY)) c._motionPhysics ??= edgePhysics;
                double nextX = bounceX && edgePhysics is not null ? c.MotionX + ApplyTrackpadAxisDelta(c, edgePhysics, 0, dx, isMomentum) : c.Clamp(c._x + dx, 0);
                double nextY = bounceY && edgePhysics is not null ? c.MotionY + ApplyTrackpadAxisDelta(c, edgePhysics, 1, dy, isMomentum) : c.Clamp(c._y + dy, 1);
                if ((bounceX || bounceY) && (dx != 0 || dy != 0))
                    EdgeSample(c, now, nextX - c.MotionX, nextY - c.MotionY, isMomentum);
                c.SetMotion(nextX, nextY);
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
        var c = FindScroller(start, dx, dy, out bool blocked);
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

    /// <summary>返回当前独占捕获指定指针的滚动容器元素（用于模态层子树归属判断）。</summary>
    internal Element? GetPointerCapturingElement(long pointerId)
    {
        if (_thumbDrag is { } td && _thumbPointer == pointerId) return td._element;
        if (_touch is { Controller: { } c } t && t.PointerId == pointerId) return c._element;
        return null;
    }

    /// <summary>
    /// 强制结束指定指针的滚动条拖动或触摸跟踪（例如中途被更高的模态层屏蔽）。
    /// 返回 true 表示该指针原本处于滚动独占状态（滚动条拖动或已锁定触摸滚动）；触摸滚动按取消处理，不启动惯性。
    /// </summary>
    internal bool CancelPointer(long pointerId)
    {
        if (_thumbDrag is not null && _thumbPointer == pointerId)
        {
            EndThumbDrag();
            return true;
        }
        if (_touch is { } t && t.PointerId == pointerId)
        {
            _touch = null;
            if (t.Controller is { } c)
            {
                EndDrag(t, c, cancelled: true);
                return true;
            }
            return false;
        }
        return false;
    }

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
                ClearLatch();
                _lastPointerScope = hit;
                if (raw.Device == PointerType.Touch) _p.LastPointerWasTouch = true;
                else if (raw.Device == PointerType.Mouse) _p.LastPointerWasTouch = false;
                if ((raw.Device != PointerType.Mouse || raw.ChangedButton == PointerButtons.Left) && TryScrollbarDown(raw, hit)) return true;
                return raw.Device != PointerType.Mouse && _touch is null && BeginTouch(raw, hit);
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

    bool BeginTouch(in RawPointerEvent raw, Element? hit)
    {
        var action = hit is null ? CssTouchAction.Auto : _p.GetEffectiveTouchAction(hit);
        bool allowX = action == CssTouchAction.Auto || (action & CssTouchAction.PanX) != 0;
        bool allowY = action == CssTouchAction.Auto || (action & CssTouchAction.PanY) != 0;
        ScrollController? caught = null;
        for (var e = hit; e is not null; e = e.Parent)
        {
            if (e._scroll is not { _animationIsFling: true } c || (c._simX is null && c._simY is null)) continue;
            if (caught is null && ((allowX && c.MetricsFor(0).OutOfRange) || (allowY && c.MetricsFor(1).OutOfRange)))
                caught = c;
            else c.Stop();
        }
        if (!allowX && !allowY) return false;
        var t = new TouchTrack
        {
            PointerId = raw.PointerId,
            Start = raw.Position,
            Last = raw.Position,
            Hit = hit,
            AllowX = allowX,
            AllowY = allowY,
        };
        t.Tracker.AddSample(raw.Timestamp, raw.Position);
        _touch = t;
        if (caught is null) return false;

        // 接住正在回弹的内容时保留当前位移。即使没有 Move，松手也会继续回弹。
        t.Controller = caught;
        t.LockX = !allowX;
        t.LockY = !allowY;
        t.Physics = caught._motionPhysics ?? TouchPhysics(caught);
        caught.Stop(holdEdge: true);
        caught._gesture = false;
        caught._dragging = true;
        return true;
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
            var c = FindScroller(t.Hit, probeX, probeY, out _, ReduceMotion ? null : ScrollSource.Touch);
            if (c is null)
            {
                // 没有能滚的容器：不再跟踪，事件照常派发
                _touch = null;
                return false;
            }
            t.Controller = c;
            t.LockX = lockX;
            t.LockY = lockY;
            t.Physics = TouchPhysics(c);
            t.Last = raw.Position;
            c.Stop();
            c._motionPhysics = t.Physics;
            c._gesture = false;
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
        ctl._motionPhysics = physics;
        var available = new Vector2(dx, dy);
        if (ctl.NestedConnection is not null)
        {
            var pre = PreScroll(ctl, available, ScrollSource.Touch);
            dx -= pre.X;
            dy -= pre.Y;
        }
        double ax = AxisDrag(ctl, 0, dx, physics);
        double ay = AxisDrag(ctl, 1, dy, physics);
        ctl.SetMotion(ctl.MotionX + ax, ctl.MotionY + ay);
        if (ctl.NestedConnection is not null)
            PostScroll(ctl, new Vector2((float)ax, (float)ay), available, ScrollSource.Touch);
        return true;
    }

    ScrollPhysics TouchPhysics(ScrollController c) => c.Physics ?? _p.TouchScrollPhysics ?? _p.DefaultScrollPhysics;

    double AxisDrag(ScrollController c, int axis, double delta, ScrollPhysics physics)
    {
        if (delta == 0) return 0;
        var el = c._element!;
        int axes = RenderPipeline.ScrollAxes(el);
        if ((axes & (axis == 0 ? RenderPipeline.UserScrollX : RenderPipeline.UserScrollY)) == 0) return 0;
        var m = c.MetricsFor(axis);
        if (!HasOverflow(c, axis)) return 0;
        if (BehaviorFor(c, axis) == OverscrollBehavior.None || ReduceMotion || !EdgeMotion.Enabled(physics))
        {
            // 禁用边缘反馈时，仅允许在容器范围内移动。
            double applied = physics.ApplyDrag(m, delta);
            double target = Math.Max(Math.Min(m.Pixels, 0), Math.Min(Math.Max(m.Pixels, m.MaxScrollExtent), m.Pixels + applied));
            return target - m.Pixels;
        }
        return EdgeMotion.Apply(physics, m, delta);
    }

    Simulation? TouchFling(ScrollController c, int axis, bool locked, ScrollPhysics physics, double velocity)
    {
        var metrics = c.MetricsFor(axis);
        if (!HasOverflow(c, axis) || (locked && !metrics.OutOfRange)) return null;
        if (ReduceMotion || BehaviorFor(c, axis) == OverscrollBehavior.None)
        {
            var clamped = physics.CreateFling(metrics, velocity);
            return clamped is null ? null : new ClampedSimulation(clamped, 0, metrics.MaxScrollExtent);
        }
        return EdgeMotion.Release(physics, metrics, locked ? 0 : velocity);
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
        // overflow: hidden 仍有可编程偏移，但不能因斜向松手而在该轴产生惯性。
        int axes = RenderPipeline.ScrollAxes(c._element);
        var fx = TouchFling(c, 0, t.LockX || (axes & RenderPipeline.UserScrollX) == 0, physics, velocityX);
        var fy = TouchFling(c, 1, t.LockY || (axes & RenderPipeline.UserScrollY) == 0, physics, velocityY);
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
        if (!c._animationIsFling && IsOutOfRange(c))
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
                if (fallbackGeo.IsEmpty) continue;
                if (!_p.TryMapToElement(e, raw.Position, out var fallbackLocal)) continue;
                if (!fallbackGeo.TrackY.IsEmpty && fallbackGeo.TrackY.Contains(fallbackLocal)) { sb = new ScrollbarHit(sc, 1, fallbackGeo, fallbackLocal); break; }
                if (!fallbackGeo.TrackX.IsEmpty && fallbackGeo.TrackX.Contains(fallbackLocal)) { sb = new ScrollbarHit(sc, 0, fallbackGeo, fallbackLocal); break; }
            }
        }
        if (sb.Controller is not { } c) return false;
        var geo = sb.Geometry;
        int axis = sb.Axis;
        var track = axis == 0 ? geo.TrackX : geo.TrackY;
        var thumb = axis == 0 ? geo.ThumbX : geo.ThumbY;
        if (track.IsEmpty) return false;
        if (thumb.Width <= 0 || thumb.Height <= 0) return true;
        float p = axis == 0 ? sb.LocalPoint.X : sb.LocalPoint.Y;
        if (float.IsNaN(p) || float.IsInfinity(p)) return false;
        float t0 = axis == 0 ? thumb.Left : thumb.Top, t1 = axis == 0 ? thumb.Right : thumb.Bottom;
        if (p >= t0 && p < t1)
        {
            c.Stop();
            _thumbDrag = c;
            _thumbPointer = raw.PointerId;
            _thumbAxis = axis;
            float dragStart = p;
            if (c._element is { IsAttached: true } el && _p.TryMapToElement(el, raw.Position, out var mappedStart))
                dragStart = axis == 0 ? mappedStart.X : mappedStart.Y;
            _thumbStartPointer = dragStart;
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
        if (!_p.TryMapToElement(el, position, out var local)) return;
        float p = _thumbAxis == 0 ? local.X : local.Y;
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
        if (c._element is { IsAttached: true })
        {
            _p.InvalidateScrollbars(c);
            Activate(c);
        }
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
                    if (geo.IsEmpty) continue;
                    if (!_p.TryMapToElement(e, position, out var local)) continue;
                    if (!geo.TrackY.IsEmpty && geo.TrackY.Contains(local)) { next = sc; part = 2; break; }
                    if (!geo.TrackX.IsEmpty && geo.TrackX.Contains(local)) { next = sc; part = 1; break; }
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
        if (_touch?.Hit is { } h && removed.IsInclusiveAncestorOf(h))
        {
            if (_touch.Controller is { } dragging)
            {
                dragging._dragging = false;
                dragging.Stop();
            }
            _touch = null;
        }
        if (_thumbDrag?._element is { } te && removed.IsInclusiveAncestorOf(te))
        {
            _thumbDrag._scrollbarPressed = 0;
            _thumbDrag = null;
        }
        if (_latched?._element is { } le && removed.IsInclusiveAncestorOf(le)) ClearLatch();
        if (_hovered?._element is { } he && removed.IsInclusiveAncestorOf(he)) _hovered = null;
        if (_lastPointerScope is { } ps && removed.IsInclusiveAncestorOf(ps)) _lastPointerScope = null;
    }
}
