using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.UI;

/// <summary>无限/游标分页查询的不可变页集合快照。</summary>
public sealed class InfiniteData<TPage, TPageParam>
{
    public InfiniteData(IReadOnlyList<TPage> pages, IReadOnlyList<TPageParam> pageParams)
    {
        Pages = pages ?? throw new ArgumentNullException(nameof(pages));
        PageParams = pageParams ?? throw new ArgumentNullException(nameof(pageParams));
    }

    /// <summary>已加载的所有分页结果（按页序排列）。</summary>
    public IReadOnlyList<TPage> Pages { get; }

    /// <summary>与 <see cref="Pages"/> 一一对应的分页游标/偏移参数。</summary>
    public IReadOnlyList<TPageParam> PageParams { get; }
}

/// <summary>无限/游标分页查询的配置项。</summary>
public sealed class InfiniteQueryOptions<TPage, TPageParam>
{
    /// <summary>可选：从首页推算上一页参数（返回 null 表示没有上一页）。</summary>
    public Func<TPage, IReadOnlyList<TPage>, TPageParam?>? GetPreviousPageParam { get; init; }

    /// <summary>新鲜期；null 时沿用 <see cref="QueryClient.DefaultStaleTime"/>。</summary>
    public TimeSpan? StaleTime { get; init; }

    /// <summary>失败重试次数；null 时沿用 <see cref="QueryClient.DefaultRetryCount"/>。</summary>
    public int? RetryCount { get; init; }

    /// <summary>重试退避延迟；null 时沿用 <see cref="QueryClient.DefaultRetryDelay"/>。</summary>
    public Func<int, Exception, TimeSpan>? RetryDelay { get; init; }

    /// <summary>轮询重取间隔。</summary>
    public TimeSpan? RefetchInterval { get; init; }

    /// <summary>后台是否继续轮询；默认 false。</summary>
    public bool RefetchIntervalInBackground { get; init; }

    /// <summary>窗口重新聚焦时若已过期是否自动重取；null 时沿用 <see cref="QueryClient.DefaultRefetchOnWindowFocus"/>。</summary>
    public bool? RefetchOnWindowFocus { get; init; }

    /// <summary>是否启用自动首次加载；默认 true。</summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>分页查询的不可变响应式快照。</summary>
public readonly struct InfiniteQuerySnapshot<TPage, TPageParam> : IEquatable<InfiniteQuerySnapshot<TPage, TPageParam>>
{
    public InfiniteQuerySnapshot(
        QueryStatus status,
        InfiniteData<TPage, TPageParam>? data = null,
        Exception? error = null,
        bool isFetching = false,
        bool isFetchingNextPage = false,
        bool isFetchingPreviousPage = false,
        bool hasNextPage = false,
        bool hasPreviousPage = false,
        bool isStale = true,
        TimeSpan? dataUpdatedAt = null)
    {
        Status = status;
        Data = data;
        Error = error;
        IsFetching = isFetching;
        IsFetchingNextPage = isFetchingNextPage;
        IsFetchingPreviousPage = isFetchingPreviousPage;
        HasNextPage = hasNextPage;
        HasPreviousPage = hasPreviousPage;
        IsStale = isStale;
        DataUpdatedAt = dataUpdatedAt;
    }

    public QueryStatus Status { get; }
    public InfiniteData<TPage, TPageParam>? Data { get; }
    public Exception? Error { get; }
    public bool IsFetching { get; }
    public bool IsFetchingNextPage { get; }
    public bool IsFetchingPreviousPage { get; }
    public bool HasNextPage { get; }
    public bool HasPreviousPage { get; }
    public bool IsStale { get; }
    public TimeSpan? DataUpdatedAt { get; }

    public bool HasData => Data is not null;
    public bool IsPending => Status == QueryStatus.Pending && Data is null;
    public bool IsSuccess => Status == QueryStatus.Success;
    public bool IsError => Status == QueryStatus.Error;

    internal InfiniteQuerySnapshot<TPage, TPageParam> WithStale(bool isStale) =>
        new(Status, Data, Error, IsFetching, IsFetchingNextPage, IsFetchingPreviousPage, HasNextPage, HasPreviousPage, isStale, DataUpdatedAt);

    internal InfiniteQuerySnapshot<TPage, TPageParam> WithFetching(bool isFetching, bool next = false, bool prev = false) =>
        new(Status, Data, Error, isFetching, next, prev, HasNextPage, HasPreviousPage, IsStale, DataUpdatedAt);

    public bool Equals(InfiniteQuerySnapshot<TPage, TPageParam> other) =>
        Status == other.Status
        && ReferenceEquals(Data, other.Data)
        && ReferenceEquals(Error, other.Error)
        && IsFetching == other.IsFetching
        && IsFetchingNextPage == other.IsFetchingNextPage
        && IsFetchingPreviousPage == other.IsFetchingPreviousPage
        && HasNextPage == other.HasNextPage
        && HasPreviousPage == other.HasPreviousPage
        && IsStale == other.IsStale
        && DataUpdatedAt == other.DataUpdatedAt;

    public override bool Equals(object? obj) => obj is InfiniteQuerySnapshot<TPage, TPageParam> o && Equals(o);
    public override int GetHashCode() => HashCode.Combine((int)Status, Data, IsFetching, IsFetchingNextPage, HasNextPage, IsStale);
    public static bool operator ==(InfiniteQuerySnapshot<TPage, TPageParam> a, InfiniteQuerySnapshot<TPage, TPageParam> b) => a.Equals(b);
    public static bool operator !=(InfiniteQuerySnapshot<TPage, TPageParam> a, InfiniteQuerySnapshot<TPage, TPageParam> b) => !a.Equals(b);
}

internal sealed class InfiniteQueryCacheEntry<TPage, TPageParam> : QueryCacheEntry
{
    readonly QueryClient _client;
    readonly QueryKey _key;
    readonly TPageParam _initialPageParam;
    readonly Func<TPageParam, CancellationToken, Task<TPage>> _fetcher;
    readonly Func<TPage, IReadOnlyList<TPage>, TPageParam?> _getNextPageParam;
    readonly Func<TPage, IReadOnlyList<TPage>, TPageParam?>? _getPreviousPageParam;
    readonly TimeSpan _staleTime;
    readonly RetryPolicy _retryPolicy;
    readonly bool _refetchOnWindowFocus;
    readonly State<InfiniteQuerySnapshot<TPage, TPageParam>> _state;
    readonly object _gate = new();
    int _observerCount;
    bool _invalidated;
    int _generation;
    CancellationTokenSource? _inFlightCts;
    Task? _inFlightTask;
    bool _disposed;

