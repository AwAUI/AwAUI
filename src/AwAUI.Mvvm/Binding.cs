using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using AwAUI.UI;

namespace AwAUI.Mvvm;

/// <summary>How a <see cref="Binding"/> flows between its source and target.</summary>
public enum BindingMode
{
    /// <summary>Source changes update the target; target changes are ignored.</summary>
    OneWay,

    /// <summary>Source and target stay in sync in both directions.</summary>
    TwoWay,

    /// <summary>The target is initialized once from the source and is not updated afterwards.</summary>
    OneTime,
}

/// <summary>
/// A binding from an <see cref="INotifyPropertyChanged"/> source property path to a target.
/// Create an active expression with <see cref="Attach"/>.
/// </summary>
public sealed class Binding
{
    /// <summary>Creates a binding from a property path.</summary>
    /// <param name="path">The source path, for example <c>Address.City</c> or <c>Items[0].Name</c>.</param>
    public Binding(string path) : this(PropertyPath.Parse(path)) { }

    /// <summary>Creates a binding from a parsed property path.</summary>
    /// <param name="path">The source path.</param>
    public Binding(PropertyPath path) => Path = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>The source property path.</summary>
    public PropertyPath Path { get; }

    /// <summary>The binding mode; defaults to <see cref="BindingMode.OneWay"/>.</summary>
    public BindingMode Mode { get; set; } = BindingMode.OneWay;

    /// <summary>The optional value converter.</summary>
    public IValueConverter? Converter { get; set; }

    /// <summary>The converter parameter.</summary>
    public object? ConverterParameter { get; set; }

    /// <summary>The culture used by the converter and <see cref="StringFormat"/>; defaults to the current culture.</summary>
    public CultureInfo? ConverterCulture { get; set; }

    /// <summary>An optional format applied after conversion, for example <c>N2</c> or <c>{0} items</c>.</summary>
    public string? StringFormat { get; set; }

    /// <summary>
    /// The value written to the target when the source path cannot be resolved. Defaults to <see cref="BindingValue.Unset"/>,
    /// which is treated as <c>null</c>.
    /// </summary>
    public object? FallbackValue { get; set; } = BindingValue.Unset;

    /// <summary>
    /// The value written to the target when the converted value is <c>null</c>. Defaults to <see cref="BindingValue.Unset"/>,
    /// which leaves <c>null</c> unchanged.
    /// </summary>
    public object? TargetNullValue { get; set; } = BindingValue.Unset;

    /// <summary>Creates and starts a binding expression.</summary>
    /// <param name="source">The source object.</param>
    /// <param name="target">The target adapter.</param>
    /// <returns>The active expression; dispose it to stop observing.</returns>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public BindingExpression Attach(object source, IBindingTarget target) => new(this, source, target);

    /// <summary>Creates and starts a binding expression for an <see cref="INotifyPropertyChanged"/> target property.</summary>
    /// <param name="source">The source object.</param>
    /// <param name="target">The target object.</param>
    /// <param name="targetPath">The target property path.</param>
    /// <returns>The active expression; dispose it to stop observing.</returns>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public BindingExpression AttachTo(object source, INotifyPropertyChanged target, string targetPath)
        => new(this, source, new PropertyBindingTarget(target, targetPath));

    /// <summary>Creates and starts a binding expression for a <see cref="State{T}"/> target.</summary>
    /// <typeparam name="T">The state value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="target">The target state.</param>
    /// <returns>The active expression; dispose it to stop observing.</returns>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public BindingExpression AttachTo<T>(object source, State<T> target)
        => new(this, source, new StateBindingTarget<T>(target));

