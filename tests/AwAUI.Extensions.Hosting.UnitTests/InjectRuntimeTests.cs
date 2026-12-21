using AwAUI.Extensions.DependencyInjection;
using AwAUI.UI;

namespace AwAUI.Extensions.Hosting.UnitTests;

/// <summary><c>[Inject]</c> / <c>@inject</c> 运行时解析、缓存、响应式重订阅、作用域与上下文回落测试（Issue #54）。</summary>
[Collection("Application")]
public partial class InjectRuntimeTests
{
    public interface IGreeting { string Text { get; } }
    public sealed class Greeting(string text) : IGreeting { public string Text { get; } = text; }

    public interface IAnalytics { string Tag { get; } }
    public sealed class Analytics(string tag) : IAnalytics { public string Tag { get; } = tag; }

    public sealed class TransientToken
    {
        static int s_next;
        public int Id { get; } = Interlocked.Increment(ref s_next);
    }

    public sealed class ScopedSession : IDisposable
    {
        public bool Disposed { get; private set; }
        public int UnmountReads;
        public void Dispose() => Disposed = true;
    }

    public sealed class CountingProvider(IServiceProvider inner) : IServiceProvider
    {
        public int CallCount;
        public object? GetService(Type serviceType)
        {
            Interlocked.Increment(ref CallCount);
            return inner.GetService(serviceType);
        }
    }

    partial class SingleInjectComponent : Component
    {
        [Inject] protected partial IGreeting Greeting { get; }
        public readonly State<int> LocalTick = new(0);
        public readonly List<string> Seen = new();

        protected override Node Build()
        {
            _ = LocalTick.Value;
            Seen.Add(Greeting.Text);
            return new Div();
        }
    }

    partial class OptionalInjectComponent : Component
    {
        [Inject] protected partial IAnalytics? Analytics { get; }
        public readonly State<int> LocalTick = new(0);
        public readonly List<string?> Seen = new();

        protected override Node Build()
        {
            _ = LocalTick.Value;
            Seen.Add(Analytics?.Tag);
            return new Div();
        }
    }

    partial class MultiInjectComponent : Component
    {
        [Inject] protected partial IGreeting Greeting { get; }
        [Inject] protected partial IAnalytics? Analytics { get; }
        [Inject] protected partial TransientToken Token { get; }
        [Inject] protected partial IServiceProvider Services { get; }

        public readonly State<int> LocalTick = new(0);
        public readonly List<(string Greeting, string? Tag, int TokenId, IServiceProvider Provider)> Seen = new();

        protected override Node Build()
        {
            _ = LocalTick.Value;
            Seen.Add((Greeting.Text, Analytics?.Tag, Token.Id, Services));
            return new Div();
        }
    }

    partial class ScopedLifecycleComponent : Component
    {
        [Inject] protected partial ScopedSession Session { get; }
        public ScopedSession? MountedSession;
        public ScopedSession? UnmountedSession;

        protected override Node Build()
        {
            _ = Session;
            return new Div();
        }

        protected override void OnMount() => MountedSession = Session;

        protected override void OnUnmount()
        {
            UnmountedSession = Session;
            Session.UnmountReads++;
        }
    }

    partial class CtorAccessComponent : Component
    {
        [Inject] protected partial IGreeting Greeting { get; }

        public CtorAccessComponent()
        {
            _ = Greeting;
        }

        protected override Node Build() => new Div();
    }

    partial class ContextFallbackComponent : Component
    {
        [Inject] protected partial IGreeting Greeting { get; }
        [Inject] protected partial int? ThemeVersion { get; }
        public readonly List<(string Text, int? Version)> Seen = new();

        protected override Node Build()
        {
            Seen.Add((Greeting.Text, ThemeVersion));
            return new Div();
        }
    }

    partial class BaseInjectComponent : Component
    {
        [Inject] protected partial TransientToken BaseToken { get; }
        protected int ReadBaseToken() => BaseToken.Id;
        protected override Node Build() => new Div();
    }

