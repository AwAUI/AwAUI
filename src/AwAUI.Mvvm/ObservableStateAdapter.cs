using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using AwAUI.UI;

namespace AwAUI.Mvvm;

/// <summary>
/// Bridges an <see cref="INotifyPropertyChanged"/> property path to an AwAUI <see cref="State{T}"/>.
/// Source changes are mirrored into <see cref="State"/>; assigning <see cref="Value"/> writes the source.
/// Dispose the adapter to stop observing.
/// </summary>
/// <typeparam name="T">The property value type.</typeparam>
public sealed class ObservableStateAdapter<T> : IDisposable
{
    readonly INotifyPropertyChanged _source;
    readonly PropertyPath? _path;
    readonly PropertyPathObserver? _observer;
    readonly string? _propertyName;
    readonly Func<T> _readValue;
    readonly Action<T>? _writeValue;
    readonly State<T> _state;
    bool _disposed;

    /// <summary>Creates an adapter and initializes the state from the source.</summary>
    /// <param name="source">The source object.</param>
    /// <param name="propertyPath">The source property path.</param>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public ObservableStateAdapter(INotifyPropertyChanged source, string propertyPath)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _path = PropertyPath.Parse(propertyPath);
        _readValue = ReadPathValue;
        _writeValue = WritePathValue;
        _state = new State<T>(_readValue());
        _observer = new PropertyPathObserver(source, _path, OnSourceChanged);
    }

    internal ObservableStateAdapter(
        INotifyPropertyChanged source,
        string propertyName,
        Func<T> readValue,
        Action<T>? writeValue)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _propertyName = string.IsNullOrWhiteSpace(propertyName)
            ? throw new ArgumentException("The property name cannot be empty.", nameof(propertyName))
            : propertyName;
        _readValue = readValue ?? throw new ArgumentNullException(nameof(readValue));
        _writeValue = writeValue;
        _state = new State<T>(_readValue());
        _source.PropertyChanged += OnPropertyChanged;
    }

    /// <summary>The state mirrored from the source.</summary>
    public State<T> State => _state;

    /// <summary>
    /// Gets or sets the value. Reading returns the mirrored state; assigning updates the state and writes the
    /// source property.
    /// </summary>
    public T Value
    {
        get => _state.Value;
        set
        {
            _state.Value = value;
            if (_writeValue is null)
                throw new InvalidOperationException("This observable state adapter is read-only.");
            _writeValue(value);
        }
    }

    /// <summary>Writes a value to both the state and the source.</summary>
    /// <param name="value">The new value.</param>
    public void SetValue(T value) => Value = value;

    /// <summary>Re-reads the source and updates the state.</summary>
    public void Refresh()
    {
        if (_disposed) return;
        _state.Value = _readValue();
    }

    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    T ReadPathValue()
    {
        if (_path is null || !_path.TryGetValue(_source, out object? value) || value is null) return default!;
        if (value is T typed) return typed;
        try
        {
            return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return default!;
        }
    }

    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    void WritePathValue(T value)
    {
        _path?.TrySetValue(_source, value);
    }

    void OnSourceChanged()
    {
        if (!_disposed) _state.Value = _readValue();
    }

    void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (!string.IsNullOrEmpty(e.PropertyName) &&
            !string.Equals(e.PropertyName, _propertyName, StringComparison.Ordinal))
            return;
        OnSourceChanged();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_observer is not null) _observer.Dispose();
        else _source.PropertyChanged -= OnPropertyChanged;
    }
}

internal static class MvvmTrimMessages
{
    public const string ReflectionBinding =
        "String-based property paths use reflection over runtime types and are not trim-compatible. " +
        "Use the delegate-based overloads for NativeAOT or trimmed applications.";
}

/// <summary>Creates <see cref="ObservableStateAdapter{T}"/> and bridges to <see cref="State{T}"/> / <see cref="Computed{T}"/>.</summary>
public static class ObservableStateAdapter
{
    /// <summary>Creates a disposable adapter for a source property path.</summary>
    /// <typeparam name="T">The property value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyPath">The source property path.</param>
    /// <returns>The adapter; dispose it to stop observing.</returns>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public static ObservableStateAdapter<T> For<T>(INotifyPropertyChanged source, string propertyPath)
        => new(source, propertyPath);

