using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Controls.Primitives;

/// <summary>
/// Validates one form field value and returns an error message, or <c>null</c> when the value is valid.
/// Rules run in order and the first failure wins.
/// </summary>
/// <param name="value">The field's current value. Its type is the value type exposed by the control.</param>
public delegate string? FormValidator(object? value);

/// <summary>
/// Asynchronously validates one form field value and returns an error message, or <c>null</c> when the value is valid.
/// </summary>
/// <param name="value">The field's current value. Its type is the value type exposed by the control.</param>
/// <param name="cancellationToken">Cancellation requested by a newer validation pass or by the caller.</param>
public delegate Task<string?> AsyncFormValidator(object? value, CancellationToken cancellationToken);

/// <summary>Ready-made <see cref="FormValidator"/> factories.</summary>
public static class FormValidators
{
    /// <summary>Fails when the value is null or a null, empty, or whitespace string.</summary>
    public static FormValidator Required(string message = "This field is required.") =>
        value => IsEmpty(value) ? message : null;

    /// <summary>Fails when the text representation is shorter than <paramref name="length"/>.</summary>
    public static FormValidator MinLength(int length, string? message = null)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        return value => Text(value).Length >= length ? null
            : message ?? string.Format(CultureInfo.InvariantCulture, "Use at least {0} characters.", length);
    }

    /// <summary>Fails when the text representation is longer than <paramref name="length"/>.</summary>
    public static FormValidator MaxLength(int length, string? message = null)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        return value => Text(value).Length <= length ? null
            : message ?? string.Format(CultureInfo.InvariantCulture, "Use at most {0} characters.", length);
    }

    /// <summary>Fails when the text representation does not match the regular expression in full.</summary>
    public static FormValidator Pattern(string pattern, string message = "The value has the wrong format.")
    {
        if (pattern is null) throw new ArgumentNullException(nameof(pattern));
        var regex = new Regex(pattern, RegexOptions.CultureInvariant);
        return value =>
        {
            string text = Text(value);
            var match = regex.Match(text);
            return match.Success && match.Index == 0 && match.Length == text.Length ? null : message;
        };
    }

    /// <summary>A pragmatic e-mail check (non-empty local part, one <c>@</c>, dotted domain).</summary>
    public static FormValidator Email(string message = "Enter a valid e-mail address.") =>
        value => string.IsNullOrWhiteSpace(value as string) || !s_email.IsMatch((string)value!) ? message : null;

    /// <summary>Wraps an arbitrary predicate and message.</summary>
    public static FormValidator Custom(Func<object?, bool> isValid, string message)
    {
        if (isValid is null) throw new ArgumentNullException(nameof(isValid));
        if (message is null) throw new ArgumentNullException(nameof(message));
        return value => isValid(value) ? null : message;
    }

    internal static bool IsEmpty(object? value) =>
        value is null || value is string text && string.IsNullOrWhiteSpace(text);

    static string Text(object? value) =>
        value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    static readonly Regex s_email = new(
        @"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant);
}

/// <summary>Registration information supplied by an input control or by application code.</summary>
public sealed class FormFieldRegistration
{
    /// <summary>The stable field name. Registration is ignored when this is null or empty.</summary>
    public string Name { get; set; } = "";

    /// <summary>Reads the current value from its owner. The value is refreshed before every validation pass.</summary>
    public Func<object?>? GetValue { get; set; }

    /// <summary>Writes a model value back to its owner. Used by <see cref="FormContext.SetValue"/> and <see cref="FormContext.Reset"/>.</summary>
    public Action<object?>? SetValue { get; set; }

    /// <summary>The initial value for a field that does not supply <see cref="GetValue"/>.</summary>
    public object? InitialValue { get; set; }

    /// <summary>Synchronous validation rules, run in order; the first non-null message wins.</summary>
    public IReadOnlyList<FormValidator>? Validators { get; set; }

    /// <summary>Asynchronous validation rules, run after all synchronous rules pass.</summary>
    public IReadOnlyList<AsyncFormValidator>? AsyncValidators { get; set; }

    /// <summary>Whether a non-empty value is required.</summary>
    public bool Required { get; set; }

    /// <summary>The message used when <see cref="Required"/> fails. Null uses the default required message.</summary>
    public string? RequiredMessage { get; set; }

    /// <summary>Reads whether the field is currently disabled. Disabled fields are skipped and do not produce errors.</summary>
    public Func<bool>? IsDisabled { get; set; }

    /// <summary>Reads whether the field is currently read-only. Read-only fields are still validated.</summary>
    public Func<bool>? IsReadOnly { get; set; }

    /// <summary>Returns the element to focus when this field is the first invalid field.</summary>
    public Func<Element?>? FocusTarget { get; set; }

    /// <summary>
    /// Identity of one registration owner. Controls use this to make cleanup conditional when another owner replaces
    /// the same field name. Application registrations normally leave it null.
    /// </summary>
    public object? Owner { get; set; }
}

/// <summary>Per-field state owned by a <see cref="FormContext"/>.</summary>
public sealed class FormFieldState
{
    internal FormFieldState(string name, object? initialValue)
    {
        Name = name;
        InitialValue = initialValue;
        Value = initialValue;
    }

    /// <summary>The field name.</summary>
    public string Name { get; }

    /// <summary>The latest value known to the form model.</summary>
    public object? Value { get; internal set; }

    /// <summary>The current error message, or <c>null</c> when the field is valid.</summary>
    public string? Error { get; internal set; }

    /// <summary>The current validation message. This is an alias of <see cref="Error"/>.</summary>
    public string? ValidationMessage => Error;

    /// <summary>Whether the field currently has an error.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether the value has changed since registration or the last reset.</summary>
    public bool IsDirty { get; internal set; }

    /// <summary>Whether the containing form has been submitted at least once.</summary>
    public bool IsSubmitted { get; internal set; }

    /// <summary>Whether asynchronous validation is currently running for this field.</summary>
    public bool IsValidating { get; internal set; }

    /// <summary>Whether the field is required.</summary>
    public bool Required { get; internal set; }

    /// <summary>Whether the field is currently read-only according to its most recent registration.</summary>
    public bool IsReadOnly => ReadOnlyProbe?.Invoke() == true;

    /// <summary>The most recent validation task started by a value change, if still relevant.</summary>
    public Task? ValidationTask { get; internal set; }

    internal object? InitialValue { get; }
    internal Func<object?>? ValueGetter { get; set; }
    internal Action<object?>? ValueSetter { get; set; }
    internal IReadOnlyList<FormValidator>? Validators { get; set; }
    internal IReadOnlyList<AsyncFormValidator>? AsyncValidators { get; set; }
    internal string? RequiredMessage { get; set; }
    internal Func<bool>? DisabledProbe { get; set; }
    internal Func<bool>? ReadOnlyProbe { get; set; }
    internal Func<Element?>? FocusTarget { get; set; }
    internal object? Owner { get; set; }
    internal int ValidationVersion;
    internal CancellationTokenSource? ValidationCts;
}

/// <summary>One entry in a form error summary.</summary>
public sealed class FormFieldError
{
    internal FormFieldError(FormFieldState field)
    {
        Field = field;
        Name = field.Name;
        Message = field.Error ?? "";
    }

    /// <summary>The field name.</summary>
    public string Name { get; }

    /// <summary>The validation message.</summary>
    public string Message { get; }

    /// <summary>The complete field state.</summary>
    public FormFieldState Field { get; }
}
