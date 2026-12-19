using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.Threading;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// Issue #4：响应式异步派生（AsyncResource）、服务端状态查询（Query / QueryClient / InfiniteQuery）
/// 与变更/乐观更新（Mutation）的单元测试。
/// </summary>
public partial class QueryAndAsyncResourceTests : IDisposable
{
    readonly IDispatcher? _previousDispatcher;

    public QueryAndAsyncResourceTests()
    {
        _previousDispatcher = Reactive.CurrentThreadDispatcher;
        Reactive.CurrentThreadDispatcher = null;
    }

    public void Dispose() => Reactive.CurrentThreadDispatcher = _previousDispatcher;
    /// <summary>
    /// 让排进线程池的后续处理跑完。只让出几次在本机足够，但 CI 满负载时后续处理可能还没被调度；
    /// 等待某个结果时传入 <paramref name="until"/>，最多等 5 s（断言本身仍在调用处）。
    /// </summary>
    static async Task FlushAsync(Func<bool>? until = null)
    {
        for (int i = 0; i < 6; i++)
            await Task.Yield();
        if (until is null) return;
        var deadline = Environment.TickCount64 + 5000;
        while (!until() && Environment.TickCount64 < deadline)
            await Task.Delay(5);
    }

    // ------------------------------------------------------------ QueryKey

    [Fact]
    public void QueryKey_value_equality_and_prefix_matching()
    {
        var k1 = QueryKey.Of("todos", 1, "active");
        var k2 = new QueryKey("todos", 1, "active");
        var k3 = QueryKey.Of("todos", 2);
        var prefix = QueryKey.Of("todos");
        QueryKey implicitKey = "todos";

        Assert.Equal(k1, k2);
        Assert.Equal(k1.GetHashCode(), k2.GetHashCode());
        Assert.NotEqual(k1, k3);
        Assert.Equal(prefix, implicitKey);

        Assert.True(k1.StartsWith(prefix));
        Assert.True(k1.StartsWith(QueryKey.Of("todos", 1)));
        Assert.True(k1.StartsWith(k1));
        Assert.False(k1.StartsWith(QueryKey.Of("todos", 2)));
        Assert.False(prefix.StartsWith(k1));
        Assert.Equal(k1, QueryKey.Of("todos", 1).Append("active"));
    }

    // ------------------------------------------------------------ AsyncResource

    [Fact]
    public async Task AsyncResource_tracks_dependencies_cancels_previous_and_discards_stale()
    {
        var userId = new State<int>(1);
        var firstTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool firstCancelled = false;
        int calls = 0;

        using var resource = AsyncResource.From(
            () => userId.Value,
            (id, ct) =>
            {
                calls++;
                if (id == 1)
                {
                    ct.Register(() => firstCancelled = true);
                    return firstTcs.Task;
                }
                return secondTcs.Task;
            });

        Assert.True(resource.IsPending);
        Assert.False(resource.HasValue);
        Assert.Equal(1, calls);

        // 依赖变化：取消第 1 次任务并启动第 2 次任务
        userId.Value = 2;
        Assert.True(firstCancelled);
        Assert.Equal(2, calls);
        Assert.True(resource.IsPending);

        // 即使第 1 次任务忽略取消令牌晚到，结果也必须被丢弃
        firstTcs.SetResult("stale-user-1");
        await FlushAsync();
        Assert.True(resource.IsPending);

        // 第 2 次任务完成：进入 Ready
        secondTcs.SetResult("user-2");
        await resource.CurrentTask;
        Assert.True(resource.IsReady);
        Assert.True(resource.HasValue);
        Assert.Equal("user-2", resource.Value);
    }

    [Fact]
    public async Task AsyncResource_preserves_previous_value_on_error_and_stops_after_dispose()
    {
        var page = new State<int>(1);
        int calls = 0;

        var resource = new AsyncResource<string>(ct =>
        {
            int p = page.Value;
            calls++;
            if (p == 2) return Task.FromException<string>(new InvalidOperationException("boom"));
            return Task.FromResult("page-" + p);
        });

        await resource.CurrentTask;
        Assert.True(resource.IsReady);
        Assert.Equal("page-1", resource.Value);

        page.Value = 2;
        await resource.CurrentTask;
        Assert.True(resource.IsError);
        Assert.IsType<InvalidOperationException>(resource.Error);
        // 错误态保留上次成功数据，避免 UI 闪空
        Assert.True(resource.HasValue);
        Assert.Equal("page-1", resource.Value);

        resource.Dispose();
        page.Value = 3;
        Assert.Equal(2, calls);
    }

