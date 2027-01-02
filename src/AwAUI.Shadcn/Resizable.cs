using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Shadcn;

/// <summary>Lays out resizable panels along one axis and reports the resulting size percentages.</summary>
public sealed partial class ResizablePanelGroup : Component
{

    const string GroupClass = "flex h-full w-full aria-[orientation=vertical]:flex-col";

    readonly ResizableScope _scope = new();
    readonly Ref<Element> _element = new();

    public Orientation Orientation { get; set; }
    public Direction? Dir { get; set; }

    /// <summary>Controlled panel percentages. When null the group keeps its own sizes.</summary>
    public IReadOnlyList<double>? Sizes { get; set; }

    /// <summary>Receives every size change, whether from a drag, a key press or a reset.</summary>
    public Action<IReadOnlyList<double>>? SizesChanged { get; set; }
    public Action<IReadOnlyList<double>>? OnLayoutChange { get; set; }

    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool horizontal = Orientation == Orientation.Horizontal;
        var panels = new List<ResizablePanel>();
        var handles = new List<ResizableHandle>();
        ResizableTree.Collect(Children, panels, handles);

        var defaults = ComputeDefaults(panels);
        _scope.Panels = panels;
        _scope.Handles = handles;
        _scope.Orientation = Orientation;
        _scope.Dir = Dir;
        _scope.GroupRef = Ref ?? _element;
        _scope.Defaults = defaults;

        bool controlled = Sizes is not null;
        if (controlled)
        {
            _scope.SizesState = null;
            _scope.ControlledSizes = Normalize(Sizes!, panels.Count, defaults);
            _scope.SeedNotified(_scope.ControlledSizes);
        }
        else
        {
            _scope.ControlledSizes = null;
            if (_scope.SizesState is null || _scope.SizesState.Peek().Length != panels.Count)
            {
                _scope.SizesState = new State<double[]>(defaults);
                _scope.SeedNotified(defaults);
            }
        }
        _scope.Changed = next => (SizesChanged + OnLayoutChange)?.Invoke(next);

        // Controlled sizes live in props; bumping the revision rebuilds panels after the new value arrives.
        UseEffect(() =>
        {
            if (controlled)
            {
                if (_scope.ControlledSizes is { } next) _scope.NotifyIfChanged(next);
                _scope.Version.Value = _scope.Version.Value + 1;
            }
            return null;
        }, controlled, Sizes);

