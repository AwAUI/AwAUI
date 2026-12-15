using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Controls.Primitives;
using AwAUI.Tailwind;
using AwAUI.UI;
using BuiltInInput = AwAUI.UI.Input;
using BuiltInTextarea = AwAUI.UI.TextArea;
using ShadcnInput = AwAUI.Shadcn.Input;
using ShadcnTextarea = AwAUI.Shadcn.Textarea;

namespace AwAUI.Shadcn;

/// <summary>
/// A validator for one field value: returns an error message, or <c>null</c> when the value is valid.
/// Rules run in order and the first failure wins. Values are strings because AwAUI's form controls edit text;
/// convert inside the delegate when typed validation is needed:
/// <code>
/// FormValidators.Custom(v =&gt; int.TryParse(v, out var n) &amp;&amp; n &gt; 0 ? null : "Enter a positive number.")
/// </code>
/// </summary>
public delegate string? FormValidator(string? value);

/// <summary>When <see cref="FormController"/> automatically runs field validators.</summary>
public enum FormValidationMode
{
    /// <summary>Validate on submit, then revalidate changed fields after the first submit (default).</summary>
    OnSubmit,

    /// <summary>Validate each field when it loses focus (blur), and on submit.</summary>
    OnBlur,

    /// <summary>Validate each field on every value change, and on submit.</summary>
    OnChange,

    /// <summary>Validate a field on blur and on every change once it has been touched, and on submit.</summary>
    OnTouched,
}

/// <summary>Ready-made <see cref="FormValidator"/> factories. Combine them in <see cref="FormField.Validators"/>.</summary>
public static class FormValidators
{
    /// <summary>Fails when the value is null, empty, or only whitespace.</summary>
    public static FormValidator Required(string message = "This field is required.") =>
        value => string.IsNullOrWhiteSpace(value) ? message : null;

    /// <summary>Fails when the value is shorter than <paramref name="length"/>.</summary>
    public static FormValidator MinLength(int length, string? message = null)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        return value => (value ?? "").Length >= length ? null
            : message ?? string.Format(CultureInfo.InvariantCulture, "Use at least {0} characters.", length);
    }

    /// <summary>Fails when the value is longer than <paramref name="length"/>.</summary>
    public static FormValidator MaxLength(int length, string? message = null)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        return value => (value ?? "").Length <= length ? null
            : message ?? string.Format(CultureInfo.InvariantCulture, "Use at most {0} characters.", length);
    }

    /// <summary>Fails when the value does not match the regular expression in full.</summary>
    public static FormValidator Pattern(string pattern, string message = "The value has the wrong format.")
    {
        if (pattern is null) throw new ArgumentNullException(nameof(pattern));
        var regex = new Regex(pattern, RegexOptions.CultureInvariant);
        return value =>
        {
            string text = value ?? "";
            var match = regex.Match(text);
            return match.Success && match.Index == 0 && match.Length == text.Length ? null : message;
        };
    }

    /// <summary>
    /// A pragmatic e-mail check (non-empty local part, one <c>@</c>, dotted domain).
    /// Empty or whitespace values pass so optional fields work; compose with <see cref="Required"/> when mandatory.
    /// </summary>
    public static FormValidator Email(string message = "Enter a valid e-mail address.") =>
        value => string.IsNullOrWhiteSpace(value) || s_email.IsMatch(value!) ? null : message;

    /// <summary>Wraps an arbitrary predicate and message.</summary>
    public static FormValidator Custom(Func<string?, bool> isValid, string message)
    {
        if (isValid is null) throw new ArgumentNullException(nameof(isValid));
        if (message is null) throw new ArgumentNullException(nameof(message));
        return value => isValid(value) ? null : message;
    }

    static readonly Regex s_email = new(
        @"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant);
}

/// <summary>
/// Per-field state owned by a <see cref="FormController"/>. Read <see cref="Value"/>, <see cref="Error"/>, and the
/// flags from the controller; the form parts read it automatically.
/// </summary>
public sealed class FormFieldState
{
    internal FormFieldState(string name, string initialValue)
    {
        Name = name;
        InitialValue = initialValue ?? "";
        Value = InitialValue;
    }

    /// <summary>The field name used by <see cref="FormController.GetValue"/> and the parts.</summary>
    public string Name { get; }

    /// <summary>The current value. Empty string when the user has not entered anything.</summary>
    public string Value { get; internal set; }

    /// <summary>The current error message, or <c>null</c> when the field is valid.</summary>
    public string? Error { get; internal set; }

    /// <summary>Whether the field currently has an error.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether the user has changed the value.</summary>
    public bool IsDirty { get; internal set; }

    /// <summary>Whether the field has been blurred (touched) by the user.</summary>
    public bool IsTouched { get; internal set; }

    /// <summary>Whether the containing form has been submitted at least once.</summary>
    public bool IsSubmitted { get; internal set; }

    internal string InitialValue { get; set; }

    internal IReadOnlyList<FormValidator>? Validators { get; set; }

    internal Action<string>? ValueChanged { get; set; }
}

/// <summary>
/// A lightweight form model in the spirit of react-hook-form: it owns the field values, runs the validators on submit
/// and, after the first submit, on every value change. Create one and pass it to <see cref="Form.Controller"/>, or let
/// <see cref="Form"/> create its own.
/// <para>
/// Validation: <see cref="Submit"/> marks every field as submitted, validates all of them, and invokes
/// <see cref="SubmitSucceeded"/> or <see cref="SubmitFailed"/>. <see cref="Validate"/> validates without marking the
/// fields as submitted. A change after the first submit revalidates that field immediately, so <see cref="FormMessage"/>
/// updates as the user types.
/// </para>
/// </summary>
public sealed class FormController
{
    readonly Dictionary<string, FormFieldState> _fields = new(StringComparer.Ordinal);
    readonly State<long> _revision = new(0L);

    /// <summary>When field validators run automatically. Defaults to <see cref="FormValidationMode.OnSubmit"/>.</summary>
    public FormValidationMode ValidationMode { get; set; } = FormValidationMode.OnSubmit;

    /// <summary>Invoked after every <see cref="Submit"/>, on success and on failure.</summary>
    public Action<FormController>? Submitted { get; set; }

    /// <summary>Invoked after a <see cref="Submit"/> that found no errors.</summary>
    public Action<FormController>? SubmitSucceeded { get; set; }

