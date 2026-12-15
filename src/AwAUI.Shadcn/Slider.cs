using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Layout;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn;

/// <summary>A horizontal or vertical slider with one value or a range of values, one focus stop per thumb.</summary>
public sealed partial class Slider : Component
{
    const string RootClass = "group/slider relative flex h-6 w-full min-w-0 touch-none items-center border-0 bg-transparent px-2 py-0 select-none outline-none data-[orientation=vertical]:h-full data-[orientation=vertical]:min-h-44 data-[orientation=vertical]:w-6 data-[orientation=vertical]:flex-col data-[orientation=vertical]:px-0 data-[orientation=vertical]:py-2 data-[disabled]:opacity-50 disabled:cursor-not-allowed disabled:opacity-50";
    const string TrackClass = "relative h-1.5 w-full grow overflow-hidden rounded-full bg-muted data-[orientation=vertical]:h-full data-[orientation=vertical]:w-1.5";
    const string RangeClass = "pointer-events-none absolute inset-y-0 rounded-full bg-primary data-[orientation=vertical]:inset-x-0 data-[orientation=vertical]:inset-y-auto data-[orientation=vertical]:w-full";
    const string ThumbClass = "absolute top-1/2 block size-4 shrink-0 rounded-full border border-primary bg-white shadow-sm ring-ring/50 transition-[color,box-shadow] hover:ring-4 focus-visible:ring-4 focus-visible:outline-hidden group-focus-visible/slider:ring-4 group-focus-visible/slider:outline-hidden data-[orientation=vertical]:top-auto";

    const string TooltipHorizontalClass = "pointer-events-none absolute -top-8 left-1/2 -translate-x-1/2 rounded bg-primary px-1.5 py-0.5 text-xs font-medium whitespace-nowrap text-primary-foreground shadow-sm";
    const string TooltipVerticalClass = "pointer-events-none absolute top-1/2 left-full ml-2 -translate-y-1/2 rounded bg-primary px-1.5 py-0.5 text-xs font-medium whitespace-nowrap text-primary-foreground shadow-sm";

    readonly SliderBehavior _slider = new();
    readonly State<bool> _focused = new(false);
    readonly State<int?> _focusedThumb = new((int?)null);

    public string? Id { get; set; }
    public double Min { get; set; }
    public double Max { get; set; } = 100;
    public double Step { get; set; } = 1;
    public Orientation Orientation { get; set; } = Orientation.Horizontal;
    public bool Inverted { get; set; }
    public Direction? Dir { get; set; }

    /// <summary>Controlled value. Leave null to let the slider keep its own value.</summary>
    public double? Value { get; set; }

    /// <summary>Initial uncontrolled value. Defaults to <see cref="Min"/>.</summary>
    public double? DefaultValue { get; set; }

    /// <summary>Receives value changes and supports <c>@bind-Value</c>.</summary>
    public Action<double>? ValueChanged { get; set; }
    public Action<double>? OnValueChange { get; set; }

    /// <summary>Called when a pointer drag or keyboard adjustment commits a single value.</summary>
    public Action<double>? OnValueCommit { get; set; }

    /// <summary>
    /// Controlled values for a multi-thumb slider. Leave null to use <see cref="Value"/> first,
    /// then <see cref="DefaultValues"/>; the value list renders one thumb per entry.
    /// </summary>
    public IReadOnlyList<double>? Values { get; set; }

    /// <summary>Initial uncontrolled values. Takes precedence over <see cref="DefaultValue"/> when it is provided.</summary>
    public IReadOnlyList<double>? DefaultValues { get; set; }

    /// <summary>Receives range value changes. Each thumb moves independently and never crosses its neighbours.</summary>
    public Action<IReadOnlyList<double>>? ValuesChanged { get; set; }
    public Action<IReadOnlyList<double>>? OnValuesChanged { get; set; }
    public Action<IReadOnlyList<double>>? OnValuesChange { get; set; }

    /// <summary>Called when a pointer drag or keyboard adjustment commits multi-thumb values.</summary>
    public Action<IReadOnlyList<double>>? OnValuesCommit { get; set; }

    /// <summary>
    /// The minimum distance between two thumbs, measured in steps. For example 1 with a step of 5 keeps
    /// adjacent thumbs at least 5 apart.
    /// </summary>
    public int? MinStepsBetweenThumbs { get; set; }

    /// <summary>Optional text alternative to the numeric value.</summary>
    public string? ValueText { get; set; }

    /// <summary>Formats the current value for assistive technology, including in uncontrolled mode.</summary>
    public Func<double, string?>? FormatValueText { get; set; }

