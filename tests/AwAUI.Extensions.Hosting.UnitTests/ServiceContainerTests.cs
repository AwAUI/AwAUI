using AwAUI.Extensions.DependencyInjection;

namespace AwAUI.Extensions.Hosting.UnitTests;

/// <summary>内置轻量容器（design/59 §3，D99）：生命周期、多实现、作用域、循环检测、线程安全与逆序释放。</summary>
public class ServiceContainerTests
{
    interface IGreeter { string Greet(); }

    sealed class Greeter : IGreeter
    {
        public string Greet() => "hello";
    }

    sealed class LoudGreeter : IGreeter
    {
        public string Greet() => "HELLO";
    }

    sealed class Tracked : IDisposable
    {
        readonly List<string> _log;
        public Tracked(string name, List<string> log) { Name = name; _log = log; }
        public string Name { get; }
        public int DisposeCount { get; private set; }
        public void Dispose()
        {
            DisposeCount++;
            lock (_log) _log.Add(Name);
        }
    }

    sealed class AsyncTracked : IAsyncDisposable
    {
        readonly List<string> _log;
        public AsyncTracked(string name, List<string> log) { Name = name; _log = log; }
        public string Name { get; }
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            lock (_log) _log.Add(Name);
        }
    }

    sealed class Both : IDisposable, IAsyncDisposable
    {
        public bool SyncDisposed { get; private set; }
        public bool AsyncDisposed { get; private set; }
        public void Dispose() => SyncDisposed = true;
        public ValueTask DisposeAsync()
        {
            AsyncDisposed = true;
            return default;
        }
    }

    sealed class A { public A(B b) => B = b; public B B { get; } }
    sealed class B { public B(A a) => A = a; public A A { get; } }
    sealed class Scoped { }
    sealed class Single { public Single(Scoped s) => S = s; public Scoped S { get; } }

    [Fact]
    public void Singleton_transient_and_scoped_lifetimes()
    {
        using var provider = new AwAuiServiceCollection()
            .AddSingleton<IGreeter, Greeter>()
            .AddTransient<List<int>>(_ => new List<int>())
            .AddScoped<Scoped>()
            .BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<IGreeter>(), provider.GetRequiredService<IGreeter>());
        Assert.NotSame(provider.GetRequiredService<List<int>>(), provider.GetRequiredService<List<int>>());

        using var scope1 = provider.CreateScope();
        using var scope2 = provider.CreateScope();
        Assert.False(scope1.IsRootScope);
        Assert.Same(scope1.GetRequiredService<Scoped>(), scope1.GetRequiredService<Scoped>());
        Assert.NotSame(scope1.GetRequiredService<Scoped>(), scope2.GetRequiredService<Scoped>());
        // 单例跨作用域共享
        Assert.Same(scope1.GetRequiredService<IGreeter>(), scope2.GetRequiredService<IGreeter>());
        // 未校验作用域时，根容器把作用域服务当作自身作用域的唯一实例
        Assert.Same(provider.GetRequiredService<Scoped>(), provider.GetRequiredService<Scoped>());
    }

    [Fact]
    public void Unregistered_service_returns_null_and_required_throws()
    {
        using var provider = new AwAuiServiceCollection().BuildServiceProvider();
        Assert.Null(provider.GetService(typeof(IGreeter)));
        Assert.Null(provider.GetService<IGreeter>());
        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IGreeter>());
        Assert.Contains(nameof(IGreeter), ex.Message);
    }

    [Fact]
    public void Service_provider_resolves_itself_per_scope()
    {
        using var provider = new AwAuiServiceCollection().BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Same(provider, provider.GetService(typeof(IServiceProvider)));
        Assert.Same(scope, scope.GetService(typeof(IServiceProvider)));
        Assert.Same(provider, scope.Root);
    }

    [Fact]
    public void Multiple_registrations_last_wins_and_enumerable_returns_all_in_order()
    {
        using var provider = new AwAuiServiceCollection()
            .AddSingleton<IGreeter, Greeter>()
            .AddTransient<IGreeter, LoudGreeter>()
            .BuildServiceProvider();

        Assert.IsType<LoudGreeter>(provider.GetRequiredService<IGreeter>());

        var all = provider.GetService(typeof(IEnumerable<IGreeter>));
        var array = Assert.IsType<IGreeter[]>(all);
        Assert.Equal(2, array.Length);
        Assert.IsType<Greeter>(array[0]);
        Assert.IsType<LoudGreeter>(array[1]);
        // 单例成员在枚举中也是同一实例
        Assert.Same(array[0], provider.GetServices<IGreeter>()[0]);

        Assert.Empty(provider.GetServices<Scoped>());
    }

    [Fact]
    public void TryAdd_keeps_existing_registration_and_RemoveAll_removes()
    {
        var services = new AwAuiServiceCollection()
            .AddSingleton<IGreeter, Greeter>()
            .TryAdd(AwAuiServiceDescriptor.Singleton<IGreeter>(_ => new LoudGreeter()));
        Assert.Single(services);
        Assert.True(services.Contains<IGreeter>());

        using (var provider = services.BuildServiceProvider())
            Assert.IsType<Greeter>(provider.GetRequiredService<IGreeter>());

        Assert.Equal(1, services.RemoveAll(typeof(IGreeter)));
        Assert.Empty(services);
    }

    [Fact]
    public void Build_snapshots_registrations()
    {
        var services = new AwAuiServiceCollection().AddSingleton<IGreeter, Greeter>();
        using var provider = services.BuildServiceProvider();
        services.AddSingleton<IGreeter, LoudGreeter>();
        Assert.IsType<Greeter>(provider.GetRequiredService<IGreeter>());
    }

    [Fact]
    public void Factory_receives_provider_for_dependencies()
    {
        using var provider = new AwAuiServiceCollection()
            .AddSingleton<IGreeter, Greeter>()
            .AddTransient<Holder>(sp => new Holder(sp.GetRequiredService<IGreeter>()))
            .BuildServiceProvider();
        Assert.Same(provider.GetRequiredService<IGreeter>(), provider.GetRequiredService<Holder>().Greeter);
    }

    sealed class Holder { public Holder(IGreeter g) => Greeter = g; public IGreeter Greeter { get; } }

    [Fact]
    public void Factory_returning_null_throws()
    {
        using var provider = new AwAuiServiceCollection()
            .AddTransient<IGreeter>(_ => null!)
            .BuildServiceProvider();
        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetService(typeof(IGreeter)));
        Assert.Contains("returned null", ex.Message);
    }

    [Fact]
    public void Circular_dependency_is_detected_with_path()
    {
        using var provider = new AwAuiServiceCollection()
            .AddSingleton<A>(sp => new A(sp.GetRequiredService<B>()))
            .AddTransient<B>(sp => new B(sp.GetRequiredService<A>()))
            .BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<A>());
        Assert.Contains("circular dependency", ex.Message);
        Assert.Contains(typeof(A).FullName! + " -> " + typeof(B).FullName! + " -> " + typeof(A).FullName!, ex.Message);

        // 失败后解析栈已清理：重新注册为无环图的容器在同一线程上正常工作
        using var ok = new AwAuiServiceCollection().AddSingleton<IGreeter, Greeter>().BuildServiceProvider();
        Assert.NotNull(ok.GetRequiredService<IGreeter>());
    }

    [Fact]
    public void Self_dependency_is_detected()
    {
        using var provider = new AwAuiServiceCollection()
            .AddScoped<Scoped>(sp => { sp.GetRequiredService<Scoped>(); return new Scoped(); })
            .BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope.GetRequiredService<Scoped>());
    }

    [Fact]
    public void ValidateScopes_rejects_root_resolution_and_captive_dependencies()
    {
        using var provider = new AwAuiServiceCollection()
            .AddScoped<Scoped>()
            .AddSingleton<Single>(sp => new Single(sp.GetRequiredService<Scoped>()))
            .BuildServiceProvider(new AwAuiServiceProviderOptions { ValidateScopes = true });

        var rootEx = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<Scoped>());
        Assert.Contains("root provider", rootEx.Message);

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.GetRequiredService<Scoped>());
        var captive = Assert.Throws<InvalidOperationException>(() => scope.GetRequiredService<Single>());
        Assert.Contains("from singleton", captive.Message);
    }

    [Fact]
    public void Singleton_factory_runs_once_under_concurrency()
    {
        int created = 0;
        using var provider = new AwAuiServiceCollection()
            .AddSingleton<IGreeter>(_ =>
            {
                Interlocked.Increment(ref created);
                Thread.Sleep(20);
                return new Greeter();
            })
            .BuildServiceProvider();

        var results = new IGreeter[16];
        using var start = new ManualResetEventSlim();
        var threads = Enumerable.Range(0, results.Length).Select(i => new Thread(() =>
        {
            start.Wait();
            results[i] = provider.GetRequiredService<IGreeter>();
        })).ToArray();
        foreach (var t in threads) t.Start();
        start.Set();
        foreach (var t in threads) t.Join();

        Assert.Equal(1, created);
        Assert.All(results, r => Assert.Same(results[0], r));
    }

    [Fact]
    public void Dispose_releases_created_instances_in_reverse_order_but_not_external_instances()
    {
        var log = new List<string>();
        var external = new Tracked("external", log);
        var provider = new AwAuiServiceCollection()
            .AddSingleton(external)
            .AddSingleton<Tracked>(_ => new Tracked("singleton", log))
            .AddTransient<AsyncTracked>(_ => new AsyncTracked("transient-async", log))
            .AddTransient<List<string>>(_ => new List<string>())
            .BuildServiceProvider();

        // 解析顺序决定释放顺序：external 注册为实例（不释放），singleton 先创建、transient 后创建
        Assert.Same(external, provider.GetServices<Tracked>()[0]);
        provider.GetRequiredService<Tracked>();
        provider.GetRequiredService<AsyncTracked>();

        provider.Dispose();
        Assert.Equal(new[] { "transient-async", "singleton" }, log);
        Assert.Equal(0, external.DisposeCount);
        Assert.True(provider.IsDisposed);

        provider.Dispose(); // 幂等
        Assert.Equal(2, log.Count);
        Assert.Throws<ObjectDisposedException>(() => provider.GetService(typeof(Tracked)));
        Assert.Throws<ObjectDisposedException>(() => provider.CreateScope());
    }

    [Fact]
    public void Scope_disposes_its_scoped_and_transient_instances_only()
    {
        var log = new List<string>();
        int n = 0;
        using var provider = new AwAuiServiceCollection()
            .AddSingleton<Tracked>(_ => new Tracked("singleton", log))
            .AddScoped<Holder2>(_ => new Holder2(new Tracked("scoped", log)))
            .AddTransient<IDisposable>(_ => new Tracked("transient" + Interlocked.Increment(ref n), log))
            .BuildServiceProvider();

        var scope = provider.CreateScope();
        scope.GetRequiredService<Tracked>();
        var holder = scope.GetRequiredService<Holder2>();
        scope.GetRequiredService<IDisposable>();
        scope.GetRequiredService<IDisposable>();
        scope.Dispose();

        Assert.Equal(new[] { "transient2", "transient1", "scoped" }, log);
        Assert.Equal(1, holder.Inner.DisposeCount);
    }

    sealed class Holder2 : IDisposable
    {
        public Holder2(Tracked inner) => Inner = inner;
        public Tracked Inner { get; }
        public void Dispose() => Inner.Dispose();
    }

    [Fact]
    public async Task DisposeAsync_prefers_async_disposal()
    {
        var provider = new AwAuiServiceCollection().AddSingleton<Both>(_ => new Both()).BuildServiceProvider();
        var both = provider.GetRequiredService<Both>();
        await provider.DisposeAsync();
        Assert.True(both.AsyncDisposed);
        Assert.False(both.SyncDisposed);

        var provider2 = new AwAuiServiceCollection().AddSingleton<Both>(_ => new Both()).BuildServiceProvider();
        var both2 = provider2.GetRequiredService<Both>();
        provider2.Dispose();
        Assert.True(both2.SyncDisposed);
        Assert.False(both2.AsyncDisposed);
    }

    [Fact]
    public void Dispose_continues_after_failures_and_reports_them()
    {
        var log = new List<string>();
        var provider = new AwAuiServiceCollection()
            .AddSingleton<Tracked>(_ => new Tracked("ok", log))
            .AddSingleton<Throwing>(_ => new Throwing())
            .BuildServiceProvider();
        provider.GetRequiredService<Tracked>();
        provider.GetRequiredService<Throwing>();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.Dispose());
        Assert.Equal("boom", ex.Message);
        Assert.Equal(new[] { "ok" }, log);
    }

    sealed class Throwing : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("boom");
    }

    [Fact]
    public void Descriptor_validates_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => AwAuiServiceDescriptor.Singleton<IGreeter>((Func<IServiceProvider, IGreeter>)null!));
        Assert.Throws<ArgumentNullException>(() => AwAuiServiceDescriptor.Singleton<IGreeter>((IGreeter)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => AwAuiServiceDescriptor.Describe<IGreeter>((AwAuiServiceLifetime)42, _ => new Greeter()));
        var d = AwAuiServiceDescriptor.Scoped<IGreeter>(_ => new Greeter());
        Assert.Equal(typeof(IGreeter), d.ServiceType);
        Assert.Equal(AwAuiServiceLifetime.Scoped, d.Lifetime);
        Assert.NotNull(d.Factory);
        Assert.Null(d.Instance);
    }
}