    sealed partial class AsyncView : Component
    {
        public readonly State<int> Id = new(1);
        AsyncResource<string>? _res;

        public AsyncResource<string> Resource => _res!;

        protected override void OnUnmount() => _res?.Dispose();

        protected override Node Build()
        {
            _res ??= AsyncResource.From(() => Id.Value, (id, _) => Task.FromResult("item-" + id));
            return _res.Status switch
            {
                AsyncResourceStatus.Pending => new Text("loading"),
                AsyncResourceStatus.Error => new Text("error:" + _res.Error!.Message),
                _ => new Text(_res.Value),
            };
        }
    }

    [Fact]
    public async Task AsyncResource_drives_component_rebuild_on_dependency_change()
    {
        var root = new UIRoot();
        var view = new AsyncView();
        root.Mount(view);
        await view.Resource.CurrentTask;
        root.RunUntilIdle();
        Assert.Equal("item-1", ((TextElement)root.RootElement.Children[0]).Content);

        view.Id.Value = 42;
        await view.Resource.CurrentTask;
        root.RunUntilIdle();
        Assert.Equal("item-42", ((TextElement)root.RootElement.Children[0]).Content);
    }

    // ------------------------------------------------------------ Query deduplication, StaleTime & SWR

    [Fact]
    public async Task Query_deduplicates_concurrent_requests_and_respects_stale_time_swr()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        var tcs1 = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs2 = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int fetchCount = 0;

        Func<CancellationToken, Task<string>> fetcher = _ =>
        {
            int n = ++fetchCount;
            return n == 1 ? tcs1.Task : tcs2.Task;
        };

        var options = new QueryOptions<string> { StaleTime = TimeSpan.FromSeconds(10) };

        // 两个观察者同时订阅同一个键：并发去重，只调用一次 fetcher
        using var q1 = client.UseQuery("profile", fetcher, options);
        using var q2 = client.UseQuery("profile", fetcher, options);
        Assert.Equal(1, fetchCount);
        Assert.True(q1.IsPending);
        Assert.True(q1.IsFetching);
        Assert.True(q2.IsFetching);

        tcs1.SetResult("Alice-v1");
        await FlushAsync(until: () => q1.IsSuccess && q2.IsSuccess);

        Assert.True(q1.IsSuccess);
        Assert.False(q1.IsFetching);
        Assert.False(q1.IsStale);
        Assert.Equal("Alice-v1", q1.Data);
        Assert.Equal("Alice-v1", q2.Data);

        // 新鲜期内再挂一个观察者：直接读缓存，不再请求
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(q1.IsStale);
        using (var q3 = client.UseQuery("profile", fetcher, options))
        {
            Assert.Equal("Alice-v1", q3.Data);
            Assert.Equal(1, fetchCount);
        }

        // 超过 StaleTime：IsStale 响应式翻转；新观察者触发 SWR（先旧后新）
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(q1.IsStale);

        using var q4 = client.UseQuery("profile", fetcher, options);
        Assert.Equal(2, fetchCount);
        Assert.Equal("Alice-v1", q4.Data);      // 先展示旧数据
        Assert.True(q4.HasData);
        Assert.True(q4.IsFetching);             // 后台正在刷新