    /// <summary>Invoked after a <see cref="Submit"/> that found at least one error.</summary>
    public Action<FormController>? SubmitFailed { get; set; }

    /// <summary>Optional async handler awaited by <see cref="SubmitAsync"/> when validation succeeds.</summary>
    public Func<FormController, Task>? OnSubmitAsync { get; set; }

    /// <summary>Whether the form has been submitted at least once.</summary>
    public bool IsSubmitted { get; private set; }

    /// <summary>Whether an async submission via <see cref="SubmitAsync"/> is currently running.</summary>
    public bool IsSubmitting { get; private set; }

    /// <summary>Total number of times <see cref="Submit"/> or <see cref="SubmitAsync"/> has been called since mount or the last reset.</summary>
    public int SubmitCount { get; private set; }

    /// <summary>Whether any registered field has been modified by the user.</summary>
    public bool IsDirty
    {
        get
        {
            foreach (var entry in _fields.Values)
                if (entry.IsDirty) return true;
            return false;
        }
    }

    /// <summary>Whether no registered field currently has an error.</summary>
    public bool IsValid => !HasErrors;

    /// <summary>Whether any field currently has an error.</summary>
    public bool HasErrors
    {
        get
        {
            foreach (var entry in _fields.Values)
                if (entry.Error is not null) return true;
            return false;
        }
    }

    /// <summary>The number of fields with an error.</summary>
    public int ErrorCount
    {
        get
        {
            int count = 0;
            foreach (var entry in _fields.Values)
                if (entry.Error is not null) count++;
            return count;
        }
    }

    /// <summary>Increments on every model change. Form parts read it to rebuild when validation results change.</summary>
    public long Revision => _revision.Value;

    /// <summary>The registered fields, keyed by name.</summary>
    public IReadOnlyDictionary<string, FormFieldState> Fields => _fields;

    /// <summary>
    /// Registers a field (or returns the existing registration) with its initial value and validators. Called by
    /// <see cref="FormField"/>; applications normally do not call it, but it is public so a hand-built form can share
    /// the same validation logic.
    /// </summary>
    public FormFieldState Register(string name, string? defaultValue, IReadOnlyList<FormValidator>? validators)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (!_fields.TryGetValue(name, out var state))
        {
            state = new FormFieldState(name, defaultValue ?? "");
            state.IsSubmitted = IsSubmitted;
            _fields.Add(name, state);
        }
        state.Validators = validators;
        return state;
    }

    /// <summary>Registers a field without validators when it does not exist yet; keeps an existing field unchanged.</summary>
    public FormFieldState GetOrAdd(string name, string? defaultValue = null)
    {
        if (_fields.TryGetValue(name, out var existing)) return existing;
        return Register(name, defaultValue, null);
    }

    /// <summary>Removes a field from the model.</summary>
    public bool Unregister(string name)
    {
        if (!_fields.Remove(name)) return false;
        Bump();
        return true;
    }

    /// <summary>The current value, or <c>null</c> when the field is not registered.</summary>
    public string? GetValue(string name) => _fields.TryGetValue(name, out var state) ? state.Value : null;

    /// <summary>The current error for a field, or <c>null</c> when it is valid or unknown.</summary>
    public string? GetError(string name) => _fields.TryGetValue(name, out var state) ? state.Error : null;

    /// <summary>
    /// Updates a field value. Revalidates according to <see cref="ValidationMode"/> (and always after the first submit).
    /// Calls the field's <c>ValueChanged</c> callback and schedules a rebuild when the value actually changed.
    /// </summary>
    public void SetValue(string name, string? value)
    {
        if (name is null || !_fields.TryGetValue(name, out var state)) return;
        value ??= "";
        if (string.Equals(state.Value, value, StringComparison.Ordinal)) return;
        state.Value = value;
        state.IsDirty = true;
        if (ShouldValidateOnChange(state)) ValidateField(state);
        state.ValueChanged?.Invoke(value);
        Bump();
    }

    /// <summary>Synchronizes a controlled external value into the model without spuriously marking the initial value dirty.</summary>
    internal void SyncExternalValue(string name, string? value)
    {
        if (name is null || !_fields.TryGetValue(name, out var state)) return;
        value ??= "";
        if (string.Equals(state.Value, value, StringComparison.Ordinal)) return;
        state.Value = value;
        state.IsDirty = !string.Equals(value, state.InitialValue, StringComparison.Ordinal);
        if (ShouldValidateOnChange(state)) ValidateField(state);
        Bump();
    }

    /// <summary>Marks a field as touched (typically on blur) and validates it when <see cref="ValidationMode"/> is <see cref="FormValidationMode.OnBlur"/> or <see cref="FormValidationMode.OnTouched"/>.</summary>
    public void Touch(string name)
    {
        if (name is null || !_fields.TryGetValue(name, out var state)) return;
        bool changed = !state.IsTouched;
        state.IsTouched = true;
        if (ValidationMode is FormValidationMode.OnBlur or FormValidationMode.OnTouched || IsSubmitted || state.IsSubmitted)
        {
            string? before = state.Error;
            ValidateField(state);
            if (!string.Equals(before, state.Error, StringComparison.Ordinal)) changed = true;
        }
        if (changed) Bump();
    }

    /// <summary>Manually sets or clears the error message for a field (for example server-side errors).</summary>
    public void SetError(string name, string? message)
    {
        if (name is null || !_fields.TryGetValue(name, out var state)) return;
        if (string.Equals(state.Error, message, StringComparison.Ordinal)) return;
        state.Error = message;
        Bump();
    }

    /// <summary>Validates one field and stores its error, without marking it submitted.</summary>
    public string? ValidateField(string name)
    {
        if (!_fields.TryGetValue(name, out var state)) return null;
        ValidateField(state);
        Bump();
        return state.Error;
    }

    /// <summary>Validates every registered field. Returns <c>true</c> when there are no errors.</summary>
    public bool Validate()
    {
        foreach (var state in _fields.Values) ValidateField(state);
        Bump();
        return ErrorCount == 0;
    }

    /// <summary>
    /// Marks every field submitted, validates, and invokes <see cref="Submitted"/> and the success or failure callback.
    /// Returns <c>true</c> when the form is valid.
    /// </summary>
    public bool Submit()
    {
        IsSubmitted = true;
        SubmitCount++;
        foreach (var state in _fields.Values)
        {
            state.IsSubmitted = true;
            ValidateField(state);
        }
        bool valid = ErrorCount == 0;
        Bump();
        Submitted?.Invoke(this);
        if (valid) SubmitSucceeded?.Invoke(this);
        else SubmitFailed?.Invoke(this);
        return valid;
    }

    /// <summary>
    /// Validates and runs an asynchronous submit handler while setting <see cref="IsSubmitting"/> to <c>true</c>.
    /// Returns <c>false</c> when validation fails or a submission is already in flight.
    /// </summary>
    public async Task<bool> SubmitAsync(Func<FormController, Task>? onValid = null)
    {
        if (IsSubmitting) return false;
        IsSubmitted = true;
        SubmitCount++;
        foreach (var state in _fields.Values)
        {
            state.IsSubmitted = true;
            ValidateField(state);
        }
        bool valid = ErrorCount == 0;
        if (!valid)
        {
            Bump();
            Submitted?.Invoke(this);
            SubmitFailed?.Invoke(this);
            return false;
        }
        IsSubmitting = true;
        Bump();
        try
        {
            Submitted?.Invoke(this);
            SubmitSucceeded?.Invoke(this);
            var handler = onValid ?? OnSubmitAsync;
            if (handler is not null) await handler(this);
        }
        finally
        {
            IsSubmitting = false;
            Bump();
        }
        return true;
    }

    /// <summary>Clears every error. The submitted flag and values stay.</summary>
    public void ClearErrors()
    {
        foreach (var state in _fields.Values) state.Error = null;
        Bump();
    }

    /// <summary>Restores the initial values and clears errors and the submitted flag.</summary>
    public void Reset() => Reset(null);

    /// <summary>
    /// Restores the initial values (optionally replacing them with <paramref name="values"/>) and clears errors,
    /// dirty/touched flags, and the submission state.
    /// </summary>
    public void Reset(IReadOnlyDictionary<string, string>? values)
    {
        foreach (var state in _fields.Values)
        {
            if (values is not null && values.TryGetValue(state.Name, out var next))
                state.InitialValue = next ?? "";
            state.Value = state.InitialValue;
            state.Error = null;
            state.IsDirty = false;
            state.IsTouched = false;
            state.IsSubmitted = false;
        }
        IsSubmitted = false;
        SubmitCount = 0;
        Bump();
    }

    bool ShouldValidateOnChange(FormFieldState state) =>
        ValidationMode == FormValidationMode.OnChange
        || (ValidationMode == FormValidationMode.OnTouched && state.IsTouched)
        || IsSubmitted
        || state.IsSubmitted;

    void Bump() => _revision.Value = _revision.Peek() + 1;

    static void ValidateField(FormFieldState state)
    {
        var validators = state.Validators;
        if (validators is null || validators.Count == 0)
        {
            state.Error = null;
            return;
        }
        string? error = null;
        for (int i = 0; i < validators.Count; i++)
        {
            var validator = validators[i];
            if (validator is null) continue;
            error = validator(state.Value);
            if (error is not null) break;
        }
        state.Error = error;
    }
}

