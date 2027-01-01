using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Css.Values;
using AwAUI.Icons.Lucide;
using AwAUI.Platform;
using AwAUI.UI;
using DialogPrimitive = AwAUI.Controls.Primitives.Dialog;
using DrawerSide = AwAUI.Controls.Primitives.Side;

namespace AwAUI.Shadcn;

/// <summary>
/// A dialog that slides in from an edge and can be dragged away. It is built on the modal dialog primitive, so it
/// inherits the focus trap, Escape handling, overlay clicks, scroll lock and focus restoration. The default side is
/// the bottom edge, where a drag handle and drag-to-dismiss are available.
/// </summary>
public sealed partial class Drawer : Component
{
    readonly ControllableState<double?> _activeSnapPoint = new();

    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; }
    public bool Modal { get; set; } = true;
    /// <summary>Optional default edge for <see cref="DrawerContent"/> (Vaul <c>direction</c> prop).</summary>
    public DrawerSide? Direction { get; set; }
    /// <summary>Whether dragging or clicking outside can dismiss the drawer. Defaults to true.</summary>
    public bool Dismissible { get; set; } = true;
    /// <summary>Optional Vaul snap points: fractions in <c>(0, 1]</c> of viewport extent or pixel sizes <c>&gt; 1</c>.</summary>
    public IReadOnlyList<double>? SnapPoints { get; set; }
    /// <summary>Controlled active snap point.</summary>
    public double? ActiveSnapPoint { get; set; }
    /// <summary>Invoked when dragging snaps the drawer to another snap point.</summary>
    public Action<double>? OnActiveSnapPointChange { get; set; }
    public Action<bool>? OnOpenChange { get; set; }
    public Action<bool>? OpenChanged { get; set; }
    public NodeList? Children { get; set; }

    protected override Node Build()
    {
        double? defaultSnap = SnapPoints is { Count: > 0 } ? SnapPoints[0] : (double?)null;
        double? activeSnap = _activeSnapPoint.Sync(
            ActiveSnapPoint.HasValue,
            ActiveSnapPoint,
            defaultSnap,
            next =>
            {
                if (next is { } value) OnActiveSnapPointChange?.Invoke(value);
            });
        return Provide(new DrawerOptions(Direction, Dismissible, SnapPoints, activeSnap, value => _activeSnapPoint.Set(value)), new DialogPrimitive.Root
        {
            Open = Open,
            DefaultOpen = DefaultOpen,
            Modal = Modal,
            OnOpenChange = OpenChanged + OnOpenChange,
            Children = Children,
        });
    }

    internal sealed record DrawerOptions(
        DrawerSide? Direction,
        bool Dismissible,
        IReadOnlyList<double>? SnapPoints = null,
        double? ActiveSnapPoint = null,
        Action<double>? SetActiveSnapPoint = null);
}

public sealed partial class DrawerTrigger : Component
{
    public bool AsChild { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new DialogPrimitive.Trigger
    {
        AsChild = AsChild,
        Children = Children,
        Attributes = DialogAttributes.ForPart("drawer-trigger", Rest, Class),
    };
}

public sealed partial class DrawerClose : Component
{
    public bool AsChild { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new DialogPrimitive.Close
    {
        AsChild = AsChild,
        Children = Children,
        Attributes = DialogAttributes.ForPart("drawer-close", Rest, Class),
    };
}

/// <summary>Places a custom drawer overlay and panel in the same portal.</summary>
public sealed partial class DrawerPortal : Component
{
    public int ZOrder { get; set; }
    public NodeList? Children { get; set; }