    /// <summary>
    /// Creates and starts a trim- and NativeAOT-safe binding expression using compiled delegates instead of reflection.
    /// </summary>
    /// <typeparam name="TSource">The source object type.</typeparam>
    /// <typeparam name="TValue">The source property value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyName">The property name used to filter <see cref="INotifyPropertyChanged.PropertyChanged"/> notifications.</param>
    /// <param name="getter">Reads the source value from <paramref name="source"/>.</param>
    /// <param name="target">The target adapter.</param>
    /// <param name="setter">Writes converted values back to <paramref name="source"/> in <see cref="BindingMode.TwoWay"/>; optional for one-way bindings.</param>
    /// <returns>The active expression; dispose it to stop observing.</returns>
    public BindingExpression Attach<TSource, TValue>(
        TSource source,
        string propertyName,
        Func<TSource, TValue> getter,
        IBindingTarget target,
        Action<TSource, TValue>? setter = null)
        where TSource : INotifyPropertyChanged
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (propertyName is null) throw new ArgumentNullException(nameof(propertyName));
        if (getter is null) throw new ArgumentNullException(nameof(getter));
        if (target is null) throw new ArgumentNullException(nameof(target));
        return BindingExpression.CreateDelegate(this, source, propertyName, getter, setter, target);
    }

    /// <summary>
    /// Creates and starts a trim- and NativeAOT-safe binding expression to a <see cref="State{T}"/> target using compiled delegates.
    /// </summary>
    /// <typeparam name="TSource">The source object type.</typeparam>
    /// <typeparam name="TValue">The source property value type.</typeparam>
    /// <typeparam name="TTarget">The target state value type.</typeparam>
    /// <param name="source">The source object.</param>
    /// <param name="propertyName">The property name used to filter <see cref="INotifyPropertyChanged.PropertyChanged"/> notifications.</param>
    /// <param name="getter">Reads the source value from <paramref name="source"/>.</param>
    /// <param name="target">The target state.</param>
    /// <param name="setter">Writes converted values back to <paramref name="source"/> in <see cref="BindingMode.TwoWay"/>; optional for one-way bindings.</param>
    /// <returns>The active expression; dispose it to stop observing.</returns>
    public BindingExpression AttachTo<TSource, TValue, TTarget>(
        TSource source,
        string propertyName,
        Func<TSource, TValue> getter,
        State<TTarget> target,
        Action<TSource, TValue>? setter = null)
        where TSource : INotifyPropertyChanged
        => Attach(source, propertyName, getter, new StateBindingTarget<TTarget>(target), setter);

    /// <summary>
    /// Creates and starts a trim- and NativeAOT-safe binding expression between an <see cref="INotifyPropertyChanged"/> source
    /// and an <see cref="INotifyPropertyChanged"/> target using compiled delegates instead of reflection.
    /// </summary>
    public BindingExpression AttachTo<TSource, TTarget, TValue>(
        TSource source,
        string propertyName,
        Func<TSource, TValue> getter,
        TTarget target,
        string targetPropertyName,
        Func<TTarget, TValue> targetGetter,
        Action<TTarget, TValue> targetSetter,
        Action<TSource, TValue>? setter = null)
        where TSource : INotifyPropertyChanged
        where TTarget : INotifyPropertyChanged
        => Attach(
            source,
            propertyName,
            getter,
            new DelegateBindingTarget<TTarget, TValue>(target, targetPropertyName, targetGetter, targetSetter),
            setter);

    /// <summary>
    /// Convenience helper for creating and attaching a trim- and NativeAOT-safe binding to a <see cref="State{T}"/> without reflection.
    /// </summary>
    public static BindingExpression Bind<TSource, TValue>(
        TSource source,
        string propertyName,
        Func<TSource, TValue> getter,
        State<TValue> target,
        Action<TSource, TValue>? setter = null,
        BindingMode mode = BindingMode.OneWay)
        where TSource : INotifyPropertyChanged
    {
        var binding = new Binding(propertyName) { Mode = mode };
        return binding.AttachTo(source, propertyName, getter, target, setter);
    }
}

/// <summary>
/// The target side of a <see cref="BindingExpression"/>: a readable and writable value that can notify changes.
/// </summary>
public interface IBindingTarget
{
    /// <summary>The target value type, when known.</summary>
    Type? TargetType { get; }

    /// <summary>Reads the current target value.</summary>
    /// <returns>The target value.</returns>
    object? GetValue();

    /// <summary>Writes the target value.</summary>
    /// <param name="value">The new value.</param>
    void SetValue(object? value);

    /// <summary>Subscribes to target changes; returns <c>null</c> when the target is read-only.</summary>
    /// <param name="onChanged">Invoked whenever the target value changes.</param>
    /// <returns>A subscription to dispose, or <c>null</c>.</returns>
    IDisposable? Subscribe(Action<object?> onChanged);
}

/// <summary>An <see cref="IBindingTarget"/> backed by an AwAUI <see cref="State{T}"/>.</summary>
/// <typeparam name="T">The state value type.</typeparam>
public sealed class StateBindingTarget<T> : IBindingTarget, IDisposable
{
    readonly State<T> _state;
    IDisposable? _subscription;

    /// <summary>Creates a target for a state.</summary>
    /// <param name="state">The target state.</param>
    public StateBindingTarget(State<T> state) => _state = state ?? throw new ArgumentNullException(nameof(state));

    /// <summary>The wrapped state.</summary>
    public State<T> State => _state;

    /// <inheritdoc />
    public Type? TargetType => typeof(T);