/// <summary>
/// Provides field state and the submit entry point to <see cref="FormField"/>. <see cref="Form"/> creates its own
/// controller when <see cref="Controller"/> is not set. Call <see cref="FormController.Submit"/> from a submit button's
/// click handler (or from your own command) to validate and render errors.
/// </summary>
public sealed partial class Form : Component
{
    readonly FormController _controller = new();

    /// <summary>The form model. When omitted, the component creates and owns one.</summary>
    public FormController? Controller { get; set; }

    /// <summary>Assigned to <see cref="FormController.ValidationMode"/> when set.</summary>
    public FormValidationMode? ValidationMode { get; set; }

    /// <summary>Assigned to <see cref="FormController.Submitted"/> when set.</summary>
    public Action<FormController>? OnSubmit { get; set; }

    /// <summary>Assigned to <see cref="FormController.OnSubmitAsync"/> when set.</summary>
    public Func<FormController, Task>? OnSubmitAsync { get; set; }

    /// <summary>Assigned to <see cref="FormController.SubmitSucceeded"/> when set.</summary>
    public Action<FormController>? OnValid { get; set; }

    /// <summary>Assigned to <see cref="FormController.SubmitFailed"/> when set.</summary>
    public Action<FormController>? OnInvalid { get; set; }

    public NodeList? Children { get; set; }

    protected override Node Build()
    {
        var controller = Controller ?? _controller;
        if (ValidationMode is { } mode) controller.ValidationMode = mode;
        if (OnSubmit is not null) controller.Submitted = OnSubmit;
        if (OnSubmitAsync is not null) controller.OnSubmitAsync = OnSubmitAsync;
        if (OnValid is not null) controller.SubmitSucceeded = OnValid;
        if (OnInvalid is not null) controller.SubmitFailed = OnInvalid;
        return Provide(new Scope(controller), new Fragment(Children ?? new NodeList()));
    }

    internal sealed class Scope(FormController controller)
    {
        internal FormController Controller { get; } = controller;
    }
}

/// <summary>
/// Declares a named field, registers it with the nearest <see cref="Form"/>, and provides its state to
/// <see cref="FormItem"/> and the label/description/message parts. <see cref="DefaultValue"/> seeds the model;
/// <see cref="Value"/> and <see cref="ValueChanged"/> also allow the value to be driven from outside.
/// </summary>
public sealed partial class FormField : Component
{
    /// <summary>The field name used by <see cref="FormController"/>.</summary>
    public string Name { get; set; } = "";

    /// <summary>The initial value. Used only the first time the field is registered.</summary>
    public string? DefaultValue { get; set; }

    /// <summary>
    /// A controlled value. When set, it is synchronized into the model, so the caller can update the field from outside.
    /// Leave <c>null</c> to let the input drive the value.
    /// </summary>
    public string? Value { get; set; }

    /// <summary>Receives each accepted value and supports <c>@bind-Value</c>.</summary>
    public Action<string>? ValueChanged { get; set; }

    /// <summary>Validation rules, run in order; the first non-null message wins.</summary>
    public IReadOnlyList<FormValidator>? Validators { get; set; }

    /// <summary>When true, unregisters the field from the <see cref="FormController"/> when this component unmounts.</summary>
    public bool ShouldUnregister { get; set; }

    public NodeList? Children { get; set; }

