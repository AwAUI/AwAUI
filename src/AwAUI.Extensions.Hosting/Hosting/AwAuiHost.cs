using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Extensions.Hosting;

/// <summary>
/// 应用宿主（design/59 §3，D99）：持有 <see cref="Services"/> 容器与一组 <see cref="AwAuiHostedService"/>。
/// <para>
/// <see cref="StartAsync"/> 按注册顺序启动托管服务（任一失败则逆序停止已启动者并抛出原异常）；
/// <see cref="StopAsync"/> 按逆序停止，受 <see cref="ShutdownTimeout"/> 约束，所有服务都会尝试停止，异常最后汇总。
/// <see cref="Dispose"/> 不隐式停止：先逆序释放宿主创建的托管服务，再释放宿主拥有的容器。
/// </para>
/// <para>
/// 桌面应用通过 <c>AwAppBuilder.UseHosting(...)</c> / <c>UseHost(...)</c> 与 <c>RunHosted&lt;TApp&gt;()</c> 让宿主随应用生命周期启停，
/// 见 <see cref="AwAppBuilderHostingExtensions"/>。
/// </para>
/// </summary>
public sealed class AwAuiHost : IDisposable, IAsyncDisposable
{
    readonly bool _ownsProvider;
    readonly AwAuiHostedService[] _hostedServices;
    readonly List<AwAuiHostedService> _ownedHostedServices;
    readonly object _sync = new();
    List<AwAuiHostedService>? _started;
    HostState _state;

    internal AwAuiHost(IServiceProvider services, bool ownsProvider, List<AwAuiHostedService> hostedServices, List<AwAuiHostedService> ownedHostedServices, TimeSpan shutdownTimeout)
    {
        Services = services;
        _ownsProvider = ownsProvider;
        _hostedServices = hostedServices.ToArray();
        _ownedHostedServices = ownedHostedServices;
        ShutdownTimeout = shutdownTimeout;
    }

    /// <summary>创建宿主构建器。</summary>
    public static AwAuiHostBuilder CreateBuilder() => new();

    /// <summary>宿主的服务容器（内置容器或外部传入的容器）。</summary>
    public IServiceProvider Services { get; }

    /// <summary>按注册顺序排列的托管服务。</summary>
    public IReadOnlyList<AwAuiHostedService> HostedServices => _hostedServices;

    /// <summary>停止托管服务的总超时。</summary>
    public TimeSpan ShutdownTimeout { get; }

    /// <summary>托管服务是否已启动且尚未停止。</summary>
    public bool IsRunning
    {
        get { lock (_sync) return _state == HostState.Running; }
    }

