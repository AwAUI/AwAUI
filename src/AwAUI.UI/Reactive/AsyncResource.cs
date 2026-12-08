using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>响应式异步派生资源（<see cref="AsyncResource{T}"/>）的三种生命周期状态。</summary>
public enum AsyncResourceStatus : byte
{
    /// <summary>尚无可用数据，首次加载进行中。</summary>
    Pending = 0,

    /// <summary>已就绪，<see cref="AsyncResourceSnapshot{T}.Value"/> 为最新结果。</summary>
    Ready = 1,

    /// <summary>最近一次加载失败，<see cref="AsyncResourceSnapshot{T}.Error"/> 为异常。</summary>
    Error = 2,
}

/// <summary>
/// <see cref="AsyncResource{T}"/> 的不可变响应式快照。
/// <para>
/// 当依赖变更触发重跑时，若此前已成功加载过数据，快照会保留上一次成功的值（<see cref="HasValue"/> 为 true）
/// 并将 <see cref="IsRefreshing"/> 置为 true；当加载失败且启用了保留旧数据时，同样保留上次成功值避免 UI 闪空。
/// </para>
/// </summary>
public readonly struct AsyncResourceSnapshot<T> : IEquatable<AsyncResourceSnapshot<T>>
{
    public AsyncResourceSnapshot(
        AsyncResourceStatus status,
        T value = default!,
        bool hasValue = false,
        Exception? error = null,
        bool isRefreshing = false)
    {
        if (status == AsyncResourceStatus.Error && error is null)
            throw new ArgumentNullException(nameof(error), "错误状态必须提供异常。");
        Status = status;
        Value = value;
        HasValue = hasValue || status == AsyncResourceStatus.Ready;
        Error = error;
        IsRefreshing = isRefreshing;
    }

    public AsyncResourceStatus Status { get; }
    public T Value { get; }
    public bool HasValue { get; }
    public Exception? Error { get; }
    public bool IsRefreshing { get; }

    public bool IsPending => Status == AsyncResourceStatus.Pending;
    public bool IsReady => Status == AsyncResourceStatus.Ready;
    public bool IsError => Status == AsyncResourceStatus.Error;
    public bool IsBusy => IsPending || IsRefreshing;

    internal AsyncResourceSnapshot<T> WithRefreshing(bool isRefreshing) =>
        new(Status, Value, HasValue, Error, isRefreshing);

    public bool Equals(AsyncResourceSnapshot<T> other) =>
        Status == other.Status
        && HasValue == other.HasValue
        && IsRefreshing == other.IsRefreshing
        && EqualityComparer<T>.Default.Equals(Value, other.Value)
        && ReferenceEquals(Error, other.Error);

    public override bool Equals(object? obj) => obj is AsyncResourceSnapshot<T> other && Equals(other);

    public override int GetHashCode()
    {
        int hash = (int)Status;
        hash = hash * 31 + (HasValue ? 1 : 0);
        hash = hash * 31 + (IsRefreshing ? 1 : 0);
        hash = hash * 31 + (Error is null ? 0 : Error.GetHashCode());
        hash = hash * 31 + (Value is null ? 0 : EqualityComparer<T>.Default.GetHashCode(Value));
        return hash;
    }

    public static bool operator ==(AsyncResourceSnapshot<T> left, AsyncResourceSnapshot<T> right) => left.Equals(right);
    public static bool operator !=(AsyncResourceSnapshot<T> left, AsyncResourceSnapshot<T> right) => !left.Equals(right);

    public override string ToString() => Status switch
    {
        AsyncResourceStatus.Error => "Error(" + Error?.Message + ")",
        AsyncResourceStatus.Ready => "Ready(" + (Value is null ? "" : Value.ToString()) + ")",
        _ => "Pending",
    };
}

