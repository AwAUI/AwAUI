using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace AwAUI.Mvvm;

/// <summary>
/// A command whose sole purpose is to relay its functionality to other objects by invoking delegates.
/// </summary>
public sealed class RelayCommand : ICommand
{
    readonly Action _execute;
    readonly Func<bool>? _canExecute;

    /// <summary>Initializes a new <see cref="RelayCommand"/> that can always execute.</summary>
    /// <param name="execute">The execution logic.</param>
    public RelayCommand(Action execute) : this(execute, null) { }

    /// <summary>Initializes a new <see cref="RelayCommand"/>.</summary>
    /// <param name="execute">The execution logic.</param>
    /// <param name="canExecute">The execution status logic.</param>
    public RelayCommand(Action execute, Func<bool>? canExecute)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc />
    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    /// <inheritdoc />
    public void Execute(object? parameter) => _execute();

    /// <summary>Raises <see cref="CanExecuteChanged"/> so consumers re-query <see cref="CanExecute"/>.</summary>
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// A generic command whose sole purpose is to relay its functionality to other objects by invoking delegates.
/// </summary>
/// <typeparam name="T">The type of the command parameter.</typeparam>
public sealed class RelayCommand<T> : ICommand
{
    readonly Action<T?> _execute;
    readonly Predicate<T?>? _canExecute;

    /// <summary>Initializes a new <see cref="RelayCommand{T}"/> that can always execute.</summary>
    /// <param name="execute">The execution logic.</param>
    public RelayCommand(Action<T?> execute) : this(execute, null) { }

    /// <summary>Initializes a new <see cref="RelayCommand{T}"/>.</summary>
    /// <param name="execute">The execution logic.</param>
    /// <param name="canExecute">The execution status logic.</param>
    public RelayCommand(Action<T?> execute, Predicate<T?>? canExecute)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc />
    public bool CanExecute(object? parameter)
    {
        if (!TryConvertParameter(parameter, out T? typed)) return false;
        return _canExecute?.Invoke(typed) ?? true;
    }

    /// <inheritdoc />
    public void Execute(object? parameter)
    {
        if (!TryConvertParameter(parameter, out T? typed))
            throw new ArgumentException($"Command parameter must be of type {typeof(T).FullName}.", nameof(parameter));
        _execute(typed);
    }

    /// <summary>Raises <see cref="CanExecuteChanged"/> so consumers re-query <see cref="CanExecute"/>.</summary>
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    internal static bool TryConvertParameter(object? parameter, out T? result)
    {
        if (parameter is null)
        {
            result = default;
            return default(T) is null;
        }
        if (parameter is T typed)
        {
            result = typed;
            return true;
        }
        result = default;
        return false;
    }
}

/// <summary>
/// An asynchronous <see cref="ICommand"/> implementation that tracks execution state, optionally prevents
/// concurrent executions, and supports cancellation.
/// </summary>
public sealed class AsyncRelayCommand : ObservableObject, ICommand
{
    readonly Func<Task>? _execute;
    readonly Func<CancellationToken, Task>? _cancelableExecute;
    readonly Func<bool>? _canExecute;
    readonly bool _allowConcurrentExecutions;
    Task? _executionTask;
    CancellationTokenSource? _cts;
    bool _isCancellationRequested;

    /// <summary>Initializes a new <see cref="AsyncRelayCommand"/>.</summary>
    public AsyncRelayCommand(Func<Task> execute) : this(execute, null, false) { }