    /// <summary>按注册顺序启动全部托管服务；宿主只能启动一次。</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_state == HostState.Disposed) throw new ObjectDisposedException(nameof(AwAuiHost));
            if (_state != HostState.Created) throw new InvalidOperationException("The host has already been started.");
            _state = HostState.Starting;
            _started = new List<AwAuiHostedService>(_hostedServices.Length);
        }

        try
        {
            foreach (var service in _hostedServices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await service.StartAsync(cancellationToken).ConfigureAwait(false);
                lock (_sync) _started.Add(service);
            }
        }
        catch
        {
            // 启动失败：逆序停止已启动的服务（尽力而为），再抛出原始异常。
            try { await StopStartedAsync(CancellationToken.None).ConfigureAwait(false); }
            catch { }
            lock (_sync) _state = HostState.Stopped;
            throw;
        }

        lock (_sync) _state = HostState.Running;
    }

    /// <summary>按逆序停止已启动的托管服务；未启动或已停止时直接返回。</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_state != HostState.Running) return;
            _state = HostState.Stopping;
        }

        try
        {
            await StopStartedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync) _state = HostState.Stopped;
        }
    }

    async Task StopStartedAsync(CancellationToken cancellationToken)
    {
        AwAuiHostedService[] started;
        lock (_sync)
        {
            started = _started?.ToArray() ?? Array.Empty<AwAuiHostedService>();
            _started?.Clear();
        }
        if (started.Length == 0) return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (ShutdownTimeout != Timeout.InfiniteTimeSpan) timeout.CancelAfter(ShutdownTimeout);

        List<Exception>? errors = null;
        for (int i = started.Length - 1; i >= 0; i--)
        {
            try { await started[i].StopAsync(timeout.Token).ConfigureAwait(false); }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        ThrowErrors(errors, "One or more hosted services failed to stop.");
    }

    /// <summary>
    /// 同步启动（阻塞到全部托管服务启动完成）。期间临时清空 <see cref="SynchronizationContext"/>，
    /// 避免在 UI 线程上同步等待异步启动造成死锁；桌面集成在进入消息循环之前调用它。
    /// </summary>
    public void Start() => RunSynchronously(() => StartAsync());

    /// <summary>同步停止（阻塞到全部托管服务停止或超时）。</summary>
    public void Stop() => RunSynchronously(() => StopAsync());

    internal static void RunSynchronously(Func<Task> action)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            action().GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    bool BeginDispose()
    {
        lock (_sync)
        {
            if (_state == HostState.Disposed) return false;
            _state = HostState.Disposed;
            return true;
        }
    }

    /// <summary>逆序释放宿主创建的托管服务，再释放宿主拥有的容器；可重复调用。不会隐式调用 <see cref="StopAsync"/>。</summary>
    public void Dispose()
    {
        if (!BeginDispose()) return;
        List<Exception>? errors = null;
        for (int i = _ownedHostedServices.Count - 1; i >= 0; i--)
        {
            try { DisposeObject(_ownedHostedServices[i]); }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        if (_ownsProvider)
        {
            try { DisposeObject(Services); }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        ThrowErrors(errors, "One or more host resources failed to dispose.");
    }

    /// <summary>异步释放（优先 <see cref="IAsyncDisposable"/>）；语义同 <see cref="Dispose"/>。</summary>
    public async ValueTask DisposeAsync()
    {
        if (!BeginDispose()) return;
        List<Exception>? errors = null;
        for (int i = _ownedHostedServices.Count - 1; i >= 0; i--)
        {
            try { await DisposeObjectAsync(_ownedHostedServices[i]).ConfigureAwait(false); }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        if (_ownsProvider)
        {
            try { await DisposeObjectAsync(Services).ConfigureAwait(false); }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        ThrowErrors(errors, "One or more host resources failed to dispose.");
    }

    /// <summary>构建失败时回收已创建的资源（吞掉释放异常，保留构建异常）。</summary>
    internal static void DisposeQuietly(List<AwAuiHostedService> owned, IServiceProvider? provider)
    {
        for (int i = owned.Count - 1; i >= 0; i--)
        {
            try { DisposeObject(owned[i]); }
            catch { }
        }
        if (provider is not null)
        {
            try { DisposeObject(provider); }
            catch { }
        }
    }

    static void DisposeObject(object value)
    {
        if (value is IDisposable disposable)
        {
            disposable.Dispose();
        }
        else if (value is IAsyncDisposable asyncDisposable)
        {
            var pending = asyncDisposable.DisposeAsync();
            if (!pending.IsCompletedSuccessfully) pending.AsTask().GetAwaiter().GetResult();
        }
    }

    static ValueTask DisposeObjectAsync(object value)
    {
        if (value is IAsyncDisposable asyncDisposable) return asyncDisposable.DisposeAsync();
        if (value is IDisposable disposable) disposable.Dispose();
        return default;
    }

    static void ThrowErrors(List<Exception>? errors, string message)
    {
        if (errors is null) return;
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        throw new AggregateException(message, errors);
    }

    enum HostState
    {
        Created,
        Starting,
        Running,
        Stopping,
        Stopped,
        Disposed,
    }
}