    public InfiniteQueryCacheEntry(
        QueryClient client,
        QueryKey key,
        TPageParam initialPageParam,
        Func<TPageParam, CancellationToken, Task<TPage>> fetcher,
        Func<TPage, IReadOnlyList<TPage>, TPageParam?> getNextPageParam,
        InfiniteQueryOptions<TPage, TPageParam>? options)
    {
        _client = client;
        _key = key;
        _initialPageParam = initialPageParam;
        _fetcher = fetcher;
        _getNextPageParam = getNextPageParam;
        _getPreviousPageParam = options?.GetPreviousPageParam;
        _staleTime = options?.StaleTime ?? client.DefaultStaleTime;
        _retryPolicy = client.ResolveRetryPolicy(options?.RetryCount, options?.RetryDelay);
        _refetchOnWindowFocus = options?.RefetchOnWindowFocus ?? client.DefaultRefetchOnWindowFocus;
        _state = new State<InfiniteQuerySnapshot<TPage, TPageParam>>(
            new InfiniteQuerySnapshot<TPage, TPageParam>(QueryStatus.Pending),
            client.Dispatcher,
            pinDispatcher: true);
    }

    public override Type ValueType => typeof(InfiniteData<TPage, TPageParam>);
    public QueryKey Key => _key;
    public State<InfiniteQuerySnapshot<TPage, TPageParam>> State => _state;

    public void AddObserver(bool enabled)
    {
        bool shouldFetch = false;
        lock (_gate)
        {
            if (_disposed) return;
            _observerCount++;
            var snap = _state.Peek();
            if (enabled && (snap.Data is null || IsStaleLocked(snap)))
                shouldFetch = true;
        }
        if (shouldFetch) _ = RefetchAllPagesAsync(CancellationToken.None);
    }

    public void RemoveObserver()
    {
        lock (_gate)
        {
            if (_observerCount > 0) _observerCount--;
        }
    }