        tcs2.SetResult("Alice-v2");
        await FlushAsync(until: () => q1.Data == "Alice-v2" && q4.Data == "Alice-v2" && !q4.IsFetching);
        Assert.Equal("Alice-v2", q1.Data);
        Assert.Equal("Alice-v2", q4.Data);
        Assert.False(q4.IsFetching);
        Assert.False(q4.IsStale);
    }

    // ------------------------------------------------------------ Invalidate prefix & Dynamic key

    [Fact]
    public async Task InvalidateQueries_matches_prefix_and_refetches_only_active_observers()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        int listCalls = 0, detailCalls = 0, otherCalls = 0;

        var opts = new QueryOptions<string> { StaleTime = TimeSpan.FromMinutes(5) };

        using var activeList = client.UseQuery(QueryKey.Of("todos", "list"), _ => Task.FromResult("list-" + (++listCalls)), opts);
        var inactiveDetail = client.UseQuery(QueryKey.Of("todos", 1), _ => Task.FromResult("item-" + (++detailCalls)), opts);
        using var other = client.UseQuery(QueryKey.Of("users", 1), _ => Task.FromResult("user-" + (++otherCalls)), opts);

        await FlushAsync(until: () => activeList.Data == "list-1" && inactiveDetail.Data == "item-1" && other.Data == "user-1");
        Assert.Equal("list-1", activeList.Data);
        Assert.Equal("item-1", inactiveDetail.Data);
        Assert.Equal("user-1", other.Data);

        // 卸载 inactiveDetail 观察者，使其无活跃观察者
        inactiveDetail.Dispose();

        // 按前缀 "todos" 批量失效
        await client.InvalidateQueries(QueryKey.Of("todos"));
        await FlushAsync(until: () => activeList.Data == "list-2");

        // 有活跃观察者的 ["todos", "list"] 自动后台重取
        Assert.Equal(2, listCalls);
        Assert.Equal("list-2", activeList.Data);
        // 无活跃观察者的 ["todos", 1] 不触发后台重取（但已被标为过期）
        Assert.Equal(1, detailCalls);
        // 不匹配的 ["users", 1] 不受影响
        Assert.Equal(1, otherCalls);
        Assert.False(other.IsStale);
    }

    [Fact]
    public async Task Query_with_reactive_key_selector_switches_entries_and_reuses_cache()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        var selectedId = new State<int>(1);
        int calls = 0;

        using var q = client.UseQuery(
            () => QueryKey.Of("user", selectedId.Value),
            (key, _) =>
            {
                calls++;
                return Task.FromResult("U-" + key.Segments[1]);
            },
            new QueryOptions<string> { StaleTime = TimeSpan.FromMinutes(5) });

        await FlushAsync(until: () => q.Data == "U-1");
        Assert.Equal("U-1", q.Data);
        Assert.Equal(1, calls);

        selectedId.Value = 2;
        await FlushAsync(until: () => q.Data == "U-2");
        Assert.Equal("U-2", q.Data);
        Assert.Equal(2, calls);

        // 切回 1：命中新鲜缓存，不再发起请求
        selectedId.Value = 1;
        await FlushAsync();
        Assert.Equal("U-1", q.Data);
        Assert.Equal(2, calls);
    }

    // ------------------------------------------------------------ Retry backoff & keep previous data on error

    [Fact]
    public async Task Query_retries_with_backoff_and_keeps_previous_data_on_error()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        int attempts = 0;
        bool shouldFail = false;

        using var q = client.UseQuery(
            "stats",
            _ =>
            {
                attempts++;
                if (shouldFail) return Task.FromException<string>(new InvalidOperationException("net-" + attempts));
                return Task.FromResult("ok-" + attempts);
            },
            new QueryOptions<string>
            {
                StaleTime = TimeSpan.FromMinutes(5),
                RetryCount = 2,
                RetryDelay = (attempt, _) => TimeSpan.FromSeconds(attempt + 1), // 1s, 2s
            });

        await FlushAsync(until: () => q.Data == "ok-1");
        Assert.Equal("ok-1", q.Data);
        Assert.Equal(1, attempts);

        // 触发一次必然失败的重取：应尝试 1 + 2 次（分别等待 1s、2s），失败后仍保留 "ok-1"
        shouldFail = true;
        var refetchTask = q.RefetchAsync();
        await FlushAsync(until: () => attempts == 2);
        Assert.Equal(2, attempts);
        Assert.True(q.IsFetching);

        clock.Advance(TimeSpan.FromSeconds(1));
        await FlushAsync(until: () => attempts == 3);
        Assert.Equal(3, attempts);

        clock.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<InvalidOperationException>(() => refetchTask);
        await FlushAsync(until: () => attempts == 4);

        Assert.Equal(4, attempts);
        Assert.True(q.IsError);
        Assert.False(q.IsFetching);
        Assert.Equal(3, q.FailureCount);
        Assert.True(q.HasData);
        Assert.Equal("ok-1", q.Data); // 保留上次成功数据，不闪空
    }

    // ------------------------------------------------------------ Polling & Window focus refetch

    [Fact]
    public async Task Query_polling_pauses_in_background_and_refetches_stale_on_focus()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        int calls = 0;

        using var q = client.UseQuery(
            "ticker",
            _ => Task.FromResult(++calls),
            new QueryOptions<int>
            {
                StaleTime = TimeSpan.FromSeconds(5),
                RefetchInterval = TimeSpan.FromSeconds(10),
                RefetchOnWindowFocus = true,
            });

        await FlushAsync(until: () => calls == 1);
        Assert.Equal(1, calls);

        // 前台 10s：触发轮询
        clock.Advance(TimeSpan.FromSeconds(10));
        await FlushAsync(until: () => calls == 2);
        Assert.Equal(2, calls);

        // 窗口失焦：轮询暂停
        client.SetWindowFocused(false);
        clock.Advance(TimeSpan.FromSeconds(30));
        await FlushAsync();
        Assert.Equal(2, calls);
        Assert.True(q.IsStale);

        // 窗口重新获得焦点：因为已过期，立即自动重取一次
        client.SetWindowFocused(true);
        await FlushAsync(until: () => calls == 3 && !q.IsStale);
        Assert.Equal(3, calls);
        Assert.False(q.IsStale);

        // 立刻再次失焦再聚焦（仍新鲜）：不重复请求
        client.SetWindowFocused(false);
        client.SetWindowFocused(true);
        await FlushAsync();
        Assert.Equal(3, calls);
    }

    [Fact]
    public void QueryClient_attach_wires_host_activation_and_lifecycle()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(platform.CreateWindow(new WindowOptions()), backend, new TestTextEngine());
        using var binding = client.Attach(host);

        ((IWindowLifecycleEvents)host).OnActivated(false);
        Assert.False(client.IsWindowFocused);
        ((IWindowLifecycleEvents)host).OnActivated(true);
        Assert.True(client.IsWindowFocused);

        ((IWindowLifecycleEvents)host).OnLifecycle(AppLifecycle.Background);
        Assert.False(client.IsAppActive);
        ((IWindowLifecycleEvents)host).OnLifecycle(AppLifecycle.Active);
        Assert.True(client.IsAppActive);
    }

    // ------------------------------------------------------------ InfiniteQuery pagination

    sealed record PageResult(string[] Items, string? NextCursor);

    [Fact]
    public async Task InfiniteQuery_supports_cursor_pagination_and_invalidation()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        int version = 1;

        using var feed = client.UseInfiniteQuery<PageResult, string?>(
            QueryKey.Of("feed"),
            initialPageParam: null,
            fetcher: (cursor, _) =>
            {
                var page = cursor switch
                {
                    null => new PageResult([$"v{version}-a", $"v{version}-b"], "c2"),
                    "c2" => new PageResult([$"v{version}-c", $"v{version}-d"], "c3"),
                    _ => new PageResult([$"v{version}-e"], null),
                };
                return Task.FromResult(page);
            },
            getNextPageParam: (last, _) => last.NextCursor,
            options: new InfiniteQueryOptions<PageResult, string?> { StaleTime = TimeSpan.FromMinutes(5) });

        await FlushAsync(until: () => feed.IsSuccess);
        Assert.True(feed.IsSuccess);
        Assert.Single(feed.Pages);
        Assert.True(feed.HasNextPage);
        Assert.Equal("v1-a", feed.Pages[0].Items[0]);

        await feed.FetchNextPageAsync();
        await FlushAsync(until: () => feed.Pages.Count == 2);
        Assert.Equal(2, feed.Pages.Count);
        Assert.True(feed.HasNextPage);
        Assert.Equal("v1-c", feed.Pages[1].Items[0]);

        await feed.FetchNextPageAsync();
        await FlushAsync(until: () => feed.Pages.Count == 3);
        Assert.Equal(3, feed.Pages.Count);
        Assert.False(feed.HasNextPage);

        // 失效后按序重取全部已加载页
        version = 2;
        await client.InvalidateQueries(QueryKey.Of("feed"));
        await FlushAsync(until: () => feed.Pages.Count == 3 && feed.Pages[0].Items[0] == "v2-a");
        Assert.Equal(3, feed.Pages.Count);
        Assert.Equal("v2-a", feed.Pages[0].Items[0]);
        Assert.Equal("v2-e", feed.Pages[2].Items[0]);
    }

    // ------------------------------------------------------------ Mutation & Optimistic update + rollback

    [Fact]
    public async Task Mutation_cancels_inflight_query_applies_optimistic_update_and_rolls_back_on_error()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        var key = QueryKey.Of("todos");

        // 1. 先写入初始缓存数据，并模拟一个在途的后台重取
        client.SetQueryData(key, new[] { "A", "B" });
        var staleFetchTcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool staleFetchCancelled = false;
        using var todosQuery = client.UseQuery(
            key,
            ct =>
            {
                ct.Register(() => staleFetchCancelled = true);
                return staleFetchTcs.Task;
            },
            new QueryOptions<string[]> { StaleTime = TimeSpan.FromMinutes(5) });

        // 手动触发一次后台重取（处于在途状态）
        _ = todosQuery.RefetchAsync();
        await FlushAsync(until: () => todosQuery.IsFetching);
        Assert.True(todosQuery.IsFetching);

        // 2. 创建带乐观更新与失败回滚的 Mutation
        var mutationTcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var addTodo = client.UseMutation<string, string[], string[]?>(
            (_, _) => mutationTcs.Task,
            new MutationOptions<string, string[], string[]?>
            {
                CancelQueryKeys = [key],
                OnMutate = (newItem, _) =>
                {
                    var snapshot = client.GetQueryData<string[]>(key);
                    client.SetQueryData<string[]>(key, [..(snapshot ?? []), newItem]);
                    return Task.FromResult(snapshot);
                },
                OnError = (_, _, snapshot) =>
                {
                    if (snapshot is not null) client.SetQueryData(key, snapshot);
                    return Task.CompletedTask;
                },
            });

        var mutateTask = addTodo.MutateAsync("C");
        await FlushAsync();

        // 乐观写入前，在途查询必须被取消；即使旧请求晚到，也不能覆盖乐观值
        Assert.True(staleFetchCancelled);
        Assert.True(addTodo.IsPending);
        Assert.Equal(["A", "B", "C"], todosQuery.Data!);

        staleFetchTcs.SetResult(["A", "B", "STALE-FROM-OLD-FETCH"]);
        await FlushAsync();
        Assert.Equal(["A", "B", "C"], todosQuery.Data!);

        // 3. 模拟写操作失败：自动回滚到快照 ["A", "B"]
        mutationTcs.SetException(new InvalidOperationException("write failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => mutateTask);
        await FlushAsync(until: () => addTodo.IsError);

        Assert.True(addTodo.IsError);
        Assert.Equal(["A", "B"], todosQuery.Data!);

        addTodo.Reset();
        Assert.True(addTodo.IsIdle);
    }

    [Fact]
    public async Task Mutation_invalidates_related_queries_on_success()
    {
        var clock = new ManualUIClock();
        using var client = new QueryClient(clock);
        var key = QueryKey.Of("counter");
        int serverCount = 10;

        using var query = client.UseQuery(
            key,
            _ => Task.FromResult(serverCount),
            new QueryOptions<int> { StaleTime = TimeSpan.FromMinutes(5) });

        await FlushAsync(until: () => query.Data == 10);
        Assert.Equal(10, query.Data);

        using var increment = client.UseMutation<int, int>(
            (delta, _) =>
            {
                serverCount += delta;
                return Task.FromResult(serverCount);
            },
            new MutationOptions<int, int, object?>
            {
                InvalidateQueryKeys = [key],
            });

        int result = await increment.MutateAsync(5);
        await FlushAsync(until: () => increment.IsSuccess);

        Assert.Equal(15, result);
        Assert.True(increment.IsSuccess);
        Assert.Equal(15, increment.Data);
        Assert.Equal(15, query.Data);
    }

    [Fact]
    public void Computed_becoming_observed_after_unrelated_state_write_still_propagates_updates()
    {
        var source = new State<int>(1);
        var unrelated = new State<int>(0);
        var mid = new Computed<int>(() => source.Value * 10);
        var leaf = new Computed<int>(() => mid.Value + 1);

        // 先在无订阅状态下求值一次
        Assert.Equal(11, leaf.Value);

        // 写入无关 State，使 GlobalVersion 递增；随后再挂接订阅者，触发 OnBecameObserved -> Unverified
        unrelated.Value = 1;

        var observed = new List<int>();
        using var fx = Reactive.Effect(() => observed.Add(leaf.Value));
        Assert.Equal([11], observed);

        // 此时更新上游 source，即使 mid/leaf 经历过 Unverified，也必须通知订阅者
        source.Value = 2;
        Assert.Equal([11, 21], observed);

        source.Value = 3;
        Assert.Equal([11, 21, 31], observed);
    }
}
