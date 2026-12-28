using System;
using AwAUI.Css.Values;

namespace AwAUI.UI;

/// <summary>
/// 拖选到滚动容器边缘时自动滚动，并在滚动后的几何上重新扩展选区。
/// 指针停在边缘时按帧继续滚动；指针抬起、取消拖选或窗口失焦/释放时停止。
/// </summary>
sealed class SelectionDragAutoScroll
{
    internal const float EdgeSize = 28f;
    internal const float MinStep = 6f;
    internal const float MaxStep = 28f;
    const float ReferenceFrameMs = 16f;

    readonly UIRoot _root;
    readonly Action<Point> _extend;

    Element? _origin;
    InputElement? _input;
    Point _last;
    IDisposable? _timer;
    TimeSpan _lastTickTime;
    bool _hasLastTickTime;
    long _lastFallbackFrame = -1;
    int _generation;
    bool _active;
    bool _followUpQueued;

    public SelectionDragAutoScroll(UIRoot root, Action<Point> extend)
    {
        _root = root;
        _extend = extend;
    }

    public bool IsActive => _active;

    /// <summary>记录最新指针位置；若落在边缘区域则立即滚动一步，并安排后续帧继续滚动与扩展选区。</summary>
    public void Update(Element origin, Point pointer, InputElement? input = null)
    {
        bool wasActive = _active;
        _origin = origin;
        _input = input;
        _last = pointer;
        _active = true;
        if (!wasActive && _root.Clock is { } clock)
        {
            _lastTickTime = clock.Now;
            _hasLastTickTime = true;
        }
        bool scrolled = ScrollOnce(timeScale: 1f);
        if (scrolled || NeedsScroll())
            Schedule();
        else
            StopTimer();
    }

    public void Stop()
    {
        _generation++;
        _active = false;
        _followUpQueued = false;
        _hasLastTickTime = false;
        _lastFallbackFrame = -1;
        _origin = null;
        _input = null;
        StopTimer();
    }