        var node = TabsParts.Style(new Div
        {
            Ref = Ref ?? _element,
            Children = Children ?? new NodeList(),
        }, "resizable-panel-group", GroupClass, Class, Rest);
        node.Attributes["data-orientation"] = TabsParts.Axis(Orientation);
        node.Attributes["aria-orientation"] = TabsParts.Axis(Orientation);
        if (Dir is { } dir) node.Attributes["dir"] = dir == Direction.Rtl ? "rtl" : "ltr";
        AppendStyle(node, "display:flex;min-width:0;min-height:0;box-sizing:border-box;"
            + (horizontal ? "flex-direction:row;" : "flex-direction:column;"));
        return Provide(_scope, node);
    }

    static double[] ComputeDefaults(List<ResizablePanel> panels)
    {
        int count = panels.Count;
        if (count == 0) return [];
        var sizes = new double[count];
        var mins = new double[count];
        var maxs = new double[count];
        var locked = new bool[count];
        double specified = 0;
        int unspecified = 0;

        for (int i = 0; i < count; i++)
        {
            var panel = panels[i];
            double collapsedSize = ShadcnMath.Clamp(panel.CollapsedSize, 0, 100);
            if (panel.Collapsible && panel.DefaultCollapsed)
            {
                mins[i] = collapsedSize;
                maxs[i] = collapsedSize;
                sizes[i] = collapsedSize;
                locked[i] = true;
                specified += collapsedSize;
                continue;
            }
            double min = ShadcnMath.Clamp(panel.MinSize, 0, 100);
            double max = panel.MaxSize <= 0 ? 100 : ShadcnMath.Clamp(panel.MaxSize, min, 100);
            mins[i] = min;
            maxs[i] = max;
            if (panel.DefaultSize is double size && size > 0)
            {
                sizes[i] = size;
                specified += size;
            }
            else
            {
                unspecified++;
            }
        }
        if (unspecified > 0)
        {
            double share = Math.Max(0, 100 - specified) / unspecified;
            for (int i = 0; i < count; i++)
                if (!locked[i] && !(sizes[i] > 0)) sizes[i] = share;
        }
        double sum = 0;
        foreach (double size in sizes) sum += size;
        if (sum <= 0)
        {
            for (int i = 0; i < count; i++) sizes[i] = 100.0 / count;
        }
        else if (Math.Abs(sum - 100) > 0.0001)
        {
            double lockedSum = 0;
            double freeSum = 0;
            for (int i = 0; i < count; i++)
            {
                if (locked[i]) lockedSum += sizes[i];
                else freeSum += sizes[i];
            }
            double targetFree = Math.Max(0, 100 - lockedSum);
            if (freeSum > 0)
            {
                double scale = targetFree / freeSum;
                for (int i = 0; i < count; i++)
                    if (!locked[i]) sizes[i] *= scale;
            }
            else
            {
                sizes = Normalize(sizes, count, sizes);
            }
        }

        // Enforce MinSize / MaxSize constraints while preserving total = 100 where feasible.
        for (int pass = 0; pass < count + 2; pass++)
        {
            double delta = 0;
            for (int i = 0; i < count; i++)
            {
                double clamped = ShadcnMath.Clamp(sizes[i], mins[i], maxs[i]);
                delta += clamped - sizes[i];
                sizes[i] = clamped;
            }
            if (Math.Abs(delta) < 0.0001) break;

            // Distribute -delta across panels with remaining slack in the needed direction.
            double totalSlack = 0;
            for (int i = 0; i < count; i++)
            {
                if (locked[i]) continue;
                double slack = delta > 0 ? Math.Max(0, sizes[i] - mins[i]) : Math.Max(0, maxs[i] - sizes[i]);
                totalSlack += slack;
            }
            if (totalSlack <= 0.0001) break;
            double amount = Math.Min(Math.Abs(delta), totalSlack);
            double ratio = amount / totalSlack;
            for (int i = 0; i < count; i++)
            {
                if (locked[i]) continue;
                if (delta > 0) sizes[i] -= Math.Max(0, sizes[i] - mins[i]) * ratio;
                else sizes[i] += Math.Max(0, maxs[i] - sizes[i]) * ratio;
            }
        }

        double finalSum = 0;
        for (int i = 0; i < count; i++) finalSum += sizes[i];
        return Math.Abs(finalSum - 100) <= 0.01 ? sizes : Normalize(sizes, count, sizes);
    }

    static double[] Normalize(IReadOnlyList<double> values, int count, double[] fallback)
    {
        var sizes = new double[count];
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            double value = i < values.Count ? values[i] : fallback[i];
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) value = 0;
            sizes[i] = value;
            sum += value;
        }
        if (sum <= 0)
        {
            for (int i = 0; i < count; i++) sizes[i] = count == 0 ? 0 : 100.0 / count;
            return sizes;
        }
        double scale = 100 / sum;
        for (int i = 0; i < count; i++) sizes[i] *= scale;
        return sizes;
    }

    internal static void AppendStyle(ElementNode node, string declarations)
    {
        if (string.IsNullOrEmpty(declarations)) return;
        string existing = node.Style.Text?.Trim().TrimEnd(';') ?? "";
        node.Style = new StyleValue(existing.Length == 0 ? declarations : existing + "; " + declarations);
    }
}