    /// <inheritdoc />
    public object? GetValue() => _state.Peek();

    /// <inheritdoc />
    public void SetValue(object? value)
    {
        if (value is null)
        {
            _state.Value = default!;
            return;
        }
        if (value is T typed)
        {
            _state.Value = typed;
            return;
        }
        _state.Value = (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public IDisposable? Subscribe(Action<object?> onChanged)
    {
        _subscription?.Dispose();
        _subscription = Reactive.Effect(() => onChanged(_state.Value));
        return _subscription;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
    }
}

/// <summary>An <see cref="IBindingTarget"/> backed by a property path on an <see cref="INotifyPropertyChanged"/> object.</summary>
public sealed class PropertyBindingTarget : IBindingTarget, IDisposable
{
    readonly INotifyPropertyChanged _target;
    readonly PropertyPath _path;
    readonly Func<object?> _getValue;
    readonly Action<object?> _setValue;
    readonly Func<Action<object?>, PropertyPathObserver> _createObserver;
    PropertyPathObserver? _observer;

    /// <summary>Creates a target for a property path on an object.</summary>
    /// <param name="target">The target object.</param>
    /// <param name="propertyPath">The target property path.</param>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public PropertyBindingTarget(INotifyPropertyChanged target, string propertyPath)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _path = PropertyPath.Parse(propertyPath);
        _getValue = () => _path.TryGetValue(_target, out object? value) ? value : null;
        _setValue = value =>
        {
            if (!_path.TrySetValue(_target, value))
                throw new InvalidOperationException($"Cannot write target property path \"{_path.Path}\".");
        };
        _createObserver = onChanged => new PropertyPathObserver(_target, _path, () => onChanged(GetValue()));
    }

    /// <inheritdoc />
    public Type? TargetType => null;

    /// <inheritdoc />
    public object? GetValue() => _getValue();

    /// <inheritdoc />
    public void SetValue(object? value) => _setValue(value);

    /// <inheritdoc />
    public IDisposable? Subscribe(Action<object?> onChanged)
    {
        _observer?.Dispose();
        _observer = _createObserver(onChanged);
        return _observer;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _observer?.Dispose();
        _observer = null;
    }
}

/// <summary>An AOT-safe <see cref="IBindingTarget"/> backed by compiled delegates on an <see cref="INotifyPropertyChanged"/> object.</summary>
public sealed class DelegateBindingTarget<TTarget, TValue> : IBindingTarget, IDisposable
    where TTarget : INotifyPropertyChanged
{
    readonly TTarget _target;
    readonly string _propertyName;
    readonly Func<TTarget, TValue> _getter;
    readonly Action<TTarget, TValue> _setter;
    PropertyChangedEventHandler? _handler;

    /// <summary>Creates a delegate-backed target for a property on <paramref name="target"/>.</summary>
    public DelegateBindingTarget(
        TTarget target,
        string propertyName,
        Func<TTarget, TValue> getter,
        Action<TTarget, TValue> setter)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _propertyName = propertyName ?? throw new ArgumentNullException(nameof(propertyName));
        _getter = getter ?? throw new ArgumentNullException(nameof(getter));
        _setter = setter ?? throw new ArgumentNullException(nameof(setter));
    }

    /// <inheritdoc />
    public Type? TargetType => typeof(TValue);

    /// <inheritdoc />
    public object? GetValue() => _getter(_target);

    /// <inheritdoc />
    public void SetValue(object? value)
    {
        if (value is null)
        {
            _setter(_target, default!);
            return;
        }
        if (value is TValue typed)
        {
            _setter(_target, typed);
            return;
        }
        _setter(_target, (TValue)Convert.ChangeType(value, typeof(TValue), CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public IDisposable? Subscribe(Action<object?> onChanged)
    {
        Dispose();
        _handler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || string.Equals(e.PropertyName, _propertyName, StringComparison.Ordinal))
                onChanged(GetValue());
        };
        _target.PropertyChanged += _handler;
        return new ActionDisposable(Dispose);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var handler = _handler;
        _handler = null;
        if (handler is not null) _target.PropertyChanged -= handler;
    }

    sealed class ActionDisposable : IDisposable
    {
        Action? _dispose;
        public ActionDisposable(Action dispose) => _dispose = dispose;
        public void Dispose()
        {
            var d = _dispose;
            _dispose = null;
            d?.Invoke();
        }
    }
}

/// <summary>
/// A live binding between a source property path and a target. Source changes update the target;
/// in <see cref="BindingMode.TwoWay"/> target changes are written back to the source without feedback loops.
/// </summary>
public sealed class BindingExpression : IDisposable
{
    readonly IBindingTarget _target;
    readonly Func<(bool Ok, object? Value)> _readSource;
    readonly Func<object?, bool>? _writeSource;
    readonly Type _sourceValueType;
    readonly IDisposable _observer;
    IDisposable? _targetSubscription;
    bool _isUpdating;
    bool _isInitializing;
    bool _disposed;