    public Task FetchNextPageAsync(CancellationToken ct)
    {
        TPageParam nextParam;
        InfiniteData<TPage, TPageParam> existing;
        int generation;
        CancellationTokenSource cts;
        TaskCompletionSource<bool> tcs;

        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            if (_inFlightTask is not null && !_inFlightTask.IsCompleted)
                return _inFlightTask;
            var snap = _state.Peek();
            if (snap.Data is null || snap.Data.Pages.Count == 0)
                return RefetchAllPagesAsync(ct);

            var pages = snap.Data.Pages;
            var candidate = _getNextPageParam(pages[pages.Count - 1], pages);
            if (!HasCursor(candidate)) return Task.CompletedTask;

            existing = snap.Data;
            nextParam = candidate!;
            generation = ++_generation;
            cts = new CancellationTokenSource();
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _inFlightCts = cts;
            _inFlightTask = tcs.Task;
        }
        _ = RunFetchPageAsync(generation, cts, tcs, existing, nextParam, append: true);
        return tcs.Task;
    }

    public Task FetchPreviousPageAsync(CancellationToken ct)
    {
        TPageParam prevParam;
        InfiniteData<TPage, TPageParam> existing;
        int generation;
        CancellationTokenSource cts;
        TaskCompletionSource<bool> tcs;

        lock (_gate)
        {
            if (_disposed || _getPreviousPageParam is null) return Task.CompletedTask;
            if (_inFlightTask is not null && !_inFlightTask.IsCompleted)
                return _inFlightTask;
            var snap = _state.Peek();
            if (snap.Data is null || snap.Data.Pages.Count == 0)
                return RefetchAllPagesAsync(ct);

            var pages = snap.Data.Pages;
            var candidate = _getPreviousPageParam(pages[0], pages);
            if (!HasCursor(candidate)) return Task.CompletedTask;

            existing = snap.Data;
            prevParam = candidate!;
            generation = ++_generation;
            cts = new CancellationTokenSource();
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _inFlightCts = cts;
            _inFlightTask = tcs.Task;
        }
        _ = RunFetchPageAsync(generation, cts, tcs, existing, prevParam, append: false);
        return tcs.Task;
    }

