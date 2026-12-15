using System;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Shadcn;

public enum ScrollAreaOrientation { Vertical, Horizontal, Both }

public enum ScrollAreaType { Auto, Always, Scroll, Hover }

/// <summary>A clipped viewport using the framework's scroll controller and optional shadcn <see cref="ScrollBar"/> children.</summary>
public sealed partial class ScrollArea : Component
{
    // A stable controller keeps the viewport registered as a scroll container from the very first frame, so the
    // content is clipped immediately instead of after the next layout pass. A caller-supplied controller wins.
    readonly ScrollController _controller = new() { ScrollbarWidth = ScrollbarWidth.None };
    readonly Ref<Element> _viewport = new();
    readonly ScrollAreaScope _scope = new();

    public ScrollAreaOrientation Orientation { get; set; }
    public ScrollAreaType Type { get; set; } = ScrollAreaType.Hover;
    public int ScrollHideDelay { get; set; } = 600;
    public Direction? Dir { get; set; }
    public ScrollController? ScrollController { get; set; }
    public string? Class { get; set; }
    public string? ViewportClass { get; set; }
    public Ref<Element>? Ref { get; set; }
    public Ref<Element>? ViewportRef { get; set; }
    public Action<ScrollEvent>? OnScroll { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var viewportChildren = new NodeList();
        var bars = new NodeList();
        var corners = new NodeList();
        var effectiveOrientation = Orientation;
        bool hasVerticalBar = false;
        bool hasHorizontalBar = false;

        if (Children is not null)
        {
            foreach (var child in Children)
            {
                if (child is ScrollBar bar)
                {
                    bars.Add(bar);
                    if (bar.Orientation == ScrollAreaOrientation.Horizontal)
                    {
                        hasHorizontalBar = true;
                        if (effectiveOrientation == ScrollAreaOrientation.Vertical)
                            effectiveOrientation = ScrollAreaOrientation.Both;
                    }
                    else if (bar.Orientation == ScrollAreaOrientation.Vertical)
                    {
                        hasVerticalBar = true;
                        if (effectiveOrientation == ScrollAreaOrientation.Horizontal)
                            effectiveOrientation = ScrollAreaOrientation.Both;
                    }
                    else
                    {
                        hasVerticalBar = true;
                        hasHorizontalBar = true;
                        effectiveOrientation = ScrollAreaOrientation.Both;
                    }
                }
                else if (child is ScrollAreaCorner corner)
                {
                    corners.Add(corner);
                }
                else
                {
                    viewportChildren.Add(child);
                }
            }
        }

        // Explicit children define the tracks. A horizontal track can enable horizontal scrolling
        // without requesting a second, implicit vertical track.
        if (bars.Count == 0 || Orientation == ScrollAreaOrientation.Both)
        {
            if (effectiveOrientation != ScrollAreaOrientation.Horizontal && !hasVerticalBar)
            {
                bars.Add(new ScrollBar { Key = "__aw-scrollbar-v", Orientation = ScrollAreaOrientation.Vertical });
                hasVerticalBar = true;
            }
            if (effectiveOrientation != ScrollAreaOrientation.Vertical && !hasHorizontalBar)
            {
                bars.Add(new ScrollBar { Key = "__aw-scrollbar-h", Orientation = ScrollAreaOrientation.Horizontal });
                hasHorizontalBar = true;
            }
        }
        if (hasVerticalBar && hasHorizontalBar && corners.Count == 0)
            corners.Add(new ScrollAreaCorner { Key = "__aw-scroll-area-corner" });

        var controller = ScrollController ?? _controller;
        var viewportRef = ViewportRef ?? _viewport;
        _scope.Controller = controller;
        _scope.HasBothTracks = hasVerticalBar && hasHorizontalBar;
        _scope.Type = Type;
        _scope.Dir = Dir;
        _scope.ScrollHideDelay = ScrollHideDelay;
        _scope.Viewport = viewportRef;
        _scope.VerticalEnabled = effectiveOrientation is ScrollAreaOrientation.Vertical or ScrollAreaOrientation.Both;
        _scope.HorizontalEnabled = effectiveOrientation is ScrollAreaOrientation.Horizontal or ScrollAreaOrientation.Both;

        string overflow = effectiveOrientation switch
        {
            ScrollAreaOrientation.Horizontal => "overflow-x-auto overflow-y-hidden",
            ScrollAreaOrientation.Both => "overflow-auto",
            _ => "overflow-x-hidden overflow-y-auto",
        };
        // The viewport is the containing block for absolutely positioned content (sr-only labels, badges, …): without
        // `relative` such descendants escape the scroll container, are not scrolled or clipped with the content and
        // enlarge an ancestor's scrollable overflow instead. `scrollbar-none` hides the native scrollbar even when a
        // caller-supplied controller leaves ScrollbarWidth at Auto, so only the shadcn ScrollBar is drawn.
        var viewport = TabsParts.Style(
            new Div { Ref = viewportRef, ScrollController = controller, TabIndex = 0, OnScroll = OnScroll, Children = viewportChildren },
            "scroll-area-viewport",
            "relative size-full min-h-0 min-w-0 rounded-[inherit] outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50 transition-[color,box-shadow] focus-visible:outline-1 scrollbar-none " + overflow,
            ViewportClass, null);
        var rootChildren = new NodeList { viewport };
        foreach (var bar in bars) rootChildren.Add(bar);
        foreach (var corner in corners) rootChildren.Add(corner);

        var root = TabsParts.Style(new Div { Ref = Ref, Children = rootChildren }, "scroll-area", "relative overflow-hidden", Class, Rest);
        root.Attributes["data-type"] = Type.ToString().ToLowerInvariant();
        TabsParts.DirectionAttribute(root, Dir);
        root.OnPointerEnter = EventComposition.Chain(root.OnPointerEnter, _ => _scope.SetHovered(true));
        root.OnPointerLeave = EventComposition.Chain(root.OnPointerLeave, _ => _scope.SetHovered(false));
        return Provide(_scope, root);
    }