/// <summary>One pane of a <see cref="ResizablePanelGroup"/>.</summary>
public sealed partial class ResizablePanel : Component
{
    public double? DefaultSize { get; set; }
    public double MinSize { get; set; }
    public double MaxSize { get; set; } = 100;
    public bool Collapsible { get; set; }
    public double CollapsedSize { get; set; }
    public bool DefaultCollapsed { get; set; }
    public Action? OnCollapse { get; set; }
    public Action? OnExpand { get; set; }
    public Action<double>? OnResize { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    internal int PanelIndex { get; set; } = -1;

    protected override Node Build()
    {
        var scope = Use<ResizableScope>();
        _ = scope.Version.Value;
        double[] sizes = scope.Sizes;
        int index = PanelIndex;
        double size = index >= 0 && index < sizes.Length ? sizes[index] : 0;
        bool collapsed = Collapsible && size <= Math.Max(0, CollapsedSize) + 0.001;

        var node = TabsParts.Style(new Div { Ref = Ref, Children = Children ?? new NodeList() },
            "resizable-panel", "overflow-hidden", Class, Rest);
        ResizablePanelGroup.AppendStyle(node,
            (size <= 0.001 ? "flex:0 0 0%;" : "flex:" + F(size) + " 1 0%;") +
            "min-width:0;min-height:0;box-sizing:border-box;" +
            (size <= 0.001 ? "overflow:hidden;" : ""));
        node.Attributes["data-size"] = F(size);
        node.Attributes["data-collapsed"] = collapsed ? "true" : null;
        return node;
    }

    internal static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>The draggable divider between two panes. Arrow keys resize; Enter toggles collapse; a double click restores the defaults.</summary>
public sealed partial class ResizableHandle : Component
{
    const string HandleClass =
        "relative flex w-px items-center justify-center bg-border after:absolute after:inset-y-0 after:left-1/2 " +
        "after:w-1 after:-translate-x-1/2 focus-visible:ring-1 focus-visible:ring-ring focus-visible:ring-offset-1 " +
        "focus-visible:outline-hidden aria-[orientation=horizontal]:h-px aria-[orientation=horizontal]:w-full " +
        "aria-[orientation=horizontal]:after:left-0 aria-[orientation=horizontal]:after:h-1 " +
        "aria-[orientation=horizontal]:after:w-full aria-[orientation=horizontal]:after:translate-x-0 " +
        "aria-[orientation=horizontal]:after:-translate-y-1/2 [&[aria-orientation=horizontal]>div]:rotate-90 " +
        "data-[resize-handle-active]:bg-primary transition-colors";

    readonly Ref<Element> _element = new();
    readonly State<bool> _active = new(false);
    readonly State<bool> _hovered = new(false);
    PointerDragSession<double[]> _drag;
    bool _hasLastDown;
    double _lastDownMs;
    Point _lastDownPosition;

    public bool WithHandle { get; set; }
    public bool Disabled { get; set; }
    public double KeyboardResizeBy { get; set; } = 10;
    public Action<bool>? OnDragging { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    internal int BoundaryIndex { get; set; } = -1;

    protected override Node Build()
    {
        var scope = Use<ResizableScope>();
        _ = scope.Version.Value;
        double[] sizes = scope.Sizes;
        bool horizontal = scope.Orientation == Orientation.Horizontal;
        int boundary = BoundaryIndex;
        bool valid = boundary >= 0 && boundary + 1 < sizes.Length;
        bool disabled = Disabled || !valid;

        var node = TabsParts.Style(new Div
        {
            Role = Role.Separator,
            TabIndex = disabled ? null : 0,
            Ref = Ref ?? _element,
            Children = new NodeList(),
        }, "resizable-handle", HandleClass, Class, Rest);

        node.Attributes["aria-orientation"] = horizontal ? "vertical" : "horizontal";
        if (valid)
        {
            var (lower, upper, _) = BoundaryBounds(scope, boundary, sizes);
            node.Attributes["aria-valuemin"] = Math.Round(Math.Max(0, lower)).ToString(CultureInfo.InvariantCulture);
            node.Attributes["aria-valuemax"] = Math.Round(Math.Min(100, upper)).ToString(CultureInfo.InvariantCulture);
            node.Attributes["aria-valuenow"] = Math.Round(sizes[boundary]).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            node.Attributes["aria-valuemin"] = "0";
            node.Attributes["aria-valuemax"] = "100";
            node.Attributes["aria-valuenow"] = "0";
        }
        node.Attributes["data-disabled"] = disabled ? "true" : null;
        bool active = _active.Value;
        bool hovered = _hovered.Value;
        if (active) node.Attributes["data-resize-handle-active"] = "pointer";
        node.Attributes["data-resize-handle-state"] = active ? "drag" : hovered ? "hover" : "inactive";
        if (disabled) node.Attributes["aria-disabled"] = "true";
        node.AriaLabel ??= "Resize panels";
        ResizablePanelGroup.AppendStyle(node,
            "flex:0 0 1px;position:relative;touch-action:none;box-sizing:border-box;"
            + (disabled ? "cursor:default;" : horizontal ? "cursor:col-resize;" : "cursor:row-resize;"));

        if (WithHandle)
        {
            var grip = new Div
            {
                Class = horizontal
                    ? "z-10 flex h-4 w-3 items-center justify-center rounded-xs border bg-border"
                    : "z-10 flex h-3 w-4 items-center justify-center rounded-xs border bg-border",
            };
            grip.Children.Add(SelectParts.Glyph(LucideIcons.GripVertical, "resizable-handle-icon", "size-2.5"));
            node.Children.Add(grip);
        }
        node.Children.AddRange(Children);

        if (!disabled)
        {
            node.OnPointerEnter = EventComposition.Chain(node.OnPointerEnter, _ => _hovered.Value = true);
            node.OnPointerLeave = EventComposition.Chain(node.OnPointerLeave, _ => _hovered.Value = false);
            node.OnPointerDown = EventComposition.Chain(node.OnPointerDown, e => PointerDown(scope, e, horizontal));
            node.OnPointerMove = EventComposition.Chain(node.OnPointerMove, e => PointerMove(scope, e, horizontal));
            node.OnPointerUp = EventComposition.Chain(node.OnPointerUp, e =>
            {
                if (_drag.EndIfMatches(e)) SetDragging(false);
            });
            node.OnPointerCancel = EventComposition.Chain(node.OnPointerCancel, _ =>
            {
                _drag.End();
                SetDragging(false);
            });
            node.OnKeyDown = EventComposition.Chain(node.OnKeyDown, e => KeyDown(scope, e, horizontal));
        }
        return node;
    }

    protected override void OnUnmount()
    {
        _drag.End();
        if (_active.Peek()) SetDragging(false);
    }

    void SetDragging(bool dragging)
    {
        if (_active.Peek() == dragging) return;
        _active.Value = dragging;
        OnDragging?.Invoke(dragging);
    }

    void PointerDown(ResizableScope scope, PointerEvent e, bool horizontal)
    {
        if (e.DefaultPrevented || e.Button != PointerButtons.Left) return;
        double now = e.Timestamp.TotalMilliseconds;
        bool doubleClick = _hasLastDown && now - _lastDownMs <= 400
            && Math.Abs(e.Position.X - _lastDownPosition.X) <= 4
            && Math.Abs(e.Position.Y - _lastDownPosition.Y) <= 4;
        _hasLastDown = true;
        _lastDownMs = now;
        _lastDownPosition = e.Position;
        e.PreventDefault();
        if (doubleClick)
        {
            scope.Reset();
            return;
        }

        if (e.CurrentTarget is not { IsDisabled: false } handle) return;
        _drag.Begin(handle, e, (double[])scope.Sizes.Clone());
        SetDragging(true);
        _ = horizontal;
    }

    void PointerMove(ResizableScope scope, PointerEvent e, bool horizontal)
    {
        if (!_drag.IsActiveFor(e) || scope.GroupElement is not { } group) return;
        var startSizes = _drag.State;
        if (startSizes.Length < 2 || BoundaryIndex < 0 || BoundaryIndex + 1 >= startSizes.Length) return;
        var rect = group.BoundingRect;
        double extent = horizontal ? rect.Width : rect.Height;
        if (!(extent > 0)) return;
        var start = _drag.StartPosition;
        double delta = horizontal ? e.Position.X - start.X : e.Position.Y - start.Y;
        if (horizontal && scope.IsRtl(group)) delta = -delta;
        double desired = startSizes[BoundaryIndex] + delta / extent * 100;
        ApplyBoundary(scope, BoundaryIndex, desired);
    }

    void KeyDown(ResizableScope scope, KeyEvent e, bool horizontal)
    {
        if (e.DefaultPrevented || e.Modifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        int boundary = BoundaryIndex;
        double[] sizes = scope.Sizes;
        if (boundary < 0 || boundary + 1 >= sizes.Length) return;

        if (e.Key == "Enter" && e.Modifiers == KeyModifiers.None)
        {
            if (ToggleCollapse(scope, boundary, sizes)) e.PreventDefault();
            return;
        }

        var (lower, upper, total) = BoundaryBounds(scope, boundary, sizes);
        double baseStep = KeyboardResizeBy > 0 ? KeyboardResizeBy : 10;
        double step = e.Modifiers == KeyModifiers.Shift ? baseStep : baseStep * 0.5;

        double? desired = e.Key switch
        {
            "Home" => lower,
            "End" => upper,
            _ => DirectionStep(scope, e.Key, horizontal) switch
            {
                0 => null,
                int sign => ComputeKeyboardTarget(scope, boundary, sizes, total, sign, step),
            },
        };
        if (desired is not { } value) return;
        e.PreventDefault();
        ApplyBoundary(scope, boundary, value);
    }

    static double ComputeKeyboardTarget(ResizableScope scope, int boundary, double[] sizes, double total, int sign, double step)
    {
        var left = scope.Panels[boundary];
        var right = scope.Panels[boundary + 1];
        double collapsedLeft = Math.Max(0, left.CollapsedSize);
        double minLeft = Math.Max(collapsedLeft, Math.Max(0, left.MinSize));
        double collapsedRight = Math.Max(0, right.CollapsedSize);
        double minRight = Math.Max(collapsedRight, Math.Max(0, right.MinSize));

        if (sign > 0 && left.Collapsible && minLeft > collapsedLeft && sizes[boundary] <= collapsedLeft + 0.001)
            return Math.Max(minLeft, sizes[boundary] + step);
        if (sign < 0 && right.Collapsible && minRight > collapsedRight && sizes[boundary + 1] <= collapsedRight + 0.001)
            return Math.Min(total - minRight, sizes[boundary] - step);
        return ShadcnMath.Clamp(sizes[boundary] + sign * step, 0, total);
    }

    static bool ToggleCollapse(ResizableScope scope, int boundary, double[] sizes)
    {
        var left = scope.Panels[boundary];
        var right = scope.Panels[boundary + 1];
        var (lower, upper, total) = BoundaryBounds(scope, boundary, sizes);

        if (left.Collapsible)
        {
            double collapsedLeft = Math.Max(0, left.CollapsedSize);
            double minLeft = Math.Max(collapsedLeft, Math.Max(0, left.MinSize));
            bool isCollapsed = sizes[boundary] <= collapsedLeft + 0.001;
            if (isCollapsed)
            {
                double fallback = boundary < scope.Defaults.Length ? scope.Defaults[boundary] : minLeft;
                double restored = scope.ExpandedSizes.TryGetValue(boundary, out double prev) && prev > collapsedLeft + 0.001
                    ? prev
                    : Math.Max(minLeft, left.DefaultSize ?? fallback);
                ApplyBoundaryDirect(scope, boundary, ShadcnMath.Clamp(restored, Math.Max(minLeft, lower), upper));
            }
            else
            {
                scope.ExpandedSizes[boundary] = sizes[boundary];
                ApplyBoundaryDirect(scope, boundary, ShadcnMath.Clamp(collapsedLeft, lower, upper));
            }
            return true;
        }
        if (right.Collapsible)
        {
            double collapsedRight = Math.Max(0, right.CollapsedSize);
            double minRight = Math.Max(collapsedRight, Math.Max(0, right.MinSize));
            bool isCollapsed = sizes[boundary + 1] <= collapsedRight + 0.001;
            if (isCollapsed)
            {
                double fallback = boundary + 1 < scope.Defaults.Length ? scope.Defaults[boundary + 1] : minRight;
                double restored = scope.ExpandedSizes.TryGetValue(boundary + 1, out double prev) && prev > collapsedRight + 0.001
                    ? prev
                    : Math.Max(minRight, right.DefaultSize ?? fallback);
                double desiredLeft = total - Math.Max(minRight, restored);
                ApplyBoundaryDirect(scope, boundary, ShadcnMath.Clamp(desiredLeft, lower, Math.Min(total - minRight, upper)));
            }
            else
            {
                scope.ExpandedSizes[boundary + 1] = sizes[boundary + 1];
                ApplyBoundaryDirect(scope, boundary, ShadcnMath.Clamp(total - collapsedRight, lower, upper));
            }
            return true;
        }
        return false;
    }

    static int DirectionStep(ResizableScope scope, string key, bool horizontal)
    {
        if (horizontal)
        {
            bool rtl = scope.IsRtl(scope.GroupElement);
            return key switch
            {
                "ArrowRight" => rtl ? -1 : 1,
                "ArrowLeft" => rtl ? 1 : -1,
                _ => 0,
            };
        }
        return key switch
        {
            "ArrowDown" => 1,
            "ArrowUp" => -1,
            _ => 0,
        };
    }

    static void ApplyBoundary(ResizableScope scope, int boundary, double desiredLeft)
    {
        double[] sizes = scope.Sizes;
        if (boundary < 0 || boundary + 1 >= sizes.Length) return;
        var (lower, upper, total) = BoundaryBounds(scope, boundary, sizes);
        var leftPanel = scope.Panels[boundary];
        var rightPanel = scope.Panels[boundary + 1];

        double collapsedLeft = Math.Max(0, leftPanel.CollapsedSize);
        double minLeft = Math.Max(collapsedLeft, Math.Max(0, leftPanel.MinSize));
        double maxLeft = MaxSizeOf(scope, boundary);
        double collapsedRight = Math.Max(0, rightPanel.CollapsedSize);
        double minRight = Math.Max(collapsedRight, Math.Max(0, rightPanel.MinSize));
        double maxRight = MaxSizeOf(scope, boundary + 1);

        double left = desiredLeft;
        if (leftPanel.Collapsible && minLeft > collapsedLeft && left < minLeft)
        {
            double midpoint = (minLeft + collapsedLeft) * 0.5;
            left = left < midpoint && collapsedLeft >= total - maxRight - 0.001 ? collapsedLeft : minLeft;
        }
        double right = total - left;
        if (rightPanel.Collapsible && minRight > collapsedRight && right < minRight)
        {
            double midpoint = (minRight + collapsedRight) * 0.5;
            right = right < midpoint && collapsedRight >= total - maxLeft - 0.001 ? collapsedRight : minRight;
            left = total - right;
        }

        left = ShadcnMath.Clamp(left, Math.Max(0, lower), Math.Min(total, upper));
        if (leftPanel.Collapsible && left > collapsedLeft + 0.001) scope.ExpandedSizes[boundary] = left;
        if (rightPanel.Collapsible && total - left > collapsedRight + 0.001) scope.ExpandedSizes[boundary + 1] = total - left;
        ApplyBoundaryDirect(scope, boundary, left);
    }

    static void ApplyBoundaryDirect(ResizableScope scope, int boundary, double left)
    {
        double[] sizes = scope.Sizes;
        double total = sizes[boundary] + sizes[boundary + 1];
        left = ShadcnMath.Clamp(left, 0, total);
        var next = (double[])sizes.Clone();
        next[boundary] = left;
        next[boundary + 1] = total - left;
        scope.Apply(next);
    }

    static (double Lower, double Upper, double Total) BoundaryBounds(ResizableScope scope, int boundary, double[] sizes)
    {
        double total = sizes[boundary] + sizes[boundary + 1];
        double minLeft = MinSizeOf(scope, boundary);
        double maxLeft = MaxSizeOf(scope, boundary);
        double minRight = MinSizeOf(scope, boundary + 1);
        double maxRight = MaxSizeOf(scope, boundary + 1);
        double lower = Math.Max(minLeft, total - maxRight);
        double upper = Math.Min(maxLeft, total - minRight);
        if (upper < lower)
        {
            double middle = (lower + upper) / 2;
            lower = upper = middle;
        }
        return (lower, upper, total);
    }

    static double MinSizeOf(ResizableScope scope, int index)
    {
        if (index < 0 || index >= scope.Panels.Count) return 0;
        var panel = scope.Panels[index];
        return panel.Collapsible ? Math.Max(0, panel.CollapsedSize) : Math.Max(0, panel.MinSize);
    }

    static double MaxSizeOf(ResizableScope scope, int index)
    {
        if (index < 0 || index >= scope.Panels.Count) return 100;
        var panel = scope.Panels[index];
        double effectiveMin = Math.Max(MinSizeOf(scope, index), Math.Max(0, panel.MinSize));
        return panel.MaxSize <= 0 ? 100 : Math.Max(effectiveMin, panel.MaxSize);
    }
}

internal sealed class ResizableScope
{
    internal Orientation Orientation;
    internal Direction? Dir;
    internal Ref<Element>? GroupRef;
    internal List<ResizablePanel> Panels = new();
    internal List<ResizableHandle> Handles = new();
    internal Dictionary<int, double> ExpandedSizes = new();
    internal double[] Defaults = [];
    internal State<double[]>? SizesState;
    internal double[]? ControlledSizes;
    internal double[]? LastNotifiedSizes;
    internal readonly State<long> Version = new(0);
    internal Action<double[]>? Changed;

    internal Element? GroupElement => GroupRef?.Current;

    internal double[] Sizes => ControlledSizes ?? SizesState?.Value ?? Defaults;

    internal bool IsRtl(Element? element) =>
        Dir == Direction.Rtl || (Dir is null && TabsParts.ResolveDirection(element, null) == Direction.Rtl);

    internal void SeedNotified(double[] sizes)
    {
        if (LastNotifiedSizes is null || LastNotifiedSizes.Length != sizes.Length)
            LastNotifiedSizes = (double[])sizes.Clone();
    }

    internal void NotifyIfChanged(double[] next)
    {
        var prev = LastNotifiedSizes;
        LastNotifiedSizes = (double[])next.Clone();
        if (prev is null) return;
        int count = Math.Min(Panels.Count, Math.Min(prev.Length, next.Length));
        for (int i = 0; i < count; i++)
        {
            var panel = Panels[i];
            double before = prev[i];
            double after = next[i];
            if (Math.Abs(after - before) > 0.0001)
                panel.OnResize?.Invoke(after);
            if (panel.Collapsible)
            {
                double threshold = Math.Max(0, panel.CollapsedSize) + 0.001;
                bool wasCollapsed = before <= threshold;
                bool isCollapsed = after <= threshold;
                if (!wasCollapsed && isCollapsed) panel.OnCollapse?.Invoke();
                else if (wasCollapsed && !isCollapsed) panel.OnExpand?.Invoke();
            }
        }
    }

    internal void Apply(double[] sizes)
    {
        if (ControlledSizes is null && SizesState is not null) SizesState.Value = sizes;
        NotifyIfChanged(sizes);
        Changed?.Invoke(sizes);
    }

    internal void Reset() => Apply((double[])Defaults.Clone());
}

internal static class ResizableTree
{
    internal static void Collect(NodeList? children, List<ResizablePanel> panels, List<ResizableHandle> handles)
    {
        if (children is null) return;
        foreach (var child in children) Visit(child, panels, handles);
    }

    static void Visit(Node? node, List<ResizablePanel> panels, List<ResizableHandle> handles)
    {
        switch (node)
        {
            case null:
                return;
            case ResizablePanel panel:
                panel.PanelIndex = panels.Count;
                panels.Add(panel);
                return;
            case ResizableHandle handle:
                handle.BoundaryIndex = panels.Count - 1;
                handles.Add(handle);
                return;
            case Fragment fragment:
                Collect(fragment.Children, panels, handles);
                return;
            case ElementNode element:
                Collect(element.Children, panels, handles);
                return;
        }
    }
}
