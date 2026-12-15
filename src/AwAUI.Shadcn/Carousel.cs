using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;

namespace AwAUI.Shadcn;

/// <summary>Imperative handle exposed via <see cref="Carousel.SetApi"/>.</summary>
public sealed class CarouselApi
{
    readonly CarouselScope _scope;

    internal CarouselApi(CarouselScope scope)
    {
        _scope = scope;
        _scope.Selected += () => Selected?.Invoke(this);
    }

    /// <summary>
    /// Raised after the selected slide changes, whatever caused it (buttons, keys, swipe, dots or the API) —
    /// the equivalent of Embla's <c>api.on("select", …)</c>, e.g. to render "Slide 2 of 5".
    /// </summary>
    public event Action<CarouselApi>? Selected;

    public void ScrollPrev() => _scope.Move(-_scope.Step);
    public void ScrollNext() => _scope.Move(_scope.Step);
    public void ScrollTo(int index) => _scope.GoTo(index);
    public bool CanScrollPrev => _scope.CanPrevious;
    public bool CanScrollNext => _scope.CanNext;
    public int SelectedScrollSnap => _scope.CurrentIndex;
    public int ScrollSnapCount => _scope.Count <= 0 ? 0 : _scope.MaxIndex + 1;
}

/// <summary>A horizontal carousel with transform-based paging, previous/next controls and dot indicators.</summary>
public sealed partial class Carousel : Component
{

    // Created on the first Build so DefaultIndex seeds the uncontrolled index (React's useState initial state).
    CarouselScope? _scope;
    CarouselApi? _api;

    public Orientation Orientation { get; set; }
    public Direction? Dir { get; set; }
    public bool Loop { get; set; }

    /// <summary>Number of visible slides per viewport width/height (e.g. 3 with <c>basis-1/3</c>). Defaults to 1.</summary>
    public int SlidesPerView { get; set; } = 1;

    /// <summary>Number of slides to advance per prev/next, arrow key, or swipe step. Defaults to 1.</summary>
    public int SlidesToScroll { get; set; } = 1;

    /// <summary>Controlled slide index. When null the carousel keeps its own index.</summary>
    public int? Index { get; set; }
    public int DefaultIndex { get; set; }
    public Action<int>? IndexChanged { get; set; }
    public Action<int>? OnIndexChange { get; set; }

    /// <summary>Receives an imperative <see cref="CarouselApi"/> once mounted.</summary>
    public Action<CarouselApi>? SetApi { get; set; }

    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var items = CarouselTree.CollectItems(Children);
        // DefaultIndex only seeds the uncontrolled state, and only once (like React's useState initial value).
        var scope = _scope ??= new CarouselScope(Index is null ? DefaultIndex : 0);
        scope.Count = items.Count;
        scope.Loop = Loop;
        scope.Orientation = Orientation;
        scope.Dir = Dir;
        scope.SlidesPerView = SlidesPerView > 1 ? SlidesPerView : 1;
        scope.SlidesToScroll = SlidesToScroll > 1 ? SlidesToScroll : 1;
        scope.ControlledIndex = Index;
        scope.SetIndex = SetIndex;
        for (int i = 0; i < items.Count; i++)
        {
            items[i].SlideIndex = i;
            items[i].SlideCount = items.Count;
        }
        var api = _api ??= new CarouselApi(scope);

        // A controlled index is mirrored into the state parts subscribe to.
        UseEffect(() =>
        {
            if (Index is not int controlled)
            {
                // Seeds the last-notified index (first call) and reports a clamp after the slide count shrank.
                scope.NotifySelected();
                return null;
            }
            int normalized = scope.Count <= 0 ? 0 : ShadcnMath.Clamp(controlled, 0, scope.MaxIndex);
            if (scope.Index.Value != normalized) scope.Index.Value = normalized;
            scope.NotifySelected();
            return null;
        }, Index, scope.MaxIndex);

        UseEffect(() =>
        {
            SetApi?.Invoke(api);
            return null;
        }, SetApi);

