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

    internal static void ApplyInheritedDirection(DirectionScope? scope, AttributeDictionary attributes, Element? trigger = null)
    {
        if (attributes["dir"] is not null) return;
        Direction? dir = scope?.Dir;
        if (dir is null && trigger is not null)
        {
            for (var el = trigger; el is not null; el = el.Parent)
            {
                string? raw = el.GetAttribute("dir");
                if (string.Equals(raw, "rtl", System.StringComparison.OrdinalIgnoreCase))
                {
                    dir = Direction.Rtl;
                    break;
                }
                if (string.Equals(raw, "ltr", System.StringComparison.OrdinalIgnoreCase))
                {
                    dir = Direction.Ltr;
                    break;
                }
            }
        }
        if (dir is Direction resolved)
            attributes["dir"] = resolved == Direction.Rtl ? "rtl" : "ltr";
    }

    internal static bool IsRtl(DirectionScope? scope, Element? trigger = null)
    {
        if (scope?.Dir is Direction dir) return dir == Direction.Rtl;
        if (trigger is not null)
        {
            for (var el = trigger; el is not null; el = el.Parent)
            {
                string? raw = el.GetAttribute("dir");
                if (string.Equals(raw, "rtl", System.StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(raw, "ltr", System.StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        return false;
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
