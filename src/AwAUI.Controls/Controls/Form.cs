using AwAUI.Controls.Primitives;
using AwAUI.UI;

namespace AwAUI.Controls;

/// <summary>
/// Provides a <see cref="FormContext"/> to descendant input controls and renders a semantic <c>form</c> element.
/// Nested forms are independent: every input registers with the nearest form ancestor.
/// </summary>
public sealed partial class Form : Control
{
    readonly FormContext _ownedContext = new();

    /// <summary>The form model. When omitted, the component creates and owns one.</summary>
    public FormContext? Context { get; set; }

    /// <summary>Invoked after every completed submission when assigned.</summary>
    public System.Action<FormContext>? OnSubmit { get; set; }

    /// <summary>Invoked after a valid submission when assigned.</summary>
    public System.Action<FormContext>? OnValid { get; set; }

    /// <summary>Invoked after an invalid submission when assigned.</summary>
    public System.Action<FormContext>? OnInvalid { get; set; }

    public NodeList? Children { get; set; }

    /// <summary>The effective context, either <see cref="Context"/> or the form's owned instance.</summary>
    public FormContext EffectiveContext => Context ?? _ownedContext;

    protected override Node Build()
    {
        var context = EffectiveContext;
        UseEffect(() =>
        {
            if (OnSubmit is not null) context.Submitted += OnSubmit;
            if (OnValid is not null) context.SubmitSucceeded += OnValid;
            if (OnInvalid is not null) context.SubmitFailed += OnInvalid;
            return () =>
            {
                if (OnSubmit is not null) context.Submitted -= OnSubmit;
                if (OnValid is not null) context.SubmitSucceeded -= OnValid;
                if (OnInvalid is not null) context.SubmitFailed -= OnInvalid;
            };
        }, context, OnSubmit, OnValid, OnInvalid);
        var element = Apply(new FormElementNode { Children = Children ?? [] }, "aw-form");
        return Provide(context, element);
    }

    sealed class FormElementNode : ElementNode
    {
        protected override Element CreateElement() => new Element("form");
    }
}