    public Task RefetchAllPagesAsync(CancellationToken ct)
    {
        int generation;
        CancellationTokenSource cts;
        TaskCompletionSource<bool> tcs;
        int pageCount;

        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            if (_inFlightTask is not null && !_inFlightTask.IsCompleted)
                return _inFlightTask;
            var snap = _state.Peek();
            pageCount = snap.Data is { Pages.Count: > 0 } d ? d.Pages.Count : 1;
            generation = ++_generation;
            cts = new CancellationTokenSource();
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _inFlightCts = cts;
            _inFlightTask = tcs.Task;
        }
        _ = RunRefetchAllAsync(generation, cts, tcs, pageCount);
        return tcs.Task;
    }

    public override Task? Invalidate(bool refetchActive)
    {
        bool active;
        lock (_gate)
        {
            if (_disposed) return null;
            _invalidated = true;
            active = _observerCount > 0;
        }
        _client.PostToUi(() =>
        {
            Reactive.Untrack(() =>
            {
                _state.Update(static s => s.IsStale ? s : s.WithStale(true));
                return 0;
            });
        });
        if (refetchActive && active)
        {
            CancelInFlight();
            return RefetchAllPagesAsync(CancellationToken.None);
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
        bool shouldRefetch;
        lock (_gate)
        {
            if (_disposed || _observerCount == 0 || !_refetchOnWindowFocus) return;
            shouldRefetch = IsStaleLocked(_state.Peek());
        }
        if (shouldRefetch) _ = RefetchAllPagesAsync(CancellationToken.None);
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
            _observerCount = 0;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    async Task RunRefetchAllAsync(int generation, CancellationTokenSource cts, TaskCompletionSource<bool> tcs, int targetPages)
    {
        SetFetching(generation, isFetching: true, next: false, prev: false);
        try
        {
            var pages = new List<TPage>(targetPages);
            var pageParams = new List<TPageParam>(targetPages);
            var currentParam = _initialPageParam;

            for (int i = 0; i < targetPages; i++)
            {
                var page = await FetchPageWithRetryAsync(currentParam, cts.Token).ConfigureAwait(false);
                pages.Add(page);
                pageParams.Add(currentParam);
                if (i + 1 < targetPages)
                {
                    var next = _getNextPageParam(page, pages);
                    if (!HasCursor(next)) break;
                    currentParam = next!;
                }
            }

            ApplyData(generation, new InfiniteData<TPage, TPageParam>(pages, pageParams));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SetFetching(generation, isFetching: false, next: false, prev: false);
        }
        catch (Exception ex)
        {
            ApplyError(generation, ex);
        }
        finally
        {
            ReleaseInFlight(generation, cts);
            tcs.TrySetResult(true);
        }
    }

    async Task RunFetchPageAsync(
        int generation,
        CancellationTokenSource cts,
        TaskCompletionSource<bool> tcs,
        InfiniteData<TPage, TPageParam> existing,
        TPageParam param,
        bool append)
    {
        SetFetching(generation, isFetching: true, next: append, prev: !append);
        try
        {
            var page = await FetchPageWithRetryAsync(param, cts.Token).ConfigureAwait(false);
            var pages = new List<TPage>(existing.Pages.Count + 1);
            var pageParams = new List<TPageParam>(existing.PageParams.Count + 1);
            if (append)
            {
                pages.AddRange(existing.Pages);
                pageParams.AddRange(existing.PageParams);
                pages.Add(page);
                pageParams.Add(param);
            }
            else
            {
                pages.Add(page);
                pageParams.Add(param);
                pages.AddRange(existing.Pages);
                pageParams.AddRange(existing.PageParams);
            }
            ApplyData(generation, new InfiniteData<TPage, TPageParam>(pages, pageParams));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SetFetching(generation, isFetching: false, next: false, prev: false);
        }
        catch (Exception ex)
        {
            ApplyError(generation, ex);
        }
        finally
        {
            ReleaseInFlight(generation, cts);
            tcs.TrySetResult(true);
        }
    }

    async Task<TPage> FetchPageWithRetryAsync(TPageParam param, CancellationToken ct)
    {
        int attempt = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var task = _fetcher(param, ct)
                    ?? throw new InvalidOperationException("InfiniteQuery 的 fetcher 返回了 null。");
                return await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (_retryPolicy.CanRetry(attempt, ex))
            {
                var delay = _retryPolicy.RetryDelay(attempt, ex);
                attempt++;
                await _client.DelayAsync(delay, ct).ConfigureAwait(false);
            }
        }
    }

    void SetFetching(int generation, bool isFetching, bool next, bool prev)
    {
        _client.PostToUi(() =>
        {
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
            }
            Reactive.Untrack(() =>
            {
                _state.Update(s => s.WithFetching(isFetching, next, prev));
                return 0;
            });
        });
    }

    void ApplyData(int generation, InfiniteData<TPage, TPageParam> data)
    {
        bool hasNext = data.Pages.Count > 0 && HasCursor(_getNextPageParam(data.Pages[data.Pages.Count - 1], data.Pages));
        bool hasPrev = data.Pages.Count > 0 && _getPreviousPageParam is not null && HasCursor(_getPreviousPageParam(data.Pages[0], data.Pages));
        _client.PostToUi(() =>
        {
            TimeSpan now;
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
                _invalidated = false;
                now = _client.Clock.Now;
            }
            bool isStale = _staleTime == TimeSpan.Zero;
            Reactive.Untrack(() =>
            {
                _state.Value = new InfiniteQuerySnapshot<TPage, TPageParam>(
                    QueryStatus.Success,
                    data,
                    error: null,
                    isFetching: false,
                    isFetchingNextPage: false,
                    isFetchingPreviousPage: false,
                    hasNextPage: hasNext,
                    hasPreviousPage: hasPrev,
                    isStale: isStale,
                    dataUpdatedAt: now);
                return 0;
            });
        });
    }

    void ApplyError(int generation, Exception error)
    {
        _client.PostToUi(() =>
        {
            lock (_gate)
            {
                if (_disposed || generation != _generation) return;
            }
            Reactive.Untrack(() =>
            {
                var prev = _state.Peek();
                // 失败保留已加载页，避免列表闪空
                _state.Value = new InfiniteQuerySnapshot<TPage, TPageParam>(
                    QueryStatus.Error,
                    prev.Data,
                    error: error,
                    isFetching: false,
                    isFetchingNextPage: false,
                    isFetchingPreviousPage: false,
                    hasNextPage: prev.HasNextPage,
                    hasPreviousPage: prev.HasPreviousPage,
                    isStale: true,
                    dataUpdatedAt: prev.DataUpdatedAt);
                return 0;
            });
        });
    }

    void ReleaseInFlight(int generation, CancellationTokenSource cts)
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

    bool IsStaleLocked(InfiniteQuerySnapshot<TPage, TPageParam> snap)
    {
        if (_invalidated || snap.Data is null || !snap.DataUpdatedAt.HasValue) return true;
        if (_staleTime == Timeout.InfiniteTimeSpan) return false;
        if (_staleTime <= TimeSpan.Zero) return true;
        return (_client.Clock.Now - snap.DataUpdatedAt.Value) >= _staleTime;
    }

    static bool HasCursor(TPageParam? cursor) => cursor is not null;
}

