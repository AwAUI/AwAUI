using System;
using AwAUI.Controls.Primitives;
using AwAUI.Tailwind;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;

namespace AwAUI.Shadcn;

public sealed partial class Collapsible : Component
{
    readonly ControllableState<bool> _open = new();
    readonly TriggerRefHolder _trigger = new();
    readonly string _contentId = TabsParts.NextId("collapsible");
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; }
    public Action<bool>? OpenChanged { get; set; }
    public Action<bool>? OnOpenChange { get; set; }
    public bool Disabled { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool open = _open.Sync(Open, DefaultOpen, OpenChanged + OnOpenChange);
        var root = TabsParts.Style(new Div { Ref = Ref, Children = Children ?? [] }, "collapsible", null, Class, Rest);
        root.Attributes["data-state"] = TabsParts.OpenState(open);
        TabsParts.Disabled(root, Disabled);
        return Provide(new Scope(open, Disabled, _contentId, _trigger, () =>
        {
            if (!Disabled) _open.Set(!_open.Value);
        }), root);
    }

    internal sealed class TriggerRefHolder
    {
        internal readonly Ref<Element> Default = new();
        internal Ref<Element> Active;
        internal TriggerRefHolder() => Active = Default;
    }

    internal sealed record Scope(bool Open, bool Disabled, string ContentId, TriggerRefHolder Trigger, Action Toggle);
}

public sealed partial class CollapsibleTrigger : Component
{
    public bool AsChild { get; set; }
    public bool Disabled { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var group = Use<Collapsible.Scope>();
        bool disabled = Disabled || group.Disabled;
        var triggerRef = Ref ?? group.Trigger.Default;
        group.Trigger.Active = triggerRef;
        var trigger = TabsParts.Style(new UIButton { Ref = triggerRef, Disabled = disabled, OnClick = OnClick, Children = Children ?? [] },
            "collapsible-trigger", "group/collapsible-trigger", Class, Rest);
        trigger.Ref = triggerRef;
        trigger.Attributes["aria-controls"] = group.ContentId;
        trigger.Attributes["aria-expanded"] = TabsParts.Bool(group.Open);
        trigger.Attributes["aria-disabled"] = disabled ? "true" : null;
        trigger.Attributes["data-state"] = TabsParts.OpenState(group.Open);
        TabsParts.Activate(trigger, group.Toggle);
        if (!AsChild) return trigger;
        var merged = Slot.Merge(trigger, Slot.SingleChild(Children));
        if (merged is ElementNode element) element.Class = TailwindMerge.Cn(element.Class.Text);
        return merged;
    }
}

public sealed partial class CollapsibleContent : Component
{
    readonly Ref<Element> _panel = new();
    readonly Ref<Element> _body = new();
    readonly DisclosureMotion _motion = new();

    protected override string GlobalStyleSheet => DisclosureMotion.StyleSheet;

    public bool ForceMount { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var group = Use<Collapsible.Scope>();
        var panelRef = Ref ?? _panel;
        var body = new Div { Ref = _body, Class = TailwindMerge.Cn("shrink-0", Class), Children = Children ?? [] };
        var panel = TabsParts.Style(new Div { Id = group.ContentId, Ref = panelRef, Children = [body] },
            "collapsible-content", "overflow-hidden", null, Rest);
        panel.Ref = panelRef;
        panel.Attributes["data-state"] = TabsParts.OpenState(group.Open);
        TabsParts.Disabled(panel, group.Disabled);
        if (!group.Open)
        {
            panel.Attributes["aria-hidden"] = "true";
            var onFocusIn = panel.OnFocusIn;
            panel.OnFocusIn = e =>
            {
                DisclosureMotion.RestoreFocus(e.CurrentTarget, group.Trigger.Active.Current);
                onFocusIn?.Invoke(e);
            };
        }
        UseEffect(() => _motion.Update(Root, panelRef.Current, _body.Current, group.Trigger.Active.Current, group.Open, ForceMount),
            group.Open, ForceMount);
        return new PresenceGate { Present = group.Open, ForceMount = ForceMount, Children = [panel] };
    }
}
