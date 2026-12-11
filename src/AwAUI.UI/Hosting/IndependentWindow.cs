using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>独立 UI 线程窗口的渲染后端选择策略（design/38，D81）。</summary>
public enum IndependentWindowRendererMode
{
    /// <summary>跟随主应用：主应用启用 GPU 渲染时为该线程创建独立 GPU 后端（如独立 D3D11Device），否则使用软件渲染。</summary>
    Inherit = 0,

    /// <summary>强制使用软件渲染后端（零额外 GPU 显存开销，冷启动极快，适合屏幕键盘、安全键盘与启动页）。</summary>
    Software = 1,

    /// <summary>为该线程创建独立的 GPU 渲染后端（独立 Swapchain，与主窗口零 VSync 互阻）。</summary>
    Gpu = 2,
}

/// <summary>创建独立 UI 线程窗口的选项（design/38，D81）。</summary>
public sealed class IndependentWindowOptions
{
    /// <summary>窗口几何、样式、置顶与激活选项（不得设置跨线程 <see cref="WindowOptions.Owner"/>）。</summary>
    public WindowOptions Window { get; set; } = new();

    /// <summary>新建 UI 线程的诊断名称；null 时使用默认名称。</summary>
    public string? ThreadName { get; set; }

    /// <summary>新建 UI 线程是否为后台线程。默认为 true，避免意外残留阻塞进程退出。</summary>
    public bool IsBackgroundThread { get; set; } = true;

    /// <summary>主应用生命周期退出时是否自动级联关闭本窗口。默认为 true。</summary>
    public bool CloseOnApplicationShutdown { get; set; } = true;

    /// <summary>独立 UI 线程使用的渲染后端策略。默认跟随主应用。</summary>
    public IndependentWindowRendererMode Renderer { get; set; } = IndependentWindowRendererMode.Inherit;

    /// <summary>
    /// 当当前平台不支持多 UI 线程（如 macOS AppKit、移动端或 Web）时，是否自动降级在主线程打开同配置窗口
    /// （例如在 macOS 上退化为主线程不抢焦点浮窗）。默认为 false（直接抛出 <see cref="PlatformNotSupportedException"/>）。
    /// </summary>
    public bool FallbackToMainThreadIfUnsupported { get; set; }
}

/// <summary>
/// 独立 UI 线程窗口的线程安全控制句柄（design/38，D81）。
/// <para>
/// 独立线程窗口拥有各自的 <see cref="UIRoot"/>、<see cref="UIHost"/>、<see cref="IDispatcher"/> 与 <c>ReactiveRuntime</c>；
/// 外部线程不得直接操作窗口内元素树或订阅其 <see cref="State{T}"/>，应始终经 <see cref="Dispatcher"/> 或 <see cref="Post"/> 封送交互。
/// </para>
/// </summary>
public sealed class IndependentWindowHandle : IAsyncDisposable
{
    readonly TaskCompletionSource<bool> _closedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Action<Action<UIHost>> _postHost;
    readonly Action<bool> _requestClose;
    volatile bool _closed;

    internal IndependentWindowHandle(
        bool runsOnIndependentThread,
        bool closeOnApplicationShutdown,
        IDispatcher dispatcher,
        int managedThreadId,
        Action<Action<UIHost>> postHost,
        Action<bool> requestClose)
    {
        RunsOnIndependentThread = runsOnIndependentThread;
        CloseOnApplicationShutdown = closeOnApplicationShutdown;
        Dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        ManagedThreadId = managedThreadId;
        _postHost = postHost ?? throw new ArgumentNullException(nameof(postHost));
        _requestClose = requestClose ?? throw new ArgumentNullException(nameof(requestClose));
    }

    /// <summary>窗口是否实际运行在独立的次级 UI 线程上（降级到主线程时为 false）。</summary>
    public bool RunsOnIndependentThread { get; }

    /// <summary>主应用退出时是否自动级联关闭本窗口。</summary>
    public bool CloseOnApplicationShutdown { get; }

    /// <summary>承载本窗口的 UI 线程调度器；可用于跨线程投递更新。</summary>
    public IDispatcher Dispatcher { get; }

    /// <summary>承载本窗口的托管线程 ID（供诊断与测试校验）。</summary>
    public int ManagedThreadId { get; }

    /// <summary>窗口及对应 UI 线程是否已关闭并完成资源清理。</summary>
    public bool IsClosed => _closed;

    /// <summary>窗口关闭并完成宿主与线程清理后完成的任务。</summary>
    public Task Closed => _closedTcs.Task;

    /// <summary>线程安全地向本窗口所属 UI 线程投递宿主操作（窗口已关闭时忽略）。</summary>
    public void Post(Action<UIHost> action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        if (_closed) return;
        _postHost(action);
    }

    /// <summary>
    /// 线程安全地向本窗口所属 UI 线程封送操作并异步等待完成；若窗口已关闭或在执行前关闭，则以 <see cref="ObjectDisposedException"/> 失败。
    /// </summary>
    public Task InvokeAsync(Action<UIHost> action, CancellationToken cancellationToken = default)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        return InvokeAsync(host =>
        {
            action(host);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// 线程安全地向本窗口所属 UI 线程封送求值并异步返回结果；若窗口已关闭或在执行前关闭，则以 <see cref="ObjectDisposedException"/> 失败。
    /// </summary>
    public Task<T> InvokeAsync<T>(Func<UIHost, T> func, CancellationToken cancellationToken = default)
    {
        if (func is null) throw new ArgumentNullException(nameof(func));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<T>(cancellationToken);
        if (_closed)
            return Task.FromException<T>(new ObjectDisposedException(nameof(IndependentWindowHandle), "The independent window has already closed."));

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration ctReg = default;
        if (cancellationToken.CanBeCanceled)
            ctReg = cancellationToken.Register(static state => ((TaskCompletionSource<T>)state!).TrySetCanceled(), tcs);

        // 若窗口在投递后、回调执行前关闭，确保调用方不会永久挂起
        _ = Closed.ContinueWith(static (_, state) =>
        {
            ((TaskCompletionSource<T>)state!).TrySetException(
                new ObjectDisposedException(nameof(IndependentWindowHandle), "The independent window closed before the invoked action could run."));
        }, tcs, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        _postHost(host =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                tcs.TrySetCanceled(cancellationToken);
                return;
            }
            try
            {
                tcs.TrySetResult(func(host));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        return AwaitAndDisposeRegistrationAsync(tcs.Task, ctReg);

        static async Task<T> AwaitAndDisposeRegistrationAsync(Task<T> task, CancellationTokenRegistration reg)
        {
            try { return await task.ConfigureAwait(false); }
            finally { reg.Dispose(); }
        }
    }

    /// <summary>线程安全地请求关闭窗口（走关闭守卫；若需强制关闭请调用 <see cref="CloseAsync"/>）。</summary>
    public void RequestClose()
    {
        if (_closed) return;
        _requestClose(false);
    }

    /// <summary>线程安全地请求关闭窗口并异步等待窗口及其 UI 线程完成清理。</summary>
    public async Task CloseAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!_closed)
            _requestClose(force);
        if (cancellationToken.CanBeCanceled)
            await Closed.WaitAsync(cancellationToken).ConfigureAwait(false);
        else
            await Closed.ConfigureAwait(false);
    }

    internal void MarkClosed()
    {
        if (_closed) return;
        _closed = true;
        _closedTcs.TrySetResult(true);
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync(force: true).ConfigureAwait(false);
    }
}