    /// <summary>Initializes a new <see cref="AsyncRelayCommand"/>.</summary>
    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute, bool allowConcurrentExecutions = false)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
        _allowConcurrentExecutions = allowConcurrentExecutions;
    }

    /// <summary>Initializes a new cancelable <see cref="AsyncRelayCommand"/>.</summary>
    public AsyncRelayCommand(Func<CancellationToken, Task> cancelableExecute)
        : this(cancelableExecute, null, false) { }

    /// <summary>Initializes a new cancelable <see cref="AsyncRelayCommand"/>.</summary>
    public AsyncRelayCommand(Func<CancellationToken, Task> cancelableExecute, Func<bool>? canExecute, bool allowConcurrentExecutions = false)
    {
        _cancelableExecute = cancelableExecute ?? throw new ArgumentNullException(nameof(cancelableExecute));
        _canExecute = canExecute;
        _allowConcurrentExecutions = allowConcurrentExecutions;
    }

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <summary>Gets the last or currently running execution task, if any.</summary>
    public Task? ExecutionTask
    {
        get => _executionTask;
        private set
        {
            if (SetProperty(ref _executionTask, value))
            {
                RaisePropertyChanged(nameof(IsRunning), nameof(CanBeCanceled));
            }
        }
    }

    /// <summary>Gets whether the command is currently executing.</summary>
    public bool IsRunning => _executionTask is { IsCompleted: false };

    /// <summary>Gets whether a running cancelable execution can be canceled.</summary>
    public bool CanBeCanceled => _cancelableExecute is not null && IsRunning;

    /// <summary>Gets whether cancellation has been requested for the current execution.</summary>
    public bool IsCancellationRequested
    {
        get => _isCancellationRequested;
        private set => SetProperty(ref _isCancellationRequested, value);
    }

    /// <inheritdoc />
    public bool CanExecute(object? parameter)
    {
        bool allowed = _canExecute?.Invoke() ?? true;
        return allowed && (_allowConcurrentExecutions || !IsRunning);
    }

    /// <inheritdoc />
    public async void Execute(object? parameter)
    {
        try
        {
            await ExecuteAsync(parameter).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when Cancel() is invoked on a cancelable async command.
        }
    }

    /// <summary>Executes the asynchronous command and returns its <see cref="Task"/>.</summary>
    public async Task ExecuteAsync(object? parameter)
    {
        CancellationTokenSource? cts = null;
        if (_cancelableExecute is not null)
        {
            _cts?.Dispose();
            cts = new CancellationTokenSource();
            _cts = cts;
            IsCancellationRequested = false;
        }

        Task task = _execute is not null
            ? _execute()
            : _cancelableExecute!(cts!.Token);

        ExecutionTask = task;
        NotifyCanExecuteChanged();

        try
        {
            await task.ConfigureAwait(false);
        }
        finally
        {
            RaisePropertyChanged(nameof(IsRunning), nameof(CanBeCanceled));
            NotifyCanExecuteChanged();
        }
    }

    /// <summary>Cancels the ongoing execution if this command was created with a <see cref="CancellationToken"/> delegate.</summary>
    public void Cancel()
    {
        if (_cts is { IsCancellationRequested: false } cts)
        {
            IsCancellationRequested = true;
            cts.Cancel();
            RaisePropertyChanged(nameof(CanBeCanceled));
        }
    }

    /// <summary>Raises <see cref="CanExecuteChanged"/> so consumers re-query <see cref="CanExecute"/>.</summary>
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// A generic asynchronous <see cref="ICommand"/> implementation that tracks execution state and supports cancellation.
/// </summary>
/// <typeparam name="T">The type of the command parameter.</typeparam>
public sealed class AsyncRelayCommand<T> : ObservableObject, ICommand
{
    readonly Func<T?, Task>? _execute;
    readonly Func<T?, CancellationToken, Task>? _cancelableExecute;
    readonly Predicate<T?>? _canExecute;
    readonly bool _allowConcurrentExecutions;
    Task? _executionTask;
    CancellationTokenSource? _cts;
    bool _isCancellationRequested;

    /// <summary>Initializes a new <see cref="AsyncRelayCommand{T}"/>.</summary>
    public AsyncRelayCommand(Func<T?, Task> execute) : this(execute, null, false) { }

