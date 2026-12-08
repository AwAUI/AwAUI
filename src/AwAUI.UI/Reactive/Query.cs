using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.UI;

/// <summary>
/// 单个查询键的共享缓存条目：维护响应式快照、并发请求去重、新鲜期到期通知、失效重取与取消语义。
/// </summary>
internal sealed class QueryCacheEntry<T> : QueryCacheEntry
{
    readonly QueryClient _client;
    readonly QueryKey _key;
    readonly State<QuerySnapshot<T>> _state;
    readonly object _gate = new();
    readonly List<QueryObserverRegistration> _observers = new();
    Func<CancellationToken, Task<T>>? _lastFetcher;
    RetryPolicy _lastRetryPolicy;
    TimeSpan _staleTime;
    bool _invalidated;
    int _generation;
    CancellationTokenSource? _inFlightCts;
    Task<T>? _inFlightTask;
    IDisposable? _staleTimer;
    bool _disposed;

    internal sealed class QueryObserverRegistration
    {
        public Func<CancellationToken, Task<T>> Fetcher;
        public TimeSpan StaleTime;
        public RetryPolicy RetryPolicy;
        public bool RefetchOnWindowFocus;
        public bool Enabled;

        public QueryObserverRegistration(
            Func<CancellationToken, Task<T>> fetcher,
            TimeSpan staleTime,
            RetryPolicy retryPolicy,
            bool refetchOnWindowFocus,
            bool enabled)
        {
            Fetcher = fetcher;
            StaleTime = staleTime;
            RetryPolicy = retryPolicy;
            RefetchOnWindowFocus = refetchOnWindowFocus;
            Enabled = enabled;
        }
    }

    public QueryCacheEntry(QueryClient client, QueryKey key, QueryOptions<T>? options)
    {
        _client = client;
        _key = key;
        _staleTime = options?.StaleTime ?? client.DefaultStaleTime;
        _lastRetryPolicy = client.ResolveRetryPolicy(options);
        if (options is { HasInitialData: true })
        {
            var now = client.Clock.Now;
            bool isStale = _staleTime == TimeSpan.Zero;
            _state = new State<QuerySnapshot<T>>(new QuerySnapshot<T>(
                QueryStatus.Success,
                options.InitialData,
                hasData: true,
                error: null,
                isFetching: false,
                isStale: isStale,
                failureCount: 0,
                dataUpdatedAt: now), client.Dispatcher, pinDispatcher: true);
        }
        else
        {
            _state = new State<QuerySnapshot<T>>(new QuerySnapshot<T>(QueryStatus.Pending), client.Dispatcher, pinDispatcher: true);
        }
    }

    public override Type ValueType => typeof(T);
    public QueryKey Key => _key;
    public State<QuerySnapshot<T>> State => _state;

    public bool TryGetData(out T? data)
    {
        var snap = _state.Peek();
        if (snap.HasData)
        {
            data = snap.Data;
            return true;
        }
        data = default;
        return false;
    }

    public bool TryGetFreshData(TimeSpan staleTime, out T? data)
    {
        lock (_gate)
        {
            var snap = _state.Peek();
            if (snap.HasData && !IsStaleCore(snap, staleTime))
            {
                data = snap.Data;
                return true;
            }
        }
        data = default;
        return false;
    }

    public void SetData(T data)
    {
        _client.PostToUi(() =>
        {
            TimeSpan now;
            TimeSpan staleTime;
            bool hasObservers;
            lock (_gate)
            {
                if (_disposed) return;
                now = _client.Clock.Now;
                _invalidated = false;
                staleTime = EffectiveStaleTimeLocked();
                hasObservers = _observers.Count > 0;
            }
            bool isStale = staleTime == TimeSpan.Zero;
            Reactive.Untrack(() =>
            {
                var prev = _state.Peek();
                _state.Value = new QuerySnapshot<T>(
                    QueryStatus.Success,
                    data,
                    hasData: true,
                    error: null,
                    isFetching: prev.IsFetching,
                    isStale: isStale,
                    failureCount: 0,
                    dataUpdatedAt: now,
                    errorUpdatedAt: prev.ErrorUpdatedAt);
                return 0;
            });
            if (hasObservers && !isStale) ScheduleStaleTimer(now, staleTime);
            else CancelStaleTimer();
        });
    }

