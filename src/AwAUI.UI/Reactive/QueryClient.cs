using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>异步查询（<see cref="Query{T}"/> / <see cref="InfiniteQuery{TPage, TPageParam}"/>）的生命周期状态。</summary>
public enum QueryStatus : byte
{
    /// <summary>尚无成功数据（首次加载中或尚未启用）。</summary>
    Pending = 0,

    /// <summary>已成功获取数据。</summary>
    Success = 1,

    /// <summary>最近一次获取失败（若此前有成功数据，仍保留在 <see cref="QuerySnapshot{T}.Data"/> 中避免 UI 闪空）。</summary>
    Error = 2,
}

/// <summary>查询配置项。</summary>
public sealed class QueryOptions<T>
{
    /// <summary>数据保持新鲜的时长（为 null 时沿用 <see cref="QueryClient.DefaultStaleTime"/>；<see cref="Timeout.InfiniteTimeSpan"/> 表示除非主动失效否则永不过期）。</summary>
    public TimeSpan? StaleTime { get; init; }

    /// <summary>失败后的最大重试次数（为 null 时沿用 <see cref="QueryClient.DefaultRetryCount"/>）。</summary>
    public int? RetryCount { get; init; }

    /// <summary>第 <c>attempt</c> 次重试（0 起算）前的退避延迟；为 null 时沿用指数退避。</summary>
    public Func<int, Exception, TimeSpan>? RetryDelay { get; init; }

    /// <summary>自定义是否应重试某次异常；为 null 时所有非取消异常均按 <see cref="RetryCount"/> 重试。</summary>
    public Func<int, Exception, bool>? ShouldRetry { get; init; }

    /// <summary>轮询重取间隔；为 null 或非正数时关闭轮询。</summary>
    public TimeSpan? RefetchInterval { get; init; }

    /// <summary>应用切入后台或窗口失焦时是否继续轮询；默认 false（后台自动暂停轮询）。</summary>
    public bool RefetchIntervalInBackground { get; init; }

    /// <summary>窗口/应用重新获得焦点时若查询已过期是否自动后台重取（为 null 时沿用 <see cref="QueryClient.DefaultRefetchOnWindowFocus"/>）。</summary>
    public bool? RefetchOnWindowFocus { get; init; }

    /// <summary>是否启用自动拉取；默认 true。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>可选初始缓存数据（配合 <see cref="HasInitialData"/> 使用）。</summary>
    public T? InitialData { get; init; }

    /// <summary>是否提供了 <see cref="InitialData"/>。</summary>
    public bool HasInitialData { get; init; }
}

