using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls.Primitives;
using AwAUI.Layout;
using AwAUI.Tailwind;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;

namespace AwAUI.Shadcn;

/// <summary>A set of disclosure sections with shared selection and keyboard navigation.</summary>
public sealed partial class Accordion : Component
{
    readonly ControllableState<string> _single = new(StringComparer.Ordinal);
    readonly ControllableState<IReadOnlyList<string>> _multiple = new();
    readonly TabsFocus _focus = new();

    public string? Value { get; set; }
    public string DefaultValue { get; set; } = "";
    public Action<string>? ValueChanged { get; set; }
    public Action<string>? OnValueChange { get; set; }
    public bool Multiple { get; set; }
    public IReadOnlyList<string>? Values { get; set; }
    public IReadOnlyList<string> DefaultValues { get; set; } = Array.Empty<string>();
    public Action<IReadOnlyList<string>>? ValuesChanged { get; set; }
    public Action<IReadOnlyList<string>>? OnValuesChange { get; set; }
    public bool Collapsible { get; set; }
    public bool Disabled { get; set; }
    public Orientation Orientation { get; set; } = Orientation.Vertical;
    public Direction? Dir { get; set; }
    public int HeadingLevel { get; set; } = 3;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var selected = _single.Sync(Value, DefaultValue, ValueChanged + OnValueChange);
        var expanded = _multiple.Sync(Values, DefaultValues, ValuesChanged + OnValuesChange);
        string axis = TabsParts.Axis(Orientation);
        int headingLevel = Math.Clamp(HeadingLevel, 1, 6);
        var root = TabsParts.Style(new Div { Children = Children ?? [] }, "accordion", null, Class, Rest);
        root.Attributes["data-orientation"] = axis;
        TabsParts.DirectionAttribute(root, Dir);
        return Provide(new Scope(Multiple, Collapsible, Disabled, Orientation, Dir, headingLevel, selected, expanded, _focus, Toggle), root);
    }

    void Toggle(string value)
    {
        if (Disabled) return;
        if (Multiple)
        {
            var values = _multiple.Value;
            _multiple.Set(values.Contains(value, StringComparer.Ordinal)
                ? values.Where(item => item != value).ToArray()
                : values.Concat(new[] { value }).ToArray());
        }
        else if (_single.Value != value) _single.Set(value);
        else if (Collapsible) _single.Set("");
    }

    internal sealed record Scope(bool Multiple, bool Collapsible, bool Disabled, Orientation Orientation, Direction? Dir,
        int HeadingLevel, string Value, IReadOnlyList<string> Values, TabsFocus Focus, Action<string> Toggle)
    {
        internal bool IsOpen(string value) => Multiple ? Values.Contains(value, StringComparer.Ordinal) : Value == value;
    }
}

public sealed partial class AccordionItem : Component
{
    readonly string _id = TabsParts.NextId("accordion-item");
    readonly TriggerRefHolder _trigger = new();
    public string Value { get; set; } = "";
    public bool Disabled { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        if (Value.Length == 0) throw new InvalidOperationException("Each accordion item needs a nonempty value.");
        var group = Use<Accordion.Scope>();
        bool open = group.IsOpen(Value);
        var root = TabsParts.Style(new Div { Children = Children ?? [] }, "accordion-item", "border-b last:border-b-0", Class, Rest);
        root.Attributes["data-orientation"] = TabsParts.Axis(group.Orientation);
        root.Attributes["data-state"] = TabsParts.OpenState(open);
        TabsParts.Disabled(root, Disabled || group.Disabled);
        return Provide(new Scope(group, Value, _id, open, Disabled || group.Disabled, _trigger), root);
    }

    internal sealed class TriggerRefHolder
    {
        internal readonly Ref<Element> Default = new();
        internal Ref<Element> Active;
        internal TriggerRefHolder() => Active = Default;
    }

    internal sealed record Scope(Accordion.Scope Group, string Value, string Id, bool Open, bool Disabled, TriggerRefHolder Trigger);
}

public sealed partial class AccordionTrigger : Component
{
    readonly TabsFocus.Item _item = new();

    protected override string GlobalStyleSheet => """
        @layer components {
          :where([data-slot="accordion-trigger"] > [data-slot="accordion-indicator"]) {
            transform: rotate(0deg);
            transition: transform 200ms ease-out;
          }
          :where([data-slot="accordion-trigger"][data-state="open"] > [data-slot="accordion-indicator"]) {
            transform: rotate(180deg);
          }
          @media (prefers-reduced-motion: reduce) {
            :where([data-slot="accordion-trigger"] > [data-slot="accordion-indicator"]) {
              transition: none;
            }
          }
        }
        """;