    protected override Node Build()
    {
        var form = Use<Form.Scope>();
        var controller = form.Controller;
        _ = controller.Revision;
        var state = controller.Register(Name, Value ?? DefaultValue, Validators);
        state.ValueChanged = ValueChanged;
        UseEffect(() =>
        {
            if (Value is not null) controller.SyncExternalValue(Name, Value);
            return null;
        }, Value, Name);
        UseEffect(() =>
        {
            string fieldName = Name;
            bool unregister = ShouldUnregister;
            return () =>
            {
                if (unregister) controller.Unregister(fieldName);
            };
        }, controller, Name, ShouldUnregister);
        return Provide(new FormFieldScope(controller, state), new Fragment(Children ?? new NodeList()));
    }
}

/// <summary>The field snapshot read by <see cref="FormItem"/>, <see cref="FormLabel"/>, <see cref="FormControl"/>, and <see cref="FormMessage"/>.</summary>
internal sealed class FormFieldScope(FormController controller, FormFieldState state)
{
    internal FormController Controller { get; } = controller;
    internal FormFieldState State { get; } = state;
    internal string Name => State.Name;
    internal string? Error => State.Error;
    internal string Value => State.Value;
}

/// <summary>
/// Groups a label, control, description, and message for one field and owns their stable IDs, following the shadcn
/// <c>form-item</c> structure.
/// </summary>
public sealed partial class FormItem : Component
{
    readonly string _id = FormParts.NextId("form-item");
    readonly Ref<Element> _element = new();
    readonly FormItemScope _scope;

    public FormItem() => _scope = new FormItemScope(_id, _element);

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        _ = Use<FormFieldScope>();
        var item = new Div { Ref = _element, Children = Children ?? new NodeList() };
        item.MergeAttributes(Rest);
        item.Attributes["data-slot"] = "form-item";
        item.Class = TailwindMerge.Cn("grid gap-2", item.Class.Text, Class);
        return Provide(_scope, item);
    }
}

/// <summary>IDs and element lookup shared by the parts inside one <see cref="FormItem"/>.</summary>
internal sealed class FormItemScope(string id, Ref<Element> element)
{
    internal string Id { get; } = id;
    internal string FormItemId => Id + "-form-item";
    internal string DescriptionId => Id + "-form-item-description";
    internal string MessageId => Id + "-form-item-message";
    internal Ref<Element> Element { get; } = element;

    /// <summary>Focuses the control identified by <see cref="FormItemId"/> (or the first focusable control) and activates toggle controls.</summary>
    internal bool FocusControl(FocusOrigin origin)
    {
        if (Element.Current is not { } root) return false;
        var control = FormParts.FindById(root, FormItemId) ?? FormParts.FirstFocusable(root);
        // A composite control (radio group, toggle group, one-time code) carries the ID on a non-focusable container:
        // focus its roving tab stop (the checked radio, the active item) without activating it, like a browser label.
        bool composite = false;
        if (control is { IsFocusable: false } container && FormParts.FirstTabStop(container) is { } tabStop)
        {
            control = tabStop;
            composite = true;
        }
        if (control is null || !control.IsFocusable || !control.IsVisible || control.IsDisabled) return false;
        if (composite) return control.Focus(new FocusOptions { Origin = origin });
        if (!control.Focus(new FocusOptions { Origin = origin })) return false;
        if (control is ButtonElement { Role: Role.CheckBox or Role.Switch or Role.Radio or Role.ComboBox }
            || (control is ButtonElement && string.Equals(control.GetAttribute("data-slot"), "date-picker-trigger", StringComparison.Ordinal)))
            root.Root?.Input.Activate(control);
        return true;
    }
}

/// <summary>The field label. Turns destructive when the field has an error and focuses the control when clicked.</summary>
public sealed partial class FormLabel : Component
{
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var field = Use<FormFieldScope>();
        var item = Use<FormItemScope>();
        bool error = field.Error is not null;
        var attributes = new AttributeDictionary(Rest);
        attributes["data-error"] = FormParts.Bool(error);
        attributes["data-form-label"] = "true";
        var label = new Label
        {
            Id = null,
            For = item.FormItemId,
            Class = TailwindMerge.Cn("data-[error=true]:text-destructive", Class),
            Ref = Ref,
            Children = Children ?? new NodeList(),
            Rest = attributes,
            OnClick = e =>
            {
                if (e.DefaultPrevented) return;
                var origin = e.IsSynthetic ? FocusOrigin.Programmatic : FocusOrigin.Pointer;
                if (item.FocusControl(origin)) e.PreventDefault();
            },
        };
        return label;
    }
}

/// <summary>
/// Applies the field's ID and validation ARIA attributes to its single child control and binds the child's value to
/// the form model. Supports <see cref="Input"/>, <see cref="Textarea"/>, and the built-in <c>AwAUI.UI.Input</c> /
/// <c>AwAUI.UI.TextArea</c> nodes. For a custom control, set <see cref="FormField.ValueChanged"/> and bind the control
/// yourself; the ID and ARIA attributes are still applied to the first nested input element.
/// </summary>
public sealed partial class FormControl : Component
{
    public NodeList? Children { get; set; }

    protected override Node Build()
    {
        var field = Use<FormFieldScope>();
        var item = Use<FormItemScope>();
        string id = item.FormItemId;
        string describedBy = field.Error is null ? item.DescriptionId : item.DescriptionId + " " + item.MessageId;
        var child = Slot.SingleChild(Children);

        UseEffect(() =>
        {
            if (GetRootElements() is not { Count: > 0 } roots) return null;
            bool stampedId = false;
            foreach (var root in roots)
                foreach (var input in FormParts.Inputs(root))
                {
                    if (!stampedId)
                    {
                        input.SetAttributeOverride("id", id);
                        stampedId = true;
                    }
                    input.SetAttributeOverride("aria-invalid", field.Error is null ? "false" : "true");
                    input.SetAttributeOverride("aria-describedby", describedBy);
                    input.SetAttributeOverride("data-form-control", "true");
                }
            return null;
        }, id, describedBy, field.Error is null);

        switch (child)
        {
            case ShadcnInput input:
                return BindInput(input, field, id, describedBy);
            case ShadcnTextarea textarea:
                return BindTextarea(textarea, field, id, describedBy);
            case BuiltInTextarea textarea:
                return BindBuiltInTextarea(textarea, field, id, describedBy);
            case BuiltInInput input:
                return BindBuiltInInput(input, field, id, describedBy);
            case Checkbox checkbox:
                return BindCheckbox(checkbox, field, id, describedBy);
            case Switch toggleSwitch:
                return BindSwitch(toggleSwitch, field, id, describedBy);
            case Select select:
                return BindSelect(select, field, id, describedBy);
            case NativeSelect nativeSelect:
                return BindNativeSelect(nativeSelect, field, id, describedBy);
            case RadioGroup radioGroup:
                return BindRadioGroup(radioGroup, field, id, describedBy);
            case Slider slider:
                return BindSlider(slider, field, id, describedBy);
            case Combobox combobox:
                return BindCombobox(combobox, field, id, describedBy);
            case DatePicker datePicker:
                return BindDatePicker(datePicker, field, id, describedBy);
            case InputOTP inputOtp:
                return BindInputOtp(inputOtp, field, describedBy);
            case ToggleGroup toggleGroup:
                return BindToggleGroup(toggleGroup, field, id, describedBy);
            default:
                // Custom control: keep it as-is; the effect above adds the IDs and ARIA to the first nested input.
                return new Fragment(Children ?? new NodeList());
        }
    }

