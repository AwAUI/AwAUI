using AwAUI.Layout;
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

        string overflow = effectiveOrientation switch
        {
            ScrollAreaOrientation.Horizontal => "overflow-x-auto overflow-y-hidden",
            ScrollAreaOrientation.Both => "overflow-auto",
            _ => "overflow-x-hidden overflow-y-auto",
        };
        var viewport = TabsParts.Style(
            new Div { ScrollController = ScrollController ?? _controller, TabIndex = 0, Children = viewportChildren },
            "scroll-area-viewport",
            "size-full min-h-0 min-w-0 rounded-[inherit] outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50 transition-[color,box-shadow] focus-visible:outline-1 " + overflow,
            ViewportClass, null);
        var rootChildren = new NodeList { viewport };
        foreach (var bar in bars) rootChildren.Add(bar);

        var root = TabsParts.Style(new Div { Children = rootChildren }, "scroll-area", "relative overflow-hidden", Class, Rest);
        root.Attributes["data-type"] = Type.ToString().ToLowerInvariant();
        TabsParts.DirectionAttribute(root, Dir);
        return root;
    }
}

/// <summary>
/// Declarative shadcn <c>ScrollBar</c> part matching Radix ScrollArea composition. Placing a horizontal
/// <see cref="ScrollBar"/> inside a <see cref="ScrollArea"/> enables horizontal scrolling automatically.
/// </summary>
public sealed partial class ScrollBar : Component
{
    const string BaseClass = "pointer-events-none flex touch-none p-px transition-colors select-none";
    const string VerticalClass = "h-full w-2.5 border-l border-l-transparent";
    const string HorizontalClass = "h-2.5 flex-col border-t border-t-transparent";

    public ScrollAreaOrientation Orientation { get; set; } = ScrollAreaOrientation.Vertical;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool horizontal = Orientation == ScrollAreaOrientation.Horizontal;
        var thumb = TabsParts.Style(new Div(), "scroll-area-thumb", "relative flex-1 rounded-full bg-border/60", null, null);
        var bar = TabsParts.Style(new Div { Children = [thumb] }, "scroll-area-scrollbar",
            BaseClass + " " + (horizontal ? HorizontalClass : VerticalClass), Class, Rest);
        bar.Attributes["data-orientation"] = horizontal ? "horizontal" : "vertical";
        bar.Attributes["aria-hidden"] = "true";
        return bar;
    }
}