    partial class DerivedInjectComponent : BaseInjectComponent
    {
        [Inject] protected partial IGreeting DerivedGreeting { get; }
        public readonly State<int> Tick = new(0);
        public readonly List<(int TokenId, string Greeting)> Seen = new();

        protected override Node Build()
        {
            _ = Tick.Value;
            Seen.Add((ReadBaseToken(), DerivedGreeting.Text));
            return new Div();
        }
    }

    sealed partial class BoundarySwitcher : Component
    {
        public readonly State<bool> UseSecond = new(false);
        public IServiceProvider First = null!;
        public IServiceProvider Second = null!;
        public Component Child = null!;

        protected override Node Build() =>
            ServiceProviderContext.Provide(UseSecond.Value ? Second : First, Child);
    }

    sealed partial class ContextSwitcher : Component
    {
        public readonly State<string> Text = new("v1");
        public readonly State<int> Version = new(1);
        public Component Child = null!;

        protected override Node Build() =>
            Context.Provide<IGreeting>(new Greeting(Text.Value),
                Context.Provide(Version.Value, Child));
    }

    sealed partial class Toggle : Component
    {
        public readonly State<bool> Show = new(true);
        public Node Content = null!;
        protected override Node Build() => Show.Value ? Content : new Div();
    }

    [Fact]
    public void Single_required_inject_caches_across_rebuilds_and_retracks_on_boundary_swap()
    {
        using var sp1 = new AwAuiServiceCollection().AddSingleton<IGreeting>(new Greeting("first")).BuildServiceProvider();
        using var sp2 = new AwAuiServiceCollection().AddSingleton<IGreeting>(new Greeting("second")).BuildServiceProvider();
        var counting1 = new CountingProvider(sp1);
        var child = new SingleInjectComponent();
        var switcher = new BoundarySwitcher { First = counting1, Second = sp2, Child = child };

        var root = new UIRoot();
        root.Mount(switcher);
        root.RunUntilIdle();

        Assert.Equal(new[] { "first" }, child.Seen);
        Assert.Equal(1, counting1.CallCount);

        // 本地状态触发多次重建：缓存 O(1) 命中，不再查询容器，但必须保持对边界的响应式订阅
        child.LocalTick.Value = 1;
        root.RunUntilIdle();
        child.LocalTick.Value = 2;
        root.RunUntilIdle();

        Assert.Equal(new[] { "first", "first", "first" }, child.Seen);
        Assert.Equal(1, counting1.CallCount);

        // 切换祖先容器：因为热路径已自动重新登记边界订阅，后代组件仍能自动重建并切换到新服务
        switcher.UseSecond.Value = true;
        root.RunUntilIdle();

        Assert.Equal("second", child.Seen[^1]);
    }

    [Fact]
    public void Optional_inject_caches_missing_null_via_sentinel()
    {
        using var empty = new AwAuiServiceCollection().BuildServiceProvider();
        var counting = new CountingProvider(empty);
        var child = new OptionalInjectComponent();

        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(counting, child));
        root.RunUntilIdle();

        Assert.Equal(new string?[] { null }, child.Seen);
        Assert.Equal(1, counting.CallCount);

        child.LocalTick.Value = 1;
        root.RunUntilIdle();
        child.LocalTick.Value = 2;
        root.RunUntilIdle();

