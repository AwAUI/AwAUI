using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Controls.Primitives;

/// <summary>
/// Headless form model and validation primitive: it registers named fields, keeps their values, runs synchronous and
/// asynchronous validators, submits the form, summarizes errors, and focuses the first invalid field.
/// </summary>
/// <remarks>
/// The context is UI-independent apart from optional focus targets. Controls register themselves when a nearest
/// ancestor provides the context; applications can also register model-only fields directly. Use
/// <see cref="SubmitAsync(CancellationToken)"/> whenever any field has asynchronous validators. The synchronous
/// <see cref="Submit"/> convenience method is intentionally limited to forms without asynchronous validators.
/// </remarks>
public sealed class FormContext
{
    readonly Dictionary<string, FormFieldState> _fields = new(StringComparer.Ordinal);
    readonly List<string> _order = new();
    readonly State<long> _revision = new(0L);
    int _resetGeneration;

    /// <summary>Invoked after every completed submission, on success and on failure.</summary>
    public Action<FormContext>? Submitted { get; set; }

    /// <summary>Invoked after a submission that found no errors.</summary>
    public Action<FormContext>? SubmitSucceeded { get; set; }

    /// <summary>Invoked after a submission that found at least one error.</summary>
    public Action<FormContext>? SubmitFailed { get; set; }

    /// <summary>Whether the form has been submitted at least once.</summary>
    public bool IsSubmitted { get; private set; }

    /// <summary>Increments whenever field state or validation state changes. Components read it to rebuild.</summary>
    public long Revision => _revision.Value;

    /// <summary>The registered fields, keyed by name.</summary>
    public IReadOnlyDictionary<string, FormFieldState> Fields => _fields;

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

    /// <summary>Whether validation is currently running for at least one field.</summary>
    public bool IsValidating
    {
        get
        {
            foreach (var entry in _fields.Values)
                if (entry.IsValidating) return true;
            return false;
        }
    }

    /// <summary>Whether any registered field has asynchronous validators.</summary>
    public bool HasAsyncValidators
    {
        get
        {
            foreach (var entry in _fields.Values)
                if (entry.AsyncValidators is { Count: > 0 }) return true;
            return false;
        }
    }

    /// <summary>Returns the current error summary in registration order.</summary>
    public IReadOnlyList<FormFieldError> GetErrors()
    {
        var errors = new List<FormFieldError>();
        for (int i = 0; i < _order.Count; i++)
            if (_fields.TryGetValue(_order[i], out var field) && field.Error is not null)
                errors.Add(new FormFieldError(field));
        return errors;
    }

    /// <summary>
    /// Registers a field or updates the registration for an existing field name. Registering a different owner for an
    /// existing name replaces the owner-specific delegates while retaining the field's value and validation state.
    /// </summary>
    public FormFieldState Register(FormFieldRegistration registration)
    {
        if (registration is null) throw new ArgumentNullException(nameof(registration));
        if (string.IsNullOrEmpty(registration.Name)) throw new ArgumentException("A form field requires a non-empty name.", nameof(registration));

        if (!_fields.TryGetValue(registration.Name, out var field))
        {
            object? initial = registration.GetValue is { } getter ? getter() : registration.InitialValue;
            field = new FormFieldState(registration.Name, initial)
            {
                IsSubmitted = IsSubmitted,
            };
            _fields.Add(registration.Name, field);
            _order.Add(registration.Name);
        }

        field.ValueGetter = registration.GetValue;
        field.ValueSetter = registration.SetValue;
        field.Validators = registration.Validators;
        field.AsyncValidators = registration.AsyncValidators;
        field.Required = registration.Required;
        field.RequiredMessage = registration.RequiredMessage;
        field.DisabledProbe = registration.IsDisabled;
        field.ReadOnlyProbe = registration.IsReadOnly;
        field.FocusTarget = registration.FocusTarget;
        field.Owner = registration.Owner;
        return field;
    }

    /// <summary>Registers a model-only field when it does not exist yet, or returns the existing registration.</summary>
    public FormFieldState GetOrAdd(string name, object? defaultValue = null)
    {
        if (_fields.TryGetValue(name, out var existing)) return existing;
        return Register(new FormFieldRegistration { Name = name, InitialValue = defaultValue });
    }

    /// <summary>Removes a field from the model.</summary>
    public bool Unregister(string name)
    {
        if (!_fields.Remove(name, out var field)) return false;
        _order.Remove(name);
        CancelValidation(InvalidateValidation(field));
        Bump();
        return true;
    }