    public void UpdateData(Func<T?, T> updater)
    {
        _client.PostToUi(() =>
        {
            var prev = _state.Peek();
            var next = updater(prev.HasData ? prev.Data : default);
            SetData(next);
        });
    }

    public void AddObserver(QueryObserverRegistration reg)
    {
        bool shouldFetch = false;
        Func<CancellationToken, Task<T>>? fetcher = null;
        RetryPolicy retry = default;
        TimeSpan staleTime = TimeSpan.Zero;
        bool syncStaleFlag = false;
        bool nextStale = true;
        TimeSpan? updatedAt = null;

        lock (_gate)
        {
            if (_disposed) return;
            _observers.Add(reg);
            _lastFetcher = reg.Fetcher;
            _lastRetryPolicy = reg.RetryPolicy;
            _staleTime = reg.StaleTime;

            var snap = _state.Peek();
            nextStale = IsStaleCore(snap, reg.StaleTime);
            if (snap.IsStale != nextStale) syncStaleFlag = true;
            updatedAt = snap.DataUpdatedAt;
            if (reg.Enabled && (!snap.HasData || nextStale))
            {
                shouldFetch = true;
                fetcher = reg.Fetcher;
                retry = reg.RetryPolicy;
                staleTime = reg.StaleTime;
            }
            else if (!nextStale && updatedAt.HasValue)
            {
                staleTime = reg.StaleTime;
            }
        }

        if (syncStaleFlag)
        {
            Reactive.Untrack(() =>
            {
                _state.Update(s => s.WithStale(nextStale));
                return 0;
            });
        }

        if (!nextStale && updatedAt.HasValue)
            ScheduleStaleTimer(updatedAt.Value, staleTime);

        if (shouldFetch && fetcher is not null)
            _ = FetchAsync(fetcher, retry, staleTime, CancellationToken.None);
    }

    public void RemoveObserver(QueryObserverRegistration reg)
    {
        lock (_gate)
        {
            _observers.Remove(reg);
            if (_observers.Count == 0) CancelStaleTimerLocked();
        }
    }

    public Task<T> FetchAsync(
        Func<CancellationToken, Task<T>> fetcher,
        RetryPolicy retryPolicy,
        TimeSpan staleTime,
        CancellationToken callerToken)
    {
        Task<T> sharedTask;
        bool startedNew = false;
        CancellationTokenSource? cts = null;
        TaskCompletionSource<T>? tcs = null;
        int generation = 0;

        lock (_gate)
        {
            if (_disposed) return Task.FromCanceled<T>(new CancellationToken(true));
            _lastFetcher = fetcher;
            _lastRetryPolicy = retryPolicy;
            _staleTime = staleTime;

            // 同键并发请求去重：已有进行中的请求时直接复用
            if (_inFlightTask is not null && !_inFlightTask.IsCompleted)
            {
                sharedTask = _inFlightTask;
            }
            else
            {
                generation = ++_generation;
                cts = new CancellationTokenSource();
                tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                _inFlightCts = cts;
                sharedTask = tcs.Task;
                _inFlightTask = sharedTask;
                startedNew = true;
            }
        }

        if (startedNew)
        {
            _client.PostToUi(() =>
            {
                lock (_gate)
                {
                    if (_disposed || generation != _generation || _inFlightTask is null) return;
                }
                Reactive.Untrack(() =>
                {
                    _state.Update(static s => s.IsFetching ? s : s.WithFetching(true));
                    return 0;
                });
            });
            _ = RunFetchWithRetryAsync(generation, cts!, tcs!, fetcher, retryPolicy, staleTime);
        }

        return callerToken.CanBeCanceled ? WaitWithCancellationAsync(sharedTask, callerToken) : sharedTask;
    }