        var node = TabsParts.Style(new Div
        {
            Ref = Ref,
            Role = Role.Region,
            Children = Children ?? new NodeList(),
        }, "carousel", "relative", Class, Rest);
        node.Attributes["aria-roledescription"] = "carousel";
        node.Attributes["data-orientation"] = TabsParts.Axis(Orientation);
        node.AriaLabel ??= "Carousel";
        if (Dir is { } dir) node.Attributes["dir"] = dir == Direction.Rtl ? "rtl" : "ltr";
        node.OnKeyDown = EventComposition.Chain(node.OnKeyDown, HandleKey);
        return Context.Provide(scope, node);
    }

    void SetIndex(int next)
    {
        if (_scope is not { } scope) return;
        int count = scope.Count;
        if (count <= 0) return;
        int normalized = ShadcnMath.Clamp(next, 0, scope.MaxIndex);
        if (normalized == scope.CurrentIndex) return;
        if (Index is null) scope.Index.Value = normalized;
        (IndexChanged + OnIndexChange)?.Invoke(normalized);
        if (Index is null) scope.NotifySelected();
    }

    void HandleKey(KeyEvent e)
    {
        if (e.DefaultPrevented || _scope is not { } scope) return;
        if (SidebarParts.IsEditableTarget(e.Target)) return;
        if (e.Key == "Home")
        {
            e.PreventDefault();
            scope.GoTo(0);
            return;
        }
        if (e.Key == "End")
        {
            e.PreventDefault();
            scope.GoTo(scope.MaxIndex);
            return;
        }
        bool vertical = Orientation == Orientation.Vertical;
        int direction = vertical
            ? e.Key switch
            {
                "ArrowDown" => 1,
                "ArrowUp" => -1,
                _ => 0,
            }
            : e.Key switch
            {
                "ArrowRight" => 1,
                "ArrowLeft" => -1,
                _ => 0,
            };
        if (direction == 0) return;
        if (!vertical && TabsParts.ResolveDirection(e.CurrentTarget, Dir) == Direction.Rtl) direction = -direction;
        e.PreventDefault();
        scope.Move(direction * scope.Step);
    }
}

public sealed partial class CarouselContent : Component
{
    readonly State<bool> _dragging = new(false);
    readonly Ref<Element> _innerRef = new();
    PointerDragSession<TimeSpan> _drag;
    CarouselScope? _scope;
    float _liveDragOffset;
    bool _rtl;

    public string? Class { get; set; }
    public string? OuterClass { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = _scope = Use<CarouselScope>();
        int index = scope.CurrentIndex;
        bool vertical = scope.Orientation == Orientation.Vertical;
        TryUse<DirectionScope>(out var dirScope);
        _rtl = scope.Dir == Direction.Rtl || (scope.Dir is null && dirScope?.Dir == Direction.Rtl);
        bool dragging = _dragging.Value;

        var inner = new Div
        {
            Ref = _innerRef,
            Children = Children ?? new NodeList(),
        };
        string trackClass = dragging
            ? (vertical ? "flex transition-none -mt-4 flex-col motion-reduce:transition-none" : "flex transition-none -ms-4 motion-reduce:transition-none")
            : (vertical ? "flex motion-safe:transition-transform motion-safe:duration-300 -mt-4 flex-col motion-reduce:transition-none"
                : "flex motion-safe:transition-transform motion-safe:duration-300 -ms-4 motion-reduce:transition-none");
        var innerAttrs = VisualPart.Attributes("carousel-track", trackClass, Class, Rest);
        innerAttrs["data-slot"] = null;
        inner.MergeAttributes(innerAttrs);
        double stepPct = 100.0 / Math.Max(1, scope.SlidesPerView);
        string pct = (index * stepPct).ToString("0.###", CultureInfo.InvariantCulture);
        string sign = !vertical && _rtl ? "" : "-";
        string axis = vertical ? "translateY(" : "translateX(";
        inner.Style = new StyleValue("transform:" + axis + sign + pct + "%);");

        var outer = TabsParts.Style(new Div { Ref = Ref, Children = [inner] },
            "carousel-content", "overflow-hidden select-none", OuterClass, null);
        outer.OnPointerDown = EventComposition.Chain(outer.OnPointerDown, HandlePointerDown);
        outer.OnPointerMove = EventComposition.Chain(outer.OnPointerMove, HandlePointerMove);
        outer.OnPointerUp = EventComposition.Chain(outer.OnPointerUp, HandlePointerUp);
        outer.OnPointerCancel = EventComposition.Chain(outer.OnPointerCancel, HandlePointerCancel);
        return outer;
    }