    /// <summary>Creates a disposable adapter using compiled delegates instead of reflection.</summary>
    /// <typeparam name="TSource">The source object type.</typeparam>
    /// <typeparam name="T">The property value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyName">The property name used to filter change notifications.</param>
    /// <param name="readValue">Reads the property from <paramref name="source"/>.</param>
    /// <param name="writeValue">Writes the property on <paramref name="source"/>; omit it for a read-only adapter.</param>
    /// <returns>The adapter; dispose it to stop observing.</returns>
    public static ObservableStateAdapter<T> For<TSource, T>(
        TSource source,
        string propertyName,
        Func<TSource, T> readValue,
        Action<TSource, T>? writeValue = null)
        where TSource : INotifyPropertyChanged
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (readValue is null) throw new ArgumentNullException(nameof(readValue));
        Action<T>? write = null;
        if (writeValue is not null)
        {
            var writeSource = writeValue;
            write = value => writeSource(source, value);
        }
        return new ObservableStateAdapter<T>(source, propertyName, () => readValue(source), write);
    }

    /// <summary>
    /// Creates a <see cref="State{T}"/> mirrored from a source property. The subscription lives as long as the
    /// source object; use <see cref="For{T}"/> when explicit disposal is required.
    /// </summary>
    /// <typeparam name="T">The property value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyPath">The source property path.</param>
    /// <returns>The mirrored state.</returns>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public static State<T> ToState<T>(INotifyPropertyChanged source, string propertyPath)
    {
        var adapter = new ObservableStateAdapter<T>(source, propertyPath);
        StateKeepAlive<T>.Table.Add(adapter.State, adapter);
        return adapter.State;
    }

    /// <summary>
    /// Creates a <see cref="State{T}"/> mirrored from a source property using compiled delegates instead of reflection.
    /// The subscription lives as long as the source object; use the delegate-based <c>For</c> overload when explicit disposal is required.
    /// </summary>
    /// <typeparam name="TSource">The source object type.</typeparam>
    /// <typeparam name="T">The property value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyName">The property name used to filter change notifications.</param>
    /// <param name="readValue">Reads the property from <paramref name="source"/>.</param>
    /// <param name="writeValue">Writes the property on <paramref name="source"/>; omit it for a read-only state.</param>
    /// <returns>The mirrored state.</returns>
    public static State<T> ToState<TSource, T>(
        TSource source,
        string propertyName,
        Func<TSource, T> readValue,
        Action<TSource, T>? writeValue = null)
        where TSource : INotifyPropertyChanged
    {
        var adapter = For(source, propertyName, readValue, writeValue);
        StateKeepAlive<T>.Table.Add(adapter.State, adapter);
        return adapter.State;
    }

    /// <summary>
    /// Creates a <see cref="Computed{T}"/> that re-evaluates a source property whenever the source raises
    /// <see cref="INotifyPropertyChanged.PropertyChanged"/>. The subscription lives as long as the computed value.
    /// </summary>
    /// <typeparam name="T">The property value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyPath">The source property path.</param>
    /// <returns>The computed value.</returns>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public static Computed<T> ToComputed<T>(INotifyPropertyChanged source, string propertyPath)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var path = PropertyPath.Parse(propertyPath);
        var version = new State<int>(0);
        var observer = new PropertyPathObserver(source, path, () => version.Value++);
        var computed = new Computed<T>(() =>
        {
            _ = version.Value;
            return ReadPath<T>(source, path);
        });
        ComputedKeepAlive<T>.Table.Add(computed, observer);
        return computed;
    }

    /// <summary>
    /// Creates a <see cref="Computed{T}"/> using a compiled delegate instead of reflection. The subscription lives
    /// as long as the computed value.
    /// </summary>
    /// <typeparam name="TSource">The source object type.</typeparam>
    /// <typeparam name="T">The property value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyName">The property name used to filter change notifications.</param>
    /// <param name="readValue">Reads the property from <paramref name="source"/>.</param>
    /// <returns>The computed value.</returns>
    public static Computed<T> ToComputed<TSource, T>(
        TSource source,
        string propertyName,
        Func<TSource, T> readValue)
        where TSource : INotifyPropertyChanged
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (string.IsNullOrWhiteSpace(propertyName)) throw new ArgumentException("The property name cannot be empty.", nameof(propertyName));
        if (readValue is null) throw new ArgumentNullException(nameof(readValue));

        var version = new State<int>(0);
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || string.Equals(e.PropertyName, propertyName, StringComparison.Ordinal))
                version.Value++;
        };
        source.PropertyChanged += handler;
        var computed = new Computed<T>(() =>
        {
            _ = version.Value;
            return readValue(source);
        });
        ComputedKeepAlive<T>.Table.Add(computed, new PropertyChangedSubscription(source, handler));
        return computed;
    }

    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    static T ReadPath<T>(object source, PropertyPath path)
    {
        if (!path.TryGetValue(source, out object? value) || value is null) return default!;
        if (value is T typed) return typed;
        try
        {
            return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return default!;
        }
    }

    sealed class PropertyChangedSubscription : IDisposable
    {
        INotifyPropertyChanged? _source;
        PropertyChangedEventHandler? _handler;

        public PropertyChangedSubscription(INotifyPropertyChanged source, PropertyChangedEventHandler handler)
        {
            _source = source;
            _handler = handler;
        }

        public void Dispose()
        {
            var source = _source;
            var handler = _handler;
            _source = null;
            _handler = null;
            if (source is not null && handler is not null) source.PropertyChanged -= handler;
        }
    }

    static class StateKeepAlive<T>
    {
        public static readonly ConditionalWeakTable<State<T>, ObservableStateAdapter<T>> Table = new();
    }

    static class ComputedKeepAlive<T>
    {
        public static readonly ConditionalWeakTable<Computed<T>, IDisposable> Table = new();
    }
}