/// <summary>
/// 异步查询的不可变响应式快照。读取其属性会自动登记响应式依赖。
/// </summary>
public readonly struct QuerySnapshot<T> : IEquatable<QuerySnapshot<T>>
{
    public QuerySnapshot(
        QueryStatus status,
        T? data = default,
        bool hasData = false,
        Exception? error = null,
        bool isFetching = false,
        bool isStale = true,
        int failureCount = 0,
        TimeSpan? dataUpdatedAt = null,
        TimeSpan? errorUpdatedAt = null)
    {
        Status = status;
        Data = data;
        HasData = hasData || status == QueryStatus.Success;
        Error = error;
        IsFetching = isFetching;
        IsStale = isStale;
        FailureCount = failureCount;
        DataUpdatedAt = dataUpdatedAt;
        ErrorUpdatedAt = errorUpdatedAt;
    }

    public QueryStatus Status { get; }
    public T? Data { get; }
    public bool HasData { get; }
    public Exception? Error { get; }
    public bool IsFetching { get; }
    public bool IsStale { get; }
    public int FailureCount { get; }
    public TimeSpan? DataUpdatedAt { get; }
    public TimeSpan? ErrorUpdatedAt { get; }

    /// <summary>尚无数据且处于等待/首次加载状态。</summary>
    public bool IsPending => Status == QueryStatus.Pending && !HasData;

    /// <summary>最近一次请求成功。</summary>
    public bool IsSuccess => Status == QueryStatus.Success;

    /// <summary>最近一次请求失败。</summary>
    public bool IsError => Status == QueryStatus.Error;

    internal QuerySnapshot<T> WithFetching(bool isFetching) =>
        new(Status, Data, HasData, Error, isFetching, IsStale, FailureCount, DataUpdatedAt, ErrorUpdatedAt);

    internal QuerySnapshot<T> WithStale(bool isStale) =>
        new(Status, Data, HasData, Error, IsFetching, isStale, FailureCount, DataUpdatedAt, ErrorUpdatedAt);

    public bool Equals(QuerySnapshot<T> other) =>
        Status == other.Status
        && HasData == other.HasData
        && IsFetching == other.IsFetching
        && IsStale == other.IsStale
        && FailureCount == other.FailureCount
        && DataUpdatedAt == other.DataUpdatedAt
        && ErrorUpdatedAt == other.ErrorUpdatedAt
        && EqualityComparer<T?>.Default.Equals(Data, other.Data)
        && ReferenceEquals(Error, other.Error);

    public override bool Equals(object? obj) => obj is QuerySnapshot<T> other && Equals(other);

    public override int GetHashCode()
    {
        int hash = (int)Status;
        hash = hash * 31 + (HasData ? 1 : 0);
        hash = hash * 31 + (IsFetching ? 1 : 0);
        hash = hash * 31 + (IsStale ? 1 : 0);
        hash = hash * 31 + FailureCount;
        hash = hash * 31 + (DataUpdatedAt?.GetHashCode() ?? 0);
        hash = hash * 31 + (Error is null ? 0 : Error.GetHashCode());
        hash = hash * 31 + (Data is null ? 0 : EqualityComparer<T?>.Default.GetHashCode(Data));
        return hash;
    }

    public static bool operator ==(QuerySnapshot<T> left, QuerySnapshot<T> right) => left.Equals(right);
    public static bool operator !=(QuerySnapshot<T> left, QuerySnapshot<T> right) => !left.Equals(right);
}

/// <summary>
/// 服务端/异步状态缓存中心（对标 TanStack Query 的 QueryClient）：管理查询缓存、请求去重、
/// 新鲜期（<c>StaleTime</c>）与先旧后新后台刷新（SWR）、前缀失效与取消、失败指数退避重试、
/// 窗口聚焦自动重取、轮询以及分页查询。
/// </summary>
public sealed class QueryClient : IDisposable
{
    readonly object _gate = new();
    readonly Dictionary<QueryKey, QueryCacheEntry> _entries = new();
    readonly List<IQueryPollingParticipant> _pollers = new();
    readonly UIClock _clock;
    readonly IDispatcher? _dispatcher;
    bool _isWindowFocused = true;
    bool _isAppActive = true;
    bool _disposed;

    public QueryClient(UIClock? clock = null, IDispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        _clock = clock ?? (_dispatcher is not null ? UIClock.CreateSystem(_dispatcher) : new FallbackUIClock());
    }

    /// <summary>默认新鲜期；默认 <see cref="TimeSpan.Zero"/>（每次挂载/聚焦均视为过期并后台刷新）。</summary>
    public TimeSpan DefaultStaleTime { get; set; } = TimeSpan.Zero;

    /// <summary>默认失败重试次数；默认 0（显式配置或按单次查询开启）。</summary>
    public int DefaultRetryCount { get; set; }

    /// <summary>默认指数退避公式（第 0 次重试 1s，随后 2s、4s... 封顶 30s）。</summary>
    public Func<int, Exception, TimeSpan> DefaultRetryDelay { get; set; } = DefaultExponentialBackoff;

    /// <summary>默认是否在窗口重新获得焦点时重取过期查询；默认 true。</summary>
    public bool DefaultRefetchOnWindowFocus { get; set; } = true;

