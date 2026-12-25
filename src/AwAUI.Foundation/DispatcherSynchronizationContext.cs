using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace AwAUI.Threading;

/// <summary>
/// 将 <see cref="SynchronizationContext"/> 绑定到 <see cref="IDispatcher"/> 的可选同步上下文（opt-in）。
/// <para>
/// 安装到 UI 线程后，UI 事件处理器与生命周期回调中的 <c>async</c>/<c>await</c> 续延会自动经
/// <see cref="IDispatcher.Post"/> 恢复回该 UI 线程执行；不安装时不改变默认线程池续延行为。
/// </para>
/// </summary>
public sealed class DispatcherSynchronizationContext : SynchronizationContext
{
    readonly IDispatcher _dispatcher;

    /// <summary>创建一个将回调封送到 <paramref name="dispatcher"/> 的同步上下文。</summary>
    public DispatcherSynchronizationContext(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>关联的 UI 线程调度器。</summary>
    public IDispatcher Dispatcher => _dispatcher;

    /// <summary>异步投递到调度器线程并在本上下文下执行，保证链式 <c>await</c> 继续捕获同一 UI 同步上下文。</summary>
    public override void Post(SendOrPostCallback d, object? state)
    {
        if (d is null) throw new ArgumentNullException(nameof(d));
        _dispatcher.Post(() => InvokeWithContext(d, state));
    }

    /// <summary>同步执行：若已在调度器线程上则直接调用，否则投递到调度器线程并阻塞等待完成（重抛原异常）。</summary>
    public override void Send(SendOrPostCallback d, object? state)
    {
        if (d is null) throw new ArgumentNullException(nameof(d));
        if (_dispatcher.CheckAccess())
        {
            InvokeWithContext(d, state);
            return;
        }

        ExceptionDispatchInfo? captured = null;
        using var done = new ManualResetEventSlim(false);
        _dispatcher.Post(() =>
        {
            try
            {
                InvokeWithContext(d, state);
            }
            catch (Exception ex)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait();
        captured?.Throw();
    }

    /// <inheritdoc />
    public override SynchronizationContext CreateCopy() => new DispatcherSynchronizationContext(_dispatcher);

    /// <summary>
    /// 在当前 UI 线程上安装本同步上下文，并返回在释放时恢复原上下文的作用域句柄。
    /// 必须在 <see cref="Dispatcher"/> 所属线程上调用。
    /// </summary>
    public IDisposable Install()
    {
        _dispatcher.VerifyAccess();
        var previous = Current;
        SetSynchronizationContext(this);
        return new RestoreScope(this, previous, Environment.CurrentManagedThreadId);
    }

    /// <summary>
    /// 为 <paramref name="dispatcher"/> 创建并在当前 UI 线程上安装 <see cref="DispatcherSynchronizationContext"/>，
    /// 返回在释放时恢复原上下文的作用域句柄。必须在 <paramref name="dispatcher"/> 所属线程上调用。
    /// </summary>
    public static IDisposable Install(IDispatcher dispatcher) =>
        new DispatcherSynchronizationContext(dispatcher).Install();

    void InvokeWithContext(SendOrPostCallback d, object? state)
    {
        var previous = Current;
        if (ReferenceEquals(previous, this))
        {
            d(state);
            return;
        }
        SetSynchronizationContext(this);
        try
        {
            d(state);
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    sealed class RestoreScope : IDisposable
    {
        readonly DispatcherSynchronizationContext _installed;
        readonly SynchronizationContext? _previous;
        readonly int _threadId;
        bool _disposed;

        public RestoreScope(DispatcherSynchronizationContext installed, SynchronizationContext? previous, int threadId)
        {
            _installed = installed;
            _previous = previous;
            _threadId = threadId;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (Environment.CurrentManagedThreadId == _threadId && ReferenceEquals(Current, _installed))
                SetSynchronizationContext(_previous);
        }
    }
}
