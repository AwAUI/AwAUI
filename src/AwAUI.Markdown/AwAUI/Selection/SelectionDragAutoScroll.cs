using AwAUI;
using AwAUI.UI;

namespace StreamMark.AwAUI.Selection;

/// <summary>
/// 拖选到滚动容器边缘时自动滚动，并在滚动后的几何上重新扩展选区。
/// 指针停在边缘时按帧继续滚动；指针抬起后停止。
/// </summary>
internal sealed class SelectionDragAutoScroll
{
    private const float EdgeSize = 28f;
    private const float MinStep = 6f;
    private const float MaxStep = 28f;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(16);

    private readonly UIRoot _root;
    private readonly Func<ScrollController?> _scroller;
    private readonly Action<Point> _extend;
    private Point _last;
    private IDisposable? _timer;
    private int _generation;
    private bool _scheduled;

    public SelectionDragAutoScroll(UIRoot root, Func<ScrollController?> scroller, Action<Point> extend)
    {
        _root = root;
        _scroller = scroller;
        _extend = extend;
    }

    public void Update(Point pointer)
    {
        _last = pointer;
        // Pointer reports may arrive much faster than frames. Only update the target
        // between ticks, never add a scroll step for each report.
        if (!_scheduled && TryDelta(out _, out _, out _)) Schedule();
    }

    public void Stop()
    {
        _generation++;
        _scheduled = false;
        _timer?.Dispose();
        _timer = null;
    }

    private void Schedule()
    {
        _scheduled = true;
        int generation = _generation;
        if (_root.Clock is { } clock)
        {
            var start = clock.Now;
            _timer = clock.Schedule(Interval, () => Tick(generation, clock.Now - start));
        }
        else
        {
            _root.RequestAfterLayout(() => Tick(generation, Interval));
        }
    }

    private void Tick(int generation, TimeSpan elapsed)
    {
        if (generation != _generation) return;
        _timer = null;
        // Re-hit-test after the previous scroll, including the last step at the limit.
        _extend(_last);
        if (generation != _generation) return;
        if (!TryDelta(out var scroller, out float dx, out float dy) || scroller is null)
        {
            _scheduled = false;
            return;
        }

        // Bound catch-up after a stalled frame.
        double scale = Math.Clamp(elapsed / Interval, 0, 2);
        scroller.JumpTo(scroller.OffsetX + dx * scale, scroller.OffsetY + dy * scale);
        if (generation == _generation) Schedule();
    }

    private bool TryDelta(out ScrollController? scroller, out float dx, out float dy)
    {
        scroller = _scroller();
        dx = 0;
        dy = 0;
        if (scroller?.Element is not { } element)
        {
            return false;
        }

        Rect viewport = ViewportOf(element);
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return false;
        }

        dx = EdgeDelta(_last.X, viewport.Left, viewport.Right);
        dy = EdgeDelta(_last.Y, viewport.Top, viewport.Bottom);
        if (dx != 0 && !CanScroll(scroller, dx, horizontal: true))
        {
            dx = 0;
        }

        if (dy != 0 && !CanScroll(scroller, dy, horizontal: false))
        {
            dy = 0;
        }

        return dx != 0 || dy != 0;
    }

    private Rect ViewportOf(Element element)
    {
        if (element.Parent is null)
        {
            var size = _root.ViewportSize;
            return new Rect(0, 0, size.Width, size.Height);
        }

        var rect = element.GetBoundingClientRect();
        return rect.Width > 0 && rect.Height > 0 ? rect : element.BoundingRect;
    }

    private static bool CanScroll(ScrollController controller, float delta, bool horizontal)
    {
        double offset = horizontal ? controller.OffsetX : controller.OffsetY;
        double max = horizontal ? controller.MaxOffset.X : controller.MaxOffset.Y;
        return delta < 0 ? offset > 0.01 : offset < max - 0.01;
    }

    private static float EdgeDelta(float pointer, float start, float end)
    {
        float edge = Math.Min(EdgeSize, (end - start) / 3f);

        if (pointer < start + edge)
        {
            return -Step(start + edge - pointer);
        }

        if (pointer > end - edge)
        {
            return Step(pointer - (end - edge));
        }

        return 0;
    }

    private static float Step(float depth)
    {
        float t = Math.Clamp(depth / EdgeSize, 0f, 2f);
        return MinStep + (MaxStep - MinStep) * Math.Min(t, 1f) + Math.Max(0, t - 1f) * MaxStep;
    }
}