    internal UIClock Clock => _clock;
    internal IDispatcher? Dispatcher => _dispatcher;

    /// <summary>当前窗口是否处于聚焦态。</summary>
    public bool IsWindowFocused
    {
        get { lock (_gate) return _isWindowFocused; }
    }

    /// <summary>当前应用是否处于前台活跃态。</summary>
    public bool IsAppActive
    {
        get { lock (_gate) return _isAppActive; }
    }

    /// <summary>当前缓存条目数。</summary>
    public int EntryCount
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>指数退避默认计算：min(1000 * 2^attempt, 30000) ms。</summary>
    public static TimeSpan DefaultExponentialBackoff(int attempt, Exception _)
    {
        int clamped = Math.Clamp(attempt, 0, 10);
        double ms = Math.Min(1000.0 * (1 << clamped), 30_000.0);
        return TimeSpan.FromMilliseconds(ms);
    }

    /// <summary>
    /// 将客户端绑定到 <see cref="UIHost"/> 的窗口激活与应用生命周期事件：
    /// 后台自动暂停轮询，回到前台/重新获得焦点时自动重取活跃且已过期的查询。释放返回值以解绑。
    /// </summary>
    public IDisposable Attach(UIHost host)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        void OnActivated(bool activated) => SetWindowFocused(activated);
        void OnLifecycle(AppLifecycle state) => SetAppActive(state is AppLifecycle.Active or AppLifecycle.Foreground);
        host.WindowActivated += OnActivated;
        host.LifecycleChanged += OnLifecycle;
        return new ActionDisposable(() =>
        {
            host.WindowActivated -= OnActivated;
            host.LifecycleChanged -= OnLifecycle;
        });
    }

    /// <summary>通知窗口焦点状态变化：重新获得焦点时自动重取活跃且已过期的查询，并恢复/暂停轮询。</summary>
    public void SetWindowFocused(bool focused)
    {
        bool regained;
        lock (_gate)
        {
            if (_disposed || _isWindowFocused == focused) return;
            regained = !_isWindowFocused && focused;
            _isWindowFocused = focused;
        }
        NotifyPollersVisibilityChanged();
        if (regained && IsAppActive) RefetchStaleOnFocus();
    }

    /// <summary>通知应用前后台状态变化：切入后台暂停轮询，回到前台恢复轮询并重取过期查询。</summary>
    public void SetAppActive(bool active)
    {
        bool resumed;
        lock (_gate)
        {
            if (_disposed || _isAppActive == active) return;
            resumed = !_isAppActive && active;
            _isAppActive = active;
        }
        NotifyPollersVisibilityChanged();
        if (resumed && IsWindowFocused) RefetchStaleOnFocus();
    }

    /// <summary>订阅一个固定键的异步查询；同键并发请求自动去重，多个观察者共享缓存。</summary>
    public Query<T> UseQuery<T>(
        QueryKey key,
        Func<CancellationToken, Task<T>> fetcher,
        QueryOptions<T>? options = null)
    {
        if (fetcher is null) throw new ArgumentNullException(nameof(fetcher));
        ThrowIfDisposed();
        return new Query<T>(this, key, fetcher, options);
    }

    /// <summary>
    /// 订阅一个由响应式键函数驱动的异步查询：<paramref name="keySelector"/> 中读取的 <see cref="State{T}"/> / <see cref="Computed{T}"/>
    /// 变化时自动切换观察的缓存条目（返回 null 键时暂停拉取）。
    /// </summary>
    public Query<T> UseQuery<T>(
        Func<QueryKey?> keySelector,
        Func<QueryKey, CancellationToken, Task<T>> fetcher,
        QueryOptions<T>? options = null)
    {
        if (keySelector is null) throw new ArgumentNullException(nameof(keySelector));
        if (fetcher is null) throw new ArgumentNullException(nameof(fetcher));
        ThrowIfDisposed();
        return new Query<T>(this, keySelector, fetcher, options);
    }

    /// <summary>订阅一个支持游标/偏移分页的无限查询。</summary>
    public InfiniteQuery<TPage, TPageParam> UseInfiniteQuery<TPage, TPageParam>(
        QueryKey key,
        TPageParam initialPageParam,
        Func<TPageParam, CancellationToken, Task<TPage>> fetcher,
        Func<TPage, IReadOnlyList<TPage>, TPageParam?> getNextPageParam,
        InfiniteQueryOptions<TPage, TPageParam>? options = null)
    {
        if (fetcher is null) throw new ArgumentNullException(nameof(fetcher));
        if (getNextPageParam is null) throw new ArgumentNullException(nameof(getNextPageParam));
        ThrowIfDisposed();
        return new InfiniteQuery<TPage, TPageParam>(this, key, initialPageParam, fetcher, getNextPageParam, options);
    }

    /// <summary>创建与本客户端绑定的变更原语（支持乐观更新快照、失败回滚与自动取消/失效相关查询）。</summary>
    public Mutation<TInput, TResult, TContext> UseMutation<TInput, TResult, TContext>(
        Func<TInput, CancellationToken, Task<TResult>> mutationFn,
        MutationOptions<TInput, TResult, TContext>? options = null)
    {
        if (mutationFn is null) throw new ArgumentNullException(nameof(mutationFn));
        ThrowIfDisposed();
        var bound = options is null
            ? new MutationOptions<TInput, TResult, TContext> { QueryClient = this }
            : options.QueryClient is not null
                ? options
                : new MutationOptions<TInput, TResult, TContext>
                {
                    QueryClient = this,
                    CancelQueryKeys = options.CancelQueryKeys,
                    InvalidateQueryKeys = options.InvalidateQueryKeys,
                    OnMutate = options.OnMutate,
                    OnSuccess = options.OnSuccess,
                    OnError = options.OnError,
                    OnSettled = options.OnSettled,
                };
        return new Mutation<TInput, TResult, TContext>(mutationFn, bound, _dispatcher);
    }

    /// <summary>创建无需回滚上下文的简化变更原语。</summary>
    public Mutation<TInput, TResult> UseMutation<TInput, TResult>(
        Func<TInput, CancellationToken, Task<TResult>> mutationFn,
        MutationOptions<TInput, TResult, object?>? options = null)
    {
        if (mutationFn is null) throw new ArgumentNullException(nameof(mutationFn));
        ThrowIfDisposed();
        var bound = options is null
            ? new MutationOptions<TInput, TResult, object?> { QueryClient = this }
            : options.QueryClient is not null
                ? options
                : new MutationOptions<TInput, TResult, object?>
                {
                    QueryClient = this,
                    CancelQueryKeys = options.CancelQueryKeys,
                    InvalidateQueryKeys = options.InvalidateQueryKeys,
                    OnMutate = options.OnMutate,
                    OnSuccess = options.OnSuccess,
                    OnError = options.OnError,
                    OnSettled = options.OnSettled,
                };
        return new Mutation<TInput, TResult>(mutationFn, bound, _dispatcher);
    }

    /// <summary>命令式拉取并写入缓存：新鲜期内直接返回缓存值，过期或无数据时发起去重请求。</summary>
    public Task<T> FetchQueryAsync<T>(
        QueryKey key,
        Func<CancellationToken, Task<T>> fetcher,
        QueryOptions<T>? options = null,
        CancellationToken cancellationToken = default)
    {
        if (fetcher is null) throw new ArgumentNullException(nameof(fetcher));
        ThrowIfDisposed();
        var entry = GetOrCreateEntry<T>(key, options);
        var staleTime = options?.StaleTime ?? DefaultStaleTime;
        if (entry.TryGetFreshData(staleTime, out var fresh))
            return Task.FromResult(fresh!);
        return entry.FetchAsync(fetcher, ResolveRetryPolicy(options), staleTime, cancellationToken);
    }

    /// <summary>预取查询（静默吞掉异常，只把结果/错误写入缓存）。</summary>
    public async Task PrefetchQueryAsync<T>(
        QueryKey key,
        Func<CancellationToken, Task<T>> fetcher,
        QueryOptions<T>? options = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await FetchQueryAsync(key, fetcher, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 预取失败已记录在缓存条目中
        }
    }

    /// <summary>读取指定键的当前缓存数据；不存在或尚未成功加载时返回 false。</summary>
    public bool TryGetQueryData<T>(QueryKey key, out T? data)
    {
        QueryCacheEntry? entry;
        lock (_gate) _entries.TryGetValue(key, out entry);
        if (entry is QueryCacheEntry<T> typed && typed.TryGetData(out data))
            return true;
        data = default;
        return false;
    }

    /// <summary>读取指定键的当前缓存数据；不存在时返回 <c>default</c>。</summary>
    public T? GetQueryData<T>(QueryKey key) => TryGetQueryData<T>(key, out var data) ? data : default;

    /// <summary>直接写入指定键的缓存数据（用于乐观更新或服务端推送），立即通知所有活跃观察者。</summary>
    public void SetQueryData<T>(QueryKey key, T data)
    {
        ThrowIfDisposed();
        var entry = GetOrCreateEntry<T>(key, options: null);
        entry.SetData(data);
    }

    /// <summary>基于当前缓存值更新指定键的数据。</summary>
    public void SetQueryData<T>(QueryKey key, Func<T?, T> updater)
    {
        if (updater is null) throw new ArgumentNullException(nameof(updater));
        ThrowIfDisposed();
        var entry = GetOrCreateEntry<T>(key, options: null);
        entry.UpdateData(updater);
    }

    /// <summary>
    /// 使匹配 <paramref name="queryKey"/>（默认前缀匹配，<paramref name="exact"/> 为 true 时精确匹配）的缓存条目失效；
    /// 存在活跃观察者的条目会立即在后台重取（先展示旧数据，完成后无缝替换）。
    /// </summary>
    public Task InvalidateQueries(QueryKey queryKey, bool exact = false, bool refetchActive = true)
    {
        var matched = CollectMatchingEntries(queryKey, exact);
        List<Task>? refetches = null;
        for (int i = 0; i < matched.Count; i++)
        {
            var task = matched[i].Invalidate(refetchActive);
            if (task is not null && !task.IsCompleted)
                (refetches ??= new List<Task>()).Add(task);
        }
        return refetches is null ? Task.CompletedTask : Task.WhenAll(refetches);
    }

    /// <summary>取消匹配 <paramref name="queryKey"/> 的全部进行中请求（乐观写入前调用，防止迟到响应覆盖乐观值）。</summary>
    public void CancelQueries(QueryKey queryKey, bool exact = false)
    {
        var matched = CollectMatchingEntries(queryKey, exact);
        for (int i = 0; i < matched.Count; i++)
            matched[i].CancelInFlight();
    }

    /// <summary>取消并从缓存移除匹配 <paramref name="queryKey"/> 的条目。</summary>
    public void RemoveQueries(QueryKey queryKey, bool exact = false)
    {
        List<QueryCacheEntry> removed = new();
        lock (_gate)
        {
            List<QueryKey>? keys = null;
            foreach (var kv in _entries)
            {
                bool match = exact ? kv.Key == queryKey : kv.Key.StartsWith(queryKey);
                if (!match) continue;
                (keys ??= new List<QueryKey>()).Add(kv.Key);
                removed.Add(kv.Value);
            }
            if (keys is not null)
            {
                for (int i = 0; i < keys.Count; i++) _entries.Remove(keys[i]);
            }
        }
        for (int i = 0; i < removed.Count; i++) removed[i].Dispose();
    }

    /// <summary>清空全部缓存并取消所有进行中请求。</summary>
    public void Clear()
    {
        List<QueryCacheEntry> all;
        lock (_gate)
        {
            all = new List<QueryCacheEntry>(_entries.Values);
            _entries.Clear();
        }
        for (int i = 0; i < all.Count; i++) all[i].Dispose();
    }

    public void Dispose()
    {
        List<QueryCacheEntry> all;
        List<IQueryPollingParticipant> pollers;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            all = new List<QueryCacheEntry>(_entries.Values);
            _entries.Clear();
            pollers = new List<IQueryPollingParticipant>(_pollers);
            _pollers.Clear();
        }
        for (int i = 0; i < pollers.Count; i++) pollers[i].OnClientDisposed();
        for (int i = 0; i < all.Count; i++) all[i].Dispose();
    }

    internal QueryCacheEntry<T> GetOrCreateEntry<T>(QueryKey key, QueryOptions<T>? options)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                if (existing is QueryCacheEntry<T> typed) return typed;
                throw new InvalidOperationException(
                    $"查询键 {key} 已绑定到类型 {existing.ValueType.Name}，不能再以类型 {typeof(T).Name} 读取。");
            }
            var created = new QueryCacheEntry<T>(this, key, options);
            _entries[key] = created;
            return created;
        }
    }

    internal InfiniteQueryCacheEntry<TPage, TPageParam> GetOrCreateInfiniteEntry<TPage, TPageParam>(
        QueryKey key,
        TPageParam initialPageParam,
        Func<TPageParam, CancellationToken, Task<TPage>> fetcher,
        Func<TPage, IReadOnlyList<TPage>, TPageParam?> getNextPageParam,
        InfiniteQueryOptions<TPage, TPageParam>? options)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                if (existing is InfiniteQueryCacheEntry<TPage, TPageParam> typed) return typed;
                throw new InvalidOperationException(
                    $"查询键 {key} 已绑定到类型 {existing.ValueType.Name}，不能再以分页类型 InfiniteData<{typeof(TPage).Name}, {typeof(TPageParam).Name}> 读取。");
            }
            var created = new InfiniteQueryCacheEntry<TPage, TPageParam>(this, key, initialPageParam, fetcher, getNextPageParam, options);
            _entries[key] = created;
            return created;
        }
    }

    internal void RegisterPoller(IQueryPollingParticipant poller)
    {
        lock (_gate)
        {
            if (!_disposed && !_pollers.Contains(poller)) _pollers.Add(poller);
        }
    }

    internal void UnregisterPoller(IQueryPollingParticipant poller)
    {
        lock (_gate) _pollers.Remove(poller);
    }

    internal RetryPolicy ResolveRetryPolicy<T>(QueryOptions<T>? options) => new(
        options?.RetryCount ?? DefaultRetryCount,
        options?.RetryDelay ?? DefaultRetryDelay,
        options?.ShouldRetry);

    internal RetryPolicy ResolveRetryPolicy(int? retryCount, Func<int, Exception, TimeSpan>? retryDelay) => new(
        retryCount ?? DefaultRetryCount,
        retryDelay ?? DefaultRetryDelay,
        null);

    internal Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero) return Task.CompletedTask;
        if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
        var tcs = new TaskCompletionSource<bool>();
        var gate = new object();
        IDisposable? timer = null;
        CancellationTokenRegistration reg = default;
        bool finished = false;

        void ScheduleOnUi()
        {
            lock (gate)
            {
                if (finished || ct.IsCancellationRequested) return;
                timer = _clock.Schedule(delay, () =>
                {
                    CancellationTokenRegistration toDispose;
                    lock (gate)
                    {
                        if (finished) return;
                        finished = true;
                        timer = null;
                        toDispose = reg;
                        reg = default;
                    }
                    toDispose.Dispose();
                    tcs.TrySetResult(true);
                });
            }
        }

        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                IDisposable? toDispose;
                lock (gate)
                {
                    if (finished) return;
                    finished = true;
                    toDispose = timer;
                    timer = null;
                }
                toDispose?.Dispose();
                tcs.TrySetCanceled(ct);
            });
        }

        PostToUi(ScheduleOnUi);
        return tcs.Task;
    }

    internal void PostToUi(Action action)
    {
        if (_dispatcher is { } d && !d.CheckAccess())
        {
            d.Post(action);
            return;
        }
        action();
    }

    List<QueryCacheEntry> CollectMatchingEntries(QueryKey queryKey, bool exact)
    {
        var matched = new List<QueryCacheEntry>();
        lock (_gate)
        {
            foreach (var kv in _entries)
            {
                if (exact ? kv.Key == queryKey : kv.Key.StartsWith(queryKey))
                    matched.Add(kv.Value);
            }
        }
        return matched;
    }

    void NotifyPollersVisibilityChanged()
    {
        IQueryPollingParticipant[] snapshot;
        lock (_gate) snapshot = _pollers.ToArray();
        for (int i = 0; i < snapshot.Length; i++) snapshot[i].OnVisibilityChanged();
    }

    void RefetchStaleOnFocus()
    {
        QueryCacheEntry[] snapshot;
        lock (_gate) snapshot = new List<QueryCacheEntry>(_entries.Values).ToArray();
        for (int i = 0; i < snapshot.Length; i++) snapshot[i].RefetchIfStaleOnFocus();
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(QueryClient));
    }

    sealed class ActionDisposable : IDisposable
    {
        Action? _dispose;
        public ActionDisposable(Action dispose) => _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    /// <summary>无调度器（无头/纯逻辑环境）使用的单调时钟与线程池定时器。</summary>
    sealed class FallbackUIClock : UIClock
    {
        readonly Stopwatch _watch = Stopwatch.StartNew();
        public override TimeSpan Now => _watch.Elapsed;

        public override IDisposable Schedule(TimeSpan delay, Action callback)
        {
            if (callback is null) throw new ArgumentNullException(nameof(callback));
            return new Pending(delay, callback);
        }

        sealed class Pending : IDisposable
        {
            readonly Action _callback;
            Timer? _timer;
            int _state;

            public Pending(TimeSpan delay, Action callback)
            {
                _callback = callback;
                long ms = (long)Math.Ceiling(Math.Max(0, Math.Min(delay.TotalMilliseconds, int.MaxValue - 1)));
                _timer = new Timer(Fire, null, ms, Timeout.Infinite);
            }

            void Fire(object? _)
            {
                if (Interlocked.CompareExchange(ref _state, 1, 0) != 0) return;
                Interlocked.Exchange(ref _timer, null)?.Dispose();
                _callback();
            }

            public void Dispose()
            {
                if (Interlocked.CompareExchange(ref _state, 2, 0) != 0) return;
                Interlocked.Exchange(ref _timer, null)?.Dispose();
            }
        }
    }
}

internal readonly struct RetryPolicy
{
    public RetryPolicy(int retryCount, Func<int, Exception, TimeSpan> retryDelay, Func<int, Exception, bool>? shouldRetry)
    {
        RetryCount = Math.Max(0, retryCount);
        RetryDelay = retryDelay;
        ShouldRetry = shouldRetry;
    }

    public int RetryCount { get; }
    public Func<int, Exception, TimeSpan> RetryDelay { get; }
    public Func<int, Exception, bool>? ShouldRetry { get; }

    public bool CanRetry(int attempt, Exception error) =>
        attempt < RetryCount && (ShouldRetry is null || ShouldRetry(attempt, error));
}

internal interface IQueryPollingParticipant
{
    void OnVisibilityChanged();
    void OnClientDisposed();
}

internal abstract class QueryCacheEntry : IDisposable
{
    public abstract Type ValueType { get; }
    public abstract Task? Invalidate(bool refetchActive);
    public abstract void CancelInFlight();
    public abstract void RefetchIfStaleOnFocus();
    public abstract void Dispose();
}