    protected override void OnUnmount()
    {
        _innerRef.Current?.SetStyleOverride("transform", null);
        _drag.End();
    }

    void HandlePointerDown(PointerEvent e)
    {
        if (e.DefaultPrevented || e.Button != PointerButtons.Left || _scope is not { Count: > 1 }) return;
        if (e.CurrentTarget is not Element host) return;
        for (var target = e.Target; target is not null && !ReferenceEquals(target, host); target = target.Parent)
            if (target.IsFocusable) return;
        _drag.Begin(host, e, e.Timestamp);
        _liveDragOffset = 0f;
        _dragging.Value = true;
    }

    void HandlePointerMove(PointerEvent e)
    {
        if (!_drag.IsActiveFor(e) || !_dragging.Peek() || _scope is null) return;
        bool vertical = _scope.Orientation == Orientation.Vertical;
        float delta = vertical ? e.Position.Y - _drag.StartPosition.Y : e.Position.X - _drag.StartPosition.X;
        _liveDragOffset = delta;
        if (_innerRef.Current is { } track)
        {
            double stepPct = 100.0 / Math.Max(1, _scope.SlidesPerView);
            string pct = (_scope.CurrentIndex * stepPct).ToString("0.###", CultureInfo.InvariantCulture);
            string sign = !vertical && _rtl ? "" : "-";
            string axis = vertical ? "translateY(" : "translateX(";
            track.SetStyleOverride("transform",
                axis + "calc(" + sign + pct + "% + " + delta.ToString("0.###", CultureInfo.InvariantCulture) + "px))");
        }
    }

    void HandlePointerUp(PointerEvent e)
    {
        if (!_drag.EndIfMatches(e, out var startTime)) return;
        float delta = _liveDragOffset;
        _liveDragOffset = 0f;
        _innerRef.Current?.SetStyleOverride("transform", null);
        _dragging.Value = false;
        if (_scope is not { Count: > 1 } scope || delta == 0f) return;

        bool vertical = scope.Orientation == Orientation.Vertical;
        double elapsedMs = Math.Max(1d, (e.Timestamp - startTime).TotalMilliseconds);
        float abs = Math.Abs(delta);
        if (abs < 40f && abs / elapsedMs <= 0.4f) return;
        int move = delta < 0f ? 1 : -1;
        if (!vertical && _rtl) move = -move;
        scope.Move(move * scope.Step);
    }

    void HandlePointerCancel(PointerEvent e)
    {
        if (!_drag.EndIfMatches(e)) return;
        _liveDragOffset = 0f;
        _innerRef.Current?.SetStyleOverride("transform", null);
        _dragging.Value = false;
    }
}

public sealed partial class CarouselItem : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    internal int SlideIndex { get; set; } = -1;
    internal int SlideCount { get; set; }

    protected override Node Build()
    {
        var scope = Use<CarouselScope>();
        _ = scope.CurrentIndex;
        bool vertical = scope.Orientation == Orientation.Vertical;
        var node = TabsParts.Style(new Div
        {
            Role = Role.Group,
            Children = Children ?? new NodeList(),
        }, "carousel-item",
            "min-w-0 shrink-0 grow-0 basis-full " + (vertical ? "pt-4" : "ps-4"), Class, Rest);
        node.Attributes["aria-roledescription"] = "slide";
        if (SlideCount > 0 && SlideIndex >= 0)
        {
            node.AriaLabel ??= (SlideIndex + 1).ToString(CultureInfo.InvariantCulture) + " of "
                + SlideCount.ToString(CultureInfo.InvariantCulture);
            node.Attributes["data-index"] = SlideIndex.ToString(CultureInfo.InvariantCulture);
        }
        return node;
    }
}

public sealed partial class CarouselPrevious : Component
{
    const string HorizontalClass = "absolute rounded-full top-1/2 -start-12 -translate-y-1/2";
    const string VerticalClass = "absolute rounded-full -top-12 left-1/2 -translate-x-1/2 rotate-90";

