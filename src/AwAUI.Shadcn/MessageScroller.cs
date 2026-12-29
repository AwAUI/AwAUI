using System;
using AwAUI.Icons.Lucide;
using AwAUI.Tailwind;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;

namespace AwAUI.Shadcn;

/// <summary>Edge a <see cref="MessageScrollerButton"/> jumps to.</summary>
public enum MessageScrollerDirection { Start, End }

/// <summary>
/// Shared state of one message scroller: the viewport's <see cref="ScrollController"/>, whether it is at either edge, and
/// whether new content should keep the view pinned to the end.
/// </summary>
internal sealed class MessageScrollerScope
{
    internal readonly State<bool> AtEnd = new(true);
    internal readonly State<bool> AtStart = new(true);
    internal readonly ScrollController Controller = new();

    /// <summary>True while the user is (or starts) at the end; new content then follows it.</summary>
    internal bool Follow = true;

    internal bool AutoFollow = true;

    internal void Sync(bool updateFollow = true)
    {
        double max = Controller.MaxOffset.Y;
        double offset = Controller.Offset.Y;
        bool atEnd = max - offset <= 1;
        if (updateFollow) Follow = atEnd;
        AtEnd.Value = atEnd;
        AtStart.Value = offset <= 1;
    }
}

/// <summary>
/// Provides the scroll state shared by <see cref="MessageScrollerViewport"/>, <see cref="MessageScrollerItem"/> and
/// <see cref="MessageScrollerButton"/>. When <see cref="AutoFollow"/> is true, content appended while the viewport is at the
/// end keeps the view pinned to the end.
/// </summary>
public sealed partial class MessageScrollerProvider : Component
{
    readonly MessageScrollerScope _scope = new();

    public bool AutoFollow { get; set; } = true;
    public NodeList? Children { get; set; }

    protected override Node Build()
    {
        _scope.AutoFollow = AutoFollow;
        return Provide(_scope, new Fragment(Children ?? new NodeList()));
    }
}

/// <summary>A scroll container that can follow content appended at the end.</summary>
public sealed partial class MessageScroller : Component
{
    MessageScrollerScope? _own;

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var root = StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "message-scroller",
            "group/message-scroller relative flex size-full min-h-0 flex-col overflow-hidden", Class, Rest);
        // The provider is optional: a bare MessageScroller still shares one scope between its parts.
        if (TryUse<MessageScrollerScope>(out _)) return root;
        if (_own is null) _own = new MessageScrollerScope();
        return Provide(_own, root);
    }
}

/// <summary>The scrollable viewport. It owns the scroll controller and tracks whether it is at either edge.</summary>
public sealed partial class MessageScrollerViewport : Component
{
    const string ViewportClass =
        "size-full min-h-0 min-w-0 scroll-fade-b scrollbar-thin scrollbar-gutter-stable overflow-y-auto " +
        "overscroll-contain contain-content data-autoscrolling:scrollbar-none data-pending-scroll:invisible";

    MessageScrollerScope _scope = null!;
    double _lastMax;

    /// <summary>Access the viewport's scroll controller for custom jump and history controls.</summary>
    public Ref<Element>? Ref { get; set; }
    /// <summary>Reports the viewport's current position after its follow state is updated.</summary>
    public Action<ScrollEvent>? OnScroll { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        _scope = Use<MessageScrollerScope>();
        var viewport = StaticParts.Style(
            new Div { ScrollController = _scope.Controller, Ref = Ref, TabIndex = 0, Children = Children ?? new NodeList() },
            "message-scroller-viewport", ViewportClass, Class, Rest);
        // Content growth (or the first layout) is the only reason to follow; a user scroll updates Follow through Scrolled.
        UseEffect(() =>
        {
            Root?.RequestAfterLayout(FollowToEnd);
            return null;
        }, Children, _scope.AutoFollow);
        return viewport;
    }

    protected override void OnMount()
    {
        _scope.Controller.Scrolled += OnScrolled;
        if (Root is not null) Root.LayoutCompleted += OnLayoutCompleted;
    }

    protected override void OnUnmount()
    {
        _scope.Controller.Scrolled -= OnScrolled;
        if (Root is not null) Root.LayoutCompleted -= OnLayoutCompleted;
    }

    void OnScrolled(ScrollEvent e)
    {
        _scope.Sync();
        OnScroll?.Invoke(e);
    }

    void OnLayoutCompleted(UIRoot root)
    {
        // Content can also grow without this viewport rebuilding (a streaming message with its own state). Follow that
        // growth too, unless the user is actively scrolling or has scrolled away from the end.
        var controller = _scope.Controller;
        double max = controller.MaxOffset.Y;
        bool grew = max > _lastMax + 0.5;
        _lastMax = max;
        if (grew && _scope.AutoFollow && _scope.Follow && !controller.IsScrolling && max - controller.Offset.Y > 0.5)
        {
            controller.JumpTo(controller.Offset.X, max);
            _scope.Sync();
            return;
        }
        _scope.Sync(updateFollow: false);
    }

    void FollowToEnd()
    {
        var controller = _scope.Controller;
        if (_scope.AutoFollow && _scope.Follow)
        {
            double max = controller.MaxOffset.Y;
            if (max - controller.Offset.Y > 0.5) controller.JumpTo(controller.Offset.X, max);
        }
        _lastMax = controller.MaxOffset.Y;
        _scope.Sync();
    }
}