/// <summary>
/// 游标/偏移分页的一等响应式查询（暴露 <see cref="FetchNextPageAsync"/> / <see cref="HasNextPage"/> /
/// <see cref="IsFetchingNextPage"/> 以及可选的上一页加载）。
/// </summary>
public sealed class InfiniteQuery<TPage, TPageParam> : IQueryPollingParticipant, IDisposable
{
    readonly QueryClient _client;
    readonly InfiniteQueryCacheEntry<TPage, TPageParam> _entry;
    readonly TimeSpan? _refetchInterval;
    readonly bool _refetchIntervalInBackground;
    readonly bool _enabled;
    readonly object _gate = new();
    IDisposable? _pollTimer;
    bool _disposed;

    internal InfiniteQuery(
        QueryClient client,
        QueryKey key,
        TPageParam initialPageParam,
        Func<TPageParam, CancellationToken, Task<TPage>> fetcher,
        Func<TPage, IReadOnlyList<TPage>, TPageParam?> getNextPageParam,
        InfiniteQueryOptions<TPage, TPageParam>? options)
    {
        _client = client;
        _enabled = options?.Enabled ?? true;
        _refetchInterval = options?.RefetchInterval is { } ri && ri > TimeSpan.Zero ? ri : null;
        _refetchIntervalInBackground = options?.RefetchIntervalInBackground ?? false;
        _entry = client.GetOrCreateInfiniteEntry(key, initialPageParam, fetcher, getNextPageParam, options);
        _entry.AddObserver(_enabled);
        if (_refetchInterval.HasValue)
        {
            _client.RegisterPoller(this);
            SchedulePollIfAllowed();
        }
    }

    public QueryKey Key => _entry.Key;
    public InfiniteQuerySnapshot<TPage, TPageParam> Snapshot => _entry.State.Value;
    public QueryStatus Status => Snapshot.Status;
    public InfiniteData<TPage, TPageParam>? Data => Snapshot.Data;
    public IReadOnlyList<TPage> Pages => Snapshot.Data?.Pages ?? Array.Empty<TPage>();
    public IReadOnlyList<TPageParam> PageParams => Snapshot.Data?.PageParams ?? Array.Empty<TPageParam>();
    public Exception? Error => Snapshot.Error;
    public bool IsPending => Snapshot.IsPending;
    public bool IsSuccess => Snapshot.IsSuccess;
    public bool IsError => Snapshot.IsError;
    public bool IsFetching => Snapshot.IsFetching;
    public bool IsStale => Snapshot.IsStale;
    public bool HasNextPage => Snapshot.HasNextPage;
    public bool IsFetchingNextPage => Snapshot.IsFetchingNextPage;
    public bool HasPreviousPage => Snapshot.HasPreviousPage;
    public bool IsFetchingPreviousPage => Snapshot.IsFetchingPreviousPage;

    /// <summary>拉取下一页（若正在拉取或没有下一页则去重/无操作）。</summary>
    public Task FetchNextPageAsync(CancellationToken cancellationToken = default) =>
        _disposed ? Task.CompletedTask : _entry.FetchNextPageAsync(cancellationToken);

    /// <summary>拉取上一页（需要配置 <see cref="InfiniteQueryOptions{TPage, TPageParam}.GetPreviousPageParam"/>）。</summary>
    public Task FetchPreviousPageAsync(CancellationToken cancellationToken = default) =>
        _disposed ? Task.CompletedTask : _entry.FetchPreviousPageAsync(cancellationToken);

    /// <summary>按顺序重取当前已加载的全部页。</summary>
    public Task RefetchAsync(CancellationToken cancellationToken = default) =>
        _disposed ? Task.CompletedTask : _entry.RefetchAllPagesAsync(cancellationToken);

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
        _entry.RemoveObserver();
    }

    void SchedulePollIfAllowed()
    {
        if (!_refetchInterval.HasValue) return;
        lock (_gate)
        {
            if (_disposed) return;
            _pollTimer?.Dispose();
            _pollTimer = null;
            if (!_enabled || (!_refetchIntervalInBackground && (!_client.IsAppActive || !_client.IsWindowFocused)))
                return;
            _pollTimer = _client.Clock.Schedule(_refetchInterval.Value, OnPollTick);
        }
    }

    void OnPollTick()
    {
        lock (_gate)
        {
            _pollTimer = null;
            if (_disposed) return;
        }
        _ = _entry.RefetchAllPagesAsync(CancellationToken.None);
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
