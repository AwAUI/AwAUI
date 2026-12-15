using AwAUI.Layout;
using AwAUI.UI;

namespace AwAUI.Shadcn;

internal sealed record DirectionScope(Direction? Dir);

/// <summary>
/// Sets the writing direction for its subtree through a <c>dir</c> attribute and a context scope so portaled
/// overlays (<see cref="Dialog"/>, <see cref="AlertDialog"/>, <see cref="Sheet"/>, <see cref="Drawer"/>)
/// inherit the enclosing direction. The wrapper keeps <c>display: contents</c> so it does not affect layout,
/// and stays mounted even when <see cref="Dir"/> is null so children keep their identity.
/// </summary>
public sealed partial class DirectionProvider : Component
{
    /// <summary>Writing direction of the subtree. Null leaves the inherited direction untouched.</summary>
    public Direction? Dir { get; set; }

    public string? Class { get; set; }

    public NodeList? Children { get; set; }

    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    internal static Direction? ResolveDirection(DirectionScope? scope, Element? trigger = null, Element? rootElement = null)
    {
        if (scope?.Dir is Direction scoped) return scoped;
        if (FindDirection(trigger) is Direction fromTrigger) return fromTrigger;
        if (FindDirection(rootElement) is Direction fromRoot) return fromRoot;
        return null;
    }

    internal static Direction? ResolveDirection(DirectionScope? scope, Element? trigger, UIRoot? root) =>
        ResolveDirection(scope, trigger, root?.RootElement);

    internal static void ApplyInheritedDirection(DirectionScope? scope, AttributeDictionary attributes, Element? trigger = null) =>
        ApplyInheritedDirection(scope, attributes, trigger, (Element?)null);

    internal static void ApplyInheritedDirection(DirectionScope? scope, AttributeDictionary attributes, Element? trigger, Element? rootElement)
    {
        if (attributes["dir"] is not null) return;
        if (ResolveDirection(scope, trigger, rootElement) is Direction resolved)
            attributes["dir"] = resolved == Direction.Rtl ? "rtl" : "ltr";
    }

    internal static void ApplyInheritedDirection(DirectionScope? scope, AttributeDictionary attributes, Element? trigger, UIRoot? root) =>
        ApplyInheritedDirection(scope, attributes, trigger, root?.RootElement);

    internal static bool IsRtl(DirectionScope? scope, Element? trigger = null) =>
        ResolveDirection(scope, trigger, (Element?)null) == Direction.Rtl;

    internal static bool IsRtl(DirectionScope? scope, Element? trigger, Element? rootElement) =>
        ResolveDirection(scope, trigger, rootElement) == Direction.Rtl;

    internal static bool IsRtl(DirectionScope? scope, Element? trigger, UIRoot? root) =>
        ResolveDirection(scope, trigger, root?.RootElement) == Direction.Rtl;

    static Direction? FindDirection(Element? start)
    {
        for (var el = start; el is not null; el = el.Parent)
        {
            string? raw = el.GetAttribute("dir");
            if (string.Equals(raw, "rtl", System.StringComparison.OrdinalIgnoreCase)) return Direction.Rtl;
            if (string.Equals(raw, "ltr", System.StringComparison.OrdinalIgnoreCase)) return Direction.Ltr;
        }
        return null;
    }

    protected override Node Build()
    {
        TryUse<DirectionScope>(out var parentScope);
        var inherited = Dir ?? parentScope?.Dir;
        var wrapper = StaticParts.Style(new Div { Children = Children ?? new NodeList() },
            "direction-provider", "contents", Class, Rest);
        TabsParts.DirectionAttribute(wrapper, Dir);
        return Provide(new DirectionScope(inherited), wrapper);
    }
}