    public override Task? Invalidate(bool refetchActive)
    {
        Func<CancellationToken, Task<T>>? fetcher = null;
        RetryPolicy retry = default;
        TimeSpan staleTime = TimeSpan.Zero;
        bool hasActiveObserver = false;

        lock (_gate)
        {
            if (_disposed) return null;
            _invalidated = true;
            CancelStaleTimerLocked();
            for (int i = _observers.Count - 1; i >= 0; i--)
            {
                if (_observers[i].Enabled)
                {
                    hasActiveObserver = true;
                    fetcher = _observers[i].Fetcher;
                    retry = _observers[i].RetryPolicy;
                    staleTime = _observers[i].StaleTime;
                    break;
                }
            }
            fetcher ??= _lastFetcher;
        }

        _client.PostToUi(() =>
        {
            Reactive.Untrack(() =>
            {
                _state.Update(static s => s.IsStale ? s : s.WithStale(true));
                return 0;
            });
        });

        if (refetchActive && hasActiveObserver && fetcher is not null)
        {
            // 若已有在途请求，取消旧请求并以最新数据重取
            CancelInFlight();
            return FetchAsync(fetcher, retry, staleTime, CancellationToken.None);
        }
        return null;
    }

    public override void CancelInFlight()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            _generation++;
            cts = _inFlightCts;
            _inFlightCts = null;
            _inFlightTask = null;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        _client.PostToUi(() =>
        {
            Reactive.Untrack(() =>
            {
                _state.Update(static s => s.IsFetching ? s.WithFetching(false) : s);
                return 0;
            });
        });
    }

    public override void RefetchIfStaleOnFocus()
    {
        Func<CancellationToken, Task<T>>? fetcher = null;
        RetryPolicy retry = default;
        TimeSpan staleTime = TimeSpan.Zero;

        lock (_gate)
        {
            if (_disposed || _observers.Count == 0) return;
            QueryObserverRegistration? target = null;
            for (int i = _observers.Count - 1; i >= 0; i--)
            {
                var o = _observers[i];
                if (o.Enabled && o.RefetchOnWindowFocus)
                {
                    target = o;
                    break;
                }
            }
            if (target is null) return;
            var snap = _state.Peek();
            if (!IsStaleCore(snap, target.StaleTime)) return;
            fetcher = target.Fetcher;
            retry = target.RetryPolicy;
            staleTime = target.StaleTime;
        }

        if (fetcher is not null)
            _ = FetchAsync(fetcher, retry, staleTime, CancellationToken.None);
    }

    public override void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            cts = _inFlightCts;
            _inFlightCts = null;
            _inFlightTask = null;
            _observers.Clear();
            CancelStaleTimerLocked();
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    async Task RunFetchWithRetryAsync(
        int generation,
        CancellationTokenSource cts,
        TaskCompletionSource<T> tcs,
        Func<CancellationToken, Task<T>> fetcher,
        RetryPolicy retryPolicy,
        TimeSpan staleTime)
    {
        int attempt = 0;
        try
        {
            while (true)
            {
                cts.Token.ThrowIfCancellationRequested();
                try
                {
                    var task = fetcher(cts.Token)
                        ?? throw new InvalidOperationException("Query 的 fetcher 返回了 null。");
                    var data = await task.ConfigureAwait(false);
                    ApplySuccess(generation, data, staleTime);
                    tcs.TrySetResult(data);
                    return;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    ClearInFlightIfCurrent(generation);
                    tcs.TrySetCanceled(cts.Token);
                    return;
                }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested)
                    {
                        ClearInFlightIfCurrent(generation);
                        tcs.TrySetCanceled(cts.Token);
                        return;
                    }
                    if (retryPolicy.CanRetry(attempt, ex))
                    {
                        var delay = retryPolicy.RetryDelay(attempt, ex);
                        attempt++;
                        await _client.DelayAsync(delay, cts.Token).ConfigureAwait(false);
                        continue;
                    }
                    ApplyError(generation, ex, attempt + 1);
                    tcs.TrySetException(ex);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ClearInFlightIfCurrent(generation);
            tcs.TrySetCanceled(cts.Token);
        }
        catch (Exception ex)
        {
            ApplyError(generation, ex, attempt + 1);
            tcs.TrySetException(ex);
        }
        finally
        {
            lock (_gate)
            {
                if (generation == _generation && ReferenceEquals(_inFlightCts, cts))
                {
                    _inFlightCts = null;
                    _inFlightTask = null;
                    cts.Dispose();
                }
            }
        }
    }

    void ClearInFlightIfCurrent(int generation)
    {
        _client.PostToUi(() =>
        {
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
                _inFlightCts = null;
                _inFlightTask = null;
            }
            Reactive.Untrack(() =>
            {
                _state.Update(static s => s.IsFetching ? s.WithFetching(false) : s);
                return 0;
            });
        });
    }

    void ApplySuccess(int generation, T data, TimeSpan staleTime)
    {
        _client.PostToUi(() =>
        {
            TimeSpan now;
            TimeSpan effectiveStaleTime;
            bool hasObservers;
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
                _inFlightCts = null;
                _inFlightTask = null;
                _invalidated = false;
                now = _client.Clock.Now;
                effectiveStaleTime = _observers.Count > 0 ? EffectiveStaleTimeLocked() : staleTime;
                hasObservers = _observers.Count > 0;
            }
            bool isStale = effectiveStaleTime == TimeSpan.Zero;
            Reactive.Untrack(() =>
            {
                var prev = _state.Peek();
                _state.Value = new QuerySnapshot<T>(
                    QueryStatus.Success,
                    data,
                    hasData: true,
                    error: null,
                    isFetching: false,
                    isStale: isStale,
                    failureCount: 0,
                    dataUpdatedAt: now,
                    errorUpdatedAt: prev.ErrorUpdatedAt);
                return 0;
            });
            if (hasObservers && !isStale) ScheduleStaleTimer(now, effectiveStaleTime);
            else CancelStaleTimer();
        });
    }

    void ApplyError(int generation, Exception error, int failureCount)
    {
        _client.PostToUi(() =>
        {
            TimeSpan now;
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
                _inFlightCts = null;
                _inFlightTask = null;
                now = _client.Clock.Now;
            }
            Reactive.Untrack(() =>
            {
                var prev = _state.Peek();
                // 失败时保留上一次成功的数据（prev.HasData / prev.Data），避免 UI 闪空
                _state.Value = new QuerySnapshot<T>(
                    QueryStatus.Error,
                    prev.HasData ? prev.Data : default,
                    hasData: prev.HasData,
                    error: error,
                    isFetching: false,
                    isStale: true,
                    failureCount: failureCount,
                    dataUpdatedAt: prev.DataUpdatedAt,
                    errorUpdatedAt: now);
                return 0;
            });
            CancelStaleTimer();
        });
    }

    bool IsStaleCore(QuerySnapshot<T> snap, TimeSpan staleTime)
    {
        if (_invalidated || !snap.HasData || !snap.DataUpdatedAt.HasValue) return true;
        if (staleTime == Timeout.InfiniteTimeSpan) return false;
        if (staleTime <= TimeSpan.Zero) return true;
        return (_client.Clock.Now - snap.DataUpdatedAt.Value) >= staleTime;
    }

    TimeSpan EffectiveStaleTimeLocked()
    {
        if (_observers.Count == 0) return _staleTime;
        // 多个观察者存在时以最短的新鲜期为准，保证最敏感的 UI 及时刷新
        TimeSpan min = _observers[0].StaleTime;
        for (int i = 1; i < _observers.Count; i++)
        {
            var s = _observers[i].StaleTime;
            if (min == Timeout.InfiniteTimeSpan) min = s;
            else if (s != Timeout.InfiniteTimeSpan && s < min) min = s;
        }
        return min;
    }

    void ScheduleStaleTimer(TimeSpan updatedAt, TimeSpan staleTime)
    {
        if (staleTime == Timeout.InfiniteTimeSpan || staleTime <= TimeSpan.Zero)
        {
            CancelStaleTimer();
            return;
        }
        var elapsed = _client.Clock.Now - updatedAt;
        var remaining = staleTime - elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            Reactive.Untrack(() =>
            {
                _state.Update(static s => s.IsStale ? s : s.WithStale(true));
                return 0;
            });
            return;
        }
        lock (_gate)
        {
            if (_disposed || _observers.Count == 0) return;
            CancelStaleTimerLocked();
            _staleTimer = _client.Clock.Schedule(remaining, OnStaleTimerFired);
        }
    }

    void OnStaleTimerFired()
    {
        bool nowStale;
        lock (_gate)
        {
            _staleTimer = null;
            if (_disposed) return;
            var snap = _state.Peek();
            nowStale = IsStaleCore(snap, EffectiveStaleTimeLocked());
        }
        if (nowStale)
        {
            Reactive.Untrack(() =>
            {
                _state.Update(static s => s.IsStale ? s : s.WithStale(true));
                return 0;
            });
        }
    }

    void CancelStaleTimer()
    {
        lock (_gate) CancelStaleTimerLocked();
    }

    void CancelStaleTimerLocked()
    {
        _staleTimer?.Dispose();
        _staleTimer = null;
    }

    static async Task<T> WaitWithCancellationAsync(Task<T> task, CancellationToken ct)
    {
        if (task.IsCompleted) return await task.ConfigureAwait(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), tcs);
        var winner = await Task.WhenAny(task, tcs.Task).ConfigureAwait(false);
        if (ReferenceEquals(winner, tcs.Task))
            throw new OperationCanceledException(ct);
        return await task.ConfigureAwait(false);
    }
}

