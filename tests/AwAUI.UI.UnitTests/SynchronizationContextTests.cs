using System.Collections.Concurrent;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.Threading;

namespace AwAUI.UI.UnitTests;

public class SynchronizationContextTests
{
    sealed class DedicatedThreadDispatcher : IDispatcher, IDisposable
    {
        readonly BlockingCollection<Action> _queue = new();
        readonly Thread _thread;
        int _threadId;
        readonly ManualResetEventSlim _ready = new();

        public DedicatedThreadDispatcher()
        {
            _thread = new Thread(() =>
            {
                _threadId = Environment.CurrentManagedThreadId;
                _ready.Set();
                foreach (var action in _queue.GetConsumingEnumerable())
                    action();
            })
            {
                IsBackground = true,
                Name = "TestUiThread",
            };
            _thread.Start();
            _ready.Wait();
        }

        public int ThreadId => _threadId;
        public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;
        public void Post(Action action) => _queue.Add(action);

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
            _ready.Dispose();
        }
    }

    [Fact]
    public async Task DispatcherSynchronizationContext_Post_and_chained_await_resume_on_UI_thread()
    {
        using var dispatcher = new DedicatedThreadDispatcher();
        var syncContext = new DispatcherSynchronizationContext(dispatcher);
        Assert.Same(dispatcher, syncContext.Dispatcher);
        Assert.IsType<DispatcherSynchronizationContext>(syncContext.CreateCopy());

        var tcs = new TaskCompletionSource<(int FirstThread, int SecondThread, bool ContextPreserved)>(TaskCreationOptions.RunContinuationsAsynchronously);

        syncContext.Post(_ =>
        {
            _ = RunAsync();

            async Task RunAsync()
            {
                try
                {
                    await Task.Run(() => Thread.Sleep(5));
                    int t1 = Environment.CurrentManagedThreadId;
                    bool same1 = ReferenceEquals(SynchronizationContext.Current, syncContext);

                    await Task.Run(() => Thread.Sleep(5));
                    int t2 = Environment.CurrentManagedThreadId;
                    bool same2 = ReferenceEquals(SynchronizationContext.Current, syncContext);

                    tcs.TrySetResult((t1, t2, same1 && same2));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }
        }, null);

        var result = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(dispatcher.ThreadId, result.FirstThread);
        Assert.Equal(dispatcher.ThreadId, result.SecondThread);
        Assert.True(result.ContextPreserved);
    }

    [Fact]
    public void DispatcherSynchronizationContext_Send_marshals_synchronously_and_propagates_exceptions()
    {
        using var dispatcher = new DedicatedThreadDispatcher();
        var syncContext = new DispatcherSynchronizationContext(dispatcher);

        int executedThread = -1;
        syncContext.Send(_ => executedThread = Environment.CurrentManagedThreadId, null);
        Assert.Equal(dispatcher.ThreadId, executedThread);

        // 在 UI 线程内部同步 Send 直接内联执行
        int nestedThread = -1;
        syncContext.Send(_ => syncContext.Send(__ => nestedThread = Environment.CurrentManagedThreadId, null), null);
        Assert.Equal(dispatcher.ThreadId, nestedThread);

        // 异常原样重抛
        var ex = Assert.Throws<InvalidOperationException>(() =>
            syncContext.Send(_ => throw new InvalidOperationException("boom"), null));
        Assert.Equal("boom", ex.Message);

        // 非 UI 线程调用 Install 抛出 InvalidOperationException
        Assert.Throws<InvalidOperationException>(() => syncContext.Install());
    }

    [Fact]
    public void DispatcherSynchronizationContext_Install_restores_previous_context()
    {
        var platform = new HeadlessPlatform();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            using (var scope = DispatcherSynchronizationContext.Install(platform.Dispatcher))
            {
                var current = Assert.IsType<DispatcherSynchronizationContext>(SynchronizationContext.Current);
                Assert.Same(platform.Dispatcher, current.Dispatcher);
            }
            Assert.Null(SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void UIHost_SynchronizationContext_is_opt_in_ref_counted_and_resumes_async_event_handlers_on_UI_thread()
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var platform = new HeadlessPlatform();
            using var backend = new SoftwareRenderBackend();

            int uiThreadId = Environment.CurrentManagedThreadId;
            int resumedThreadId = -1;
            var bgWork = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            var root = new Button
            {
                Id = "go",
                Style = "width:100px; height:40px",
                OnClick = ev =>
                {
                    _ = ev;
                    _ = HandleAsync();
                    async Task HandleAsync()
                    {
                        await bgWork.Task;
                        Volatile.Write(ref resumedThreadId, Environment.CurrentManagedThreadId);
                    }
                },
            };

            using var host1 = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(200, 100) }, backend, new TestTextEngine(), root);
            // 默认不启用（opt-in）
            Assert.Null(host1.SynchronizationContext);
            Assert.Null(SynchronizationContext.Current);

            var ctx1 = host1.EnableSynchronizationContext();
            Assert.Same(ctx1, host1.SynchronizationContext);
            Assert.Same(ctx1, SynchronizationContext.Current);
            // 幂等
            Assert.Same(ctx1, host1.EnableSynchronizationContext());

            // 同一 UI 线程上的第二个宿主共享引用计数
            var host2 = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(200, 100) }, backend, new TestTextEngine(), new Div());
            var ctx2 = host2.EnableSynchronizationContext();
            Assert.Same(ctx1, ctx2);

            // 在后台线程完成异步任务，验证事件处理器续延回到 UI 线程
            host1.Root.Input.Click(host1.Root.RootElement.ById("go"));
            _ = Task.Run(() => bgWork.TrySetResult(42));

            // 手动泵送无头调度器（不使用捕获当前同步上下文的 await，避免自锁）
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (Volatile.Read(ref resumedThreadId) == -1 && DateTime.UtcNow < deadline)
            {
                platform.RunFrame();
                Thread.Sleep(5);
            }
            Assert.Equal(uiThreadId, Volatile.Read(ref resumedThreadId));

            // 释放 host2 后，因 host1 仍持有引用，SynchronizationContext 保持生效
            host2.Dispose();
            Assert.Same(ctx1, SynchronizationContext.Current);

            // 释放 host1 后恢复原上下文（null）
            host1.Dispose();
            Assert.Null(SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