/// <summary>创建 <see cref="AsyncResource{T}"/> 的便捷工厂。</summary>
public static class AsyncResource
{
    /// <summary>
    /// 创建由响应式源驱动的异步派生资源：自动追踪 <paramref name="source"/> 中读取的所有 <see cref="State{T}"/> / <see cref="Computed{T}"/>，
    /// 源值变化时取消上一次未完成任务并以新源值重新执行 <paramref name="fetcher"/>。
    /// </summary>
    public static AsyncResource<TResult> From<TSource, TResult>(
        Func<TSource> source,
        Func<TSource, CancellationToken, Task<TResult>> fetcher,
        IEqualityComparer<TSource>? sourceComparer = null,
        IDispatcher? dispatcher = null,
        bool keepPreviousDataOnError = true)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (fetcher is null) throw new ArgumentNullException(nameof(fetcher));
        var computedSource = new Computed<TSource>(source, sourceComparer);
        return new AsyncResource<TResult>(
            ct =>
            {
                var input = computedSource.Value;
                return fetcher(input, ct);
            },
            dispatcher,
            keepPreviousDataOnError);
    }
}

/// <summary>
/// 响应式异步派生原语：在内部通过 <see cref="Reactive.Effect(Func{Action?})"/> 自动追踪加载器在首次 <c>await</c> 之前
/// 读取的响应式依赖（或配合 <see cref="AsyncResource.From{TSource, TResult}"/> 追踪显式源），依赖变化时自动取消旧任务、
/// 丢弃迟到结果并启动新任务，向外暴露 <see cref="AsyncResourceStatus.Pending"/> / <see cref="AsyncResourceStatus.Ready"/> /
/// <see cref="AsyncResourceStatus.Error"/> 响应式状态。
/// </summary>
public sealed class AsyncResource<T> : IDisposable
{
    readonly State<AsyncResourceSnapshot<T>> _state;
    readonly State<int> _reloadTick;
    readonly IDispatcher? _dispatcher;
    readonly bool _keepPreviousDataOnError;
    readonly object _gate = new();
    readonly IDisposable _effect;
    CancellationTokenSource? _cts;
    Task _currentTask = Task.CompletedTask;
    int _generation;
    bool _disposed;

    /// <summary>
    /// 创建响应式异步派生资源并立即开始首次求值。
    /// 在 <paramref name="loader"/> 中于首次 <c>await</c> 之前读取的 <see cref="State{T}"/> / <see cref="Computed{T}"/> 会自动登记为依赖。
    /// </summary>
    public AsyncResource(
        Func<CancellationToken, Task<T>> loader,
        IDispatcher? dispatcher = null,
        bool keepPreviousDataOnError = true)
    {
        if (loader is null) throw new ArgumentNullException(nameof(loader));
        _dispatcher = dispatcher ?? Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        _keepPreviousDataOnError = keepPreviousDataOnError;
        _state = new State<AsyncResourceSnapshot<T>>(
            new AsyncResourceSnapshot<T>(AsyncResourceStatus.Pending),
            _dispatcher,
            pinDispatcher: true);
        _reloadTick = new State<int>(0, _dispatcher, pinDispatcher: true);
        _effect = Reactive.Effect(() =>
        {
            _ = _reloadTick.Value;
            return StartRun(loader);
        });
    }

    /// <summary>底层响应式快照状态。</summary>
    public State<AsyncResourceSnapshot<T>> State => _state;

    /// <summary>当前快照（读取自动登记依赖）。</summary>
    public AsyncResourceSnapshot<T> Snapshot => _state.Value;

    public AsyncResourceStatus Status => _state.Value.Status;
    public T Value => _state.Value.Value;
    public bool HasValue => _state.Value.HasValue;
    public Exception? Error => _state.Value.Error;
    public bool IsPending => _state.Value.IsPending;
    public bool IsReady => _state.Value.IsReady;
    public bool IsError => _state.Value.IsError;
    public bool IsRefreshing => _state.Value.IsRefreshing;
    public bool IsBusy => _state.Value.IsBusy;

    /// <summary>当前最近一次启动的异步任务（可用于测试等待；异常已写入快照，不向外抛未观察异常）。</summary>
    public Task CurrentTask
    {
        get { lock (_gate) return _currentTask; }
    }

    public bool IsDisposed
    {
        get { lock (_gate) return _disposed; }
    }