/// <summary>
/// 响应式异步查询观察者（由 <see cref="QueryClient.UseQuery{T}(QueryKey, Func{CancellationToken, Task{T}}, QueryOptions{T}?)"/> 创建）。
/// 在 <c>Build()</c>、<see cref="Computed{T}"/> 或 <see cref="Reactive.Effect(Action)"/> 中读取 <see cref="Data"/> /
/// <see cref="Error"/> / <see cref="IsPending"/> / <see cref="IsFetching"/> / <see cref="IsStale"/> 会自动追踪依赖。
/// 释放以解除观察与轮询。
/// </summary>
public sealed class Query<T> : IQueryPollingParticipant, IDisposable
{
    readonly QueryClient _client;
    readonly QueryOptions<T>? _options;
    readonly State<QueryCacheEntry<T>?> _activeEntry;
    readonly State<QueryKey> _activeKey;
    readonly IDisposable? _keyEffect;
    readonly TimeSpan? _refetchInterval;
    readonly bool _refetchIntervalInBackground;
    readonly object _gate = new();
    QueryCacheEntry<T>.QueryObserverRegistration? _registration;
    IDisposable? _pollTimer;
    bool _disposed;

    internal Query(
        QueryClient client,
        QueryKey key,
        Func<CancellationToken, Task<T>> fetcher,
        QueryOptions<T>? options)
    {
        _client = client;
        _options = options;
        _refetchInterval = options?.RefetchInterval is { } ri && ri > TimeSpan.Zero ? ri : null;
        _refetchIntervalInBackground = options?.RefetchIntervalInBackground ?? false;
        _activeKey = new State<QueryKey>(key, client.Dispatcher, pinDispatcher: true);
        _activeEntry = new State<QueryCacheEntry<T>?>((QueryCacheEntry<T>?)null, client.Dispatcher, pinDispatcher: true);
        AttachKey(key, fetcher);
        if (_refetchInterval.HasValue)
        {
            _client.RegisterPoller(this);
            SchedulePollIfAllowed();
        }
    }