    static CancellationTokenSource? InvalidateValidation(FormFieldState field)
    {
        field.ValidationVersion++;
        field.ValidationTask = null;
        field.IsValidating = false;
        return Interlocked.Exchange(ref field.ValidationCts, null);
    }

    // ValidateFieldAsync owns disposal. It may complete between detachment and cancellation.
    static void CancelValidation(CancellationTokenSource? cts)
    {
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    internal bool Unregister(string name, object? owner)
    {
        if (!_fields.TryGetValue(name, out var field) || !ReferenceEquals(field.Owner, owner)) return false;
        return Unregister(name);
    }

    /// <summary>The current value, or <c>null</c> when the field is not registered.</summary>
    public object? GetValue(string name) => _fields.TryGetValue(name, out var field) ? field.Value : null;

    /// <summary>The current error for a field, or <c>null</c> when it is valid or unknown.</summary>
    public string? GetError(string name) => _fields.TryGetValue(name, out var field) ? field.Error : null;

    /// <summary>
    /// Updates a field value and writes it back to the registered owner when a write-back delegate is available.
    /// After the first submit, the changed field is revalidated immediately.
    /// </summary>
    public void SetValue(string name, object? value) => SetValue(name, value, writeBack: true);

    internal void NotifyValueChanged(string name, object? value) => SetValue(name, value, writeBack: false);

    void SetValue(string name, object? value, bool writeBack)
    {
        if (name is null || !_fields.TryGetValue(name, out var field)) return;
        bool changed = !Equals(field.Value, value);
        if (writeBack) field.ValueSetter?.Invoke(value);
        if (!changed) return;

        field.Value = value;
        field.IsDirty = true;
        if (IsSubmitted || field.IsSubmitted)
            TrackValidation(field, ValidateFieldAsync(name, CancellationToken.None));
        Bump();
    }

    /// <summary>Validates one field. The form must not contain asynchronous validators.</summary>
    public string? ValidateField(string name)
    {
        if (!_fields.TryGetValue(name, out var field)) return null;
        if (field.AsyncValidators is { Count: > 0 })
            throw new InvalidOperationException("The field has asynchronous validators; use ValidateFieldAsync.");
        var task = ValidateFieldAsync(name, CancellationToken.None);
        if (!task.IsCompleted) throw new InvalidOperationException("Validation did not complete synchronously.");
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Validates one field, including asynchronous validators, without marking it submitted.</summary>
    public async Task<string?> ValidateFieldAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!_fields.TryGetValue(name, out var field)) return null;
        int version = ++field.ValidationVersion;
        CancelValidation(Interlocked.Exchange(ref field.ValidationCts, null));
        if (version != field.ValidationVersion) return null; // A cancellation callback may have reset the form.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        field.ValidationCts = cts;
        field.IsValidating = true;
        Bump();
        try
        {
            string? error = await ValidateCore(field, cts.Token);
            if (version == field.ValidationVersion && _fields.TryGetValue(name, out var current) && ReferenceEquals(current, field))
            {
                field.Error = error;
                return error;
            }
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && version != field.ValidationVersion)
        {
            return null;
        }
        finally
        {
            Interlocked.CompareExchange(ref field.ValidationCts, null, cts);
            if (version == field.ValidationVersion)
            {
                field.IsValidating = false;
                Bump();
            }
        }
    }