    public ButtonVariant Variant { get; set; } = ButtonVariant.Outline;
    public ButtonSize Size { get; set; } = ButtonSize.IconSm;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CarouselScope>();
        bool canScroll = scope.CanPrevious;
        bool vertical = scope.Orientation == Orientation.Vertical;

        var button = new UIButton { Disabled = !canScroll };
        button.Attributes["data-slot"] = "carousel-previous";
        button.MergeAttributes(Rest);
        button.Class = Tailwind.TailwindMerge.Cn(
            Button.VariantsClass(Variant, Size),
            vertical ? VerticalClass : HorizontalClass,
            button.Class.Text, Class);
        button.Attributes["data-slot"] = "carousel-previous";
        button.OnClick = EventComposition.Chain(button.OnClick, e =>
        {
            if (!e.DefaultPrevented && canScroll) scope.Move(-scope.Step);
        });
        button.Children.Add(SelectParts.Glyph(LucideIcons.ArrowLeft, "carousel-previous-icon",
            vertical ? "size-4" : "size-4 rtl:rotate-180"));
        button.Children.Add(HiddenLabel("Previous slide"));
        return button;
    }

    internal static Span HiddenLabel(string text)
    {
        var span = new Span(text) { Class = "sr-only" };
        span.Attributes["data-slot"] = "carousel-sr-only";
        return span;
    }
}

public sealed partial class CarouselNext : Component
{
    const string HorizontalClass = "absolute rounded-full top-1/2 -end-12 -translate-y-1/2";
    const string VerticalClass = "absolute rounded-full -bottom-12 left-1/2 -translate-x-1/2 rotate-90";

    public ButtonVariant Variant { get; set; } = ButtonVariant.Outline;
    public ButtonSize Size { get; set; } = ButtonSize.IconSm;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CarouselScope>();
        bool canScroll = scope.CanNext;
        bool vertical = scope.Orientation == Orientation.Vertical;

        var button = new UIButton { Disabled = !canScroll };
        button.Attributes["data-slot"] = "carousel-next";
        button.MergeAttributes(Rest);
        button.Class = Tailwind.TailwindMerge.Cn(
            Button.VariantsClass(Variant, Size),
            vertical ? VerticalClass : HorizontalClass,
            button.Class.Text, Class);
        button.Attributes["data-slot"] = "carousel-next";
        button.OnClick = EventComposition.Chain(button.OnClick, e =>
        {
            if (!e.DefaultPrevented && canScroll) scope.Move(scope.Step);
        });
        button.Children.Add(SelectParts.Glyph(LucideIcons.ArrowRight, "carousel-next-icon",
            vertical ? "size-4" : "size-4 rtl:rotate-180"));
        button.Children.Add(CarouselPrevious.HiddenLabel("Next slide"));
        return button;
    }
}

/// <summary>Optional dot indicators. Clicking a dot pages directly to that slide.</summary>
public sealed partial class CarouselDots : Component
{
    const string DotsClass = "absolute inset-x-0 bottom-2 flex items-center justify-center gap-1";

    readonly List<Ref<Element>> _dotRefs = new();

    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CarouselScope>();
        int pageCount = scope.Count <= 0 ? 0 : scope.MaxIndex + 1;
        if (pageCount <= 1) return new Fragment();
        int current = scope.CurrentIndex;
        while (_dotRefs.Count < pageCount) _dotRefs.Add(new Ref<Element>());