    public bool Disabled { get; set; }
    public bool ReadOnly { get; set; }
    public string? Name { get; set; }
    public bool ShowTooltip { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() =>
        Values is not null || DefaultValues is not null ? BuildRange() : BuildSingle();

    Node BuildSingle()
    {
        var root = new UIButton { Id = Id, Ref = Ref, Role = Role.Slider, Disabled = Disabled };
        root.MergeAttributes(Rest);
        root.Class = Tailwind.TailwindMerge.Cn(RootClass, root.Class.Text, Class);
        if (!string.IsNullOrEmpty(Name))
        {
            root.Attributes["name"] = Name;
            root.Attributes["data-name"] = Name;
        }

        Direction? effectiveDir = Dir ?? (TryUse<DirectionScope>(out var dirScope) ? dirScope.Dir : null);
        var parts = _slider.Attach(root, Min, Max, Step, Value, DefaultValue, ValueChanged + OnValueChange, ValueText, FormatValueText,
            readOnly: ReadOnly, orientation: Orientation, inverted: Inverted, dir: effectiveDir, onValueCommit: OnValueCommit);
        parts.Track.Class = TrackClass;
        parts.Range.Class = RangeClass;
        parts.Thumb.Class = ThumbClass;

        if (ShowTooltip)
        {
            root.OnFocus = EventComposition.Compose(root.OnFocus, _ => _focused.Value = true);
            root.OnBlur = EventComposition.Compose(root.OnBlur, _ => _focused.Value = false);
            if (_slider.IsDragging || _focused.Value)
                parts.Thumb.Children.Add(BuildTooltip(_slider.CurrentValue));
        }

        UseEffect(_slider.CommitAvailability, root.Disabled || ReadOnly);
        return root;
    }

    Node BuildRange()
    {
        var root = new Div { Id = Id, Ref = Ref };
        root.MergeAttributes(Rest);
        root.Class = Tailwind.TailwindMerge.Cn(RootClass, root.Class.Text, Class);
        if (!string.IsNullOrEmpty(Name))
        {
            root.Attributes["name"] = Name;
            root.Attributes["data-name"] = Name;
        }

        Direction? effectiveDir = Dir ?? (TryUse<DirectionScope>(out var dirScope) ? dirScope.Dir : null);
        var parts = _slider.AttachRange(root, Min, Max, Step, Values, DefaultValues,
            ValuesChanged + OnValuesChanged + OnValuesChange, MinStepsBetweenThumbs, ValueText, FormatValueText, Disabled,
            orientation: Orientation, inverted: Inverted, dir: effectiveDir, onValuesCommit: OnValuesCommit, readOnly: ReadOnly);
        parts.Track.Class = TrackClass;
        parts.Range.Class = RangeClass;
        var currentValues = ShowTooltip ? _slider.CurrentRangeValues : null;
        bool dragging = ShowTooltip && _slider.IsDragging;
        int activeThumb = dragging ? _slider.ActiveThumbIndex : -1;
        int? focusedThumb = ShowTooltip ? _focusedThumb.Value : null;
        for (int i = 0; i < parts.Thumbs.Count; i++)
        {
            var thumb = parts.Thumbs[i];
            thumb.Class = ThumbClass;
            if (ShowTooltip)
            {
                int index = i;
                thumb.OnFocus = EventComposition.Compose(thumb.OnFocus, _ => _focusedThumb.Value = index);
                thumb.OnBlur = EventComposition.Compose(thumb.OnBlur, _ =>
                {
                    if (_focusedThumb.Peek() == index) _focusedThumb.Value = null;
                });
                if (currentValues is not null && index < currentValues.Count && ((dragging && activeThumb == index) || focusedThumb == index))
                    thumb.Children.Add(BuildTooltip(currentValues[index]));
            }
        }
        UseEffect(() => _slider.CommitRangeAvailability(Disabled || ReadOnly), Disabled || ReadOnly);
        return root;
    }

    Div BuildTooltip(double value)
    {
        string text = FormatValueText?.Invoke(value) ?? value.ToString("G", CultureInfo.InvariantCulture);
        var tooltip = new Div
        {
            Class = Orientation == AwAUI.Controls.Primitives.Orientation.Vertical ? TooltipVerticalClass : TooltipHorizontalClass,
            Children = [new UIText(text)],
        };
        tooltip.Attributes["data-slot"] = "slider-tooltip";
        tooltip.Attributes["aria-hidden"] = "true";
        return tooltip;
    }
}
