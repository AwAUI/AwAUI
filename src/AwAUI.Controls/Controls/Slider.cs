using System;
using System.Collections.Generic;
using AwAUI.Controls.Primitives;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;

namespace AwAUI.Controls;

/// <summary>A horizontal slider for selecting one numeric value.</summary>
public sealed partial class Slider : Control
{
    readonly SliderBehavior _slider = new();
    readonly FormControlBehavior _form = new();

    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;

    /// <summary>The positive increment used by the arrow keys and to snap pointer input.</summary>
    public double SmallChange { get; set; } = 1;

    /// <summary>The controlled value. Leave null to use the slider's own state.</summary>
    public double? Value { get; set; }

    /// <summary>The initial uncontrolled value. Defaults to <see cref="Minimum"/>.</summary>
    public double? DefaultValue { get; set; }

    /// <summary>Reports value changes and supports <c>@bind-Value</c>.</summary>
    public Action<double>? ValueChanged { get; set; }

    /// <summary>An optional text alternative to the numeric value for assistive technology.</summary>
    public string? ValueText { get; set; }

    /// <summary>Formats the current value for assistive technology, including in uncontrolled mode.</summary>
    public Func<double, string?>? FormatValueText { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>The form field name. A named control registers with the nearest <see cref="FormContext"/>.</summary>
    public string? Name { get; set; }

    /// <summary>Whether a value is required during form validation. A slider always has a numeric value once initialized.</summary>
    public bool Required { get; set; }

    /// <summary>The message used when <see cref="Required"/> fails. Null uses the default required message.</summary>
    public string? RequiredMessage { get; set; }

    /// <summary>Synchronous form validation rules for this field.</summary>
    public IReadOnlyList<FormValidator>? Validators { get; set; }

    /// <summary>Asynchronous form validation rules for this field.</summary>
    public IReadOnlyList<AsyncFormValidator>? AsyncValidators { get; set; }

    /// <summary>Whether the control is visually and semantically invalid outside form validation.</summary>
    public bool Invalid { get; set; }

    /// <summary>The validation message shown when <see cref="Invalid"/> is set outside a form.</summary>
    public string? ValidationMessage { get; set; }

    /// <summary>Disables the control. This is additive with <see cref="IsEnabled"/>.</summary>
    public bool Disabled { get; set; }

    /// <summary>Prevents user interaction from changing the value while keeping the control focusable.</summary>
    public bool ReadOnly { get; set; }

    protected override Node Build()
    {
        var form = UseFormContext();
        var root = Apply(new UIButton { Role = Role.Slider, Disabled = !IsEnabled || Disabled }, "aw-slider");
        var parts = _slider.Attach(root, Minimum, Maximum, SmallChange, Value, DefaultValue, ValueChanged, ValueText, FormatValueText, ReadOnly);
        UseFormControl(_form, form, Name, Required, RequiredMessage, Validators, AsyncValidators,
            () => _slider.CurrentValue, _slider.CurrentValue, input => _slider.SetCurrentValue(Convert.ToDouble(input, System.Globalization.CultureInfo.InvariantCulture)),
            !IsEnabled || Disabled, ReadOnly);
        parts.Track.Attributes["part"] = "track";
        parts.Range.Attributes["part"] = "range";
        parts.Thumb.Attributes["part"] = "thumb";

        // The track's bounds are the pointer scale; the range uses the track and the thumb uses the rail wrapper as their containing blocks.
        parts.Track.Style = "position: relative";
        parts.Range.Style = "position: absolute; top: 0; bottom: 0; left: 0; pointer-events: none; " + parts.Range.Style.Text;
        parts.Thumb.Style = "position: absolute; top: 50%; " + parts.Thumb.Style.Text;
        bool invalid = _form.IsInvalid(Invalid);
        string? validationMessage = _form.ValidationMessage(Invalid, ValidationMessage);
        _form.ApplyContract(root, Name, Required, invalid, validationMessage);
        root.Attributes["data-invalid"] = invalid ? "" : null;
        UseEffect(_slider.CommitAvailability, root.Disabled);
        return new Fragment([root, _form.BuildMessage(invalid, validationMessage)]);
    }
}