    internal sealed class ScrollAreaScope
    {
        internal ScrollController? Controller;
        internal Ref<Element>? Viewport;
        internal ScrollAreaType Type;
        internal Direction? Dir;
        internal int ScrollHideDelay = 600;
        internal bool HasBothTracks;
        internal bool VerticalEnabled = true;
        internal bool HorizontalEnabled;
        internal bool Hovered;

        /// <summary>Both axes scroll and both overflow: the bars reserve the corner square, like Radix's corner.</summary>
        internal bool HasCorner =>
            HasBothTracks && Controller is { } c && c.MaxOffset.X > 0.5 && c.MaxOffset.Y > 0.5;
        internal event Action? HoverChanged;

        internal void SetHovered(bool hovered)
        {
            if (Hovered == hovered) return;
            Hovered = hovered;
            HoverChanged?.Invoke();
        }
    }
}

/// <summary>
/// Declarative shadcn <c>ScrollBar</c> part matching Radix ScrollArea composition. Renders a positioned overlay
/// track and draggable thumb synced to the enclosing <see cref="ScrollArea"/>'s <see cref="ScrollController"/>.
/// Placing a horizontal <see cref="ScrollBar"/> inside a <see cref="ScrollArea"/> enables horizontal scrolling automatically.
/// </summary>
public sealed partial class ScrollBar : Component
{
    const string BaseClass = "absolute z-10 flex touch-none p-px transition-opacity duration-150 select-none motion-reduce:transition-none";
    const string VerticalClass = "top-0 end-0 bottom-0 w-2.5 border-s border-s-transparent";
    const string HorizontalClass = "start-0 end-0 bottom-0 h-2.5 flex-col border-t border-t-transparent";

    readonly Ref<Element> _track = new();
    readonly Ref<Element> _thumb = new();
    ScrollArea.ScrollAreaScope? _scope;
    ScrollController? _attachedController;
    UIRoot? _attachedRoot;
    IDisposable? _hideTimer;
    int _hideTimerVersion;
    bool _recentlyScrolled;
    bool _pointerOver;
    bool _dragging;
    float _dragStartPointer;
    double _dragStartOffset;
    long _dragPointerId = -1;
    bool? _lastVisible;
    bool? _lastPointerAuto;
    bool? _lastThumbVisible;
    bool? _lastCornerReserved;
    bool? _lastCornerHorizontal;
    bool? _lastHorizontal;
    double _lastThumbLen = -1;
    double _lastThumbPos = double.NaN;

    public ScrollAreaOrientation Orientation { get; set; } = ScrollAreaOrientation.Vertical;
    public bool ForceMount { get; set; }
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        TryUse<ScrollArea.ScrollAreaScope>(out var scope);
        if (!ReferenceEquals(_scope, scope))
        {
            if (_scope is not null) _scope.HoverChanged -= OnHoverChanged;
            _scope = scope;
            if (_scope is not null) _scope.HoverChanged += OnHoverChanged;
        }
        RebindController(scope?.Controller);