    protected override Node Build() => new DialogPortal { ZOrder = ZOrder, Children = Children };
}

public sealed partial class DrawerOverlay : Component
{
    internal const string OverlayClass =
        "fixed inset-0 z-50 bg-black/50 data-[state=closed]:animate-aw-dialog-backdrop-out " +
        "data-[state=open]:animate-aw-dialog-backdrop-in motion-reduce:animate-none!";

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new DialogPrimitive.Overlay
    {
        Children = Children,
        Attributes = DialogAttributes.ForPart("drawer-overlay", Rest, Class, OverlayClass),
    };
}

/// <summary>
/// The sliding panel. Pointer presses on non-interactive content (including the drag handle) drag the panel along
/// the closing axis; a release past a quarter of the panel or faster than 0.5 px/ms dismisses it, otherwise it snaps
/// back. Reduced-motion preferences remove the slide and snap animations.
/// </summary>
public sealed partial class DrawerContent : Component
{
    const string ContentClass =
        "group/drawer-content fixed z-50 flex h-auto flex-col bg-background shadow-lg " +
        "data-[state=closed]:animate-aw-sheet-out data-[state=open]:animate-aw-sheet-in motion-reduce:animate-none!";
    const string DirectionClasses =
        "data-[vaul-drawer-direction=top]:inset-x-0 data-[vaul-drawer-direction=top]:top-0 data-[vaul-drawer-direction=top]:mb-24 data-[vaul-drawer-direction=top]:max-h-[80vh] data-[vaul-drawer-direction=top]:rounded-b-lg data-[vaul-drawer-direction=top]:border-b " +
        "data-[vaul-drawer-direction=bottom]:inset-x-0 data-[vaul-drawer-direction=bottom]:bottom-0 data-[vaul-drawer-direction=bottom]:mt-24 data-[vaul-drawer-direction=bottom]:max-h-[80vh] data-[vaul-drawer-direction=bottom]:rounded-t-lg data-[vaul-drawer-direction=bottom]:border-t " +
        "data-[vaul-drawer-direction=right]:inset-y-0 data-[vaul-drawer-direction=right]:right-0 data-[vaul-drawer-direction=right]:w-3/4 data-[vaul-drawer-direction=right]:border-l data-[vaul-drawer-direction=right]:sm:max-w-sm " +
        "data-[vaul-drawer-direction=left]:inset-y-0 data-[vaul-drawer-direction=left]:left-0 data-[vaul-drawer-direction=left]:w-3/4 data-[vaul-drawer-direction=left]:border-r data-[vaul-drawer-direction=left]:sm:max-w-sm";
    const string CloseClass =
        "absolute top-4 right-4 rtl:right-auto rtl:left-4 rounded-xs opacity-70 ring-offset-background transition-opacity hover:opacity-100 " +
        "focus:ring-2 focus:ring-ring focus:ring-offset-2 focus:outline-hidden disabled:pointer-events-none";
    const string MotionClass = "transition-transform duration-200 ease-out motion-reduce:transition-none";

    readonly State<bool> _dragging = new(false);
    readonly State<float> _offset = new(0f);
    readonly State<bool> _snapping = new(false);

    OpenableShared? _shared;
    PointerDragSession<TimeSpan> _drag;
    Element? _dragHost;
    IDisposable? _snapTimer;
    int _snapVersion;
    float _liveOffset;
    string _resolvedSide = "bottom";
    bool _wasOpen;
    bool _sideExplicit;
    DrawerSide _side = DrawerSide.Bottom;
    bool _effectiveRtl;
    bool _effectiveDismissible = true;
    Drawer.DrawerOptions? _options;