        Assert.Equal(new string?[] { null, null, null }, child.Seen);
        Assert.Equal(1, counting.CallCount);
    }

    [Fact]
    public void Multi_inject_preserves_transient_identity_and_resolves_IServiceProvider()
    {
        using var sp = new AwAuiServiceCollection()
            .AddSingleton<IGreeting>(new Greeting("hello"))
            .AddTransient<TransientToken>()
            .BuildServiceProvider();

        var a = new MultiInjectComponent();
        var b = new MultiInjectComponent();
        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(sp, new Div { Children = { a, b } }));
        root.RunUntilIdle();

        a.LocalTick.Value = 1;
        root.RunUntilIdle();

        Assert.Equal(2, a.Seen.Count);
        Assert.Equal("hello", a.Seen[0].Greeting);
        Assert.Null(a.Seen[0].Tag);
        Assert.Same(sp, a.Seen[0].Provider);
        // 同一组件生命期内 Transient 实例保持稳定
        Assert.Equal(a.Seen[0].TokenId, a.Seen[1].TokenId);
        // 不同组件实例各自获得独立的 Transient 实例
        Assert.NotEqual(a.Seen[0].TokenId, b.Seen[0].TokenId);
    }

    [Fact]
    public void Scoped_inject_is_isolated_per_scope_and_accessible_in_OnMount_and_OnUnmount()
    {
        using var sp = new AwAuiServiceCollection().AddScoped<ScopedSession>().BuildServiceProvider();
        var a = new ScopedLifecycleComponent();
        var b = new ScopedLifecycleComponent();
        var toggle = new Toggle { Content = ServiceProviderContext.ProvideScope(a) };

        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(sp, new Div { Children = { toggle, ServiceProviderContext.ProvideScope(b) } }));
        root.RunUntilIdle();

        Assert.NotNull(a.MountedSession);
        Assert.NotNull(b.MountedSession);
        Assert.NotSame(a.MountedSession, b.MountedSession);

        toggle.Show.Value = false;
        root.RunUntilIdle();

        Assert.Same(a.MountedSession, a.UnmountedSession);
        Assert.Equal(1, a.MountedSession!.UnmountReads);
        Assert.True(a.MountedSession.Disposed);
        Assert.False(b.MountedSession!.Disposed);
    }

    [Fact]
    public void Missing_required_service_and_ctor_access_throw_clear_exceptions()
    {
        var ctorEx = Assert.Throws<InvalidOperationException>(() => new CtorAccessComponent());
        Assert.Contains("before it is mounted", ctorEx.Message);

        using var empty = new AwAuiServiceCollection().BuildServiceProvider();
        var root = new UIRoot();
        Exception? captured = null;
        root.UnhandledError += err => captured = err.Exception;
        root.Mount(ServiceProviderContext.Provide(empty, new SingleInjectComponent()));
        root.RunUntilIdle();

        Assert.IsType<InvalidOperationException>(captured);
        Assert.Contains(nameof(IGreeting), captured!.Message);
    }

    [Fact]
    public void Context_provide_fallback_works_and_reacts_to_updates()
    {
        var child = new ContextFallbackComponent();
        var switcher = new ContextSwitcher { Child = child };

        var root = new UIRoot();
        root.Mount(switcher);
        root.RunUntilIdle();

        Assert.Equal(("v1", (int?)1), child.Seen[^1]);

        switcher.Text.Value = "v2";
        switcher.Version.Value = 2;
        root.RunUntilIdle();

        Assert.Equal(("v2", (int?)2), child.Seen[^1]);
    }

    [Fact]
    public void Inherited_inject_properties_do_not_collide_and_keep_transient_identity()
    {
        using var sp = new AwAuiServiceCollection()
            .AddSingleton<IGreeting>(new Greeting("derived"))
            .AddTransient<TransientToken>()
            .BuildServiceProvider();

        var child = new DerivedInjectComponent();
        var root = new UIRoot();
        root.Mount(ServiceProviderContext.Provide(sp, child));
        root.RunUntilIdle();

        child.Tick.Value = 1;
        root.RunUntilIdle();

        Assert.Equal(2, child.Seen.Count);
        Assert.Equal("derived", child.Seen[0].Greeting);
        Assert.Equal(child.Seen[0].TokenId, child.Seen[1].TokenId);
    }

    [Fact]
    public async Task Frozen_provider_concurrent_singleton_resolution_returns_same_instance()
    {
        int created = 0;
        using var sp = new AwAuiServiceCollection()
            .AddSingleton<IGreeting>(_ =>
            {
                Interlocked.Increment(ref created);
                return new Greeting("concurrent");
            })
            .BuildServiceProvider();

        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => (IGreeting)sp.GetService(typeof(IGreeting))!))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, created);
        Assert.All(results, r => Assert.Same(results[0], r));
    }
}