    internal Query(
        QueryClient client,
        Func<QueryKey?> keySelector,
        Func<QueryKey, CancellationToken, Task<T>> fetcher,
        QueryOptions<T>? options)
    {
        _client = client;
        _options = options;
        _refetchInterval = options?.RefetchInterval is { } ri && ri > TimeSpan.Zero ? ri : null;
        _refetchIntervalInBackground = options?.RefetchIntervalInBackground ?? false;
        _activeKey = new State<QueryKey>(default(QueryKey), client.Dispatcher, pinDispatcher: true);
        _activeEntry = new State<QueryCacheEntry<T>?>((QueryCacheEntry<T>?)null, client.Dispatcher, pinDispatcher: true);
        _keyEffect = Reactive.Effect(() =>
        {
            var nextKey = keySelector();
            Reactive.Untrack(() =>
            {
                DetachCurrent();
                if (nextKey is { } k)
                {
                    _activeKey.Value = k;
                    AttachKey(k, ct => fetcher(k, ct));
                }
                else
                {
                    _activeKey.Value = default;
                    _activeEntry.Value = null;
                }
                return 0;
            });
            return null;
        });
        if (_refetchInterval.HasValue)
        {
            _client.RegisterPoller(this);
            SchedulePollIfAllowed();
        }
    }

    /// <summary>当前绑定的查询键。</summary>
    public QueryKey Key => _activeKey.Value;

    /// <summary>当前查询快照（读取自动登记依赖）。</summary>
    public QuerySnapshot<T> Snapshot =>
        _activeEntry.Value is { } entry ? entry.State.Value : new QuerySnapshot<T>(QueryStatus.Pending);