    public bool AsChild { get; set; }
    public bool Disabled { get; set; }
    public int? HeadingLevel { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var item = Use<AccordionItem.Scope>();
        bool disabled = Disabled || item.Disabled;
        bool lockedOpen = !item.Group.Multiple && !item.Group.Collapsible && item.Open;
        string axis = TabsParts.Axis(item.Group.Orientation);
        int headingLevel = Math.Clamp(HeadingLevel ?? item.Group.HeadingLevel, 1, 6);
        var triggerRef = Ref ?? item.Trigger.Default;
        item.Trigger.Active = triggerRef;

        var button = TabsParts.Style(new UIButton
        {
            Id = item.Id + "-trigger",
            Disabled = disabled,
            OnClick = OnClick,
            Children = new NodeList(Children),
        }, "accordion-trigger",
            "flex flex-1 items-start justify-between gap-4 rounded-md border-0 bg-transparent px-0 py-4 text-left text-sm font-medium transition-all outline-none hover:underline focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 disabled:pointer-events-none disabled:opacity-50 [&[data-state=open]>svg]:rotate-180",
            Class, Rest);
        button.Ref = triggerRef;
        button.Attributes["aria-expanded"] = TabsParts.Bool(item.Open);
        button.Attributes["aria-controls"] = item.Id + "-panel";
        button.Attributes["aria-disabled"] = disabled || lockedOpen ? "true" : null;
        button.Attributes["data-orientation"] = axis;
        button.Attributes["data-state"] = TabsParts.OpenState(item.Open);
        TabsParts.Disabled(button, disabled);
        TabsParts.Activate(button, () => item.Group.Toggle(item.Value));
        item.Group.Focus.Wire(button, _item, item.Group.Orientation, item.Group.Dir, loop: true, roving: false);
        UseEffect(() => item.Group.Focus.Register(_item, triggerRef.Current, item.Open), item.Group.Focus, triggerRef, item.Open, button.Disabled);

        Node triggerNode;
        if (AsChild)
        {
            triggerNode = Slot.Merge(button, Slot.SingleChild(Children));
            if (triggerNode is ElementNode element) element.Class = TailwindMerge.Cn(element.Class.Text);
        }
        else
        {
            button.Children.Add(SelectParts.Glyph(SelectParts.ChevronDown, "accordion-indicator",
                "pointer-events-none size-4 shrink-0 translate-y-0.5 text-muted-foreground transition-transform duration-200"));
            triggerNode = button;
        }

        var heading = new Div { Role = Role.Heading, Class = "flex", Children = [triggerNode] };
        heading.Attributes["aria-level"] = headingLevel.ToString(CultureInfo.InvariantCulture);
        heading.Attributes["data-orientation"] = axis;
        heading.Attributes["data-state"] = TabsParts.OpenState(item.Open);
        TabsParts.Disabled(heading, disabled);
        return heading;
    }
}

public sealed partial class AccordionContent : Component
{
    readonly Ref<Element> _panel = new();
    readonly Ref<Element> _body = new();
    readonly DisclosureMotion _motion = new();

    protected override string GlobalStyleSheet => DisclosureMotion.StyleSheet;

    public bool ForceMount { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var item = Use<AccordionItem.Scope>();
        // Keep the padding inside the clipping box so the panel can collapse all the way to zero.
        // shadcn applies the consumer's class to the inner body, not to the animated content wrapper.
        var body = new Div { Ref = _body, Class = TailwindMerge.Cn("shrink-0 pt-0 pb-4", Class), Children = Children ?? [] };
        var panel = TabsParts.Style(new Div { Id = item.Id + "-panel", Role = Role.Region, Children = [body] },
            "accordion-content", "overflow-hidden text-sm", null, Rest);
        panel.Ref = _panel;
        panel.Attributes["aria-labelledby"] = item.Id + "-trigger";
        panel.Attributes["data-orientation"] = TabsParts.Axis(item.Group.Orientation);
        panel.Attributes["data-state"] = TabsParts.OpenState(item.Open);
        TabsParts.Disabled(panel, item.Disabled);
        if (!item.Open)
        {
            panel.Attributes["aria-hidden"] = "true";
            var onFocusIn = panel.OnFocusIn;
            panel.OnFocusIn = e =>
            {
                DisclosureMotion.RestoreFocus(e.CurrentTarget, item.Trigger.Active.Current);
                onFocusIn?.Invoke(e);
            };
        }
        UseEffect(() => _motion.Update(Root, _panel.Current, _body.Current, item.Trigger.Active.Current, item.Open, ForceMount),
            item.Open, ForceMount);
        return new PresenceGate { Present = item.Open, ForceMount = ForceMount, Children = [panel] };
    }
}