    void Tick()
    {
        _timer = null;
        if (!_active || _origin is not { IsAttached: true })
        {
            Stop();
            return;
        }

        float scale = ComputeTimeScale();
        _root.BeginDispatch();
        try
        {
            _extend(_last);
            if (!_active) return;
            if (ScrollOnce(scale) || NeedsScroll())
                Schedule();
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    float ComputeTimeScale()
    {
        if (_root.Clock is not { } clock) return 1f;
        var now = clock.Now;
        float scale = 1f;
        if (_hasLastTickTime)
        {
            double dtMs = (now - _lastTickTime).TotalMilliseconds;
            if (dtMs > 0)
                scale = (float)Math.Clamp(dtMs, 4.0, 64.0) / ReferenceFrameMs;
        }
        _lastTickTime = now;
        _hasLastTickTime = true;
        return scale;
    }

    void Schedule()
    {
        if (!_active) return;
        int generation = _generation;
        if (_root.Clock is { } clock)
        {
            if (_timer is not null) return;
            if (!_hasLastTickTime)
            {
                _lastTickTime = clock.Now;
                _hasLastTickTime = true;
            }
            _timer = clock.ScheduleFrame(() =>
            {
                if (generation != _generation) return;
                Tick();
            });
            return;
        }

        // 无时钟回退：每帧最多推进一次，避免单帧内在 MaxLayoutCompletedRounds 中连滚多次
        if (_followUpQueued || _lastFallbackFrame == _root.FrameNumber) return;
        _followUpQueued = true;
        _root.RequestAfterLayout(() =>
        {
            if (generation != _generation) return;
            _followUpQueued = false;
            if (!_active) return;
            _lastFallbackFrame = _root.FrameNumber;
            Tick();
        });
    }

    void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    bool NeedsScroll() => ComputeDelta(out _, out _, out _, out _);

    bool ScrollOnce(float timeScale)
    {
        if (!ComputeDelta(out var scroller, out float dx, out float dy, out var inputScroll))
            return false;

        dx *= timeScale;
        dy *= timeScale;

        if (inputScroll && _input is { } input)
        {
            float prevX = input.ScrollX;
            float prevY = input.ScrollY;
            float nextX = dx != 0 ? Clamp(prevX + dx, 0, MaxInputScrollX(input)) : prevX;
            float nextY = dy != 0 ? Clamp(prevY + dy, 0, MaxInputScrollY(input)) : prevY;
            float deltaX = nextX - prevX;
            float deltaY = nextY - prevY;
            if (Math.Abs(deltaX) > 0.01f || Math.Abs(deltaY) > 0.01f)
            {
                input.ScrollX = nextX;
                input.ScrollY = nextY;
                // 同步平移段落局部原点并立即扩展选区，避免下一帧 PaintInputCore 把滚动量夹回旧插入点
                input.TextOriginLocal = new Point(input.TextOriginLocal.X - deltaX, input.TextOriginLocal.Y - deltaY);
                _extend(_last);
                input.MarkDirty(ElementDirtyFlags.Paint);
                return true;
            }
        }

        if (scroller is null) return false;
        double nextScrollX = scroller.OffsetX + dx;
        double nextScrollY = scroller.OffsetY + dy;
        if (Math.Abs(nextScrollX - scroller.OffsetX) < 0.01 && Math.Abs(nextScrollY - scroller.OffsetY) < 0.01)
            return false;
        scroller.JumpTo(nextScrollX, nextScrollY);
        return true;
    }

    bool ComputeDelta(out ScrollController? scroller, out float dx, out float dy, out bool inputScroll)
    {
        scroller = null;
        dx = 0;
        dy = 0;
        inputScroll = false;
        if (_origin is not { IsAttached: true } origin) return false;

        if (_input is { IsAttached: true } input && TryInputDelta(input, _last, out dx, out dy))
        {
            inputScroll = true;
            return true;
        }

        for (var e = origin; e is not null; e = e.Parent)
        {
            int axes = RenderPipeline.ScrollAxes(e);
            bool userX = (axes & RenderPipeline.UserScrollX) != 0;
            bool userY = (axes & RenderPipeline.UserScrollY) != 0;
            if (!userX && !userY) continue;
            if (e._scroll is not { } controller) continue;
            if (!TryViewport(e, out var viewport)) continue;

            float stepX = userX ? EdgeDelta(_last.X, viewport.Left, viewport.Right) : 0;
            float stepY = userY ? EdgeDelta(_last.Y, viewport.Top, viewport.Bottom) : 0;
            if (stepX == 0 && stepY == 0) continue;

            if (stepX != 0 && IsRtl(e)) stepX = -stepX;
            dx = CanScrollAxis(controller, stepX, horizontal: true) ? stepX : 0;
            dy = CanScrollAxis(controller, stepY, horizontal: false) ? stepY : 0;
            if (dx == 0 && dy == 0)
            {
                // 这一层已经到头，把剩余方向交给外层容器
                continue;
            }

            scroller = controller;
            return true;
        }

        return false;
    }

    bool TryViewport(Element scroller, out Rect viewport)
    {
        viewport = default;
        if (_root.Pipeline is not RenderPipeline pipeline) return false;
        if (scroller.Parent is null)
        {
            var size = pipeline.Viewport;
            viewport = new Rect(0, 0, size.Width, size.Height);
            return size.Width > 0 && size.Height > 0;
        }

        var localViewport = pipeline.ScrollViewportRect(scroller);
        viewport = localViewport.Width > 0 && localViewport.Height > 0
            ? localViewport.TransformBounds(pipeline.GetElementTransform(scroller))
            : scroller.GetBoundingClientRect();
        return viewport.Width > 0 && viewport.Height > 0;
    }

    static bool TryInputDelta(InputElement input, Point pointer, out float dx, out float dy)
    {
        dx = 0;
        dy = 0;
        var rect = input.GetBoundingClientRect();
        if (rect.Width <= 0 || rect.Height <= 0) return false;

        if (input.IsMultiline && MaxInputScrollY(input) > 0.5f)
            dy = EdgeDelta(pointer.Y, rect.Top, rect.Bottom);
        if (MaxInputScrollX(input) > 0.5f)
            dx = EdgeDelta(pointer.X, rect.Left, rect.Right);

        if (dx != 0 && !CanScrollInputX(input, dx)) dx = 0;
        if (dy != 0 && !CanScrollInputY(input, dy)) dy = 0;
        return dx != 0 || dy != 0;
    }

    static bool CanScrollAxis(ScrollController controller, float delta, bool horizontal)
    {
        if (delta == 0) return false;
        double offset = horizontal ? controller.OffsetX : controller.OffsetY;
        double max = horizontal ? controller.MaxOffset.X : controller.MaxOffset.Y;
        if (delta < 0) return offset > 0.01;
        return offset < max - 0.01;
    }

    static bool CanScrollInputX(InputElement input, float dx)
        => dx < 0 ? input.ScrollX > 0.01f : input.ScrollX < MaxInputScrollX(input) - 0.01f;

    static bool CanScrollInputY(InputElement input, float dy)
        => dy < 0 ? input.ScrollY > 0.01f : input.ScrollY < MaxInputScrollY(input) - 0.01f;

    static float MaxInputScrollX(InputElement input)
    {
        if (input.Render is not { HasBox: true, Paragraph: { } para } box) return 0;
        return Math.Max(0, para.Layout.Width - box.ContentWidth + 1);
    }

    static float MaxInputScrollY(InputElement input)
    {
        if (!input.IsMultiline || input.Render is not { HasBox: true, Paragraph: { } para } box) return 0;
        return Math.Max(0, para.Layout.Height - box.ContentHeight);
    }

    static bool IsRtl(Element element)
        => element.Render?.Style is { Direction: CssDirection.Rtl };

    /// <summary>指针进入边缘带或越出容器时返回本帧滚动量；窄/矮容器收缩边缘带但不禁用边缘外滚动。</summary>
    internal static float EdgeDelta(float pointer, float start, float end)
    {
        float span = end - start;
        if (span <= 0) return 0;
        float band = MathF.Min(EdgeSize, span * 0.25f);
        if (pointer < start + band)
        {
            float depth = start + band - pointer;
            return -Step(depth, band);
        }
        if (pointer > end - band)
        {
            float depth = pointer - (end - band);
            return Step(depth, band);
        }
        return 0;
    }

    static float Step(float depth, float band)
    {
        float innerT = band > 0 ? Math.Clamp(depth / band, 0f, 1f) : 1f;
        float outerT = Math.Clamp((depth - band) / EdgeSize, 0f, 1f);
        return MinStep + (MaxStep - MinStep) * innerT + outerT * MaxStep;
    }

    static float Clamp(float value, float min, float max) => Math.Max(min, Math.Min(max, value));
}
