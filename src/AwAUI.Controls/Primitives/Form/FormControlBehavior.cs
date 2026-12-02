using System;
using System.Collections.Generic;
using AwAUI.UI;

namespace AwAUI.Controls.Primitives;

/// <summary>
/// Reusable glue between one input control and the nearest <see cref="FormContext"/>: registration lifecycle,
/// value notification, validation state, and the accessible error message element.
/// </summary>
/// <remarks>
/// Controls normally keep one instance as a field. In <c>Build</c> they read the context, register it in a post-commit
/// effect through <see cref="Attach"/>, and report the current value in another effect through
/// <see cref="NotifyValueChanged"/>. The behavior intentionally does not know any concrete control type, so custom and
/// third-party input controls can use the same contract.
/// </remarks>
public sealed class FormControlBehavior
{
    readonly string _messageId = PrimitiveIds.Next("validation-message");
    FormContext? _context;
    string? _name;
    object? _owner;

    /// <summary>The registered field state, or null when the control is not inside a form or has no name.</summary>
    public FormFieldState? Field { get; private set; }

    /// <summary>The stable ID of the validation message element produced by <see cref="BuildMessage"/>.</summary>
    public string ValidationMessageId => _messageId;

    /// <summary>The context this behavior is currently attached to.</summary>
    public FormContext? Context => _context;

    /// <summary>
    /// Attaches the control registration. The returned effect cleanup detaches only if this same registration is still active.
    /// </summary>
    public Action? Attach(FormContext? context, FormFieldRegistration registration)
    {
        if (registration is null) throw new ArgumentNullException(nameof(registration));
        if (context is null || string.IsNullOrEmpty(registration.Name))
        {
            Detach();
            return null;
        }

        registration.Owner ??= this;
        Field = context.Register(registration);
        _context = context;
        _name = registration.Name;
        _owner = registration.Owner;
        return Detach;
    }


    /// <summary>
    /// Updates validation rules and owner callbacks for the current attachment without unregistering the field,
    /// preserving its value, dirty state, submitted state, and error.
    /// </summary>
    public void UpdateRegistration(FormFieldRegistration registration)
    {
        if (registration is null) throw new ArgumentNullException(nameof(registration));
        if (_context is null || _name is null || !string.Equals(registration.Name, _name, StringComparison.Ordinal)) return;
        registration.Owner = _owner;
        Field = _context.Register(registration);
    }

    /// <summary>Detaches the current registration when it has not been replaced by another owner.</summary>
    public void Detach()
    {
        if (_context is not null && _name is not null)
            _context.Unregister(_name, _owner);
        _context = null;
        _name = null;
        _owner = null;
        Field = null;
    }

    /// <summary>Reports the control's current value to the attached context.</summary>
    public void NotifyValueChanged(object? value)
    {
        if (_context is not null && _name is not null)
            _context.NotifyValueChanged(_name, value);
    }

    /// <summary>Effective invalid state: local control state or a form validation error.</summary>
    public bool IsInvalid(bool localInvalid) => localInvalid || Field?.Error is not null;

    /// <summary>Effective validation message. A form error wins over the control's local message.</summary>
    public string? ValidationMessage(bool localInvalid, string? localMessage)
    {
        if (Field?.Error is { } error) return error;
        return localInvalid ? localMessage : null;
    }

    /// <summary>
    /// Applies the shared name/required/invalid ARIA contract to the focusable input element. Existing
    /// <c>aria-describedby</c> content is preserved and the validation message ID is appended when needed.
    /// </summary>
    public void ApplyContract(ElementNode target, string? name, bool required, bool invalid, string? validationMessage)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        target.Attributes["name"] = string.IsNullOrEmpty(name) ? null : name;
        target.Attributes["required"] = required ? "" : null;
        target.Attributes["aria-required"] = required ? "true" : null;
        target.Attributes["aria-invalid"] = invalid ? "true" : null;
        if (!invalid || validationMessage is null) return;

        target.Attributes["aria-errormessage"] = _messageId;
        string? describedBy = target.Attributes["aria-describedby"];
        target.Attributes["aria-describedby"] = AppendId(describedBy, _messageId);
    }

    /// <summary>Builds the visible error description element when there is a message; otherwise returns null.</summary>
    public Node? BuildMessage(bool invalid, string? validationMessage)
    {
        if (!invalid || validationMessage is null) return null;
        var message = new Div
        {
            Id = _messageId,
            Class = "aw-validation-message",
            Children = [validationMessage],
        };
        message.Attributes["part"] = "error";
        return message;
    }

    /// <summary>Finds the first visible focusable element in tree order below any of the supplied roots.</summary>
    public static Element? FirstFocusable(IReadOnlyList<Element> roots)
    {
        if (roots is null) return null;
        for (int i = 0; i < roots.Count; i++)
            if (FirstFocusable(roots[i], includeRoot: true) is { } found) return found;
        return null;
    }

    /// <summary>Finds the first visible focusable element in tree order below <paramref name="root"/>.</summary>
    public static Element? FirstFocusable(Element root, bool includeRoot = true)
    {
        if (root is null) return null;
        var pending = new Stack<(Element Element, bool Include)>();
        pending.Push((root, includeRoot));
        while (pending.Count > 0)
        {
            var (element, include) = pending.Pop();
            if (include && element.IsFocusable && element.IsVisible) return element;
            var children = element.ElementChildren;
            for (int i = children.Count - 1; i >= 0; i--) pending.Push((children[i], true));
        }
        return null;
    }

    static string AppendId(string? describedBy, string id)
    {
        if (string.IsNullOrEmpty(describedBy)) return id;
        var parts = describedBy!.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
            if (string.Equals(parts[i], id, StringComparison.Ordinal)) return describedBy;
        return describedBy + " " + id;
    }
}