    /// <summary>Creates and starts a binding expression.</summary>
    /// <param name="binding">The binding description.</param>
    /// <param name="source">The source object.</param>
    /// <param name="target">The target adapter.</param>
    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public BindingExpression(Binding binding, object source, IBindingTarget target)
    {
        Binding = binding ?? throw new ArgumentNullException(nameof(binding));
        if (source is null) throw new ArgumentNullException(nameof(source));
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _sourceValueType = typeof(object);
        _readSource = () => binding.Path.TryGetValue(source, out object? v) ? (true, v) : (false, null);
        _writeSource = value => binding.Path.TrySetValue(source, value);
        _observer = new PropertyPathObserver(source, binding.Path, OnSourceChanged);
        Initialize();
    }

    BindingExpression(
        Binding binding,
        IBindingTarget target,
        Type sourceValueType,
        Func<(bool Ok, object? Value)> readSource,
        Func<object?, bool>? writeSource,
        Func<Action, IDisposable> createObserver)
    {
        Binding = binding;
        _target = target;
        _sourceValueType = sourceValueType;
        _readSource = readSource;
        _writeSource = writeSource;
        _observer = createObserver(OnSourceChanged);
        Initialize();
    }

    internal static BindingExpression CreateDelegate<TSource, TValue>(
        Binding binding,
        TSource source,
        string propertyName,
        Func<TSource, TValue> getter,
        Action<TSource, TValue>? setter,
        IBindingTarget target)
        where TSource : INotifyPropertyChanged
    {
        Func<object?, bool>? writeSource = null;
        if (setter is not null)
        {
            writeSource = value =>
            {
                if (value is null)
                {
                    if (typeof(TValue).IsValueType && Nullable.GetUnderlyingType(typeof(TValue)) is null)
                        return false;
                    setter(source, default!);
                    return true;
                }
                if (value is TValue typed)
                {
                    setter(source, typed);
                    return true;
                }
                Type targetType = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
                try
                {
                    setter(source, (TValue)Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture));
                    return true;
                }
                catch
                {
                    return false;
                }
            };
        }

        return new BindingExpression(
            binding,
            target,
            typeof(TValue),
            () => (true, getter(source)),
            writeSource,
            onChanged => new PropertyNameObserver(source, propertyName, onChanged));
    }

    void Initialize()
    {
        _isInitializing = true;
        try
        {
            UpdateTarget();
            if (Binding.Mode == BindingMode.TwoWay)
                _targetSubscription = _target.Subscribe(OnTargetChanged);
        }
        finally
        {
            _isInitializing = false;
        }
    }

    /// <summary>The binding description.</summary>
    public Binding Binding { get; }

    /// <summary>The most recent value written to the target.</summary>
    public object? Value { get; private set; }

    /// <summary>Whether an update is currently in progress (usable to ignore re-entrant notifications).</summary>
    public bool IsUpdating => _isUpdating;

    /// <summary>Re-evaluates the source and writes the result to the target.</summary>
    public void UpdateTarget()
    {
        if (_disposed) return;
        _isUpdating = true;
        try
        {
            var (ok, value) = _readSource();
            if (!ok)
                value = Binding.FallbackValue;
            else
                value = ConvertForward(value);

            if (ReferenceEquals(value, BindingValue.Unset))
                value = ReferenceEquals(Binding.FallbackValue, BindingValue.Unset) ? null : Binding.FallbackValue;

            if (value is null && !ReferenceEquals(Binding.TargetNullValue, BindingValue.Unset))
                value = Binding.TargetNullValue;

            Value = value;
            _target.SetValue(value);
        }
        finally
        {
            _isUpdating = false;
        }
    }

    /// <summary>Reads the target and, in <see cref="BindingMode.TwoWay"/>, writes it back to the source.</summary>
    public void UpdateSource()
    {
        if (_disposed || Binding.Mode != BindingMode.TwoWay || _writeSource is null) return;
        _isUpdating = true;
        try
        {
            object? value = _target.GetValue();
            if (Binding.Converter is not null)
            {
                value = Binding.Converter.ConvertBack(
                    value, _sourceValueType, Binding.ConverterParameter, Binding.ConverterCulture ?? CultureInfo.CurrentCulture);
                if (ReferenceEquals(value, BindingValue.Unset)) return;
            }

            var (ok, current) = _readSource();
            if (ok && Equals(current, value)) return;
            _writeSource(value);
        }
        finally
        {
            _isUpdating = false;
        }
    }