    static Checkbox BindCheckbox(Checkbox source, FormFieldScope field, string id, string describedBy)
    {
        bool isChecked = string.Equals(field.Value, "true", StringComparison.OrdinalIgnoreCase);
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var external = source.CheckedChanged + source.OnCheckedChange;
        return new Checkbox
        {
            Key = source.Key,
            Id = id,
            Name = source.Name ?? field.Name,
            Value = source.Value,
            Required = source.Required,
            Invalid = source.Invalid || field.Error is not null,
            Checked = isChecked,
            CheckedChanged = value =>
            {
                field.Controller.SetValue(field.Name, value ? "true" : "false");
                external?.Invoke(value);
            },
            Indeterminate = source.Indeterminate,
            IndeterminateChanged = source.IndeterminateChanged,
            Disabled = source.Disabled,
            Class = source.Class,
            Ref = source.Ref,
            OnClick = source.OnClick,
            Rest = attributes,
        };
    }

    static Switch BindSwitch(Switch source, FormFieldScope field, string id, string describedBy)
    {
        bool isChecked = string.Equals(field.Value, "true", StringComparison.OrdinalIgnoreCase);
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var external = source.CheckedChanged + source.OnCheckedChange;
        return new Switch
        {
            Key = source.Key,
            Id = id,
            Name = source.Name ?? field.Name,
            Value = source.Value,
            Required = source.Required,
            Invalid = source.Invalid || field.Error is not null,
            Checked = isChecked,
            CheckedChanged = value =>
            {
                field.Controller.SetValue(field.Name, value ? "true" : "false");
                external?.Invoke(value);
            },
            Disabled = source.Disabled,
            Size = source.Size,
            Class = source.Class,
            Ref = source.Ref,
            OnClick = source.OnClick,
            Rest = attributes,
        };
    }