    /// <summary>使用当前依赖值手动重新运行一次加载器，取消尚未完成的旧任务。</summary>
    public Task Reload()
    {
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
        }
        _reloadTick.Update(static n => n + 1);
        return CurrentTask;
    }

    /// <summary><see cref="Reload"/> 的别名。</summary>
    public Task Refresh() => Reload();

    /// <summary>取消当前进行中的任务（不视为错误，也不解除后续依赖变化时的自动重跑）。</summary>
    public void Cancel()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed) return;
            _generation++;
            cts = _cts;
            _cts = null;
        }
        cts?.Cancel();
        _state.Update(static s => s.IsRefreshing ? s.WithRefreshing(false) : s);
    }

    /// <summary>停止依赖追踪、取消进行中的任务并丢弃后续结果。幂等。</summary>
    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            cts = _cts;
            _cts = null;
        }
        _effect.Dispose();
        cts?.Cancel();
    }

    Action StartRun(Func<CancellationToken, Task<T>> loader)
    {
        CancellationTokenSource cts;
        int generation;
        AsyncResourceSnapshot<T> next;
        lock (_gate)
        {
            if (_disposed) return static () => { };
            generation = ++_generation;
            cts = new CancellationTokenSource();
            _cts = cts;
            var current = _state.Peek();
            next = current.IsPending ? current : current.WithRefreshing(true);
        }

        // 在追踪帧之外写入自身快照，避免 AsyncResource 追踪到自己的 _state
        Reactive.Untrack(() =>
        {
            _state.Value = next;
            return 0;
        });

        Task<T> innerTask;
        try
        {
            // 同步启动部分仍在 Effect 的追踪帧内运行，因此首次 await 之前读取的 State / Computed 会自动登记依赖
            innerTask = loader(cts.Token)
                ?? throw new InvalidOperationException("AsyncResource 的加载器返回了 null。");
        }
        catch (OperationCanceledException)
        {
            CompleteCancellation(generation, cts);
            return () => CancelGeneration(generation, cts);
        }
        catch (Exception ex)
        {
            Apply(generation, default!, ex);
            ReleaseCtsIfCurrent(generation, cts);
            return () => CancelGeneration(generation, cts);
        }

        var tracked = AwaitAsync(generation, cts, innerTask);
        lock (_gate)
        {
            if (generation == _generation) _currentTask = tracked;
        }
        return () => CancelGeneration(generation, cts);
    }

    void CancelGeneration(int generation, CancellationTokenSource cts)
    {
        lock (_gate)
        {
            if (generation == _generation)
            {
                _generation++;
                _cts = null;
            }
        }
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    void CompleteCancellation(int generation, CancellationTokenSource cts)
    {
        ReleaseCtsIfCurrent(generation, cts);
    }

    void ReleaseCtsIfCurrent(int generation, CancellationTokenSource cts)
    {
        lock (_gate)
        {
            if (generation == _generation && ReferenceEquals(_cts, cts))
            {
                _cts = null;
                cts.Dispose();
            }
        }
    }

    async Task AwaitAsync(int generation, CancellationTokenSource cts, Task<T> innerTask)
    {
        try
        {
            T value;
            try
            {
                value = await innerTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Apply(generation, default!, ex);
                return;
            }
            Apply(generation, value, null);
        }
        finally
        {
            ReleaseCtsIfCurrent(generation, cts);
        }
    }

    void Apply(int generation, T value, Exception? error)
    {
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Post(() => Apply(generation, value, error));
            return;
        }
        lock (_gate)
        {
            if (_disposed || generation != _generation) return;
            _cts = null;
        }
        Reactive.Untrack(() =>
        {
            if (error is null)
            {
                _state.Value = new AsyncResourceSnapshot<T>(AsyncResourceStatus.Ready, value, hasValue: true);
            }
            else
            {
                var prev = _state.Peek();
                bool keep = _keepPreviousDataOnError && prev.HasValue;
                _state.Value = new AsyncResourceSnapshot<T>(
                    AsyncResourceStatus.Error,
                    keep ? prev.Value : default!,
                    hasValue: keep,
                    error: error,
                    isRefreshing: false);
            }
            return 0;
        });
    }
}
