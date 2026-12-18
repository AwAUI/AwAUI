using AwAUI.Desktop;
using AwAUI.Extensions.DependencyInjection;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace AwAUI.Extensions.Hosting.UnitTests;

/// <summary>AwAppBuilder 集成：容器附加到应用与每个窗口宿主，托管服务在 UI 之前启动、退出后停止。</summary>
[Collection("Application")]
public class DesktopHostingTests
{
    sealed class Log
    {
        readonly List<string> _items = new();
        public void Add(string item) { lock (_items) _items.Add(item); }
        public string[] Items { get { lock (_items) return _items.ToArray(); } }
    }

    sealed class Repository : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    sealed class Recording : AwAuiHostedService
    {
        readonly Log _log;
        public Recording(Log log) => _log = log;
        public override Task StartAsync(CancellationToken cancellationToken) { _log.Add("hosted start"); return Task.CompletedTask; }
        public override Task StopAsync(CancellationToken cancellationToken) { _log.Add("hosted stop"); return Task.CompletedTask; }
    }

    sealed class Content : Component
    {
        readonly Log _log;
        public Content(Log log) => _log = log;
        public Repository? Seen;

        protected override Node Build()
        {
            _log.Add(this.TryUseService(out Seen) ? "content resolved" : "content missing");
            return new Div();
        }
    }

    sealed class TestApp : Application
    {
        readonly Log _log;
        public TestApp(Log log) => _log = log;
        public Repository? FromInitialize;
        public Content? Content;
        public IServiceProvider? HostServices;

        public override void Initialize()
        {
            FromInitialize = this.GetService<Repository>();
            _log.Add(FromInitialize is null ? "initialize missing" : "initialize resolved");
        }

        public override void OnFrameworkInitializationCompleted()
        {
            var lifetime = (DesktopApplicationLifetime)Lifetime!;
            Content = new Content(_log);
            var window = new Window(new WindowOptions { Title = "hosting", Size = new AwAUI.Size(160, 100) }) { Content = Content };
            window.Opened += w =>
            {
                if (w.Host is { } host && ServiceProviderContext.TryGet(host, out var services)) HostServices = services;
                // 首帧之后由事件处理器再次解析：此时窗口宿主也已附加容器
                _log.Add(Content.TryUseService<Repository>(out _) ? "handler resolved" : "handler missing");
                w.Close();
            };
            lifetime.MainWindow = window;
        }

        public override void OnExit(int exitCode) => _log.Add("exit");
    }

    static AwAppBuilder NewBuilder() =>
        AwAppBuilder.Create()
            .UsePlatform(new HeadlessPlatform())
            .UseSoftwareRenderer()
            .UseTextEngine(new TestTextEngine());

    [Fact]
    public void RunHosted_starts_hosted_services_before_ui_and_stops_after_exit()
    {
        var log = new Log();
        Repository? repository = null;
        var app = new TestApp(log);

        int code = NewBuilder()
            .UseHosting(h => h
                .ConfigureServices(s => s.AddSingleton<Repository>(_ => repository = new Repository()))
                .AddHostedService(_ => new Recording(log)))
            .RunHosted(app);

        Assert.Equal(0, code);
        Assert.Equal(new[]
        {
            "hosted start",
            "initialize resolved",
            "content resolved",
            "handler resolved",
            "exit",
            "hosted stop",
        }, log.Items);
        Assert.Same(repository, app.FromInitialize);
        Assert.Same(repository, app.Content!.Seen);
        Assert.IsType<AwAuiServiceProvider>(app.HostServices);
        // 宿主由 UseHosting 构建并拥有：退出后内置容器被释放，应用不再附加容器
        Assert.True(repository!.Disposed);
        Assert.False(app.TryGetServiceProvider(out _));
        Assert.Null(Application.Current);
    }

    [Fact]
    public void UseServiceProvider_with_external_container_is_not_disposed()
    {
        var log = new Log();
        using var external = new AwAuiServiceCollection().AddSingleton<Repository>(_ => new Repository()).BuildServiceProvider();
        var app = new TestApp(log);

        NewBuilder().UseServiceProvider(external).RunHosted(app);

        Assert.Equal(new[] { "initialize resolved", "content resolved", "handler resolved", "exit" }, log.Items);
        Assert.Same(external, app.HostServices);
        Assert.False(external.IsDisposed);
        Assert.False(app.FromInitialize!.Disposed);
    }

    [Fact]
    public void UseHost_starts_and_stops_a_caller_owned_host()
    {
        var log = new Log();
        using var host = AwAuiHost.CreateBuilder()
            .ConfigureServices(s => s.AddSingleton<Repository>(_ => new Repository()))
            .AddHostedService(_ => new Recording(log))
            .Build();
        var app = new TestApp(log);

        NewBuilder().UseHost(host).RunHosted(app);

        Assert.Equal("hosted start", log.Items[0]);
        Assert.Equal("hosted stop", log.Items[^1]);
        Assert.False(host.IsRunning);
        Assert.False(((AwAuiServiceProvider)host.Services).IsDisposed);
    }

    [Fact]
    public void Plain_Run_falls_back_to_attaching_on_first_window_and_stopping_on_exit()
    {
        var log = new Log();
        Repository? repository = null;
        var app = new TestApp(log);

        NewBuilder()
            .UseHosting(h => h
                .ConfigureServices(s => s.AddSingleton<Repository>(_ => repository = new Repository()))
                .AddHostedService(_ => new Recording(log)))
            .RunApplication(app);

        // 未经 RunHosted：Initialize 时还拿不到容器；首个窗口在挂载内容前触发 ConfigureHost，因此托管启动与首次构建均已可用
        Assert.Equal(new[]
        {
            "initialize missing",
            "hosted start",
            "content resolved",
            "handler resolved",
            "hosted stop",
            "exit",
        }, log.Items);
        Assert.True(repository!.Disposed);
    }

    [Fact]
    public void RunHosted_requires_configuration_and_rejects_double_configuration()
    {
        using var builder = NewBuilder();
        Assert.Throws<InvalidOperationException>(() => builder.RunHosted(new TestApp(new Log())));

        using var provider = new AwAuiServiceCollection().BuildServiceProvider();
        builder.UseServiceProvider(provider);
        Assert.Throws<InvalidOperationException>(() => builder.UseServiceProvider(provider));
        Assert.Throws<InvalidOperationException>(() => builder.UseHosting(_ => { }));
    }

    [Fact]
    public void Hosted_service_start_failure_aborts_before_ui()
    {
        var log = new Log();
        var app = new TestApp(log);
        var ex = Assert.Throws<InvalidOperationException>(() => NewBuilder()
            .UseHosting(h => h.AddHostedService(_ => new FailingService()))
            .RunHosted(app));
        Assert.Equal("cannot start", ex.Message);
        Assert.Empty(log.Items);
        Assert.Null(Application.Current);
        Assert.False(app.TryGetServiceProvider(out _));
    }

    sealed class FailingService : AwAuiHostedService
    {
        public override Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("cannot start");
    }
}
