using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using AwAUI.UI;

namespace AwAUI.Mvvm;

/// <summary>
/// Abstract base class for mapping ViewModel instances to AwAUI <see cref="Node"/> descriptions.
/// Uses an abstract class rather than a public interface so template resolution can evolve cleanly.
/// </summary>
public abstract class DataTemplateViewLocator
{
    /// <summary>Returns <c>true</c> when this locator can build a view for <paramref name="data"/>.</summary>
    public abstract bool Match(object? data);

    /// <summary>Builds a <see cref="Node"/> for <paramref name="data"/>, or returns <c>null</c> if unmatched.</summary>
    public abstract Node? Build(object? data);

    /// <summary>
    /// Builds a <see cref="Node"/> for <paramref name="data"/>, returning a fallback text node when
    /// <see cref="Build(object?)"/> returns <c>null</c>.
    /// </summary>
    public virtual Node BuildOrFallback(object? data)
        => Build(data) ?? new AwAUI.UI.Text(data?.ToString() ?? string.Empty);
}

/// <summary>
/// Registry-based <see cref="DataTemplateViewLocator"/> that maps ViewModel types to view factories or
/// <see cref="Node"/> types, optionally activating views via an <see cref="IServiceProvider"/> and
/// propagating <see cref="DataContext"/> onto the created node tree.
/// </summary>
public sealed class ViewLocator : DataTemplateViewLocator
{
    readonly IServiceProvider? _services;
    readonly List<(Func<object, bool> Predicate, Func<object, Node> Factory)> _entries = new();
    readonly List<DataTemplateViewLocator> _children = new();

    /// <summary>Creates a new <see cref="ViewLocator"/>.</summary>
    /// <param name="services">Optional service provider used to activate registered view types.</param>
    public ViewLocator(IServiceProvider? services = null) => _services = services;

    /// <summary>Registers a factory for ViewModels of type <typeparamref name="TViewModel"/>.</summary>
    public ViewLocator Register<TViewModel>(Func<TViewModel, Node> factory) where TViewModel : class
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        _entries.Add((static d => d is TViewModel, d => factory((TViewModel)d)));
        return this;
    }

    /// <summary>Registers a <see cref="Node"/> view type for <typeparamref name="TViewModel"/>.</summary>
    public ViewLocator Register<TViewModel, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TView>()
        where TViewModel : class
        where TView : Node
    {
        _entries.Add((static d => d is TViewModel, _ => CreateView<TView>()));
        return this;
    }

    /// <summary>Registers a factory for ViewModels matching <paramref name="viewModelType"/>.</summary>
    public ViewLocator Register(Type viewModelType, Func<object, Node> factory)
    {
        if (viewModelType is null) throw new ArgumentNullException(nameof(viewModelType));
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        _entries.Add((d => viewModelType.IsInstanceOfType(d), factory));
        return this;
    }

    /// <summary>Registers a nested <see cref="DataTemplateViewLocator"/>.</summary>
    public ViewLocator Register(DataTemplateViewLocator locator)
    {
        if (locator is null) throw new ArgumentNullException(nameof(locator));
        _children.Add(locator);
        return this;
    }

    /// <inheritdoc />
    public override bool Match(object? data)
    {
        if (data is null) return false;
        foreach (var entry in _entries)
            if (entry.Predicate(data)) return true;
        foreach (var child in _children)
            if (child.Match(data)) return true;
        return false;
    }

    /// <inheritdoc />
    public override Node? Build(object? data)
    {
        if (data is null) return null;

        for (int i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Predicate(data))
            {
                var node = _entries[i].Factory(data);
                return DataContext.Propagate(data, node);
            }
        }

        for (int i = 0; i < _children.Count; i++)
        {
            if (_children[i].Match(data))
            {
                var node = _children[i].Build(data);
                if (node is not null) return DataContext.Propagate(data, node);
            }
        }

        return null;
    }

    TView CreateView<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TView>() where TView : Node
    {
        if (_services is not null)
        {
            if (_services.GetService(typeof(TView)) is TView registered) return registered;
            return _services.Activate<TView>();
        }
        return Activator.CreateInstance<TView>();
    }
}

/// <summary>
/// Renders a <see cref="ViewModel"/> by resolving its view from <see cref="Locator"/> and wrapping it in
/// a <see cref="DataContextScope"/>.
/// </summary>
public sealed partial class ViewHost : Component
{
    /// <summary>The ViewModel instance to display.</summary>
    public object? ViewModel { get; set; }

    /// <summary>The locator used to map <see cref="ViewModel"/> to a <see cref="Node"/>.</summary>
    public DataTemplateViewLocator? Locator { get; set; }

    /// <summary>Optional fallback builder when no template matches <see cref="ViewModel"/>.</summary>
    public Func<object?, Node>? Fallback { get; set; }

    /// <inheritdoc />
    protected override Node Build()
    {
        Node? view = Locator?.Build(ViewModel);
        view ??= Fallback?.Invoke(ViewModel) ?? new AwAUI.UI.Text(ViewModel?.ToString() ?? string.Empty);
        return new DataContextScope { Value = ViewModel, Child = view };
    }
}