        var dots = TabsParts.Style(new Div(), "carousel-dots", DotsClass, Class, Rest);
        for (int i = 0; i < pageCount; i++)
        {
            int index = i;
            var dot = new UIButton { Ref = _dotRefs[i], TabIndex = i == current ? 0 : -1 };
            dot.Class = Tailwind.TailwindMerge.Cn("size-2 rounded-full border-0 p-0",
                i == current ? "bg-primary" : "bg-muted-foreground/30 hover:bg-muted-foreground/60");
            dot.Attributes["data-slot"] = "carousel-dot";
            dot.Attributes["data-index"] = i.ToString(CultureInfo.InvariantCulture);
            dot.Attributes["aria-current"] = i == current ? "true" : null;
            dot.AriaLabel = "Go to slide " + (i + 1).ToString(CultureInfo.InvariantCulture);
            dot.OnClick = EventComposition.Chain(dot.OnClick, e =>
            {
                if (!e.DefaultPrevented) scope.GoTo(index);
            });
            dot.OnKeyDown = EventComposition.Chain(dot.OnKeyDown, e =>
            {
                if (e.DefaultPrevented) return;
                bool rtl = TabsParts.ResolveDirection(e.CurrentTarget, scope.Dir) == Direction.Rtl;
                int? target = e.Key switch
                {
                    "ArrowRight" => StepTarget(index, rtl ? -1 : 1, pageCount, scope.Loop),
                    "ArrowLeft" => StepTarget(index, rtl ? 1 : -1, pageCount, scope.Loop),
                    "ArrowDown" => StepTarget(index, 1, pageCount, scope.Loop),
                    "ArrowUp" => StepTarget(index, -1, pageCount, scope.Loop),
                    "Home" => 0,
                    "End" => pageCount - 1,
                    _ => null,
                };
                if (target is not int next) return;
                e.PreventDefault();
                scope.GoTo(next);
                if (next >= 0 && next < _dotRefs.Count)
                    _dotRefs[next].Current?.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard });
            });
            dots.Children.Add(dot);
        }
        return dots;
    }

    static int StepTarget(int current, int delta, int pageCount, bool loop) =>
        loop ? ((current + delta) % pageCount + pageCount) % pageCount : ShadcnMath.Clamp(current + delta, 0, pageCount - 1);
}

internal sealed class CarouselScope
{
    internal CarouselScope(int initialIndex = 0) => Index = new(initialIndex);

    internal readonly State<int> Index;
    internal int Count;
    internal int SlidesPerView = 1;
    internal int SlidesToScroll = 1;
    internal bool Loop;
    internal Orientation Orientation;
    internal Direction? Dir;
    internal int? ControlledIndex;
    internal Action<int>? SetIndex;

    internal int Step => SlidesToScroll > 1 ? SlidesToScroll : 1;

    internal int MaxIndex => Count <= 0 ? 0 : Math.Max(0, Count - Math.Max(1, SlidesPerView));

    internal int CurrentIndex
    {
        get
        {
            int value = Index.Value;
            if (ControlledIndex is { } controlled) value = controlled;
            return Count <= 0 ? 0 : ShadcnMath.Clamp(value, 0, MaxIndex);
        }
    }

    // Embla disables looping when everything fits in one page, so a single page can never scroll.
    internal bool CanPrevious => Count > 0 && MaxIndex > 0 && (Loop || CurrentIndex > 0);
    internal bool CanNext => Count > 0 && MaxIndex > 0 && (Loop || CurrentIndex < MaxIndex);

    /// <summary>Raised after the selected snap changes (Embla's <c>select</c> event).</summary>
    internal event Action? Selected;

    int _lastSelected = -1;

    /// <summary>Raises <see cref="Selected"/> when the visible index differs from the last notified one.</summary>
    internal void NotifySelected()
    {
        int current = CurrentIndex;
        if (_lastSelected == current) return;
        bool first = _lastSelected < 0;
        _lastSelected = current;
        if (!first) Selected?.Invoke();
    }

    internal void Move(int delta)
    {
        if (Count <= 0) return;
        int max = MaxIndex;
        int pages = max + 1;
        int current = CurrentIndex;
        int next;
        if (Loop) next = ((current + delta) % pages + pages) % pages;
        else next = ShadcnMath.Clamp(current + delta, 0, max);
        SetIndex?.Invoke(next);
    }

    internal void GoTo(int index) => SetIndex?.Invoke(index);
}

internal static class CarouselTree
{
    internal static List<CarouselItem> CollectItems(NodeList? children)
    {
        var items = new List<CarouselItem>();
        Visit(children, items);
        return items;
    }

    static void Visit(NodeList? children, List<CarouselItem> items)
    {
        if (children is null) return;
        foreach (var child in children) Visit(child, items);
    }

    static void Visit(Node? node, List<CarouselItem> items)
    {
        switch (node)
        {
            case null:
                return;
            case CarouselItem item:
                items.Add(item);
                return;
            case CarouselContent content:
                Visit(content.Children, items);
                return;
            case Fragment fragment:
                Visit(fragment.Children, items);
                return;
            case ElementNode element:
                Visit(element.Children, items);
                return;
        }
    }
}