    /// <summary>Initializes a new <see cref="AsyncRelayCommand{T}"/>.</summary>
    public AsyncRelayCommand(Func<T?, Task> execute, Predicate<T?>? canExecute, bool allowConcurrentExecutions = false)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
        _allowConcurrentExecutions = allowConcurrentExecutions;
    }

    /// <summary>Initializes a new cancelable <see cref="AsyncRelayCommand{T}"/>.</summary>
    public AsyncRelayCommand(Func<T?, CancellationToken, Task> cancelableExecute)
        : this(cancelableExecute, null, false) { }

    /// <summary>Initializes a new cancelable <see cref="AsyncRelayCommand{T}"/>.</summary>
    public AsyncRelayCommand(Func<T?, CancellationToken, Task> cancelableExecute, Predicate<T?>? canExecute, bool allowConcurrentExecutions = false)
    {
        _cancelableExecute = cancelableExecute ?? throw new ArgumentNullException(nameof(cancelableExecute));
        _canExecute = canExecute;
        _allowConcurrentExecutions = allowConcurrentExecutions;
    }

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <summary>Gets the last or currently running execution task, if any.</summary>
    public Task? ExecutionTask
    {
        get => _executionTask;
        private set
        {
            if (SetProperty(ref _executionTask, value))
            {
                RaisePropertyChanged(nameof(IsRunning), nameof(CanBeCanceled));
            }
        }
    }

    /// <summary>Gets whether the command is currently executing.</summary>
    public bool IsRunning => _executionTask is { IsCompleted: false };

    /// <summary>Gets whether a running cancelable execution can be canceled.</summary>
    public bool CanBeCanceled => _cancelableExecute is not null && IsRunning;

    /// <summary>Gets whether cancellation has been requested for the current execution.</summary>
    public bool IsCancellationRequested
    {
        get => _isCancellationRequested;
        private set => SetProperty(ref _isCancellationRequested, value);
    }

    /// <inheritdoc />
    public bool CanExecute(object? parameter)
    {
        if (!RelayCommand<T>.TryConvertParameter(parameter, out T? typed)) return false;
        bool allowed = _canExecute?.Invoke(typed) ?? true;
        return allowed && (_allowConcurrentExecutions || !IsRunning);
    }

    /// <inheritdoc />
    public async void Execute(object? parameter)
    {
        try
        {
            await ExecuteAsync(parameter).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when Cancel() is invoked on a cancelable async command.
        }
    }

    /// <summary>Executes the asynchronous command and returns its <see cref="Task"/>.</summary>
    public async Task ExecuteAsync(object? parameter)
    {
        if (!RelayCommand<T>.TryConvertParameter(parameter, out T? typed))
            throw new ArgumentException($"Command parameter must be of type {typeof(T).FullName}.", nameof(parameter));

        CancellationTokenSource? cts = null;
        if (_cancelableExecute is not null)
        {
            _cts?.Dispose();
            cts = new CancellationTokenSource();
            _cts = cts;
            IsCancellationRequested = false;
        }

        Task task = _execute is not null
            ? _execute(typed)
            : _cancelableExecute!(typed, cts!.Token);

        ExecutionTask = task;
        NotifyCanExecuteChanged();

        try
        {
            await task.ConfigureAwait(false);
        }
        finally
        {
            RaisePropertyChanged(nameof(IsRunning), nameof(CanBeCanceled));
            NotifyCanExecuteChanged();
        }
    }

    /// <summary>Cancels the ongoing execution if this command was created with a <see cref="CancellationToken"/> delegate.</summary>
    public void Cancel()
    {
        if (_cts is { IsCancellationRequested: false } cts)
        {
            IsCancellationRequested = true;
            cts.Cancel();
            RaisePropertyChanged(nameof(CanBeCanceled));
        }
    }

    /// <summary>Raises <see cref="CanExecuteChanged"/> so consumers re-query <see cref="CanExecute"/>.</summary>
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