    static Select BindSelect(Select source, FormFieldScope field, string id, string describedBy)
    {
        var external = source.ValueChanged + source.OnValueChange;
        return new Select
        {
            Key = source.Key,
            Value = field.Value,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value);
                external?.Invoke(value);
            },
            Open = source.Open,
            DefaultOpen = source.DefaultOpen,
            OpenChanged = source.OpenChanged,
            OnOpenChange = source.OnOpenChange,
            Disabled = source.Disabled,
            Required = source.Required,
            FormControlId = id,
            FormDescribedBy = describedBy,
            FormInvalid = field.Error is not null,
            FormOnBlur = () => field.Controller.Touch(field.Name),
            Children = source.Children,
        };
    }

    static NativeSelect BindNativeSelect(NativeSelect source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        attributes["id"] ??= id;
        var external = source.ValueChanged + source.OnValueChange;
        return new NativeSelect
        {
            Key = source.Key,
            Value = field.Value,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value);
                external?.Invoke(value);
            },
            Disabled = source.Disabled,
            Required = source.Required,
            Name = source.Name ?? field.Name,
            Invalid = source.Invalid || field.Error is not null,
            Size = source.Size,
            Class = source.Class,
            WrapperClass = source.WrapperClass,
            Children = source.Children,
            Rest = attributes,
        };
    }

    static RadioGroup BindRadioGroup(RadioGroup source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var external = source.ValueChanged + source.OnValueChange;
        return new RadioGroup
        {
            Key = source.Key,
            Id = source.Id ?? id,
            Name = source.Name ?? field.Name,
            Value = field.Value,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value);
                external?.Invoke(value);
            },
            Disabled = source.Disabled,
            Required = source.Required,
            Invalid = source.Invalid || field.Error is not null,
            Loop = source.Loop,
            Orientation = source.Orientation,
            Dir = source.Dir,
            Class = source.Class,
            Ref = source.Ref,
            Children = source.Children,
            Rest = attributes,
        };
    }

    static Slider BindSlider(Slider source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        if (source.Values is not null || source.DefaultValues is not null)
        {
            var parsedValues = ParseDoubleList(field.Value) ?? source.Values ?? source.DefaultValues;
            var externalRange = source.ValuesChanged + source.OnValuesChanged + source.OnValuesChange;
            return new Slider
            {
                Key = source.Key,
                Id = id,
                Name = source.Name ?? field.Name,
                Min = source.Min,
                Max = source.Max,
                Step = source.Step,
                Orientation = source.Orientation,
                Inverted = source.Inverted,
                Dir = source.Dir,
                Values = parsedValues,
                DefaultValues = source.DefaultValues,
                ValuesChanged = next =>
                {
                    field.Controller.SetValue(field.Name, string.Join(",", next.Select(v => v.ToString("G", CultureInfo.InvariantCulture))));
                    externalRange?.Invoke(next);
                },
                OnValuesCommit = source.OnValuesCommit,
                MinStepsBetweenThumbs = source.MinStepsBetweenThumbs,
                ValueText = source.ValueText,
                FormatValueText = source.FormatValueText,
                Disabled = source.Disabled,
                ReadOnly = source.ReadOnly,
                ShowTooltip = source.ShowTooltip,
                Class = source.Class,
                Ref = source.Ref,
                Rest = attributes,
            };
        }

        double parsed = double.TryParse(field.Value, NumberStyles.Float,
            CultureInfo.InvariantCulture, out double v)
            ? v
            : source.DefaultValue ?? source.Min;
        var external = source.ValueChanged + source.OnValueChange;
        return new Slider
        {
            Key = source.Key,
            Id = id,
            Name = source.Name ?? field.Name,
            Min = source.Min,
            Max = source.Max,
            Step = source.Step,
            Orientation = source.Orientation,
            Inverted = source.Inverted,
            Dir = source.Dir,
            Value = parsed,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value.ToString("G", CultureInfo.InvariantCulture));
                external?.Invoke(value);
            },
            OnValueCommit = source.OnValueCommit,
            ValueText = source.ValueText,
            FormatValueText = source.FormatValueText,
            Disabled = source.Disabled,
            ReadOnly = source.ReadOnly,
            ShowTooltip = source.ShowTooltip,
            Class = source.Class,
            Ref = source.Ref,
            Rest = attributes,
        };
    }

    static Combobox BindCombobox(Combobox source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        if (source.Multiple)
        {
            var externalValues = source.ValuesChanged + source.OnValuesChange;
            return new Combobox
            {
                Key = source.Key,
                Id = source.Id ?? id,
                Multiple = true,
                Values = SplitList(field.Value),
                ValuesChanged = next =>
                {
                    field.Controller.SetValue(field.Name, string.Join(",", next));
                    externalValues?.Invoke(next);
                },
                Open = source.Open,
                DefaultOpen = source.DefaultOpen,
                OpenChanged = source.OpenChanged,
                OnOpenChange = source.OnOpenChange,
                Placeholder = source.Placeholder,
                Disabled = source.Disabled,
                Invalid = source.Invalid || field.Error is not null,
                Clearable = source.Clearable,
                ShowClear = source.ShowClear,
                Loop = source.Loop,
                Side = source.Side,
                Align = source.Align,
                SideOffset = source.SideOffset,
                Filter = source.Filter,
                Class = source.Class,
                Ref = source.Ref,
                PopupClass = source.PopupClass,
                Children = source.Children,
                Rest = attributes,
            };
        }

        var external = source.ValueChanged + source.OnValueChange;
        return new Combobox
        {
            Key = source.Key,
            Id = source.Id ?? id,
            Value = field.Value,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value ?? "");
                external?.Invoke(value);
            },
            Open = source.Open,
            DefaultOpen = source.DefaultOpen,
            OpenChanged = source.OpenChanged,
            OnOpenChange = source.OnOpenChange,
            Placeholder = source.Placeholder,
            Disabled = source.Disabled,
            Invalid = source.Invalid || field.Error is not null,
            Clearable = source.Clearable,
            ShowClear = source.ShowClear,
            Loop = source.Loop,
            Side = source.Side,
            Align = source.Align,
            SideOffset = source.SideOffset,
            Filter = source.Filter,
            Class = source.Class,
            Ref = source.Ref,
            PopupClass = source.PopupClass,
            Children = source.Children,
            Rest = attributes,
        };
    }

    static DatePicker BindDatePicker(DatePicker source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var copy = new DatePicker
        {
            Key = source.Key,
            Id = source.Id ?? id,
            Mode = source.Mode,
            RangePlaceholder = source.RangePlaceholder,
            RangeFormat = source.RangeFormat,
            RangeSeparator = source.RangeSeparator,
            Open = source.Open,
            DefaultOpen = source.DefaultOpen,
            OpenChanged = source.OpenChanged,
            OnOpenChange = source.OnOpenChange,
            Placeholder = source.Placeholder,
            Format = source.Format,
            Culture = source.Culture,
            MinDate = source.MinDate,
            MaxDate = source.MaxDate,
            FromDate = source.FromDate,
            ToDate = source.ToDate,
            DisabledDates = source.DisabledDates,
            IsDateDisabled = source.IsDateDisabled,
            FirstDayOfWeek = source.FirstDayOfWeek,
            WeekStartsOn = source.WeekStartsOn,
            NumberOfMonths = source.NumberOfMonths,
            Month = source.Month,
            MonthChanged = source.MonthChanged,
            DefaultDisplayDate = source.DefaultDisplayDate,
            ShowOutsideDays = source.ShowOutsideDays,
            ShowWeekNumbers = source.ShowWeekNumbers,
            CaptionLayout = source.CaptionLayout,
            ShowYearNavigation = source.ShowYearNavigation,
            FromYear = source.FromYear,
            ToYear = source.ToYear,
            Presets = source.Presets,
            Invalid = source.Invalid || field.Error is not null,
            ShowClear = source.ShowClear,
            ClearLabel = source.ClearLabel,
            ContentLabel = source.ContentLabel,
            CloseOnSelect = source.CloseOnSelect,
            Side = source.Side,
            Align = source.Align,
            SideOffset = source.SideOffset,
            CollisionPadding = source.CollisionPadding,
            Dir = source.Dir,
            Disabled = source.Disabled,
            Class = source.Class,
            Ref = source.Ref,
            Rest = attributes,
        };

        if (source.Mode == CalendarSelectionMode.Range)
        {
            var (start, end) = ParseDateRange(field.Value);
            var externalRange = source.RangeChanged + source.OnRangeChange;
            copy.RangeStart = start;
            copy.RangeEnd = end;
            copy.IsRangeControlled = true;
            copy.RangeChanged = (s, e) =>
            {
                string encoded = s is null ? "" : e is null
                    ? s.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : s.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".." + e.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                field.Controller.SetValue(field.Name, encoded);
                externalRange?.Invoke(s, e);
            };
        }
        else if (source.Mode == CalendarSelectionMode.Multiple)
        {
            var externalMultiple = source.SelectedDatesChanged + source.OnSelectedDatesChange;
            copy.SelectedDates = ParseDateList(field.Value);
            copy.IsSelectedDatesControlled = true;
            copy.SelectedDatesChanged = dates =>
            {
                field.Controller.SetValue(field.Name, string.Join(",", dates.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
                externalMultiple?.Invoke(dates);
            };
        }
        else
        {
            var externalSingle = source.SelectedDateChanged + source.OnSelect + source.OnSelectedDateChange;
            copy.SelectedDate = ParseDate(field.Value);
            copy.IsSelectedDateControlled = true;
            copy.SelectedDateChanged = value =>
            {
                field.Controller.SetValue(field.Name, value is { } dt ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "");
                externalSingle?.Invoke(value);
            };
        }
        return copy;
    }

    static InputOTP BindInputOtp(InputOTP source, FormFieldScope field, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var external = source.ValueChanged + source.OnValueChange;
        return new InputOTP
        {
            Key = source.Key,
            Id = source.Id,
            Name = source.Name ?? field.Name,
            Value = field.Value,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value);
                external?.Invoke(value);
            },
            OnComplete = source.OnComplete,
            Disabled = source.Disabled,
            ReadOnly = source.ReadOnly,
            Mask = source.Mask,
            AutoFocus = source.AutoFocus,
            Required = source.Required,
            Invalid = source.Invalid || field.Error is not null,
            MaxLength = source.MaxLength,
            Pattern = source.Pattern,
            AriaLabel = source.AriaLabel,
            Class = source.Class,
            ContainerClass = source.ContainerClass,
            Ref = source.Ref,
            Children = source.Children,
            Rest = attributes,
        };
    }

    static ToggleGroup BindToggleGroup(ToggleGroup source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var copy = new ToggleGroup
        {
            Key = source.Key,
            Id = source.Id ?? id,
            Multiple = source.Multiple,
            AllowEmpty = source.AllowEmpty,
            Disabled = source.Disabled,
            Loop = source.Loop,
            Orientation = source.Orientation,
            Dir = source.Dir,
            Size = source.Size,
            Variant = source.Variant,
            Spacing = source.Spacing,
            Class = source.Class,
            Ref = source.Ref,
            Children = source.Children,
            Rest = attributes,
        };
        if (source.Multiple)
        {
            var externalValues = source.ValuesChanged + source.OnValuesChange;
            copy.Values = SplitList(field.Value);
            copy.ValuesChanged = next =>
            {
                field.Controller.SetValue(field.Name, string.Join(",", next));
                externalValues?.Invoke(next);
            };
        }
        else
        {
            var external = source.ValueChanged + source.OnValueChange;
            copy.Value = field.Value;
            copy.ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value);
                external?.Invoke(value);
            };
        }
        return copy;
    }

    static ShadcnInput BindInput(ShadcnInput source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var externalChanged = source.ValueChanged;
        var externalSubmit = source.OnSubmit;
        var copy = new ShadcnInput
        {
            Key = source.Key,
            Id = id,
            Name = source.Name ?? field.Name,
            Value = field.Value,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value);
                externalChanged?.Invoke(value);
            },
            InputType = source.InputType,
            InputMode = source.InputMode,
            EnterKeyHint = source.EnterKeyHint,
            AutoCorrect = source.AutoCorrect,
            AutoCapitalize = source.AutoCapitalize,
            ShowSuggestions = source.ShowSuggestions,
            IsSensitive = source.IsSensitive,
            Placeholder = source.Placeholder,
            MaxLength = source.MaxLength,
            Invalid = source.Invalid || field.Error is not null,
            Required = source.Required,
            AutoFocus = source.AutoFocus,
            Disabled = source.Disabled,
            ReadOnly = source.ReadOnly,
            Class = source.Class,
            Ref = source.Ref,
            OnInput = source.OnInput,
            OnChange = source.OnChange,
            OnSubmit = e =>
            {
                externalSubmit?.Invoke(e);
                if (!e.DefaultPrevented) SubmitFromInput(field.Controller);
            },
            Rest = attributes,
        };
        return copy;
    }

    static ShadcnTextarea BindTextarea(ShadcnTextarea source, FormFieldScope field, string id, string describedBy)
    {
        var attributes = FormParts.ControlAttributes(source.Rest, field, describedBy);
        var externalChanged = source.ValueChanged;
        var copy = new ShadcnTextarea
        {
            Key = source.Key,
            Id = id,
            Name = source.Name ?? field.Name,
            Value = field.Value,
            ValueChanged = value =>
            {
                field.Controller.SetValue(field.Name, value);
                externalChanged?.Invoke(value);
            },
            Placeholder = source.Placeholder,
            MaxLength = source.MaxLength,
            Rows = source.Rows,
            Resize = source.Resize,
            Invalid = source.Invalid || field.Error is not null,
            Required = source.Required,
            AutoFocus = source.AutoFocus,
            Disabled = source.Disabled,
            ReadOnly = source.ReadOnly,
            Class = source.Class,
            Ref = source.Ref,
            OnInput = source.OnInput,
            OnChange = source.OnChange,
            OnSubmit = source.OnSubmit,
            Rest = attributes,
        };
        return copy;
    }

    static BuiltInInput BindBuiltInInput(BuiltInInput source, FormFieldScope field, string id, string describedBy)
    {
        var externalSubmit = source.OnSubmit;
        var copy = new BuiltInInput
        {
            Key = source.Key,
            Id = id,
            Value = field.Value,
            Placeholder = source.Placeholder,
            InputType = source.InputType,
            InputMode = source.InputMode,
            EnterKeyHint = source.EnterKeyHint,
            AutoCorrect = source.AutoCorrect,
            AutoCapitalize = source.AutoCapitalize,
            ShowSuggestions = source.ShowSuggestions,
            IsSensitive = source.IsSensitive,
            Disabled = source.Disabled,
            ReadOnly = source.ReadOnly,
            Class = source.Class,
            Style = source.Style,
            Ref = source.Ref,
            Role = source.Role,
            AriaLabel = source.AriaLabel,
            TabIndex = source.TabIndex,
            ScrollController = source.ScrollController,
            CaretBlinkInterval = source.CaretBlinkInterval,
            OnInput = e =>
            {
                field.Controller.SetValue(field.Name, e.Value);
                source.OnInput?.Invoke(e);
            },
            OnChange = source.OnChange,
            OnSubmit = e =>
            {
                externalSubmit?.Invoke(e);
                if (!e.DefaultPrevented) SubmitFromInput(field.Controller);
            },
        };
        copy.MergeAttributes(source.Attributes);
        FormParts.ApplyControlAttributes(copy, field, describedBy);
        return copy;
    }

    static void SubmitFromInput(FormController controller)
    {
        if (controller.OnSubmitAsync is not null) _ = controller.SubmitAsync();
        else controller.Submit();
    }

    static IReadOnlyList<string> SplitList(string? value)
    {
        if (string.IsNullOrEmpty(value)) return Array.Empty<string>();
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    static IReadOnlyList<double>? ParseDoubleList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<double>(parts.Length);
        foreach (var part in parts)
            if (double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                list.Add(d);
        return list.Count > 0 ? list : null;
    }

    static DateTime? ParseDate(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt.Date
            : null;

    static (DateTime? Start, DateTime? End) ParseDateRange(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (null, null);
        int sep = value.IndexOf("..", StringComparison.Ordinal);
        if (sep < 0) return (ParseDate(value), null);
        return (ParseDate(value.Substring(0, sep)), ParseDate(value.Substring(sep + 2)));
    }

    static IReadOnlyList<DateTime> ParseDateList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<DateTime>();
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<DateTime>(parts.Length);
        foreach (var part in parts)
            if (ParseDate(part) is { } dt) list.Add(dt);
        return list;
    }

    static BuiltInTextarea BindBuiltInTextarea(BuiltInTextarea source, FormFieldScope field, string id, string describedBy)
    {
        var copy = new BuiltInTextarea
        {
            Key = source.Key,
            Id = id,
            Value = field.Value,
            Placeholder = source.Placeholder,
            Disabled = source.Disabled,
            ReadOnly = source.ReadOnly,
            Class = source.Class,
            Style = source.Style,
            Ref = source.Ref,
            Role = source.Role,
            AriaLabel = source.AriaLabel,
            TabIndex = source.TabIndex,
            ScrollController = source.ScrollController,
            CaretBlinkInterval = source.CaretBlinkInterval,
            OnInput = e =>
            {
                field.Controller.SetValue(field.Name, e.Value);
                source.OnInput?.Invoke(e);
            },
            OnChange = source.OnChange,
            OnSubmit = source.OnSubmit,
        };
        copy.MergeAttributes(source.Attributes);
        FormParts.ApplyControlAttributes(copy, field, describedBy);
        return copy;
    }
}

