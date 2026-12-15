using AwAUI.Extensions.DependencyInjection;

namespace AwAUI.Extensions.Hosting.UnitTests;

/// <summary>AwAuiHost / AwAuiHostBuilder / 托管服务的启停顺序、失败回滚、后台服务与资源归属。</summary>
public class HostTests
{
    sealed class Log
    {
        readonly List<string> _items = new();
        public void Add(string item) { lock (_items) _items.Add(item); }
        public string[] Items { get { lock (_items) return _items.ToArray(); } }
    }

    sealed class Recording : AwAuiHostedService, IDisposable
    {
        readonly string _name;
        readonly Log _log;
        public Recording(string name, Log log) { _name = name; _log = log; }
        public bool FailStart { get; init; }
        public bool FailStop { get; init; }
        public bool Disposed { get; private set; }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            if (FailStart) throw new InvalidOperationException("start " + _name);
            _log.Add("start " + _name);
            return Task.CompletedTask;
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await Task.Yield();
            _log.Add("stop " + _name);
            if (FailStop) throw new InvalidOperationException("stop " + _name);
        }

        public void Dispose()
        {
            Disposed = true;
            _log.Add("dispose " + _name);
        }
    }

    sealed class Ticker : AwAuiBackgroundService
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ObservedCancellation { get; private set; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, stoppingToken); }
            catch (OperationCanceledException) { ObservedCancellation = true; }
        }
    }

    sealed class Stubborn : AwAuiBackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Delay(Timeout.Infinite, CancellationToken.None);
    }

    sealed class DisposableService : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task Hosted_services_start_in_order_and_stop_in_reverse()
    {
        var log = new Log();
        using var host = AwAuiHost.CreateBuilder()
            .AddHostedService(_ => new Recording("a", log))
            .AddHostedService(_ => new Recording("b", log))
            .Build();

        Assert.Equal(2, host.HostedServices.Count);
        Assert.False(host.IsRunning);
        await host.StartAsync();
        Assert.True(host.IsRunning);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        await host.StopAsync();
        await host.StopAsync(); // 已停止：直接返回
        Assert.False(host.IsRunning);
        Assert.Equal(new[] { "start a", "start b", "stop b", "stop a" }, log.Items);
    }

    [Fact]
    public async Task Start_failure_stops_already_started_services_and_rethrows()
    {
        var log = new Log();
        using var host = AwAuiHost.CreateBuilder()
            .AddHostedService(_ => new Recording("a", log))
            .AddHostedService(_ => new Recording("b", log) { FailStart = true })
            .AddHostedService(_ => new Recording("c", log))
            .Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Equal("start b", ex.Message);
        Assert.Equal(new[] { "start a", "stop a" }, log.Items);
        Assert.False(host.IsRunning);
    }

    [Fact]
    public async Task Stop_attempts_every_service_and_aggregates_failures()
    {
        var log = new Log();
        using var host = AwAuiHost.CreateBuilder()
            .AddHostedService(_ => new Recording("a", log) { FailStop = true })
            .AddHostedService(_ => new Recording("b", log) { FailStop = true })
            .AddHostedService(_ => new Recording("c", log))
            .Build();
        await host.StartAsync();

        var ex = await Assert.ThrowsAsync<AggregateException>(() => host.StopAsync());
        Assert.Equal(2, ex.InnerExceptions.Count);
        Assert.Equal(new[] { "start a", "start b", "start c", "stop c", "stop b", "stop a" }, log.Items);
    }

    [Fact]
    public void Synchronous_start_and_stop_do_not_deadlock_under_a_single_threaded_context()
    {
        var log = new Log();
        using var host = AwAuiHost.CreateBuilder()
            .AddHostedService(_ => new Recording("a", log))
            .Build();

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new NonPumpingContext());
        try
        {
            host.Start();
            host.Stop();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        Assert.Equal(new[] { "start a", "stop a" }, log.Items);
    }

    /// <summary>模拟 UI 线程：Post 的续体永远不会执行（若被捕获就会死锁）。</summary>
    sealed class NonPumpingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }

    [Fact]
    public async Task Background_service_runs_until_stopped()
    {
        var ticker = new Ticker();
        using var host = AwAuiHost.CreateBuilder().AddHostedService(ticker).Build();
        await host.StartAsync();
        await ticker.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(ticker.ExecuteTask!.IsCompleted);

        await host.StopAsync();
        Assert.True(ticker.ExecuteTask.IsCompleted);
        Assert.True(ticker.ObservedCancellation);
    }

    [Fact]
    public async Task Stop_honours_shutdown_timeout()
    {
        var builder = AwAuiHost.CreateBuilder().AddHostedService<Stubborn>();
        builder.ShutdownTimeout = TimeSpan.FromMilliseconds(50);
        using var host = builder.Build();
        await host.StartAsync();

        var stop = host.StopAsync();
        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(5))));
        await stop;
    }

    [Fact]
    public void Dispose_releases_owned_hosted_services_then_the_built_in_container()
    {
        var log = new Log();
        var external = new Recording("external", log);
        var builder = AwAuiHost.CreateBuilder()
            .ConfigureServices(s => s.AddSingleton<DisposableService>(_ => new DisposableService()))
            .AddHostedService(_ => new Recording("owned", log))
            .AddHostedService(external);
        var host = builder.Build();
        var service = host.Services.GetRequiredService<DisposableService>();
        Assert.IsType<AwAuiServiceProvider>(host.Services);

        host.Dispose();
        Assert.True(service.Disposed);
        Assert.False(external.Disposed);
        Assert.Equal(new[] { "dispose owned" }, log.Items);
        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }

    [Fact]
    public void External_provider_is_used_and_not_disposed_by_default()
    {
        using var external = new AwAuiServiceCollection()
            .AddSingleton<DisposableService>(_ => new DisposableService())
            .BuildServiceProvider();
        var resolvedInFactory = (DisposableService?)null;
        var host = AwAuiHost.CreateBuilder()
            .ConfigureServices(s => s.AddSingleton<Log>()) // 使用外部容器时被忽略
            .UseServiceProvider(external)
            .AddHostedService(sp =>
            {
                resolvedInFactory = sp.GetRequiredService<DisposableService>();
                return new Recording("x", new Log());
            })
            .Build();

        Assert.Same(external, host.Services);
        Assert.Null(host.Services.GetService<Log>());
        host.Dispose();
        Assert.False(external.IsDisposed);
        Assert.False(resolvedInFactory!.Disposed);

        var owned = new AwAuiServiceCollection().BuildServiceProvider();
        AwAuiHost.CreateBuilder().UseServiceProvider(owned, disposeWithHost: true).Build().Dispose();
        Assert.True(owned.IsDisposed);
    }

    [Fact]
    public void Service_provider_factory_receives_registrations()
    {
        AwAuiServiceCollection? seen = null;
        using var host = AwAuiHost.CreateBuilder()
            .ConfigureServices(s => s.AddSingleton<Log>())
            .UseServiceProviderFactory(c =>
            {
                seen = c;
                return c.BuildServiceProvider();
            })
            .Build();
        Assert.NotNull(seen);
        Assert.True(seen!.Contains<Log>());
        Assert.NotNull(host.Services.GetService<Log>());
    }

    [Fact]
    public void Built_in_container_honours_provider_options()
    {
        var builder = AwAuiHost.CreateBuilder().ConfigureServices(s => s.AddScoped<Log>());
        builder.ServiceProviderOptions.ValidateScopes = true;
        using var host = builder.Build();
        Assert.Throws<InvalidOperationException>(() => host.Services.GetService(typeof(Log)));
    }
}