    void OnSourceChanged()
    {
        if (_disposed || _isUpdating || _isInitializing) return;
        if (Binding.Mode == BindingMode.OneTime) return;
        UpdateTarget();
    }

    void OnTargetChanged(object? value)
    {
        if (_disposed || _isUpdating || _isInitializing || Binding.Mode != BindingMode.TwoWay) return;
        UpdateSource();
    }

    object? ConvertForward(object? value)
    {
        var culture = Binding.ConverterCulture ?? CultureInfo.CurrentCulture;
        if (Binding.Converter is not null)
        {
            value = Binding.Converter.Convert(value, _target.TargetType ?? typeof(object), Binding.ConverterParameter, culture);
            if (ReferenceEquals(value, BindingValue.Unset))
                value = ReferenceEquals(Binding.FallbackValue, BindingValue.Unset) ? null : Binding.FallbackValue;
        }

        if (Binding.StringFormat is { Length: > 0 } format && value is not null)
        {
            value = format.IndexOf("{0", StringComparison.Ordinal) >= 0
                ? string.Format(culture, format, value)
                : string.Format(culture, "{0:" + format + "}", value);
        }

        return value;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _observer.Dispose();
        _targetSubscription?.Dispose();
        _targetSubscription = null;
    }
}

/// <summary>
/// Subscribes to <see cref="INotifyPropertyChanged"/> along every object of a property path and rewires the
/// subscriptions whenever an intermediate object is replaced.
/// </summary>
internal sealed class PropertyPathObserver : IDisposable
{
    readonly object _root;
    readonly PropertyPath _path;
    readonly Action _onChanged;
    readonly List<Subscription> _subscriptions = new();
    bool _disposed;
    bool _rewiring;
    bool _pending;

    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    public PropertyPathObserver(object root, PropertyPath path, Action onChanged)
    {
        _root = root;
        _path = path;
        _onChanged = onChanged;
        Rewire();
    }

    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    void Rewire()
    {
        if (_disposed || _rewiring) return;
        _rewiring = true;
        try
        {
            foreach (var subscription in _subscriptions) subscription.Dispose();
            _subscriptions.Clear();

            object? current = _root;
            foreach (var segment in _path.Segments)
            {
                if (current is null) break;
                if (segment.Name.Length > 0 && current is INotifyPropertyChanged notifier)
                {
                    string name = segment.Name;
                    PropertyChangedEventHandler handler = (sender, e) =>
                    {
                        if (string.IsNullOrEmpty(e.PropertyName) || string.Equals(e.PropertyName, name, StringComparison.Ordinal))
                            OnChanged();
                    };
                    notifier.PropertyChanged += handler;
                    _subscriptions.Add(new Subscription(notifier, handler));
                }
                if (!segment.TryGetValue(current, out object? next)) break;
                current = next;
            }
        }
        finally
        {
            _rewiring = false;
        }

        if (_pending)
        {
            _pending = false;
            OnChanged();
        }
    }

    [RequiresUnreferencedCode(MvvmTrimMessages.ReflectionBinding)]
    void OnChanged()
    {
        if (_disposed) return;
        if (_rewiring)
        {
            _pending = true;
            return;
        }
        Rewire();
        _onChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }

    sealed class Subscription : IDisposable
    {
        INotifyPropertyChanged? _notifier;
        PropertyChangedEventHandler? _handler;

        public Subscription(INotifyPropertyChanged notifier, PropertyChangedEventHandler handler)
        {
            _notifier = notifier;
            _handler = handler;
        }

        public void Dispose()
        {
            var notifier = _notifier;
            var handler = _handler;
            _notifier = null;
            _handler = null;
            if (notifier is not null && handler is not null) notifier.PropertyChanged -= handler;
        }
    }
}

/// <summary>AOT-safe observer for a single property name on an <see cref="INotifyPropertyChanged"/> instance.</summary>
internal sealed class PropertyNameObserver : IDisposable
{
    INotifyPropertyChanged? _source;
    PropertyChangedEventHandler? _handler;

    public PropertyNameObserver(INotifyPropertyChanged source, string propertyName, Action onChanged)
    {
        _source = source;
        _handler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || string.Equals(e.PropertyName, propertyName, StringComparison.Ordinal))
                onChanged();
        };
        source.PropertyChanged += _handler;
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