    /// <summary>Validates every registered field. The form must not contain asynchronous validators.</summary>
    public bool Validate()
    {
        if (HasAsyncValidators)
            throw new InvalidOperationException("The form has asynchronous validators; use ValidateAsync.");
        var task = ValidateAsync(CancellationToken.None);
        if (!task.IsCompleted) throw new InvalidOperationException("Validation did not complete synchronously.");
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Validates every registered field in registration order. Returns <c>true</c> when there are no errors.</summary>
    public async Task<bool> ValidateAsync(CancellationToken cancellationToken = default)
    {
        int resetGeneration = _resetGeneration;
        bool valid = true;
        var names = _order.ToArray();
        for (int i = 0; i < names.Length; i++)
        {
            if (!_fields.ContainsKey(names[i])) continue;
            string? error = await ValidateFieldAsync(names[i], cancellationToken);
            if (resetGeneration != _resetGeneration) return false;
            if (error is not null) valid = false;
        }
        return valid && ErrorCount == 0;
    }

    /// <summary>
    /// Marks every field submitted, validates, focuses the first invalid field, and invokes the submission callbacks.
    /// The form must not contain asynchronous validators.
    /// </summary>
    public bool Submit()
    {
        if (HasAsyncValidators)
            throw new InvalidOperationException("The form has asynchronous validators; use SubmitAsync.");
        var task = SubmitAsync(CancellationToken.None);
        if (!task.IsCompleted) throw new InvalidOperationException("Submission did not complete synchronously.");
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Marks every field submitted, validates, focuses the first invalid field, and invokes the submission callbacks.
    /// Returns <c>true</c> when the form is valid.
    /// </summary>
    public async Task<bool> SubmitAsync(CancellationToken cancellationToken = default)
    {
        int resetGeneration = _resetGeneration;
        IsSubmitted = true;
        foreach (var field in _fields.Values) field.IsSubmitted = true;
        bool valid = await ValidateAsync(cancellationToken);
        if (resetGeneration != _resetGeneration) return false;
        if (!valid) FocusFirstError();
        Bump();
        Submitted?.Invoke(this);
        if (valid) SubmitSucceeded?.Invoke(this);
        else SubmitFailed?.Invoke(this);
        return valid;
    }

    /// <summary>Waits for validation tasks started by value changes. The task faults when one of those validations faults.</summary>
    public Task WhenValidating()
    {
        List<Task>? tasks = null;
        foreach (var field in _fields.Values)
            if (field.ValidationTask is { IsCompleted: false } task)
                (tasks ??= new List<Task>()).Add(task);
        return tasks is null ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    /// <summary>Clears every error. Values and the submitted flag stay unchanged.</summary>
    public void ClearErrors()
    {
        foreach (var field in _fields.Values) field.Error = null;
        Bump();
    }

    /// <summary>Restores the initial values, writes them back to owners, cancels in-flight validations, and clears errors and the submitted flag.</summary>
    public void Reset()
    {
        _resetGeneration++;
        IsSubmitted = false;
        var fields = new FormFieldState[_fields.Count];
        _fields.Values.CopyTo(fields, 0);
        List<CancellationTokenSource>? toCancel = null;
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            if (InvalidateValidation(field) is { } cts)
                (toCancel ??= new List<CancellationTokenSource>()).Add(cts);
            field.Value = field.InitialValue;
            field.Error = null;
            field.IsDirty = false;
            field.IsSubmitted = false;
        }
        // Cancel only after every field is invalidated: callbacks can synchronously finish other validators.
        if (toCancel is not null)
            foreach (var cts in toCancel) CancelValidation(cts);
        foreach (var field in fields) field.ValueSetter?.Invoke(field.InitialValue);
        Bump();
    }

    /// <summary>Focuses the first field with an error in registration order.</summary>
    public bool FocusFirstError()
    {
        for (int i = 0; i < _order.Count; i++)
            if (_fields.TryGetValue(_order[i], out var field) && field.Error is not null && FocusField(field))
                return true;
        return false;
    }

    /// <summary>Focuses one registered field when it has a focus target.</summary>
    public bool FocusField(string name) =>
        _fields.TryGetValue(name, out var field) && FocusField(field);

    static bool FocusField(FormFieldState field)
    {
        var target = field.FocusTarget?.Invoke();
        return target is not null && target.Focus(new FocusOptions { Origin = FocusOrigin.Programmatic });
    }

    static async Task<string?> ValidateCore(FormFieldState field, CancellationToken cancellationToken)
    {
        object? value = field.ValueGetter is { } getter ? getter() : field.Value;
        field.Value = value;

        if (field.DisabledProbe?.Invoke() == true)
            return null;

        string? error = null;
        if (field.Required && FormValidators.IsEmpty(value))
            error = field.RequiredMessage ?? "This field is required.";

        if (error is null && field.Validators is { } validators)
        {
            for (int i = 0; i < validators.Count; i++)
            {
                var validator = validators[i];
                if (validator is null) continue;
                error = validator(value);
                if (error is not null) break;
            }
        }

        if (error is null && field.AsyncValidators is { } asyncValidators)
        {
            for (int i = 0; i < asyncValidators.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var validator = asyncValidators[i];
                if (validator is null) continue;
                var task = validator(value, cancellationToken);
                error = task is null ? null : await task.ConfigureAwait(false);
                if (error is not null) break;
            }
        }

        return error;
    }

    static void TrackValidation(FormFieldState field, Task<string?> task)
    {
        field.ValidationTask = task;
        task.ContinueWith(t =>
        {
            if (ReferenceEquals(field.ValidationTask, t)) field.ValidationTask = null;
            _ = t.Exception;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    void Bump() => _revision.Value = _revision.Peek() + 1;
}