    public DrawerSide Side
    {
        get => _side;
        set
        {
            _side = value;
            _sideExplicit = true;
        }
    }
    /// <summary>Allows a pointer drag along the closing axis to move and dismiss the drawer.</summary>
    public bool DragToDismiss { get; set; } = true;
    /// <summary>When true, drag-to-dismiss starts only from the drawer handle.</summary>
    public bool HandleOnly { get; set; }
    public bool ShowCloseButton { get; set; }
    public string CloseLabel { get; set; } = "Close";
    public Action<FocusScopeAutoFocusEvent>? OnOpenAutoFocus { get; set; }
    public Action<FocusScopeAutoFocusEvent>? OnCloseAutoFocus { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnEscapeKeyDown { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnPointerDownOutside { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnFocusOutside { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnInteractOutside { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var context = Use<DialogPrimitive.Context>();
        _shared = context.Shared;
        if (context.Open && !_wasOpen && _offset.Peek() != 0f) _offset.Value = 0f;
        _wasOpen = context.Open;

        TryUse<Drawer.DrawerOptions>(out var options);
        _options = options;
        TryUse<DirectionScope>(out var dirScope);
        _effectiveDismissible = options?.Dismissible ?? true;
        DrawerSide activeSide = _sideExplicit ? _side : (options?.Direction ?? _side);
        _effectiveRtl = DirectionProvider.IsRtl(dirScope, context.Shared.TriggerElement);

        bool dragging = _dragging.Value;
        float offset = _offset.Value;
        bool snapping = _snapping.Value;

        var children = new NodeList();
        // shadcn renders one handle for every direction and hides it unless the drawer opens from the bottom.
        var handle = new Div
        {
            Class = "mx-auto mt-4 hidden h-2 w-[100px] shrink-0 rounded-full bg-muted group-data-[vaul-drawer-direction=bottom]/drawer-content:block",
        };
        handle.Attributes["data-slot"] = "drawer-handle";
        handle.Attributes["aria-hidden"] = "true";
        children.Add(handle);
        children.AddRange(Children);

        if (ShowCloseButton)
        {
            var glyph = SelectParts.Glyph(LucideIcons.X, "drawer-close-icon", "pointer-events-none size-4");
            children.Add(new DrawerClose
            {
                Class = CloseClass,
                Rest = new AttributeDictionary { ["aria-label"] = CloseLabel },
                Children = [glyph],
            });
        }

        string resolvedSide = _resolvedSide = SideName(activeSide, _effectiveRtl);
        var attributes = DialogAttributes.ForPart("drawer-content", Rest, Class,
            ContentClass + " " + DirectionClasses + (dragging ? " transition-none" : " " + MotionClass));
        DirectionProvider.ApplyInheritedDirection(dirScope, attributes, context.Shared.TriggerElement);
        attributes["data-side"] = resolvedSide;
        attributes["data-vaul-drawer-direction"] = resolvedSide;
        if (dragging) attributes["data-dragging"] = "true";
        if (options?.ActiveSnapPoint is { } activeSnap)
            attributes["data-snap-point"] = activeSnap.ToString("G", CultureInfo.InvariantCulture);
        string sheetMotion = resolvedSide switch
        {
            "top" => "--aw-sheet-y: -100%; --aw-sheet-x: 0px",
            "left" => "--aw-sheet-x: -100%; --aw-sheet-y: 0px",
            "right" => "--aw-sheet-x: 100%; --aw-sheet-y: 0px",
            _ => "--aw-sheet-y: 100%; --aw-sheet-x: 0px",
        };
        string style = sheetMotion;
        if (options?.SnapPoints is { Count: > 0 } && options.ActiveSnapPoint is { } snapValue && snapValue > 0)
        {
            bool vertical = resolvedSide is "top" or "bottom";
            string unit = snapValue <= 1d
                ? (snapValue * 100d).ToString("0.###", CultureInfo.InvariantCulture) + (vertical ? "vh" : "vw")
                : snapValue.ToString("0.###", CultureInfo.InvariantCulture) + "px";
            style += vertical
                ? "; height: " + unit + "; max-height: none"
                : "; width: " + unit + "; max-width: none";
        }
        if (offset != 0f || snapping)
        {
            string transform = resolvedSide switch
            {
                "top" => "transform: translate3d(0px, " + Format(-offset) + "px, 0px)",
                "bottom" => "transform: translate3d(0px, " + Format(offset) + "px, 0px)",
                "left" => "transform: translate3d(" + Format(-offset) + "px, 0px, 0px)",
                _ => "transform: translate3d(" + Format(offset) + "px, 0px, 0px)",
            };
            style += "; " + transform;
        }
        attributes["style"] = MergeStyle(attributes["style"], style);
        attributes["onpointerdown"] = EventComposition.Compose(
            PointerHandler(attributes["onpointerdown"]), HandlePointerDown);
        attributes["onpointermove"] = EventComposition.Compose(
            PointerHandler(attributes["onpointermove"]), HandlePointerMove);
        attributes["onpointerup"] = EventComposition.Compose(
            PointerHandler(attributes["onpointerup"]), HandlePointerUp);
        attributes["onpointercancel"] = EventComposition.Compose(
            PointerHandler(attributes["onpointercancel"]), HandlePointerCancel);

        var panel = new DialogPrimitive.Content
        {
            Attributes = attributes,
            Children = children,
            OnOpenAutoFocus = OnOpenAutoFocus,
            OnCloseAutoFocus = OnCloseAutoFocus,
            OnEscapeKeyDown = _effectiveDismissible ? OnEscapeKeyDown : e => { OnEscapeKeyDown?.Invoke(e); e.PreventDefault(); },
            OnPointerDownOutside = _effectiveDismissible ? OnPointerDownOutside : e => { OnPointerDownOutside?.Invoke(e); e.PreventDefault(); },
            OnFocusOutside = OnFocusOutside,
            OnInteractOutside = _effectiveDismissible ? OnInteractOutside : e => { OnInteractOutside?.Invoke(e); e.PreventDefault(); },
        };

        if (TryUse<DialogPortal.Placement>(out var placement) && ReferenceEquals(placement.Owner, context.Shared))
            return panel;
        return new DialogPrimitive.Portal { Children = [new DrawerOverlay(), panel] };
    }

    protected override void OnMount()
    {
        CancelSnapBack();
        _drag.End();
        _dragHost = null;
        _liveOffset = 0f;
        if (_dragging.Peek()) _dragging.Value = false;
        if (_offset.Peek() != 0f) _offset.Value = 0f;
        if (_snapping.Peek()) _snapping.Value = false;
    }

    protected override void OnUnmount()
    {
        CancelSnapBack();
        _dragHost?.ClearVisualOverride();
        _dragHost = null;
        _drag.End();
    }

    void HandlePointerDown(PointerEvent e)
    {
        bool hasSnaps = _options?.SnapPoints is { Count: > 1 };
        if (e.DefaultPrevented || !DragToDismiss || (!_effectiveDismissible && !hasSnaps) || e.Button != PointerButtons.Left) return;
        if (e.CurrentTarget is not Element host) return;
        bool onHandle = false;
        for (var target = e.Target; target is not null && !ReferenceEquals(target, host); target = target.Parent)
        {
            if (target.GetAttribute("data-slot") == "drawer-handle")
            {
                onHandle = true;
                break;
            }
        }
        if (HandleOnly && !onHandle) return;
        // Never start a drag from an interactive descendant (button, input, link ...).
        for (var target = e.Target; target is not null && !ReferenceEquals(target, host); target = target.Parent)
            if (target.IsFocusable) return;

        // Abort drag when starting inside a scrollable ancestor that still has scrollable room in the opposite direction.
        if (!onHandle)
        {
            for (var target = e.Target; target is not null; target = target.Parent)
            {
                if (HasScrollableRoom(target, _resolvedSide)) return;
                if (ReferenceEquals(target, host)) break;
            }
        }

        CancelSnapBack();
        _drag.Begin(host, e, e.Timestamp);
        _dragHost = host;
        _liveOffset = 0f;
        if (_snapping.Peek()) _snapping.Value = false;
        if (_offset.Peek() != 0f) _offset.Value = 0f;
        _dragging.Value = true;
    }

    static bool HasScrollableRoom(Element target, string resolvedSide)
    {
        var cs = target.ComputedStyle;
        if (cs is null) return false;
        if (resolvedSide is "bottom" or "top")
        {
            if (cs.OverflowY is not (CssOverflow.Auto or CssOverflow.Scroll)) return false;
            var sc = target.ScrollController;
            if (sc.MaxOffset.Y <= 0.5f) return false;
            return resolvedSide == "bottom" ? sc.OffsetY > 0.5 : sc.OffsetY < sc.MaxOffset.Y - 0.5;
        }
        if (cs.OverflowX is not (CssOverflow.Auto or CssOverflow.Scroll)) return false;
        var hsc = target.ScrollController;
        if (hsc.MaxOffset.X <= 0.5f) return false;
        return resolvedSide == "right" ? hsc.OffsetX > 0.5 : hsc.OffsetX < hsc.MaxOffset.X - 0.5;
    }

    void HandlePointerMove(PointerEvent e)
    {
        if (!_drag.IsActiveFor(e) || !_dragging.Peek()) return;
        float along = Along(e.Position);
        bool canExpandToSnap = _options?.SnapPoints is { Count: > 1 };
        // Positive drag follows pointer 1:1; opposite-axis pull applies soft Vaul-style rubber-band resistance
        // unless higher snap points exist to expand toward.
        float offset = along >= 0f || canExpandToSnap
            ? along
            : -MathF.Min(24f, MathF.Sqrt(-along) * 2.5f);
        _liveOffset = offset;
        // Apply transform directly via VisualSlot for zero-rebuild, zero-layout, pure-composite 60–120Hz dragging.
        if (_dragHost is not null)
            _dragHost.SetVisualOverride(DragVisualProps(_resolvedSide, offset));
    }

    void HandlePointerUp(PointerEvent e)
    {
        if (!_drag.EndIfMatches(e, out var startTime)) return;
        var host = _dragHost;
        _dragHost = null;
        bool wasDragging = _dragging.Peek();
        float along = _liveOffset;
        _liveOffset = 0f;
        host?.ClearVisualOverride();
        _dragging.Value = false;
        if (!wasDragging || _shared is null)
        {
            if (_offset.Peek() != 0f) _offset.Value = 0f;
            return;
        }

        double elapsedMs = Math.Max(1d, (e.Timestamp - startTime).TotalMilliseconds);
        float size = _resolvedSide is "top" or "bottom"
            ? (e.CurrentTarget as Element)?.GetBoundingClientRect().Height ?? 0f
            : (e.CurrentTarget as Element)?.GetBoundingClientRect().Width ?? 0f;

        if (_options?.SnapPoints is { Count: > 0 } snaps)
        {
            HandleSnapRelease(snaps, along, elapsedMs, size);
            return;
        }

        if (along <= 0f)
        {
            StartSnapBack(along);
            return;
        }

        float threshold = Math.Max(64f, size * 0.25f);
        bool dismiss = _effectiveDismissible && (along > threshold || along / elapsedMs > 0.5f);
        if (dismiss)
        {
            // Persist final dragged offset so aw-sheet-out animates smoothly from release position.
            _offset.Value = along;
            _shared.SetOpen(false);
        }
        else
        {
            StartSnapBack(along);
        }
    }

    void HandleSnapRelease(IReadOnlyList<double> snaps, float along, double elapsedMs, float currentSize)
    {
        bool vertical = _resolvedSide is "top" or "bottom";
        var rootRect = Root?.RootElement.GetBoundingClientRect() ?? default;
        double viewportExtent = vertical ? rootRect.Height : rootRect.Width;
        if (viewportExtent <= 0)
            viewportExtent = currentSize > 0 ? currentSize : 600d;

        var resolved = new List<(double Raw, double Px)>(snaps.Count);
        for (int i = 0; i < snaps.Count; i++)
        {
            double raw = snaps[i];
            if (double.IsNaN(raw) || double.IsInfinity(raw) || raw <= 0) continue;
            double px = raw <= 1d ? raw * viewportExtent : raw;
            resolved.Add((raw, px));
        }
        if (resolved.Count == 0)
        {
            StartSnapBack(along);
            return;
        }
        resolved.Sort(static (a, b) => a.Px.CompareTo(b.Px));

        double activePx = currentSize > 0
            ? currentSize
            : _options?.ActiveSnapPoint is { } cur
                ? (cur <= 1d ? cur * viewportExtent : cur)
                : resolved[0].Px;
        double projected = activePx - along;
        double velocity = along / elapsedMs;
        double smallestPx = resolved[0].Px;
        double dismissThreshold = Math.Max(64d, smallestPx * 0.35d);

        if (_effectiveDismissible && (smallestPx - projected > dismissThreshold || (velocity > 0.5d && activePx <= smallestPx + 2d)))
        {
            _offset.Value = Math.Max(0f, along);
            _shared?.SetOpen(false);
            return;
        }

        // Find current index and pick target snap point (biased by fast flick).
        int currentIndex = 0;
        double bestCurDiff = Math.Abs(resolved[0].Px - activePx);
        for (int i = 1; i < resolved.Count; i++)
        {
            double diff = Math.Abs(resolved[i].Px - activePx);
            if (diff < bestCurDiff) { bestCurDiff = diff; currentIndex = i; }
        }

        int targetIndex;
        if (velocity > 0.5d)
            targetIndex = Math.Max(0, currentIndex - 1);
        else if (velocity < -0.5d)
            targetIndex = Math.Min(resolved.Count - 1, currentIndex + 1);
        else
        {
            targetIndex = 0;
            double bestDiff = Math.Abs(resolved[0].Px - projected);
            for (int i = 1; i < resolved.Count; i++)
            {
                double diff = Math.Abs(resolved[i].Px - projected);
                if (diff < bestDiff) { bestDiff = diff; targetIndex = i; }
            }
        }

        double chosen = resolved[targetIndex].Raw;
        if (_options?.ActiveSnapPoint != chosen)
            _options?.SetActiveSnapPoint?.Invoke(chosen);
        StartSnapBack(along);
    }

    void StartSnapBack(float releaseOffset)
    {
        CancelSnapBack();
        bool reducedMotion = Root?.Pipeline is RenderPipeline pipeline
            && pipeline.StyleEngine.Environment.Media.PrefersReducedMotion;
        if (MathF.Abs(releaseOffset) <= 0.5f || reducedMotion || Root?.Clock is not { } clock)
        {
            if (_snapping.Peek()) _snapping.Value = false;
            if (_offset.Peek() != 0f) _offset.Value = 0f;
            return;
        }

        // Hold the released offset for one frame with transition-transform active, then transition smoothly to 0.
        _snapping.Value = true;
        _offset.Value = releaseOffset;
        int version = ++_snapVersion;
        _snapTimer = clock.Schedule(TimeSpan.FromMilliseconds(16), () =>
        {
            if (version != _snapVersion) return;
            _snapTimer = null;
            _offset.Value = 0f;
            _snapTimer = clock.Schedule(TimeSpan.FromMilliseconds(220), () =>
            {
                if (version != _snapVersion) return;
                _snapTimer = null;
                if (_snapping.Peek()) _snapping.Value = false;
            });
        });
    }

    void CancelSnapBack()
    {
        _snapVersion++;
        _snapTimer?.Dispose();
        _snapTimer = null;
    }

    void HandlePointerCancel(PointerEvent e)
    {
        if (!_drag.EndIfMatches(e)) return;
        CancelSnapBack();
        _dragHost?.ClearVisualOverride();
        _dragHost = null;
        _liveOffset = 0f;
        _dragging.Value = false;
        if (_snapping.Peek()) _snapping.Value = false;
        if (_offset.Peek() != 0f) _offset.Value = 0f;
    }

    static VisualProps DragVisualProps(string resolvedSide, float offset) => resolvedSide switch
    {
        "top" => new VisualProps { TranslateY = -offset },
        "bottom" => new VisualProps { TranslateY = offset },
        "left" => new VisualProps { TranslateX = -offset },
        _ => new VisualProps { TranslateX = offset },
    };

    float Along(Point position)
    {
        DrawerSide activeSide = _sideExplicit ? _side : (TryUse<Drawer.DrawerOptions>(out var opt) && opt.Direction is { } d ? d : _side);
        return SideName(activeSide, _effectiveRtl) switch
        {
            "top" => _drag.StartPosition.Y - position.Y,
            "bottom" => position.Y - _drag.StartPosition.Y,
            "left" => _drag.StartPosition.X - position.X,
            _ => position.X - _drag.StartPosition.X,
        };
    }

    static string SideName(DrawerSide side, bool rtl) => side switch
    {
        DrawerSide.Top => "top",
        DrawerSide.Left => "left",
        DrawerSide.Right => "right",
        DrawerSide.InlineStart => rtl ? "right" : "left",
        DrawerSide.InlineEnd => rtl ? "left" : "right",
        _ => "bottom",
    };

    static string Format(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    static Action<PointerEvent>? PointerHandler(object? value) => value switch
    {
        Action<PointerEvent> handler => handler,
        Action handler => _ => handler(),
        null => null,
        _ => throw new ArgumentException("Pointer handlers must be Action<PointerEvent> or Action."),
    };

    static string MergeStyle(object? existing, string declaration)
    {
        string text = existing switch
        {
            StyleValue style => style.Text ?? "",
            null => "",
            _ => Convert.ToString(existing, CultureInfo.InvariantCulture) ?? "",
        };
        text = text.Trim().TrimEnd(';').Trim();
        return text.Length == 0 ? declaration : text + "; " + declaration;
    }
}

public sealed partial class DrawerHeader : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var node = new Div { Children = Children ?? new NodeList() };
        node.MergeAttributes(DialogAttributes.ForPart("drawer-header", Rest, Class,
            "flex flex-col gap-0.5 p-4 group-data-[vaul-drawer-direction=bottom]/drawer-content:text-center " +
            "group-data-[vaul-drawer-direction=top]/drawer-content:text-center md:gap-1.5 md:text-start"));
        return node;
    }
}

public sealed partial class DrawerFooter : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var node = new Div { Children = Children ?? new NodeList() };
        node.MergeAttributes(DialogAttributes.ForPart("drawer-footer", Rest, Class, "mt-auto flex flex-col gap-2 p-4"));
        return node;
    }
}

public sealed partial class DrawerTitle : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new DialogPrimitive.Title
    {
        Children = Children,
        Attributes = DialogAttributes.ForPart("drawer-title", Rest, Class, "font-semibold text-foreground"),
    };
}

public sealed partial class DrawerDescription : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new DialogPrimitive.Description
    {
        Children = Children,
        Attributes = DialogAttributes.ForPart("drawer-description", Rest, Class, "text-sm text-muted-foreground"),
    };
}
