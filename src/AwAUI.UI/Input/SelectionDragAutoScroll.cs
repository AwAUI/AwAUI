using System;
using AwAUI.Css.Values;

namespace AwAUI.UI;

/// <summary>
/// 拖选到滚动容器边缘时自动滚动，并在滚动后的几何上重新扩展选区。
/// 指针停在边缘时按帧继续滚动；指针抬起或拖选取消时停止。
/// </summary>
sealed class SelectionDragAutoScroll
{
    internal const float EdgeSize = 28f;
    internal const float MinStep = 6f;
    internal const float MaxStep = 28f;
    static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(16);

    readonly UIRoot _root;
    readonly Action<Point> _extend;

    Element? _origin;
    InputElement? _input;
    Point _last;
    IDisposable? _timer;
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
        _origin = origin;
        _input = input;
        _last = pointer;
        _active = true;
        bool scrolled = ScrollOnce();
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

        _extend(_last);
        if (ScrollOnce() || NeedsScroll())
            Schedule();
    }

    void Schedule()
    {
        if (!_active) return;
        int generation = _generation;
        if (_root.Clock is { } clock)
        {
            if (_timer is not null) return;
            _timer = clock.Schedule(Interval, () =>
            {
                if (generation != _generation) return;
                Tick();
            });
            return;
        }

        if (_followUpQueued) return;
        _followUpQueued = true;
        _root.RequestAfterLayout(() =>
        {
            _followUpQueued = false;
            if (generation != _generation || !_active) return;
            Tick();
        });
    }

    void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    bool NeedsScroll() => ComputeDelta(out _, out _, out _, out _);

    bool ScrollOnce()
    {
        if (!ComputeDelta(out var scroller, out float dx, out float dy, out var inputScroll))
            return false;

        if (inputScroll && _input is { } input)
        {
            bool moved = false;
            if (dx != 0)
            {
                float next = Clamp(input.ScrollX + dx, 0, MaxInputScrollX(input));
                if (Math.Abs(next - input.ScrollX) > 0.01f)
                {
                    input.ScrollX = next;
                    moved = true;
                }
            }
            if (dy != 0)
            {
                float next = Clamp(input.ScrollY + dy, 0, MaxInputScrollY(input));
                if (Math.Abs(next - input.ScrollY) > 0.01f)
                {
                    input.ScrollY = next;
                    moved = true;
                }
            }
            if (moved)
            {
                input.MarkDirty(ElementDirtyFlags.Paint);
                return true;
            }
        }

        if (scroller is null) return false;
        double nextX = scroller.OffsetX + dx;
        double nextY = scroller.OffsetY + dy;
        if (Math.Abs(nextX - scroller.OffsetX) < 0.01 && Math.Abs(nextY - scroller.OffsetY) < 0.01)
            return false;
        scroller.JumpTo(nextX, nextY);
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
            if (e.Parent is not null && RenderPipeline.ScrollAxes(e) == 0) continue;
            if (!TryViewport(e, out var viewport)) continue;
            float stepX = EdgeDelta(_last.X, viewport.Left, viewport.Right);
            float stepY = EdgeDelta(_last.Y, viewport.Top, viewport.Bottom);
            bool inside = _last.X >= viewport.Left && _last.X <= viewport.Right
                && _last.Y >= viewport.Top && _last.Y <= viewport.Bottom;
            if (stepX == 0 && stepY == 0)
            {
                // 指针还在这个容器内部且不靠边缘：祖先不必跟着滚
                if (inside) return false;
                continue;
            }

            var controller = e.ScrollController;
            if (stepX != 0 && IsRtl(e)) stepX = -stepX;
            if (!CanScroll(controller, stepX, stepY))
            {
                // 这一层已经到头，把剩余方向交给外层容器
                continue;
            }

            scroller = controller;
            dx = CanScrollAxis(controller, stepX, horizontal: true) ? stepX : 0;
            dy = CanScrollAxis(controller, stepY, horizontal: false) ? stepY : 0;
            return dx != 0 || dy != 0;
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

        viewport = pipeline.ScrollViewportRect(scroller);
        if (viewport.Width <= 0 || viewport.Height <= 0)
            viewport = scroller.GetBoundingClientRect();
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

    static bool CanScroll(ScrollController controller, float dx, float dy)
        => CanScrollAxis(controller, dx, horizontal: true) || CanScrollAxis(controller, dy, horizontal: false);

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

    /// <summary>指针进入边缘带或越出容器时返回本帧滚动量；靠近边缘更慢，越出后更快。</summary>
    internal static float EdgeDelta(float pointer, float start, float end)
    {
        if (end - start <= EdgeSize * 2) return 0;
        if (pointer < start + EdgeSize)
        {
            float depth = start + EdgeSize - pointer;
            return -Step(depth);
        }
        if (pointer > end - EdgeSize)
        {
            float depth = pointer - (end - EdgeSize);
            return Step(depth);
        }
        return 0;
    }

    static float Step(float depth)
    {
        float t = Math.Clamp(depth / EdgeSize, 0f, 2f);
        return MinStep + (MaxStep - MinStep) * Math.Min(t, 1f) + Math.Max(0, t - 1f) * MaxStep;
    }

    static float Clamp(float value, float min, float max) => Math.Max(min, Math.Min(max, value));
}