        bool horizontal = Orientation == ScrollAreaOrientation.Horizontal;
        var thumb = TabsParts.Style(new Div { Ref = _thumb }, "scroll-area-thumb",
            "absolute rounded-full bg-border hover:bg-muted-foreground/50 transition-colors motion-reduce:transition-none " +
            (horizontal ? "inset-y-px" : "inset-x-px"), null, null);
        var bar = TabsParts.Style(new Div { Ref = _track, Children = [thumb] }, "scroll-area-scrollbar",
            BaseClass + " " + (horizontal ? HorizontalClass : VerticalClass), Class, Rest);
        bar.Attributes["data-orientation"] = horizontal ? "horizontal" : "vertical";
        bar.Attributes["aria-hidden"] = "true";
        bar.OnPointerDown = EventComposition.Chain(bar.OnPointerDown, OnTrackPointerDown);
        bar.OnPointerMove = EventComposition.Chain(bar.OnPointerMove, OnTrackPointerMove);
        bar.OnPointerUp = EventComposition.Chain(bar.OnPointerUp, OnTrackPointerUp);
        bar.OnPointerCancel = EventComposition.Chain(bar.OnPointerCancel, OnTrackPointerUp);
        bar.OnPointerEnter = EventComposition.Chain(bar.OnPointerEnter, OnTrackPointerEnter);
        bar.OnPointerLeave = EventComposition.Chain(bar.OnPointerLeave, OnTrackPointerLeave);
        bar.OnWheel = EventComposition.Chain(bar.OnWheel, OnTrackWheel);
        UseEffect(() => { SyncGeometry(); return null; }, ForceMount, Orientation);
        return bar;
    }

    /// <summary>
    /// Radix <c>type="hover"</c>: the bars stay visible for <see cref="ScrollArea.ScrollHideDelay"/> after the pointer
    /// leaves the area instead of vanishing instantly.
    /// </summary>
    void OnHoverChanged()
    {
        if (_scope is { Hovered: false, Type: ScrollAreaType.Hover } && _lastVisible == true) Linger();
        SyncGeometry();
    }

    void OnTrackPointerEnter(PointerEvent _)
    {
        if (_pointerOver) return;
        _pointerOver = true;
        SyncGeometry();
    }

    void OnTrackPointerLeave(PointerEvent _)
    {
        if (!_pointerOver) return;
        _pointerOver = false;
        // Radix "interacting" → "idle": hide only after the delay once the pointer leaves a visible bar.
        if (_lastVisible == true && _scope?.Type is ScrollAreaType.Scroll or ScrollAreaType.Hover) Linger();
        SyncGeometry();
    }

    void Linger()
    {
        _recentlyScrolled = true;
        ScheduleHideTimer();
    }

    /// <summary>
    /// The bars are siblings of the viewport, so a wheel over them would otherwise bypass the viewport and scroll an
    /// ancestor. Like Radix, forward the wheel to the viewport while it can still move in that direction.
    /// </summary>
    void OnTrackWheel(WheelEvent e)
    {
        if (e.DefaultPrevented || _scope?.Controller is not { } controller) return;
        bool horizontal = Orientation == ScrollAreaOrientation.Horizontal;
        double dx = e.DeltaX, dy = e.DeltaY;
        if (IsRtlHorizontal(true)) dx = -dx;
        if (horizontal && dx == 0)
        {
            // A plain vertical wheel over the horizontal bar scrolls the horizontal axis.
            dx = dy;
            dy = 0;
        }
        if (!_scope.HorizontalEnabled) dx = 0;
        if (!_scope.VerticalEnabled) dy = 0;
        double x = controller.OffsetX, y = controller.OffsetY;
        double nx = Math.Clamp(x + dx, 0, controller.MaxOffset.X);
        double ny = Math.Clamp(y + dy, 0, controller.MaxOffset.Y);
        if (Math.Abs(nx - x) < 0.01 && Math.Abs(ny - y) < 0.01) return;
        e.PreventDefault();
        controller.JumpTo(nx, ny);
    }

    protected override void OnMount()
    {
        _attachedRoot = Root;
        if (_attachedRoot is not null) _attachedRoot.LayoutCompleted += OnLayoutCompleted;
        SyncGeometry();
    }

    protected override void OnUnmount()
    {
        CancelHideTimer();
        _recentlyScrolled = false;
        _pointerOver = false;
        if (_scope is not null) _scope.HoverChanged -= OnHoverChanged;
        _scope = null;
        RebindController(null);
        if (_attachedRoot is not null) _attachedRoot.LayoutCompleted -= OnLayoutCompleted;
        _attachedRoot = null;
        _dragging = false;
        _dragPointerId = -1;
        _lastVisible = null;
        _lastPointerAuto = null;
        _lastThumbVisible = null;
        _lastCornerReserved = null;
        _lastCornerHorizontal = null;
        _lastHorizontal = null;
        _lastThumbLen = -1;
        _lastThumbPos = double.NaN;
    }

    void RebindController(ScrollController? next)
    {
        if (ReferenceEquals(_attachedController, next)) return;
        if (_attachedController is not null)
        {
            _attachedController.Scrolled -= OnScrolled;
            _attachedController.ScrollEnd -= OnScrollEnd;
        }
        _attachedController = next;
        if (_attachedController is not null)
        {
            _attachedController.Scrolled += OnScrolled;
            _attachedController.ScrollEnd += OnScrollEnd;
        }
    }

    void OnScrolled(ScrollEvent _)
    {
        _recentlyScrolled = true;
        CancelHideTimer();
        if (_attachedController is not { IsScrolling: true }) ScheduleHideTimer();
        SyncGeometry();
    }

    void OnScrollEnd()
    {
        if (_recentlyScrolled) ScheduleHideTimer();
        SyncGeometry();
    }

    void ScheduleHideTimer()
    {
        CancelHideTimer();
        int delay = _scope?.ScrollHideDelay ?? 600;
        var clock = Root?.Clock;
        if (delay <= 0 || clock is null)
        {
            _recentlyScrolled = false;
            return;
        }
        int version = _hideTimerVersion;
        _hideTimer = clock.Schedule(TimeSpan.FromMilliseconds(delay), () =>
        {
            if (version != _hideTimerVersion) return;
            _hideTimer = null;
            _recentlyScrolled = false;
            SyncGeometry();
        });
    }

    void CancelHideTimer()
    {
        _hideTimerVersion++;
        _hideTimer?.Dispose();
        _hideTimer = null;
    }

    void OnLayoutCompleted(UIRoot _) => SyncGeometry();

    bool IsRtlHorizontal(bool horizontal) =>
        horizontal && TabsParts.ResolveDirection(_scope?.Viewport?.Current, _scope?.Dir) == Direction.Rtl;

    void OnTrackPointerDown(PointerEvent e)
    {
        if (e.Button != PointerButtons.Left || _scope?.Controller is not { } controller || _track.Current is not { } track) return;
        bool horizontal = Orientation == ScrollAreaOrientation.Horizontal;
        bool rtl = IsRtlHorizontal(horizontal);
        var trackRect = track.GetBoundingClientRect();
        double maxOffset = horizontal ? controller.MaxOffset.X : controller.MaxOffset.Y;
        if (maxOffset <= 0.5) return;

        e.PreventDefault();
        track.SetPointerCapture(e.PointerId);
        _dragging = true;
        _dragPointerId = e.PointerId;
        _dragStartPointer = horizontal ? e.Position.X : e.Position.Y;
        _dragStartOffset = horizontal ? controller.OffsetX : controller.OffsetY;

        // If user clicked the track outside the thumb, jump proportionally to the clicked spot first.
        if (_thumb.Current is { } thumb)
        {
            var thumbRect = thumb.GetBoundingClientRect();
            bool onThumb = horizontal
                ? e.Position.X >= thumbRect.X && e.Position.X <= thumbRect.Right
                : e.Position.Y >= thumbRect.Y && e.Position.Y <= thumbRect.Bottom;
            if (!onThumb)
            {
                float trackLen = Math.Max(1f, (horizontal ? trackRect.Width : trackRect.Height) - 2f);
                float thumbLen = horizontal ? thumbRect.Width : thumbRect.Height;
                float travel = Math.Max(1f, trackLen - thumbLen);
                float clickPos = (horizontal ? e.Position.X - (trackRect.X + 1f) : e.Position.Y - (trackRect.Y + 1f)) - thumbLen * 0.5f;
                double physicalRatio = Math.Clamp(clickPos / travel, 0.0, 1.0);
                double ratio = rtl ? 1.0 - physicalRatio : physicalRatio;
                double next = ratio * maxOffset;
                _dragStartOffset = next;
                if (horizontal) controller.JumpTo(next, controller.OffsetY);
                else controller.JumpTo(controller.OffsetX, next);
            }
        }
        SyncGeometry();
    }

    void OnTrackPointerMove(PointerEvent e)
    {
        if (!_dragging || e.PointerId != _dragPointerId || _scope?.Controller is not { } controller || _track.Current is not { } track) return;
        bool horizontal = Orientation == ScrollAreaOrientation.Horizontal;
        bool rtl = IsRtlHorizontal(horizontal);
        var trackRect = track.GetBoundingClientRect();
        double maxOffset = horizontal ? controller.MaxOffset.X : controller.MaxOffset.Y;
        if (maxOffset <= 0.5) return;

        float trackLen = Math.Max(1f, (horizontal ? trackRect.Width : trackRect.Height) - 2f);
        float thumbLen = _thumb.Current is { } thumb
            ? (horizontal ? thumb.GetBoundingClientRect().Width : thumb.GetBoundingClientRect().Height)
            : 24f;
        float travel = Math.Max(1f, trackLen - thumbLen);
        float delta = (horizontal ? e.Position.X : e.Position.Y) - _dragStartPointer;
        if (rtl) delta = -delta;
        double next = Math.Clamp(_dragStartOffset + delta / travel * maxOffset, 0.0, maxOffset);
        if (horizontal) controller.JumpTo(next, controller.OffsetY);
        else controller.JumpTo(controller.OffsetX, next);
    }

    void OnTrackPointerUp(PointerEvent e)
    {
        if (!_dragging || e.PointerId != _dragPointerId) return;
        _dragging = false;
        _dragPointerId = -1;
        _track.Current?.ReleasePointerCapture(e.PointerId);
        SyncGeometry();
    }

    void SyncGeometry()
    {
        var track = _track.Current;
        var thumb = _thumb.Current;
        var controller = _scope?.Controller;
        if (track is null || thumb is null || controller is null) return;

        bool horizontal = Orientation == ScrollAreaOrientation.Horizontal;
        double viewportLen = horizontal ? controller.ViewportSize.Width : controller.ViewportSize.Height;
        double contentLen = horizontal ? controller.ContentSize.Width : controller.ContentSize.Height;
        double maxOffset = Math.Max(0, contentLen - viewportLen);
        bool overflow = viewportLen > 0 && maxOffset > 0.5;
        // Only reserve the corner when the other axis really has a scrollbar: a vertical-only area with wide content
        // (overflow-x hidden) still reports a horizontal max offset.
        bool bothOverflow = _scope!.HasCorner;

        if (_lastCornerReserved != bothOverflow || _lastCornerHorizontal != horizontal)
        {
            _lastCornerReserved = bothOverflow;
            _lastCornerHorizontal = horizontal;
            if (horizontal)
            {
                track.SetStyleOverride("inset-inline-end", bothOverflow ? "10px" : null);
                track.SetStyleOverride("bottom", null);
            }
            else
            {
                track.SetStyleOverride("bottom", bothOverflow ? "10px" : null);
                track.SetStyleOverride("inset-inline-end", null);
            }
        }

        bool active = _dragging || _pointerOver || controller.IsScrolling || _recentlyScrolled;
        // Radix: "always" shows the track even without overflow (the thumb stays hidden); "auto" shows it whenever the
        // content overflows; "scroll" while scrolling; "hover" while the pointer is over the area (plus the hide delay).
        bool visible = ForceMount || _scope.Type == ScrollAreaType.Always || (overflow && (_scope.Type switch
        {
            ScrollAreaType.Auto => true,
            ScrollAreaType.Scroll => active,
            _ => _scope.Hovered || active,
        }));

        bool pointerAuto = overflow && visible;
        if (_lastVisible != visible)
        {
            _lastVisible = visible;
            track.SetStyleOverride("opacity", visible ? "1" : "0");
            track.SetAttributeOverride("data-state", visible ? "visible" : "hidden");
        }
        if (_lastPointerAuto != pointerAuto)
        {
            _lastPointerAuto = pointerAuto;
            track.SetStyleOverride("pointer-events", pointerAuto ? "auto" : "none");
        }
        if (_lastThumbVisible != overflow)
        {
            _lastThumbVisible = overflow;
            thumb.SetStyleOverride("opacity", overflow ? null : "0");
        }
        if (!overflow) return;

        var trackRect = track.GetBoundingClientRect();
        double measuredTrack = horizontal ? trackRect.Width : trackRect.Height;
        double rawTrackLen = measuredTrack > 0.5 ? measuredTrack : Math.Max(1, viewportLen - (bothOverflow ? 10 : 0));
        double trackLen = Math.Max(1, rawTrackLen - 2);
        // Leave room to drag even when the track is shorter than the usual 24px minimum.
        double minThumbLen = Math.Min(24, trackLen / 2);
        double thumbLen = Math.Clamp(trackLen * (viewportLen / contentLen), minThumbLen, trackLen);
        double travel = Math.Max(0, trackLen - thumbLen);
        double offset = horizontal ? controller.OffsetX : controller.OffsetY;
        double ratio = maxOffset > 0 ? Math.Clamp(offset / maxOffset, 0.0, 1.0) : 0;
        bool rtl = IsRtlHorizontal(horizontal);
        double thumbPos = (rtl ? 1.0 - ratio : ratio) * travel;

        // 仅当方向或滑块尺寸变化时才触碰布局样式；常规滚动只更新 VisualSlot 偏移（零样式解析/零布局）
        if (_lastHorizontal != horizontal || Math.Abs(_lastThumbLen - thumbLen) > 0.01)
        {
            _lastHorizontal = horizontal;
            _lastThumbLen = thumbLen;
            if (horizontal)
            {
                thumb.SetStyleOverride("left", "1px");
                thumb.SetStyleOverride("width", Px(thumbLen));
                thumb.SetStyleOverride("top", null);
                thumb.SetStyleOverride("height", null);
            }
            else
            {
                thumb.SetStyleOverride("top", "1px");
                thumb.SetStyleOverride("height", Px(thumbLen));
                thumb.SetStyleOverride("left", null);
                thumb.SetStyleOverride("width", null);
            }
        }

        if (_lastThumbPos != thumbPos)
        {
            _lastThumbPos = thumbPos;
            thumb.SetVisualOverride(horizontal
                ? new VisualProps { TranslateX = (float)thumbPos }
                : new VisualProps { TranslateY = (float)thumbPos });
        }
    }

    static string Px(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "px";
}

