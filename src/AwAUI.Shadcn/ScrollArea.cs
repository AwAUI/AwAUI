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
    readonly ScrollController _controller = new();
    readonly Ref<Element> _viewport = new();
    readonly ScrollAreaScope _scope = new();

    public ScrollAreaOrientation Orientation { get; set; }
    public ScrollAreaType Type { get; set; } = ScrollAreaType.Hover;
    public Direction? Dir { get; set; }
    public ScrollController? ScrollController { get; set; }
    public string? Class { get; set; }
    public string? ViewportClass { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var viewportChildren = new NodeList();
        var bars = new NodeList();
        var effectiveOrientation = Orientation;

        if (Children is not null)
        {
            foreach (var child in Children)
            {
                if (child is ScrollBar bar)
                {
                    bars.Add(bar);
                    if (bar.Orientation == ScrollAreaOrientation.Horizontal && effectiveOrientation == ScrollAreaOrientation.Vertical)
                        effectiveOrientation = ScrollAreaOrientation.Both;
                }
                else
                {
                    viewportChildren.Add(child);
                }
            }
        }

        var controller = ScrollController ?? _controller;
        _scope.Controller = controller;
        _scope.Type = Type;
        _scope.Viewport = _viewport;

        string overflow = effectiveOrientation switch
        {
            ScrollAreaOrientation.Horizontal => "overflow-x-auto overflow-y-hidden",
            ScrollAreaOrientation.Both => "overflow-auto",
            _ => "overflow-x-hidden overflow-y-auto",
        };
        var viewport = TabsParts.Style(
            new Div { Ref = _viewport, ScrollController = controller, TabIndex = 0, Children = viewportChildren },
            "scroll-area-viewport",
            "size-full min-h-0 min-w-0 rounded-[inherit] outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50 transition-[color,box-shadow] focus-visible:outline-1 " + overflow,
            ViewportClass, null);
        var rootChildren = new NodeList { viewport };
        foreach (var bar in bars) rootChildren.Add(bar);

        var root = TabsParts.Style(new Div { Children = rootChildren }, "scroll-area", "relative overflow-hidden", Class, Rest);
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
        internal bool Hovered;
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
    const string VerticalClass = "top-0 end-0 bottom-0 h-full w-2.5 border-s border-s-transparent";
    const string HorizontalClass = "inset-x-0 bottom-0 h-2.5 w-full flex-col border-t border-t-transparent";

    readonly Ref<Element> _track = new();
    readonly Ref<Element> _thumb = new();
    ScrollArea.ScrollAreaScope? _scope;
    ScrollController? _attachedController;
    UIRoot? _attachedRoot;
    bool _dragging;
    float _dragStartPointer;
    double _dragStartOffset;
    long _dragPointerId = -1;
    bool? _lastVisible;
    bool? _lastPointerAuto;
    bool? _lastHorizontal;
    double _lastThumbLen = -1;
    double _lastThumbPos = double.NaN;

    public ScrollAreaOrientation Orientation { get; set; } = ScrollAreaOrientation.Vertical;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        TryUse<ScrollArea.ScrollAreaScope>(out var scope);
        if (!ReferenceEquals(_scope, scope))
        {
            if (_scope is not null) _scope.HoverChanged -= SyncGeometry;
            _scope = scope;
            if (_scope is not null) _scope.HoverChanged += SyncGeometry;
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
        return bar;
    }

    protected override void OnMount()
    {
        _attachedRoot = Root;
        if (_attachedRoot is not null) _attachedRoot.LayoutCompleted += OnLayoutCompleted;
        SyncGeometry();
    }

    protected override void OnUnmount()
    {
        if (_scope is not null) _scope.HoverChanged -= SyncGeometry;
        _scope = null;
        RebindController(null);
        if (_attachedRoot is not null) _attachedRoot.LayoutCompleted -= OnLayoutCompleted;
        _attachedRoot = null;
        _dragging = false;
        _dragPointerId = -1;
        _lastVisible = null;
        _lastPointerAuto = null;
        _lastHorizontal = null;
        _lastThumbLen = -1;
        _lastThumbPos = double.NaN;
    }

    void RebindController(ScrollController? next)
    {
        if (ReferenceEquals(_attachedController, next)) return;
        if (_attachedController is not null) _attachedController.Scrolled -= OnScrolled;
        _attachedController = next;
        if (_attachedController is not null) _attachedController.Scrolled += OnScrolled;
    }

    void OnScrolled(ScrollEvent _) => SyncGeometry();

    void OnLayoutCompleted(UIRoot _) => SyncGeometry();

    void OnTrackPointerDown(PointerEvent e)
    {
        if (e.Button != PointerButtons.Left || _scope?.Controller is not { } controller || _track.Current is not { } track) return;
        bool horizontal = Orientation == ScrollAreaOrientation.Horizontal;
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
                float trackLen = horizontal ? trackRect.Width : trackRect.Height;
                float thumbLen = horizontal ? thumbRect.Width : thumbRect.Height;
                float travel = Math.Max(1f, trackLen - thumbLen);
                float clickPos = (horizontal ? e.Position.X - trackRect.X : e.Position.Y - trackRect.Y) - thumbLen * 0.5f;
                double ratio = Math.Clamp(clickPos / travel, 0.0, 1.0);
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
        var trackRect = track.GetBoundingClientRect();
        double maxOffset = horizontal ? controller.MaxOffset.X : controller.MaxOffset.Y;
        if (maxOffset <= 0.5) return;

        float trackLen = horizontal ? trackRect.Width : trackRect.Height;
        float thumbLen = _thumb.Current is { } thumb
            ? (horizontal ? thumb.GetBoundingClientRect().Width : thumb.GetBoundingClientRect().Height)
            : 24f;
        float travel = Math.Max(1f, trackLen - thumbLen);
        float delta = (horizontal ? e.Position.X : e.Position.Y) - _dragStartPointer;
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

        bool visible = overflow && (_scope!.Type switch
        {
            ScrollAreaType.Always or ScrollAreaType.Auto => true,
            ScrollAreaType.Scroll => _dragging || controller.IsScrolling,
            _ => _scope.Hovered || _dragging || controller.IsScrolling,
        });

        bool pointerAuto = overflow && visible;
        if (_lastVisible != visible)
        {
            _lastVisible = visible;
            track.SetStyleOverride("opacity", visible ? "1" : "0");
        }
        if (_lastPointerAuto != pointerAuto)
        {
            _lastPointerAuto = pointerAuto;
            track.SetStyleOverride("pointer-events", pointerAuto ? "auto" : "none");
        }
        if (!overflow) return;

        double trackLen = Math.Max(1, viewportLen - 2);
        double thumbLen = Math.Clamp(trackLen * (viewportLen / contentLen), 24, trackLen);
        double travel = Math.Max(0, trackLen - thumbLen);
        double offset = horizontal ? controller.OffsetX : controller.OffsetY;
        double thumbPos = maxOffset > 0 ? Math.Clamp(offset / maxOffset, 0.0, 1.0) * travel : 0;

        // 仅当方向或滑块尺寸变化时才触碰布局样式；常规滚动只更新 VisualSlot 偏移（零样式解析/零布局）
        if (_lastHorizontal != horizontal || Math.Abs(_lastThumbLen - thumbLen) > 0.01)
        {
            _lastHorizontal = horizontal;
            _lastThumbLen = thumbLen;
            if (horizontal)
            {
                thumb.SetStyleOverride("left", "0px");
                thumb.SetStyleOverride("width", Px(thumbLen));
                thumb.SetStyleOverride("top", null);
                thumb.SetStyleOverride("height", null);
            }
            else
            {
                thumb.SetStyleOverride("top", "0px");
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