/// <summary>A helper paragraph under the control; its ID is included in the control's <c>aria-describedby</c>.</summary>
public sealed partial class FormDescription : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        _ = Use<FormFieldScope>();
        var item = Use<FormItemScope>();
        var paragraph = new FormParts.Paragraph
        {
            Id = item.DescriptionId,
            Children = Children ?? new NodeList(),
        };
        paragraph.MergeAttributes(Rest);
        paragraph.Attributes["data-slot"] = "form-description";
        paragraph.Class = TailwindMerge.Cn("text-sm text-muted-foreground", paragraph.Class.Text, Class);
        return paragraph;
    }
}

/// <summary>The field's error message. Renders nothing (no element) when the field is valid and there is no fallback content.</summary>
public sealed partial class FormMessage : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var field = Use<FormFieldScope>();
        var item = Use<FormItemScope>();
        string? error = field.Error;
        if (error is null && (Children is null || Children.Count == 0)) return new Fragment();
        var paragraph = new FormParts.Paragraph { Id = item.MessageId };
        if (error is not null) paragraph.Children.Add(error);
        else paragraph.Children.AddRange(Children);
        paragraph.MergeAttributes(Rest);
        paragraph.Attributes["data-slot"] = "form-message";
        paragraph.Class = TailwindMerge.Cn("text-sm text-destructive", paragraph.Class.Text, Class);
        return paragraph;
    }
}

