using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>
/// 导航栈与默认 <see cref="Navigator"/> 实现（design/29 D1）：栈是唯一真相源，
/// 每次操作产生新的只读快照，并驱动 <see cref="NavigationHost"/> 重建页面树。
/// <para>
/// 导航方法必须在所属 UI 线程调用；一次只能进行一个导航操作。异步守卫尚未返回时，
/// 重新进入其他导航操作会抛出 <see cref="NavigationException"/>。
/// </para>
/// </summary>
public sealed class NavigationStack : Navigator
{
    static readonly Task<bool> s_true = Task.FromResult(true);
    static readonly Task<bool> s_false = Task.FromResult(false);

    readonly List<NavigationEntry> _entries = new();
    IReadOnlyList<NavigationEntry> _snapshot = Array.Empty<NavigationEntry>();
    RouteTable _routes = new();
    IDispatcher? _dispatcher;
    Action? _invalidate;
    bool _operationInProgress;
    long _nextKey;

    /// <summary>创建使用指定路由表的导航栈；null 表示使用一张空表。</summary>
    public NavigationStack(RouteTable? routes = null) => _routes = routes ?? new RouteTable();

    /// <summary>路由表。替换它只影响之后的导航，不改变已有条目。</summary>
    public RouteTable Routes
    {
        get => _routes;
        set => _routes = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <inheritdoc />
    public override IReadOnlyList<NavigationEntry> Stack => _snapshot;

    /// <inheritdoc />
    public override NavigationEntry? CurrentEntry => _entries.Count == 0 ? null : _entries[_entries.Count - 1];

    /// <inheritdoc />
    public override bool CanGoBack => _entries.Count > 1;

    /// <inheritdoc />
    public override event Action<NavigatingEventArgs>? Navigating;

    /// <inheritdoc />
    public override event Action<NavigationEventArgs>? NavigatedFrom;

    /// <inheritdoc />
    public override event Action<NavigationEventArgs>? Navigated;

    /// <inheritdoc />
    public override event Action<BackRequestedEventArgs>? BackRequested;

    /// <inheritdoc />
    public override Task<object?> Push(string route, object? args = null)
    {
        BeginOperation();
        try
        {
            var entry = CreateEntry(route, args, out _);
            var navigating = new NavigatingEventArgs(NavigationKind.Push, CurrentEntry, entry, route, args);
            if (!RaiseNavigating(navigating))
            {
                entry.Completion.TrySetCanceled();
                return entry.Completion.Task;
            }
            CompletePush(navigating, entry);
            return entry.Completion.Task;
        }
        finally
        {
            EndOperation();
        }
    }

    /// <inheritdoc />
    public override Task<object?> Push<TArgs>(string route, TArgs args) => Push(route, (object?)args);

    /// <inheritdoc />
    public override void Pop(object? result = null)
    {
        BeginOperation();
        try
        {
            var source = CurrentEntry ?? throw new NavigationException("Cannot pop from an empty navigation stack.");
            var target = _entries.Count > 1 ? _entries[_entries.Count - 2] : null;
            var navigating = new NavigatingEventArgs(NavigationKind.Pop, source, target, target?.Route, null);
            if (!RaiseNavigating(navigating)) return;
            CompletePop(navigating, result, completeWithResult: true);
        }
        finally
        {
            EndOperation();
        }
    }

    /// <inheritdoc />
    public override Task<bool> GoBack()
    {
        BeginOperation();
        try
        {
            if (!CanGoBack)
            {
                EndOperation();
                return s_false;
            }
            var source = CurrentEntry!;
            var target = _entries[_entries.Count - 2];
            var navigating = new NavigatingEventArgs(NavigationKind.Back, source, target, target.Route, null);
            if (!RaiseNavigating(navigating))
            {
                EndOperation();
                return s_false;
            }
            return RunGuarded(navigating, false, () =>
            {
                CompletePop(navigating, null, completeWithResult: true);
                return true;
            });
        }
        catch
        {
            EndOperation();
            throw;
        }
    }

    /// <inheritdoc />
    public override Task Replace(string route, object? args = null)
    {
        BeginOperation();
        try
        {
            var source = CurrentEntry ?? throw new NavigationException("Cannot replace the top page of an empty navigation stack.");
            var replacement = CreateEntry(route, args, out _);
            var navigating = new NavigatingEventArgs(NavigationKind.Replace, source, replacement, route, args);
            if (!RaiseNavigating(navigating))
            {
                replacement.Completion.TrySetCanceled();
                EndOperation();
                return Task.CompletedTask;
            }
            return RunGuarded(navigating, false, () =>
            {
                CompleteReplace(navigating, replacement);
                return true;
            });
        }
        catch
        {
            EndOperation();
            throw;
        }
    }

    /// <inheritdoc />
    public override Task PopToRoot()
    {
        BeginOperation();
        try
        {
            if (_entries.Count <= 1)
            {
                EndOperation();
                return Task.CompletedTask;
            }
            var source = CurrentEntry!;
            var target = _entries[0];
            var navigating = new NavigatingEventArgs(NavigationKind.PopToRoot, source, target, target.Route, null);
            if (!RaiseNavigating(navigating))
            {
                EndOperation();
                return Task.CompletedTask;
            }
            return RunGuarded(navigating, false, () =>
            {
                CompletePopToRoot(navigating);
                return true;
            });
        }
        catch
        {
            EndOperation();
            throw;
        }
    }

    /// <inheritdoc />
    public override Task<bool> OnBackRequested()
    {
        VerifyAccess();
        var args = new BackRequestedEventArgs();
        BackRequested?.Invoke(args);
        return args.Handled ? s_true : GoBack();
    }

    // ------------------------------------------------------------ 操作完成

    void CompletePush(NavigatingEventArgs navigating, NavigationEntry entry)
    {
        var source = CurrentEntry;
        if (source is not null) LeaveForeground(source, navigating);
        _entries.Add(entry);
        UpdateSnapshot();
        entry.LifecycleState = NavigationLifecycleState.Active;
        EnterForeground(entry, navigating, returning: false);
        InvalidateHost();
    }

    void CompletePop(NavigatingEventArgs navigating, object? result, bool completeWithResult)
    {
        var source = CurrentEntry!;
        var target = _entries.Count > 1 ? _entries[_entries.Count - 2] : null;
        LeaveForeground(source, navigating);
        _entries.RemoveAt(_entries.Count - 1);
        DestroyEntry(source, result, completeWithResult);
        UpdateSnapshot();
        if (target is not null)
        {
            target.LifecycleState = NavigationLifecycleState.Active;
            var completed = CompletedArgs(navigating, result);
            EnterForeground(target, completed, returning: true);
        }
        else
        {
            Navigated?.Invoke(CompletedArgs(navigating, result));
        }
        InvalidateHost();
    }

    void CompleteReplace(NavigatingEventArgs navigating, NavigationEntry replacement)
    {
        var source = CurrentEntry!;
        LeaveForeground(source, navigating);
        _entries.RemoveAt(_entries.Count - 1);
        DestroyEntry(source, null, completeWithResult: false);
        _entries.Add(replacement);
        UpdateSnapshot();
        replacement.LifecycleState = NavigationLifecycleState.Active;
        EnterForeground(replacement, navigating, returning: false);
        InvalidateHost();
    }

    void CompletePopToRoot(NavigatingEventArgs navigating)
    {
        var source = CurrentEntry!;
        var root = _entries[0];
        LeaveForeground(source, navigating);
        for (int i = _entries.Count - 1; i >= 1; i--)
        {
            var entry = _entries[i];
            _entries.RemoveAt(i);
            DestroyEntry(entry, null, completeWithResult: false);
        }
        UpdateSnapshot();
        root.LifecycleState = NavigationLifecycleState.Active;
        EnterForeground(root, navigating, returning: true);
        InvalidateHost();
    }

    void LeaveForeground(NavigationEntry entry, NavigatingEventArgs navigating)
    {
        entry.LifecycleState = NavigationLifecycleState.Backgrounded;
        var args = CompletedArgs(navigating, null);
        entry.Page.InvokeOnNavigatedFrom(args);
        NavigatedFrom?.Invoke(args);
    }

    void EnterForeground(NavigationEntry entry, NavigationEventArgs args, bool returning)
    {
        if (returning) entry.Page.InvokeOnNavigatedBackTo(args);
        else entry.Page.InvokeOnNavigatedTo(args);
        Navigated?.Invoke(args);
    }

    static NavigationEventArgs CompletedArgs(NavigatingEventArgs args, object? result) =>
        new(args.Kind, args.SourceEntry, args.TargetEntry, args.TargetRoute, args.Parameter, result);

    static void DestroyEntry(NavigationEntry entry, object? result, bool completeWithResult)
    {
        entry.LifecycleState = NavigationLifecycleState.Destroyed;
        if (completeWithResult) entry.Completion.TrySetResult(result);
        else entry.Completion.TrySetCanceled();
    }

    // ------------------------------------------------------------ 守卫与线程

    Task<T> RunGuarded<T>(NavigatingEventArgs args, T cancelledValue, Func<T> complete)
    {
        Task<bool> guardTask;
        try
        {
            guardTask = CurrentEntry?.Page.InvokeCanNavigateAway(args) ?? throw new NavigationException("Component.CanNavigateAway returned null.");
        }
        catch
        {
            EndOperation();
            throw;
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        guardTask.ContinueWith(t =>
        {
            void Finish()
            {
                T value = default!;
                Exception? error = null;
                System.Collections.Generic.IEnumerable<Exception>? errors = null;
                bool cancelled = false;
                try
                {
                    if (t.IsCanceled)
                    {
                        cancelled = true;
                    }
                    else if (t.IsFaulted)
                    {
                        errors = t.Exception!.InnerExceptions;
                    }
                    else
                    {
                        value = t.Result ? complete() : cancelledValue;
                    }
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                EndOperation();
                if (error is not null) completion.TrySetException(error);
                else if (errors is not null) completion.TrySetException(errors);
                else if (cancelled) completion.TrySetCanceled();
                else completion.TrySetResult(value);
            }

            if (_dispatcher is null || _dispatcher.CheckAccess()) Finish();
            else _dispatcher.Post(Finish);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return completion.Task;
    }

    bool RaiseNavigating(NavigatingEventArgs args)
    {
        Navigating?.Invoke(args);
        return !args.Cancel;
    }

    void BeginOperation()
    {
        VerifyAccess();
        if (_operationInProgress)
            throw new NavigationException("A navigation operation is already in progress; wait for its Task to complete before navigating again.");
        _operationInProgress = true;
    }

    void EndOperation() => _operationInProgress = false;

    void VerifyAccess() => _dispatcher?.VerifyAccess();

    internal void Attach(IDispatcher? dispatcher, Action invalidate)
    {
        _dispatcher = dispatcher;
        _invalidate = invalidate;
    }

    internal void Detach(Action invalidate)
    {
        if (!ReferenceEquals(_invalidate, invalidate)) return;
        _dispatcher = null;
        _invalidate = null;
    }

    void InvalidateHost() => _invalidate?.Invoke();

    // ------------------------------------------------------------ 条目

    NavigationEntry CreateEntry(string route, object? parameter, out RouteTable.RouteDefinition definition)
    {
        definition = _routes.Resolve(route);
        definition.ValidateParameter(parameter);
        var page = definition.Factory(parameter);
        if (page is null) throw new NavigationException("The factory of route '" + route + "' returned null.");
        object key = ++_nextKey;
        page.Key = key;
        return new NavigationEntry(key, route, parameter, page);
    }

    void UpdateSnapshot() => _snapshot = _entries.ToArray();
}