/// <summary>Corner element rendered at the intersection of vertical and horizontal <see cref="ScrollBar"/> tracks.</summary>
public sealed partial class ScrollAreaCorner : Component
{
    readonly Ref<Element> _corner = new();
    ScrollArea.ScrollAreaScope? _scope;
    ScrollController? _attachedController;
    UIRoot? _attachedRoot;
    bool? _lastVisible;

    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        TryUse<ScrollArea.ScrollAreaScope>(out var scope);
        _scope = scope;
        RebindController(scope?.Controller);
        var corner = TabsParts.Style(new Div { Ref = _corner }, "scroll-area-corner",
            "pointer-events-none absolute end-0 bottom-0 z-10 size-2.5 bg-transparent", Class, Rest);
        corner.Attributes["aria-hidden"] = "true";
        return corner;
    }

    protected override void OnMount()
    {
        _attachedRoot = Root;
        if (_attachedRoot is not null) _attachedRoot.LayoutCompleted += OnLayoutCompleted;
        SyncCorner();
    }

    protected override void OnUnmount()
    {
        RebindController(null);
        if (_attachedRoot is not null) _attachedRoot.LayoutCompleted -= OnLayoutCompleted;
        _attachedRoot = null;
        _scope = null;
        _lastVisible = null;
    }

    void RebindController(ScrollController? next)
    {
        if (ReferenceEquals(_attachedController, next)) return;
        if (_attachedController is not null) _attachedController.Scrolled -= OnScrolled;
        _attachedController = next;
        if (_attachedController is not null) _attachedController.Scrolled += OnScrolled;
    }

    void OnScrolled(ScrollEvent _) => SyncCorner();

    void OnLayoutCompleted(UIRoot _) => SyncCorner();

    void SyncCorner()
    {
        var el = _corner.Current;
        var controller = _scope?.Controller;
        if (el is null || controller is null) return;
        bool visible = _scope!.HasCorner;
        if (_lastVisible == visible) return;
        _lastVisible = visible;
        el.SetStyleOverride("opacity", visible ? "1" : "0");
        el.SetAttributeOverride("data-state", visible ? "visible" : "hidden");
    }
}