internal static class FormParts
{
    static long s_nextId;

    internal static string NextId(string part) =>
        "aw-" + part + "-" + Interlocked.Increment(ref s_nextId).ToString(CultureInfo.InvariantCulture);

    internal static string Bool(bool value) => value ? "true" : "false";

    /// <summary>Copies a caller's attributes and applies the control's ID/validation ARIA state.</summary>
    internal static AttributeDictionary ControlAttributes(AttributeDictionary? source, FormFieldScope field, string describedBy)
    {
        var attributes = new AttributeDictionary(source);
        attributes["data-form-control"] = "true";
        attributes["aria-invalid"] = field.Error is null ? "false" : "true";
        attributes["aria-describedby"] = describedBy;
        Action<FocusEvent>? existingFocusOut = attributes["onfocusout"] as Action<FocusEvent>;
        attributes["onfocusout"] = (Action<FocusEvent>)(e =>
        {
            existingFocusOut?.Invoke(e);
            if (e.CurrentTarget is not { } current || e.RelatedTarget is null || !current.IsInclusiveAncestorOf(e.RelatedTarget))
                field.Controller.Touch(field.Name);
        });
        return attributes;
    }

    internal static void ApplyControlAttributes(ElementNode node, FormFieldScope field, string describedBy)
    {
        node.Attributes["data-form-control"] = "true";
        node.Attributes["aria-invalid"] = field.Error is null ? "false" : "true";
        node.Attributes["aria-describedby"] = describedBy;
        node.OnFocusOut = EventComposition.Compose(node.OnFocusOut, e =>
        {
            if (e.CurrentTarget is not { } current || e.RelatedTarget is null || !current.IsInclusiveAncestorOf(e.RelatedTarget))
                field.Controller.Touch(field.Name);
        });
    }

    internal static Element? FindById(Element root, string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var pending = new Stack<Element>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            if (string.Equals(element.Id, id, StringComparison.Ordinal)) return element;
            var children = element.ElementChildren;
            for (int i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        }
        return null;
    }

    internal static IEnumerable<InputElement> Inputs(Element element)
    {
        if (element is InputElement input) yield return input;
        var children = element.ElementChildren;
        for (int i = 0; i < children.Count; i++)
            foreach (var nested in Inputs(children[i])) yield return nested;
    }

    internal static Element? FirstFocusable(Element root)
    {
        var pending = new Stack<Element>();
        var children = root.ElementChildren;
        for (int i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            if (element.IsFocusable && element.IsVisible) return element;
            var nested = element.ElementChildren;
            for (int i = nested.Count - 1; i >= 0; i--) pending.Push(nested[i]);
        }
        return null;
    }

    /// <summary>The first visible, enabled descendant in the tab order (a roving group's current tab stop).</summary>
    internal static Element? FirstTabStop(Element root)
    {
        var pending = new Stack<Element>();
        var children = root.ElementChildren;
        for (int i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            if (element.IsFocusable && element.IsVisible && !element.IsDisabled && (element.TabIndex ?? 0) >= 0) return element;
            var nested = element.ElementChildren;
            for (int i = nested.Count - 1; i >= 0; i--) pending.Push(nested[i]);
        }
        return null;
    }

    /// <summary>The element node for a <c>p</c>; Form's description and message are real paragraphs.</summary>
    internal sealed class Paragraph : ElementNode
    {
        protected override Element CreateElement() => new Element("p");
    }
}