    public QueryStatus Status => Snapshot.Status;
    public T? Data => Snapshot.Data;
    public bool HasData => Snapshot.HasData;
    public Exception? Error => Snapshot.Error;
    public bool IsPending => Snapshot.IsPending;
    public bool IsSuccess => Snapshot.IsSuccess;
    public bool IsError => Snapshot.IsError;
    public bool IsFetching => Snapshot.IsFetching;
    public bool IsStale => Snapshot.IsStale;
    public int FailureCount => Snapshot.FailureCount;
    public TimeSpan? DataUpdatedAt => Snapshot.DataUpdatedAt;
    public TimeSpan? ErrorUpdatedAt => Snapshot.ErrorUpdatedAt;

    /// <summary>手动触发一次立即重取（忽略新鲜期）。</summary>
    public Task<T?> RefetchAsync(CancellationToken cancellationToken = default)
    {
        QueryCacheEntry<T>? entry;
        QueryCacheEntry<T>.QueryObserverRegistration? reg;
        lock (_gate)
        {
            if (_disposed) return Task.FromResult<T?>(default);
            entry = _activeEntry.Peek();
            reg = _registration;
        }
        if (entry is null || reg is null) return Task.FromResult<T?>(default);
        return RefetchCoreAsync(entry, reg, cancellationToken);
    }

    static async Task<T?> RefetchCoreAsync(
        QueryCacheEntry<T> entry,
        QueryCacheEntry<T>.QueryObserverRegistration reg,
        CancellationToken ct)
    {
        return await entry.FetchAsync(reg.Fetcher, reg.RetryPolicy, reg.StaleTime, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pollTimer?.Dispose();
            _pollTimer = null;
        }
        _client.UnregisterPoller(this);
        _keyEffect?.Dispose();
        DetachCurrent();
    }

    void AttachKey(QueryKey key, Func<CancellationToken, Task<T>> fetcher)
    {
        var entry = _client.GetOrCreateEntry<T>(key, _options);
        var reg = new QueryCacheEntry<T>.QueryObserverRegistration(
            fetcher,
            _options?.StaleTime ?? _client.DefaultStaleTime,
            _client.ResolveRetryPolicy(_options),
            _options?.RefetchOnWindowFocus ?? _client.DefaultRefetchOnWindowFocus,
            _options?.Enabled ?? true);
        lock (_gate)
        {
            if (_disposed) return;
            _registration = reg;
        }
        _activeEntry.Value = entry;
        entry.AddObserver(reg);
    }

    void DetachCurrent()
    {
        QueryCacheEntry<T>? entry;
        QueryCacheEntry<T>.QueryObserverRegistration? reg;
        lock (_gate)
        {
            entry = _activeEntry.Peek();
            reg = _registration;
            _registration = null;
        }
        if (entry is not null && reg is not null)
            entry.RemoveObserver(reg);
    }

    void SchedulePollIfAllowed()
    {
        if (!_refetchInterval.HasValue) return;
        lock (_gate)
        {
            if (_disposed) return;
            _pollTimer?.Dispose();
            _pollTimer = null;
            if (!CanPollNow()) return;
            _pollTimer = _client.Clock.Schedule(_refetchInterval.Value, OnPollTick);
        }
    }

    bool CanPollNow() =>
        _refetchInterval.HasValue
        && (_options?.Enabled ?? true)
        && (_refetchIntervalInBackground || (_client.IsAppActive && _client.IsWindowFocused));

    void OnPollTick()
    {
        QueryCacheEntry<T>? entry;
        QueryCacheEntry<T>.QueryObserverRegistration? reg;
        lock (_gate)
        {
            _pollTimer = null;
            if (_disposed) return;
            if (!CanPollNow()) return;
            entry = _activeEntry.Peek();
            reg = _registration;
        }
        if (entry is not null && reg is not null)
        {
            _ = entry.FetchAsync(reg.Fetcher, reg.RetryPolicy, reg.StaleTime, CancellationToken.None)
                .ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }
        SchedulePollIfAllowed();
    }

    void IQueryPollingParticipant.OnVisibilityChanged() => SchedulePollIfAllowed();

    void IQueryPollingParticipant.OnClientDisposed()
    {
        lock (_gate)
        {
            _pollTimer?.Dispose();
            _pollTimer = null;
        }
    }
}