/// <summary>Vertical stack of <see cref="MessageScrollerItem"/>s.</summary>
public sealed partial class MessageScrollerContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() },
        "message-scroller-content", "flex h-max min-h-full flex-col gap-8", Class, Rest);
}

/// <summary>One message. Enable <see cref="ScrollAnchor"/> to anchor the view to this item.</summary>
public sealed partial class MessageScrollerItem : Component
{
    public bool ScrollAnchor { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        // 官方用 [contain-intrinsic-size:auto_10rem] [content-visibility:auto] 做渲染性能提示；
        // AwAUI 的 CSS 引擎不实现 containment，保留这些声明只会产生 AW2002 且没有视觉效果，故省略。
        var item = StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "message-scroller-item",
            "min-w-0 shrink-0", Class, Rest);
        if (ScrollAnchor) item.Attributes["data-scroll-anchor"] = "";
        return item;
    }
}

/// <summary>Jumps to the start or end of the viewport and is only active while there is somewhere to jump to.</summary>
public sealed partial class MessageScrollerButton : Component
{
    const string DefaultClass =
        "absolute inset-s-1/2 -translate-x-1/2 border-border bg-background text-foreground " +
        "transition-[translate,scale,opacity] duration-200 hover:bg-muted hover:text-foreground " +
        "data-[active=false]:pointer-events-none data-[active=false]:scale-95 data-[active=false]:opacity-0 " +
        "data-[active=false]:duration-400 data-[active=false]:ease-[cubic-bezier(0.7,0,0.84,0)] " +
        "data-[active=true]:translate-y-0 data-[active=true]:scale-100 data-[active=true]:opacity-100 " +
        "data-[active=true]:ease-[cubic-bezier(0.23,1,0.32,1)] " +
        "data-[direction=end]:bottom-4 data-[direction=end]:data-[active=false]:translate-y-full " +
        "data-[direction=start]:top-4 data-[direction=start]:data-[active=false]:-translate-y-full " +
        "rtl:translate-x-1/2 " +
        "data-[direction=start]:[&_svg]:rotate-180";

    MessageScrollerScope _scope = null!;

    public MessageScrollerDirection Direction { get; set; } = MessageScrollerDirection.End;
    public ButtonVariant? Variant { get; set; }
    public ButtonSize? Size { get; set; }
    /// <summary>When true (default), animates scrolling smoothly unless reduced motion is active.</summary>
    public bool Smooth { get; set; } = true;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        _scope = Use<MessageScrollerScope>();
        bool active = Direction == MessageScrollerDirection.End ? !_scope.AtEnd.Value : !_scope.AtStart.Value;
        var variant = Variant ?? ButtonVariant.Secondary;
        var size = Size ?? ButtonSize.IconSm;

        var button = new UIButton
        {
            Disabled = false,
            TabIndex = active ? 0 : -1,
            Children = Children ?? DefaultChildren(),
        };
        var classes = TailwindMerge.Cn(Button.VariantsClass(variant, size), DefaultClass);
        var node = TabsParts.Style(button, "message-scroller-button", classes, Class, Rest);
        node.Attributes["type"] = "button";
        node.Attributes["data-direction"] = Direction == MessageScrollerDirection.Start ? "start" : "end";
        node.Attributes["data-variant"] = variant switch
        {
            ButtonVariant.Destructive => "destructive",
            ButtonVariant.Outline => "outline",
            ButtonVariant.Secondary => "secondary",
            ButtonVariant.Ghost => "ghost",
            ButtonVariant.Link => "link",
            _ => "default",
        };
        node.Attributes["data-size"] = size switch
        {
            ButtonSize.Xs => "xs",
            ButtonSize.Sm => "sm",
            ButtonSize.Lg => "lg",
            ButtonSize.Icon => "icon",
            ButtonSize.IconXs => "icon-xs",
            ButtonSize.IconSm => "icon-sm",
            ButtonSize.IconLg => "icon-lg",
            _ => "default",
        };
        node.Attributes["data-active"] = TabsParts.Bool(active);

        TabsParts.Activate(button, () =>
        {
            var controller = _scope.Controller;
            bool toEnd = Direction == MessageScrollerDirection.End;
            _scope.Follow = toEnd;
            double targetY = toEnd ? controller.MaxOffset.Y : 0;
            bool reducedMotion = Root?.RootElement.GetAttribute("data-aw-reduced-motion") == "true"
                || (Root?.Pipeline is RenderPipeline pipeline && pipeline.StyleEngine.Environment.Media.PrefersReducedMotion);
            if (Smooth && Root?.Clock is not null && !reducedMotion)
                _ = controller.ScrollTo(controller.Offset.X, targetY);
            else
                controller.JumpTo(controller.Offset.X, targetY);
        });
        return node;
    }

    NodeList DefaultChildren()
    {
        var glyph = StaticParts.Glyph(LucideIcons.ArrowDown, "size-4");
        glyph.Attributes["data-slot"] = "message-scroller-button-icon";
        var text = new Span(Direction == MessageScrollerDirection.Start ? "Scroll to start" : "Scroll to end")
        {
            Class = "sr-only",
        };
        return new NodeList { glyph, text };
    }
}
