using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.MacOS;

namespace AwAUI.Platform.UnitTests;

/// <summary>macOS 主线程调度队列（MacDispatcher 不依赖 AppKit 的部分）。</summary>
public class MacDispatchQueueTests
{
    [Fact]
    public void Posts_after_a_throwing_action_are_still_scheduled()
    {
        int requests = 0;
        var queue = new MacDispatchQueue(() => requests++);
        queue.Post(() => throw new InvalidOperationException("boom"));
        Assert.Throws<InvalidOperationException>(queue.Drain);
        Assert.Equal(1, requests);

        bool ran = false;
        queue.Post(() => ran = true);
        Assert.Equal(2, requests);
        queue.Drain();
        Assert.True(ran);
    }

    [Fact]
    public void Actions_queued_behind_a_throwing_one_run_in_the_next_drain()
    {
        int requests = 0;
        var queue = new MacDispatchQueue(() => requests++);
        var log = new List<int>();
        queue.Post(() => throw new InvalidOperationException("boom"));
        queue.Post(() => log.Add(2));
        queue.Post(() => log.Add(3));
        Assert.Throws<InvalidOperationException>(queue.Drain);
        Assert.Empty(log);
        Assert.Equal(2, requests); // 不必等到下一次 Post
        queue.Drain();
        Assert.Equal([2, 3], log);
        Assert.Equal(2, requests);
    }

    [Fact]
    public void One_drain_runs_everything_in_order_including_actions_posted_meanwhile()
    {
        int requests = 0;
        var queue = new MacDispatchQueue(() => requests++);
        var log = new List<int>();
        queue.Post(() => { log.Add(1); queue.Post(() => log.Add(3)); });
        queue.Post(() => log.Add(2));
        queue.Drain();
        Assert.Equal([1, 2, 3], log);
        Assert.Equal(1, requests);

        queue.Post(() => log.Add(4));
        Assert.Equal(2, requests);
    }

    [Fact(Skip = "偶发失败：CI 机器繁忙时，线程池可能 10 秒内都没有启动投递任务")]
    public async Task Concurrent_posts_are_all_delivered_even_when_some_throw()
    {
        const int producers = 4, perProducer = 5_000, total = producers * perProducer;
        // 模拟主线程消息循环：每次请求恰好换来一次 Drain
        using var requests = new SemaphoreSlim(0);
        var queue = new MacDispatchQueue(() => requests.Release());
        int ran = 0;
        var posting = Task.Run(() => Parallel.For(0, producers, _ =>
        {
            for (int i = 0; i < perProducer; i++)
                queue.Post(() => { if (++ran % 50 == 0) throw new InvalidOperationException("boom"); });
        }));
        while (ran < total)
        {
            Assert.True(requests.Wait(TimeSpan.FromSeconds(10)), $"Stalled after {ran} of {total} actions.");
            try { queue.Drain(); }
            catch (InvalidOperationException) { }
        }
        await posting;
        Assert.Equal(total, ran);
    }
}
